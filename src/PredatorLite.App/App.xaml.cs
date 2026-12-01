using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using PredatorLite.App.Services;
using PredatorLite.App.ViewModels;
using PredatorLite.Core.Abstractions;
using PredatorLite.Core.Models;
using PredatorLite.Core.Services;
using PredatorLite.Platform.Windows;
using PredatorLite.Platform.Windows.SystemIntegration;

namespace PredatorLite.App;

[SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "WinUI owns the Application lifetime; ExitAsync releases all owned resources.")]
public partial class App : Application
{
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(10);

    private FileAppLogger? _logger;
    private MainViewModel? _viewModel;
    private MainWindow? _mainWindow;
    private int _launchStarted;
    private int _redirectedActivationPending;
    private int _exitStarted;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledUiException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledProcessException;
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        if (Interlocked.Exchange(ref _launchStarted, 1) != 0)
        {
            return;
        }

        _logger = new FileAppLogger();

        LocalizationService? localization = null;
        JsonSettingsStore? settingsStore = null;
        try
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
            {
                throw new PlatformNotSupportedException("PredatorLite requires Windows 11 24H2 or later.");
            }

            string[] commandLineArguments = Environment.GetCommandLineArgs();
            bool startHidden =
                Program.IsStartupTaskActivation ||
                commandLineArguments.Skip(1).Any(argument =>
                    string.Equals(argument, "--background", StringComparison.OrdinalIgnoreCase));
            bool startupTrayOnly = commandLineArguments.Skip(1).Any(argument =>
                string.Equals(argument, "--startup-tray-only", StringComparison.OrdinalIgnoreCase));

            settingsStore = new JsonSettingsStore();
            string startupLanguage = startupTrayOnly
                ? "zh-CN"
                : TryReadStartupLanguage(settingsStore.SettingsPath);

            DispatcherQueue dispatcher = DispatcherQueue.GetForCurrentThread();
            localization = new LocalizationService();
            localization.SetLanguage(startupLanguage);
            StartupTelemetry.Mark("localization-ready");
            MainWindow? window = null;
            DesktopUserInteraction interaction = new(
                () => window?.Content is FrameworkElement element ? element.XamlRoot : null,
                () => window?.WindowHandle ?? IntPtr.Zero,
                localization,
                _logger);

            Version assemblyVersion = typeof(App).Assembly.GetName().Version ?? new Version(0, 0, 0, 0);
            Version applicationVersion = new(
                assemblyVersion.Major,
                assemblyVersion.Minor,
                Math.Max(assemblyVersion.Build, 0),
                Math.Max(assemblyVersion.Revision, 0));
            string? informationalVersion = typeof(App).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
                .InformationalVersion;
            ApplicationReleaseVersion applicationReleaseVersion =
                ApplicationReleaseVersion.TryParse(
                    informationalVersion,
                    out ApplicationReleaseVersion parsedReleaseVersion,
                    allowLeadingV: false,
                    allowBuildMetadata: true)
                    ? parsedReleaseVersion
                    : ApplicationReleaseVersion.FromVersion(applicationVersion);
            IApplicationUpdateService? updateService;
            IStartupRegistration startupRegistration;
            bool serviceManagementAvailable;
#if STORE_DISTRIBUTION
            updateService = null;
            startupRegistration = new PackagedStartupRegistration(_logger);
            serviceManagementAvailable = false;
#else
            updateService = new GitHubApplicationUpdateService(
                new Uri(
                    "https://api.github.com/repos/XYZ1024-alt/PredatorLite/releases/latest",
                    UriKind.Absolute),
                "XYZ1024-alt",
                "PredatorLite",
                Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "PredatorLite",
                    "Updates"),
                applicationReleaseVersion.DisplayVersion);
            startupRegistration = new RegistryStartupRegistration(_logger);
            serviceManagementAvailable = true;
