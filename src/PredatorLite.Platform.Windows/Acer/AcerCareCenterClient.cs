using System.Globalization;
using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using PredatorLite.Core.Abstractions;

namespace PredatorLite.Platform.Windows.Acer;

public sealed class AcerCareCenterClient
{
    public static readonly Uri DefaultEndpoint = new("wss://localhost:4343/");
    internal static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan DefaultCloseTimeout = TimeSpan.FromSeconds(1);

    internal const string HandshakeQuestion = "AcerCareCenterFunctionalityTests_HandshakingQuestion";
    internal const string ClientKey = "A6052DC8A6E44210";
    internal const string ServerKey = "AB252AB73BED1CDB";
    private const int MaxSkippedFrames = 64;
    private const int MaxMessageBytes = 256 * 1024;

    private static readonly string ExpectedHandshakeResponse =
        EncryptToBase64(HandshakeQuestion, ServerKey);

    private readonly IAppLogger _logger;
    private readonly Func<ICareCenterTransport> _transportFactory;
    private readonly Func<string> _sessionIdFactory;
    private readonly TimeSpan _requestTimeout;
    private readonly TimeSpan _closeTimeout;

    public AcerCareCenterClient(IAppLogger logger)
        : this(
            logger,
            static () => new ClientWebSocketCareCenterTransport(),
            static () => Guid.NewGuid().ToString(),
            DefaultRequestTimeout,
            DefaultCloseTimeout)
    {
    }

    internal AcerCareCenterClient(
        IAppLogger logger,
        Func<ICareCenterTransport> transportFactory,
        Func<string>? sessionIdFactory = null,
        TimeSpan? requestTimeout = null,
        TimeSpan? closeTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(transportFactory);
        _logger = logger;
        _transportFactory = transportFactory;
        _sessionIdFactory = sessionIdFactory ?? (static () => Guid.NewGuid().ToString());
        _requestTimeout = requestTimeout ?? DefaultRequestTimeout;
        _closeTimeout = closeTimeout ?? DefaultCloseTimeout;
    }

    public async Task<bool?> GetChargeLimitEnabledAsync(CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource requestCts =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        requestCts.CancelAfter(_requestTimeout);

        await using ICareCenterTransport transport = _transportFactory();
        try
        {
            if (!await ConnectAndAuthenticateAsync(transport, requestCts.Token).ConfigureAwait(false))
            {
                return null;
            }

            string session = _sessionIdFactory();
            await transport.SendTextAsync(
                CreateBatteryGetPacketJson(session),
                requestCts.Token).ConfigureAwait(false);

            CareCenterFrameResult response = await ReceiveCommandResponseAsync(
                transport,
                session,
                requestCts.Token).ConfigureAwait(false);
            if (response.Kind != CareCenterFrameKind.Response)
            {
                _logger.Info(
                    $"Acer Care Center BatteryHealthy Get failed (ErrorCode={response.ErrorCode ?? "none"}).");
                return null;
            }

            if (TryMapChargeLimitValue(response.Value, out bool enabled))
            {
                return enabled;
            }

            _logger.Info(
                "Acer Care Center BatteryHealthy Get returned unsupported value " +
                $"'{response.Value?.ToString(CultureInfo.InvariantCulture) ?? "null"}'.");
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            _logger.Info("Acer Care Center BatteryHealthy Get timed out.");
            return null;
        }
        catch (Exception exception)
        {
            _logger.Info($"Acer Care Center BatteryHealthy Get unavailable: {exception.Message}");
            return null;
        }
        finally
        {
            await TryCloseAsync(transport).ConfigureAwait(false);
        }
    }

