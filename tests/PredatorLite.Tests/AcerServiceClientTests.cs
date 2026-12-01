using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PredatorLite.Core.Abstractions;
using PredatorLite.Core.Models;
using PredatorLite.Platform.Windows.Acer;

namespace PredatorLite.Tests;

public sealed class AcerServiceClientTests
{
    private const string TestModel = "Synthetic PHN16-TEST";
    private static readonly byte[] TestAesKey = Encoding.ASCII.GetBytes("A6052DC8A6E44210");

    [Fact]
    public async Task LegacyUnauthenticatedServerLatchesNotRequiredAndReusesPersistentSocket()
    {
        await using MockAcerServiceServer server = new(
            async (_, packet, stream, cancellationToken) =>
            {
                string reply = packet.Function switch
                {
                    AcerProtocol.OperatingMode =>
                        """{"request":"OPERATING_MODE","result":"0","data":{"mode":1}}""",
                    AcerProtocol.FanControl =>
                        """{"request":"FAN_CONTROL","result":"0","data":{"mode":0}}""",
                    _ =>
                        """{"request":"UNKNOWN","result":"1"}"""
                };
                await WriteFramedPlainAsync(stream, packet.PacketId, reply, cancellationToken);
                return true;
            });

        RecordingLogger logger = new();
        await using AcerServiceClient client = new(
            logger,
            "127.0.0.1",
            server.Port,
            AcerAesConfig.Plaintext,
            () => TestModel,
            () => new DateTimeOffset(2030, 1, 15, 14, 3, 2, TimeSpan.FromHours(3)));

        Assert.True(client.IsPortListening());

        AcerResponse operating = await client.QueryAsync(AcerProtocol.OperatingMode);
        AcerResponse fan = await client.QueryAsync(AcerProtocol.FanControl);

        Assert.True(operating.IsSuccess);
        Assert.True(operating.TryGetInt("mode", out int operatingMode));
        Assert.Equal(1, operatingMode);
        Assert.True(fan.IsSuccess);
        Assert.Equal(AcerServiceAuthMode.NotRequired, client.CurrentAuthMode);
        Assert.False(client.UsingAes);
        Assert.Equal(1, server.ConnectionCount);
        Assert.Equal(2, server.PacketCount);
    }

    [Fact]
    public async Task AuthenticatedServerHandlesResult5HandshakeReusesSessionAndReauthenticatesNearExpiry()
    {
        ManualClock clock = new(new DateTimeOffset(2030, 1, 15, 14, 3, 2, TimeSpan.FromHours(3)));
        int challengeRequestCount = 0;
        int challengeSubmitCount = 0;

        await using MockAcerServiceServer server = new(
            async (connection, packet, stream, cancellationToken) =>
            {
                if (packet.PacketId == AcerProtocol.InitializationPacket &&
                    string.Equals(packet.Function, AcerProtocol.RequestChallenge, StringComparison.Ordinal))
                {
                    int sequence = Interlocked.Increment(ref challengeRequestCount);
                    connection.PendingNonce = $"fixture-nonce-{sequence:D3}";
                    string challengeReply =
                        $$"""{"request":"Request_Challenge","result":"0","Nonce":"{{connection.PendingNonce}}","Expire":60}""";
                    await WriteFramedPlainAsync(stream, packet.PacketId, challengeReply, cancellationToken);
                    return true;
                }

                if (packet.PacketId == AcerProtocol.InitializationPacket &&
                    string.Equals(packet.Function, AcerProtocol.Challenge, StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref challengeSubmitCount);
                    using JsonDocument doc = JsonDocument.Parse(packet.RawJson);
                    string? submittedNonce = doc.RootElement.GetProperty("Nonce").GetString();
                    string? submittedToken = doc.RootElement.GetProperty("Token").GetString();
                    string expectedToken = AcerAgentAuth.CreateToken(
                        TestModel,
                        connection.PendingNonce!,
                        60,
                        clock.Now);
                    bool valid = string.Equals(submittedNonce, connection.PendingNonce, StringComparison.Ordinal) &&
                        string.Equals(submittedToken, expectedToken, StringComparison.Ordinal);
                    if (valid)
                    {
                        connection.Authenticated = true;
                        connection.ExpiresAt = clock.Now.AddSeconds(60);
                    }

                    string ack = valid
                        ? """{"request":"Challenge","result":"0"}"""
                        : """{"request":"Challenge","result":"5"}""";
                    await WriteFramedPlainAsync(stream, packet.PacketId, ack, cancellationToken);
                    return true;
                }

                if (!connection.Authenticated || clock.Now >= connection.ExpiresAt)
                {
                    string rejected = $$"""{"request":"{{packet.Function}}","result":"5"}""";
                    await WriteFramedPlainAsync(stream, packet.PacketId, rejected, cancellationToken);
                    return true;
                }

                string ok = packet.Function switch
                {
                    AcerProtocol.OperatingMode =>
                        """{"request":"OPERATING_MODE","result":"0","data":{"mode":4}}""",
                    AcerProtocol.FanControl =>
                        """{"request":"FAN_CONTROL","result":"0","data":{"mode":0}}""",
                    AcerProtocol.GpuMode =>
                        """{"request":"GPU_MODE","result":"0","data":{"mode":0}}""",
                    _ =>
                        $$$"""{"request":"{{{packet.Function}}}","result":"0","data":{}}"""
                };
                await WriteFramedPlainAsync(stream, packet.PacketId, ok, cancellationToken);
                return true;
            });

        RecordingLogger logger = new();
        await using AcerServiceClient client = new(
            logger,
            "127.0.0.1",
            server.Port,
            AcerAesConfig.Plaintext,
            () => TestModel,
            () => clock.Now);

        AcerResponse operating = await client.QueryAsync(AcerProtocol.OperatingMode);
        Assert.True(operating.IsSuccess);
        Assert.True(operating.TryGetInt("mode", out int mode));
        Assert.Equal(4, mode);
        Assert.Equal(AcerServiceAuthMode.Required, client.CurrentAuthMode);
        Assert.Equal(1, Volatile.Read(ref challengeRequestCount));
        Assert.Equal(1, Volatile.Read(ref challengeSubmitCount));
        Assert.Equal(1, server.ConnectionCount);

        // Second request before expiry reuses the authenticated persistent connection without re-auth.
        clock.Advance(TimeSpan.FromSeconds(20));
        AcerResponse fan = await client.QueryAsync(AcerProtocol.FanControl);
        Assert.True(fan.IsSuccess);
        Assert.Equal(1, Volatile.Read(ref challengeRequestCount));
        Assert.Equal(1, server.ConnectionCount);

        // Advancing within 5s of expiry triggers proactive re-authentication.
        clock.Advance(TimeSpan.FromSeconds(36));
        AcerResponse gpu = await client.QueryAsync(AcerProtocol.GpuMode);
        Assert.True(gpu.IsSuccess);
        Assert.True(AcerControlStateParser.TryReadGpuMuxMode(gpu, out GpuMuxMode muxMode, out int rawWire));
        Assert.Equal(GpuMuxMode.Hybrid, muxMode);
        Assert.Equal(0, rawWire);
        Assert.Equal(2, Volatile.Read(ref challengeRequestCount));
        Assert.Equal(2, Volatile.Read(ref challengeSubmitCount));
    }

