using System.Management;
using System.Runtime.InteropServices;
using System.Text.Json;
using PredatorLite.Core.Models;
using PredatorLite.Platform.Windows.Acer;
using PredatorLite.Platform.Windows.SystemIntegration;

namespace PredatorLite.Tests;

public sealed class ControlInterfaceDiagnosticsCollectorTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.12.34.56")]
    [InlineData("::1")]
    public void LoopbackAddressesAreRecognized(string address) =>
        Assert.True(ControlInterfaceDiagnosticsCollector.IsLoopback(address));

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    public void WildcardListenerAddressesAreRecognized(string address) =>
        Assert.True(ControlInterfaceDiagnosticsCollector.IsWildcard(address));

    [Theory]
    [InlineData("192.168.1.10")]
    [InlineData("8.8.8.8")]
    [InlineData("fe80::1")]
    [InlineData("")]
    public void NonLoopbackAddressesAreRejected(string address)
    {
        Assert.False(ControlInterfaceDiagnosticsCollector.IsLoopback(address));
        Assert.False(ControlInterfaceDiagnosticsCollector.IsWildcard(address));
    }

    [Theory]
    [InlineData("127.0.0.1", "0.0.0.0")]
    [InlineData("0.0.0.0", null)]
    [InlineData("192.168.1.10", "::1")]
    public void DiagnosticEndpointRequiresLoopbackOrWildcard(
        string localAddress,
        string? remoteAddress) =>
        Assert.True(ControlInterfaceDiagnosticsCollector.IsDiagnosticEndpoint(
            localAddress,
            remoteAddress));

    [Theory]
    [InlineData("192.168.1.10", "8.8.8.8")]
    [InlineData("10.0.0.4", "1.1.1.1")]
    public void ExternalEndpointsAreExcluded(string localAddress, string remoteAddress) =>
        Assert.False(ControlInterfaceDiagnosticsCollector.IsDiagnosticEndpoint(
            localAddress,
            remoteAddress));

    [Theory]
    [InlineData(42, 46933, null)]
    [InlineData(42, 60000, 46753)]
    [InlineData(42, 5141, 60000)]
    [InlineData(42, 4343, null)]
    [InlineData(42, 15152, null)]
    [InlineData(42, 60000, 6742)]
    public void OwnedKnownControlEndpointsAreIncluded(
        int processId,
        int localPort,
        int? remotePort) =>
        Assert.True(ControlInterfaceDiagnosticsCollector.IsKnownControlEndpoint(
            processId,
            localPort,
            remotePort));

    [Theory]
    [InlineData(0, 46933, null)]
    [InlineData(0, 4343, null)]
    [InlineData(0, 60000, 46753)]
    [InlineData(42, 60000, 60001)]
    public void UnownedOrUnrelatedControlEndpointsAreExcluded(
        int processId,
        int localPort,
        int? remotePort) =>
        Assert.False(ControlInterfaceDiagnosticsCollector.IsKnownControlEndpoint(
            processId,
            localPort,
            remotePort));

    [Theory]
    [InlineData(2, "Listen")]
    [InlineData(5, "Established")]
    [InlineData(11, "TimeWait")]
    [InlineData(100, "Bound")]
    public void TcpStatesUseReadableNames(int state, string expected) =>
        Assert.Equal(expected, ControlInterfaceDiagnosticsCollector.ToTcpState(state));

    [Theory]
    [InlineData("AcerServiceSvc", true)]
    [InlineData("PredatorService", true)]
    [InlineData("NitroSenseService", true)]
    [InlineData("SenseManager", true)]
    [InlineData("XSenseAgent", true)]
    [InlineData("AASSvc", true)]
    [InlineData("ASMSvc", true)]
    [InlineData("spooler", false)]
    [InlineData("svchost", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void VendorMarkersMatchExpectedServicesAndRejectUnrelatedNames(
        string? value,
        bool expected) =>
        Assert.Equal(expected, ControlInterfaceDiagnosticsCollector.ContainsVendorMarker(value));

    [Fact]
    public void FilterVendorNamedPipesNormalizesDeduplicatesAndSortsVendorPipes()
    {
        string[] rawPipes =
        [
            @"\\.\pipe\mojo.unrelated.1234",
            @"\\.\pipe\PredatorLite.FanGuard.abc",
            @"\\.\pipe\AcerAgentPipe",
            @"\\.\pipe\aceragentpipe",
            @"\\.\pipe\AASSvc_Command",
            @"\\.\pipe\ASMSvc_Telemetry",
            @"\\.\pipe\NitroSenseIPC",
            @"\\.\pipe\Windows.System.Pipe",
            string.Empty
        ];

        IReadOnlyList<string> filtered =
            ControlInterfaceDiagnosticsCollector.FilterVendorNamedPipes(rawPipes);

        Assert.Equal(
            [
                "AASSvc_Command",
                "AcerAgentPipe",
                "ASMSvc_Telemetry",
                "NitroSenseIPC",
                "PredatorLite.FanGuard.abc"
            ],
            filtered.ToArray());
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(1L, 1)]
    [InlineData("0", 0)]
    [InlineData(" 1 ", 1)]
    [InlineData("not-a-number", null)]
    [InlineData(null, null)]
    public void ParseSupportAesValueHandlesNumericAndStringRegistryValues(
        object? rawValue,
        int? expected) =>
        Assert.Equal(expected, ControlInterfaceDiagnosticsCollector.ParseSupportAesValue(rawValue));

    [Fact]
    public void CreateAgentServiceAesMetadataNeverExposesSecretKeyValue()
    {
        const string syntheticSecret = "SYNTHETIC_SECRET_KEY_16B";

        AgentServiceAesMetadata metadata = ControlInterfaceDiagnosticsCollector.CreateAgentServiceAesMetadata(
            registryView: "Registry64",
            supportAesRaw: 1,
            aesKeyExists: true,
            aesKeyRaw: syntheticSecret);

        Assert.Equal(AgentServiceAesMetadata.DefaultRegistryPath, metadata.Path);
        Assert.True(metadata.Exists);
        Assert.Equal("Registry64", metadata.RegistryView);
        Assert.Equal(1, metadata.SupportAes);
        Assert.True(metadata.AesKeyExists);
        Assert.Equal(syntheticSecret.Length, metadata.AesKeyLength);

        string json = JsonSerializer.Serialize(metadata);
        Assert.DoesNotContain(syntheticSecret, json, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        "\"C:\\Program Files\\Acer\\PredatorSense\\PredatorSense.exe\" --background",
        "C:\\Program Files\\Acer\\PredatorSense\\PredatorSense.exe")]
    [InlineData(
        "C:\\Program Files\\Acer\\PredatorSense\\PredatorSense.exe --background",
        "C:\\Program Files\\Acer\\PredatorSense\\PredatorSense.exe")]
    [InlineData(@"C:\Acer\AcerService.exe", @"C:\Acer\AcerService.exe")]
    public void ExecutablePathIsExtractedWithoutArguments(string commandLine, string expected) =>
        Assert.Equal(expected, ControlInterfaceDiagnosticsCollector.ExtractExecutablePath(commandLine));

    [Theory]
    [InlineData("")]
    [InlineData("not-an-executable --argument")]
    [InlineData("\"unterminated")]
    public void InvalidExecutablePathsAreRejected(string commandLine) =>
        Assert.Null(ControlInterfaceDiagnosticsCollector.ExtractExecutablePath(commandLine));

    [Fact]
    public void WmiProbeFailureCapturesManagementAccessDeniedAndHResult()
    {
        WmiClassProbeResult result = AcerWmiClient.CreateManagementProbeFailure(
            AcerProtocol.BatteryClass,
            ManagementStatus.AccessDenied,
            unchecked((int)0x80041003),
            "Access denied");

        Assert.Equal(AcerProtocol.BatteryClass, result.ClassName);
        Assert.False(result.Available);
        Assert.Equal("AccessDenied", result.ErrorCode);
        Assert.NotNull(result.Detail);
        Assert.Contains("0x80041003", result.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WmiProbeFailureMapsUnauthorizedAccessAndComAccessDenied()
    {
        WmiClassProbeResult unauthorized = AcerWmiClient.CreateProbeFailure(
            AcerProtocol.BatteryClass,
            new UnauthorizedAccessException("Denied"));
        Exception? comException = Marshal.GetExceptionForHR(unchecked((int)0x80041003));
        Assert.NotNull(comException);
        WmiClassProbeResult comDenied = AcerWmiClient.CreateProbeFailure(
            AcerProtocol.BatteryClass,
            comException);

        Assert.False(unauthorized.Available);
        Assert.Equal("AccessDenied", unauthorized.ErrorCode);
        Assert.False(comDenied.Available);
        Assert.Equal("AccessDenied", comDenied.ErrorCode);
        Assert.NotNull(comDenied.Detail);
        Assert.Contains("0x80041003", comDenied.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FilterRelevantWmiClassesKeepsAcerAndBatteryClassesAndDropsSystemClasses()
    {
        string?[] classes =
        [
            "__SystemClass",
            "__AcerInternal",
            "Win32_BIOS",
            "MSAcpi_ThermalZoneTemperature",
            "BatteryControl",
            "AcerGamingFunction",
            "acergamingfunction",
            "APGeAction",
            "PredatorSensorStatus",
            null
        ];

        IReadOnlyList<string> filtered = AcerWmiClient.FilterRelevantWmiClasses(classes);

        Assert.Equal(
            [
                "AcerGamingFunction",
                "APGeAction",
                "BatteryControl",
                "PredatorSensorStatus"
            ],
            filtered.ToArray());
    }
}
