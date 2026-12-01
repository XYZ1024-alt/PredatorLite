using System.Buffers;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PredatorLite.Core.Abstractions;

namespace PredatorLite.Platform.Windows.Acer;

public enum AcerServiceAuthMode
{
    Unknown = 0,
    NotRequired = 1,
    Required = 2
}

public sealed class AcerServiceClient : IAsyncDisposable
{
    internal const int InitialReadBufferBytes = 8 * 1024;
    private const int MaxResponseBytes = 256 * 1024;
    private const int MaxUnsolicitedEventsPerRequest = 64;
    private const int MaxLoggedRawLength = 160;
    private const int AuthRejectedResultCode = 5;
    private const string DefaultHost = "127.0.0.1";

    private static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromMilliseconds(800);
    private static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan AuthRenewalLeadTime = TimeSpan.FromSeconds(5);

    private static ReadOnlySpan<byte> AcerMagic => "ACER"u8;

    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private readonly IAppLogger _logger;
    private readonly string _host;
    private readonly int _port;
    private readonly Func<string?> _modelProvider;
    private readonly Func<DateTimeOffset> _clockProvider;
    private readonly TimeSpan _connectTimeout;
    private readonly TimeSpan _requestTimeout;
    private readonly Queue<string> _pendingMessages = new();

    private byte[]? _activeAesKey;
    private Aes? _aes;
    private int _aesInstanceCreationCount;
    private bool _aesConfirmed;
    private TcpClient? _client;
    private NetworkStream? _stream;
    private byte[]? _readBuffer;
    private int _readOffset;
    private int _readCount;
    private int _authMode;
    private bool _usingAes;
    private string? _lastRejectionRaw;
    private bool _sessionAuthenticated;
    private DateTimeOffset _authExpiresAt = DateTimeOffset.MinValue;
    private int _disposeStarted;
    private bool _disposed;

    public AcerServiceClient(IAppLogger logger)
        : this(
            logger,
            DefaultHost,
            AcerProtocol.CommandPort,
            AcerAesConfig.ReadCurrent(),
            modelProvider: null,
            clockProvider: null,
            connectTimeout: null,
            requestTimeout: null)
    {
    }

    internal AcerServiceClient(
        IAppLogger logger,
        string host,
        int port,
        AcerAesConfig aesConfig,
        Func<string?>? modelProvider = null,
        Func<DateTimeOffset>? clockProvider = null,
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
        _activeAesKey = aesConfig.GetAesKeyCopy();
        if (_activeAesKey is not null)
        {
            try
            {
                _aes = AcerPacketCodec.CreateAes(_activeAesKey);
                _aesInstanceCreationCount = 1;
            }
            catch
            {
                CryptographicOperations.ZeroMemory(_activeAesKey);
                _activeAesKey = null;
                throw;
            }
        }

        _usingAes = _activeAesKey is not null;
        _modelProvider = modelProvider ?? AcerAgentAuth.ReadModelName;
        _clockProvider = clockProvider ?? (() => DateTimeOffset.Now);
        _connectTimeout = connectTimeout ?? DefaultConnectTimeout;
        _requestTimeout = requestTimeout ?? DefaultRequestTimeout;
    }

    public AcerServiceAuthMode CurrentAuthMode => (AcerServiceAuthMode)Volatile.Read(ref _authMode);

    public bool UsingAes => Volatile.Read(ref _usingAes);

    public string? LastRejectionRaw => Volatile.Read(ref _lastRejectionRaw);

    internal int ReadBufferCapacity => Volatile.Read(ref _readBuffer)?.Length ?? 0;

    internal int AesInstanceCreationCount => Volatile.Read(ref _aesInstanceCreationCount);

    internal bool HasActiveAesInstance => Volatile.Read(ref _aes) is not null;

    public Task<AcerResponse> QueryAsync(
        string function,
        CancellationToken cancellationToken = default) =>
        SendAsync(
            AcerProtocol.QueryPacket,
            function,
            parameter: null,
            readTimeoutMs: null,
            logFailures: true,
            cancellationToken);

    public Task<AcerResponse> QueryAsync(
        string function,
        JsonNode? parameter,
        CancellationToken cancellationToken = default) =>
        SendAsync(
            AcerProtocol.QueryPacket,
            function,
            parameter,
            readTimeoutMs: null,
            logFailures: true,
            cancellationToken);

    internal Task<AcerResponse> QueryQuietlyAsync(
        string function,
        CancellationToken cancellationToken = default) =>
        SendAsync(
            AcerProtocol.QueryPacket,
            function,
            parameter: null,
            readTimeoutMs: null,
            logFailures: false,
            cancellationToken);