    [Fact]
    public async Task AuthRejectionDoesNotLoopInfinitelyAndRedactsSecretsInDiagnostics()
    {
        int challengeCalls = 0;

        await using MockAcerServiceServer server = new(
            async (_, packet, stream, cancellationToken) =>
            {
                if (string.Equals(packet.Function, AcerProtocol.RequestChallenge, StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref challengeCalls);
                    await WriteFramedPlainAsync(
                        stream,
                        packet.PacketId,
                        """{"request":"Request_Challenge","result":"0","Nonce":"super-secret-nonce-value","Expire":60}""",
                        cancellationToken);
                    return true;
                }

                if (string.Equals(packet.Function, AcerProtocol.Challenge, StringComparison.Ordinal))
                {
                    await WriteFramedPlainAsync(
                        stream,
                        packet.PacketId,
                        """{"request":"Challenge","result":"5","Token":"super-secret-token-value"}""",
                        cancellationToken);
                    return true;
                }

                await WriteFramedPlainAsync(
                    stream,
                    packet.PacketId,
                    """{"request":"OPERATING_MODE","result":"5"}""",
                    cancellationToken);
                return true;
            });

        RecordingLogger logger = new();
        await using AcerServiceClient client = new(
            logger,
            "127.0.0.1",
            server.Port,
            AcerAesConfig.Plaintext,
            () => TestModel,
            () => new DateTimeOffset(2030, 1, 15, 14, 3, 2, TimeSpan.FromHours(3)));

        AcerResponse response = await client.QueryAsync(AcerProtocol.OperatingMode);

        Assert.False(response.IsSuccess);
        Assert.Equal(5, response.Result);
        Assert.Equal(1, Volatile.Read(ref challengeCalls));
        Assert.NotNull(client.LastRejectionRaw);
        Assert.InRange(client.LastRejectionRaw!.Length, 1, 160);
        Assert.DoesNotContain("super-secret", client.LastRejectionRaw, StringComparison.Ordinal);
        foreach (string message in logger.Messages)
        {
            Assert.DoesNotContain("super-secret", message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task UnsolicitedEventsAreDrainedAcrossFragmentedReads()
    {
        await using MockAcerServiceServer server = new(
            async (_, packet, stream, cancellationToken) =>
            {
                byte[] eventOne = Encoding.UTF8.GetBytes(
                    """{"Function":"NOTIFY_EVENT","Parameter":{"state":1}}""");
                byte[] eventTwo = AcerPacketCodec.Encode(
                    AcerProtocol.QueryPacket,
                    """{"Function":"BATTERY_EVENT","Parameter":{"percent":80}}""");
                byte[] responseFrame = AcerPacketCodec.Encode(
                    packet.PacketId,
                    """{"request":"OPERATING_MODE","result":"0","data":{"mode":5}}""");

                byte[] combined = new byte[eventOne.Length + eventTwo.Length + responseFrame.Length];
                Buffer.BlockCopy(eventOne, 0, combined, 0, eventOne.Length);
                Buffer.BlockCopy(eventTwo, 0, combined, eventOne.Length, eventTwo.Length);
                Buffer.BlockCopy(responseFrame, 0, combined, eventOne.Length + eventTwo.Length, responseFrame.Length);

                // Fragment into 7-byte slices to exercise header & JSON boundary sliding-buffer logic.
                for (int offset = 0; offset < combined.Length; offset += 7)
                {
                    int length = Math.Min(7, combined.Length - offset);
                    await stream.WriteAsync(combined.AsMemory(offset, length), cancellationToken);
                    await stream.FlushAsync(cancellationToken);
                }

                return true;
            });

        RecordingLogger logger = new();
        await using AcerServiceClient client = new(
            logger,
            "127.0.0.1",
            server.Port,
            AcerAesConfig.Plaintext);

        AcerResponse response = await client.QueryAsync(AcerProtocol.OperatingMode);

        Assert.True(response.IsSuccess);
        Assert.True(response.TryGetInt("mode", out int mode));
        Assert.Equal(5, mode);
    }

    [Fact]
    public async Task PacketId40AcceptsNullRequestWhenResultIsPresent()
    {
        uint observedPacketId = 0;
        string? observedFunction = null;

        await using MockAcerServiceServer server = new(
            async (_, packet, stream, cancellationToken) =>
            {
                observedPacketId = packet.PacketId;
                observedFunction = packet.Function;
                await WriteFramedPlainAsync(
                    stream,
                    packet.PacketId,
                    """{"request":null,"result":"0","data":[]}""",
                    cancellationToken);
                return true;
            });

        RecordingLogger logger = new();
        await using AcerServiceClient client = new(
            logger,
            "127.0.0.1",
            server.Port,
            AcerAesConfig.Plaintext);

        AcerResponse response = await client.QueryLightingEffectsAsync();

        Assert.Equal(AcerProtocol.LightingEffectCapabilityPacket, observedPacketId);
        Assert.Equal(AcerProtocol.GetLightingEffectCapability, observedFunction);
        Assert.True(response.IsSuccess);
        Assert.Equal(string.Empty, response.Request);
        Assert.NotNull(response.Data);
        Assert.Equal(JsonValueKind.Array, response.Data.Value.ValueKind);
    }

    [Fact]
    public async Task InitializeConnectedDevicesAndLightingDeviceSendExpectedPacketIdsAndJson()
    {
        List<(uint PacketId, string RawJson)> observed = [];

        await using MockAcerServiceServer server = new(
            async (_, packet, stream, cancellationToken) =>
            {
                lock (observed)
                {
                    observed.Add((packet.PacketId, packet.RawJson));
                }

                string reply = packet.Function switch
                {
                    AcerProtocol.SupportFanControl =>
                        """{"request":"SUPPORT_FAN_CONTROL","result":"0","data":[{"fan_index":0,"fan_name":"CPU","fan_custom_min_speed":0,"fan_custom_max_speed":100}]}""",
                    AcerProtocol.GetConnectedDevice =>
                        """{"request":"GET_CONNECTED_DEVICE","result":"0","data":[]}""",
                    AcerProtocol.Lighting =>
                        """{"request":"LIGHTING","result":"0","data":{"device":4}}""",
                    _ =>
                        $$$"""{"request":"{{{packet.Function}}}","result":"0","data":{}}"""
                };
                await WriteFramedPlainAsync(stream, packet.PacketId, reply, cancellationToken);
                return true;
            });

        RecordingLogger logger = new();
        await using AcerServiceClient client = new(
            logger,
            "127.0.0.1",
            server.Port,
            AcerAesConfig.Plaintext);

        AcerResponse fans = await client.InitializeAsync(AcerProtocol.SupportFanControl);
        AcerResponse devices = await client.QueryConnectedDevicesAsync();
        AcerResponse logo = await client.QueryLightingDeviceAsync(4);

        Assert.True(fans.IsSuccess);
        Assert.True(devices.IsSuccess);
        Assert.True(logo.IsSuccess);
        Assert.Equal(3, observed.Count);
        Assert.Equal(AcerProtocol.InitializationPacket, observed[0].PacketId);
        Assert.Equal("""{"Function":"SUPPORT_FAN_CONTROL"}""", observed[0].RawJson);
        Assert.Equal(AcerProtocol.ConnectedDevicePacket, observed[1].PacketId);
        Assert.Equal("""{"Function":"GET_CONNECTED_DEVICE"}""", observed[1].RawJson);
        Assert.Equal(AcerProtocol.QueryPacket, observed[2].PacketId);
        Assert.Equal("""{"Function":"LIGHTING","Parameter":{"device":4}}""", observed[2].RawJson);
    }

    [Fact]
    public async Task AesRuntimeFallbackLatchesPlaintextOnCryptographicException()
    {
        int encryptedReceived = 0;
        int plaintextReceived = 0;

        await using MockAcerServiceServer server = new(
            async (_, packet, stream, cancellationToken) =>
            {
                if (packet.IsEncrypted)
                {
                    Interlocked.Increment(ref encryptedReceived);
                    // Plaintext-only server replies in plaintext, triggering immediate AES decode failure.
                    await WriteFramedPlainAsync(
                        stream,
                        packet.PacketId,
                        """{"request":"OPERATING_MODE","result":"1"}""",
                        cancellationToken);
                    return false;
                }

                Interlocked.Increment(ref plaintextReceived);
                string reply = $$$"""{"request":"{{{packet.Function}}}","result":"0","data":{"mode":1}}""";
                await WriteFramedPlainAsync(stream, packet.PacketId, reply, cancellationToken);
                return true;
            },
            serverAesKey: null,
            acceptPlaintext: true);

        RecordingLogger logger = new();
        await using AcerServiceClient client = new(
            logger,
            "127.0.0.1",
            server.Port,
            AcerAesConfig.CreateForKey(TestAesKey));

        Assert.True(client.UsingAes);

        AcerResponse first = await client.QueryAsync(AcerProtocol.OperatingMode);
        Assert.True(first.IsSuccess);
        Assert.False(client.UsingAes);
        Assert.Equal(1, Volatile.Read(ref encryptedReceived));
        Assert.Equal(1, Volatile.Read(ref plaintextReceived));

        AcerResponse second = await client.QueryAsync(AcerProtocol.FanControl);
        Assert.True(second.IsSuccess);
        Assert.False(client.UsingAes);
        Assert.Equal(1, Volatile.Read(ref encryptedReceived));
        Assert.Equal(2, Volatile.Read(ref plaintextReceived));
    }

    [Fact]
    public async Task AesRuntimeFallbackLatchesPlaintextOnNonZeroAesResult()
    {
        int encryptedReceived = 0;
        int plaintextReceived = 0;

        await using MockAcerServiceServer server = new(
            async (_, packet, stream, cancellationToken) =>
            {
                if (packet.IsEncrypted)
                {
                    Interlocked.Increment(ref encryptedReceived);
                    byte[] encryptedError = AcerPacketCodec.Encode(
                        packet.PacketId,
                        """{"request":"OPERATING_MODE","result":"4"}""",
                        TestAesKey);
                    await stream.WriteAsync(encryptedError, cancellationToken);
                    await stream.FlushAsync(cancellationToken);
                    return true;
                }

                Interlocked.Increment(ref plaintextReceived);
                await WriteFramedPlainAsync(
                    stream,
                    packet.PacketId,
                    $$$"""{"request":"{{{packet.Function}}}","result":"0","data":{"mode":4}}""",
                    cancellationToken);
                return true;
            },
            serverAesKey: TestAesKey,
            acceptPlaintext: true);

        RecordingLogger logger = new();
        await using AcerServiceClient client = new(
            logger,
            "127.0.0.1",
            server.Port,
            AcerAesConfig.CreateForKey(TestAesKey));

        AcerResponse first = await client.QueryAsync(AcerProtocol.OperatingMode);
        Assert.True(first.IsSuccess);
        Assert.True(first.TryGetInt("mode", out int mode));
        Assert.Equal(4, mode);
        Assert.False(client.UsingAes);
        Assert.Equal(1, Volatile.Read(ref encryptedReceived));
        Assert.Equal(1, Volatile.Read(ref plaintextReceived));

        AcerResponse second = await client.QueryAsync(AcerProtocol.FanControl);
        Assert.True(second.IsSuccess);
        Assert.Equal(1, Volatile.Read(ref encryptedReceived));
        Assert.Equal(2, Volatile.Read(ref plaintextReceived));
    }

    [Fact]
    public async Task AesEncryptedChannelWithJwtAuthKeepsAesActiveOnLaterUnsupportedResult()
    {
        ManualClock clock = new(new DateTimeOffset(2030, 1, 15, 14, 3, 2, TimeSpan.FromHours(3)));
        int plaintextReceived = 0;

        await using MockAcerServiceServer server = new(
            async (connection, packet, stream, cancellationToken) =>
            {
                if (!packet.IsEncrypted)
                {
                    Interlocked.Increment(ref plaintextReceived);
                    return false;
                }

                string reply;
                if (string.Equals(packet.Function, AcerProtocol.RequestChallenge, StringComparison.Ordinal))
                {
                    connection.PendingNonce = "aes-nonce-001";
                    reply = """{"request":"Request_Challenge","result":"0","Nonce":"aes-nonce-001","Expire":120}""";
                }
                else if (string.Equals(packet.Function, AcerProtocol.Challenge, StringComparison.Ordinal))
                {
                    connection.Authenticated = true;
                    reply = """{"request":"Challenge","result":"0"}""";
                }
                else if (!connection.Authenticated)
                {
                    reply = $$"""{"request":"{{packet.Function}}","result":"5"}""";
                }
                else if (string.Equals(packet.Function, AcerProtocol.PanelDfrMode, StringComparison.Ordinal))
                {
                    reply = """{"request":"PANEL_DFR_MODE","result":"3"}""";
                }
                else
                {
                    reply = $$$"""{"request":"{{{packet.Function}}}","result":"0","data":{"mode":1}}""";
                }

                byte[] encoded = AcerPacketCodec.Encode(packet.PacketId, reply, TestAesKey);
                await stream.WriteAsync(encoded, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                return true;
            },
            serverAesKey: TestAesKey,
            acceptPlaintext: false);

        RecordingLogger logger = new();
        await using AcerServiceClient client = new(
            logger,
            "127.0.0.1",
            server.Port,
            AcerAesConfig.CreateForKey(TestAesKey),
            () => TestModel,
            () => clock.Now);

        AcerResponse operating = await client.QueryAsync(AcerProtocol.OperatingMode);
        AcerResponse unsupported = await client.QueryAsync(AcerProtocol.PanelDfrMode);

        Assert.True(operating.IsSuccess);
        Assert.False(unsupported.IsSuccess);
        Assert.Equal(3, unsupported.Result);
        Assert.True(client.UsingAes);
        Assert.Equal(AcerServiceAuthMode.Required, client.CurrentAuthMode);
        Assert.Equal(0, Volatile.Read(ref plaintextReceived));
    }

    [Fact]
    public async Task SetAsyncWithCustomReadTimeoutResetsSocketAndAllowsSubsequentQuery()
    {
        int connectionIndex = 0;

        await using MockAcerServiceServer server = new(
            async (_, packet, stream, cancellationToken) =>
            {
                if (packet.PacketId == AcerProtocol.SetPacket &&
                    string.Equals(packet.Function, AcerProtocol.Backlight30s, StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref connectionIndex);
                    // Simulate AASSvc build that applies BACKLIGHT_30S without sending a reply.
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                    }

                    return false;
                }

                await WriteFramedPlainAsync(
                    stream,
                    packet.PacketId,
                    """{"request":"BACKLIGHT_30S","result":"0","data":{"status":1}}""",
                    cancellationToken);
                return true;
            });

        RecordingLogger logger = new();
        await using AcerServiceClient client = new(
            logger,
            "127.0.0.1",
            server.Port,
            AcerAesConfig.Plaintext);

        await Assert.ThrowsAsync<TimeoutException>(() =>
            client.SetAsync(
                AcerProtocol.Backlight30s,
                new JsonObject { ["status"] = 1 },
                readTimeoutMs: 200));

        Assert.Equal(1, Volatile.Read(ref connectionIndex));

        AcerResponse verify = await client.QueryAsync(AcerProtocol.Backlight30s);
        Assert.True(verify.IsSuccess);
        Assert.True(verify.TryGetInt("status", out int status));
        Assert.Equal(1, status);
    }

    [Fact]
    public async Task IsPortListeningReflectsListenerLifecycle()
    {
        MockAcerServiceServer server = new((_, _, _, _) => Task.FromResult(false));
        int port = server.Port;

        RecordingLogger logger = new();
        await using AcerServiceClient client = new(
            logger,
            "127.0.0.1",
            port,
            AcerAesConfig.Plaintext);

        Assert.True(client.IsPortListening());

        await server.DisposeAsync();

        Assert.False(client.IsPortListening());
    }

    [Fact]
    public async Task Result5AfterNotRequiredTransitionsToRequiredAndAuthenticates()
    {
        ManualClock clock = new(new DateTimeOffset(2030, 1, 15, 14, 3, 2, TimeSpan.FromHours(3)));
        int challengeRequests = 0;

        await using MockAcerServiceServer server = new(
            async (connection, packet, stream, cancellationToken) =>
            {
                if (packet.PacketId == AcerProtocol.InitializationPacket &&
                    string.Equals(packet.Function, AcerProtocol.SupportLcdOverdrive, StringComparison.Ordinal))
                {
                    await WriteFramedPlainAsync(
                        stream,
                        packet.PacketId,
                        """{"request":"SUPPORT_LCD_OVERDRIVE","result":"0","data":[1]}""",
                        cancellationToken);
                    return true;
                }

                if (packet.PacketId == AcerProtocol.InitializationPacket &&
                    string.Equals(packet.Function, AcerProtocol.RequestChallenge, StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref challengeRequests);
                    connection.PendingNonce = "late-auth-nonce";
                    await WriteFramedPlainAsync(
                        stream,
                        packet.PacketId,
                        """{"request":"Request_Challenge","result":"0","Nonce":"late-auth-nonce","Expire":60}""",
                        cancellationToken);
                    return true;
                }

                if (packet.PacketId == AcerProtocol.InitializationPacket &&
                    string.Equals(packet.Function, AcerProtocol.Challenge, StringComparison.Ordinal))
                {
                    connection.Authenticated = true;
                    connection.ExpiresAt = clock.Now.AddSeconds(60);
                    await WriteFramedPlainAsync(
                        stream,
                        packet.PacketId,
                        """{"request":"Challenge","result":"0"}""",
                        cancellationToken);
                    return true;
                }

                if (!connection.Authenticated)
                {
                    await WriteFramedPlainAsync(
                        stream,
                        packet.PacketId,
                        $$"""{"request":"{{packet.Function}}","result":"5"}""",
                        cancellationToken);
                    return true;
                }

                await WriteFramedPlainAsync(
                    stream,
                    packet.PacketId,
                    $$$"""{"request":"{{{packet.Function}}}","result":"0","data":{"mode":1}}""",
                    cancellationToken);
                return true;
            });

        RecordingLogger logger = new();
        await using AcerServiceClient client = new(
            logger,
            "127.0.0.1",
            server.Port,
            AcerAesConfig.Plaintext,
            () => TestModel,
            () => clock.Now);

        AcerResponse initial = await client.InitializeAsync(AcerProtocol.SupportLcdOverdrive);
        Assert.True(initial.IsSuccess);
        Assert.Equal(AcerServiceAuthMode.NotRequired, client.CurrentAuthMode);

        AcerResponse operating = await client.QueryAsync(AcerProtocol.OperatingMode);
        Assert.True(operating.IsSuccess);
        Assert.Equal(AcerServiceAuthMode.Required, client.CurrentAuthMode);
        Assert.Equal(1, Volatile.Read(ref challengeRequests));
    }

    [Fact]
    public async Task ProactiveAuthFollowedByResult5DoesNotReauthenticateOrReplaySetWrite()
    {
        ManualClock clock = new(new DateTimeOffset(2030, 1, 15, 14, 3, 2, TimeSpan.FromHours(3)));
        int challengeRequests = 0;
        int setCommands = 0;

        await using MockAcerServiceServer server = new(
            async (connection, packet, stream, cancellationToken) =>
            {
                if (packet.PacketId == AcerProtocol.InitializationPacket &&
                    string.Equals(packet.Function, AcerProtocol.RequestChallenge, StringComparison.Ordinal))
                {
                    int sequence = Interlocked.Increment(ref challengeRequests);
                    connection.PendingNonce = $"proactive-nonce-{sequence:D3}";
                    string reply =
                        $$"""{"request":"Request_Challenge","result":"0","Nonce":"{{connection.PendingNonce}}","Expire":60}""";
                    await WriteFramedPlainAsync(stream, packet.PacketId, reply, cancellationToken);
                    return true;
                }

                if (packet.PacketId == AcerProtocol.InitializationPacket &&
                    string.Equals(packet.Function, AcerProtocol.Challenge, StringComparison.Ordinal))
                {
                    connection.Authenticated = true;
                    connection.ExpiresAt = clock.Now.AddSeconds(60);
                    await WriteFramedPlainAsync(
                        stream,
                        packet.PacketId,
                        """{"request":"Challenge","result":"0"}""",
                        cancellationToken);
                    return true;
                }

                if (!connection.Authenticated)
                {
                    await WriteFramedPlainAsync(
                        stream,
                        packet.PacketId,
                        $$"""{"request":"{{packet.Function}}","result":"5"}""",
                        cancellationToken);
                    return true;
                }

                if (packet.PacketId == AcerProtocol.SetPacket)
                {
                    Interlocked.Increment(ref setCommands);
                    await WriteFramedPlainAsync(
                        stream,
                        packet.PacketId,
                        $$"""{"request":"{{packet.Function}}","result":"5"}""",
                        cancellationToken);
                    return true;
                }

                await WriteFramedPlainAsync(
                    stream,
                    packet.PacketId,
                    $$$"""{"request":"{{{packet.Function}}}","result":"0","data":{"mode":1}}""",
                    cancellationToken);
                return true;
            });

        RecordingLogger logger = new();
        await using AcerServiceClient client = new(
            logger,
            "127.0.0.1",
            server.Port,
            AcerAesConfig.Plaintext,
            () => TestModel,
            () => clock.Now);

        AcerResponse initial = await client.QueryAsync(AcerProtocol.OperatingMode);
        Assert.True(initial.IsSuccess);
        Assert.Equal(AcerServiceAuthMode.Required, client.CurrentAuthMode);
        Assert.Equal(1, Volatile.Read(ref challengeRequests));

        // Advance within 5s of expiry so proactive auth runs during the SetAsync call.
        clock.Advance(TimeSpan.FromSeconds(56));
        AcerResponse rejectedSet = await client.SetAsync(
            AcerProtocol.OperatingMode,
            new JsonObject { ["mode"] = 4 });

        Assert.False(rejectedSet.IsSuccess);
        Assert.Equal(5, rejectedSet.Result);
        Assert.Equal(2, Volatile.Read(ref challengeRequests));
        Assert.Equal(1, Volatile.Read(ref setCommands));
    }

    [Fact]
    public async Task QueryConnectedDevicesWithCustomReadTimeoutFailsPromptlyWithoutRetry()
    {
        int connectedDeviceRequests = 0;

        await using MockAcerServiceServer server = new(
            async (_, packet, stream, cancellationToken) =>
            {
                if (packet.PacketId == AcerProtocol.ConnectedDevicePacket)
                {
                    Interlocked.Increment(ref connectedDeviceRequests);
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                    }

                    return false;
                }

                await WriteFramedPlainAsync(
                    stream,
                    packet.PacketId,
                    """{"request":"OPERATING_MODE","result":"0","data":{"mode":1}}""",
                    cancellationToken);
                return true;
            });

        RecordingLogger logger = new();
        await using AcerServiceClient client = new(
            logger,
            "127.0.0.1",
            server.Port,
            AcerAesConfig.Plaintext);

        await Assert.ThrowsAsync<TimeoutException>(() =>
            client.QueryConnectedDevicesAsync(readTimeoutMs: 200));
        Assert.Equal(1, Volatile.Read(ref connectedDeviceRequests));

        AcerResponse subsequent = await client.QueryAsync(AcerProtocol.OperatingMode);
        Assert.True(subsequent.IsSuccess);
    }

    [Fact]
    public async Task ReadBufferStartsSmallGrowsLazilyForLargeResponsesAndReleasesOnReset()
    {
        string largePayload = new('A', 20 * 1024);

        await using MockAcerServiceServer server = new(
            async (_, packet, stream, cancellationToken) =>
            {
                if (packet.PacketId == AcerProtocol.ConnectedDevicePacket)
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                    }

                    return false;
                }

                string reply = packet.Function switch
                {
                    AcerProtocol.OperatingMode =>
                        """{"request":"OPERATING_MODE","result":"0","data":{"mode":1}}""",
                    AcerProtocol.GetLightingEffectCapability =>
                        $$$"""{"request":"GET_LIGHTING_EFFECT_CAPABILITY","result":"0","data":{"blob":"{{{largePayload}}}"}}""",
                    _ =>
                        $$$"""{"request":"{{{packet.Function}}}","result":"0","data":{}}"""
                };
                await WriteFramedPlainAsync(stream, packet.PacketId, reply, cancellationToken);
                return true;
            });

        RecordingLogger logger = new();
        await using AcerServiceClient client = new(
            logger,
            "127.0.0.1",
            server.Port,
            AcerAesConfig.Plaintext);

        AcerResponse small = await client.QueryAsync(AcerProtocol.OperatingMode);
        Assert.True(small.IsSuccess);
        Assert.Equal(AcerServiceClient.InitialReadBufferBytes, client.ReadBufferCapacity);

        AcerResponse large = await client.QueryLightingEffectsAsync();
        Assert.True(large.IsSuccess);
        Assert.True(client.ReadBufferCapacity >= largePayload.Length);
        Assert.True(client.ReadBufferCapacity > AcerServiceClient.InitialReadBufferBytes);

        // A timeout resets the connection and releases the oversized buffer.
        await Assert.ThrowsAsync<TimeoutException>(() =>
            client.QueryConnectedDevicesAsync(readTimeoutMs: 150));
        Assert.Equal(0, client.ReadBufferCapacity);

        AcerResponse afterReset = await client.QueryAsync(AcerProtocol.OperatingMode);
        Assert.True(afterReset.IsSuccess);
        Assert.Equal(AcerServiceClient.InitialReadBufferBytes, client.ReadBufferCapacity);
    }

