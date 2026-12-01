using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PredatorLite.App.Services;
using PredatorLite.Core.Abstractions;
using PredatorLite.Core.Models;
using PredatorLite.Core.Services;

namespace PredatorLite.App.ViewModels;

public partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    private static readonly OperatingMode[] CycleModes =
    [
        OperatingMode.Silent,
        OperatingMode.Balanced,
        OperatingMode.Performance,
        OperatingMode.Turbo
    ];

    private readonly IPredatorPlatform _platform;
    private readonly ISettingsStore _settingsStore;
    private readonly IAppLogger _logger;
    private readonly IModeKeySource _modeKeySource;
    private readonly FanGuardClient _fanGuard;
    private readonly LocalizationService _localization;
    private readonly IUserInteraction _interaction;
    private readonly IStartupRegistration _startupRegistration;
    private readonly IApplicationUpdateService? _updateService;
    private readonly ApplicationReleaseVersion _applicationReleaseVersion;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly SemaphoreSlim _hardwareGate = new(1, 1);
    private readonly SemaphoreSlim _servicesGate = new(1, 1);
    private readonly SemaphoreSlim _telemetryWakeup = new(0, 1);
    private readonly CancellationTokenSource _lifetime = new();

    private AppSettings _settings = new();
    private DeviceCapabilities? _capabilities;
    private HardwareSnapshot _snapshot = new();
    private HardwareSnapshot? _lastUiSnapshot;
    private HardwareSnapshot? _lastOsdSnapshot;
    private IReadOnlyDictionary<DeviceSettingId, DeviceSettingState> _deviceSettingStates =
        new Dictionary<DeviceSettingId, DeviceSettingState>();
    private Task? _monitorTask;
    private Task? _criticalInitializationTask;
    private Task? _deferredInitializationTask;
    private Task? _servicesLoadTask;
    private OperatingMode? _pendingStartupMode;
    private bool _startupRestoreAwaitingBackend;
    private bool? _lastAcState;
    private bool _customFanActive;
    private FanCurve? _activeFanCurve;
    private int _lastCpuFanTarget = -1;
    private int _lastGpuFanTarget = -1;
    private DateTimeOffset _lastFanWrite = DateTimeOffset.MinValue;
    private int _telemetryFailureCount;
    private int _systemResumePending;
    private int _telemetryRefreshRequested;
    private bool _isWindowVisible;
    private bool _extendedTelemetryEnabled;
    private bool _primaryGpuTemperatureAvailable;
    private bool _servicesLoaded;
    private bool _modeKeyStarted;
    private bool _settingsLoaded;
    private bool _disposed;

    public MainViewModel(
        IPredatorPlatform platform,
        ISettingsStore settingsStore,
        IAppLogger logger,
        IModeKeySource modeKeySource,
        FanGuardClient fanGuard,
        LocalizationService localization,
        IUserInteraction interaction,
        IStartupRegistration startupRegistration,
        IApplicationUpdateService? updateService,
        bool serviceManagementAvailable,
        ApplicationReleaseVersion applicationReleaseVersion,
        IUiDispatcher uiDispatcher)
    {
        _platform = platform;
        _settingsStore = settingsStore;
        _logger = logger;
        _modeKeySource = modeKeySource;
        _fanGuard = fanGuard;
        _localization = localization;
        _interaction = interaction;
        _startupRegistration = startupRegistration;
        _updateService = updateService;
        IsServiceManagementAvailable = serviceManagementAvailable;
        _applicationReleaseVersion = applicationReleaseVersion;
        _uiDispatcher = uiDispatcher;
        CurrentLanguage = localization.CurrentLanguage;
        StatusMessage = "PredatorLite";
        UpdateStatusText = GetDefaultUpdateStatusText();
    }

    public ObservableCollection<FanCurvePointViewModel> CpuFanPoints { get; } = [];

    public ObservableCollection<FanCurvePointViewModel> GpuFanPoints { get; } = [];

    public ObservableCollection<LightingZoneViewModel> LightingZones { get; } = [];

    public ObservableCollection<SelectionOption<LightingEffect>> LightingEffects { get; } = [];

    public SelectionOption<LightingEffect>? SelectedLightingEffectOption
    {
        get => LightingEffects.FirstOrDefault(option => option.Value == SelectedLightingEffect);
        set
        {
            if (value is not null)
            {
                SelectedLightingEffect = value.Value;
            }
        }
    }

    public ObservableCollection<SelectionOption<OperatingMode>> OperatingModes { get; } = [];

    public ObservableCollection<SelectionOption<FanMode>> FanModes { get; } = [];

    public ObservableCollection<SelectionOption<GpuMuxMode>> GpuMuxModes { get; } = [];

    public ObservableCollection<ManagedServiceInfo> ManagedServices { get; } = [];

    public ObservableCollection<int> RefreshRates { get; } = [];

    public IReadOnlyList<int> LightingDirections { get; } = [1, 2, 3, 4];

    [ObservableProperty]
    public partial bool IsInitialized { get; set; }

    [ObservableProperty]
    public partial bool IntegrationsReady { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial bool InitializationFailed { get; set; }

    [ObservableProperty]
    public partial AppSection SelectedSection { get; set; } = AppSection.Home;

    [ObservableProperty]
    public partial bool StatusIsError { get; set; }

    [ObservableProperty]
    public partial string StatusMessage { get; set; }

    public bool IsShellNoticeOpen => ShellNotice != ShellNoticeKind.None;

    public ShellNoticeKind ShellNotice => StatusIsError
        ? ShellNoticeKind.Error
        : RebootRequired
            ? ShellNoticeKind.RebootRequired
            : IsInitialized && !HardwareWritesEnabled
                ? ShellNoticeKind.ReadOnly
                : ShellNoticeKind.None;

    public string ShellNoticeMessage => ShellNotice switch
    {
        ShellNoticeKind.Error => StatusMessage,
        ShellNoticeKind.RebootRequired => _localization.Get("Status.RebootRequired"),
        ShellNoticeKind.ReadOnly => CompatibilityMessage,
        _ => string.Empty
    };

    public bool CanApplyFanCurve => FanControlAvailable && IsFanCurveValid && !IsBusy;

    public void NotifySystemResume()
    {
        if (_disposed)
        {
            return;
        }

        if (Interlocked.Exchange(ref _systemResumePending, 1) == 0)
        {
            _logger.Info("System resume detected; operating mode restore queued.");
        }
    }

    public void SetWindowVisible(bool visible)
    {
        if (_isWindowVisible == visible)
        {
            return;
        }

        _isWindowVisible = visible;
        if (visible)
        {
            ApplySnapshot(_snapshot);
        }

        UpdateExtendedTelemetryState(requestRefresh: visible, signalIntervalChange: !visible);
    }

    public string CpuLabel => _localization.Get("Label.Cpu");

    public string GpuLabel => _localization.Get("Label.Gpu");

    public string CpuFanLabel => _localization.Get("Metric.CpuFan");

    public string TelemetryStateText => _localization.Get("Status.TelemetryStale");

    [ObservableProperty]
    public partial string CurrentLanguage { get; set; } = "zh-CN";

    [ObservableProperty]
    public partial UpdateChannel SelectedUpdateChannel { get; set; } = UpdateChannel.Stable;

    public string ApplicationVersion => _applicationReleaseVersion.DisplayVersion;

    public bool IsSelfUpdateAvailable => _updateService is not null;

    public bool IsServiceManagementAvailable { get; }

    [ObservableProperty]
    public partial bool IsUpdateOperationRunning { get; set; }

    public bool IsUpdateProgressVisible => IsSelfUpdateAvailable && IsUpdateOperationRunning;

    [ObservableProperty]
    public partial string UpdateStatusText { get; set; }

    [ObservableProperty]
    public partial Uri? UpdateReleaseNotesUri { get; set; }

    public bool IsUpdateReleaseNotesAvailable =>
        IsSelfUpdateAvailable && UpdateReleaseNotesUri is not null;

    [ObservableProperty]
    public partial string DeviceModel { get; set; } = "--";

    [ObservableProperty]
    public partial string BiosVersion { get; set; } = "--";

    [ObservableProperty]
    public partial string CompatibilityMessage { get; set; } = "--";

    [ObservableProperty]
    public partial HardwareWriteBlockReason WriteBlockReason { get; set; }

    [ObservableProperty]
    public partial bool HardwareWritesEnabled { get; set; }

    [ObservableProperty]
    public partial bool OperatingModeAvailable { get; set; }

    [ObservableProperty]
    public partial bool FanControlAvailable { get; set; }

    [ObservableProperty]
    public partial bool GpuMuxAvailable { get; set; }

    [ObservableProperty]
    public partial bool LightingAvailable { get; set; }

    [ObservableProperty]
    public partial bool LogoLightingAvailable { get; set; }

    [ObservableProperty]
    public partial bool BatteryControlAvailable { get; set; }

    [ObservableProperty]
    public partial bool DisplayControlAvailable { get; set; }

    [ObservableProperty]
    public partial bool AcerServiceAvailable { get; set; }

    [ObservableProperty]
    public partial bool AcerWmiAvailable { get; set; }

    [ObservableProperty]
    public partial OperatingMode? CurrentOperatingMode { get; set; }

    [ObservableProperty]
    public partial FanMode? CurrentFanMode { get; set; }

    [ObservableProperty]
    public partial GpuMuxMode? CurrentGpuMuxMode { get; set; }

    [ObservableProperty]
    public partial string CurrentOperatingModeName { get; set; } = "--";

    [ObservableProperty]
    public partial string CurrentFanModeName { get; set; } = "--";

    [ObservableProperty]
    public partial string CurrentGpuMuxModeName { get; set; } = "--";

    [ObservableProperty]
    public partial bool FanGuardActive { get; set; }

    [ObservableProperty]
    public partial bool RebootRequired { get; set; }

    [ObservableProperty]
    public partial bool IsTelemetryStale { get; set; }

    [ObservableProperty]
    public partial FanCurveChannel SelectedFanCurveChannel { get; set; } = FanCurveChannel.Cpu;

    [ObservableProperty]
    public partial bool IsFanCurveValid { get; set; } = true;

    [ObservableProperty]
    public partial string FanCurveValidationMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CpuTemperatureText { get; set; } = "--";

    [ObservableProperty]
    public partial double CpuTemperatureValue { get; set; }

    [ObservableProperty]
    public partial string GpuTemperatureText { get; set; } = "--";

    [ObservableProperty]
    public partial double GpuTemperatureValue { get; set; }

    [ObservableProperty]
    public partial string CpuLoadText { get; set; } = "--";

    [ObservableProperty]
    public partial double CpuLoadValue { get; set; }

    [ObservableProperty]
    public partial string GpuLoadText { get; set; } = "--";

    [ObservableProperty]
    public partial double GpuLoadValue { get; set; }

    [ObservableProperty]
    public partial string CpuFanText { get; set; } = "--";

    [ObservableProperty]
    public partial string GpuFanText { get; set; } = "--";

    [ObservableProperty]
    public partial string GpuPowerText { get; set; } = "--";

    [ObservableProperty]
    public partial string CpuClockText { get; set; } = "--";

    [ObservableProperty]
    public partial string GpuClockText { get; set; } = "--";

    [ObservableProperty]
    public partial string MemoryText { get; set; } = "--";

    [ObservableProperty]
    public partial double MemoryPercentValue { get; set; }

    [ObservableProperty]
    public partial string VramText { get; set; } = "--";

    [ObservableProperty]
    public partial double VramPercentValue { get; set; }

    [ObservableProperty]
    public partial string BatteryText { get; set; } = "--";

    [ObservableProperty]
    public partial double BatteryPercentValue { get; set; }

    [ObservableProperty]
    public partial string PowerSourceText { get; set; } = "--";

    [ObservableProperty]
    public partial string RefreshRateText { get; set; } = "--";

    [ObservableProperty]
    public partial int SelectedRefreshRate { get; set; }

    [ObservableProperty]
    public partial bool OverdriveEnabled { get; set; }

    [ObservableProperty]
    public partial bool ChargeLimitEnabled { get; set; }

    [ObservableProperty]
    public partial bool RunAtStartup { get; set; }

    [ObservableProperty]
    public partial bool StartMinimized { get; set; }

    [ObservableProperty]
    public partial bool AutoEcoOnBattery { get; set; }

    [ObservableProperty]
    public partial bool AutoRefreshRate { get; set; }

    [ObservableProperty]
    public partial bool ShowOsd { get; set; }

    [ObservableProperty]
    public partial bool EnableGlobalHotkeys { get; set; } = true;

    [ObservableProperty]
    public partial LightingEffect SelectedLightingEffect { get; set; }

    public bool IsStaticLightingEffect => SelectedLightingEffect == LightingEffect.Static;

    public string LightingColorAutomationName =>
        $"{_localization.Get(IsStaticLightingEffect ? "Label.LogoColor" : "Label.PrimaryColor")}, {LightingPrimaryColor}";

    partial void OnSelectedLightingEffectChanged(LightingEffect value)
    {
        OnPropertyChanged(nameof(SelectedLightingEffectOption));
        OnPropertyChanged(nameof(IsStaticLightingEffect));
        OnPropertyChanged(nameof(LightingColorAutomationName));
    }

    [ObservableProperty]
    public partial int LightingBrightness { get; set; } = 5;

    [ObservableProperty]
    public partial int LightingSpeed { get; set; } = 3;

    [ObservableProperty]
    public partial int LightingDirection { get; set; } = 1;

    [ObservableProperty]
    public partial string LightingPrimaryColor { get; set; } = "#00A8E8";

    partial void OnLightingPrimaryColorChanged(string value) =>
        OnPropertyChanged(nameof(LightingColorAutomationName));

    [ObservableProperty]
    public partial bool LogoLightingEnabled { get; set; } = true;

    public Task InitializeAsync()
    {
        if (IsInitialized)
        {
            return Task.CompletedTask;
        }

        if (_criticalInitializationTask is { IsCompleted: false })
        {
            return _criticalInitializationTask;
        }

        _criticalInitializationTask = InitializeCoreAsync();
        return _criticalInitializationTask;
    }

    private async Task InitializeCoreAsync()
    {
        if (IsInitialized || IsBusy)
        {
            return;
        }

        Stopwatch stopwatch = Stopwatch.StartNew();
        IsBusy = true;
        InitializationFailed = false;
        StatusIsError = false;
        using CancellationTokenSource startupLifetime =
            CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        try
        {
            Task<TimedResult<AppSettings>> settingsTask = MeasureAsync(
                _settingsStore.LoadAsync(startupLifetime.Token));
            Task<TimedResult<PlatformStartupState>> startupTask = MeasureAsync(
                _platform.ProbeStartupAsync(startupLifetime.Token));

            TimedResult<AppSettings> settingsResult;
            TimedResult<PlatformStartupState> startupResult;
            try
            {
                settingsResult = await settingsTask;
                _settings = settingsResult.Value;
                _settingsLoaded = true;
                _settings.LastAcMode = StartupOperatingModePolicy.NormalizeSavedMode(_settings.LastAcMode);
                _localization.SetLanguage(_settings.Language);
                CurrentLanguage = _localization.CurrentLanguage;
                await ApplySettingsToViewAsync(startupLifetime.Token);
                StatusMessage = _localization.Get("Status.Probing");

                startupResult = await startupTask;
            }
            catch
            {
                startupLifetime.Cancel();
                await ObserveCompletionAsync(startupTask);
                throw;
            }

            long settingsMilliseconds = settingsResult.ElapsedMilliseconds;
            PlatformStartupState startup = startupResult.Value;
            long probeMilliseconds = startupResult.ElapsedMilliseconds;
            _capabilities = startup.Capabilities;
            ApplyCapabilities(_capabilities);
            _snapshot = _snapshot with
            {
                BatteryPercent = startup.Power.BatteryPercent,
                IsOnAcPower = startup.Power.IsOnAcPower,
                OperatingMode = startup.OperatingMode
            };
            ApplySnapshot(_snapshot);
            _lastAcState = startup.Power.IsOnAcPower;

            long modeStarted = stopwatch.ElapsedMilliseconds;
            OperatingMode? startupMode = StartupOperatingModePolicy.Resolve(
                _settings.LastAcMode,
                AutoEcoOnBattery,
                startup.Power.IsOnAcPower);
            _pendingStartupMode = startupMode;
            string modeOutcome;
            bool restoreFailed = false;
            if (!startupMode.HasValue)
            {
                modeOutcome = "skipped-power-unknown";
            }
            else if (!_capabilities.CanWriteHardware || !_capabilities.OperatingModeAvailable)
            {
                _startupRestoreAwaitingBackend =
                    _capabilities.WriteBlockReason == HardwareWriteBlockReason.ControlBackendUnavailable ||
                    !_capabilities.OperatingModeAvailable;
                modeOutcome = !_capabilities.CanWriteHardware
                    ? $"skipped-{_capabilities.WriteBlockReason}"
                    : "skipped-operating-mode-unavailable";
            }
            else
            {
                ApplyResult result = await EnsureOperatingModeAsync(
                    startupMode.Value,
                    _lifetime.Token);
                if (result.IsSuccess)
                {
                    modeOutcome = result.Message.Contains(
                        "already active",
                        StringComparison.OrdinalIgnoreCase)
                            ? "already-active"
                            : "applied";
                }
                else
                {
                    modeOutcome = "failed";
                    restoreFailed = true;
                    PublishResult(result);
                }
            }

            long modeMilliseconds = stopwatch.ElapsedMilliseconds - modeStarted;
            IsInitialized = true;
            if (!restoreFailed)
            {
                StatusIsError = false;
                StatusMessage = HardwareWritesEnabled
                    ? _localization.Get("Status.Ready")
                    : CompatibilityMessage;
            }

            StartupTelemetry.Mark("critical-ready");
            _deferredInitializationTask ??= CompleteDeferredInitializationAsync();
            _logger.Info(
                $"Startup critical path completed in {stopwatch.ElapsedMilliseconds} ms: " +
                $"settings={settingsMilliseconds} ms, probe={probeMilliseconds} ms, " +
                $"mode={modeMilliseconds} ms ({modeOutcome}, target={startupMode?.ToString() ?? "none"}).");
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            StartupTelemetry.Mark("critical-failed");
            _logger.LogError("Application initialization failed", exception);
            InitializationFailed = true;
            PublishError(_localization.Get("Status.InitializationFailed"));
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<ApplyResult> EnsureOperatingModeAsync(
        OperatingMode mode,
        CancellationToken cancellationToken)
    {
        await _hardwareGate.WaitAsync(cancellationToken);
        try
        {
            ApplyResult result = await _platform.EnsureOperatingModeAsync(mode, cancellationToken);
            if (result.IsSuccess)
            {
                CurrentOperatingMode = mode;
                CurrentOperatingModeName = LocalizeMode(mode);
            }

            return result;
        }
        finally
        {
            _hardwareGate.Release();
        }
    }

    private async Task CompleteDeferredInitializationAsync()
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        try
        {
            try
            {
                DeviceCapabilities capabilities = await _platform.ProbeAsync(_lifetime.Token);
                if (_startupRestoreAwaitingBackend &&
                    _pendingStartupMode is OperatingMode pendingMode &&
                    capabilities.CanWriteHardware &&
                    capabilities.OperatingModeAvailable)
                {
                    _startupRestoreAwaitingBackend = false;
                    ApplyResult recovery = await EnsureOperatingModeAsync(
                        pendingMode,
                        _lifetime.Token);
                    string outcome = recovery.IsSuccess ? "applied-after-backend-recovery" : "failed";
                    _logger.Info($"Startup mode recovery {outcome}: target={pendingMode}.");
                    if (!recovery.IsSuccess)
                    {
                        PublishResult(recovery);
                    }
                }

                _capabilities = capabilities;
                _deviceSettingStates = capabilities.DeviceSettings;
                ApplyCapabilities(capabilities);
                if (!StatusIsError)
                {
                    StatusMessage = HardwareWritesEnabled
                        ? _localization.Get("Status.Ready")
                        : CompatibilityMessage;
                }
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                _logger.LogError("Deferred capability probe failed", exception);
            }

            bool initialExtended = _isWindowVisible && SelectedSection == AppSection.Monitor;
            SetPlatformExtendedTelemetryEnabled(initialExtended);
            Interlocked.Exchange(ref _telemetryRefreshRequested, 0);
            _ = _telemetryWakeup.Wait(0);
            try
            {
                HardwareSnapshot snapshot = await _platform.ReadSnapshotAsync(_lifetime.Token);
                if (!initialExtended)
                {
                    _primaryGpuTemperatureAvailable = snapshot.GpuTemperatureC.HasValue;
                }

                UpdateExtendedTelemetryState(requestRefresh: false);
                _snapshot = snapshot;
                ApplySnapshot(snapshot);
                bool resumeConsumed = await RestoreOperatingModeAfterResumeAsync(
                    snapshot,
                    _lifetime.Token);
                UpdateTelemetryFreshness(snapshot);
                await HandlePowerTransitionAsync(
                    snapshot,
                    _lifetime.Token,
                    applyOperatingModeAutomation: !resumeConsumed);
                UpdateInitialRefreshRateSelection(snapshot);
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                _logger.LogError("Deferred initial telemetry read failed", exception);
                MarkTelemetryFailure();
            }

            _monitorTask ??= MonitorAsync(_lifetime.Token);

            try
            {
                if (!_modeKeyStarted)
                {
                    _modeKeySource.ModeKeyPressed += OnModeKeyPressed;
                    try
                    {
                        await _modeKeySource.StartAsync(_lifetime.Token);
                        _modeKeyStarted = true;
                    }
                    catch
                    {
                        _modeKeySource.ModeKeyPressed -= OnModeKeyPressed;
                        throw;
                    }
                }
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                _logger.LogError("Deferred mode-key initialization failed", exception);
            }

            IntegrationsReady = true;

            StartupTelemetry.Mark("deferred-ready");
            _logger.Info(
                $"Startup deferred initialization completed in {stopwatch.ElapsedMilliseconds} ms.");
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            StartupTelemetry.Mark("deferred-failed");
            _logger.LogError("Deferred initialization failed", exception);
        }
    }

    private void UpdateInitialRefreshRateSelection(HardwareSnapshot snapshot)
    {
        if (snapshot.DisplayRefreshRate is int currentRate && RefreshRates.Contains(currentRate))
        {
            SelectedRefreshRate = _settings.PreferredRefreshRate is int preferred && RefreshRates.Contains(preferred)
                ? preferred
                : currentRate;
        }
        else if (RefreshRates.Count > 0)
        {
            SelectedRefreshRate = RefreshRates[^1];
        }
    }

    [RelayCommand]
    private Task RetryInitializationAsync() => InitializeAsync();

    public Task CycleModeFromShortcutAsync() => CycleOperatingModeCoreAsync();

    [RelayCommand]
    private async Task SetOperatingModeAsync(OperatingMode mode)
    {
        await _hardwareGate.WaitAsync(_lifetime.Token);
        try
        {
            if (CurrentOperatingMode == mode)
            {
                return;
            }

            IsBusy = true;
            if (mode is OperatingMode.Silent or OperatingMode.Eco && _customFanActive)
            {
                ApplyResult autoResult = await _platform.SetFanModeAsync(
                    FanMode.Auto,
                    cancellationToken: _lifetime.Token);
                if (!autoResult.IsSuccess)
                {
                    OnPropertyChanged(nameof(CurrentOperatingMode));
                    PublishResult(autoResult);
                    return;
                }

                await _fanGuard.StopAsync();
                _customFanActive = false;
                _activeFanCurve = null;
                FanGuardActive = false;
                UpdateExtendedTelemetryState(requestRefresh: false, signalIntervalChange: true);
            }

            ApplyResult result = await _platform.SetOperatingModeAsync(mode, _lifetime.Token);
            if (result.IsSuccess)
            {
                CurrentOperatingMode = mode;
                CurrentOperatingModeName = LocalizeMode(mode);
                if (StartupOperatingModePolicy.ShouldRemember(mode))
                {
                    _settings.LastAcMode = mode;
                }

                await SaveSettingsAsync();
            }
            else
            {
                OnPropertyChanged(nameof(CurrentOperatingMode));
            }

            PublishResult(result);
        }
        finally
        {
            IsBusy = false;
            _hardwareGate.Release();
        }
    }

    [RelayCommand]
    private Task CycleOperatingModeAsync() => CycleOperatingModeCoreAsync();

    private async Task CycleOperatingModeCoreAsync()
    {
        OperatingMode current = CurrentOperatingMode ?? OperatingMode.Balanced;
        int index = Array.IndexOf(CycleModes, current);
        OperatingMode next = CycleModes[(index + 1 + CycleModes.Length) % CycleModes.Length];
        await SetOperatingModeAsync(next);
    }

    [RelayCommand]
    private async Task SetFanModeAsync(FanMode mode)
    {
        if (mode == FanMode.Custom)
        {
            await ApplyCustomFanAsync();
            return;
        }

        await _hardwareGate.WaitAsync(_lifetime.Token);
        IsBusy = true;
        try
        {
            bool guardWasActive = _fanGuard.IsActive;
            if (mode == FanMode.Max && !await _fanGuard.StartAsync(_lifetime.Token))
            {
                OnPropertyChanged(nameof(CurrentFanMode));
                PublishError(_localization.Get("Status.FanGuardFailed"));
                return;
            }

            ApplyResult result = await _platform.SetFanModeAsync(mode, cancellationToken: _lifetime.Token);
            if (result.IsSuccess)
            {
                _customFanActive = false;
                _activeFanCurve = null;
                CurrentFanMode = mode;
                CurrentFanModeName = LocalizeFanMode(mode);
                _settings.FanMode = mode;
                if (mode == FanMode.Auto)
                {
                    await _fanGuard.StopAsync();
                }

                FanGuardActive = mode == FanMode.Max && _fanGuard.IsActive;
                UpdateExtendedTelemetryState(requestRefresh: false, signalIntervalChange: true);
                await SaveSettingsAsync();
            }
            else if (mode == FanMode.Max)
            {
                if (!guardWasActive)
                {
                    await _fanGuard.StopAsync();
                }

                FanGuardActive = _fanGuard.IsActive;
            }

            if (!result.IsSuccess)
            {
                OnPropertyChanged(nameof(CurrentFanMode));
            }

            PublishResult(result);
        }
        finally
        {
            IsBusy = false;
            _hardwareGate.Release();
        }
    }

    [RelayCommand]
    private async Task ApplyCustomFanAsync()
    {
        ValidateFanCurve();
        if (!IsFanCurveValid)
        {
            OnPropertyChanged(nameof(CurrentFanMode));
            PublishError(FanCurveValidationMessage);
            return;
        }

        FanCurve curve = BuildFanCurve();
        await _hardwareGate.WaitAsync(_lifetime.Token);
        IsBusy = true;
        try
        {
            bool wasCustomActive = _customFanActive && _activeFanCurve is not null;
            FanCurve? previousCurve = _activeFanCurve;
            if (!_primaryGpuTemperatureAvailable)
            {
                SetPlatformExtendedTelemetryEnabled(true);
            }

            bool readWithExtended = _extendedTelemetryEnabled;
            _snapshot = await _platform.ReadSnapshotAsync(_lifetime.Token);
            if (!_snapshot.GpuTemperatureC.HasValue && !readWithExtended)
            {
                _primaryGpuTemperatureAvailable = false;
                SetPlatformExtendedTelemetryEnabled(true);
                readWithExtended = true;
                _snapshot = await _platform.ReadSnapshotAsync(_lifetime.Token);
            }

            UpdatePrimaryGpuTemperatureAvailability(_snapshot, readWithExtended);
            ApplySnapshot(_snapshot);
            UpdateTelemetryFreshness(_snapshot);
            if (!await _fanGuard.StartAsync(_lifetime.Token))
            {
                UpdateExtendedTelemetryState(requestRefresh: false, signalIntervalChange: true);
                OnPropertyChanged(nameof(CurrentFanMode));
                PublishError(_localization.Get("Status.FanGuardFailed"));
                return;
            }

            (int cpu, int gpu) = EvaluateFanTargets(curve, _snapshot);
            ApplyResult result = await _platform.SetFanModeAsync(
                FanMode.Custom,
                cpu,
                gpu,
                _lifetime.Token);
            if (result.IsSuccess)
            {
                _settings.FanCurve = curve;
                _settings.FanMode = FanMode.Custom;
                _customFanActive = true;
                _activeFanCurve = curve;
                _lastCpuFanTarget = cpu;
                _lastGpuFanTarget = gpu;
                _lastFanWrite = DateTimeOffset.UtcNow;
                CurrentFanMode = FanMode.Custom;
                CurrentFanModeName = LocalizeFanMode(FanMode.Custom);
                FanGuardActive = true;
                ValidateFanCurve();
                UpdateExtendedTelemetryState(requestRefresh: false, signalIntervalChange: true);
                await SaveSettingsAsync();
            }
            else
            {
                if (wasCustomActive)
                {
                    _customFanActive = true;
                    _activeFanCurve = previousCurve;
                    FanGuardActive = _fanGuard.IsActive;
                }
                else
                {
                    _customFanActive = false;
                    _activeFanCurve = null;
                    await _fanGuard.StopAsync();
                    FanGuardActive = false;
                }

                UpdateExtendedTelemetryState(requestRefresh: false, signalIntervalChange: true);
                OnPropertyChanged(nameof(CurrentFanMode));
            }

            PublishResult(result);
        }
        finally
        {
            IsBusy = false;
            _hardwareGate.Release();
        }
    }

    [RelayCommand]
    private async Task SetGpuMuxModeAsync(GpuMuxMode mode)
    {
        if (CurrentGpuMuxMode == mode)
        {
            return;
        }

        string confirmation = string.Format(
            CultureInfo.CurrentCulture,
            _localization.Get("Confirm.Mux"),
            LocalizeMuxMode(mode));
        if (!await _interaction.ConfirmAsync(
                confirmation,
                _localization.Get("App.Name"),
                ConfirmationKind.RebootRequired))
        {
            OnPropertyChanged(nameof(CurrentGpuMuxMode));
            return;
        }

        await _hardwareGate.WaitAsync(_lifetime.Token);
        IsBusy = true;
        try
        {
            ApplyResult result = await _platform.SetGpuMuxModeAsync(mode, _lifetime.Token);
            if (result.IsSuccess)
            {
                CurrentGpuMuxMode = mode;
                CurrentGpuMuxModeName = LocalizeMuxMode(mode);
            }
            else
            {
                OnPropertyChanged(nameof(CurrentGpuMuxMode));
            }

            PublishResult(result);
        }
        finally
        {
            IsBusy = false;
            _hardwareGate.Release();
        }
    }

    [RelayCommand]
    private async Task SetChargeLimitAsync(bool enabled)
    {
        ChargeLimitEnabled = enabled;
        await _hardwareGate.WaitAsync(_lifetime.Token);
        IsBusy = true;
        try
        {
            ApplyResult result = await _platform.SetChargeLimitAsync(enabled, _lifetime.Token);
            if (result.IsSuccess)
            {
                _settings.ChargeLimit80Percent = enabled;
                await SaveSettingsAsync();
            }
            else
            {
                ChargeLimitEnabled = !enabled;
            }

            PublishResult(result);
        }
        finally
        {
            IsBusy = false;
            _hardwareGate.Release();
        }
    }

    [RelayCommand]
    private async Task ApplyDisplayAsync()
    {
        if (SelectedRefreshRate <= 0)
        {
            return;
        }

        await _hardwareGate.WaitAsync(_lifetime.Token);
        IsBusy = true;
        try
        {
            ApplyResult result = await _platform.SetRefreshRateAsync(
                SelectedRefreshRate,
                OverdriveEnabled,
                _lifetime.Token);
            if (result.IsSuccess)
            {
                _settings.PreferredRefreshRate = SelectedRefreshRate;
                _snapshot = _snapshot with { DisplayRefreshRate = SelectedRefreshRate };
                if (_lastUiSnapshot is not null)
                {
                    _lastUiSnapshot = _lastUiSnapshot with { DisplayRefreshRate = SelectedRefreshRate };
                }

                RefreshRateText = string.Create(CultureInfo.CurrentCulture, $"{SelectedRefreshRate} Hz");
                await SaveSettingsAsync();
            }

            PublishResult(result);
        }
        finally
        {
            IsBusy = false;
            _hardwareGate.Release();
        }
    }

    [RelayCommand]
    private async Task PickPrimaryColorAsync()
    {
        string? selected = await _interaction.PickColorAsync(LightingPrimaryColor);
        if (selected is not null)
        {
            LightingPrimaryColor = selected;
        }
    }

    [RelayCommand]
    private async Task PickZoneColorAsync(LightingZoneViewModel zone)
    {
        string? selected = await _interaction.PickColorAsync(zone.Color);
        if (selected is not null)
        {
            zone.Color = selected;
        }
    }

    [RelayCommand]
    private async Task ApplyLightingAsync()
    {
        LightingProfile profile = BuildLightingProfile();
        await _hardwareGate.WaitAsync(_lifetime.Token);
        IsBusy = true;
        try
        {
            ApplyResult result = await _platform.SetLightingAsync(profile, _lifetime.Token);
            if (result.IsSuccess)
            {
                _settings.Lighting = profile;
                await SaveSettingsAsync();
            }

            PublishResult(result);
        }
        finally
        {
            IsBusy = false;
            _hardwareGate.Release();
        }
    }

    [RelayCommand]
    private async Task ChangeLanguageAsync(string language)
    {
        _localization.SetLanguage(language);
        CurrentLanguage = _localization.CurrentLanguage;
        _settings.Language = CurrentLanguage;
        RebuildLocalizedValues();
        await SaveSettingsAsync();
        StatusIsError = false;
        StatusMessage = HardwareWritesEnabled
            ? _localization.Get("Status.Ready")
            : CompatibilityMessage;
    }

    [RelayCommand]
    private async Task SavePreferencesAsync()
    {
        _settings.AutoEcoOnBattery = AutoEcoOnBattery;
        _settings.AutoRefreshRate = AutoRefreshRate;
        _settings.StartMinimized = StartMinimized;
        _settings.EnableGlobalHotkeys = EnableGlobalHotkeys;
        _settings.ShowOsd = ShowOsd;
        await SaveSettingsAsync();
        StatusIsError = false;
        StatusMessage = _localization.Get("Status.SettingsSaved");
    }

    [RelayCommand]
    private async Task SetRunAtStartupAsync(bool enabled)
    {
        RunAtStartup = enabled;
        if (!await _startupRegistration.SetEnabledAsync(enabled, _lifetime.Token))
        {
            RunAtStartup = !enabled;
            PublishError(_localization.Get("Status.StartupFailed"));
            return;
        }

        _settings.RunAtStartup = enabled;
        await SaveSettingsAsync();
        StatusIsError = false;
        StatusMessage = _localization.Get("Status.SettingsSaved");
    }

    public Task EnsureServicesLoadedAsync()
    {
        if (_disposed || _servicesLoaded || ManagedServices.Count > 0)
        {
            return Task.CompletedTask;
        }

        if (_servicesLoadTask is { IsCompleted: false })
        {
            return _servicesLoadTask;
        }

        _servicesLoadTask = EnsureServicesLoadedCoreAsync();
        return _servicesLoadTask;
    }

    private async Task EnsureServicesLoadedCoreAsync()
    {
        try
        {
            await RefreshServicesCoreAsync(_lifetime.Token);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            _logger.LogError("Lazy service inventory failed", exception);
        }
    }

    [RelayCommand]
    private async Task RefreshServicesAsync()
    {
        IsBusy = true;
        try
        {
            await RefreshServicesCoreAsync(_lifetime.Token);
            StatusIsError = false;
            StatusMessage = _localization.Get("Status.ServicesRefreshed");
        }
        catch (Exception exception)
        {
            _logger.LogError("Service refresh failed", exception);
            PublishError(_localization.Get("Status.ServicesFailed"));
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task DisableConflictingServicesAsync()
    {
        if (!IsServiceManagementAvailable)
        {
            return;
        }

        if (!await _interaction.ConfirmAsync(
                _localization.Get("Confirm.DisableServices"),
                _localization.Get("App.Name"),
                ConfirmationKind.Destructive))
        {
            return;
        }

        IsBusy = true;
        try
        {
            ApplyResult result = await ElevatedHelperLauncher.SetConflictingServicesDisabledAsync(true);
            PublishResult(result);
            await RefreshServicesCoreAsync(_lifetime.Token);
        }
        catch (Exception exception)
        {
            _logger.LogError("Conflicting service update failed", exception);
            PublishError(_localization.Get("Status.ServicesFailed"));
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RestoreConflictingServicesAsync()
    {
        if (!IsServiceManagementAvailable)
        {
            return;
        }

        IsBusy = true;
        try
        {
            ApplyResult result = await ElevatedHelperLauncher.SetConflictingServicesDisabledAsync(false);
            PublishResult(result);
            await RefreshServicesCoreAsync(_lifetime.Token);
        }
        catch (Exception exception)
        {
            _logger.LogError("Service restore failed", exception);
            PublishError(_localization.Get("Status.ServicesFailed"));
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ExportDiagnosticsAsync()
    {
        if (_deferredInitializationTask is not null)
        {
            await _deferredInitializationTask;
        }

        if (_capabilities is null)
        {
            return;
        }

        string? path = await _interaction.ChooseDiagnosticsPathAsync();
        if (path is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            if (_servicesLoadTask is { IsCompleted: false } servicesLoadTask)
            {
                await servicesLoadTask;
            }

            if (ManagedServices.Count == 0)
            {
                await RefreshServicesCoreAsync(_lifetime.Token);
            }

            ControlInterfaceDiagnostics controlInterfaces =
                await _platform.GetControlInterfaceDiagnosticsAsync(_lifetime.Token);
            await DiagnosticsExporter.ExportAsync(
                path,
                _capabilities,
                _snapshot,
                _deviceSettingStates,
                ManagedServices.ToArray(),
                controlInterfaces,
                _settings,
                _logger.LogDirectory,
                _lifetime.Token);
            StatusIsError = false;
            StatusMessage = _localization.Get("Status.DiagnosticsExported");
        }
        catch (Exception exception)
        {
            _logger.LogError("Diagnostics export failed", exception);
            PublishError(_localization.Get("Status.DiagnosticsFailed"));
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void OpenLogs() => _interaction.OpenFolder(_logger.LogDirectory);

    [RelayCommand]
    private async Task SetUpdateChannelAsync(string channel)
    {
        if (!IsSelfUpdateAvailable ||
            IsUpdateOperationRunning ||
            !Enum.TryParse(channel, ignoreCase: true, out UpdateChannel parsed) ||
            !Enum.IsDefined(parsed))
        {
            return;
        }

        if (SelectedUpdateChannel == parsed && _settings.UpdateChannel == parsed)
        {
            return;
        }

        SelectedUpdateChannel = parsed;
        _settings.UpdateChannel = parsed;
        UpdateReleaseNotesUri = null;
        UpdateStatusText = GetDefaultUpdateStatusText();
        await SaveSettingsAsync();
        StatusIsError = false;
        StatusMessage = _localization.Get("Status.SettingsSaved");
    }

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        IApplicationUpdateService? updateService = _updateService;
        if (updateService is null)
        {
            return;
        }

        UpdateChannel channel = SelectedUpdateChannel;
        IsUpdateOperationRunning = true;
        UpdateReleaseNotesUri = null;
        bool downloading = false;
        bool acceptProgress = false;
        try
        {
            UpdateStatusText = _localization.Get(
                channel == UpdateChannel.Rc
                    ? "Status.CheckingForUpdatesRc"
                    : "Status.CheckingForUpdates");
            ApplicationUpdateCheckResult result = await updateService.CheckAsync(
                _applicationReleaseVersion,
                channel,
                _lifetime.Token);
            if (result.Update is not ApplicationUpdate update)
            {
                UpdateStatusText = string.Format(
                    CultureInfo.CurrentCulture,
                    _localization.Get("Status.UpdateUpToDate"),
                    ApplicationVersion);
                return;
            }

            string versionText = update.DisplayVersion;
            UpdateReleaseNotesUri = update.ReleasePageUri;
            UpdateStatusText = string.Format(
                CultureInfo.CurrentCulture,
                _localization.Get("Status.UpdateAvailable"),
                versionText);
            string confirmation = string.Format(
                CultureInfo.CurrentCulture,
                _localization.Get(
                    update.IsPrerelease
                        ? "Confirm.UpdateAvailableRc"
                        : "Confirm.UpdateAvailable"),
                versionText,
                ApplicationVersion);
            if (!await _interaction.ConfirmAsync(
                    confirmation,
                    _localization.Get("Label.ApplicationUpdates"),
                    ConfirmationKind.Update,
                    _localization.Get("Action.DownloadAndInstall"),
                    _lifetime.Token))
            {
                return;
            }

            downloading = true;
            acceptProgress = true;
            Progress<int> progress = new(percent =>
            {
                if (acceptProgress)
                {
                    UpdateStatusText = string.Format(
                        CultureInfo.CurrentCulture,
                        _localization.Get("Status.UpdateDownloading"),
                        versionText,
                        percent);
                }
            });
            string installerPath = await updateService.DownloadInstallerAsync(
                update,
                progress,
                _lifetime.Token);
            acceptProgress = false;
            downloading = false;
            if (!_interaction.TryLaunchUpdateInstaller(installerPath))
            {
                UpdateStatusText = _localization.Get("Status.UpdateInstallerLaunchFailed");
                return;
            }

            UpdateStatusText = _localization.Get("Status.UpdateInstallerStarted");
            _logger.Info($"Update installer launched for PredatorLite {versionText}.");
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            acceptProgress = false;
            _logger.LogError(downloading ? "Update download failed" : "Update check failed", exception);
            UpdateStatusText = _localization.Get(
                downloading ? "Status.UpdateDownloadFailed" : "Status.UpdateCheckFailed");
        }
        finally
        {
            IsUpdateOperationRunning = false;
        }
    }

    partial void OnUpdateReleaseNotesUriChanged(Uri? value) =>
        OnPropertyChanged(nameof(IsUpdateReleaseNotesAvailable));

    partial void OnIsUpdateOperationRunningChanged(bool value) =>
        OnPropertyChanged(nameof(IsUpdateProgressVisible));

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetime.Cancel();
        if (CheckForUpdatesCommand.ExecutionTask is Task updateTask)
        {
            try
            {
                await updateTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        if (_criticalInitializationTask is not null)
        {
            try
            {
                await _criticalInitializationTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        if (_deferredInitializationTask is not null)
        {
            try
            {
                await _deferredInitializationTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        if (_servicesLoadTask is not null)
        {
            try
            {
                await _servicesLoadTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        _modeKeySource.ModeKeyPressed -= OnModeKeyPressed;
        if (_monitorTask is not null)
        {
            try
            {
                await _monitorTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        if (_settingsLoaded)
        {
            try
            {
                await SaveSettingsAsync().ConfigureAwait(false);
            }
            catch
            {
            }
        }

        await _modeKeySource.DisposeAsync().ConfigureAwait(false);
        await _fanGuard.DisposeAsync().ConfigureAwait(false);
        await _platform.DisposeAsync().ConfigureAwait(false);
        _settingsStore.Dispose();
        _updateService?.Dispose();
        _interaction.Dispose();
        _hardwareGate.Dispose();
        _servicesGate.Dispose();
        _telemetryWakeup.Dispose();
        _lifetime.Dispose();
        GC.SuppressFinalize(this);
    }

    private static async Task ObserveCompletionAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private static async Task<TimedResult<T>> MeasureAsync<T>(Task<T> operation)
    {
        long started = Stopwatch.GetTimestamp();
        T value = await operation.ConfigureAwait(false);
        long elapsedMilliseconds = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        return new TimedResult<T>(value, elapsedMilliseconds);
    }

    private readonly record struct TimedResult<T>(T Value, long ElapsedMilliseconds);

    private async Task ApplySettingsToViewAsync(CancellationToken cancellationToken)
    {
        RunAtStartup = await _startupRegistration.IsEnabledAsync(cancellationToken);
        SelectedUpdateChannel = Enum.IsDefined(_settings.UpdateChannel)
            ? _settings.UpdateChannel
            : UpdateChannel.Stable;
        if (!IsUpdateOperationRunning)
        {
            UpdateStatusText = GetDefaultUpdateStatusText();
        }

        StartMinimized = _settings.StartMinimized;
        AutoEcoOnBattery = _settings.AutoEcoOnBattery;
        AutoRefreshRate = _settings.AutoRefreshRate;
        ShowOsd = _settings.ShowOsd;
        EnableGlobalHotkeys = _settings.EnableGlobalHotkeys;
        ChargeLimitEnabled = _settings.ChargeLimit80Percent;
        LightingBrightness = _settings.Lighting.Brightness;
        LightingSpeed = _settings.Lighting.Speed;
        LightingDirection = _settings.Lighting.Direction;
        LightingPrimaryColor = _settings.Lighting.PrimaryColor;
        LogoLightingEnabled = _settings.Lighting.LogoEnabled;
        SelectedLightingEffect = _settings.Lighting.Effect;

        List<FanCurvePoint> cpuPoints = NormalizeFanCurvePoints(_settings.FanCurve.Cpu);
        CpuFanPoints.Clear();
        for (int index = 0; index < cpuPoints.Count; index++)
        {
            AddFanCurvePoint(
                CpuFanPoints,
                cpuPoints[index],
                FanCurveChannel.Cpu,
                index,
                index == cpuPoints.Count - 1);
        }

        List<FanCurvePoint> gpuPoints = NormalizeFanCurvePoints(_settings.FanCurve.Gpu);
        GpuFanPoints.Clear();
        for (int index = 0; index < gpuPoints.Count; index++)
        {
            AddFanCurvePoint(
                GpuFanPoints,
                gpuPoints[index],
                FanCurveChannel.Gpu,
                index,
                index == gpuPoints.Count - 1);
        }

        LightingZones.Clear();
        for (int index = 0; index < 4; index++)
        {
            string color = index < _settings.Lighting.ZoneColors.Count
                ? _settings.Lighting.ZoneColors[index]
                : _settings.Lighting.PrimaryColor;
            LightingZones.Add(new LightingZoneViewModel(index + 1, color, _localization.Get("Label.Zone")));
        }

        RebuildLightingEffects();
        RebuildModeOptions();
        ValidateFanCurve();
    }

    private void ApplyCapabilities(DeviceCapabilities capabilities)
    {
        DeviceModel = capabilities.Device.Model;
        BiosVersion = capabilities.Device.BiosVersion;
        WriteBlockReason = capabilities.WriteBlockReason;
        CompatibilityMessage = LocalizeCompatibility(capabilities);
        HardwareWritesEnabled = capabilities.CanWriteHardware;
        OperatingModeAvailable = capabilities.OperatingModeAvailable && capabilities.CanWriteHardware;
        FanControlAvailable = capabilities.FanControlAvailable && capabilities.CanWriteHardware;
        GpuMuxAvailable = capabilities.GpuMuxAvailable && capabilities.CanWriteHardware;
        LightingAvailable = capabilities.LightingAvailable && capabilities.CanWriteHardware;
        LogoLightingAvailable = capabilities.LightingAvailable &&
            capabilities.LogoLightingAvailable &&
            capabilities.CanWriteHardware;
        BatteryControlAvailable = capabilities.BatteryControlAvailable && capabilities.CanWriteHardware;
        AcerServiceAvailable = capabilities.AcerServiceAvailable;
        AcerWmiAvailable = capabilities.AcerWmiAvailable;
        ChargeLimitEnabled = capabilities.ChargeLimitEnabled ?? _settings.ChargeLimit80Percent;
        OverdriveEnabled = capabilities.DeviceSettings.TryGetValue(
                DeviceSettingId.LcdOverdrive,
                out DeviceSettingState? overdrive) &&
            overdrive.Enabled == true;

        RefreshRates.Clear();
        foreach (int rate in capabilities.RefreshRates)
        {
            RefreshRates.Add(rate);
        }

        DisplayControlAvailable = capabilities.AuthorizedControls.HasFlag(HardwareControlCapabilities.Display) &&
            RefreshRates.Count > 0;
    }

    private void ApplySnapshot(HardwareSnapshot snapshot)
    {
        _snapshot = snapshot;
        if (snapshot.OperatingMode is OperatingMode operatingMode)
        {
            CurrentOperatingMode = operatingMode;
        }

        if (snapshot.FanMode is FanMode fanMode)
        {
            CurrentFanMode = fanMode;
        }

        if (snapshot.GpuMuxMode is GpuMuxMode muxMode)
        {
            CurrentGpuMuxMode = muxMode;
        }

        if (_isWindowVisible)
        {
            ApplySnapshotToUi(snapshot);
        }
        else if (ShowOsd)
        {
            ApplySnapshotToOsd(snapshot);
        }
        else
        {
            _lastUiSnapshot = null;
            _lastOsdSnapshot = null;
        }
    }

    private void ApplySnapshotToOsd(HardwareSnapshot snapshot)
    {
        HardwareSnapshot? previous = _lastOsdSnapshot;
        _lastUiSnapshot = null;
        _lastOsdSnapshot = snapshot;

        if (previous is null || previous.CpuTemperatureC != snapshot.CpuTemperatureC)
        {
            CpuTemperatureText = FormatNumber(snapshot.CpuTemperatureC, " °C");
        }

        if (previous is null || previous.GpuTemperatureC != snapshot.GpuTemperatureC)
        {
            GpuTemperatureText = FormatNumber(snapshot.GpuTemperatureC, " °C");
        }

        if (previous is null || previous.CpuFanRpm != snapshot.CpuFanRpm)
        {
            CpuFanText = FormatNumber(snapshot.CpuFanRpm, " RPM");
        }

        if (snapshot.OperatingMode is OperatingMode operatingMode)
        {
            CurrentOperatingModeName = LocalizeMode(operatingMode);
        }

        if (snapshot.FanMode is FanMode fanMode)
        {
            CurrentFanModeName = LocalizeFanMode(fanMode);
        }
    }

    private void ApplySnapshotToUi(HardwareSnapshot snapshot)
    {
        HardwareSnapshot? previous = _lastUiSnapshot;
        _lastUiSnapshot = snapshot;
        _lastOsdSnapshot = snapshot;

        if (previous is null || previous.CpuTemperatureC != snapshot.CpuTemperatureC)
        {
            CpuTemperatureValue = ClampPercent(snapshot.CpuTemperatureC);
            CpuTemperatureText = FormatNumber(snapshot.CpuTemperatureC, " °C");
        }

        if (previous is null || previous.GpuTemperatureC != snapshot.GpuTemperatureC)
        {
            GpuTemperatureValue = ClampPercent(snapshot.GpuTemperatureC);
            GpuTemperatureText = FormatNumber(snapshot.GpuTemperatureC, " °C");
        }

        if (previous is null || previous.CpuLoadPercent != snapshot.CpuLoadPercent)
        {
            CpuLoadValue = ClampPercent(snapshot.CpuLoadPercent);
            CpuLoadText = FormatNumber(snapshot.CpuLoadPercent, " %", 0);
        }

        if (previous is null || previous.GpuLoadPercent != snapshot.GpuLoadPercent)
        {
            GpuLoadValue = ClampPercent(snapshot.GpuLoadPercent);
            GpuLoadText = FormatNumber(snapshot.GpuLoadPercent, " %", 0);
        }

        if (previous is null || previous.CpuFanRpm != snapshot.CpuFanRpm)
        {
            CpuFanText = FormatNumber(snapshot.CpuFanRpm, " RPM");
        }

        if (previous is null || previous.GpuFanRpm != snapshot.GpuFanRpm)
        {
            GpuFanText = FormatNumber(snapshot.GpuFanRpm, " RPM");
        }

        if (previous is null || previous.GpuPowerWatts != snapshot.GpuPowerWatts)
        {
            GpuPowerText = FormatNumber(snapshot.GpuPowerWatts, " W", 1);
        }

        if (previous is null || previous.CpuClockMhz != snapshot.CpuClockMhz)
        {
            CpuClockText = FormatNumber(snapshot.CpuClockMhz, " MHz", 0);
        }

        if (previous is null || previous.GpuClockMhz != snapshot.GpuClockMhz)
        {
            GpuClockText = FormatNumber(snapshot.GpuClockMhz, " MHz", 0);
        }

        if (previous is null ||
            previous.MemoryUsedGb != snapshot.MemoryUsedGb ||
            previous.MemoryTotalGb != snapshot.MemoryTotalGb)
        {
            MemoryPercentValue = ComputeUsagePercent(snapshot.MemoryUsedGb, snapshot.MemoryTotalGb);
            MemoryText = FormatPair(snapshot.MemoryUsedGb, snapshot.MemoryTotalGb, " GB");
        }

        if (previous is null ||
            previous.VramUsedGb != snapshot.VramUsedGb ||
            previous.VramTotalGb != snapshot.VramTotalGb)
        {
            VramPercentValue = ComputeUsagePercent(snapshot.VramUsedGb, snapshot.VramTotalGb);
            VramText = FormatPair(snapshot.VramUsedGb, snapshot.VramTotalGb, " GB");
        }

        if (previous is null || previous.BatteryPercent != snapshot.BatteryPercent)
        {
            BatteryPercentValue = ClampPercent(snapshot.BatteryPercent);
            BatteryText = FormatNumber(snapshot.BatteryPercent, " %");
        }

        if (previous is null || previous.IsOnAcPower != snapshot.IsOnAcPower)
        {
            PowerSourceText = snapshot.IsOnAcPower switch
            {
                true => _localization.Get("Power.Ac"),
                false => _localization.Get("Power.Battery"),
                null => "--"
            };
        }

        if (previous is null || previous.DisplayRefreshRate != snapshot.DisplayRefreshRate)
        {
            RefreshRateText = FormatNumber(snapshot.DisplayRefreshRate, " Hz");
        }

        if (snapshot.OperatingMode is OperatingMode operatingMode)
        {
            CurrentOperatingModeName = LocalizeMode(operatingMode);
        }

        if (snapshot.FanMode is FanMode fanMode)
        {
            CurrentFanModeName = LocalizeFanMode(fanMode);
        }

        if (snapshot.GpuMuxMode is GpuMuxMode muxMode)
        {
            CurrentGpuMuxModeName = LocalizeMuxMode(muxMode);
        }
    }

    private async Task MonitorAsync(CancellationToken cancellationToken)
    {
        long lastPollTimestamp = Stopwatch.GetTimestamp();
        while (!cancellationToken.IsCancellationRequested)
        {
            TimeSpan interval = GetTelemetryPollingInterval();
            TimeSpan elapsed = Stopwatch.GetElapsedTime(lastPollTimestamp);
            bool immediateRefresh = Interlocked.Exchange(ref _telemetryRefreshRequested, 0) != 0;
            if (immediateRefresh)
            {
                _ = _telemetryWakeup.Wait(0, CancellationToken.None);
            }
            else if (elapsed < interval)
            {
                TimeSpan remaining = interval - elapsed;
                try
                {
                    bool signaled = await _telemetryWakeup.WaitAsync(remaining, cancellationToken);
                    if (signaled)
                    {
                        continue;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                if (Interlocked.Exchange(ref _telemetryRefreshRequested, 0) == 0 &&
                    Stopwatch.GetElapsedTime(lastPollTimestamp) < GetTelemetryPollingInterval())
                {
                    continue;
                }
            }

            try
            {
                bool readWithExtended = _extendedTelemetryEnabled;
                HardwareSnapshot snapshot = await _platform.ReadSnapshotAsync(cancellationToken);
                UpdatePrimaryGpuTemperatureAvailability(snapshot, readWithExtended);
                UpdateTelemetryFreshness(snapshot);
                ApplySnapshot(snapshot);
                bool resumeConsumed = await RestoreOperatingModeAfterResumeAsync(
                    snapshot,
                    cancellationToken);
                await HandlePowerTransitionAsync(
                    snapshot,
                    cancellationToken,
                    applyOperatingModeAutomation: !resumeConsumed);
                if (_customFanActive)
                {
                    await UpdateCustomFanAsync(snapshot, cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError("Telemetry refresh failed", exception);
                MarkTelemetryFailure();
            }
            finally
            {
                lastPollTimestamp = Stopwatch.GetTimestamp();
            }
        }
    }

    private void UpdateTelemetryFreshness(HardwareSnapshot snapshot)
    {
        if (snapshot.HasLivePrimaryTelemetry)
        {
            _telemetryFailureCount = 0;
            IsTelemetryStale = false;
            return;
        }

        MarkTelemetryFailure();
    }

    private void MarkTelemetryFailure()
    {
        _telemetryFailureCount++;
        if (_telemetryFailureCount >= 3)
        {
            IsTelemetryStale = true;
        }
    }

    private async Task<bool> RestoreOperatingModeAfterResumeAsync(
        HardwareSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _systemResumePending, 0) == 0)
        {
            return false;
        }

        await _hardwareGate.WaitAsync(cancellationToken);
        try
        {
            OperatingMode? target = StartupOperatingModePolicy.Resolve(
                _settings.LastAcMode,
                AutoEcoOnBattery,
                snapshot.IsOnAcPower);
            if (!target.HasValue)
            {
                _logger.Info("Resume operating mode restore skipped: power state unknown.");
                return true;
            }

            ApplyResult result = await EnsureAutomaticOperatingModeCoreAsync(
                target.Value,
                cancellationToken);
            if (result.IsSuccess)
            {
                string outcome = result.Message.Contains(
                    "already active",
                    StringComparison.OrdinalIgnoreCase)
                        ? "already-active"
                        : "applied";
                _logger.Info($"Resume operating mode restore {outcome}: target={target.Value}.");
            }
            else
            {
                _logger.Info($"Resume operating mode restore failed: target={target.Value}.");
                PublishResult(result);
            }

            return true;
        }
        finally
        {
            _hardwareGate.Release();
        }
    }

    private async Task HandlePowerTransitionAsync(
        HardwareSnapshot snapshot,
        CancellationToken cancellationToken,
        bool applyOperatingModeAutomation = true)
    {
        bool? previous = _lastAcState;
        _lastAcState = snapshot.IsOnAcPower;
        if (!previous.HasValue || !snapshot.IsOnAcPower.HasValue || previous == snapshot.IsOnAcPower)
        {
            return;
        }

        if (snapshot.IsOnAcPower == false)
        {
            if (applyOperatingModeAutomation && AutoEcoOnBattery)
            {
                if (snapshot.OperatingMode is OperatingMode mode &&
                    StartupOperatingModePolicy.ShouldRemember(mode))
                {
                    _settings.LastAcMode = mode;
                }

                await ApplyAutomaticOperatingModeAsync(OperatingMode.Eco, cancellationToken);
            }

            if (AutoRefreshRate && RefreshRates.Count > 0)
            {
                await ApplyAutomaticRefreshRateAsync(RefreshRates[0], cancellationToken);
            }
        }
        else
        {
            if (applyOperatingModeAutomation && AutoEcoOnBattery)
            {
                await ApplyAutomaticOperatingModeAsync(_settings.LastAcMode, cancellationToken);
            }

            if (AutoRefreshRate && RefreshRates.Count > 0)
            {
                await ApplyAutomaticRefreshRateAsync(RefreshRates[^1], cancellationToken);
            }
        }
    }

    private async Task ApplyAutomaticOperatingModeAsync(OperatingMode mode, CancellationToken cancellationToken)
    {
        await _hardwareGate.WaitAsync(cancellationToken);
        ApplyResult result;
        try
        {
            result = await EnsureAutomaticOperatingModeCoreAsync(mode, cancellationToken);
        }
        finally
        {
            _hardwareGate.Release();
        }

        PublishResult(result);
    }

    private async Task<ApplyResult> EnsureAutomaticOperatingModeCoreAsync(
        OperatingMode mode,
        CancellationToken cancellationToken)
    {
        if (mode is OperatingMode.Silent or OperatingMode.Eco && _customFanActive)
        {
            ApplyResult autoResult = await _platform.SetFanModeAsync(
                FanMode.Auto,
                cancellationToken: cancellationToken);
            if (!autoResult.IsSuccess)
            {
                return autoResult;
            }

            await _fanGuard.StopAsync();
            _customFanActive = false;
            _activeFanCurve = null;
            FanGuardActive = false;
            UpdateExtendedTelemetryState(requestRefresh: false, signalIntervalChange: true);
        }

        ApplyResult result = await _platform.EnsureOperatingModeAsync(mode, cancellationToken);
        if (result.IsSuccess)
        {
            CurrentOperatingMode = mode;
            CurrentOperatingModeName = LocalizeMode(mode);
        }

        return result;
    }

    private async Task ApplyAutomaticRefreshRateAsync(int rate, CancellationToken cancellationToken)
    {
        await _hardwareGate.WaitAsync(cancellationToken);
        try
        {
            ApplyResult result = await _platform.SetRefreshRateAsync(rate, OverdriveEnabled, cancellationToken);
            if (result.IsSuccess)
            {
                SelectedRefreshRate = rate;
                _snapshot = _snapshot with { DisplayRefreshRate = rate };
                if (_lastUiSnapshot is not null)
                {
                    _lastUiSnapshot = _lastUiSnapshot with { DisplayRefreshRate = rate };
                }

                if (_isWindowVisible)
                {
                    RefreshRateText = string.Create(CultureInfo.CurrentCulture, $"{rate} Hz");
                }
            }
        }
        finally
        {
            _hardwareGate.Release();
        }
    }

    private async Task UpdateCustomFanAsync(HardwareSnapshot snapshot, CancellationToken cancellationToken)
    {
        if (!_fanGuard.IsActive)
        {
            _customFanActive = false;
            _activeFanCurve = null;
            FanGuardActive = false;
            UpdateExtendedTelemetryState(requestRefresh: false, signalIntervalChange: true);
            _logger.Info("FanGuard is no longer active; custom fan updates stopped.");
            return;
        }

        FanCurve curve = _activeFanCurve ?? BuildFanCurve();
        (int cpu, int gpu) = EvaluateFanTargets(curve, snapshot);
        bool targetChanged = Math.Abs(cpu - _lastCpuFanTarget) >= 2 || Math.Abs(gpu - _lastGpuFanTarget) >= 2;
        bool refreshDue = DateTimeOffset.UtcNow - _lastFanWrite >= TimeSpan.FromSeconds(10);
        if (!targetChanged && !refreshDue)
        {
            return;
        }

        await _hardwareGate.WaitAsync(cancellationToken);
        try
        {
            ApplyResult result = await _platform.SetFanModeAsync(FanMode.Custom, cpu, gpu, cancellationToken);
            if (!result.IsSuccess)
            {
                _customFanActive = false;
                _activeFanCurve = null;
                FanGuardActive = false;
                await _fanGuard.StopAsync();
                UpdateExtendedTelemetryState(requestRefresh: false, signalIntervalChange: true);
                PublishResult(result);
                return;
            }

            _lastCpuFanTarget = cpu;
            _lastGpuFanTarget = gpu;
            _lastFanWrite = DateTimeOffset.UtcNow;
        }
        finally
        {
            _hardwareGate.Release();
        }
    }

    private async Task RefreshServicesCoreAsync(CancellationToken cancellationToken)
    {
        await _servicesGate.WaitAsync(cancellationToken);
        try
        {
            IReadOnlyList<ManagedServiceInfo> services = await _platform.GetManagedServicesAsync(cancellationToken);
            ManagedServices.Clear();
            foreach (ManagedServiceInfo service in services)
            {
                ManagedServices.Add(service);
            }

            _servicesLoaded = true;
        }
        finally
        {
            _servicesGate.Release();
        }
    }

    private void RebuildLocalizedValues()
    {
        _lastUiSnapshot = null;
        _lastOsdSnapshot = null;
        if (_capabilities is not null)
        {
            CompatibilityMessage = LocalizeCompatibility(_capabilities);
        }

        CurrentOperatingModeName = CurrentOperatingMode is OperatingMode operating
            ? LocalizeMode(operating)
            : "--";
        CurrentFanModeName = CurrentFanMode is FanMode fan ? LocalizeFanMode(fan) : "--";
        CurrentGpuMuxModeName = CurrentGpuMuxMode is GpuMuxMode mux ? LocalizeMuxMode(mux) : "--";
        PowerSourceText = _snapshot.IsOnAcPower switch
        {
            true => _localization.Get("Power.Ac"),
            false => _localization.Get("Power.Battery"),
            null => "--"
        };
        string zoneLabel = _localization.Get("Label.Zone");
        foreach (LightingZoneViewModel zone in LightingZones)
        {
            zone.ZoneLabel = zoneLabel;
        }

        RebuildModeOptions();
        RebuildLightingEffects();
        ValidateFanCurve();
        OnPropertyChanged(nameof(LightingColorAutomationName));
        OnPropertyChanged(nameof(CpuLabel));
        OnPropertyChanged(nameof(GpuLabel));
        OnPropertyChanged(nameof(CpuFanLabel));
        OnPropertyChanged(nameof(TelemetryStateText));
        if (!IsUpdateOperationRunning)
        {
            UpdateStatusText = GetDefaultUpdateStatusText();
        }
        NotifyShellNoticeChanged();
    }

    private string GetDefaultUpdateStatusText() => _localization.Get(
        !IsSelfUpdateAvailable
            ? "Description.StoreUpdates"
            : SelectedUpdateChannel == UpdateChannel.Rc
                ? "Description.CheckForUpdatesRc"
                : "Description.CheckForUpdates");

    private void RebuildModeOptions()
    {
        OperatingModes.Clear();
        foreach (OperatingMode mode in Enum.GetValues<OperatingMode>())
        {
            OperatingModes.Add(new SelectionOption<OperatingMode>(
                mode,
                LocalizeMode(mode),
                $"OperatingMode.{mode}"));
        }

        FanModes.Clear();
        foreach (FanMode mode in Enum.GetValues<FanMode>())
        {
            FanModes.Add(new SelectionOption<FanMode>(
                mode,
                LocalizeFanMode(mode),
                $"FanMode.{mode}"));
        }

        GpuMuxModes.Clear();
        foreach (GpuMuxMode mode in Enum.GetValues<GpuMuxMode>())
        {
            GpuMuxModes.Add(new SelectionOption<GpuMuxMode>(
                mode,
                LocalizeMuxMode(mode),
                $"GpuMuxMode.{mode}"));
        }
    }

    private void RebuildLightingEffects()
    {
        LightingEffect selectedEffect = SelectedLightingEffect;
        LightingEffects.Clear();
        foreach (LightingEffect effect in Enum.GetValues<LightingEffect>())
        {
            LightingEffects.Add(new SelectionOption<LightingEffect>(
                effect,
                _localization.Get($"LightingEffect.{effect}"),
                $"LightingEffect.{effect}"));
        }

        SelectedLightingEffect = selectedEffect;
        OnPropertyChanged(nameof(SelectedLightingEffect));
        OnPropertyChanged(nameof(SelectedLightingEffectOption));
    }

    private void AddFanCurvePoint(
        ObservableCollection<FanCurvePointViewModel> target,
        FanCurvePoint point,
        FanCurveChannel channel,
        int index,
        bool isSafetyEndpoint)
    {
        FanCurvePointViewModel item = new(point, channel, index, isSafetyEndpoint);
        item.PropertyChanged += FanCurvePointOnPropertyChanged;
        target.Add(item);
    }

    private static List<FanCurvePoint> NormalizeFanCurvePoints(List<FanCurvePoint> points)
    {
        FanCurve fallback = FanCurve.CreateDefault();
        return points.Count == fallback.Cpu.Count
            ? points
            : fallback.Cpu;
    }

    private void FanCurvePointOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FanCurvePointViewModel.TemperatureC) or
            nameof(FanCurvePointViewModel.SpeedPercent))
        {
            ValidateFanCurve();
        }
    }

    private void ValidateFanCurve()
    {
        foreach (FanCurvePointViewModel point in CpuFanPoints.Concat(GpuFanPoints))
        {
            point.SetValidation(string.Empty);
        }

        IReadOnlyList<FanCurveValidationIssue> issues = FanCurveEngine.Validate(BuildFanCurve());
        foreach (IGrouping<(FanCurveChannel Channel, int PointIndex), FanCurveValidationIssue> group in
                 issues
                     .Where(issue => issue.PointIndex.HasValue)
                     .GroupBy(issue => (issue.Channel, issue.PointIndex!.Value)))
        {
            ObservableCollection<FanCurvePointViewModel> points =
                group.Key.Channel == FanCurveChannel.Cpu ? CpuFanPoints : GpuFanPoints;
            if (group.Key.PointIndex >= 0 && group.Key.PointIndex < points.Count)
            {
                points[group.Key.PointIndex].SetValidation(
                    string.Join(Environment.NewLine, group.Select(LocalizeFanValidationIssue)));
            }
        }

        IsFanCurveValid = issues.Count == 0;
        FanCurveValidationMessage = IsFanCurveValid
            ? _localization.Get("Status.FanCurveValid")
            : string.Join(Environment.NewLine, issues.Select(LocalizeFanValidationIssue).Distinct());
    }

    private string LocalizeFanValidationIssue(FanCurveValidationIssue issue)
    {
        string channel = _localization.Get($"FanCurveChannel.{issue.Channel}");
        string template = _localization.Get($"FanCurveValidation.{issue.Code}");
        return issue.Code switch
        {
            FanCurveValidationCode.TooFewPoints => string.Format(
                CultureInfo.CurrentCulture,
                template,
                channel,
                issue.MinimumPointCount),
            FanCurveValidationCode.TemperatureOutOfRange => string.Format(
                CultureInfo.CurrentCulture,
                template,
                channel,
                issue.PointIndex.GetValueOrDefault() + 1,
                issue.MinimumTemperatureC,
                issue.MaximumTemperatureC),
            FanCurveValidationCode.TemperatureNotIncreasing => string.Format(
                CultureInfo.CurrentCulture,
                template,
                channel,
                issue.PointIndex.GetValueOrDefault() + 1),
            FanCurveValidationCode.SpeedOutOfRange => string.Format(
                CultureInfo.CurrentCulture,
                template,
                channel,
                issue.PointIndex.GetValueOrDefault() + 1,
                issue.MinimumSpeedPercent,
                issue.MaximumSpeedPercent),
            FanCurveValidationCode.SpeedDecreases => string.Format(
                CultureInfo.CurrentCulture,
                template,
                channel,
                issue.PointIndex.GetValueOrDefault() + 1),
            FanCurveValidationCode.InvalidSafetyEndpoint => string.Format(
                CultureInfo.CurrentCulture,
                template,
                channel,
                FanCurveEngine.SafetyTemperatureC),
            _ => template
        };
    }

    private string LocalizeCompatibility(DeviceCapabilities capabilities)
    {
        string template = _localization.Get($"Compatibility.{capabilities.WriteBlockReason}");
        return capabilities.WriteBlockReason switch
        {
            HardwareWriteBlockReason.None => string.Format(
                CultureInfo.CurrentCulture,
                template,
                capabilities.Device.Model,
                capabilities.Device.BiosVersion),
            HardwareWriteBlockReason.UnsupportedTargetProfile => string.Format(
                CultureInfo.CurrentCulture,
                template,
                capabilities.Device.Model,
                capabilities.Device.BiosVersion),
            HardwareWriteBlockReason.ControlNotAuthorized => template,
            _ => template
        };
    }

    private FanCurve BuildFanCurve() => new()
    {
        Cpu = CpuFanPoints.Select(point => point.ToModel()).ToList(),
        Gpu = GpuFanPoints.Select(point => point.ToModel()).ToList(),
        MinimumSpeedPercent = Math.Clamp(_settings.FanCurve.MinimumSpeedPercent, 20, 100)
    };

    private LightingProfile BuildLightingProfile() => new()
    {
        Effect = SelectedLightingEffect,
        Brightness = LightingBrightness,
        Speed = LightingSpeed,
        Direction = LightingDirection,
        PrimaryColor = LightingPrimaryColor,
        ZoneColors = LightingZones.Select(zone => zone.Color).ToList(),
        LogoEnabled = LogoLightingEnabled
    };

    private static (int Cpu, int Gpu) EvaluateFanTargets(FanCurve curve, HardwareSnapshot snapshot)
    {
        double cpuTemperature = snapshot.CpuTemperatureC ?? FanCurveEngine.SafetyTemperatureC;
        double gpuTemperature = snapshot.GpuTemperatureC ?? FanCurveEngine.SafetyTemperatureC;
        return (
            FanCurveEngine.Evaluate(curve.Cpu, cpuTemperature, curve.MinimumSpeedPercent),
            FanCurveEngine.Evaluate(curve.Gpu, gpuTemperature, curve.MinimumSpeedPercent));
    }

    private async Task SaveSettingsAsync()
    {
        _settings.Language = CurrentLanguage;
        _settings.UpdateChannel = SelectedUpdateChannel;
        _settings.RunAtStartup = RunAtStartup;
        _settings.StartMinimized = StartMinimized;
        _settings.AutoEcoOnBattery = AutoEcoOnBattery;
        _settings.AutoRefreshRate = AutoRefreshRate;
        _settings.ShowOsd = ShowOsd;
        _settings.EnableGlobalHotkeys = EnableGlobalHotkeys;
        _settings.ChargeLimit80Percent = ChargeLimitEnabled;
        await _settingsStore.SaveAsync(_settings, CancellationToken.None);
    }

    private void PublishResult(ApplyResult result)
    {
        StatusIsError = !result.IsSuccess;
        if (result.IsSuccess)
        {
            StatusMessage = _localization.Get("Status.Applied");
        }
        else
        {
            _logger.LogError($"Operation failed with {result.Status}: {result.Message}");
            StatusMessage = result.Status switch
            {
                ApplyStatus.NotSupported when !HardwareWritesEnabled => CompatibilityMessage,
                ApplyStatus.NotSupported => _localization.Get("Status.NotSupported"),
                ApplyStatus.RequiresElevation => _localization.Get("Status.ElevationCancelled"),
                _ => _localization.Get("Status.OperationFailed")
            };
        }

        RebootRequired |= result.RequiresReboot;
    }

    private void PublishError(string message)
    {
        StatusIsError = true;
        StatusMessage = message;
    }

    private string LocalizeMode(OperatingMode mode) => _localization.Get($"OperatingMode.{mode}");

    private string LocalizeFanMode(FanMode mode) => _localization.Get($"FanMode.{mode}");

    private string LocalizeMuxMode(GpuMuxMode mode) => _localization.Get($"GpuMuxMode.{mode}");

    private static double ClampPercent(int? value) => Math.Clamp(value ?? 0, 0, 100);

    private static double ClampPercent(double? value) =>
        value is double numeric && double.IsFinite(numeric)
            ? Math.Clamp(numeric, 0d, 100d)
            : 0d;

    private static double ComputeUsagePercent(double? used, double? total) =>
        used is double usedValue &&
        total is double totalValue &&
        double.IsFinite(usedValue) &&
        double.IsFinite(totalValue) &&
        totalValue > 0d
            ? Math.Clamp(usedValue / totalValue * 100d, 0d, 100d)
            : 0d;

    private static string FormatNumber(double? value, string suffix, int decimals)
    {
        if (!value.HasValue)
        {
            return "--";
        }

        double rounded = Math.Round(value.Value, decimals);
        return decimals switch
        {
            0 => string.Create(CultureInfo.CurrentCulture, $"{rounded:F0}{suffix}"),
            1 => string.Create(CultureInfo.CurrentCulture, $"{rounded:F1}{suffix}"),
            _ => $"{rounded.ToString($"F{decimals}", CultureInfo.CurrentCulture)}{suffix}"
        };
    }

    private static string FormatNumber(int? value, string suffix) => value.HasValue
        ? string.Create(CultureInfo.CurrentCulture, $"{value.Value}{suffix}")
        : "--";

    private static string FormatPair(double? used, double? total, string suffix) =>
        used.HasValue && total.HasValue
            ? string.Create(CultureInfo.CurrentCulture, $"{used.Value:F1} / {total.Value:F1}{suffix}")
            : "--";

    private TimeSpan GetTelemetryPollingInterval() =>
        TelemetryPollingPolicy.GetInterval(_isWindowVisible, ShowOsd, _customFanActive);

    private void SetPlatformExtendedTelemetryEnabled(bool enabled)
    {
        _extendedTelemetryEnabled = enabled;
        _platform.SetExtendedTelemetryEnabled(enabled);
    }

    private void UpdatePrimaryGpuTemperatureAvailability(
        HardwareSnapshot snapshot,
        bool readWithExtendedTelemetry)
    {
        bool? observed = null;
        if (!readWithExtendedTelemetry)
        {
            observed = snapshot.GpuTemperatureC.HasValue;
        }
        else if (!snapshot.GpuTemperatureC.HasValue)
        {
            observed = false;
        }

        if (observed is not bool available || _primaryGpuTemperatureAvailable == available)
        {
            return;
        }

        _primaryGpuTemperatureAvailable = available;
        UpdateExtendedTelemetryState(requestRefresh: !available && (ShowOsd || _customFanActive));
    }

    private void UpdateExtendedTelemetryState(
        bool requestRefresh = false,
        bool signalIntervalChange = false)
    {
        bool shouldEnable = TelemetryPollingPolicy.ShouldEnableExtendedTelemetry(
            _isWindowVisible,
            SelectedSection == AppSection.Monitor,
            ShowOsd,
            _customFanActive,
            _primaryGpuTemperatureAvailable);
        bool enabledNow = shouldEnable && !_extendedTelemetryEnabled;
        SetPlatformExtendedTelemetryEnabled(shouldEnable);
        if (requestRefresh || enabledNow)
        {
            RequestTelemetryRefresh();
        }
        else if (signalIntervalChange)
        {
            SignalTelemetryWakeup();
        }
    }

    private void RequestTelemetryRefresh()
    {
        Interlocked.Exchange(ref _telemetryRefreshRequested, 1);
        SignalTelemetryWakeup();
    }

    private void SignalTelemetryWakeup()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            if (_telemetryWakeup.CurrentCount == 0)
            {
                _telemetryWakeup.Release();
            }
        }
        catch (SemaphoreFullException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void NotifyShellNoticeChanged()
    {
        OnPropertyChanged(nameof(ShellNotice));
        OnPropertyChanged(nameof(IsShellNoticeOpen));
        OnPropertyChanged(nameof(ShellNoticeMessage));
    }

    partial void OnSelectedSectionChanged(AppSection value) =>
        UpdateExtendedTelemetryState(requestRefresh: _isWindowVisible && value == AppSection.Monitor);

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanApplyFanCurve));
    }

    partial void OnStatusIsErrorChanged(bool value)
    {
        NotifyShellNoticeChanged();
    }

    partial void OnStatusMessageChanged(string value) => NotifyShellNoticeChanged();

    partial void OnIsInitializedChanged(bool value) => NotifyShellNoticeChanged();

    partial void OnHardwareWritesEnabledChanged(bool value) => NotifyShellNoticeChanged();

    partial void OnCompatibilityMessageChanged(string value) => NotifyShellNoticeChanged();

    partial void OnRebootRequiredChanged(bool value) => NotifyShellNoticeChanged();

    partial void OnFanControlAvailableChanged(bool value) =>
        OnPropertyChanged(nameof(CanApplyFanCurve));

    partial void OnIsFanCurveValidChanged(bool value) =>
        OnPropertyChanged(nameof(CanApplyFanCurve));

    partial void OnShowOsdChanged(bool value)
    {
        if (value)
        {
            ApplySnapshot(_snapshot);
        }

        UpdateExtendedTelemetryState(requestRefresh: value, signalIntervalChange: !value);
    }

    private void OnModeKeyPressed(object? sender, EventArgs e)
    {
        _uiDispatcher.Post(CycleOperatingModeCoreAsync);
    }
}
