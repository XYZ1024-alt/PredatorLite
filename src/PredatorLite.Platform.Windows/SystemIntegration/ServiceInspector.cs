using System.Diagnostics;
using System.Management;
using PredatorLite.Core.Models;

namespace PredatorLite.Platform.Windows.SystemIntegration;

internal static class ServiceInspector
{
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
        List<ManagedServiceInfo> services = [];
        string[] allNames = RequiredServiceOrder
            .Concat(ManagedConflictOrder)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        try
        {
            using ManagementObjectSearcher searcher = new(
                "SELECT Name, DisplayName, State, StartMode, PathName FROM Win32_Service");
            WmiOperationOptions.Configure(searcher);
            using ManagementObjectCollection collection = searcher.Get();
            Dictionary<string, ServiceQuerySnapshot> byName = new(StringComparer.OrdinalIgnoreCase);
            foreach (ManagementObject service in collection.Cast<ManagementObject>())
            {
                using (service)
                {
                    string? serviceName = service["Name"]?.ToString();
                    if (string.IsNullOrWhiteSpace(serviceName))
                    {
                        continue;
                    }

                    byName[serviceName] = new ServiceQuerySnapshot(
                        service["DisplayName"]?.ToString(),
                        service["State"]?.ToString(),
                        service["StartMode"]?.ToString(),
                        service["PathName"]?.ToString());
                }
            }

            foreach (string name in allNames)
            {
                if (byName.TryGetValue(name, out ServiceQuerySnapshot? snapshot))
                {
                    services.Add(CreateServiceInfo(
                        name,
                        snapshot.DisplayName,
                        snapshot.Status,
                        snapshot.StartMode,
                        snapshot.PathName));
                }
                else
                {
                    services.Add(new ManagedServiceInfo(
                        name,
                        name,
                        "Not installed",
                        "Unknown",
                        Required.Contains(name),
                        ManagedConflicts.Contains(name)));
                }
            }
        }
        catch
        {
            return [];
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

    private sealed record ServiceQuerySnapshot(
        string? DisplayName,
        string? Status,
        string? StartMode,
        string? PathName);
}