    [Fact]
    public async Task EncryptedClientReusesSingleAesInstanceAndDisposesOnFallbackAndDispose()
    {
        await using MockAcerServiceServer aesServer = new(
            async (_, packet, stream, cancellationToken) =>
            {
                if (!packet.IsEncrypted)
                {
                    return false;
                }

                string reply = $$$"""{"request":"{{{packet.Function}}}","result":"0","data":{"mode":1}}""";
                byte[] encoded = AcerPacketCodec.Encode(packet.PacketId, reply, TestAesKey);
                await stream.WriteAsync(encoded, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                return true;
            },
            serverAesKey: TestAesKey,
            acceptPlaintext: false);

        RecordingLogger logger = new();
        AcerServiceClient aesClient = new(
            logger,
            "127.0.0.1",
            aesServer.Port,
            AcerAesConfig.CreateForKey(TestAesKey));

        Assert.Equal(1, aesClient.AesInstanceCreationCount);
        Assert.True(aesClient.HasActiveAesInstance);

        for (int index = 0; index < 4; index++)
        {
            AcerResponse response = await aesClient.QueryAsync(AcerProtocol.OperatingMode);
            Assert.True(response.IsSuccess);
        }

        Assert.Equal(1, aesClient.AesInstanceCreationCount);
        Assert.True(aesClient.HasActiveAesInstance);

        await aesClient.DisposeAsync();
        Assert.False(aesClient.HasActiveAesInstance);
        Assert.False(aesClient.UsingAes);

        await using MockAcerServiceServer plaintextServer = new(
            async (_, packet, stream, cancellationToken) =>
            {
                if (packet.IsEncrypted)
                {
                    await WriteFramedPlainAsync(
                        stream,
                        packet.PacketId,
                        """{"request":"OPERATING_MODE","result":"1"}""",
                        cancellationToken);
                    return false;
                }

                await WriteFramedPlainAsync(
                    stream,
                    packet.PacketId,
                    """{"request":"OPERATING_MODE","result":"0","data":{"mode":1}}""",
                    cancellationToken);
                return true;
            },
            serverAesKey: null,
            acceptPlaintext: true);

        await using AcerServiceClient fallbackClient = new(
            logger,
            "127.0.0.1",
            plaintextServer.Port,
            AcerAesConfig.CreateForKey(TestAesKey));

        Assert.Equal(1, fallbackClient.AesInstanceCreationCount);
        Assert.True(fallbackClient.HasActiveAesInstance);

        AcerResponse fallback = await fallbackClient.QueryAsync(AcerProtocol.OperatingMode);
        Assert.True(fallback.IsSuccess);
        Assert.False(fallbackClient.UsingAes);
        Assert.False(fallbackClient.HasActiveAesInstance);
        Assert.Equal(1, fallbackClient.AesInstanceCreationCount);
    }

    [Theory]
    [InlineData("{}", true)]
    [InlineData("{\"request\":\"OPERATING_MODE\",\"result\":\"0\",\"data\":{\"mode\":1}}", true)]
    [InlineData("{\"nested\":{\"arr\":[1,true,null,\"ok\"]}}  \r\n\t", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("[1,2,3]", false)]
    [InlineData("\"string\"", false)]
    [InlineData("123", false)]
    [InlineData("{\"truncated\":1", false)]
    [InlineData("{}{}", false)]
    [InlineData("{} 123", false)]
    [InlineData("{} trailing", false)]
    [InlineData("{}\0", false)]
    [InlineData("{\"broken\":}", false)]
    public void IsValidJsonObjectValidatesObjectsWithoutAcceptingTrailingTokens(
        string json,
        bool expected)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json);

        Assert.Equal(expected, AcerServiceClient.IsValidJsonObject(bytes));
    }

