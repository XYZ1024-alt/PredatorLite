using System.Globalization;
using System.Net.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PredatorLite.Core.Abstractions;
using PredatorLite.Platform.Windows.Acer;

namespace PredatorLite.Tests;

public sealed class AcerCareCenterClientTests
{
    private const string LiveCapturedGoldenHandshakeResponse =
        "l6bNwzMCXklbG39DV6M/szNBzpkl57IGwcAO1XO4kcydjaDmqQbwq09WKyg0wgphS1XAyYsBiggAYavHUY+wMQ==";

    [Fact]
    public void ExpectedHandshakeResponseMatchesLiveCapturedGoldenVector()
    {
        Assert.Equal(
            LiveCapturedGoldenHandshakeResponse,
            AcerCareCenterClient.ComputeExpectedHandshakeResponse());
    }

    [Fact]
    public void CreateAuthenticationPacketJsonEncryptsHandshakePayloadWithClientKey()
    {
        string packetJson = AcerCareCenterClient.CreateAuthenticationPacketJson("session-auth-1");

        using JsonDocument packetDoc = JsonDocument.Parse(packetJson);
        JsonElement root = packetDoc.RootElement;
        Assert.Equal(1, root.GetProperty("PacketType").GetInt32());
        Assert.Equal(1, root.GetProperty("Version").GetInt32());
        Assert.Equal("session-auth-1", root.GetProperty("Session").GetString());

        string? encryptedData = root.GetProperty("Data").GetString();
        Assert.NotNull(encryptedData);
        Assert.False(string.IsNullOrWhiteSpace(encryptedData));

        string decryptedPayload = DecryptFromBase64(encryptedData, AcerCareCenterClient.ClientKey);
        using JsonDocument payloadDoc = JsonDocument.Parse(decryptedPayload);
        Assert.Equal(
            AcerCareCenterClient.HandshakeQuestion,
            payloadDoc.RootElement.GetProperty("Question").GetString());
        Assert.Equal(
            AcerCareCenterClient.ServerKey,
            payloadDoc.RootElement.GetProperty("Key").GetString());
    }

    [Theory]
    [InlineData(
        "{\"PacketType\":1,\"Version\":1,\"Session\":\"s1\",\"Data\":\"" +
        LiveCapturedGoldenHandshakeResponse + "\"}",
        true)]
    [InlineData(
        "{\"PacketType\":3,\"Version\":1,\"Session\":\"s1\",\"Data\":\"" +
        LiveCapturedGoldenHandshakeResponse + "\"}",
        false)]
    [InlineData(
        "{\"PacketType\":9,\"Version\":1,\"Session\":\"s1\",\"ErrorCode\":500}",
        false)]
    [InlineData(
        "{\"PacketType\":1,\"Version\":1,\"Session\":\"s1\",\"Data\":\"wrong-ciphertext\"}",
        false)]
    [InlineData("{\"PacketType\":1,\"Version\":1,\"Session\":\"s1\"}", false)]
    [InlineData("{not-json", false)]
    public void ValidateHandshakeAcceptsGoldenResponseAndRejectsInvalidFrames(
        string message,
        bool expected)
    {
        Assert.Equal(expected, AcerCareCenterClient.ValidateHandshake(message));
    }

