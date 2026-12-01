using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using PredatorLite.Core.Abstractions;
using PredatorLite.Core.Models;
using PredatorLite.Platform.Windows.Acer;
using PredatorLite.Platform.Windows.SystemIntegration;

namespace PredatorLite.Platform.Windows;

public sealed class PredatorPlatform : IPredatorPlatform
{
    private const int VersionProbeTimeoutMs = 500;
    private const int OptionalCapabilityProbeTimeoutMs = 500;
    private const int Backlight30sWriteTimeoutMs = 800;
    private const int LogoLightingDeviceId = 4;

    private static readonly TimeSpan DefaultBackendRetryTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan BackendInitialDelay = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan BackendMaximumDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ServiceStateRefreshInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan HardwareMonitorReadTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan HardwareMonitorShutdownTimeout = TimeSpan.FromSeconds(2);
    private static readonly (DeviceSettingId Id, string Function, bool Writable)[] ServiceDeviceSettings =
    [
        (DeviceSettingId.WindowsKey, AcerProtocol.WindowsKey, true),
        (DeviceSettingId.StickyKeys, AcerProtocol.StickyKeys, true),
        (DeviceSettingId.BootSound, AcerProtocol.BootSound, true),
        (DeviceSettingId.LcdOverdrive, AcerProtocol.LcdOverdrive, true),
        (DeviceSettingId.PanelDynamicRefresh, AcerProtocol.PanelDfrMode, true),
        (DeviceSettingId.SoundMode, AcerProtocol.SoundMode, true),
        (DeviceSettingId.BatteryBoost, AcerProtocol.BatteryBoost, false)
    ];

    private readonly AcerServiceClient _service;
    private readonly AcerSystemMonitorClient _systemMonitor;
    private readonly AcerWmiClient _wmi;
    private readonly AcerCareCenterClient _careCenter;
    private readonly IAppLogger _logger;
    private readonly IFanGuardOwnership? _fanGuardOwnership;
    private readonly Func<DeviceIdentity> _identityReader;
    private readonly Func<(bool? IsOnAcPower, int? BatteryPercent)> _powerStatusReader;
    private readonly Func<IReadOnlyList<int>> _refreshRatesReader;
    private readonly Func<int?> _currentRefreshRateReader;
    private readonly Func<CancellationToken, Task<bool?>> _keyboardTimeoutReader;
    private readonly bool _skipWmiProbes;
    private readonly bool _skipBatteryWmiProbe;
    private readonly TimeSpan _backendRetryTimeout;
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly SemaphoreSlim _probeGate = new(1, 1);
    private readonly WindowsCpuTelemetryReader _windowsCpuTelemetry;
    private readonly object _serviceStateRefreshSync = new();
    private readonly object _hardwareMonitorSync = new();
    private readonly List<Task> _hardwareMonitorCleanupTasks = [];

    private DeviceCapabilities? _capabilities;
    private PlatformStartupState? _startupState;
    private AcerMonitorTelemetry? _initialAcerTelemetry;
    private AcerAgentCapabilities _agentCapabilities = AcerAgentCapabilities.Empty;
    private AcerKeyboardInfo? _diagnosticsKeyboardInfo;
    private bool _keyboardInfoProbed;
    private WmiClassProbeResult? _cachedBatteryWmiProbe;
    private IReadOnlyList<WmiClassProbeResult> _cachedWmiProbes = [];
    private IReadOnlyList<string> _cachedDiscoveredWmiClasses = [];
    private bool _serviceReachable;
    private bool _serviceOperatingModeAvailable;
    private bool _connectedDevicesProbed;
    private bool _keyboardTimeoutUsesService;
    private OperatingMode? _operatingMode;
    private OperatingMode? _startupObservedOperatingMode;
    private bool _startupObservationAvailable;
    private GpuMuxMode? _gpuMuxMode;
    private int? _observedRawGpuMode;
    private FanMode? _fanMode;
    private bool _fanWriteOwned;
    private DateTimeOffset _nextServiceStateRefresh = DateTimeOffset.MinValue;
    private Task? _serviceStateRefreshTask;
    private readonly RetryBackoffState _serviceStateRefreshFailures = new();
    private HardwareMonitorSession? _hardwareMonitor;
    private bool _extendedTelemetryEnabled;
    private bool _fullProbeCompleted;
    private volatile bool _disposed;

    public PredatorPlatform(
        IAppLogger logger,
        IFanGuardOwnership? fanGuardOwnership = null)
        : this(
            logger,
            new AcerServiceClient(logger),
            new AcerSystemMonitorClient(logger),
            new AcerWmiClient(logger),
            new AcerCareCenterClient(logger),
            fanGuardOwnership)
    {
    }

    internal PredatorPlatform(
        IAppLogger logger,
        AcerServiceClient service,
        AcerSystemMonitorClient systemMonitor,
        AcerWmiClient wmi,
        AcerCareCenterClient careCenter,
        IFanGuardOwnership? fanGuardOwnership = null,
        Func<DeviceIdentity>? identityReader = null,
        Func<(bool? IsOnAcPower, int? BatteryPercent)>? powerStatusReader = null,
        Func<IReadOnlyList<int>>? refreshRatesReader = null,
        Func<int?>? currentRefreshRateReader = null,
        bool skipWmiProbes = false,
        bool skipBatteryWmiProbe = false,
        TimeSpan? backendRetryTimeout = null,
        Func<CancellationToken, Task<bool?>>? keyboardTimeoutReader = null)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(systemMonitor);
        ArgumentNullException.ThrowIfNull(wmi);
        ArgumentNullException.ThrowIfNull(careCenter);