    private static async Task WriteFramedPlainAsync(
        NetworkStream stream,
        uint packetId,
        string json,
        CancellationToken cancellationToken)
    {
        byte[] packet = AcerPacketCodec.Encode(packetId, json);
        await stream.WriteAsync(packet, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private sealed class ManualClock
    {
        private DateTimeOffset _now;

        public ManualClock(DateTimeOffset initial)
        {
            _now = initial;
        }

        public DateTimeOffset Now => _now;

        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    private sealed class MockConnectionState
    {
        public bool Authenticated { get; set; }

        public string? PendingNonce { get; set; }

        public DateTimeOffset ExpiresAt { get; set; } = DateTimeOffset.MinValue;
    }

    private sealed record ReceivedPacket(
        uint PacketId,
        bool IsEncrypted,
        string RawJson,
        string Function);

    private sealed class MockAcerServiceServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly Func<MockConnectionState, ReceivedPacket, NetworkStream, CancellationToken, Task<bool>> _handler;
        private readonly byte[]? _serverAesKey;
        private readonly bool _acceptPlaintext;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptLoop;
        private int _connectionCount;
        private int _packetCount;

        public MockAcerServiceServer(
            Func<MockConnectionState, ReceivedPacket, NetworkStream, CancellationToken, Task<bool>> handler,
            byte[]? serverAesKey = null,
            bool acceptPlaintext = true)
        {
            _handler = handler;
            _serverAesKey = serverAesKey;
            _acceptPlaintext = acceptPlaintext;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token), CancellationToken.None);
        }

        public int Port { get; }

        public int ConnectionCount => Volatile.Read(ref _connectionCount);

        public int PacketCount => Volatile.Read(ref _packetCount);

        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync().ConfigureAwait(false);
            _listener.Stop();
            try
            {
                await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
            }

            _cts.Dispose();
        }

