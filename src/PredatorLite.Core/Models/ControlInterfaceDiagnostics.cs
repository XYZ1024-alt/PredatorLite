namespace PredatorLite.Core.Models;

public sealed record ControlInterfaceDiagnostics(
    DateTimeOffset CapturedUtc,
    RegistryValueMetadata XSenseAesKey,
    AgentServiceAesMetadata AgentServiceAes,
    AcerServiceProbeDiagnostics AcerServiceProbe,
    IReadOnlyList<WmiClassProbeResult> WmiProbes,
    IReadOnlyList<string> DiscoveredWmiClasses,
    IReadOnlyList<VendorServiceDiagnostics> VendorServices,
    IReadOnlyList<VendorProcessDiagnostics> VendorProcesses,
    IReadOnlyList<LoopbackEndpointDiagnostics> LoopbackEndpoints,
    IReadOnlyList<string> NamedPipes,
    IReadOnlyList<string> Errors,
    int SchemaVersion = 1)
{
    public static ControlInterfaceDiagnostics CreateEmpty() => new(
        CapturedUtc: DateTimeOffset.UtcNow,
        XSenseAesKey: RegistryValueMetadata.Absent,
        AgentServiceAes: AgentServiceAesMetadata.Absent,
        AcerServiceProbe: AcerServiceProbeDiagnostics.Empty,
        WmiProbes: [],
        DiscoveredWmiClasses: [],
        VendorServices: [],
        VendorProcesses: [],
        LoopbackEndpoints: [],
        NamedPipes: [],
        Errors: []);
}

public sealed record RegistryValueMetadata(
    bool Exists,
    string? Kind,
    int? CharacterLength)
{
    public static RegistryValueMetadata Absent { get; } = new(false, null, null);
}

public sealed record AgentServiceAesMetadata(
    string Path,
    bool Exists,
    string? RegistryView,
    int? SupportAes,
    bool AesKeyExists,
    int? AesKeyLength)
{
    public const string DefaultRegistryPath = @"SOFTWARE\OEM\AcerAgentService";

    public static AgentServiceAesMetadata Absent { get; } = new(
        DefaultRegistryPath,
        Exists: false,
        RegistryView: null,
        SupportAes: null,
        AesKeyExists: false,
        AesKeyLength: null);
}

public sealed record AcerServiceProbeDiagnostics(
    bool Port46933Listening,
    string AuthMode,
    bool UsingAes,
    string? Version,
    string? LastRejectionRaw,
    bool OperatingModeSupported,
    IReadOnlyList<OperatingMode> SupportedOperatingModes,
    IReadOnlyList<string> SupportedFans,
    int? GpuModeCapabilityMask,
    int? KeyboardLedType,
    bool? LogoDeviceSupported,
    int? ConnectedDeviceCount)
{
    public static AcerServiceProbeDiagnostics Empty { get; } = new(
        Port46933Listening: false,
        AuthMode: "Unknown",
        UsingAes: false,
        Version: null,
        LastRejectionRaw: null,
        OperatingModeSupported: false,
        SupportedOperatingModes: [],
        SupportedFans: [],
        GpuModeCapabilityMask: null,
        KeyboardLedType: null,
        LogoDeviceSupported: null,
        ConnectedDeviceCount: null);
}

public sealed record WmiClassProbeResult(
    string ClassName,
    bool Available,
    string? ErrorCode,
    string? Detail);

public sealed record VendorServiceDiagnostics(
    string Name,
    string DisplayName,
    string Status,
    string StartMode,
    int? ProcessId,
    string? ExecutableName,
    string? ProductName,
    string? ProductVersion,
    string? FileVersion,
    string? CompanyName);

public sealed record VendorProcessDiagnostics(
    int ProcessId,
    string Name,
    string? ExecutableName,
    string? ProductName,
    string? ProductVersion,
    string? FileVersion,
    string? CompanyName,
    IReadOnlyList<string> ServiceNames);

public sealed record LoopbackEndpointDiagnostics(
    string Protocol,
    string LocalAddress,
    int LocalPort,
    string? RemoteAddress,
    int? RemotePort,
    string? State,
    int ProcessId,
    string? ProcessName,
    IReadOnlyList<string> ServiceNames);
