using PredatorLite.Core.Models;

namespace PredatorLite.Tests;

public sealed class DeviceCapabilitiesTests
{
    [Theory]
    [InlineData(HardwareWriteBlockReason.None, true, false, true)]
    [InlineData(HardwareWriteBlockReason.None, false, true, true)]
    [InlineData(HardwareWriteBlockReason.None, true, true, true)]
    [InlineData(HardwareWriteBlockReason.None, false, false, false)]
    [InlineData(HardwareWriteBlockReason.ControlBackendUnavailable, true, false, false)]
    [InlineData(HardwareWriteBlockReason.UnsupportedTargetProfile, true, true, false)]
    public void CanWriteHardwareRequiresNoBlockReasonAndAPlatformTransport(
        HardwareWriteBlockReason blockReason,
        bool service,
        bool wmi,
        bool expected)
    {
        DeviceCapabilities capabilities = new()
        {
            Device = new DeviceIdentity("Lenovo", "Unknown Predator", "V1.00", "Windows 11"),
            TargetProfileId = null,
            IsValidatedTarget = false,
            WriteBlockReason = blockReason,
            AcerServiceAvailable = service,
            AcerWmiAvailable = wmi
        };

        Assert.Equal(expected, capabilities.CanWriteHardware);
    }

    [Fact]
    public void UnvalidatedTargetWithBackendCanWrite()
    {
        DeviceCapabilities capabilities = new()
        {
            Device = new DeviceIdentity("Lenovo", "Unknown Predator", "V1.00", "Windows 11"),
            TargetProfileId = null,
            IsValidatedTarget = false,
            WriteBlockReason = HardwareWriteBlockReason.None,
            AcerServiceAvailable = true
        };

        Assert.True(capabilities.CanWriteHardware);
    }

    [Fact]
    public void GpuMuxEnumContainsOnlyOfficialRoutingChoices()
    {
        Assert.Equal([GpuMuxMode.Discrete, GpuMuxMode.Hybrid], Enum.GetValues<GpuMuxMode>());
    }

    [Fact]
    public void AcerSystemMonitorDoesNotAuthorizeHardwareWrites()
    {
        DeviceCapabilities capabilities = new()
        {
            Device = new DeviceIdentity("Acer", "Predator PHN16-71", "V1.20", "Windows 11"),
            TargetProfileId = "test-profile",
            IsValidatedTarget = true,
            WriteBlockReason = HardwareWriteBlockReason.ControlBackendUnavailable,
            AcerSystemMonitorAvailable = true
        };

        Assert.False(capabilities.CanWriteHardware);
    }

    [Theory]
    [InlineData(HardwareWriteBlockReason.None, true, false, true)]
    [InlineData(HardwareWriteBlockReason.None, false, true, true)]
    [InlineData(HardwareWriteBlockReason.None, true, true, true)]
    [InlineData(HardwareWriteBlockReason.ControlBackendUnavailable, true, true, false)]
    public void CareCenterOrBatteryWmiAuthorizesHardwareWritesWhenUnblocked(
        HardwareWriteBlockReason blockReason,
        bool careCenter,
        bool batteryWmi,
        bool expected)
    {
        DeviceCapabilities capabilities = new()
        {
            Device = new DeviceIdentity("Acer", "Predator PH16-73", "V1.53", "Windows 11"),
            TargetProfileId = "acer-generic-unverified",
            IsValidatedTarget = false,
            WriteBlockReason = blockReason,
            AcerCareCenterAvailable = careCenter,
            BatteryWmiAvailable = batteryWmi
        };

        Assert.Equal(expected, capabilities.CanWriteHardware);
    }

    [Fact]
    public void AdditiveCapabilityFlagsDefaultToFalse()
    {
        DeviceCapabilities capabilities = new()
        {
            Device = new DeviceIdentity("Acer", "Predator PH16-73", "V1.53", "Windows 11"),
            WriteBlockReason = HardwareWriteBlockReason.ControlBackendUnavailable
        };

        Assert.False(capabilities.AcerCareCenterAvailable);
        Assert.False(capabilities.BatteryWmiAvailable);
        Assert.False(capabilities.OperatingModeAvailable);
        Assert.False(capabilities.LogoLightingAvailable);
    }

    [Fact]
    public void ManagedServiceInfoSupportsOptionalVersionMetadata()
    {
        ManagedServiceInfo legacy = new(
            "AcerServiceSvc",
            "Acer Service Component Service",
            "Running",
            "Auto",
            IsRequired: true,
            IsManagedConflict: false);
        ManagedServiceInfo detailed = new(
            "AASSvc",
            "Acer Agent Service",
            "Running",
            "Auto",
            IsRequired: true,
            IsManagedConflict: false,
            FileVersion: "1.2.2108.1",
            PathName: "\"C:\\Program Files\\Acer\\AASSvc\\AcerCentralService.exe\"");

        Assert.Null(legacy.FileVersion);
        Assert.Null(legacy.PathName);
        Assert.Equal("1.2.2108.1", detailed.FileVersion);
        Assert.Equal("\"C:\\Program Files\\Acer\\AASSvc\\AcerCentralService.exe\"", detailed.PathName);
    }

    [Fact]
    public void EmptyControlInterfaceDiagnosticsContainsMetadataOnlyDefaults()
    {
        ControlInterfaceDiagnostics diagnostics = ControlInterfaceDiagnostics.CreateEmpty();

        Assert.Equal(1, diagnostics.SchemaVersion);
        Assert.False(diagnostics.XSenseAesKey.Exists);
        Assert.False(diagnostics.AgentServiceAes.Exists);
        Assert.Equal(AgentServiceAesMetadata.DefaultRegistryPath, diagnostics.AgentServiceAes.Path);
        Assert.False(diagnostics.AcerServiceProbe.Port46933Listening);
        Assert.Equal("Unknown", diagnostics.AcerServiceProbe.AuthMode);
        Assert.Empty(diagnostics.WmiProbes);
        Assert.Empty(diagnostics.DiscoveredWmiClasses);
        Assert.Empty(diagnostics.VendorServices);
        Assert.Empty(diagnostics.VendorProcesses);
        Assert.Empty(diagnostics.LoopbackEndpoints);
        Assert.Empty(diagnostics.NamedPipes);
        Assert.Empty(diagnostics.Errors);
    }
}
