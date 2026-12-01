using System.Buffers;
using System.Globalization;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using PredatorLite.Core.Abstractions;

namespace PredatorLite.Platform.Windows.Acer;

internal sealed class AcerSystemMonitorClient : IAsyncDisposable
{
    private const int MaxResponseBytes = 64 * 1024;
    private const string DefaultHost = "127.0.0.1";
    private static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromMilliseconds(800);
    private static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan FailureBackoff = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _requestGate = new(1, 1);
    private readonly IAppLogger _logger;
    private readonly string _host;
    private readonly int _port;
    private readonly TimeSpan _connectTimeout;
    private readonly TimeSpan _requestTimeout;
    private readonly byte[] _requestPacket;

    private Aes? _aes;
    private int _aesInstanceCreationCount;
    private DateTimeOffset _retryAfter = DateTimeOffset.MinValue;
    private bool _failureLogged;
    private int _disposeStarted;
    private bool _disposed;

    public AcerSystemMonitorClient(IAppLogger logger)
        : this(
            logger,
            DefaultHost,
            AcerProtocol.TelemetryPort,
            AcerAesConfig.ReadCurrent(),
            connectTimeout: null,
            requestTimeout: null)
    {
    }

    internal AcerSystemMonitorClient(
        IAppLogger logger,
        string host,
        int port,
        AcerAesConfig aesConfig,
        TimeSpan? connectTimeout = null,
        TimeSpan? requestTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(port);
        ArgumentNullException.ThrowIfNull(aesConfig);

        _logger = logger;
        _host = host;
        _port = port;
        _connectTimeout = connectTimeout ?? DefaultConnectTimeout;
        _requestTimeout = requestTimeout ?? DefaultRequestTimeout;

        byte[]? aesKey = aesConfig.GetAesKeyCopy();
        try
        {
            if (aesKey is not null)
            {
                _aes = AcerPacketCodec.CreateAes(aesKey);
                _aesInstanceCreationCount = 1;
            }

            string json = JsonSerializer.Serialize(
                new AcerMonitorRequest(AcerProtocol.GetMonitorData),
                AcerJsonContext.Default.AcerMonitorRequest);
            _requestPacket = AcerPacketCodec.EncodeWithAes(AcerProtocol.MonitorPacket, json, _aes);
        }
        catch
        {
            _aes?.Dispose();
            _aes = null;
            throw;
        }
        finally
        {
            if (aesKey is not null)
            {
                CryptographicOperations.ZeroMemory(aesKey);
            }
        }
    }

    internal int AesInstanceCreationCount => Volatile.Read(ref _aesInstanceCreationCount);

    internal bool HasActiveAesInstance => Volatile.Read(ref _aes) is not null;

    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
    {
        AcerMonitorTelemetry? telemetry = await ReadAsync(cancellationToken).ConfigureAwait(false);
        return telemetry?.HasPrimaryTelemetry == true;
    }