        private async Task AcceptLoopAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    break;
                }

                Interlocked.Increment(ref _connectionCount);
                _ = Task.Run(() => HandleClientAsync(client, cancellationToken), CancellationToken.None);
            }
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
        {
            try
            {
                await using NetworkStream stream = client.GetStream();
                MockConnectionState state = new();
                while (!cancellationToken.IsCancellationRequested)
                {
                    ReceivedPacket? packet = await ReadPacketAsync(stream, cancellationToken)
                        .ConfigureAwait(false);
                    if (packet is null)
                    {
                        break;
                    }

                    Interlocked.Increment(ref _packetCount);
                    bool keepOpen = await _handler(state, packet, stream, cancellationToken)
                        .ConfigureAwait(false);
                    if (!keepOpen)
                    {
                        break;
                    }
                }
            }
            finally
            {
                client.Dispose();
            }
        }

        private async Task<ReceivedPacket?> ReadPacketAsync(
            NetworkStream stream,
            CancellationToken cancellationToken)
        {
            byte[] buffer = new byte[16 * 1024];
            int total = 0;
            while (total < buffer.Length)
            {
                int read;
                try
                {
                    read = await stream.ReadAsync(
                        buffer.AsMemory(total, buffer.Length - total),
                        cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    return null;
                }

                if (read == 0)
                {
                    return null;
                }

                total += read;
                if (total < 9)
                {
                    continue;
                }

                if (!buffer.AsSpan(0, 4).SequenceEqual("ACER"u8))
                {
                    return null;
                }

                uint packetId = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(4, 4));
                ReadOnlySpan<byte> payload = buffer.AsSpan(8, total - 8);

                if (payload[0] == (byte)'{')
                {
                    string raw = Encoding.UTF8.GetString(payload).TrimEnd('\0');
                    if (TryExtractFunction(raw, out string function))
                    {
                        return new ReceivedPacket(packetId, IsEncrypted: false, raw, function);
                    }

                    continue;
                }

                if (_serverAesKey is not null && payload.Length >= 16 && payload.Length % 16 == 0)
                {
                    try
                    {
                        string raw = AcerPacketCodec.Decode(buffer.AsSpan(0, total), _serverAesKey);
                        if (TryExtractFunction(raw, out string function))
                        {
                            return new ReceivedPacket(packetId, IsEncrypted: true, raw, function);
                        }
                    }
                    catch
                    {
                    }
                }

                if (_acceptPlaintext && _serverAesKey is null && payload.Length >= 16)
                {
                    return new ReceivedPacket(packetId, IsEncrypted: true, string.Empty, string.Empty);
                }
            }

            return null;
        }

        private static bool TryExtractFunction(string raw, out string function)
        {
            function = string.Empty;
            try
            {
                using JsonDocument document = JsonDocument.Parse(raw);
                if (document.RootElement.ValueKind == JsonValueKind.Object &&
                    document.RootElement.TryGetProperty("Function", out JsonElement element) &&
                    element.ValueKind == JsonValueKind.String)
                {
                    function = element.GetString() ?? string.Empty;
                    return true;
                }

                return false;
            }
            catch (JsonException)
            {
                return false;
            }
        }
    }

    private sealed class RecordingLogger : IAppLogger
    {
        private readonly object _sync = new();
        private readonly List<string> _messages = [];

        public string LogDirectory => string.Empty;

        public IReadOnlyList<string> Messages
        {
            get
            {
                lock (_sync)
                {
                    return _messages.ToArray();
                }
            }
        }

        public void Info(string message)
        {
            lock (_sync)
            {
                _messages.Add(message);
            }
        }

        public void LogError(string message, Exception? exception = null)
        {
            lock (_sync)
            {
                _messages.Add(exception is null ? message : $"{message}: {exception.Message}");
            }
        }

        public void Dispose()
        {
        }
    }
}
