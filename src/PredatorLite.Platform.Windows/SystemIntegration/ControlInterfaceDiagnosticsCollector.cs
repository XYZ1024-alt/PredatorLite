using System.Diagnostics;
using System.Globalization;
using System.Management;
using Microsoft.Win32;
using PredatorLite.Core.Models;

namespace PredatorLite.Platform.Windows.SystemIntegration;

internal static class ControlInterfaceDiagnosticsCollector
{
    private const string PipePrefix = @"\\.\pipe\";

    private static readonly string[] VendorMarkers =
    [
        "Acer",
        "Predator",
        "Nitro",
        "Sense",
        "XSense",
        "AAS",
        "ASM"
    ];

    private static readonly HashSet<int> KnownControlPorts =
    [
        46933,
        46753,
        5141,
        4343,
        15152,
        6742
    ];

    public static ControlInterfaceDiagnostics Read(
        AcerServiceProbeDiagnostics? acerServiceProbe = null,
        IReadOnlyList<WmiClassProbeResult>? wmiProbes = null,
        IReadOnlyList<string>? discoveredWmiClasses = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        List<string> errors = [];
        RegistryValueMetadata xSenseAesKey = ReadXSenseAesKeyMetadata(errors);
        AgentServiceAesMetadata agentServiceAes = ReadAgentServiceAesMetadata(errors);
        List<ServiceSnapshot> allServices = ReadServices(errors, cancellationToken);
        Dictionary<int, ProcessSnapshot> allProcesses = ReadProcesses(errors, cancellationToken);
        List<EndpointSnapshot> allEndpoints = ReadEndpoints(errors, cancellationToken);
        IReadOnlyList<string> namedPipes = ReadNamedPipes(errors, cancellationToken);

        ServiceSnapshot[] vendorServices = allServices.Where(IsVendorService).ToArray();
        HashSet<int> relevantProcessIds = vendorServices
            .Select(service => service.ProcessId)
            .Where(processId => processId > 0)
            .ToHashSet();
        foreach (ProcessSnapshot process in allProcesses.Values.Where(IsVendorProcess))
        {
            relevantProcessIds.Add(process.ProcessId);
        }

        foreach (EndpointSnapshot endpoint in allEndpoints.Where(endpoint =>
                     IsKnownControlEndpoint(
                         endpoint.ProcessId,
                         endpoint.LocalPort,
                         endpoint.RemotePort)))
        {
            relevantProcessIds.Add(endpoint.ProcessId);
        }

        Dictionary<int, IReadOnlyList<string>> serviceNamesByProcess = vendorServices
            .Where(service => service.ProcessId > 0)
            .GroupBy(service => service.ProcessId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<string>)group
                    .Select(service => service.Name)
                    .Order(StringComparer.OrdinalIgnoreCase)
                    .ToArray());