    public async Task<bool> SetChargeLimitEnabledAsync(
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource requestCts =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        requestCts.CancelAfter(_requestTimeout);

        await using ICareCenterTransport transport = _transportFactory();
        try
        {
            if (!await ConnectAndAuthenticateAsync(transport, requestCts.Token).ConfigureAwait(false))
            {
                return false;
            }

            int expectedWireValue = ToWireChargeLimitValue(enabled);
            string setSession = _sessionIdFactory();
            await transport.SendTextAsync(
                CreateBatterySetPacketJson(setSession, enabled),
                requestCts.Token).ConfigureAwait(false);

            CareCenterFrameResult setResponse = await ReceiveCommandResponseAsync(
                transport,
                setSession,
                requestCts.Token).ConfigureAwait(false);
            if (setResponse.Kind != CareCenterFrameKind.Response)
            {
                _logger.Info(
                    $"Acer Care Center BatteryHealthy Set failed (ErrorCode={setResponse.ErrorCode ?? "none"}).");
                return false;
            }

            string getSession = _sessionIdFactory();
            await transport.SendTextAsync(
                CreateBatteryGetPacketJson(getSession),
                requestCts.Token).ConfigureAwait(false);

            CareCenterFrameResult getResponse = await ReceiveCommandResponseAsync(
                transport,
                getSession,
                requestCts.Token).ConfigureAwait(false);
            if (getResponse.Kind != CareCenterFrameKind.Response)
            {
                _logger.Info(
                    $"Acer Care Center BatteryHealthy read-back failed (ErrorCode={getResponse.ErrorCode ?? "none"}).");
                return false;
            }

            if (getResponse.Value == expectedWireValue)
            {
                return true;
            }

            _logger.Info(
                $"Acer Care Center BatteryHealthy read-back mismatch: expected {expectedWireValue}, " +
                $"actual {getResponse.Value?.ToString(CultureInfo.InvariantCulture) ?? "null"}.");
            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            _logger.Info("Acer Care Center BatteryHealthy Set timed out.");
            return false;
        }
        catch (Exception exception)
        {
            _logger.LogError("Acer Care Center BatteryHealthy Set failed", exception);
            return false;
        }
        finally
        {
            await TryCloseAsync(transport).ConfigureAwait(false);
        }
    }

    internal static string ComputeExpectedHandshakeResponse() => ExpectedHandshakeResponse;