    public async Task<AcerMonitorTelemetry?> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposeStarted) != 0)
        {
            return null;
        }

        try
        {
            await _requestGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref _disposeStarted) != 0)
        {
            return null;
        }

        try
        {
            if (_disposed || DateTimeOffset.UtcNow < _retryAfter)
            {
                return null;
            }

            try
            {
                AcerMonitorTelemetry telemetry = await SendCoreAsync(cancellationToken).ConfigureAwait(false);
                if (_failureLogged)
                {
                    _logger.Info("Acer system monitor telemetry recovered.");
                }

                _failureLogged = false;
                _retryAfter = DateTimeOffset.MinValue;
                return telemetry;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                _retryAfter = DateTimeOffset.UtcNow.Add(FailureBackoff);
                if (!_failureLogged)
                {
                    _logger.LogError("Acer system monitor telemetry is unavailable; retrying in 10 seconds", exception);
                    _failureLogged = true;
                }

                return null;
            }
        }
        finally
        {
            _requestGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
        {
            return;
        }

        await _requestGate.WaitAsync().ConfigureAwait(false);
        try
        {
            _disposed = true;
            _aes?.Dispose();
            _aes = null;
        }
        finally
        {
            _requestGate.Release();
            _requestGate.Dispose();
        }
    }

    internal static AcerMonitorTelemetry ParseResponse(string raw)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(raw);
        using JsonDocument document = JsonDocument.Parse(raw);
        return ParseResponse(document.RootElement);
    }

    internal static AcerMonitorTelemetry ParseResponse(ReadOnlyMemory<byte> utf8Json)
    {
        using JsonDocument document = JsonDocument.Parse(utf8Json);
        return ParseResponse(document.RootElement);
    }

    private static AcerMonitorTelemetry ParseResponse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("Acer system monitor response root is not an object.");
        }

        int result = ReadRequiredInt(root, "result");
        if (result != 0)
        {
            throw new InvalidDataException($"Acer system monitor returned result {result}.");
        }

        string request = ReadRequiredString(root, "request");
        if (!string.Equals(request, AcerProtocol.GetMonitorData, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"Acer system monitor response belonged to {request}, expected {AcerProtocol.GetMonitorData}.");
        }

        if (!root.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("Acer system monitor response does not contain a data object.");
        }

        double? cpuMaxClock = ValidateClock(ReadDouble(data, "CPU_MAX_FREQUENCY"), null);
        double? gpuMaxClock = ValidateClock(ReadDouble(data, "GPU1_MAX_FREQUENCY"), null);
        double? memoryTotalMb = ValidateRange(ReadDouble(data, "RAM_TOTAL"), 128, 2 * 1024 * 1024);
        double? memoryUsagePercent = ValidateRange(ReadDouble(data, "RAM_USAGE"), 0, 100);
        double? memoryTotalGb = memoryTotalMb / 1024d;
        double? memoryUsedGb = memoryTotalMb.HasValue && memoryUsagePercent.HasValue
            ? memoryTotalGb * memoryUsagePercent / 100d
            : null;

        return new AcerMonitorTelemetry(
            CpuTemperatureC: ValidateInteger(ReadDouble(data, "CPU_TEMPERATURE"), 1, 120),
            GpuTemperatureC: ValidateInteger(ReadDouble(data, "GPU1_TEMPERATURE"), 1, 120),
            CpuFanRpm: ValidateInteger(ReadDouble(data, "CPU_FANSPEED"), 0, 20000),
            GpuFanRpm: ValidateInteger(ReadDouble(data, "GPU1_FANSPEED"), 0, 20000),
            CpuLoadPercent: ValidateRange(ReadDouble(data, "CPU_USAGE"), 0, 100),
            GpuLoadPercent: ValidateRange(ReadDouble(data, "GPU1_USAGE"), 0, 100),
            CpuClockMhz: ValidateClock(ReadDouble(data, "CPU_FREQUENCY"), cpuMaxClock),
            GpuClockMhz: ValidateClock(ReadDouble(data, "GPU1_FREQUENCY"), gpuMaxClock),
            MemoryUsedGb: memoryUsedGb,
            MemoryTotalGb: memoryTotalGb);
    }

    private async Task<AcerMonitorTelemetry> SendCoreAsync(CancellationToken cancellationToken)
    {
        using TcpClient client = new()
        {
            NoDelay = true
        };
        using CancellationTokenSource connectTimeout =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        connectTimeout.CancelAfter(_connectTimeout);
        try
        {
            await client.ConnectAsync(_host, _port, connectTimeout.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Acer system monitor connection timed out.");
        }

        await using NetworkStream stream = client.GetStream();
        using CancellationTokenSource requestTimeout =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        requestTimeout.CancelAfter(_requestTimeout);

        try
        {
            await stream.WriteAsync(_requestPacket, requestTimeout.Token).ConfigureAwait(false);

            byte[] buffer = ArrayPool<byte>.Shared.Rent(MaxResponseBytes);
            try
            {
                int total = 0;
                while (total < MaxResponseBytes)
                {
                    int read = await stream.ReadAsync(
                            buffer.AsMemory(total, MaxResponseBytes - total),
                            requestTimeout.Token)
                        .ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    total += read;
                    if (_aes is not null && !HasCompleteAesPayloadLength(buffer.AsSpan(0, total)))
                    {
                        continue;
                    }

                    if (TryParseResponseWithAes(
                        buffer.AsMemory(0, total),
                        _aes,
                        out AcerMonitorTelemetry? telemetry))
                    {
                        return telemetry!;
                    }
                }

                if (total == 0)
                {
                    throw new IOException(
                        "Acer system monitor closed the connection without a response.");
                }

                throw new InvalidDataException(
                    "Acer system monitor returned an incomplete or oversized response.");
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Acer system monitor request timed out.");
        }
    }

    internal static bool HasCompleteAesPayloadLength(ReadOnlySpan<byte> packet)
    {
        int payloadLength = packet.Length - AcerPacketCodec.GetPayloadOffset(packet);
        return payloadLength >= 16 && payloadLength % 16 == 0;
    }

    internal static bool TryParseResponse(
        ReadOnlyMemory<byte> packet,
        byte[]? aesKey,
        out AcerMonitorTelemetry? telemetry)
    {
        if (aesKey is null)
        {
            return TryParseResponseWithAes(packet, aes: null, out telemetry);
        }

        if (!HasCompleteAesPayloadLength(packet.Span))
        {
            telemetry = null;
            return false;
        }

        try
        {
            using Aes aes = AcerPacketCodec.CreateAes(aesKey);
            return TryParseResponseWithAes(packet, aes, out telemetry);
        }
        catch (CryptographicException)
        {
            telemetry = null;
            return false;
        }
    }

    internal static bool TryParseResponseWithAes(
        ReadOnlyMemory<byte> packet,
        Aes? aes,
        out AcerMonitorTelemetry? telemetry)
    {
        telemetry = null;
        int payloadOffset = AcerPacketCodec.GetPayloadOffset(packet.Span);
        ReadOnlyMemory<byte> payload = packet[payloadOffset..];
        if (aes is null)
        {
            if (payload.IsEmpty)
            {
                return false;
            }

            try
            {
                telemetry = ParseResponse(TrimTrailingZeros(payload));
                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        if (payload.Length < 16 || payload.Length % 16 != 0)
        {
            return false;
        }

        byte[] plaintext = ArrayPool<byte>.Shared.Rent(payload.Length);
        try
        {
            if (!aes.TryDecryptEcb(
                payload.Span,
                plaintext,
                PaddingMode.PKCS7,
                out int plaintextLength))
            {
                return false;
            }

            ReadOnlyMemory<byte> utf8Json =
                TrimTrailingZeros(plaintext.AsMemory(0, plaintextLength));
            telemetry = ParseResponse(utf8Json);
            return true;
        }
        catch (Exception exception) when (exception is JsonException or CryptographicException)
        {
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext.AsSpan(0, payload.Length));
            ArrayPool<byte>.Shared.Return(plaintext);
        }
    }

    private static ReadOnlyMemory<byte> TrimTrailingZeros(ReadOnlyMemory<byte> value)
    {
        ReadOnlySpan<byte> span = value.Span;
        int length = span.Length;
        while (length > 0 && span[length - 1] == 0)
        {
            length--;
        }

        return value[..length];
    }

    private static int ReadRequiredInt(JsonElement element, string propertyName)
    {
        double? value = ReadDouble(element, propertyName);
        if (!value.HasValue ||
            value.Value < int.MinValue ||
            value.Value > int.MaxValue ||
            value.Value != Math.Truncate(value.Value))
        {
            throw new InvalidDataException(
                $"Acer system monitor response has an invalid {propertyName} value.");
        }

        return (int)value.Value;
    }

    private static string ReadRequiredString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement property) ||
            property.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(property.GetString()))
        {
            throw new InvalidDataException(
                $"Acer system monitor response has an invalid {propertyName} value.");
        }

        return property.GetString()!;
    }

    private static double? ReadDouble(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement property))
        {
            return null;
        }

        double value = 0;
        bool parsed = property.ValueKind switch
        {
            JsonValueKind.Number => property.TryGetDouble(out value),
            JsonValueKind.String => double.TryParse(
                property.GetString(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out value),
            _ => false
        };
        return parsed && double.IsFinite(value) ? value : null;
    }

    private static int? ValidateInteger(double? value, int minimum, int maximum)
    {
        double? validated = ValidateRange(value, minimum, maximum);
        return validated.HasValue ? (int)Math.Round(validated.Value) : null;
    }

    private static double? ValidateClock(double? value, double? maximum)
    {
        double? validated = ValidateRange(value, 0, 10000);
        if (!validated.HasValue ||
            maximum is > 0 &&
            validated.Value > maximum.Value * 1.25)
        {
            return null;
        }

        return validated;
    }

    private static double? ValidateRange(double? value, double minimum, double maximum) =>
        value is not null && double.IsFinite(value.Value) && value.Value >= minimum && value.Value <= maximum
            ? value
            : null;
}

internal sealed record AcerMonitorTelemetry(
    int? CpuTemperatureC = null,
    int? GpuTemperatureC = null,
    int? CpuFanRpm = null,
    int? GpuFanRpm = null,
    double? CpuLoadPercent = null,
    double? GpuLoadPercent = null,
    double? CpuClockMhz = null,
    double? GpuClockMhz = null,
    double? MemoryUsedGb = null,
    double? MemoryTotalGb = null)
{
    public bool HasPrimaryTelemetry =>
        CpuTemperatureC.HasValue ||
        GpuTemperatureC.HasValue ||
        CpuFanRpm.HasValue ||
        GpuFanRpm.HasValue ||
        CpuLoadPercent.HasValue ||
        GpuLoadPercent.HasValue ||
        CpuClockMhz.HasValue ||
        GpuClockMhz.HasValue;
}
