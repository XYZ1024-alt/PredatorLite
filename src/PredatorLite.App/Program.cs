using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using PredatorLite.App.Services;

namespace PredatorLite.App;

internal static partial class Program
{
    private const string InstanceKey = "PredatorLite.PrimaryInstance";
    private const string MeasurementInstanceKeyPrefix = "--startup-instance-key=";
    private const uint Infinite = 0xFFFFFFFF;
    private const uint Th32csSnapProcess = 0x00000002;
    private const int ErrorNoMoreFiles = 18;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    private static readonly object ActivationSync = new();
    private static App? _app;
    private static DispatcherQueue? _dispatcherQueue;
    private static bool _activationPending;

    internal static bool IsStartupTaskActivation { get; private set; }

    internal static bool IsIsolatedStartupMeasurementActive { get; private set; }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            StartupTelemetry.Start(args);
            WinRT.ComWrappersSupport.InitializeComWrappers();
            AppActivationArguments activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            IsStartupTaskActivation = activation.Kind == ExtendedActivationKind.StartupTask;
            bool isolatedMeasurement = IsIsolatedStartupMeasurement(args);
            IsIsolatedStartupMeasurementActive = isolatedMeasurement;
            if (RedirectToPrimaryInstance(GetInstanceKey(args, isolatedMeasurement), activation))
            {
                return 0;
            }

            if (!isolatedMeasurement && HasConflictingDistributionProcess())
            {
                NativeMethods.ShowError(
                    IntPtr.Zero,
                    "Another PredatorLite installation is already running. Close it before opening this version.",
                    "PredatorLite");
                return 0;
            }

            Application.Start(_ =>
            {
                DispatcherQueue dispatcher = DispatcherQueue.GetForCurrentThread();
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherQueueSynchronizationContext(dispatcher));
                StartupTelemetry.Mark("xaml-start");

                App app = new();
                lock (ActivationSync)
                {
                    _dispatcherQueue = dispatcher;
                    _app = app;
                }

                DispatchPendingActivation();
            });
            return Environment.ExitCode;
        }
        catch (Exception exception)
        {
            NativeMethods.ShowError(
                IntPtr.Zero,
                $"PredatorLite could not start.\n\n{exception.Message}",
                "PredatorLite");
            return 1;
        }
    }

    private static bool RedirectToPrimaryInstance(
        string instanceKey,
        AppActivationArguments activation)
    {
        AppInstance instance = AppInstance.FindOrRegisterForKey(instanceKey);
        if (instance.IsCurrent)
        {
            instance.Activated += OnActivated;
            StartupTelemetry.Mark("primary-instance");
            return false;
        }

        StartupTelemetry.Mark("redirect-start");
        RedirectActivation(activation, instance);
        StartupTelemetry.Mark("redirect-complete");
        return true;
    }

    private static bool IsIsolatedStartupMeasurement(string[] arguments)
    {
        bool trayOnly = false;
        bool hasMeasurementPipe = false;
        foreach (string argument in arguments)
        {
            if (string.Equals(argument, "--startup-tray-only", StringComparison.OrdinalIgnoreCase))
            {
                trayOnly = true;
            }
            else if (argument.StartsWith("--startup-pipe=", StringComparison.OrdinalIgnoreCase))
            {
                hasMeasurementPipe = true;
            }

            if (trayOnly && hasMeasurementPipe)
            {
                return true;
            }
        }

        return false;
    }

    private static string GetInstanceKey(string[] arguments, bool isolatedMeasurement)
    {
        if (!isolatedMeasurement)
        {
            return InstanceKey;
        }

        string? requestedKey = arguments
            .FirstOrDefault(argument => argument.StartsWith(
                MeasurementInstanceKeyPrefix,
                StringComparison.OrdinalIgnoreCase))?
            [MeasurementInstanceKeyPrefix.Length..];
        return Guid.TryParse(requestedKey, out Guid measurementKey)
            ? $"{InstanceKey}.StartupMeasurement.{measurementKey:N}"
            : $"{InstanceKey}.StartupMeasurement.{Environment.ProcessId}";
    }

    private static void RedirectActivation(
        AppActivationArguments activation,
        AppInstance primaryInstance)
    {
        using EventWaitHandle completed = new(false, EventResetMode.ManualReset);
        Task redirectTask = Task.Run(async () =>
        {
            try
            {
                await primaryInstance.RedirectActivationToAsync(activation);
            }
            finally
            {
                completed.Set();
            }
        });

        IntPtr[] handles = [completed.SafeWaitHandle.DangerousGetHandle()];
        int result = CoWaitForMultipleObjects(
            flags: 0,
            timeoutMilliseconds: Infinite,
            handleCount: 1,
            handles,
            out _);
        GC.KeepAlive(completed);
        Marshal.ThrowExceptionForHR(result);
        redirectTask.GetAwaiter().GetResult();
    }

    private static void OnActivated(object? sender, AppActivationArguments args)
    {
        if (args.Kind == ExtendedActivationKind.StartupTask)
        {
            return;
        }

        DispatcherQueue? dispatcher;
        lock (ActivationSync)
        {
            _activationPending = true;
            dispatcher = _dispatcherQueue;
        }

        if (dispatcher is not null)
        {
            _ = dispatcher.TryEnqueue(DispatchPendingActivation);
        }
    }

    private static void DispatchPendingActivation()
    {
        App? app;
        lock (ActivationSync)
        {
            if (!_activationPending || _app is null)
            {
                return;
            }

            _activationPending = false;
            app = _app;
        }

        app.ShowForRedirectedActivation();
    }

    private static unsafe bool HasConflictingDistributionProcess()
    {
        IntPtr snapshot = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snapshot == IntPtr.Zero || snapshot == InvalidHandleValue)
        {
            return true;
        }

        try
        {
            uint currentProcessId = (uint)Environment.ProcessId;
            ProcessEntry32W entry = default;
            entry.Size = (uint)sizeof(ProcessEntry32W);
            if (!Process32First(snapshot, ref entry))
            {
                return true;
            }

            do
            {
                ReadOnlySpan<char> exeFile = new(entry.ExeFile, 260);
                int nullIndex = exeFile.IndexOf('\0');
                if (nullIndex >= 0)
                {
                    exeFile = exeFile[..nullIndex];
                }

                if ((exeFile.Equals("PredatorLite.exe", StringComparison.OrdinalIgnoreCase) ||
                        exeFile.Equals("PredatorLite", StringComparison.OrdinalIgnoreCase)) &&
                    entry.ProcessId != currentProcessId)
                {
                    return true;
                }
            }
            while (Process32Next(snapshot, ref entry));

            return Marshal.GetLastPInvokeError() != ErrorNoMoreFiles;
        }
        finally
        {
            _ = CloseHandle(snapshot);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct ProcessEntry32W
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public UIntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        public fixed ushort ExeFile[260];
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [LibraryImport("kernel32.dll", EntryPoint = "Process32FirstW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool Process32First(IntPtr snapshot, ref ProcessEntry32W entry);

    [LibraryImport("kernel32.dll", EntryPoint = "Process32NextW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool Process32Next(IntPtr snapshot, ref ProcessEntry32W entry);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);

    [DllImport("ole32.dll")]
    private static extern int CoWaitForMultipleObjects(
        uint flags,
        uint timeoutMilliseconds,
        uint handleCount,
        IntPtr[] handles,
        out uint index);
}