#endif
            FanGuardClient fanGuard = new(_logger);
            _viewModel = new MainViewModel(
                new PredatorPlatform(_logger, fanGuard),
                settingsStore,
                _logger,
                new QuickAccessModeKeySource(_logger),
                fanGuard,
                localization,
                interaction,
                startupRegistration,
                updateService,
                serviceManagementAvailable,
                applicationReleaseVersion,
                new WinUiDispatcher(dispatcher, _logger));

            window = new MainWindow(
                _viewModel,
                localization,
                _logger,
                startHidden,
                ExitAsync);
            _mainWindow = window;
            StartupTelemetry.Mark("window-created");
            window.Activate();
            if (startHidden)
            {
                window.HideToTray();
            }

            if (Interlocked.Exchange(ref _redirectedActivationPending, 0) != 0)
            {
                ShowForRedirectedActivation();
            }

            await window.TrayReady;
            StartupTelemetry.Mark("tray-ready");
            _logger.Info(
                $"Startup tray ready in {StartupTelemetry.ElapsedMilliseconds} ms: hidden={startHidden}.");
            if (startupTrayOnly)
            {
                _logger.Info("Startup measurement stopped before hardware initialization.");
                return;
            }

            await _viewModel.InitializeAsync();
            if (_viewModel.StartMinimized)
            {
                window.HideToTray();
            }
        }
        catch (Exception exception)
        {
            if (_viewModel is null)
            {
                settingsStore?.Dispose();
            }

            _logger.LogError("PredatorLite startup failed", exception);
            string message = localization?.Get("Status.InitializationFailed") ??
                "PredatorLite could not initialize. Review the logs for details.";
            NativeMethods.ShowError(_mainWindow?.WindowHandle ?? IntPtr.Zero, message, "PredatorLite");
            await ExitAsync(1);
        }
    }

    internal void ShowForRedirectedActivation()
    {
        if (Volatile.Read(ref _exitStarted) != 0)
        {
            return;
        }

        MainWindow? window = _mainWindow;
        if (window is null)
        {
            Interlocked.Exchange(ref _redirectedActivationPending, 1);
            return;
        }

        window.ShowAndActivate();
        StartupTelemetry.Mark("redirect-activated");
    }

    private async Task ExitAsync(int exitCode)
    {
        if (Interlocked.Exchange(ref _exitStarted, 1) != 0)
        {
            return;
        }

        Environment.ExitCode = exitCode;
        try
        {
            _mainWindow?.PrepareForExit();
        }
        catch (Exception exception)
        {
            _logger?.LogError("Window shutdown preparation failed", exception);
        }

        try
        {
            if (_viewModel is not null)
            {
                await _viewModel.DisposeAsync()
                    .AsTask()
                    .WaitAsync(ShutdownTimeout);
            }
        }
        catch (TimeoutException exception)
        {
            _logger?.LogError(
                "Application shutdown exceeded the timeout; continuing forced exit.",
                exception);
        }
        catch (Exception exception)
        {
            _logger?.LogError("Application service shutdown failed", exception);
        }

        try
        {
            _mainWindow?.Close();
        }
        catch (Exception exception)
        {
            _logger?.LogError("Window close failed", exception);
        }

        try
        {
            _logger?.Dispose();
        }
        finally
        {
            Exit();
        }
    }

    private void OnUnhandledUiException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        _logger?.LogError("Unhandled UI exception", e.Exception);
        e.Handled = true;
    }

    private void OnUnhandledProcessException(object? sender, System.UnhandledExceptionEventArgs e) =>
        _logger?.LogError("Unhandled process exception", e.ExceptionObject as Exception);

    private static string TryReadStartupLanguage(string settingsPath)
    {
        try
        {
            if (!File.Exists(settingsPath))
            {
                return "zh-CN";
            }

            using FileStream stream = new(
                settingsPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length <= 0 || stream.Length > 64 * 1024)
            {
                return "zh-CN";
            }

            byte[] buffer = new byte[(int)stream.Length];
            int bytesRead = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            if (bytesRead <= 0)
            {
                return "zh-CN";
            }

            ReadOnlySpan<byte> json = buffer.AsSpan(0, bytesRead);
            if (json.Length >= 3 && json[0] == 0xEF && json[1] == 0xBB && json[2] == 0xBF)
            {
                json = json[3..];
            }

            Utf8JsonReader reader = new(json);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return "zh-CN";
            }

            int? schemaVersion = null;
            string? language = null;
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                {
                    break;
                }

                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    continue;
                }

                if (IsJsonPropertyName(ref reader, "SchemaVersion"u8, "SchemaVersion"))
                {
                    if (reader.Read())
                    {
                        if (reader.TokenType == JsonTokenType.Number &&
                            reader.TryGetInt32(out int version))
                        {
                            schemaVersion = version;
                        }
                        else if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                        {
                            reader.Skip();
                        }
                    }
                }
                else if (IsJsonPropertyName(ref reader, "Language"u8, "Language"))
                {
                    if (reader.Read())
                    {
                        if (reader.TokenType == JsonTokenType.String)
                        {
                            language = reader.GetString();
                        }
                        else if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                        {
                            reader.Skip();
                        }
                    }
                }
                else
                {
                    reader.Skip();
                }

                if (schemaVersion.HasValue && language is not null)
                {
                    break;
                }
            }

            if (schemaVersion == AppSettings.CurrentSchemaVersion &&
                string.Equals(language, "en-US", StringComparison.OrdinalIgnoreCase))
            {
                return "en-US";
            }
        }
        catch
        {
        }

        return "zh-CN";
    }

    private static bool IsJsonPropertyName(
        ref Utf8JsonReader reader,
        ReadOnlySpan<byte> expectedUtf8,
        string expectedName) =>
        reader.ValueTextEquals(expectedUtf8) ||
        string.Equals(reader.GetString(), expectedName, StringComparison.OrdinalIgnoreCase);
}
