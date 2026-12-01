using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using PredatorLite.Core.Abstractions;
using PredatorLite.Platform.Windows.Acer;

namespace PredatorLite.Tests;

public sealed class AcerSystemMonitorClientTests
{
    [Theory]
    [InlineData("0")]
    [InlineData(0)]
    public void ParseResponseAcceptsStringAndNumericSuccessResults(object result)
    {
        string json = $$"""
            {
              "result": {{JsonSerializer.Serialize(result)}},
              "request": "GET_MONITOR_DATA",
              "data": {
                "CPU_TEMPERATURE": 72,
                "GPU1_TEMPERATURE": "57",
                "CPU_FANSPEED": 3816,
                "GPU1_FANSPEED": "3871",
                "CPU_USAGE": 14.5,
                "GPU1_USAGE": 5,
                "CPU_FREQUENCY": 3044.9,
                "CPU_MAX_FREQUENCY": 5000,
                "GPU1_FREQUENCY": 345,
                "GPU1_MAX_FREQUENCY": 3195,
                "RAM_TOTAL": 32768,
                "RAM_USAGE": 50
              }
            }
            """;

        AcerMonitorTelemetry telemetry = AcerSystemMonitorClient.ParseResponse(json);

        Assert.Equal(72, telemetry.CpuTemperatureC);
        Assert.Equal(57, telemetry.GpuTemperatureC);
        Assert.Equal(3816, telemetry.CpuFanRpm);
        Assert.Equal(3871, telemetry.GpuFanRpm);
        Assert.Equal(14.5, telemetry.CpuLoadPercent);
        Assert.Equal(5, telemetry.GpuLoadPercent);
        Assert.Equal(3044.9, telemetry.CpuClockMhz);
        Assert.Equal(345, telemetry.GpuClockMhz);
        Assert.Equal(16, telemetry.MemoryUsedGb);
        Assert.Equal(32, telemetry.MemoryTotalGb);
        Assert.True(telemetry.HasPrimaryTelemetry);
    }

    [Fact]
    public void ParseResponseRejectsMalformedJson()
    {
        Assert.ThrowsAny<JsonException>(() =>
            AcerSystemMonitorClient.ParseResponse("""{"result":0,"request":"GET_MONITOR_DATA","data":"""));
    }

    [Fact]
    public void ParseResponseRejectsWrongRequest()
    {
        const string json = """
            {
              "result": 0,
              "request": "OPERATING_MODE",
              "data": {}
            }
            """;

        Assert.Throws<InvalidDataException>(() => AcerSystemMonitorClient.ParseResponse(json));
    }

    [Fact]
    public void ParseResponseRejectsFrequencyAboveReportedMaximumMargin()
    {
        const string json = """
            {
              "result": 0,
              "request": "GET_MONITOR_DATA",
              "data": {
                "CPU_FREQUENCY": 7000,
                "CPU_MAX_FREQUENCY": 5000,
                "GPU1_FREQUENCY": 345,
                "GPU1_MAX_FREQUENCY": 3195
              }
            }
            """;

        AcerMonitorTelemetry telemetry = AcerSystemMonitorClient.ParseResponse(json);

        Assert.Null(telemetry.CpuClockMhz);
        Assert.Equal(345, telemetry.GpuClockMhz);
    }

    [Fact]
    public void ParseResponseRejectsMissingDataObject()
    {
        const string json = """
            {
              "result": "0",
              "request": "GET_MONITOR_DATA"
            }
            """;

        Assert.Throws<InvalidDataException>(() => AcerSystemMonitorClient.ParseResponse(json));
    }

    [Fact]
    public void PacketParserAcceptsPlainAndEncryptedUtf8WithoutStringConversion()
    {
        const string json = """
            {
              "result": 0,
              "request": "GET_MONITOR_DATA",
              "data": {
                "CPU_TEMPERATURE": 72,
                "GPU1_TEMPERATURE": 57
              }
            }
            """;
        byte[] key = Encoding.ASCII.GetBytes("A6052DC8A6E44210");

        AssertPacketParses(AcerPacketCodec.Encode(24, json), aesKey: null);
        AssertPacketParses(AcerPacketCodec.Encode(24, json, key), key);
    }