        _logger = logger;
        _fanGuardOwnership = fanGuardOwnership;
        _service = service;
        _systemMonitor = systemMonitor;
        _wmi = wmi;
        _careCenter = careCenter;
        _identityReader = identityReader ?? SystemIdentityReader.Read;
        _powerStatusReader = powerStatusReader ?? PowerStatusReader.Read;
        _refreshRatesReader = refreshRatesReader ?? DisplayController.GetSupportedRefreshRates;
        _currentRefreshRateReader = currentRefreshRateReader ?? DisplayController.GetCurrentRefreshRate;
        _keyboardTimeoutReader = keyboardTimeoutReader ?? _wmi.ReadKeyboardTimeoutAsync;
        _skipWmiProbes = skipWmiProbes;
        _skipBatteryWmiProbe = skipBatteryWmiProbe;
        _backendRetryTimeout = backendRetryTimeout ?? DefaultBackendRetryTimeout;
        _windowsCpuTelemetry = new WindowsCpuTelemetryReader(logger);
    }

    public async Task<PlatformStartupState> ProbeStartupAsync(CancellationToken cancellationToken = default)
    {
        await _probeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_startupState is not null)
            {
                return _startupState;
            }

            Stopwatch stopwatch = Stopwatch.StartNew();
            Task<DeviceIdentity> identityTask = Task.Run(_identityReader, cancellationToken);
            Task<AcerResponse?> serviceModeTask = TryQueryAsync(
                AcerProtocol.OperatingMode,
                cancellationToken);
            Task<OperatingMode?> wmiModeTask = _skipWmiProbes
                ? Task.FromResult<OperatingMode?>(null)
                : _wmi.ReadOperatingModeAsync(cancellationToken);
            (bool? onAcPower, int? batteryPercent) = _powerStatusReader();

            await Task.WhenAll(identityTask, serviceModeTask, wmiModeTask).ConfigureAwait(false);
            DeviceIdentity identity = await identityTask.ConfigureAwait(false);
            AcerResponse? serviceMode = await serviceModeTask.ConfigureAwait(false);
            OperatingMode? wmiMode = await wmiModeTask.ConfigureAwait(false);
            bool serviceAvailable = serviceMode?.IsSuccess == true;
            bool wmiAvailable = wmiMode.HasValue;

            if (AcerControlStateParser.TryReadOperatingMode(serviceMode, out OperatingMode operatingMode))
            {
                SetVerifiedOperatingMode(operatingMode, allowStartupIdempotence: true);
            }
            else if (!serviceAvailable && wmiMode is OperatingMode fallbackMode)
            {
                SetVerifiedOperatingMode(fallbackMode, allowStartupIdempotence: true);
            }

            bool validated = HasTargetProfile(identity);
            bool shouldRetryStartup = !serviceAvailable &&
                !wmiAvailable &&
                (serviceMode is null || serviceMode.Result is 1 or 2);
            if (shouldRetryStartup)
            {
                serviceMode = await RetryStartupServiceModeAsync(stopwatch, cancellationToken)
                    .ConfigureAwait(false);
                serviceAvailable = serviceMode?.IsSuccess == true;
                if (AcerControlStateParser.TryReadOperatingMode(serviceMode, out operatingMode))
                {
                    SetVerifiedOperatingMode(operatingMode, allowStartupIdempotence: true);
                }
            }

            _serviceReachable = serviceMode is not null;
            _serviceOperatingModeAvailable = serviceAvailable;
            DeviceCapabilities capabilities = CreateCapabilities(
                identity,
                serviceAvailable,
                wmiAvailable,
                serviceOperatingModeAvailable: serviceAvailable);
            _capabilities = capabilities;
            _startupState = new PlatformStartupState(
                capabilities,
                new PowerState(onAcPower, batteryPercent),
                _operatingMode);
            _logger.Info(
                $"Startup control probe completed in {stopwatch.ElapsedMilliseconds} ms: " +
                $"AcerService={serviceAvailable}, WMI={wmiAvailable}, AuthMode={_service.CurrentAuthMode}, " +
                $"UsingAes={_service.UsingAes}, validated={validated}.");
            if (!serviceAvailable && !wmiAvailable)
            {
                bool controlPortListening = _service.IsPortListening();
                _logger.Info(
                    $"Startup control probe: Port {AcerProtocol.CommandPort} is " +
                    $"{(controlPortListening ? "LISTENING" : "NOT listening")} " +
                    $"(AuthMode={_service.CurrentAuthMode}, UsingAes={_service.UsingAes}).");
            }

            return _startupState;
        }
        finally
        {
            _probeGate.Release();
        }
    }

    public async Task<DeviceCapabilities> ProbeAsync(CancellationToken cancellationToken = default)
    {
        PlatformStartupState startup = _startupState ??
            await ProbeStartupAsync(cancellationToken).ConfigureAwait(false);

        await _probeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_fullProbeCompleted && _capabilities is not null)
            {
                return _capabilities;
            }

            Stopwatch stopwatch = Stopwatch.StartNew();
            DeviceIdentity identity = startup.Capabilities.Device;
            HardwareTargetProfile? profile = ResolveTargetProfile(identity);
            bool isValidatedTarget = HasTargetProfile(identity);

            Task<AcerMonitorTelemetry?> systemMonitorTask = _systemMonitor.ReadAsync(cancellationToken);
            Task<BatteryProbeResult> batteryTask = ProbeBatteryAsync(cancellationToken);
            Task<IReadOnlyList<int>> refreshRatesTask = Task.Run(
                _refreshRatesReader,
                cancellationToken);
            Task<ServiceProbeResult> serviceTask = ProbeServiceCapabilitiesAsync(
                startup.Capabilities.AcerServiceAvailable,
                profile,
                cancellationToken);

            ServiceProbeResult service = await serviceTask.ConfigureAwait(false);
            AcerMonitorTelemetry? initialTelemetry = await systemMonitorTask.ConfigureAwait(false);
            BatteryProbeResult battery = await batteryTask.ConfigureAwait(false);
            IReadOnlyList<int> refreshRates = await refreshRatesTask.ConfigureAwait(false);

            _cachedBatteryWmiProbe = battery.WmiProbe;
            _agentCapabilities = service.Capabilities;
            _serviceOperatingModeAvailable = service.OperatingModeAvailable;
            _connectedDevicesProbed = service.ConnectedDevicesProbed;

            bool serviceAvailable = service.ServiceAvailable;
            bool wmiAvailable = startup.Capabilities.AcerWmiAvailable;
            bool batteryWmiAvailable = battery.BatteryWmiAvailable;
            bool careCenterAvailable = battery.CareCenterAvailable;
            HardwareWriteBlockReason writeBlockReason = GetWriteBlockReason(
                serviceAvailable,
                wmiAvailable,
                careCenterAvailable,
                batteryWmiAvailable);
            bool operatingModeAvailable = HasControl(profile, HardwareControlCapabilities.OperatingMode) &&
                (service.OperatingModeAvailable || wmiAvailable);
            bool batteryControlAvailable = HasControl(profile, HardwareControlCapabilities.BatteryHealth) &&
                (batteryWmiAvailable || careCenterAvailable);
            bool lightingAvailable = HasControl(profile, HardwareControlCapabilities.Lighting) &&
                service.Lighting?.IsSuccess == true;
            bool logoLightingAvailable = ResolveLogoLightingAvailable(
                lightingAvailable,
                service.Capabilities.LogoDeviceSupported,
                isValidatedTarget);
            bool fanControlAvailable = HasControl(profile, HardwareControlCapabilities.FanControl) &&
                (service.Fan?.IsSuccess == true || wmiAvailable);
            bool gpuMuxAvailable = HasControl(profile, HardwareControlCapabilities.GpuMux) &&
                service.Gpu?.IsSuccess == true;

            _capabilities = new DeviceCapabilities
            {
                Device = identity,
                TargetProfileId = profile?.Id,
                IsValidatedTarget = isValidatedTarget,
                AuthorizedControls = profile?.AuthorizedControls ?? HardwareControlCapabilities.None,
                WriteBlockReason = writeBlockReason,
                CompatibilityMessage = GetCompatibilityMessage(identity, writeBlockReason),
                AcerServiceAvailable = serviceAvailable,
                AcerWmiAvailable = wmiAvailable,
                AcerSystemMonitorAvailable = initialTelemetry?.HasPrimaryTelemetry == true,
                AcerCareCenterAvailable = careCenterAvailable,
                BatteryWmiAvailable = batteryWmiAvailable,
                BatteryControlAvailable = batteryControlAvailable,
                ChargeLimitEnabled = battery.ChargeLimitEnabled,
                OperatingModeAvailable = operatingModeAvailable,
                LightingAvailable = lightingAvailable,
                LogoLightingAvailable = logoLightingAvailable,
                FanControlAvailable = fanControlAvailable,
                GpuMuxAvailable = gpuMuxAvailable,
                RefreshRates = refreshRates,
                DeviceSettings = service.DeviceSettings
            };

            _initialAcerTelemetry = initialTelemetry;
            _startupState = startup with
            {
                Capabilities = _capabilities,
                OperatingMode = _operatingMode
            };
            _fullProbeCompleted = true;
            _logger.Info($"Capability probe completed in {stopwatch.ElapsedMilliseconds} ms: " +
                $"{identity.Model}, BIOS {identity.BiosVersion}, AcerService={serviceAvailable}, " +
                $"AuthMode={_service.CurrentAuthMode}, UsingAes={_service.UsingAes}, " +
                $"OperatingMode={operatingModeAvailable}, Fan={fanControlAvailable}, " +
                $"Lighting={lightingAvailable}, Logo={logoLightingAvailable}, GpuMux={gpuMuxAvailable}, " +
                $"BatteryWmi={batteryWmiAvailable}, CareCenter={careCenterAvailable}, " +
                $"AcerSystemMonitor={_capabilities.AcerSystemMonitorAvailable}, " +
                $"WMI={wmiAvailable}, validated={_capabilities.IsValidatedTarget}.");
            return _capabilities;
        }
        finally
        {
            _probeGate.Release();
        }
    }

    public async Task<HardwareSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken = default)
    {
        AcerMonitorTelemetry? initialTelemetry = Interlocked.Exchange(ref _initialAcerTelemetry, null);
        Task<AcerMonitorTelemetry?> acerMonitorTask = initialTelemetry is not null
            ? Task.FromResult<AcerMonitorTelemetry?>(initialTelemetry)
            : _systemMonitor.ReadAsync(cancellationToken);
        Task<ExtraTelemetry> extraTask = ReadExtendedTelemetryAsync(cancellationToken);

        ScheduleServiceStateRefresh(cancellationToken);

        AcerMonitorTelemetry? acerMonitor = await acerMonitorTask.ConfigureAwait(false);
        AcerWmiSensorRequirements wmiRequirements =
            _capabilities?.AcerWmiAvailable == true
                ? GetRequiredWmiSensors(acerMonitor)
                : AcerWmiSensorRequirements.None;
        Task<AcerWmiSensorReadings> wmiTask = _wmi.ReadSensorsAsync(
            wmiRequirements,
            cancellationToken);
        Task<WindowsCpuTelemetry> windowsCpuTask =
            acerMonitor?.CpuLoadPercent is null || acerMonitor.CpuClockMhz is null
                ? Task.Run(_windowsCpuTelemetry.Read, cancellationToken)
                : Task.FromResult(new WindowsCpuTelemetry());
        ExtraTelemetry extra = await extraTask.ConfigureAwait(false);
        AcerWmiSensorReadings wmi = await wmiTask.ConfigureAwait(false);
        AcerWmiTelemetry wmiTelemetry = new(
            CpuTemperatureC: NormalizeTemperature(wmi.CpuTemperatureC),
            GpuTemperatureC: NormalizeTemperature(wmi.GpuTemperatureC),
            CpuFanRpm: NormalizeRpm(wmi.CpuFanRpm),
            GpuFanRpm: NormalizeRpm(wmi.GpuFanRpm));
        HardwareSnapshot telemetry = TelemetryMerger.Merge(
            acerMonitor,
            wmiTelemetry,
            extra,
            await windowsCpuTask.ConfigureAwait(false));
        (bool? onAc, int? batteryPercent) = _powerStatusReader();

        return telemetry with
        {
            BatteryPercent = batteryPercent,
            IsOnAcPower = onAc,
            DisplayRefreshRate = _currentRefreshRateReader(),
            OperatingMode = _operatingMode,
            GpuMuxMode = _gpuMuxMode,
            FanMode = _fanMode
        };
    }

    public void SetExtendedTelemetryEnabled(bool enabled)
    {
        HardwareMonitorSession? staleSession = null;
        lock (_hardwareMonitorSync)
        {
            if (_disposed || _extendedTelemetryEnabled == enabled)
            {
                return;
            }

            _extendedTelemetryEnabled = enabled;
            if (enabled)
            {
                _hardwareMonitor = new HardwareMonitorSession(
                    new HardwareMonitorReader(_logger),
                    _logger,
                    HardwareMonitorReadTimeout);
            }
            else
            {
                staleSession = _hardwareMonitor;
                _hardwareMonitor = null;
            }
        }

        if (staleSession is not null)
        {
            QueueHardwareMonitorCleanup(staleSession);
        }
    }

    private Task<ExtraTelemetry> ReadExtendedTelemetryAsync(
        CancellationToken cancellationToken)
    {
        HardwareMonitorSession? session;
        lock (_hardwareMonitorSync)
        {
            session = _hardwareMonitor;
        }

        return session?.ReadAsync(cancellationToken) ??
            Task.FromResult(new ExtraTelemetry());
    }

    private void QueueHardwareMonitorCleanup(HardwareMonitorSession session)
    {
        Task cleanupTask = session.DisposeAsync();
        lock (_hardwareMonitorSync)
        {
            _hardwareMonitorCleanupTasks.RemoveAll(task => task.IsCompleted);
            _hardwareMonitorCleanupTasks.Add(cleanupTask);
        }
    }

    public async Task<IReadOnlyDictionary<DeviceSettingId, DeviceSettingState>> ReadDeviceSettingsAsync(
        CancellationToken cancellationToken = default)
    {
        bool serviceReachable = _capabilities?.AcerServiceAvailable == true ||
            _serviceReachable ||
            await _service.IsAvailableAsync(cancellationToken).ConfigureAwait(false);
        HardwareTargetProfile? profile = _capabilities is null
            ? null
            : ResolveTargetProfile(_capabilities.Device);
        Dictionary<DeviceSettingId, DeviceSettingState> states =
            await QueryDeviceSettingsCoreAsync(
                serviceReachable,
                profile,
                cancellationToken).ConfigureAwait(false);
        if (_capabilities is not null)
        {
            _capabilities = _capabilities with { DeviceSettings = states };
        }

        return states;
    }

    public Task<ApplyResult> EnsureOperatingModeAsync(
        OperatingMode mode,
        CancellationToken cancellationToken = default) =>
        SetOperatingModeCoreAsync(mode, ensureCurrentState: true, cancellationToken);

    public Task<ApplyResult> SetOperatingModeAsync(
        OperatingMode mode,
        CancellationToken cancellationToken = default) =>
        SetOperatingModeCoreAsync(mode, ensureCurrentState: false, cancellationToken);

    private async Task<ApplyResult> SetOperatingModeCoreAsync(
        OperatingMode mode,
        bool ensureCurrentState,
        CancellationToken cancellationToken)
    {
        if (mode is not (
            OperatingMode.Silent or
            OperatingMode.Balanced or
            OperatingMode.Performance or
            OperatingMode.Turbo or
            OperatingMode.Eco))
        {
            return ApplyResult.Failure("The operating mode value is invalid.");
        }

        ApplyResult? blocked = EnsureWriteAllowed(HardwareControlCapabilities.OperatingMode);
        if (blocked is not null)
        {
            if (ensureCurrentState)
            {
                _startupObservationAvailable = false;
                _startupObservedOperatingMode = null;
            }

            return blocked;
        }

        if (_capabilities?.OperatingModeAvailable != true)
        {
            if (ensureCurrentState)
            {
                _startupObservationAvailable = false;
                _startupObservedOperatingMode = null;
            }

            return ApplyResult.Unsupported("Operating mode control is not available.");
        }

        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            OperatingMode? observedMode = null;
            if (ensureCurrentState)
            {
                observedMode = _startupObservationAvailable
                    ? _startupObservedOperatingMode
                    : await ReadOperatingModeWithRetryAsync(cancellationToken).ConfigureAwait(false);
            }

            _startupObservationAvailable = false;
            _startupObservedOperatingMode = null;
            if (ensureCurrentState && !observedMode.HasValue)
            {
                return ApplyResult.Failure("The operating mode could not be verified.");
            }

            if (observedMode == mode)
            {
                SetVerifiedOperatingMode(mode);
                _wmi.ApplyWindowsPowerOverlay(mode);
                return ApplyResult.Success($"Operating mode {mode} is already active.");
            }

            if (_capabilities.AcerServiceAvailable && _serviceOperatingModeAvailable)
            {
                AcerResponse response = await _service.SetAsync(
                    AcerProtocol.OperatingMode,
                    new JsonObject { ["mode"] = (int)mode },
                    cancellationToken).ConfigureAwait(false);
                if (response.IsSuccess && await VerifyIntAsync(
                        AcerProtocol.OperatingMode,
                        "mode",
                        (int)mode,
                        cancellationToken).ConfigureAwait(false))
                {
                    SetVerifiedOperatingMode(mode);
                    _wmi.ApplyWindowsPowerOverlay(mode);
                    return ApplyResult.Success($"Operating mode changed to {mode}.");
                }
            }

            if (_capabilities.AcerWmiAvailable &&
                await _wmi.SetOperatingModeAsync(mode, cancellationToken).ConfigureAwait(false))
            {
                OperatingMode? readBack = await _wmi.ReadOperatingModeAsync(cancellationToken).ConfigureAwait(false);
                if (readBack == mode)
                {
                    SetVerifiedOperatingMode(mode);
                    _wmi.ApplyWindowsPowerOverlay(mode);
                    return ApplyResult.Success($"Operating mode changed to {mode} through WMI.");
                }
            }

            return ApplyResult.Failure("The operating mode could not be verified.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogError($"Operating mode {mode} failed", exception);
            return ApplyResult.Failure(exception.Message);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public async Task<ApplyResult> SetFanModeAsync(
        FanMode mode,
        int cpuSpeedPercent = 50,
        int gpuSpeedPercent = 50,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(mode))
        {
            return ApplyResult.Failure("The fan mode value is invalid.");
        }

        ApplyResult? blocked = EnsureWriteAllowed(HardwareControlCapabilities.FanControl);
        if (blocked is not null)
        {
            return blocked;
        }

        if (_capabilities?.FanControlAvailable != true)
        {
            return ApplyResult.Unsupported("Fan control is not available.");
        }

        if (mode == FanMode.Custom && _operatingMode is OperatingMode.Silent or OperatingMode.Eco)
        {
            return ApplyResult.Unsupported("Custom fan control is disabled in Silent and Eco modes.");
        }

        int cpu = Math.Clamp(cpuSpeedPercent, 20, 100);
        int gpu = Math.Clamp(gpuSpeedPercent, 20, 100);
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        IFanGuardWriteLease? fanGuardLease = null;
        try
        {
            if (mode is (FanMode.Max or FanMode.Custom))
            {
                fanGuardLease = _fanGuardOwnership is null
                    ? null
                    : await _fanGuardOwnership.AcquireHardwareWriteLeaseAsync(cancellationToken)
                        .ConfigureAwait(false);
                if (fanGuardLease is null)
                {
                    return ApplyResult.Unsupported("FanGuard must be active before applying this fan mode.");
                }
            }

            if (_capabilities.AcerServiceAvailable)
            {
                JsonObject parameters = CreateFanParameters(
                    mode,
                    cpu,
                    gpu,
                    _agentCapabilities.SupportedFans);
                AcerResponse response = await _service.SetAsync(
                    AcerProtocol.FanControl,
                    parameters,
                    cancellationToken).ConfigureAwait(false);
                if (response.IsSuccess && await VerifyIntAsync(
                        AcerProtocol.FanControl,
                        "mode",
                        (int)mode,
                        cancellationToken).ConfigureAwait(false))
                {
                    if (fanGuardLease is not null && !fanGuardLease.IsValid)
                    {
                        return await RestoreAfterFanGuardLossAsync().ConfigureAwait(false);
                    }

                    _fanMode = mode;
                    _fanWriteOwned = mode is FanMode.Max or FanMode.Custom;
                    return ApplyResult.Success($"Fan mode changed to {mode}.");
                }
            }

            if (fanGuardLease is not null && !fanGuardLease.IsValid)
            {
                return await RestoreAfterFanGuardLossAsync().ConfigureAwait(false);
            }

            if (_capabilities.AcerWmiAvailable)
            {
                bool applied = await _wmi.SetFanModeAsync(mode, cpu, gpu, cancellationToken)
                    .ConfigureAwait(false);
                if (applied)
                {
                    if (fanGuardLease is not null && !fanGuardLease.IsValid)
                    {
                        return await RestoreAfterFanGuardLossAsync().ConfigureAwait(false);
                    }

                    _fanMode = mode;
                    _fanWriteOwned = mode is FanMode.Max or FanMode.Custom;
                    return ApplyResult.Success($"Fan mode changed to {mode} through WMI.");
                }
            }

            if (mode is FanMode.Max or FanMode.Custom)
            {
                await SetFanModeCoreWithoutValidationAsync(FanMode.Auto, CancellationToken.None)
                    .ConfigureAwait(false);
                _fanMode = FanMode.Auto;
                _fanWriteOwned = false;
            }

            return mode is FanMode.Max or FanMode.Custom
                ? ApplyResult.Failure("The fan mode could not be applied and was restored to Auto.")
                : ApplyResult.Failure("The fan mode could not be applied.");
        }
        catch (Exception exception)
        {
            if (mode is FanMode.Max or FanMode.Custom)
            {
                try
                {
                    await SetFanModeCoreWithoutValidationAsync(FanMode.Auto, CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch
                {
                }

                _fanMode = FanMode.Auto;
                _fanWriteOwned = false;
            }

            _logger.LogError($"Fan mode {mode} failed", exception);
            return mode is FanMode.Max or FanMode.Custom
                ? ApplyResult.Failure($"{exception.Message}; fan control was restored to Auto.")
                : ApplyResult.Failure(exception.Message);
        }
        finally
        {
            if (fanGuardLease is not null)
            {
                await fanGuardLease.DisposeAsync().ConfigureAwait(false);
            }

            _operationGate.Release();
        }
    }

    public async Task<ApplyResult> SetGpuMuxModeAsync(
        GpuMuxMode mode,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(mode))
        {
            return ApplyResult.Failure("The GPU routing mode value is invalid.");
        }

        ApplyResult? blocked = EnsureWriteAllowed(HardwareControlCapabilities.GpuMux);
        if (blocked is not null)
        {
            return blocked;
        }

        if (_capabilities?.GpuMuxAvailable != true)
        {
            return ApplyResult.Unsupported("GPU MUX control is not available.");
        }

        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            GpuMuxMode? previous = _gpuMuxMode;
            int wireMode = AcerControlStateParser.ResolveGpuWireMode(
                mode,
                _agentCapabilities.GpuModeCapabilityMask,
                _observedRawGpuMode);
            AcerResponse response = await _service.SetAsync(
                AcerProtocol.GpuMode,
                new JsonObject { ["mode"] = wireMode },
                cancellationToken).ConfigureAwait(false);
            bool verified = response.IsSuccess && await VerifyIntAsync(
                AcerProtocol.GpuMode,
                "mode",
                wireMode,
                cancellationToken).ConfigureAwait(false);
            if (!verified)
            {
                return ApplyResult.Failure("The GPU routing mode could not be verified.");
            }

            _gpuMuxMode = mode;
            _observedRawGpuMode = wireMode;
            bool changed = !previous.HasValue || previous.Value != mode;
            return ApplyResult.Success(
                mode == GpuMuxMode.Hybrid
                    ? "Hybrid graphics mode selected."
                    : "Discrete GPU mode selected.",
                requiresReboot: changed);
        }
        catch (Exception exception)
        {
            _logger.LogError($"GPU MUX mode {mode} failed", exception);
            return ApplyResult.Failure(exception.Message);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public async Task<ApplyResult> SetChargeLimitAsync(
        bool limitTo80Percent,
        CancellationToken cancellationToken = default)
    {
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ApplyResult? blocked = EnsureWriteAllowed(HardwareControlCapabilities.BatteryHealth);
            if (blocked is not null)
            {
                return blocked;
            }

            if (_capabilities?.BatteryControlAvailable != true)
            {
                return ApplyResult.Unsupported("Battery charge limiting is not available.");
            }

            if (_capabilities.BatteryWmiAvailable)
            {
                bool applied = await _wmi.SetChargeLimitAsync(limitTo80Percent, cancellationToken)
                    .ConfigureAwait(false);
                bool? readBack = applied
                    ? await _wmi.ReadChargeLimitAsync(cancellationToken).ConfigureAwait(false)
                    : null;
                if (readBack == limitTo80Percent)
                {
                    return ApplyResult.Success(limitTo80Percent
                        ? "Battery charge limit set to 80%."
                        : "Battery charge limit set to 100%.");
                }
            }

            if (_capabilities.AcerCareCenterAvailable)
            {
                bool applied = await _careCenter.SetChargeLimitEnabledAsync(
                    limitTo80Percent,
                    cancellationToken).ConfigureAwait(false);
                if (applied)
                {
                    return ApplyResult.Success(limitTo80Percent
                        ? "Battery charge limit set to 80% through Acer Care Center."
                        : "Battery charge limit set to 100% through Acer Care Center.");
                }
            }

            return ApplyResult.Failure("The battery charge limit could not be verified.");
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public async Task<ApplyResult> SetLightingAsync(
        LightingProfile profile,
        CancellationToken cancellationToken = default)
    {
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ApplyResult? blocked = EnsureWriteAllowed(HardwareControlCapabilities.Lighting);
            if (blocked is not null)
            {
                return blocked;
            }

            if (_capabilities?.LightingAvailable != true)
            {
                return ApplyResult.Unsupported("Keyboard lighting is not available.");
            }

            if (!Enum.IsDefined(profile.Effect))
            {
                return ApplyResult.Failure("The lighting effect value is invalid.");
            }

            AcerResponse keyboard = await _service.SetAsync(
                AcerProtocol.Lighting,
                LightingPayloadFactory.CreateKeyboardPayload(profile),
                cancellationToken).ConfigureAwait(false);
            if (!keyboard.IsSuccess)
            {
                return ApplyResult.Failure("Keyboard lighting was rejected by AcerService.");
            }

            if (!_capabilities.LogoLightingAvailable)
            {
                return ApplyResult.Success("Keyboard lighting applied.");
            }

            AcerResponse logo = await _service.SetAsync(
                AcerProtocol.Lighting,
                LightingPayloadFactory.CreateLogoPayload(profile),
                cancellationToken).ConfigureAwait(false);
            if (!logo.IsSuccess)
            {
                return ApplyResult.Failure(
                    "Keyboard lighting applied, but logo lighting could not be verified.");
            }

            return ApplyResult.Success("Keyboard and logo lighting applied.");
        }
        catch (Exception exception)
        {
            _logger.LogError("Lighting update failed", exception);
            return ApplyResult.Failure(exception.Message);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public async Task<ApplyResult> SetDeviceSettingAsync(
        DeviceSettingId setting,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await SetDeviceSettingCoreAsync(setting, enabled, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private async Task<ApplyResult> SetDeviceSettingCoreAsync(
        DeviceSettingId setting,
        bool enabled,
        CancellationToken cancellationToken)
    {
        ApplyResult? blocked = EnsureWriteAllowed(HardwareControlCapabilities.DeviceSettings);
        if (blocked is not null)
        {
            return blocked;
        }

        DeviceSettingState? state = null;
        if (_capabilities?.DeviceSettings.TryGetValue(setting, out DeviceSettingState? cachedState) == true)
        {
            state = cachedState;
        }
        else
        {
            IReadOnlyDictionary<DeviceSettingId, DeviceSettingState> states =
                await ReadDeviceSettingsAsync(cancellationToken).ConfigureAwait(false);
            states.TryGetValue(setting, out state);
        }

        if (state is null || !state.IsSupported || !state.IsWritable)
        {
            return ApplyResult.Unsupported($"{setting} is not writable on this device.");
        }

        if (setting == DeviceSettingId.KeyboardBacklightTimeout)
        {
            if (!_keyboardTimeoutUsesService && !_skipWmiProbes)
            {
                bool applied = await _wmi.SetKeyboardTimeoutAsync(enabled, cancellationToken)
                    .ConfigureAwait(false);
                bool? readBack = applied
                    ? await _keyboardTimeoutReader(cancellationToken).ConfigureAwait(false)
                    : null;
                if (readBack == enabled)
                {
                    UpdateCachedDeviceSetting(setting, enabled);
                    return ApplyResult.Success($"{setting} changed.");
                }
            }

            if (_keyboardTimeoutUsesService || _capabilities?.AcerServiceAvailable == true)
            {
                bool appliedViaService = await SetBacklight30sAsync(enabled, cancellationToken)
                    .ConfigureAwait(false);
                if (appliedViaService)
                {
                    UpdateCachedDeviceSetting(setting, enabled);
                    return ApplyResult.Success($"{setting} changed.");
                }
            }

            return ApplyResult.Failure($"{setting} could not be verified.");
        }

        string? function = ToServiceFunction(setting);
        if (function is null)
        {
            return ApplyResult.Unsupported($"{setting} has no service command.");
        }

        string property = setting is DeviceSettingId.SoundMode or DeviceSettingId.PanelDynamicRefresh
            ? "mode"
            : "status";
        try
        {
            AcerResponse response = await _service.SetAsync(
                function,
                new JsonObject { [property] = enabled ? 1 : 0 },
                cancellationToken).ConfigureAwait(false);
            if (response.IsSuccess && await VerifyIntAsync(
                    function,
                    property,
                    enabled ? 1 : 0,
                    cancellationToken).ConfigureAwait(false))
            {
                UpdateCachedDeviceSetting(setting, enabled);
                return ApplyResult.Success($"{setting} changed.");
            }

            if (setting == DeviceSettingId.LcdOverdrive &&
                !_skipWmiProbes &&
                await _wmi.SetLcdOverdriveAsync(enabled, cancellationToken).ConfigureAwait(false))
            {
                UpdateCachedDeviceSetting(setting, enabled);
                return ApplyResult.Success("LCD overdrive changed through WMI.");
            }

            return ApplyResult.Failure($"{setting} could not be verified.");
        }
        catch (Exception exception)
        {
            _logger.LogError($"Device setting {setting} failed", exception);
            return ApplyResult.Failure(exception.Message);
        }
    }

    public async Task<ApplyResult> SetRefreshRateAsync(
        int refreshRate,
        bool enableOverdrive,
        CancellationToken cancellationToken = default)
    {
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ApplyResult? blocked = EnsureWriteAllowed(HardwareControlCapabilities.Display);
            if (blocked is not null)
            {
                return blocked;
            }

            int? previousRefreshRate = DisplayController.GetCurrentRefreshRate();
            bool changed = await Task.Run(
                () => DisplayController.SetRefreshRate(refreshRate),
                cancellationToken).ConfigureAwait(false);
            if (!changed || DisplayController.GetCurrentRefreshRate() != refreshRate)
            {
                return ApplyResult.Failure($"Refresh rate {refreshRate} Hz could not be applied.");
            }

            if (_capabilities?.DeviceSettings.TryGetValue(
                    DeviceSettingId.LcdOverdrive,
                    out DeviceSettingState? overdrive) == true &&
                overdrive.IsSupported)
            {
                ApplyResult overdriveResult = await SetDeviceSettingCoreAsync(
                    DeviceSettingId.LcdOverdrive,
                    enableOverdrive,
                    cancellationToken).ConfigureAwait(false);
                if (!overdriveResult.IsSuccess)
                {
                    bool rolledBack = previousRefreshRate is int previous &&
                        await Task.Run(
                            () => DisplayController.SetRefreshRate(previous) &&
                                DisplayController.GetCurrentRefreshRate() == previous,
                            cancellationToken).ConfigureAwait(false);
                    return ApplyResult.Failure(rolledBack
                        ? $"Overdrive failed; refresh rate was restored: {overdriveResult.Message}"
                        : $"Refresh rate changed, but overdrive failed and could not be restored: {overdriveResult.Message}");
                }
            }

            return ApplyResult.Success($"Display refresh rate changed to {refreshRate} Hz.");
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public Task<IReadOnlyList<ManagedServiceInfo>> GetManagedServicesAsync(
        CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<ManagedServiceInfo>>(ServiceInspector.Read, cancellationToken);

    public async Task<ControlInterfaceDiagnostics> GetControlInterfaceDiagnosticsAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Task keyboardInfoTask = EnsureDiagnosticsKeyboardInfoAsync(cancellationToken);
        IReadOnlyList<WmiClassProbeResult> wmiProbes = _cachedWmiProbes;
        IReadOnlyList<string> discoveredWmiClasses = _cachedDiscoveredWmiClasses;
        if (wmiProbes.Count == 0)
        {
            if (_skipWmiProbes)
            {
                wmiProbes = _cachedBatteryWmiProbe is null ? [] : [_cachedBatteryWmiProbe];
            }
            else
            {
                Task<WmiClassProbeResult> gamingTask = _wmi.ProbeClassAsync(
                    AcerProtocol.GamingClass,
                    cancellationToken);
                Task<WmiClassProbeResult> apgeTask = _wmi.ProbeClassAsync(
                    AcerProtocol.ApgeClass,
                    cancellationToken);
                Task<WmiClassProbeResult> batteryTask = _cachedBatteryWmiProbe is not null
                    ? Task.FromResult(_cachedBatteryWmiProbe)
                    : _wmi.ProbeClassAsync(AcerProtocol.BatteryClass, cancellationToken);
                Task<IReadOnlyList<string>> discoverTask = discoveredWmiClasses.Count > 0
                    ? Task.FromResult(discoveredWmiClasses)
                    : _wmi.DiscoverAcerWmiClassesAsync(cancellationToken);

                await Task.WhenAll(gamingTask, apgeTask, batteryTask, discoverTask).ConfigureAwait(false);
                wmiProbes = MergeWmiProbes(
                    [await gamingTask.ConfigureAwait(false), await apgeTask.ConfigureAwait(false)],
                    await batteryTask.ConfigureAwait(false));
                discoveredWmiClasses = await discoverTask.ConfigureAwait(false);
                _cachedWmiProbes = wmiProbes;
                _cachedDiscoveredWmiClasses = discoveredWmiClasses;
            }
        }
        else if (discoveredWmiClasses.Count == 0 && !_skipWmiProbes)
        {
            discoveredWmiClasses = await _wmi.DiscoverAcerWmiClassesAsync(cancellationToken).ConfigureAwait(false);
            _cachedDiscoveredWmiClasses = discoveredWmiClasses;
        }

        await keyboardInfoTask.ConfigureAwait(false);
        AcerServiceProbeDiagnostics serviceProbe = BuildAcerServiceProbeDiagnostics();
        return await Task.Run(
            () => ControlInterfaceDiagnosticsCollector.Read(
                serviceProbe,
                wmiProbes,
                discoveredWmiClasses,
                cancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        Task? serviceStateRefreshTask;
        lock (_serviceStateRefreshSync)
        {
            _disposed = true;
            serviceStateRefreshTask = _serviceStateRefreshTask;
        }

        if (serviceStateRefreshTask is not null)
        {
            try
            {
                await serviceStateRefreshTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        HardwareMonitorSession? staleSession;
        lock (_hardwareMonitorSync)
        {
            _extendedTelemetryEnabled = false;
            staleSession = _hardwareMonitor;
            _hardwareMonitor = null;
        }

        if (staleSession is not null)
        {
            QueueHardwareMonitorCleanup(staleSession);
        }

        Task[] hardwareMonitorCleanupTasks;
        lock (_hardwareMonitorSync)
        {
            hardwareMonitorCleanupTasks = _hardwareMonitorCleanupTasks.ToArray();
        }

        if (hardwareMonitorCleanupTasks.Length > 0)
        {
            try
            {
                await Task.WhenAll(hardwareMonitorCleanupTasks)
                    .WaitAsync(HardwareMonitorShutdownTimeout)
                    .ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                _logger.LogError(
                    "LibreHardwareMonitor cleanup exceeded the shutdown timeout.");
            }
        }

        try
        {
            if (_fanWriteOwned && _fanMode is FanMode.Max or FanMode.Custom)
            {
                await SetFanModeCoreWithoutValidationAsync(FanMode.Auto, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch
        {
        }

        await _systemMonitor.DisposeAsync().ConfigureAwait(false);
        await _service.DisposeAsync().ConfigureAwait(false);
        _probeGate.Dispose();
        _operationGate.Dispose();
    }

    private async Task<AcerResponse?> RetryStartupServiceModeAsync(
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        TimeSpan remaining = _backendRetryTimeout - stopwatch.Elapsed;
        if (remaining <= TimeSpan.Zero)
        {
            return null;
        }

        using CancellationTokenSource deadline =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(remaining);
        TimeSpan delay = BackendInitialDelay;
        try
        {
            while (!deadline.IsCancellationRequested)
            {
                await Task.Delay(delay, deadline.Token).ConfigureAwait(false);
                AcerResponse? response = await TryQueryAsync(
                    AcerProtocol.OperatingMode,
                    deadline.Token).ConfigureAwait(false);
                if (response?.IsSuccess == true)
                {
                    return response;
                }

                if (response is not null && response.Result is not (1 or 2))
                {
                    return response;
                }

                delay = TimeSpan.FromTicks(Math.Min(
                    delay.Ticks * 2,
                    BackendMaximumDelay.Ticks));
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.Info("Startup control backend probe reached its 10 second deadline.");
        }

        return null;
    }

    private async Task<OperatingMode?> ReadOperatingModeWithRetryAsync(
        CancellationToken cancellationToken)
    {
        using CancellationTokenSource deadline =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_backendRetryTimeout);
        TimeSpan delay = BackendInitialDelay;
        try
        {
            while (!deadline.IsCancellationRequested)
            {
                OperatingMode? mode = await ReadOperatingModeOnceAsync(deadline.Token)
                    .ConfigureAwait(false);
                if (mode.HasValue)
                {
                    return mode;
                }

                await Task.Delay(delay, deadline.Token).ConfigureAwait(false);
                delay = TimeSpan.FromTicks(Math.Min(
                    delay.Ticks * 2,
                    BackendMaximumDelay.Ticks));
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.Info("Operating mode read reached its 10 second deadline.");
        }

        return null;
    }

    private async Task<OperatingMode?> ReadOperatingModeOnceAsync(
        CancellationToken cancellationToken)
    {
        if (_capabilities?.AcerServiceAvailable == true && _serviceOperatingModeAvailable)
        {
            AcerResponse? response = await TryQueryAsync(
                AcerProtocol.OperatingMode,
                cancellationToken).ConfigureAwait(false);
            if (AcerControlStateParser.TryReadOperatingMode(response, out OperatingMode mode))
            {
                return mode;
            }
        }

        return _capabilities?.AcerWmiAvailable == true && !_skipWmiProbes
            ? await _wmi.ReadOperatingModeAsync(cancellationToken).ConfigureAwait(false)
            : null;
    }

    private async Task<BatteryProbeResult> ProbeBatteryAsync(
        CancellationToken cancellationToken)
    {
        WmiClassProbeResult wmiProbe = _skipBatteryWmiProbe || _skipWmiProbes
            ? new WmiClassProbeResult(AcerProtocol.BatteryClass, Available: false, ErrorCode: "Skipped", Detail: null)
            : await _wmi.ProbeClassAsync(AcerProtocol.BatteryClass, cancellationToken).ConfigureAwait(false);

        if (wmiProbe.Available)
        {
            bool? wmiEnabled = await _wmi.ReadChargeLimitAsync(cancellationToken).ConfigureAwait(false);
            if (wmiEnabled.HasValue)
            {
                return new BatteryProbeResult(
                    BatteryWmiAvailable: true,
                    CareCenterAvailable: false,
                    ChargeLimitEnabled: wmiEnabled,
                    WmiProbe: wmiProbe);
            }
        }

        bool? careCenterEnabled = await _careCenter.GetChargeLimitEnabledAsync(cancellationToken)
            .ConfigureAwait(false);
        return new BatteryProbeResult(
            BatteryWmiAvailable: false,
            CareCenterAvailable: careCenterEnabled.HasValue,
            ChargeLimitEnabled: careCenterEnabled,
            WmiProbe: wmiProbe);
    }

    private static List<WmiClassProbeResult> MergeWmiProbes(
        IReadOnlyList<WmiClassProbeResult> controlProbes,
        WmiClassProbeResult batteryProbe)
    {
        List<WmiClassProbeResult> merged = new(controlProbes.Count + 1);
        merged.AddRange(controlProbes);
        if (!merged.Any(probe => string.Equals(
                probe.ClassName,
                batteryProbe.ClassName,
                StringComparison.OrdinalIgnoreCase)))
        {
            merged.Add(batteryProbe);
        }

        return merged;
    }

    private async Task<ServiceProbeResult> ProbeServiceCapabilitiesAsync(
        bool startupServiceOperatingModeAvailable,
        HardwareTargetProfile? profile,
        CancellationToken cancellationToken)
    {
        bool backendDiscovered = !startupServiceOperatingModeAvailable;
        bool operatingModeAvailable = startupServiceOperatingModeAvailable;
        AcerResponse? operating = null;
        if (!operatingModeAvailable)
        {
            operating = await TryQueryAsync(
                AcerProtocol.OperatingMode,
                cancellationToken).ConfigureAwait(false);
            operatingModeAvailable = operating?.IsSuccess == true;
            if (AcerControlStateParser.TryReadOperatingMode(operating, out OperatingMode mode))
            {
                SetVerifiedOperatingMode(mode);
            }
        }

        bool serviceReachable = operatingModeAvailable ||
            _serviceReachable ||
            operating is not null ||
            _service.IsPortListening();
        _serviceReachable = serviceReachable;

        string? version = null;
        IReadOnlyList<OperatingMode> supportedOperatingModes = [];
        IReadOnlyList<AcerFanDescriptor> supportedFans = [];
        int? gpuModeCapabilityMask = null;
        IReadOnlyList<int> supportedAudioModes = [];
        IReadOnlyList<AcerConnectedDeviceInfo> connectedDevices = [];
        bool connectedDevicesProbed = false;
        AcerResponse? fan = null;
        AcerResponse? lighting = null;
        AcerResponse? logoDevice = null;
        AcerResponse? gpu = null;

        if (serviceReachable)
        {
            fan = await TryQueryAsync(AcerProtocol.FanControl, cancellationToken).ConfigureAwait(false);
            lighting = await TryQueryAsync(AcerProtocol.Lighting, cancellationToken).ConfigureAwait(false);
            if (lighting?.IsSuccess == true)
            {
                logoDevice = await TryQueryLightingDeviceAsync(LogoLightingDeviceId, cancellationToken)
                    .ConfigureAwait(false);
            }

            gpu = await TryQueryAsync(AcerProtocol.GpuMode, cancellationToken).ConfigureAwait(false);
        }

        Dictionary<DeviceSettingId, DeviceSettingState> settings =
            await QueryDeviceSettingsCoreAsync(
                serviceReachable,
                profile,
                cancellationToken).ConfigureAwait(false);

        if (backendDiscovered && operatingModeAvailable)
        {
            AcerResponse? latestOperating = await TryQueryAsync(
                AcerProtocol.OperatingMode,
                cancellationToken).ConfigureAwait(false);
            if (AcerControlStateParser.TryReadOperatingMode(latestOperating, out OperatingMode mode))
            {
                SetVerifiedOperatingMode(mode, allowStartupIdempotence: true);
            }
        }

        if (serviceReachable)
        {
            AcerResponse? operatingModesResponse = await TryInitializeAsync(
                AcerProtocol.SupportOperatingModeCapability,
                OptionalCapabilityProbeTimeoutMs,
                cancellationToken).ConfigureAwait(false);
            if (AcerControlStateParser.TryReadSupportedOperatingModes(
                    operatingModesResponse,
                    out IReadOnlyList<OperatingMode> parsedModes))
            {
                supportedOperatingModes = parsedModes;
            }

            AcerResponse? fanCapResponse = await TryInitializeAsync(
                AcerProtocol.SupportFanControl,
                OptionalCapabilityProbeTimeoutMs,
                cancellationToken).ConfigureAwait(false);
            if (AcerControlStateParser.TryReadSupportedFans(
                    fanCapResponse,
                    out IReadOnlyList<AcerFanDescriptor> parsedFans))
            {
                supportedFans = parsedFans;
            }

            AcerResponse? gpuMaskResponse = await TryInitializeAsync(
                AcerProtocol.SupportGpuModeCapability,
                OptionalCapabilityProbeTimeoutMs,
                cancellationToken).ConfigureAwait(false);
            if (AcerControlStateParser.TryReadGpuModeCapabilityMask(gpuMaskResponse, out int parsedMask))
            {
                gpuModeCapabilityMask = parsedMask;
            }

            // Keep SUPPORT_AUDIO_MODE, GET_CONNECTED_DEVICE, and trailing VERSION in ProbeAsync to
            // preserve the documented single-attempt optional probe and session-ordering contracts.
            // Diagnostics-only SUPPORT_KEYBOARD_INFO is deferred to GetControlInterfaceDiagnosticsAsync.
            AcerResponse? audioCapResponse = await TryInitializeAsync(
                AcerProtocol.SupportAudioMode,
                OptionalCapabilityProbeTimeoutMs,
                cancellationToken).ConfigureAwait(false);
            if (AcerControlStateParser.TryReadSupportedAudioModes(
                    audioCapResponse,
                    out IReadOnlyList<int> parsedAudioModes))
            {
                supportedAudioModes = parsedAudioModes;
            }

            AcerResponse? connectedDevicesResponse = await TryQueryConnectedDevicesAsync(
                OptionalCapabilityProbeTimeoutMs,
                cancellationToken).ConfigureAwait(false);
            if (AcerControlStateParser.TryReadConnectedDevices(
                    connectedDevicesResponse,
                    out IReadOnlyList<AcerConnectedDeviceInfo> parsedDevices))
            {
                connectedDevices = parsedDevices;
                connectedDevicesProbed = true;
            }

            // Probe VERSION last: some AASSvc builds silently ignore VERSION and timeout resets the socket.
            AcerResponse? versionResponse = await TryInitializeAsync(
                AcerProtocol.Version,
                VersionProbeTimeoutMs,
                cancellationToken).ConfigureAwait(false);
            if (AcerControlStateParser.TryReadVersion(versionResponse, out string? parsedVersion))
            {
                version = parsedVersion;
            }
        }

        if (AcerControlStateParser.TryReadFanMode(fan, out FanMode fanMode))
        {
            _fanMode = fanMode;
        }

        if (AcerControlStateParser.TryReadGpuMuxMode(gpu, out GpuMuxMode gpuMode, out int rawGpuMode))
        {
            _gpuMuxMode = gpuMode;
            _observedRawGpuMode = rawGpuMode;
        }

        bool? logoDeviceSupported = ResolveLogoDeviceSupported(
            logoDevice,
            connectedDevices,
            connectedDevicesProbed);
        AcerAgentCapabilities agentCapabilities = new(
            Version: version,
            SupportedOperatingModes: supportedOperatingModes,
            SupportedFans: supportedFans,
            SupportGpuModeFlag: null,
            GpuModeCapabilityMask: gpuModeCapabilityMask,
            SupportLcdOverdrive: null,
            SupportedAudioModes: supportedAudioModes,
            KeyboardInfo: null,
            ConnectedDevices: connectedDevices,
            LogoDeviceSupported: logoDeviceSupported);

        bool anyServiceDeviceSettingSupported = settings.Values.Any(state =>
            state.IsSupported &&
            (state.Id != DeviceSettingId.KeyboardBacklightTimeout || _keyboardTimeoutUsesService));
        bool serviceAvailable = operatingModeAvailable ||
            fan?.IsSuccess == true ||
            lighting?.IsSuccess == true ||
            gpu?.IsSuccess == true ||
            supportedOperatingModes.Count > 0 ||
            supportedFans.Count > 0 ||
            gpuModeCapabilityMask.HasValue ||
            anyServiceDeviceSettingSupported;

        ResetServiceStateRefreshSchedule();
        return new ServiceProbeResult(
            ServiceAvailable: serviceAvailable,
            OperatingModeAvailable: operatingModeAvailable,
            ConnectedDevicesProbed: connectedDevicesProbed,
            Fan: fan,
            Lighting: lighting,
            Gpu: gpu,
            Capabilities: agentCapabilities,
            DeviceSettings: settings);
    }

    internal static bool? ResolveLogoDeviceSupported(
        AcerResponse? logoDeviceResponse,
        IReadOnlyList<AcerConnectedDeviceInfo> connectedDevices,
        bool connectedDevicesProbed)
    {
        if (logoDeviceResponse?.IsSuccess == true ||
            (connectedDevicesProbed && AcerControlStateParser.HasLogoConnectedDevice(connectedDevices)))
        {
            return true;
        }

        if (logoDeviceResponse is { IsSuccess: false })
        {
            return false;
        }

        return null;
    }

    internal static bool ResolveLogoLightingAvailable(
        bool lightingAvailable,
        bool? logoDeviceSupported,
        bool isValidatedTarget) =>
        lightingAvailable && (logoDeviceSupported ?? isValidatedTarget);

    private AcerServiceProbeDiagnostics BuildAcerServiceProbeDiagnostics()
    {
        string[] supportedFans = _agentCapabilities.SupportedFans
            .Select(fan => string.Create(
                CultureInfo.InvariantCulture,
                $"{fan.FanName} ({fan.FanIndex})"))
            .ToArray();
        AcerKeyboardInfo? keyboardInfo = Volatile.Read(ref _diagnosticsKeyboardInfo) ?? _agentCapabilities.KeyboardInfo;
        return new AcerServiceProbeDiagnostics(
            Port46933Listening: _service.IsPortListening(),
            AuthMode: _service.CurrentAuthMode.ToString(),
            UsingAes: _service.UsingAes,
            Version: _agentCapabilities.Version,
            LastRejectionRaw: _service.LastRejectionRaw,
            OperatingModeSupported: _serviceOperatingModeAvailable,
            SupportedOperatingModes: _agentCapabilities.SupportedOperatingModes,
            SupportedFans: supportedFans,
            GpuModeCapabilityMask: _agentCapabilities.GpuModeCapabilityMask,
            KeyboardLedType: keyboardInfo?.KeyboardLedType,
            LogoDeviceSupported: _agentCapabilities.LogoDeviceSupported,
            ConnectedDeviceCount: _connectedDevicesProbed
                ? _agentCapabilities.ConnectedDevices.Count
                : null);
    }

    private async Task EnsureDiagnosticsKeyboardInfoAsync(CancellationToken cancellationToken)
    {
        if (!_serviceReachable || Volatile.Read(ref _keyboardInfoProbed))
        {
            return;
        }

        AcerResponse? keyboardCapResponse = await TryInitializeAsync(
            AcerProtocol.SupportKeyboardInfo,
            OptionalCapabilityProbeTimeoutMs,
            cancellationToken).ConfigureAwait(false);
        if (AcerControlStateParser.TryReadKeyboardInfo(
                keyboardCapResponse,
                out AcerKeyboardInfo? parsedKeyboardInfo))
        {
            Volatile.Write(ref _diagnosticsKeyboardInfo, parsedKeyboardInfo);
        }

        Volatile.Write(ref _keyboardInfoProbed, true);
    }

    private void UpdateCachedDeviceSetting(DeviceSettingId setting, bool enabled)
    {
        DeviceCapabilities? capabilities = _capabilities;
        if (capabilities is null ||
            !capabilities.DeviceSettings.TryGetValue(setting, out DeviceSettingState? existing) ||
            existing.Enabled == enabled)
        {
            return;
        }

        Dictionary<DeviceSettingId, DeviceSettingState> updated = new(capabilities.DeviceSettings)
        {
            [setting] = existing with { Enabled = enabled }
        };
        _capabilities = capabilities with { DeviceSettings = updated };
    }

    private static DeviceCapabilities CreateCapabilities(
        DeviceIdentity identity,
        bool serviceAvailable,
        bool wmiAvailable,
        bool serviceOperatingModeAvailable = false)
    {
        HardwareTargetProfile? profile = ResolveTargetProfile(identity);
        HardwareWriteBlockReason writeBlockReason = GetWriteBlockReason(
            serviceAvailable,
            wmiAvailable);
        return new DeviceCapabilities
        {
            Device = identity,
            TargetProfileId = profile?.Id,
            IsValidatedTarget = HardwareTargetProfileCatalog.TryResolve(identity, out _),
            AuthorizedControls = profile?.AuthorizedControls ?? HardwareControlCapabilities.None,
            WriteBlockReason = writeBlockReason,
            CompatibilityMessage = GetCompatibilityMessage(identity, writeBlockReason),
            AcerServiceAvailable = serviceAvailable,
            AcerWmiAvailable = wmiAvailable,
            OperatingModeAvailable = HasControl(profile, HardwareControlCapabilities.OperatingMode) &&
                (serviceOperatingModeAvailable || wmiAvailable),
            FanControlAvailable = HasControl(profile, HardwareControlCapabilities.FanControl) &&
                wmiAvailable
        };
    }

    internal static HardwareWriteBlockReason GetWriteBlockReason(
        bool serviceAvailable,
        bool wmiAvailable,
        bool careCenterAvailable = false,
        bool batteryWmiAvailable = false)
    {
        return serviceAvailable || wmiAvailable || careCenterAvailable || batteryWmiAvailable
            ? HardwareWriteBlockReason.None
            : HardwareWriteBlockReason.ControlBackendUnavailable;
    }

    private static HardwareTargetProfile? ResolveTargetProfile(DeviceIdentity identity) =>
        HardwareTargetProfileCatalog.TryResolve(identity, out HardwareTargetProfile? profile)
            ? profile
            : HardwareTargetProfileCatalog.GenericProfile;

    private static bool HasControl(
        HardwareTargetProfile? profile,
        HardwareControlCapabilities control) =>
        profile?.ControlProfiles.Any(profileControl => profileControl.Control == control) == true;

    private static bool HasTargetProfile(DeviceIdentity identity) =>
        HardwareTargetProfileCatalog.TryResolve(identity, out _);

    private static string GetCompatibilityMessage(
        DeviceIdentity identity,
        HardwareWriteBlockReason writeBlockReason) => writeBlockReason switch
        {
            HardwareWriteBlockReason.None =>
                $"Hardware control is available for {identity.Model} BIOS {identity.BiosVersion}.",
            HardwareWriteBlockReason.ControlBackendUnavailable =>
                "No supported Acer control backend is available; hardware writes are disabled.",
            HardwareWriteBlockReason.ControlNotAuthorized =>
                "The current hardware profile does not authorize this control.",
            _ => "Hardware writes are disabled."
        };

    private void SetVerifiedOperatingMode(OperatingMode mode, bool allowStartupIdempotence = false)
    {
        _operatingMode = mode;
        if (allowStartupIdempotence)
        {
            _startupObservedOperatingMode = mode;
            _startupObservationAvailable = true;
        }
    }

    private void ScheduleServiceStateRefresh(CancellationToken cancellationToken)
    {
        if (_capabilities?.AcerServiceAvailable != true)
        {
            return;
        }

        lock (_serviceStateRefreshSync)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (_disposed ||
                now < _nextServiceStateRefresh ||
                _serviceStateRefreshTask is { IsCompleted: false })
            {
                return;
            }

            _nextServiceStateRefresh = now.Add(ServiceStateRefreshInterval);
            _serviceStateRefreshTask = RefreshServiceStateAsync(cancellationToken);
        }
    }

    private async Task RefreshServiceStateAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_serviceOperatingModeAvailable)
            {
                AcerResponse operating = await _service.QueryQuietlyAsync(
                        AcerProtocol.OperatingMode,
                        cancellationToken)
                    .ConfigureAwait(false);
                if (AcerControlStateParser.TryReadOperatingMode(operating, out OperatingMode operatingMode))
                {
                    SetVerifiedOperatingMode(operatingMode);
                }
            }

            if (_capabilities?.FanControlAvailable == true)
            {
                AcerResponse fan = await _service.QueryQuietlyAsync(AcerProtocol.FanControl, cancellationToken)
                    .ConfigureAwait(false);
                if (AcerControlStateParser.TryReadFanMode(fan, out FanMode fanMode))
                {
                    _fanMode = fanMode;
                }
            }

            if (_capabilities?.GpuMuxAvailable == true)
            {
                AcerResponse gpu = await _service.QueryQuietlyAsync(AcerProtocol.GpuMode, cancellationToken)
                    .ConfigureAwait(false);
                if (AcerControlStateParser.TryReadGpuMuxMode(gpu, out GpuMuxMode gpuMode, out int rawGpuMode))
                {
                    _gpuMuxMode = gpuMode;
                    _observedRawGpuMode = rawGpuMode;
                }
            }

            bool logRecovery;
            lock (_serviceStateRefreshSync)
            {
                logRecovery = _serviceStateRefreshFailures.Reset();
                _nextServiceStateRefresh = DateTimeOffset.UtcNow.Add(ServiceStateRefreshInterval);
            }

            if (logRecovery)
            {
                _logger.Info("AcerService state refresh recovered.");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            RetryBackoffDecision retry;
            lock (_serviceStateRefreshSync)
            {
                retry = _serviceStateRefreshFailures.RegisterFailure();
                _nextServiceStateRefresh = DateTimeOffset.UtcNow.Add(
                    retry.Delay);
            }

            if (retry.ShouldLog)
            {
                _logger.LogError("AcerService state refresh failed; retries are backed off", exception);
            }
        }
    }

    private void ResetServiceStateRefreshSchedule()
    {
        lock (_serviceStateRefreshSync)
        {
            _serviceStateRefreshFailures.Reset();
            _nextServiceStateRefresh = DateTimeOffset.UtcNow.Add(ServiceStateRefreshInterval);
        }
    }

    private async Task<Dictionary<DeviceSettingId, DeviceSettingState>> QueryDeviceSettingsCoreAsync(
        bool serviceReachable,
        HardwareTargetProfile? profile,
        CancellationToken cancellationToken)
    {
        Dictionary<DeviceSettingId, DeviceSettingState> states = [];
        bool writesAuthorized = HasControl(profile, HardwareControlCapabilities.DeviceSettings);
        Task<bool?> wmiKeyboardTimeoutTask = _skipWmiProbes
            ? Task.FromResult<bool?>(null)
            : _keyboardTimeoutReader(cancellationToken);

        foreach ((DeviceSettingId id, string function, bool writable) in ServiceDeviceSettings)
        {
            if (profile?.UnsupportedDeviceSettings.Contains(id) == true)
            {
                states[id] = new DeviceSettingState(
                    id,
                    false,
                    false,
                    null,
                    "Not supported by this hardware profile");
                continue;
            }

            if (!serviceReachable)
            {
                states[id] = new DeviceSettingState(id, false, false, null, "AcerService unavailable");
                continue;
            }

            AcerResponse? response = await TryQueryAsync(function, cancellationToken).ConfigureAwait(false);
            string property = id is DeviceSettingId.SoundMode or DeviceSettingId.PanelDynamicRefresh ? "mode" : "status";
            int value = 0;
            bool supported = response?.IsSuccess == true && response.TryGetInt(property, out value);
            states[id] = new DeviceSettingState(
                id,
                supported,
                supported && writable && writesAuthorized,
                supported ? value != 0 : null,
                response is null ? "Query failed" : response.Result switch
                {
                    2 => "Not supported by AcerService",
                    3 => "Unavailable on this panel",
                    0 => null,
                    _ => $"AcerService result {response.Result}"
                });
        }

        bool? ledTimeout = await wmiKeyboardTimeoutTask.ConfigureAwait(false);
        if (ledTimeout.HasValue)
        {
            _keyboardTimeoutUsesService = false;
            states[DeviceSettingId.KeyboardBacklightTimeout] = new DeviceSettingState(
                DeviceSettingId.KeyboardBacklightTimeout,
                true,
                writesAuthorized,
                ledTimeout,
                null);
        }
        else if (serviceReachable)
        {
            AcerResponse? backlight30s = await TryQueryAsync(AcerProtocol.Backlight30s, cancellationToken)
                .ConfigureAwait(false);
            int statusValue = 0;
            bool supportedViaService = backlight30s?.IsSuccess == true &&
                backlight30s.TryGetInt("status", out statusValue);
            _keyboardTimeoutUsesService = supportedViaService;
            states[DeviceSettingId.KeyboardBacklightTimeout] = new DeviceSettingState(
                DeviceSettingId.KeyboardBacklightTimeout,
                supportedViaService,
                supportedViaService && writesAuthorized,
                supportedViaService ? statusValue != 0 : null,
                supportedViaService ? null : "APGe WMI unavailable");
        }
        else
        {
            _keyboardTimeoutUsesService = false;
            states[DeviceSettingId.KeyboardBacklightTimeout] = new DeviceSettingState(
                DeviceSettingId.KeyboardBacklightTimeout,
                false,
                false,
                null,
                "APGe WMI unavailable");
        }

        return states;
    }

    private async Task<bool> SetBacklight30sAsync(bool enabled, CancellationToken cancellationToken)
    {
        int expected = enabled ? 1 : 0;
        try
        {
            AcerResponse response = await _service.SetAsync(
                AcerProtocol.Backlight30s,
                new JsonObject { ["status"] = expected },
                Backlight30sWriteTimeoutMs,
                cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccess)
            {
                return false;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or OperationCanceledException)
        {
            // Some AASSvc builds apply BACKLIGHT_30S without sending a write reply; verify via read-back.
            _logger.Info($"BACKLIGHT_30S write did not receive an immediate reply ({exception.Message}); verifying via read-back.");
        }

        return await VerifyIntAsync(
            AcerProtocol.Backlight30s,
            "status",
            expected,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<AcerResponse?> TryQueryAsync(string function, CancellationToken cancellationToken)
    {
        try
        {
            return await _service.QueryAsync(function, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            _logger.Info($"AcerService capability query {function} timed out.");
            return null;
        }
        catch (Exception exception)
        {
            _logger.LogError($"AcerService capability query {function} failed", exception);
            return null;
        }
    }

    private async Task<AcerResponse?> TryInitializeAsync(
        string function,
        int? readTimeoutMs,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _service.InitializeAsync(function, readTimeoutMs, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.Info($"AcerService capability init {function} unavailable: {exception.Message}");
            return null;
        }
    }

    private async Task<AcerResponse?> TryQueryConnectedDevicesAsync(
        int? readTimeoutMs,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _service.QueryConnectedDevicesAsync(readTimeoutMs, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.Info($"AcerService GET_CONNECTED_DEVICE unavailable: {exception.Message}");
            return null;
        }
    }

    private async Task<AcerResponse?> TryQueryLightingDeviceAsync(
        int device,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _service.QueryLightingDeviceAsync(device, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.Info($"AcerService LIGHTING device {device} probe unavailable: {exception.Message}");
            return null;
        }
    }

    private async Task<bool> VerifyIntAsync(
        string function,
        string property,
        int expected,
        CancellationToken cancellationToken)
    {
        await Task.Delay(150, cancellationToken).ConfigureAwait(false);
        AcerResponse? response = await TryQueryAsync(function, cancellationToken).ConfigureAwait(false);
        return response?.IsSuccess == true && response.TryGetInt(property, out int value) && value == expected;
    }

    private ApplyResult? EnsureWriteAllowed(HardwareControlCapabilities control)
    {
        if (_capabilities is null)
        {
            return ApplyResult.Failure("Hardware capabilities have not been probed.");
        }

        HardwareTargetProfile? profile = ResolveTargetProfile(_capabilities.Device);
        HardwareControlProfile? policy = profile?.ControlProfiles.FirstOrDefault(
            profileControl => profileControl.Control == control);
        if (policy is null)
        {
            return ApplyResult.Unsupported(
                "The current hardware profile does not authorize this control.");
        }

        if (control != HardwareControlCapabilities.Display && !_capabilities.CanWriteHardware)
        {
            return ApplyResult.Unsupported(_capabilities.CompatibilityMessage);
        }

        return IsTransportAvailable(_capabilities, policy)
            ? null
            : ApplyResult.Unsupported("The profile-authorized control backend is unavailable.");
    }

    internal static bool IsTransportAvailable(
        DeviceCapabilities capabilities,
        HardwareControlProfile policy) =>
        IsTransportAvailable(capabilities, policy.Control, policy.PrimaryTransport) ||
        (policy.FallbackTransport is HardwareTransportKind fallback &&
            IsTransportAvailable(capabilities, policy.Control, fallback));

    private static bool IsTransportAvailable(
        DeviceCapabilities capabilities,
        HardwareControlCapabilities control,
        HardwareTransportKind transport) => transport switch
        {
            HardwareTransportKind.AcerService => capabilities.AcerServiceAvailable,
            HardwareTransportKind.AcerWmi => control == HardwareControlCapabilities.BatteryHealth
                ? capabilities.BatteryWmiAvailable
                : capabilities.AcerWmiAvailable,
            HardwareTransportKind.AcerCareCenter => capabilities.AcerCareCenterAvailable,
            HardwareTransportKind.WindowsDisplay => capabilities.RefreshRates.Count > 0,
            _ => false
        };

    private async Task<ApplyResult> RestoreAfterFanGuardLossAsync()
    {
        await SetFanModeCoreWithoutValidationAsync(FanMode.Auto, CancellationToken.None)
            .ConfigureAwait(false);
        _fanMode = FanMode.Auto;
        _fanWriteOwned = false;
        return ApplyResult.Failure(
            "FanGuard became inactive during the fan write; fan control was restored to Auto.");
    }

    private async Task SetFanModeCoreWithoutValidationAsync(FanMode mode, CancellationToken cancellationToken)
    {
        try
        {
            AcerResponse response = await _service.SetAsync(
                AcerProtocol.FanControl,
                CreateFanParameters(mode, 50, 50, _agentCapabilities.SupportedFans),
                cancellationToken).ConfigureAwait(false);
            if (response.IsSuccess &&
                await VerifyIntAsync(
                    AcerProtocol.FanControl,
                    "mode",
                    (int)mode,
                    cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            if (!_skipWmiProbes)
            {
                await _wmi.SetFanModeAsync(mode, 50, 50, cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            if (!_skipWmiProbes)
            {
                await _wmi.SetFanModeAsync(mode, 50, 50, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    internal static JsonObject CreateFanParameters(
        FanMode mode,
        int cpu,
        int gpu,
        IReadOnlyList<AcerFanDescriptor>? supportedFans = null)
    {
        int clampedCpu = Math.Clamp(cpu, 20, 100);
        int clampedGpu = Math.Clamp(gpu, 20, 100);
        JsonObject parameters = new() { ["mode"] = (int)mode };
        if (mode is not (FanMode.Auto or FanMode.Custom))
        {
            return parameters;
        }

        bool automatic = mode == FanMode.Auto;
        if (supportedFans is null || supportedFans.Count == 0)
        {
            parameters["custom_fan_data"] = new JsonArray
            {
                (JsonNode)new JsonObject
                {
                    ["fan_custom_auto"] = automatic ? 1 : 0,
                    ["fan_custom_speed"] = clampedCpu,
                    ["fan_name"] = "CPU"
                },
                (JsonNode)new JsonObject
                {
                    ["fan_custom_auto"] = automatic ? 1 : 0,
                    ["fan_custom_speed"] = clampedGpu,
                    ["fan_name"] = "GPU"
                }
            };
            return parameters;
        }

        JsonArray customFans = [];
        foreach (AcerFanDescriptor fan in supportedFans)
        {
            int targetSpeed = ResolveDynamicFanSpeed(fan, automatic, clampedCpu, clampedGpu);
            customFans.Add((JsonNode)new JsonObject
            {
                ["fan_custom_auto"] = automatic ? 1 : 0,
                ["fan_custom_speed"] = targetSpeed,
                ["fan_index"] = fan.FanIndex,
                ["fan_name"] = fan.FanName
            });
        }

        parameters["custom_fan_data"] = customFans;
        return parameters;
    }

    private static int ResolveDynamicFanSpeed(
        AcerFanDescriptor fan,
        bool automatic,
        int clampedCpu,
        int clampedGpu)
    {
        int effectiveMinimum = Math.Max(20, Math.Clamp(fan.MinimumCustomSpeed, 0, 100));
        int effectiveMaximum = Math.Max(effectiveMinimum, Math.Clamp(fan.MaximumCustomSpeed, 0, 100));
        if (automatic)
        {
            return Math.Clamp(50, effectiveMinimum, effectiveMaximum);
        }

        int requested = fan.FanName.StartsWith("CPU", StringComparison.OrdinalIgnoreCase)
            ? clampedCpu
            : fan.FanName.StartsWith("GPU", StringComparison.OrdinalIgnoreCase)
                ? clampedGpu
                : Math.Max(clampedCpu, clampedGpu);
        int upperBound = requested >= 100 ? 100 : effectiveMaximum;
        return Math.Clamp(requested, effectiveMinimum, upperBound);
    }

    private static string? ToServiceFunction(DeviceSettingId setting) => setting switch
    {
        DeviceSettingId.WindowsKey => AcerProtocol.WindowsKey,
        DeviceSettingId.StickyKeys => AcerProtocol.StickyKeys,
        DeviceSettingId.BootSound => AcerProtocol.BootSound,
        DeviceSettingId.LcdOverdrive => AcerProtocol.LcdOverdrive,
        DeviceSettingId.PanelDynamicRefresh => AcerProtocol.PanelDfrMode,
        DeviceSettingId.SoundMode => AcerProtocol.SoundMode,
        _ => null
    };

    private sealed record BatteryProbeResult(
        bool BatteryWmiAvailable,
        bool CareCenterAvailable,
        bool? ChargeLimitEnabled,
        WmiClassProbeResult WmiProbe);

    private sealed record ServiceProbeResult(
        bool ServiceAvailable,
        bool OperatingModeAvailable,
        bool ConnectedDevicesProbed,
        AcerResponse? Fan,
        AcerResponse? Lighting,
        AcerResponse? Gpu,
        AcerAgentCapabilities Capabilities,
        IReadOnlyDictionary<DeviceSettingId, DeviceSettingState> DeviceSettings);

    internal static AcerWmiSensorRequirements GetRequiredWmiSensors(AcerMonitorTelemetry? telemetry)
    {
        AcerWmiSensorRequirements requirements = AcerWmiSensorRequirements.None;
        if (telemetry?.CpuTemperatureC is null)
        {
            requirements |= AcerWmiSensorRequirements.CpuTemperature;
        }

        if (telemetry?.GpuTemperatureC is null)
        {
            requirements |= AcerWmiSensorRequirements.GpuTemperature;
        }

        if (telemetry?.CpuFanRpm is null)
        {
            requirements |= AcerWmiSensorRequirements.CpuFan;
        }

        if (telemetry?.GpuFanRpm is null)
        {
            requirements |= AcerWmiSensorRequirements.GpuFan;
        }

        return requirements;
    }

    private static int? NormalizeTemperature(int? value) => value is > 0 and < 130 ? value : null;

    private static int? NormalizeRpm(int? value) => value is > 0 and < 20000
        ? (int)(Math.Round(value.Value / 100d) * 100)
        : null;
}