        VendorProcessDiagnostics[] processes = relevantProcessIds
            .Select(processId => allProcesses.TryGetValue(processId, out ProcessSnapshot? process)
                ? ToProcessDiagnostics(
                    process,
                    serviceNamesByProcess.GetValueOrDefault(processId, []))
                : new VendorProcessDiagnostics(
                    processId,
                    "Unknown",
                    null,
                    null,
                    null,
                    null,
                    null,
                    serviceNamesByProcess.GetValueOrDefault(processId, [])))
            .OrderBy(process => process.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(process => process.ProcessId)
            .ToArray();

        VendorServiceDiagnostics[] services = vendorServices
            .Select(service => ToServiceDiagnostics(
                service,
                service.ProcessId > 0 && allProcesses.TryGetValue(service.ProcessId, out ProcessSnapshot? process)
                    ? process
                    : ReadFileSnapshot(service.ExecutablePath)))
            .OrderBy(service => service.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        LoopbackEndpointDiagnostics[] endpoints = allEndpoints
            .Where(endpoint =>
                relevantProcessIds.Contains(endpoint.ProcessId) &&
                IsDiagnosticEndpoint(endpoint.LocalAddress, endpoint.RemoteAddress))
            .Select(endpoint => new LoopbackEndpointDiagnostics(
                endpoint.Protocol,
                endpoint.LocalAddress,
                endpoint.LocalPort,
                IsLoopback(endpoint.RemoteAddress) ? endpoint.RemoteAddress : null,
                IsLoopback(endpoint.RemoteAddress) ? endpoint.RemotePort : null,
                endpoint.State,
                endpoint.ProcessId,
                allProcesses.GetValueOrDefault(endpoint.ProcessId)?.Name,
                serviceNamesByProcess.GetValueOrDefault(endpoint.ProcessId, [])))
            .OrderBy(endpoint => endpoint.Protocol, StringComparer.Ordinal)
            .ThenBy(endpoint => endpoint.LocalPort)
            .ThenBy(endpoint => endpoint.ProcessId)
            .ToArray();

        return new ControlInterfaceDiagnostics(
            CapturedUtc: DateTimeOffset.UtcNow,
            XSenseAesKey: xSenseAesKey,
            AgentServiceAes: agentServiceAes,
            AcerServiceProbe: acerServiceProbe ?? AcerServiceProbeDiagnostics.Empty,
            WmiProbes: wmiProbes is null ? [] : wmiProbes.ToArray(),
            DiscoveredWmiClasses: discoveredWmiClasses is null ? [] : discoveredWmiClasses.ToArray(),
            VendorServices: services,
            VendorProcesses: processes,
            LoopbackEndpoints: endpoints,
            NamedPipes: namedPipes,
            Errors: errors,
            SchemaVersion: 1);
    }

    internal static bool ContainsVendorMarker(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        VendorMarkers.Any(marker => value.Contains(marker, StringComparison.OrdinalIgnoreCase));

    internal static bool IsKnownControlEndpoint(int processId, int localPort, int? remotePort) =>
        processId > 0 &&
        (KnownControlPorts.Contains(localPort) ||
            (remotePort is int port && KnownControlPorts.Contains(port)));

    internal static bool IsDiagnosticEndpoint(string? localAddress, string? remoteAddress) =>
        IsLoopback(localAddress) ||
        IsWildcard(localAddress) ||
        IsLoopback(remoteAddress);

    internal static bool IsLoopback(string? address) =>
        address is "127.0.0.1" or "::1" ||
        address?.StartsWith("127.", StringComparison.Ordinal) == true;

    internal static bool IsWildcard(string? address) =>
        address is "0.0.0.0" or "::";

    internal static string? ExtractExecutablePath(string? commandLine) =>
        ServiceInspector.ExtractExecutablePath(commandLine);

    internal static IReadOnlyList<string> FilterVendorNamedPipes(IEnumerable<string> rawPipeEntries)
    {
        ArgumentNullException.ThrowIfNull(rawPipeEntries);
        HashSet<string> matched = new(StringComparer.OrdinalIgnoreCase);
        foreach (string entry in rawPipeEntries)
        {
            if (string.IsNullOrWhiteSpace(entry))
            {
                continue;
            }

            string name = entry.StartsWith(PipePrefix, StringComparison.OrdinalIgnoreCase)
                ? entry[PipePrefix.Length..]
                : entry;
            name = name.Trim();
            if (name.Length > 0 && ContainsVendorMarker(name))
            {
                matched.Add(name);
            }
        }

        return matched.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static int? ParseSupportAesValue(object? rawValue) => rawValue switch
    {
        int intValue => intValue,
        uint uintValue when uintValue <= int.MaxValue => (int)uintValue,
        long longValue when longValue is >= int.MinValue and <= int.MaxValue => (int)longValue,
        string text when int.TryParse(
            text.Trim(),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out int parsed) => parsed,
        _ => null
    };

    internal static AgentServiceAesMetadata CreateAgentServiceAesMetadata(
        string registryView,
        object? supportAesRaw,
        bool aesKeyExists,
        object? aesKeyRaw) =>
        new(
            AgentServiceAesMetadata.DefaultRegistryPath,
            Exists: true,
            RegistryView: registryView,
            SupportAes: ParseSupportAesValue(supportAesRaw),
            AesKeyExists: aesKeyExists,
            AesKeyLength: aesKeyExists ? MeasureSecretValueLength(aesKeyRaw) : null);

    internal static string? ToTcpState(object? value)
    {
        int state = ReadInt32(value);
        return state switch
        {
            1 => "Closed",
            2 => "Listen",
            3 => "SynSent",
            4 => "SynReceived",
            5 => "Established",
            6 => "FinWait1",
            7 => "FinWait2",
            8 => "CloseWait",
            9 => "Closing",
            10 => "LastAck",
            11 => "TimeWait",
            12 => "DeleteTcb",
            100 => "Bound",
            _ => state.ToString(CultureInfo.InvariantCulture)
        };
    }

    private static RegistryValueMetadata ReadXSenseAesKeyMetadata(List<string> errors)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Acer\XSense");
            if (key is null)
            {
                return RegistryValueMetadata.Absent;
            }

            string? valueName = key.GetValueNames()
                .FirstOrDefault(name => string.Equals(name, "AESkey", StringComparison.OrdinalIgnoreCase));
            if (valueName is null)
            {
                return RegistryValueMetadata.Absent;
            }

            RegistryValueKind kind = key.GetValueKind(valueName);
            int? characterLength = MeasureSecretValueLength(key.GetValue(valueName));
            return new RegistryValueMetadata(true, kind.ToString(), characterLength);
        }
        catch
        {
            errors.Add("XSenseAesKey");
            return RegistryValueMetadata.Absent;
        }
    }

    private static AgentServiceAesMetadata ReadAgentServiceAesMetadata(List<string> errors)
    {
        try
        {
            AgentServiceAesMetadata? metadata64 = TryReadAgentServiceAesMetadata(RegistryView.Registry64);
            if (metadata64 is not null &&
                (metadata64.SupportAes.HasValue || metadata64.AesKeyExists))
            {
                return metadata64;
            }

            AgentServiceAesMetadata? metadata32 = TryReadAgentServiceAesMetadata(RegistryView.Registry32);
            if (metadata32 is not null &&
                (metadata32.SupportAes.HasValue || metadata32.AesKeyExists))
            {
                return metadata32;
            }

            return metadata64 ?? metadata32 ?? AgentServiceAesMetadata.Absent;
        }
        catch
        {
            errors.Add("AgentServiceAes");
            return AgentServiceAesMetadata.Absent;
        }
    }

    private static AgentServiceAesMetadata? TryReadAgentServiceAesMetadata(RegistryView view)
    {
        using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
        using RegistryKey? subKey = baseKey.OpenSubKey(AgentServiceAesMetadata.DefaultRegistryPath);
        if (subKey is null)
        {
            return null;
        }

        string[] valueNames = subKey.GetValueNames();
        string? supportAesName = valueNames
            .FirstOrDefault(name => string.Equals(name, "SupportAES", StringComparison.OrdinalIgnoreCase));
        string? aesKeyName = valueNames
            .FirstOrDefault(name => string.Equals(name, "AESkey", StringComparison.OrdinalIgnoreCase));

        object? supportAesRaw = supportAesName is not null ? subKey.GetValue(supportAesName) : null;
        bool aesKeyExists = aesKeyName is not null;
        object? aesKeyRaw = aesKeyExists ? subKey.GetValue(aesKeyName!) : null;
        return CreateAgentServiceAesMetadata(view.ToString(), supportAesRaw, aesKeyExists, aesKeyRaw);
    }

    private static int? MeasureSecretValueLength(object? rawValue) => rawValue switch
    {
        string text => text.Length,
        byte[] bytes => bytes.Length,
        _ => null
    };

    private static List<ServiceSnapshot> ReadServices(
        List<string> errors,
        CancellationToken cancellationToken)
    {
        List<ServiceSnapshot> services = [];
        try
        {
            using ManagementObjectSearcher searcher = new(
                "SELECT Name, DisplayName, State, StartMode, ProcessId, PathName FROM Win32_Service");
            WmiOperationOptions.Configure(searcher);
            using ManagementObjectCollection collection = searcher.Get();
            foreach (ManagementObject service in collection.Cast<ManagementObject>())
            {
                using (service)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string name = service["Name"]?.ToString() ?? "Unknown";
                    string displayName = service["DisplayName"]?.ToString() ?? name;
                    string? executablePath = ExtractExecutablePath(service["PathName"]?.ToString());
                    services.Add(new ServiceSnapshot(
                        name,
                        displayName,
                        service["State"]?.ToString() ?? "Unknown",
                        service["StartMode"]?.ToString() ?? "Unknown",
                        ReadInt32(service["ProcessId"]),
                        executablePath));
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            errors.Add("Services");
        }

        return services;
    }

    private static Dictionary<int, ProcessSnapshot> ReadProcesses(
        List<string> errors,
        CancellationToken cancellationToken)
    {
        Dictionary<int, ProcessSnapshot> processes = [];
        Process[] systemProcesses;
        try
        {
            systemProcesses = Process.GetProcesses();
        }
        catch
        {
            errors.Add("Processes");
            return processes;
        }

        foreach (Process process in systemProcesses)
        {
            using (process)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    int processId = process.Id;
                    string processName = process.ProcessName;
                    string? executablePath = null;
                    try
                    {
                        executablePath = process.MainModule?.FileName;
                    }
                    catch
                    {
                    }

                    ProcessSnapshot file = ReadFileSnapshot(executablePath);
                    processes[processId] = file with
                    {
                        ProcessId = processId,
                        Name = processName
                    };
                }
                catch
                {
                }
            }
        }

        return processes;
    }