    private static void AssertPacketParses(byte[] packet, byte[]? aesKey)
    {
        bool complete = AcerSystemMonitorClient.TryParseResponse(
            packet,
            aesKey,
            out AcerMonitorTelemetry? telemetry);
        bool truncated = AcerSystemMonitorClient.TryParseResponse(
            packet.AsMemory(0, packet.Length - 1),
            aesKey,
            out _);

        Assert.True(complete);
        Assert.NotNull(telemetry);
        Assert.Equal(72, telemetry.CpuTemperatureC);
        Assert.Equal(57, telemetry.GpuTemperatureC);
        Assert.False(truncated);
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(8, false, false)]
    [InlineData(15, false, false)]
    [InlineData(16, false, true)]
    [InlineData(17, false, false)]
    [InlineData(32, false, true)]
    [InlineData(8, true, false)]
    [InlineData(16, true, false)]
    [InlineData(23, true, false)]
    [InlineData(24, true, true)]
    [InlineData(25, true, false)]
    [InlineData(40, true, true)]
    public void HasCompleteAesPayloadLengthChecksBlockAlignment(
        int totalLength,
        bool withAcerHeader,
        bool expected)
    {
        byte[] packet = new byte[totalLength];
        if (withAcerHeader && totalLength >= 4)
        {
            "ACER"u8.CopyTo(packet);
        }

        Assert.Equal(expected, AcerSystemMonitorClient.HasCompleteAesPayloadLength(packet));
    }

    [Fact]
    public async Task EncryptedMonitorClientReusesSingleAesInstanceAcrossFragmentedPollsAndDisposes()
    {
        byte[] key = Encoding.ASCII.GetBytes("A6052DC8A6E44210");
        const string responseJson = """
            {
              "result": 0,
              "request": "GET_MONITOR_DATA",
              "data": {
                "CPU_TEMPERATURE": 72,
                "GPU1_TEMPERATURE": 57
              }
            }
            """;
        byte[] encryptedReply = AcerPacketCodec.Encode(AcerProtocol.MonitorPacket, responseJson, key);
        int pollCount = 0;

        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using CancellationTokenSource serverCts = new();
        Task serverTask = Task.Run(async () =>
        {
            while (!serverCts.IsCancellationRequested)
            {
                TcpClient accepted;
                try
                {
                    accepted = await listener.AcceptTcpClientAsync(serverCts.Token);
                }
                catch
                {
                    break;
                }

                using (accepted)
                await using (NetworkStream stream = accepted.GetStream())
                {
                    byte[] requestBuffer = new byte[1024];
                    int read = await stream.ReadAsync(requestBuffer, serverCts.Token);
                    if (read <= 0)
                    {
                        continue;
                    }

                    string decodedRequest = AcerPacketCodec.Decode(requestBuffer.AsSpan(0, read), key);
                    if (!decodedRequest.Contains(AcerProtocol.GetMonitorData, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    int currentPoll = Interlocked.Increment(ref pollCount);
                    if (currentPoll == 1)
                    {
                        // Fragment into non-16-byte-aligned chunks to exercise length pre-check.
                        int[] chunks = [5, 6, 10];
                        int offset = 0;
                        foreach (int size in chunks)
                        {
                            await stream.WriteAsync(encryptedReply.AsMemory(offset, size), serverCts.Token);
                            await stream.FlushAsync(serverCts.Token);
                            offset += size;
                            await Task.Delay(5, serverCts.Token);
                        }

                        await stream.WriteAsync(encryptedReply.AsMemory(offset), serverCts.Token);
                        await stream.FlushAsync(serverCts.Token);
                    }
                    else
                    {
                        await stream.WriteAsync(encryptedReply, serverCts.Token);
                        await stream.FlushAsync(serverCts.Token);
                    }
                }
            }
        }, CancellationToken.None);

        try
        {
            NullLogger logger = new();
            AcerSystemMonitorClient client = new(
                logger,
                "127.0.0.1",
                port,
                AcerAesConfig.CreateForKey(key),
                connectTimeout: TimeSpan.FromSeconds(2),
                requestTimeout: TimeSpan.FromSeconds(2));

            Assert.Equal(1, client.AesInstanceCreationCount);
            Assert.True(client.HasActiveAesInstance);

            AcerMonitorTelemetry? first = await client.ReadAsync();
            AcerMonitorTelemetry? second = await client.ReadAsync();

            Assert.NotNull(first);
            Assert.NotNull(second);
            Assert.Equal(72, first!.CpuTemperatureC);
            Assert.Equal(57, second!.GpuTemperatureC);
            Assert.Equal(2, Volatile.Read(ref pollCount));
            Assert.Equal(1, client.AesInstanceCreationCount);
            Assert.True(client.HasActiveAesInstance);

            await client.DisposeAsync();
            Assert.False(client.HasActiveAesInstance);
            Assert.Null(await client.ReadAsync());
        }
        finally
        {
            await serverCts.CancelAsync();
            listener.Stop();
            try
            {
                await serverTask.WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch
            {
            }
        }
    }

    private sealed class NullLogger : IAppLogger
    {
        public string LogDirectory => string.Empty;

        public void Info(string message)
        {
        }

        public void LogError(string message, Exception? exception = null)
        {
        }

        public void Dispose()
        {
        }
    }
}