    internal static string CreateAuthenticationPacketJson(string session)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(session);
        string handshakePayload = JsonSerializer.Serialize(
            new CareCenterHandshakePayload(HandshakeQuestion, ServerKey),
            CareCenterJsonContext.Default.CareCenterHandshakePayload);
        string encryptedData = EncryptToBase64(handshakePayload, ClientKey);
        return SerializeToJson(
            new CareCenterAuthenticationPacket(
                PacketType: 1,
                Version: 1,
                Session: session,
                Data: encryptedData),
            CareCenterJsonContext.Default.CareCenterAuthenticationPacket);
    }

    internal static string CreateBatteryGetPacketJson(string session)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(session);
        return SerializeToJson(
            new CareCenterBatteryGetPacket(
                PacketType: 2,
                Version: 1,
                Session: session,
                Command: "BatteryHealthy",
                Action: "Get"),
            CareCenterJsonContext.Default.CareCenterBatteryGetPacket);
    }

    internal static string CreateBatterySetPacketJson(string session, bool enabled)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(session);
        return SerializeToJson(
            new CareCenterBatterySetPacket(
                PacketType: 2,
                Version: 1,
                Session: session,
                Command: "BatteryHealthy",
                Action: "Set",
                Param1: ToWireChargeLimitValue(enabled)),
            CareCenterJsonContext.Default.CareCenterBatterySetPacket);
    }

    internal static bool ValidateHandshake(string message)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(message);
            JsonElement root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("PacketType", out JsonElement packetTypeElement) &&
                TryReadInt32(packetTypeElement) == 1 &&
                root.TryGetProperty("Data", out JsonElement dataElement) &&
                dataElement.ValueKind == JsonValueKind.String &&
                string.Equals(
                    dataElement.GetString(),
                    ExpectedHandshakeResponse,
                    StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    internal static int ToWireChargeLimitValue(bool chargeLimitEnabled) =>
        chargeLimitEnabled ? 0 : 1;

    internal static bool TryMapChargeLimitValue(int? wireValue, out bool chargeLimitEnabled)
    {
        switch (wireValue)
        {
            case 0:
                chargeLimitEnabled = true;
                return true;
            case 1:
            case 2:
                chargeLimitEnabled = false;
                return true;
            default:
                chargeLimitEnabled = false;
                return false;
        }
    }

    internal static CareCenterFrameResult ParseCommandFrame(string message, string expectedSession)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return new CareCenterFrameResult(CareCenterFrameKind.Error, null, "EmptyFrame");
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(message);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new CareCenterFrameResult(CareCenterFrameKind.Error, null, "InvalidRoot");
            }

            if (!root.TryGetProperty("Session", out JsonElement sessionElement) ||
                sessionElement.ValueKind != JsonValueKind.String ||
                !string.Equals(sessionElement.GetString(), expectedSession, StringComparison.OrdinalIgnoreCase))
            {
                return new CareCenterFrameResult(CareCenterFrameKind.Ignore, null, null);
            }

            if (!root.TryGetProperty("PacketType", out JsonElement packetTypeElement) ||
                TryReadInt32(packetTypeElement) is not int packetType)
            {
                return new CareCenterFrameResult(CareCenterFrameKind.Error, null, "MissingPacketType");
            }

            if (packetType == 9)
            {
                string? errorCode = root.TryGetProperty("ErrorCode", out JsonElement errorElement)
                    ? ReadScalarAsString(errorElement)
                    : null;
                return new CareCenterFrameResult(CareCenterFrameKind.Error, null, errorCode);
            }

            if (packetType == 3)
            {
                int? value = null;
                if (root.TryGetProperty("Result", out JsonElement resultElement) &&
                    resultElement.ValueKind == JsonValueKind.Object &&
                    resultElement.TryGetProperty("Value", out JsonElement valueElement))
                {
                    value = TryReadInt32(valueElement);
                }

                return new CareCenterFrameResult(CareCenterFrameKind.Response, value, null);
            }

            return new CareCenterFrameResult(CareCenterFrameKind.Ignore, null, null);
        }
        catch (JsonException)
        {
            return new CareCenterFrameResult(CareCenterFrameKind.Error, null, "InvalidJson");
        }
    }

    internal static bool ValidateLocalCertificate(
        object sender,
        X509Certificate? certificate,
        X509Chain? chain,
        SslPolicyErrors sslPolicyErrors)
    {
        if (certificate is null ||
            (sslPolicyErrors & (SslPolicyErrors.RemoteCertificateNameMismatch |
                SslPolicyErrors.RemoteCertificateNotAvailable)) != 0)
        {
            return false;
        }

        using X509Certificate2 certificate2 =
            X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
        DateTime now = DateTime.Now;
        return now >= certificate2.NotBefore &&
            now <= certificate2.NotAfter &&
            sslPolicyErrors is SslPolicyErrors.None or SslPolicyErrors.RemoteCertificateChainErrors;
    }

    private async Task<bool> ConnectAndAuthenticateAsync(
        ICareCenterTransport transport,
        CancellationToken cancellationToken)
    {
        await transport.ConnectAsync(DefaultEndpoint, cancellationToken).ConfigureAwait(false);
        string handshakeSession = _sessionIdFactory();
        await transport.SendTextAsync(
            CreateAuthenticationPacketJson(handshakeSession),
            cancellationToken).ConfigureAwait(false);

        for (int attempt = 0; attempt < MaxSkippedFrames; attempt++)
        {
            string frame = await transport.ReceiveTextAsync(cancellationToken).ConfigureAwait(false);
            CareCenterHandshakeStatus status = ClassifyHandshakeFrame(frame);
            if (status == CareCenterHandshakeStatus.Accepted)
            {
                return true;
            }

            if (status == CareCenterHandshakeStatus.Rejected)
            {
                _logger.Info("Acer Care Center rejected the local handshake.");
                return false;
            }
        }

        _logger.Info("Acer Care Center handshake did not complete within the frame limit.");
        return false;
    }

    private static CareCenterHandshakeStatus ClassifyHandshakeFrame(string message)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(message);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return CareCenterHandshakeStatus.Rejected;
            }

            if (!root.TryGetProperty("PacketType", out JsonElement packetTypeElement) ||
                TryReadInt32(packetTypeElement) is not int packetType)
            {
                return CareCenterHandshakeStatus.Ignore;
            }

            if (packetType == 1)
            {
                return root.TryGetProperty("Data", out JsonElement dataElement) &&
                    dataElement.ValueKind == JsonValueKind.String &&
                    string.Equals(
                        dataElement.GetString(),
                        ExpectedHandshakeResponse,
                        StringComparison.Ordinal)
                    ? CareCenterHandshakeStatus.Accepted
                    : CareCenterHandshakeStatus.Rejected;
            }

            return packetType == 9
                ? CareCenterHandshakeStatus.Rejected
                : CareCenterHandshakeStatus.Ignore;
        }
        catch (JsonException)
        {
            return CareCenterHandshakeStatus.Rejected;
        }
    }

    private static async Task<CareCenterFrameResult> ReceiveCommandResponseAsync(
        ICareCenterTransport transport,
        string expectedSession,
        CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < MaxSkippedFrames; attempt++)
        {
            string frame = await transport.ReceiveTextAsync(cancellationToken).ConfigureAwait(false);
            CareCenterFrameResult parsed = ParseCommandFrame(frame, expectedSession);
            if (parsed.Kind != CareCenterFrameKind.Ignore)
            {
                return parsed;
            }
        }

        return new CareCenterFrameResult(CareCenterFrameKind.Error, null, "FrameLimitExceeded");
    }

    private async Task TryCloseAsync(ICareCenterTransport transport)
    {
        try
        {
            using CancellationTokenSource closeCts = new(_closeTimeout);
            await transport.CloseAsync(closeCts.Token).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private static string SerializeToJson<T>(T payload, JsonTypeInfo<T> typeInfo) =>
        JsonSerializer.Serialize(payload, typeInfo);

    private static int? TryReadInt32(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out int number))
        {
            return number;
        }

        if (element.ValueKind == JsonValueKind.String &&
            int.TryParse(
                element.GetString(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int parsed))
        {
            return parsed;
        }

        return null;
    }

    private static string? ReadScalarAsString(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null
    };

    internal static string EncryptToBase64(string value, string key)
    {
        using Aes aes = Aes.Create();
        aes.Key = Encoding.UTF8.GetBytes(key);
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.PKCS7;
        using ICryptoTransform transform = aes.CreateEncryptor();
        byte[] plain = Encoding.UTF8.GetBytes(value);
        return Convert.ToBase64String(transform.TransformFinalBlock(plain, 0, plain.Length));
    }

    private enum CareCenterHandshakeStatus
    {
        Ignore,
        Accepted,
        Rejected
    }

    private sealed class ClientWebSocketCareCenterTransport : ICareCenterTransport
    {
        private readonly ClientWebSocket _socket = new();

        public ClientWebSocketCareCenterTransport()
        {
            _socket.Options.RemoteCertificateValidationCallback = ValidateLocalCertificate;
        }

        public Task ConnectAsync(Uri endpoint, CancellationToken cancellationToken) =>
            _socket.ConnectAsync(endpoint, cancellationToken);

        public Task SendTextAsync(string message, CancellationToken cancellationToken)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(message);
            return _socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken);
        }

        public async Task<string> ReceiveTextAsync(CancellationToken cancellationToken)
        {
            byte[] buffer = new byte[8192];
            using MemoryStream message = new();
            WebSocketReceiveResult result;
            do
            {
                result = await _socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    throw new EndOfStreamException("Acer Care Center closed the websocket.");
                }

                if (message.Length + result.Count > MaxMessageBytes)
                {
                    throw new InvalidDataException("Acer Care Center frame exceeded the size limit.");
                }

                message.Write(buffer, 0, result.Count);
            }
            while (!result.EndOfMessage);

            return Encoding.UTF8.GetString(message.ToArray());
        }

        public async Task CloseAsync(CancellationToken cancellationToken)
        {
            if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                await _socket.CloseAsync(
                    WebSocketCloseStatus.NormalClosure,
                    "Done",
                    cancellationToken).ConfigureAwait(false);
            }
        }

        public ValueTask DisposeAsync()
        {
            _socket.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

internal interface ICareCenterTransport : IAsyncDisposable
{
    Task ConnectAsync(Uri endpoint, CancellationToken cancellationToken);

    Task SendTextAsync(string message, CancellationToken cancellationToken);

    Task<string> ReceiveTextAsync(CancellationToken cancellationToken);

    Task CloseAsync(CancellationToken cancellationToken);
}

internal enum CareCenterFrameKind
{
    Ignore,
    Response,
    Error
}

internal readonly record struct CareCenterFrameResult(
    CareCenterFrameKind Kind,
    int? Value,
    string? ErrorCode);

internal sealed record CareCenterHandshakePayload(string Question, string Key);

internal sealed record CareCenterAuthenticationPacket(
    int PacketType,
    int Version,
    string Session,
    string Data);

internal sealed record CareCenterBatteryGetPacket(
    int PacketType,
    int Version,
    string Session,
    string Command,
    string Action);

internal sealed record CareCenterBatterySetPacket(
    int PacketType,
    int Version,
    string Session,
    string Command,
    string Action,
    int Param1);

[JsonSourceGenerationOptions]
[JsonSerializable(typeof(CareCenterHandshakePayload))]
[JsonSerializable(typeof(CareCenterAuthenticationPacket))]
[JsonSerializable(typeof(CareCenterBatteryGetPacket))]
[JsonSerializable(typeof(CareCenterBatterySetPacket))]
internal sealed partial class CareCenterJsonContext : JsonSerializerContext
{
}