    public Task<AcerResponse> QueryLightingDeviceAsync(
        int device,
        CancellationToken cancellationToken = default)
    {
        string json = JsonSerializer.Serialize(
            new AcerLightingDeviceRequest(
                AcerProtocol.Lighting,
                new AcerLightingDeviceParameter(device)),
            AcerJsonContext.Default.AcerLightingDeviceRequest);
        return SendSerializedAsync(
            AcerProtocol.QueryPacket,
            AcerProtocol.Lighting,
            json,
            readTimeoutMs: null,
            logFailures: true,
            cancellationToken);
    }

    public Task<AcerResponse> InitializeAsync(
        string function,
        CancellationToken cancellationToken = default) =>
        SendAsync(
            AcerProtocol.InitializationPacket,
            function,
            parameter: null,
            readTimeoutMs: null,
            logFailures: true,
            cancellationToken);

    public Task<AcerResponse> InitializeAsync(
        string function,
        int? readTimeoutMs,
        CancellationToken cancellationToken = default) =>
        SendAsync(
            AcerProtocol.InitializationPacket,
            function,
            parameter: null,
            readTimeoutMs,
            logFailures: true,
            cancellationToken);

    public Task<AcerResponse> QueryConnectedDevicesAsync(
        CancellationToken cancellationToken = default) =>
        SendAsync(
            AcerProtocol.ConnectedDevicePacket,
            AcerProtocol.GetConnectedDevice,
            parameter: null,
            readTimeoutMs: null,
            logFailures: true,
            cancellationToken);

    public Task<AcerResponse> QueryConnectedDevicesAsync(
        int? readTimeoutMs,
        CancellationToken cancellationToken = default) =>
        SendAsync(
            AcerProtocol.ConnectedDevicePacket,
            AcerProtocol.GetConnectedDevice,
            parameter: null,
            readTimeoutMs,
            logFailures: true,
            cancellationToken);

    public Task<AcerResponse> QueryLightingEffectsAsync(
        CancellationToken cancellationToken = default) =>
        SendAsync(
            AcerProtocol.LightingEffectCapabilityPacket,
            AcerProtocol.GetLightingEffectCapability,
            parameter: null,
            readTimeoutMs: null,
            logFailures: true,
            cancellationToken);

    public Task<AcerResponse> SetAsync(
        string function,
        JsonNode parameter,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        return SendAsync(
            AcerProtocol.SetPacket,
            function,
            parameter,
            readTimeoutMs: null,
            logFailures: true,
            cancellationToken);
    }

