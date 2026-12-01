using System.Diagnostics;
using System.Runtime.InteropServices;
using PredatorLite.Core.Models;

namespace PredatorLite.Platform.Windows.SystemIntegration;

internal static class ServiceInspector
{
    internal const uint ServiceStatusProcessSize = 36;

    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryConfig = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const int ScStatusProcessInfo = 0;
    private const int ErrorAccessDenied = 5;
    private const int ErrorInsufficientBuffer = 122;
    private const int ErrorServiceDoesNotExist = 1060;
    private const int InitialConfigBufferSize = 8192;
    private const int MaxConfigBufferSize = 65536;

    private static readonly string[] RequiredServiceOrder =
    [
        "AcerServiceSvc",
        "AASSvc",
        "AcerLightingService",
        "AcerQAAgentSvis",
        "AcerCCAgentSvis",
        "ASMSvc"
    ];

    private static readonly string[] ManagedConflictOrder =
    [
        "AcerDIAgentSvis",
        "AcerDeviceEnablingServiceV2",
        "PredatorService"
    ];

    private static readonly string[] AllServiceOrder = RequiredServiceOrder
        .Concat(ManagedConflictOrder)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    private static readonly HashSet<string> Required = new(
        RequiredServiceOrder,
        StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> ManagedConflicts = new(
        ManagedConflictOrder,
        StringComparer.OrdinalIgnoreCase);

    internal static IReadOnlyList<string> RequiredServiceNames => RequiredServiceOrder;

    internal static IReadOnlyList<string> ManagedConflictServiceNames => ManagedConflictOrder;

    internal static bool IsRequiredService(string serviceName) =>
        Required.Contains(serviceName);

    internal static bool IsManagedConflictService(string serviceName) =>
        ManagedConflicts.Contains(serviceName);

    public static IReadOnlyList<ManagedServiceInfo> Read()
    {
        IntPtr serviceControlManager = OpenSCManager(null, null, ScManagerConnect);
        if (serviceControlManager == IntPtr.Zero)
        {
            return [];
        }

        List<ManagedServiceInfo> services = new(AllServiceOrder.Length);
        IntPtr configBuffer = IntPtr.Zero;
        int configBufferSize = InitialConfigBufferSize;
        try
        {
            configBuffer = Marshal.AllocHGlobal(configBufferSize);
            for (int i = 0; i < AllServiceOrder.Length; i++)
            {
                string name = AllServiceOrder[i];
                services.Add(QueryService(
                    serviceControlManager,
                    name,
                    ref configBuffer,
                    ref configBufferSize));
            }
        }
        catch
        {
            return [];
        }
        finally
        {
            if (configBuffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(configBuffer);
            }

            _ = CloseServiceHandle(serviceControlManager);
        }

        return services;
    }

    internal static ManagedServiceInfo CreateServiceInfo(
        string name,
        string? displayName,
        string? status,
        string? startMode,
        string? pathName,
        Func<string, string?>? fileVersionReader = null)
    {
        string? fileVersion = ResolveFileVersion(pathName, fileVersionReader);
        return new ManagedServiceInfo(
            name,
            string.IsNullOrWhiteSpace(displayName) ? name : displayName,
            string.IsNullOrWhiteSpace(status) ? "Unknown" : status,
            string.IsNullOrWhiteSpace(startMode) ? "Unknown" : startMode,
            Required.Contains(name),
            ManagedConflicts.Contains(name),
            fileVersion,
            string.IsNullOrWhiteSpace(pathName) ? null : pathName);
    }

    internal static string FormatServiceState(uint currentState) => currentState switch
    {
        1 => "Stopped",
        2 => "Start Pending",
        3 => "Stop Pending",
        4 => "Running",
        5 => "Continue Pending",
        6 => "Pause Pending",
        7 => "Paused",
        _ => "Unknown"
    };

    internal static string FormatStartMode(uint startType) => startType switch
    {
        0 => "Boot",
        1 => "System",
        2 => "Auto",
        3 => "Manual",
        4 => "Disabled",
        _ => "Unknown"
    };

    internal static string? ExtractExecutablePath(string? pathName)
    {
        if (string.IsNullOrWhiteSpace(pathName))
        {
            return null;
        }

        string trimmed = pathName.Trim();
        if (trimmed[0] == '"')
        {
            int closingQuote = trimmed.IndexOf('"', 1);
            if (closingQuote <= 1)
            {
                return null;
            }

            string quoted = trimmed[1..closingQuote].Trim();
            return quoted.Length > 0 ? quoted : null;
        }

        int searchStart = 0;
        while (searchStart < trimmed.Length)
        {
            int extension = trimmed.IndexOf(".exe", searchStart, StringComparison.OrdinalIgnoreCase);
            if (extension < 0)
            {
                return null;
            }

            int end = extension + 4;
            if (end == trimmed.Length || char.IsWhiteSpace(trimmed[end]))
            {
                return trimmed[..end];
            }

            searchStart = end;
        }

        return null;
    }

    internal static string? ResolveFileVersion(
        string? pathName,
        Func<string, string?>? fileVersionReader = null)
    {
        string? executablePath = ExtractExecutablePath(pathName);
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return null;
        }

        try
        {
            string expandedPath = Environment.ExpandEnvironmentVariables(executablePath);
            string? version = fileVersionReader is not null
                ? fileVersionReader(expandedPath)
                : File.Exists(expandedPath)
                    ? FileVersionInfo.GetVersionInfo(expandedPath).FileVersion
                    : null;
            return string.IsNullOrWhiteSpace(version) ? null : version.Trim();
        }
        catch
        {
            return null;
        }
    }