    private static List<EndpointSnapshot> ReadEndpoints(
        List<string> errors,
        CancellationToken cancellationToken)
    {
        List<EndpointSnapshot> endpoints = [];
        ReadTcpEndpoints(endpoints, errors, cancellationToken);
        ReadUdpEndpoints(endpoints, errors, cancellationToken);
        return endpoints;
    }

    private static void ReadTcpEndpoints(
        List<EndpointSnapshot> endpoints,
        List<string> errors,
        CancellationToken cancellationToken)
    {
        try
        {
            ManagementScope scope = new(@"\\.\root\StandardCimv2");
            using ManagementObjectSearcher searcher = new(
                scope,
                new ObjectQuery(
                    "SELECT LocalAddress, LocalPort, RemoteAddress, RemotePort, State, OwningProcess " +
                    "FROM MSFT_NetTCPConnection"));
            WmiOperationOptions.Configure(searcher);
            using ManagementObjectCollection collection = searcher.Get();
            foreach (ManagementObject endpoint in collection.Cast<ManagementObject>())
            {
                using (endpoint)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    endpoints.Add(new EndpointSnapshot(
                        "TCP",
                        endpoint["LocalAddress"]?.ToString() ?? string.Empty,
                        ReadInt32(endpoint["LocalPort"]),
                        endpoint["RemoteAddress"]?.ToString(),
                        ReadNullableInt32(endpoint["RemotePort"]),
                        ToTcpState(endpoint["State"]),
                        ReadInt32(endpoint["OwningProcess"])));
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            errors.Add("TcpEndpoints");
        }
    }

    private static void ReadUdpEndpoints(
        List<EndpointSnapshot> endpoints,
        List<string> errors,
        CancellationToken cancellationToken)
    {
        try
        {
            ManagementScope scope = new(@"\\.\root\StandardCimv2");
            using ManagementObjectSearcher searcher = new(
                scope,
                new ObjectQuery(
                    "SELECT LocalAddress, LocalPort, OwningProcess FROM MSFT_NetUDPEndpoint"));
            WmiOperationOptions.Configure(searcher);
            using ManagementObjectCollection collection = searcher.Get();
            foreach (ManagementObject endpoint in collection.Cast<ManagementObject>())
            {
                using (endpoint)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    endpoints.Add(new EndpointSnapshot(
                        "UDP",
                        endpoint["LocalAddress"]?.ToString() ?? string.Empty,
                        ReadInt32(endpoint["LocalPort"]),
                        null,
                        null,
                        null,
                        ReadInt32(endpoint["OwningProcess"])));
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            errors.Add("UdpEndpoints");
        }
    }

    private static IReadOnlyList<string> ReadNamedPipes(
        List<string> errors,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<string> entries = [];
            foreach (string entry in Directory.EnumerateFiles(PipePrefix))
            {
                cancellationToken.ThrowIfCancellationRequested();
                entries.Add(entry);
            }

            return FilterVendorNamedPipes(entries);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            errors.Add("NamedPipes");
            return [];
        }
    }

    private static ProcessSnapshot ReadFileSnapshot(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return new ProcessSnapshot();
        }

        try
        {
            string fullPath = Environment.ExpandEnvironmentVariables(executablePath);
            FileVersionInfo version = FileVersionInfo.GetVersionInfo(fullPath);
            return new ProcessSnapshot
            {
                ExecutableName = Path.GetFileName(fullPath),
                ProductName = Normalize(version.ProductName),
                ProductVersion = Normalize(version.ProductVersion),
                FileVersion = Normalize(version.FileVersion),
                CompanyName = Normalize(version.CompanyName)
            };
        }
        catch
        {
            return new ProcessSnapshot
            {
                ExecutableName = Path.GetFileName(executablePath)
            };
        }
    }

