using PredatorLite.Core.Models;
using PredatorLite.Platform.Windows;
using PredatorLite.Platform.Windows.SystemIntegration;

namespace PredatorLite.Tests;

public sealed class SystemIdentityReaderTests
{
    [Fact]
    public void BuildIdentityTrimsValuesAndPreservesReferenceProfileMatch()
    {
        DeviceIdentity identity = SystemIdentityReader.BuildIdentity(
            "  Acer Incorporated  ",
            "  Predator PHN16-71  ",
            "  V1.20  ",
            "Microsoft Windows NT 10.0.26100.0");

        Assert.Equal("Acer Incorporated", identity.Manufacturer);
        Assert.Equal("Predator PHN16-71", identity.Model);
        Assert.Equal("V1.20", identity.BiosVersion);
        Assert.True(HardwareTargetProfileCatalog.TryResolve(identity, out HardwareTargetProfile? profile));
        Assert.Equal(HardwareTargetProfileCatalog.Phn1671V120ProfileId, profile?.Id);
    }

    [Fact]
    public void BuildIdentityFallsBackToUnknownWhenFieldsAreNull()
    {
        DeviceIdentity identity = SystemIdentityReader.BuildIdentity(
            null,
            null,
            null,
            "OS");

        Assert.Equal("Unknown", identity.Manufacturer);
        Assert.Equal("Unknown", identity.Model);
        Assert.Equal("Unknown", identity.BiosVersion);
        Assert.Equal("OS", identity.WindowsVersion);
    }

    [Fact]
    public void ReadExecutesComputerSystemAndBiosQueriesInParallel()
    {
        using Barrier barrier = new(2);
        bool computerSystemReachedBarrier = false;
        bool biosReachedBarrier = false;

        DeviceIdentity identity = SystemIdentityReader.Read(
            readComputerSystem: () =>
            {
                computerSystemReachedBarrier = barrier.SignalAndWait(TimeSpan.FromSeconds(2));
                return (" Acer ", " Predator PHN16-71 ");
            },
            readBiosVersion: () =>
            {
                biosReachedBarrier = barrier.SignalAndWait(TimeSpan.FromSeconds(2));
                return " V1.20 ";
            },
            osVersion: "Windows 11");

        Assert.True(computerSystemReachedBarrier);
        Assert.True(biosReachedBarrier);
        Assert.Equal("Acer", identity.Manufacturer);
        Assert.Equal("Predator PHN16-71", identity.Model);
        Assert.Equal("V1.20", identity.BiosVersion);
    }

    [Fact]
    public void ReadFallsBackToUnknownWhenDelegatesThrow()
    {
        DeviceIdentity identity = SystemIdentityReader.Read(
            readComputerSystem: static () => throw new InvalidOperationException("WMI computer system failed"),
            readBiosVersion: static () => throw new InvalidOperationException("WMI BIOS failed"),
            osVersion: "Windows 11");

        Assert.Equal("Unknown", identity.Manufacturer);
        Assert.Equal("Unknown", identity.Model);
        Assert.Equal("Unknown", identity.BiosVersion);
    }

    [Fact]
    public void LiveReadReturnsTrimmedWindowsIdentity()
    {
        DeviceIdentity identity = SystemIdentityReader.Read();

        Assert.False(string.IsNullOrWhiteSpace(identity.Manufacturer));
        Assert.False(string.IsNullOrWhiteSpace(identity.Model));
        Assert.False(string.IsNullOrWhiteSpace(identity.BiosVersion));
        Assert.Equal(identity.Manufacturer.Trim(), identity.Manufacturer);
        Assert.Equal(identity.Model.Trim(), identity.Model);
        Assert.Equal(identity.BiosVersion.Trim(), identity.BiosVersion);
        Assert.Equal(Environment.OSVersion.VersionString, identity.WindowsVersion);
    }
}
