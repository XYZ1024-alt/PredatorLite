using PredatorLite.Core.Models;
using PredatorLite.Platform.Windows;

namespace PredatorLite.Tests;

public sealed class HardwareWritePolicyTests
{
    [Theory]
    [InlineData(true, false, HardwareWriteBlockReason.None)]
    [InlineData(false, true, HardwareWriteBlockReason.None)]
    [InlineData(true, true, HardwareWriteBlockReason.None)]
    [InlineData(false, false, HardwareWriteBlockReason.ControlBackendUnavailable)]
    public void BackendAvailabilityDeterminesWriteBoundary(
        bool serviceAvailable,
        bool wmiAvailable,
        HardwareWriteBlockReason expected)
    {
        HardwareWriteBlockReason actual = PredatorPlatform.GetWriteBlockReason(
            serviceAvailable,
            wmiAvailable);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("Lenovo", "Unknown Predator", "V1.00", true, true, HardwareWriteBlockReason.None)]
    [InlineData("Acer", "Predator PHN16-72", "V1.20", false, true, HardwareWriteBlockReason.None)]
    [InlineData("Acer", "Predator PHN16-71", "V1.21", true, false, HardwareWriteBlockReason.None)]
    public void UnmatchedIdentityNeverBlocksAnAvailableBackend(
        string manufacturer,
        string model,
        string bios,
        bool serviceAvailable,
        bool wmiAvailable,
        HardwareWriteBlockReason expected)
    {
        _ = new DeviceIdentity(manufacturer, model, bios, "10.0.26100");

        HardwareWriteBlockReason actual = PredatorPlatform.GetWriteBlockReason(
            serviceAvailable,
            wmiAvailable);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(false, false, true, false, HardwareWriteBlockReason.None)]
    [InlineData(false, false, false, true, HardwareWriteBlockReason.None)]
    [InlineData(false, false, true, true, HardwareWriteBlockReason.None)]
    [InlineData(false, false, false, false, HardwareWriteBlockReason.ControlBackendUnavailable)]
    public void CareCenterOrBatteryWmiAvailabilityUnblocksWrites(
        bool serviceAvailable,
        bool wmiAvailable,
        bool careCenterAvailable,
        bool batteryWmiAvailable,
        HardwareWriteBlockReason expected)
    {
        HardwareWriteBlockReason actual = PredatorPlatform.GetWriteBlockReason(
            serviceAvailable,
            wmiAvailable,
            careCenterAvailable,
            batteryWmiAvailable);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void BatteryHealthTransportDoesNotDependOnGamingWmiAvailability()
    {
        HardwareControlProfile batteryPolicy = Assert.Single(
            HardwareTargetProfileCatalog.GenericProfile.ControlProfiles,
            profile => profile.Control == HardwareControlCapabilities.BatteryHealth);

        DeviceCapabilities gamingWmiOnly = new()
        {
            Device = new DeviceIdentity("Acer", "Predator PH16-73", "V1.53", "Windows 11"),
            WriteBlockReason = HardwareWriteBlockReason.None,
            AcerWmiAvailable = true,
            BatteryWmiAvailable = false,
            AcerCareCenterAvailable = false
        };
        DeviceCapabilities batteryWmiOnly = gamingWmiOnly with
        {
            AcerWmiAvailable = false,
            BatteryWmiAvailable = true
        };
        DeviceCapabilities careCenterOnly = gamingWmiOnly with
        {
            AcerWmiAvailable = false,
            AcerCareCenterAvailable = true
        };

        Assert.False(PredatorPlatform.IsTransportAvailable(gamingWmiOnly, batteryPolicy));
        Assert.True(PredatorPlatform.IsTransportAvailable(batteryWmiOnly, batteryPolicy));
        Assert.True(PredatorPlatform.IsTransportAvailable(careCenterOnly, batteryPolicy));
    }
}