    public Task<AcerResponse> SetAsync(
        string function,
        JsonNode parameter,
        int? readTimeoutMs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        return SendAsync(
            AcerProtocol.SetPacket,
            function,
            parameter,
            readTimeoutMs,
            logFailures: true,
            cancellationToken);
    }

    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            AcerResponse response = await QueryAsync(AcerProtocol.OperatingMode, cancellationToken)
                .ConfigureAwait(false);
            return response.IsSuccess;
        }
        catch
        {
            return false;
        }
    }

    public bool IsPortListening()
    {
        try
        {
            IPEndPoint[] listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
            foreach (IPEndPoint endpoint in listeners)
            {
                if (endpoint.Port != _port)
                {
                    continue;
                }

                if (IPAddress.IsLoopback(endpoint.Address) ||
                    endpoint.Address.Equals(IPAddress.Any) ||
                    endpoint.Address.Equals(IPAddress.IPv6Any) ||
                    string.Equals(endpoint.Address.ToString(), _host, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
        {
            return;
        }

        await _commandGate.WaitAsync().ConfigureAwait(false);
        try
        {
            _disposed = true;
            ResetConnection();
            _aes?.Dispose();
            _aes = null;
            if (_activeAesKey is not null)
            {
                CryptographicOperations.ZeroMemory(_activeAesKey);
                _activeAesKey = null;
            }

            Volatile.Write(ref _usingAes, false);
        }
        finally
        {
            _commandGate.Release();
            _commandGate.Dispose();
        }
    }

    internal static byte[]? ReadAesKey() => AcerAesConfig.ReadCurrent().GetAesKeyCopy();

    internal static string SanitizeRawForDiagnostics(string? function, int result, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) ||
            string.Equals(function, AcerProtocol.RequestChallenge, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(function, AcerProtocol.Challenge, StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("Token", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("Nonce", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("AESkey", StringComparison.OrdinalIgnoreCase))
        {
            return $"request={function ?? "unknown"}, result={result} [redacted]";
        }

        string normalized = raw
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Trim();
        if (normalized.Length <= MaxLoggedRawLength)
        {
            return normalized;
        }

        return string.Concat(normalized.AsSpan(0, MaxLoggedRawLength - 3), "...");
    }

    private Task<AcerResponse> SendAsync(
        uint packetId,
        string function,
        JsonNode? parameter,
        int? readTimeoutMs,
        bool logFailures,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(function);
        string requestJson = parameter is null
            ? JsonSerializer.Serialize(
                new AcerFunctionRequest(function),
                AcerJsonContext.Default.AcerFunctionRequest)
            : JsonSerializer.Serialize(
                new AcerParameterRequest(function, parameter),
                AcerJsonContext.Relaxed.AcerParameterRequest);
        return SendSerializedAsync(
            packetId,
            function,
            requestJson,
            readTimeoutMs,
            logFailures,
            cancellationToken);
    }

    private async Task<AcerResponse> SendSerializedAsync(
        uint packetId,
        string function,
        string requestJson,
        int? readTimeoutMs,
        bool logFailures,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeStarted) != 0, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(function);
        if (readTimeoutMs.HasValue)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(readTimeoutMs.Value);
        }

        TimeSpan effectiveTimeout = readTimeoutMs.HasValue
            ? TimeSpan.FromMilliseconds(readTimeoutMs.Value)
            : _requestTimeout;
        int maxAttempts = readTimeoutMs.HasValue ? 1 : 2;

        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            Exception? lastError = null;
            bool attemptedPlaintextFallback = false;

            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                try
                {
                    AcerResponse response = await ExecuteWithAuthAsync(
                        packetId,
                        function,
                        requestJson,
                        effectiveTimeout,
                        cancellationToken).ConfigureAwait(false);

                    if (response.IsSuccess)
                    {
                        if (_activeAesKey is not null)
                        {
                            _aesConfirmed = true;
                        }

                        return response;
                    }

                    if (_activeAesKey is not null && !_aesConfirmed && !attemptedPlaintextFallback)
                    {
                        attemptedPlaintextFallback = true;
                        AcerResponse? plaintextResponse = await TryPlaintextFallbackAsync(
                            packetId,
                            function,
                            requestJson,
                            effectiveTimeout,
                            latchOnAnyValidResponse: false,
                            cancellationToken).ConfigureAwait(false);
                        if (plaintextResponse is not null && plaintextResponse.IsSuccess)
                        {
                            return plaintextResponse;
                        }
                    }

                    RecordRejection(function, response, logFailures);
                    return response;
                }
                catch (OperationCanceledException)
                {
                    ResetConnection();
                    throw;
                }
                catch (Exception exception) when (
                    exception is CryptographicException or JsonException &&
                    _activeAesKey is not null &&
                    !attemptedPlaintextFallback)
                {
                    attemptedPlaintextFallback = true;
                    if (logFailures)
                    {
                        _logger.Info(
                            $"AcerService {function} AES decode failed ({exception.GetType().Name}); retrying in plaintext.");
                    }

                    AcerResponse? plaintextResponse = await TryPlaintextFallbackAsync(
                        packetId,
                        function,
                        requestJson,
                        effectiveTimeout,
                        latchOnAnyValidResponse: true,
                        cancellationToken).ConfigureAwait(false);
                    if (plaintextResponse is not null)
                    {
                        if (!plaintextResponse.IsSuccess)
                        {
                            RecordRejection(function, plaintextResponse, logFailures);
                        }

                        return plaintextResponse;
                    }

                    lastError = exception;
                    ResetConnection();
                    if (logFailures)
                    {
                        _logger.LogError(
                            $"AcerService {function} attempt {attempt + 1} failed (port {_port} listening={IsPortListening()})",
                            exception);
                    }
                }
                catch (TimeoutException exception)
                {
                    ResetConnection();
                    if (logFailures)
                    {
                        _logger.LogError(
                            $"AcerService {function} attempt {attempt + 1} timed out (port {_port} listening={IsPortListening()})",
                            exception);
                    }

                    if (readTimeoutMs.HasValue || packetId == AcerProtocol.SetPacket)
                    {
                        throw;
                    }

                    lastError = exception;
                    if (attempt + 1 < maxAttempts)
                    {
                        await Task.Delay(100, cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (Exception exception) when (
                    exception is IOException or SocketException or InvalidDataException or JsonException or CryptographicException)
                {
                    lastError = exception;
                    ResetConnection();
                    if (logFailures)
                    {
                        _logger.LogError(
                            $"AcerService {function} attempt {attempt + 1} failed (port {_port} listening={IsPortListening()})",
                            exception);
                    }

                    if (attempt + 1 < maxAttempts)
                    {
                        await Task.Delay(100, cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            if (lastError is TimeoutException timeoutException)
            {
                throw timeoutException;
            }

            throw new IOException($"AcerService request {function} failed.", lastError);
        }
        finally
        {
            _commandGate.Release();
        }
    }

    private async Task<AcerResponse> ExecuteWithAuthAsync(
        uint packetId,
        string function,
        string requestJson,
        TimeSpan readTimeout,
        CancellationToken cancellationToken)
    {
        await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);

        bool authenticatedThisCall = false;
        if (NeedsProactiveAuth())
        {
            AuthHandshakeResult proactiveAuth = await AuthenticateSessionWithReconnectAsync(
                cancellationToken).ConfigureAwait(false);
            if (!proactiveAuth.Success)
            {
                return proactiveAuth.FailureResponse ??
                    new AcerResponse(AuthRejectedResultCode, function, null, string.Empty);
            }

            authenticatedThisCall = true;
        }

        AcerResponse response = await SendPacketOnOpenConnectionAsync(
            packetId,
            function,
            requestJson,
            readTimeout,
            cancellationToken).ConfigureAwait(false);

        if (response.IsSuccess)
        {
            if (CurrentAuthMode == AcerServiceAuthMode.Unknown)
            {
                SetAuthMode(AcerServiceAuthMode.NotRequired);
            }

            return response;
        }

        if (response.Result == AuthRejectedResultCode && !authenticatedThisCall)
        {
            AuthHandshakeResult authResult = await AuthenticateSessionWithReconnectAsync(
                cancellationToken).ConfigureAwait(false);
            if (authResult.Success)
            {
                return await SendPacketOnOpenConnectionAsync(
                    packetId,
                    function,
                    requestJson,
                    readTimeout,
                    cancellationToken).ConfigureAwait(false);
            }
        }

        return response;
    }

    private async Task<AcerResponse?> TryPlaintextFallbackAsync(
        uint packetId,
        string function,
        string requestJson,
        TimeSpan readTimeout,
        bool latchOnAnyValidResponse,
        CancellationToken cancellationToken)
    {
        byte[]? previousKey = _activeAesKey;
        Aes? previousAes = _aes;
        bool previousUsingAes = UsingAes;
        ResetConnection();
        _activeAesKey = null;
        _aes = null;
        Volatile.Write(ref _usingAes, false);

        try
        {
            AcerResponse plaintextResponse = await ExecuteWithAuthAsync(
                packetId,
                function,
                requestJson,
                readTimeout,
                cancellationToken).ConfigureAwait(false);

            if (plaintextResponse.IsSuccess || latchOnAnyValidResponse)
            {
                _aesConfirmed = false;
                previousAes?.Dispose();
                if (previousKey is not null)
                {
                    CryptographicOperations.ZeroMemory(previousKey);
                }

                _logger.Info("AcerService fell back from AES to plaintext and latched plaintext mode.");
                return plaintextResponse;
            }

            ResetConnection();
            _activeAesKey = previousKey;
            _aes = previousAes;
            Volatile.Write(ref _usingAes, previousUsingAes);
            return null;
        }
        catch (OperationCanceledException)
        {
            ResetConnection();
            _activeAesKey = previousKey;
            _aes = previousAes;
            Volatile.Write(ref _usingAes, previousUsingAes);
            throw;
        }
        catch (Exception exception) when (
            exception is IOException or SocketException or TimeoutException or InvalidDataException or JsonException or CryptographicException)
        {
            ResetConnection();
            _activeAesKey = previousKey;
            _aes = previousAes;
            Volatile.Write(ref _usingAes, previousUsingAes);
            return null;
        }
        catch
        {
            ResetConnection();
            _activeAesKey = previousKey;
            _aes = previousAes;
            Volatile.Write(ref _usingAes, previousUsingAes);
            throw;
        }
    }

    private async Task<AuthHandshakeResult> AuthenticateSessionWithReconnectAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            return await AuthenticateSessionOnCurrentConnectionAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or SocketException or TimeoutException)
        {
            ResetConnection();
            await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
            return await AuthenticateSessionOnCurrentConnectionAsync(cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private async Task<AuthHandshakeResult> AuthenticateSessionOnCurrentConnectionAsync(
        CancellationToken cancellationToken)
    {
        string? model = _modelProvider();
        if (!AcerAgentAuth.IsValidModelName(model))
        {
            _logger.LogError(
                "AcerService authentication could not proceed because no valid system model name was available.");
            return AuthHandshakeResult.Failed(null);
        }

        string challengeRequestJson = JsonSerializer.Serialize(
            new AcerFunctionRequest(AcerProtocol.RequestChallenge),
            AcerJsonContext.Default.AcerFunctionRequest);
        AcerResponse challengeResponse = await SendPacketOnOpenConnectionAsync(
            AcerProtocol.InitializationPacket,
            AcerProtocol.RequestChallenge,
            challengeRequestJson,
            _requestTimeout,
            cancellationToken).ConfigureAwait(false);
        if (!AcerAgentAuth.TryParseChallengeResponse(challengeResponse, out AcerAgentChallenge? challenge) ||
            challenge is null)
        {
            RecordRejection(AcerProtocol.RequestChallenge, challengeResponse, logFailures: true);
            return AuthHandshakeResult.Failed(challengeResponse);
        }

        DateTimeOffset now = _clockProvider();
        string token = AcerAgentAuth.CreateToken(
            model!,
            challenge.Nonce,
            challenge.ExpireSeconds,
            now);

        string submitJson = JsonSerializer.Serialize(
            new AcerChallengeRequest(AcerProtocol.Challenge, challenge.Nonce, token),
            AcerJsonContext.Relaxed.AcerChallengeRequest);
        AcerResponse ackResponse = await SendPacketOnOpenConnectionAsync(
            AcerProtocol.InitializationPacket,
            AcerProtocol.Challenge,
            submitJson,
            _requestTimeout,
            cancellationToken).ConfigureAwait(false);
        if (!AcerAgentAuth.IsValidChallengeAck(ackResponse))
        {
            RecordRejection(AcerProtocol.Challenge, ackResponse, logFailures: true);
            return AuthHandshakeResult.Failed(ackResponse);
        }

        _sessionAuthenticated = true;
        _authExpiresAt = now.AddSeconds(challenge.ExpireSeconds);
        SetAuthMode(AcerServiceAuthMode.Required);
        if (_activeAesKey is not null)
        {
            _aesConfirmed = true;
        }

        return AuthHandshakeResult.Succeeded();
    }

    private bool NeedsProactiveAuth()
    {
        if (CurrentAuthMode != AcerServiceAuthMode.Required)
        {
            return false;
        }

        if (!_sessionAuthenticated)
        {
            return true;
        }

        DateTimeOffset now = _clockProvider();
        return now >= _authExpiresAt - AuthRenewalLeadTime;
    }

    private async Task EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        if (_client is not null && _stream is not null && IsSocketOpen(_client))
        {
            return;
        }

        ResetConnection();

        TcpClient client = new()
        {
            NoDelay = true
        };
        using CancellationTokenSource connectTimeout =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        connectTimeout.CancelAfter(_connectTimeout);

        try
        {
            await client.ConnectAsync(_host, _port, connectTimeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            client.Dispose();
            throw new TimeoutException($"AcerService connection to {_host}:{_port} timed out.");
        }
        catch
        {
            client.Dispose();
            throw;
        }

        _client = client;
        _stream = client.GetStream();
        _readBuffer ??= new byte[InitialReadBufferBytes];
        _readOffset = 0;
        _readCount = 0;
        _pendingMessages.Clear();
        _sessionAuthenticated = false;
        _authExpiresAt = DateTimeOffset.MinValue;
    }

    private async Task<AcerResponse> SendPacketOnOpenConnectionAsync(
        uint packetId,
        string expectedFunction,
        string requestJson,
        TimeSpan readTimeout,
        CancellationToken cancellationToken)
    {
        NetworkStream stream = _stream
            ?? throw new IOException("AcerService connection is not open.");
        byte[] packet = AcerPacketCodec.EncodeWithAes(packetId, requestJson, _aes);

        using CancellationTokenSource timeoutCts =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(readTimeout);

        try
        {
            await stream.WriteAsync(packet, timeoutCts.Token).ConfigureAwait(false);
            await stream.FlushAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"AcerService write for {expectedFunction} timed out.");
        }

        for (int drained = 0; drained <= MaxUnsolicitedEventsPerRequest; drained++)
        {
            string raw = await ReadNextJsonMessageAsync(
                stream,
                timeoutCts.Token,
                cancellationToken).ConfigureAwait(false);
            if (TryClassifyResponse(
                raw,
                packetId,
                expectedFunction,
                out AcerResponse? response,
                out bool isUnsolicitedEvent))
            {
                return response!;
            }

            if (!isUnsolicitedEvent)
            {
                throw new InvalidDataException(
                    $"AcerService returned an unexpected response for {expectedFunction}.");
            }
        }

        throw new InvalidDataException(
            $"AcerService exceeded the unsolicited event limit before replying to {expectedFunction}.");
    }

    private async Task<string> ReadNextJsonMessageAsync(
        NetworkStream stream,
        CancellationToken timeoutToken,
        CancellationToken callerToken)
    {
        if (_pendingMessages.Count > 0)
        {
            return _pendingMessages.Dequeue();
        }

        byte[] buffer = _readBuffer ??= new byte[InitialReadBufferBytes];
        while (true)
        {
            ExtractBufferedMessages();
            if (_pendingMessages.Count > 0)
            {
                return _pendingMessages.Dequeue();
            }

            if (_readOffset > 0)
            {
                if (_readCount > 0)
                {
                    Buffer.BlockCopy(buffer, _readOffset, buffer, 0, _readCount);
                }

                _readOffset = 0;
            }

            if (_readCount >= buffer.Length)
            {
                if (buffer.Length >= MaxResponseBytes)
                {
                    throw new InvalidDataException("AcerService response exceeded the maximum allowed size.");
                }

                int nextSize = Math.Min(buffer.Length * 2, MaxResponseBytes);
                byte[] grown = new byte[nextSize];
                if (_readCount > 0)
                {
                    Buffer.BlockCopy(buffer, 0, grown, 0, _readCount);
                }

                if (_activeAesKey is not null)
                {
                    CryptographicOperations.ZeroMemory(buffer);
                }

                buffer = grown;
                _readBuffer = grown;
            }

            int read;
            try
            {
                read = await stream.ReadAsync(
                    buffer.AsMemory(_readCount, buffer.Length - _readCount),
                    timeoutToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!callerToken.IsCancellationRequested)
            {
                if (_activeAesKey is not null && _readCount > 0)
                {
                    throw new CryptographicException(
                        "AcerService timed out before completing an AES-encrypted response.");
                }

                throw new TimeoutException("AcerService request timed out.");
            }

            if (read == 0)
            {
                if (_readCount == 0)
                {
                    throw new IOException("AcerService closed the connection without a response.");
                }

                if (_activeAesKey is not null)
                {
                    throw new CryptographicException(
                        "AcerService closed the connection with undecryptable AES payload.");
                }

                throw new InvalidDataException("AcerService returned an incomplete or invalid response.");
            }

            _readCount += read;
        }
    }

    private void ExtractBufferedMessages()
    {
        if (_aes is null)
        {
            ExtractPlaintextMessages();
        }
        else
        {
            ExtractAesMessages(_aes);
        }
    }

    private void ExtractPlaintextMessages()
    {
        byte[] buffer = _readBuffer!;
        while (_readCount > 0)
        {
            ReadOnlySpan<byte> span = buffer.AsSpan(_readOffset, _readCount);
            int skipped = SkipIgnorablePlaintextPrefix(span);
            if (skipped > 0)
            {
                ConsumeReadBytes(skipped);
                span = buffer.AsSpan(_readOffset, _readCount);
            }

            if (span.IsEmpty)
            {
                break;
            }

            if (IsPartialAcerMagic(span))
            {
                break;
            }

            if (span.Length >= 8 && span[..4].SequenceEqual(AcerMagic))
            {
                ConsumeReadBytes(8);
                continue;
            }

            if (span[0] != (byte)'{')
            {
                throw new JsonException("AcerService returned unexpected non-JSON data.");
            }

            if (!TryFindJsonObjectEnd(span, out int objectEndIndex))
            {
                break;
            }

            string json = Encoding.UTF8.GetString(span[..(objectEndIndex + 1)]);
            ConsumeReadBytes(objectEndIndex + 1);
            _pendingMessages.Enqueue(json);
        }
    }

    private void ExtractAesMessages(Aes aes)
    {
        byte[] buffer = _readBuffer!;
        while (_readCount > 0)
        {
            ReadOnlySpan<byte> span = buffer.AsSpan(_readOffset, _readCount);
            if (IsPartialAcerMagic(span))
            {
                break;
            }

            int payloadOffset = span.Length >= 8 && span[..4].SequenceEqual(AcerMagic) ? 8 : 0;
            ReadOnlySpan<byte> payload = span[payloadOffset..];
            if (payload.IsEmpty)
            {
                break;
            }

            int nextFrameOffset = FindNextAcerHeader(payload);
            if (nextFrameOffset >= 16 &&
                nextFrameOffset % 16 == 0 &&
                TryDecryptAndEnqueueMessages(payload[..nextFrameOffset], aes))
            {
                ConsumeReadBytes(payloadOffset + nextFrameOffset);
                continue;
            }

            if (payload.Length >= 16 &&
                payload.Length % 16 == 0 &&
                TryDecryptAndEnqueueMessages(payload, aes))
            {
                ConsumeReadBytes(span.Length);
                continue;
            }

            if (LooksLikeCompletePlaintextJson(payload))
            {
                throw new CryptographicException(
                    "AcerService returned plaintext JSON while AES encryption was active.");
            }

            break;
        }
    }

    private bool TryDecryptAndEnqueueMessages(ReadOnlySpan<byte> ciphertext, Aes aes)
    {
        byte[] plaintext = ArrayPool<byte>.Shared.Rent(ciphertext.Length);
        try
        {
            if (!aes.TryDecryptEcb(
                ciphertext,
                plaintext,
                PaddingMode.PKCS7,
                out int plaintextLength))
            {
                return false;
            }

            ReadOnlySpan<byte> decrypted = plaintext.AsSpan(0, plaintextLength);
            List<string> extracted = [];
            if (!TryExtractAllPlaintextJsonObjects(decrypted, extracted) || extracted.Count == 0)
            {
                return false;
            }

            foreach (string message in extracted)
            {
                _pendingMessages.Enqueue(message);
            }

            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext.AsSpan(0, ciphertext.Length));
            ArrayPool<byte>.Shared.Return(plaintext);
        }
    }

    private static bool TryExtractAllPlaintextJsonObjects(
        ReadOnlySpan<byte> source,
        List<string> results)
    {
        int offset = 0;
        while (offset < source.Length)
        {
            ReadOnlySpan<byte> remaining = source[offset..];
            int skipped = SkipIgnorablePlaintextPrefix(remaining);
            offset += skipped;
            if (offset >= source.Length)
            {
                break;
            }

            remaining = source[offset..];
            if (remaining.Length >= 8 && remaining[..4].SequenceEqual(AcerMagic))
            {
                offset += 8;
                continue;
            }

            if (remaining[0] != (byte)'{' ||
                !TryFindJsonObjectEnd(remaining, out int endIndex))
            {
                return false;
            }

            ReadOnlySpan<byte> objectSlice = remaining[..(endIndex + 1)];
            if (!IsValidJsonObject(objectSlice))
            {
                return false;
            }

            results.Add(Encoding.UTF8.GetString(objectSlice));
            offset += endIndex + 1;
        }

        return true;
    }

    private static bool LooksLikeCompletePlaintextJson(ReadOnlySpan<byte> payload)
    {
        int skipped = SkipIgnorablePlaintextPrefix(payload);
        ReadOnlySpan<byte> trimmed = payload[skipped..];
        if (trimmed.IsEmpty || trimmed[0] != (byte)'{')
        {
            return false;
        }

        return TryFindJsonObjectEnd(trimmed, out int endIndex) &&
            IsValidJsonObject(trimmed[..(endIndex + 1)]);
    }

    internal static bool IsValidJsonObject(ReadOnlySpan<byte> utf8Bytes)
    {
        try
        {
            Utf8JsonReader reader = new(utf8Bytes);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return false;
            }

            if (!reader.TrySkip())
            {
                return false;
            }

            return !reader.Read() && reader.BytesConsumed == utf8Bytes.Length;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryClassifyResponse(
        string raw,
        uint packetId,
        string expectedFunction,
        out AcerResponse? response,
        out bool isUnsolicitedEvent)
    {
        response = null;
        isUnsolicitedEvent = false;

        using JsonDocument document = JsonDocument.Parse(raw);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("AcerService response root is not a JSON object.");
        }

        bool hasRequest = root.TryGetProperty("request", out JsonElement requestElement);
        bool hasResult = root.TryGetProperty("result", out JsonElement resultElement);
        if (!hasRequest && !hasResult)
        {
            isUnsolicitedEvent = true;
            return false;
        }

        int result = hasResult ? ReadInt(resultElement, -1) : -1;
        bool requestIsNull = hasRequest && requestElement.ValueKind == JsonValueKind.Null;
        string? responseFunction = hasRequest && requestElement.ValueKind == JsonValueKind.String
            ? requestElement.GetString()
            : null;
        JsonElement? data = root.TryGetProperty("data", out JsonElement dataElement)
            ? dataElement.Clone()
            : null;

        if (!string.IsNullOrWhiteSpace(responseFunction))
        {
            if (!string.Equals(responseFunction, expectedFunction, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"AcerService response belonged to {responseFunction}, expected {expectedFunction}.");
            }

            response = new AcerResponse(result, responseFunction, data, raw);
            return true;
        }

        if (packetId == AcerProtocol.LightingEffectCapabilityPacket && hasResult)
        {
            response = new AcerResponse(result, string.Empty, data, raw);
            return true;
        }

        if (hasResult && (!requestIsNull || result != 0))
        {
            response = new AcerResponse(result, string.Empty, data, raw);
            return true;
        }

        throw new InvalidDataException(
            $"AcerService returned null or missing request for {expectedFunction}.");
    }

    private static int ReadInt(JsonElement property, int fallback) =>
        property.ValueKind switch
        {
            JsonValueKind.Number when property.TryGetInt32(out int value) => value,
            JsonValueKind.String when int.TryParse(
                property.GetString()?.Trim(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int value) => value,
            _ => fallback
        };

    private static int SkipIgnorablePlaintextPrefix(ReadOnlySpan<byte> span)
    {
        int index = 0;
        while (index < span.Length)
        {
            byte value = span[index];
            if (value is 0 or (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            {
                index++;
                continue;
            }

            break;
        }

        return index;
    }

    private static bool IsPartialAcerMagic(ReadOnlySpan<byte> span)
    {
        if (span.Length >= 8)
        {
            return false;
        }

        int prefixLength = Math.Min(span.Length, 4);
        return span[..prefixLength].SequenceEqual(AcerMagic[..prefixLength]);
    }

    private static int FindNextAcerHeader(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 24)
        {
            return -1;
        }

        int searchStart = 16;
        while (searchStart <= payload.Length - 8)
        {
            int relative = payload[searchStart..].IndexOf(AcerMagic);
            if (relative < 0)
            {
                return -1;
            }

            int candidate = searchStart + relative;
            if (candidate % 16 == 0)
            {
                return candidate;
            }

            searchStart = candidate + 1;
        }

        return -1;
    }

    private static bool TryFindJsonObjectEnd(ReadOnlySpan<byte> span, out int endIndex)
    {
        endIndex = -1;
        int depth = 0;
        bool inString = false;
        bool escaped = false;

        for (int index = 0; index < span.Length; index++)
        {
            byte value = span[index];
            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (value == (byte)'\\')
                {
                    escaped = true;
                }
                else if (value == (byte)'"')
                {
                    inString = false;
                }

                continue;
            }

            if (value == (byte)'"')
            {
                inString = true;
            }
            else if (value == (byte)'{')
            {
                depth++;
            }
            else if (value == (byte)'}')
            {
                depth--;
                if (depth == 0)
                {
                    endIndex = index;
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsSocketOpen(TcpClient client)
    {
        try
        {
            Socket socket = client.Client;
            return client.Connected &&
                !(socket.Poll(0, SelectMode.SelectRead) && socket.Available == 0);
        }
        catch
        {
            return false;
        }
    }

    private void ConsumeReadBytes(int count)
    {
        _readOffset += count;
        _readCount -= count;
        if (_readCount <= 0)
        {
            _readOffset = 0;
            _readCount = 0;
        }
    }

    private void SetAuthMode(AcerServiceAuthMode mode) =>
        Volatile.Write(ref _authMode, (int)mode);

    private void RecordRejection(string function, AcerResponse response, bool logFailures)
    {
        string sanitized = SanitizeRawForDiagnostics(function, response.Result, response.Raw);
        Volatile.Write(ref _lastRejectionRaw, sanitized);
        if (logFailures)
        {
            _logger.Info($"AcerService {function} returned result {response.Result}: {sanitized}");
        }
    }

    private void ResetConnection()
    {
        _pendingMessages.Clear();
        _readOffset = 0;
        _readCount = 0;
        if (_readBuffer is not null)
        {
            if (_activeAesKey is not null)
            {
                CryptographicOperations.ZeroMemory(_readBuffer);
            }

            if (_readBuffer.Length > InitialReadBufferBytes || _disposed)
            {
                _readBuffer = null;
            }
        }

        _sessionAuthenticated = false;
        _authExpiresAt = DateTimeOffset.MinValue;

        NetworkStream? stream = _stream;
        _stream = null;
        if (stream is not null)
        {
            try
            {
                stream.Dispose();
            }
            catch
            {
            }
        }

        TcpClient? client = _client;
        _client = null;
        if (client is not null)
        {
            try
            {
                client.Dispose();
            }
            catch
            {
            }
        }
    }

    private readonly record struct AuthHandshakeResult(bool Success, AcerResponse? FailureResponse)
    {
        public static AuthHandshakeResult Succeeded() => new(true, null);

        public static AuthHandshakeResult Failed(AcerResponse? failureResponse) =>
            new(false, failureResponse);
    }
}