    private static VendorProcessDiagnostics ToProcessDiagnostics(
        ProcessSnapshot process,
        IReadOnlyList<string> serviceNames) =>
        new(
            process.ProcessId,
            process.Name,
            process.ExecutableName,
            process.ProductName,
            process.ProductVersion,
            process.FileVersion,
            process.CompanyName,
            serviceNames);

    private static VendorServiceDiagnostics ToServiceDiagnostics(
        ServiceSnapshot service,
        ProcessSnapshot process) =>
        new(
            service.Name,
            service.DisplayName,
            service.Status,
            service.StartMode,
            service.ProcessId > 0 ? service.ProcessId : null,
            process.ExecutableName,
            process.ProductName,
            process.ProductVersion,
            process.FileVersion,
            process.CompanyName);

    private static bool IsVendorService(ServiceSnapshot service) =>
        ContainsVendorMarker(service.Name) ||
        ContainsVendorMarker(service.DisplayName) ||
        ContainsVendorMarker(service.ExecutablePath);

    private static bool IsVendorProcess(ProcessSnapshot process) =>
        ContainsVendorMarker(process.Name) ||
        ContainsVendorMarker(process.ExecutableName) ||
        ContainsVendorMarker(process.ProductName) ||
        ContainsVendorMarker(process.CompanyName);

    private static int ReadInt32(object? value) =>
        value is null ? 0 : Convert.ToInt32(value, CultureInfo.InvariantCulture);

    private static int? ReadNullableInt32(object? value) =>
        value is null ? null : Convert.ToInt32(value, CultureInfo.InvariantCulture);

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private sealed record ServiceSnapshot(
        string Name,
        string DisplayName,
        string Status,
        string StartMode,
        int ProcessId,
        string? ExecutablePath);

    private sealed record ProcessSnapshot
    {
        public int ProcessId { get; init; }
        public string Name { get; init; } = "Unknown";
        public string? ExecutableName { get; init; }
        public string? ProductName { get; init; }
        public string? ProductVersion { get; init; }
        public string? FileVersion { get; init; }
        public string? CompanyName { get; init; }
    }

    private sealed record EndpointSnapshot(
        string Protocol,
        string LocalAddress,
        int LocalPort,
        string? RemoteAddress,
        int? RemotePort,
        string? State,
        int ProcessId);
}