    private static ManagedServiceInfo QueryService(
        IntPtr serviceControlManager,
        string name,
        ref IntPtr configBuffer,
        ref int configBufferSize)
    {
        IntPtr serviceHandle = OpenService(
            serviceControlManager,
            name,
            ServiceQueryConfig | ServiceQueryStatus);
        if (serviceHandle == IntPtr.Zero)
        {
            int error = Marshal.GetLastWin32Error();
            return error switch
            {
                ErrorServiceDoesNotExist => CreateNotInstalledServiceInfo(name),
                ErrorAccessDenied => QueryServiceStatusOnly(serviceControlManager, name),
                _ => CreateServiceInfo(name, name, "Unknown", "Unknown", null)
            };
        }

        try
        {
            string? status = TryReadServiceStatus(serviceHandle);
            (string? displayName, string? startMode, string? pathName) = TryReadServiceConfig(
                serviceHandle,
                ref configBuffer,
                ref configBufferSize);

            return CreateServiceInfo(name, displayName, status, startMode, pathName);
        }
        finally
        {
            _ = CloseServiceHandle(serviceHandle);
        }
    }

    private static ManagedServiceInfo QueryServiceStatusOnly(
        IntPtr serviceControlManager,
        string name)
    {
        IntPtr serviceHandle = OpenService(serviceControlManager, name, ServiceQueryStatus);
        if (serviceHandle == IntPtr.Zero)
        {
            int error = Marshal.GetLastWin32Error();
            return error == ErrorServiceDoesNotExist
                ? CreateNotInstalledServiceInfo(name)
                : CreateServiceInfo(name, name, "Unknown", "Unknown", null);
        }

        try
        {
            string? status = TryReadServiceStatus(serviceHandle);
            return CreateServiceInfo(name, name, status, "Unknown", null);
        }
        finally
        {
            _ = CloseServiceHandle(serviceHandle);
        }
    }

    private static ManagedServiceInfo CreateNotInstalledServiceInfo(string name) =>
        new(
            name,
            name,
            "Not installed",
            "Unknown",
            Required.Contains(name),
            ManagedConflicts.Contains(name));

    private static string? TryReadServiceStatus(IntPtr serviceHandle) =>
        QueryServiceStatusEx(
            serviceHandle,
            ScStatusProcessInfo,
            out ServiceStatusProcess statusProcess,
            ServiceStatusProcessSize,
            out _)
            ? FormatServiceState(statusProcess.CurrentState)
            : null;

    private static (string? DisplayName, string? StartMode, string? PathName) TryReadServiceConfig(
        IntPtr serviceHandle,
        ref IntPtr configBuffer,
        ref int configBufferSize)
    {
        bool ok = QueryServiceConfig(
            serviceHandle,
            configBuffer,
            checked((uint)configBufferSize),
            out uint bytesNeeded);
        if (!ok &&
            Marshal.GetLastWin32Error() == ErrorInsufficientBuffer &&
            bytesNeeded > configBufferSize &&
            bytesNeeded <= MaxConfigBufferSize)
        {
            Marshal.FreeHGlobal(configBuffer);
            configBuffer = IntPtr.Zero;
            configBuffer = Marshal.AllocHGlobal((int)bytesNeeded);
            configBufferSize = (int)bytesNeeded;
            ok = QueryServiceConfig(
                serviceHandle,
                configBuffer,
                checked((uint)configBufferSize),
                out _);
        }

        if (!ok)
        {
            return (null, null, null);
        }

        QueryServiceConfigData config = Marshal.PtrToStructure<QueryServiceConfigData>(configBuffer);
        return (
            Marshal.PtrToStringUni(config.DisplayName),
            FormatStartMode(config.StartType),
            Marshal.PtrToStringUni(config.BinaryPathName));
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ServiceStatusProcess
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
        public uint ProcessId;
        public uint ServiceFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct QueryServiceConfigData
    {
        public uint ServiceType;
        public uint StartType;
        public uint ErrorControl;
        public IntPtr BinaryPathName;
        public IntPtr LoadOrderGroup;
        public uint TagId;
        public IntPtr Dependencies;
        public IntPtr ServiceStartName;
        public IntPtr DisplayName;
    }

    [DllImport("advapi32.dll", EntryPoint = "OpenSCManagerW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManager(
        string? machineName,
        string? databaseName,
        uint desiredAccess);

    [DllImport("advapi32.dll", EntryPoint = "OpenServiceW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenService(
        IntPtr serviceControlManager,
        string serviceName,
        uint desiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr handle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatusEx(
        IntPtr service,
        int infoLevel,
        out ServiceStatusProcess buffer,
        uint bufferSize,
        out uint bytesNeeded);

    [DllImport("advapi32.dll", EntryPoint = "QueryServiceConfigW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceConfig(
        IntPtr service,
        IntPtr serviceConfig,
        uint bufferSize,
        out uint bytesNeeded);
}