    [Theory]
    [InlineData(0, true, true)]
    [InlineData(1, true, false)]
    [InlineData(2, true, false)]
    [InlineData(-1, false, false)]
    [InlineData(3, false, false)]
    [InlineData(null, false, false)]
    public void TryMapChargeLimitValueAppliesInvertedMapping(
        int? wireValue,
        bool expectedValid,
        bool expectedEnabled)
    {
        bool valid = AcerCareCenterClient.TryMapChargeLimitValue(wireValue, out bool enabled);

        Assert.Equal(expectedValid, valid);
        Assert.Equal(expectedEnabled, enabled);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public void ToWireChargeLimitValueUsesInvertedValues(bool enabled, int expectedWireValue)
    {
        Assert.Equal(expectedWireValue, AcerCareCenterClient.ToWireChargeLimitValue(enabled));
    }

    [Fact]
    public void ParseCommandFrameClassifiesResponseErrorAndUnsolicitedFrames()
    {
        CareCenterFrameResult notify = AcerCareCenterClient.ParseCommandFrame(
            """{"PacketType":4,"Action":"Notify","Command":"BatteryStatus"}""",
            "session-a");
        CareCenterFrameResult otherSession = AcerCareCenterClient.ParseCommandFrame(
            """{"PacketType":3,"Session":"session-b","Result":{"Value":0}}""",
            "session-a");
        CareCenterFrameResult numericValue = AcerCareCenterClient.ParseCommandFrame(
            """{"PacketType":3,"Session":"SESSION-A","Result":{"Value":0}}""",
            "session-a");
        CareCenterFrameResult stringValue = AcerCareCenterClient.ParseCommandFrame(
            """{"PacketType":3,"Session":"session-a","Result":{"Value":"1"}}""",
            "session-a");
        CareCenterFrameResult errorFrame = AcerCareCenterClient.ParseCommandFrame(
            """{"PacketType":9,"Session":"session-a","ErrorCode":403}""",
            "session-a");
        CareCenterFrameResult malformedFrame = AcerCareCenterClient.ParseCommandFrame(
            "{truncated",
            "session-a");

        Assert.Equal(CareCenterFrameKind.Ignore, notify.Kind);
        Assert.Equal(CareCenterFrameKind.Ignore, otherSession.Kind);
        Assert.Equal(CareCenterFrameKind.Response, numericValue.Kind);
        Assert.Equal(0, numericValue.Value);
        Assert.Equal(CareCenterFrameKind.Response, stringValue.Kind);
        Assert.Equal(1, stringValue.Value);
        Assert.Equal(CareCenterFrameKind.Error, errorFrame.Kind);
        Assert.Equal("403", errorFrame.ErrorCode);
        Assert.Equal(CareCenterFrameKind.Error, malformedFrame.Kind);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(99, null)]
    public async Task GetChargeLimitEnabledAsyncSkipsUnsolicitedFramesAndMapsInvertedValues(
        int wireValue,
        bool? expectedEnabled)
    {
        Queue<string> sessionIds = new(["session-auth", "session-get"]);
        FakeCareCenterTransport transport = new(
            [
                """{"PacketType":4,"Action":"Notify","Command":"Heartbeat"}""",
                CreateValidHandshakeFrame("session-auth"),
                """{"PacketType":4,"Action":"Notify","Command":"StatusChanged"}""",
                """{"PacketType":3,"Session":"other-session","Result":{"Value":1}}""",
                CreateValueResponseFrame("session-get", wireValue)
            ]);
        using RecordingLogger logger = new();
        AcerCareCenterClient client = new(
            logger,
            () => transport,
            sessionIds.Dequeue);

        bool? result = await client.GetChargeLimitEnabledAsync();

        Assert.Equal(expectedEnabled, result);
        Assert.Equal(AcerCareCenterClient.DefaultEndpoint, transport.ConnectedEndpoint);
        Assert.True(transport.Closed);
        Assert.True(transport.Disposed);
        Assert.Equal(2, transport.SentMessages.Count);
        AssertDoesNotLogKeys(logger.Messages);

        using JsonDocument getDoc = JsonDocument.Parse(transport.SentMessages[1]);
        Assert.Equal(2, getDoc.RootElement.GetProperty("PacketType").GetInt32());
        Assert.Equal(1, getDoc.RootElement.GetProperty("Version").GetInt32());
        Assert.Equal("session-get", getDoc.RootElement.GetProperty("Session").GetString());
        Assert.Equal("BatteryHealthy", getDoc.RootElement.GetProperty("Command").GetString());
        Assert.Equal("Get", getDoc.RootElement.GetProperty("Action").GetString());
    }

    [Fact]
    public async Task GetChargeLimitEnabledAsyncReturnsNullOnPacketType9Error()
    {
        Queue<string> sessionIds = new(["session-auth", "session-get"]);
        FakeCareCenterTransport transport = new(
            [
                CreateValidHandshakeFrame("session-auth"),
                """{"PacketType":9,"Session":"session-get","ErrorCode":"AccessDenied"}"""
            ]);
        using RecordingLogger logger = new();
        AcerCareCenterClient client = new(
            logger,
            () => transport,
            sessionIds.Dequeue);

        bool? result = await client.GetChargeLimitEnabledAsync();

        Assert.Null(result);
        Assert.True(transport.Closed);
        Assert.True(transport.Disposed);
        Assert.NotEmpty(logger.Messages);
        AssertDoesNotLogKeys(logger.Messages);
    }

    [Fact]
    public async Task GetChargeLimitEnabledAsyncReturnsNullWhenHandshakeIsRejected()
    {
        Queue<string> sessionIds = new(["session-auth", "session-get"]);
        FakeCareCenterTransport transport = new(
            [
                """{"PacketType":1,"Version":1,"Session":"session-auth","Data":"invalid-handshake"}"""
            ]);
        using RecordingLogger logger = new();
        AcerCareCenterClient client = new(
            logger,
            () => transport,
            sessionIds.Dequeue);

        bool? result = await client.GetChargeLimitEnabledAsync();

        Assert.Null(result);
        Assert.Single(transport.SentMessages);
        Assert.True(transport.Closed);
        Assert.True(transport.Disposed);
        Assert.NotEmpty(logger.Messages);
        AssertDoesNotLogKeys(logger.Messages);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task SetChargeLimitEnabledAsyncSendsInvertedParamAndVerifiesReadBack(
        bool enabled,
        int expectedWireValue)
    {
        Queue<string> sessionIds = new(["session-auth", "session-set", "session-get"]);
        FakeCareCenterTransport transport = new(
            [
                CreateValidHandshakeFrame("session-auth"),
                """{"PacketType":4,"Action":"Notify","Command":"StatusChanged"}""",
                """{"PacketType":3,"Session":"unrelated","Result":{"Value":2}}""",
                """{"PacketType":3,"Session":"session-set","Result":{}}""",
                """{"PacketType":4,"Action":"Notify","Command":"BatteryHealthy"}""",
                CreateValueResponseFrame("session-get", expectedWireValue)
            ]);
        using RecordingLogger logger = new();
        AcerCareCenterClient client = new(
            logger,
            () => transport,
            sessionIds.Dequeue);

        bool applied = await client.SetChargeLimitEnabledAsync(enabled);

        Assert.True(applied);
        Assert.True(transport.Closed);
        Assert.True(transport.Disposed);
        Assert.Equal(3, transport.SentMessages.Count);
        AssertDoesNotLogKeys(logger.Messages);

        using JsonDocument setDoc = JsonDocument.Parse(transport.SentMessages[1]);
        Assert.Equal(2, setDoc.RootElement.GetProperty("PacketType").GetInt32());
        Assert.Equal(1, setDoc.RootElement.GetProperty("Version").GetInt32());
        Assert.Equal("session-set", setDoc.RootElement.GetProperty("Session").GetString());
        Assert.Equal("BatteryHealthy", setDoc.RootElement.GetProperty("Command").GetString());
        Assert.Equal("Set", setDoc.RootElement.GetProperty("Action").GetString());
        Assert.Equal(expectedWireValue, setDoc.RootElement.GetProperty("Param1").GetInt32());

        using JsonDocument getDoc = JsonDocument.Parse(transport.SentMessages[2]);
        Assert.Equal("session-get", getDoc.RootElement.GetProperty("Session").GetString());
        Assert.Equal("BatteryHealthy", getDoc.RootElement.GetProperty("Command").GetString());
        Assert.Equal("Get", getDoc.RootElement.GetProperty("Action").GetString());
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    [InlineData(false, 2)]
    public async Task SetChargeLimitEnabledAsyncReturnsFalseWhenReadBackMismatches(
        bool enabled,
        int readBackWireValue)
    {
        Queue<string> sessionIds = new(["session-auth", "session-set", "session-get"]);
        FakeCareCenterTransport transport = new(
            [
                CreateValidHandshakeFrame("session-auth"),
                """{"PacketType":3,"Session":"session-set","Result":{}}""",
                CreateValueResponseFrame("session-get", readBackWireValue)
            ]);
        using RecordingLogger logger = new();
        AcerCareCenterClient client = new(
            logger,
            () => transport,
            sessionIds.Dequeue);

        bool applied = await client.SetChargeLimitEnabledAsync(enabled);

        Assert.False(applied);
        Assert.Equal(3, transport.SentMessages.Count);
        Assert.True(transport.Closed);
        Assert.True(transport.Disposed);
        Assert.NotEmpty(logger.Messages);
        AssertDoesNotLogKeys(logger.Messages);
    }

    [Fact]
    public async Task SetChargeLimitEnabledAsyncStopsWithoutReadBackOnSetError()
    {
        Queue<string> sessionIds = new(["session-auth", "session-set", "session-get"]);
        FakeCareCenterTransport transport = new(
            [
                CreateValidHandshakeFrame("session-auth"),
                """{"PacketType":9,"Session":"session-set","ErrorCode":1001}"""
            ]);
        using RecordingLogger logger = new();
        AcerCareCenterClient client = new(
            logger,
            () => transport,
            sessionIds.Dequeue);

        bool applied = await client.SetChargeLimitEnabledAsync(true);

        Assert.False(applied);
        Assert.Equal(2, transport.SentMessages.Count);
        Assert.True(transport.Closed);
        Assert.True(transport.Disposed);
        Assert.NotEmpty(logger.Messages);
        AssertDoesNotLogKeys(logger.Messages);
    }

    [Fact]
    public async Task SetChargeLimitEnabledAsyncReturnsFalseWhenReadBackReturnsError()
    {
        Queue<string> sessionIds = new(["session-auth", "session-set", "session-get"]);
        FakeCareCenterTransport transport = new(
            [
                CreateValidHandshakeFrame("session-auth"),
                """{"PacketType":3,"Session":"session-set","Result":{}}""",
                """{"PacketType":9,"Session":"session-get","ErrorCode":1002}"""
            ]);
        using RecordingLogger logger = new();
        AcerCareCenterClient client = new(
            logger,
            () => transport,
            sessionIds.Dequeue);

        bool applied = await client.SetChargeLimitEnabledAsync(true);

        Assert.False(applied);
        Assert.Equal(3, transport.SentMessages.Count);
        Assert.True(transport.Closed);
        Assert.True(transport.Disposed);
        Assert.NotEmpty(logger.Messages);
        AssertDoesNotLogKeys(logger.Messages);
    }

    [Fact]
    public void ValidateLocalCertificateRejectsNullCertificate()
    {
        Assert.False(AcerCareCenterClient.ValidateLocalCertificate(
            sender: new object(),
            certificate: null,
            chain: null,
            sslPolicyErrors: SslPolicyErrors.None));
    }

    private static void AssertDoesNotLogKeys(IReadOnlyList<string> messages)
    {
        foreach (string message in messages)
        {
            Assert.DoesNotContain(AcerCareCenterClient.ClientKey, message, StringComparison.Ordinal);
            Assert.DoesNotContain(AcerCareCenterClient.ServerKey, message, StringComparison.Ordinal);
        }
    }

    private static string CreateValidHandshakeFrame(string session) =>
        $$"""{"PacketType":1,"Version":1,"Session":"{{session}}","Data":"{{LiveCapturedGoldenHandshakeResponse}}"}""";

    private static string CreateValueResponseFrame(string session, int value) =>
        "{\"PacketType\":3,\"Session\":\"" +
        session +
        "\",\"Result\":{\"Value\":" +
        value.ToString(CultureInfo.InvariantCulture) +
        "}}";

    private static string DecryptFromBase64(string base64, string key)
    {
        using Aes aes = Aes.Create();
        aes.Key = Encoding.UTF8.GetBytes(key);
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.PKCS7;
        using ICryptoTransform transform = aes.CreateDecryptor();
        byte[] cipher = Convert.FromBase64String(base64);
        byte[] plain = transform.TransformFinalBlock(cipher, 0, cipher.Length);
        return Encoding.UTF8.GetString(plain);
    }

    private sealed class FakeCareCenterTransport : ICareCenterTransport
    {
        private readonly Queue<string> _incomingFrames;

        public FakeCareCenterTransport(IEnumerable<string> incomingFrames)
        {
            _incomingFrames = new Queue<string>(incomingFrames);
        }

        public Uri? ConnectedEndpoint { get; private set; }

        public List<string> SentMessages { get; } = [];

        public bool Closed { get; private set; }

        public bool Disposed { get; private set; }

        public Task ConnectAsync(Uri endpoint, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ConnectedEndpoint = endpoint;
            return Task.CompletedTask;
        }

        public Task SendTextAsync(string message, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SentMessages.Add(message);
            return Task.CompletedTask;
        }

        public Task<string> ReceiveTextAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_incomingFrames.Count == 0)
            {
                throw new EndOfStreamException("No more scripted frames.");
            }

            return Task.FromResult(_incomingFrames.Dequeue());
        }

        public Task CloseAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Closed = true;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RecordingLogger : IAppLogger
    {
        public string LogDirectory => string.Empty;

        public List<string> Messages { get; } = [];

        public void Info(string message) => Messages.Add(message);

        public void LogError(string message, Exception? exception = null) => Messages.Add(message);

        public void Dispose()
        {
        }
    }
}
