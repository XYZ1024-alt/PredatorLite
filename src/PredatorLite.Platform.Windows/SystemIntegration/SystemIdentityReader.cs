using System.Management;
using PredatorLite.Core.Models;

namespace PredatorLite.Platform.Windows.SystemIntegration;

internal static class SystemIdentityReader
{
    public static DeviceIdentity Read() =>
        Read(ReadComputerSystem, ReadBiosVersion, Environment.OSVersion.VersionString);

    internal static DeviceIdentity Read(
        Func<(string? Manufacturer, string? Model)> readComputerSystem,
        Func<string?> readBiosVersion,
        string osVersion)
    {
        Task<(string? Manufacturer, string? Model)> computerSystemTask = Task.Run(() =>
        {
            try
            {
                return readComputerSystem();
            }
            catch
            {
                return (null, null);
            }
        });

        string? bios;
        try
        {
            bios = readBiosVersion();
        }
        catch
        {
            bios = null;
        }

        (string? manufacturer, string? model) = computerSystemTask.GetAwaiter().GetResult();
        return BuildIdentity(manufacturer, model, bios, osVersion);
    }

    internal static DeviceIdentity BuildIdentity(
        string? manufacturer,
        string? model,
        string? biosVersion,
        string osVersion) =>
        new(
            (manufacturer ?? "Unknown").Trim(),
            (model ?? "Unknown").Trim(),
            (biosVersion ?? "Unknown").Trim(),
            osVersion);

    private static (string? Manufacturer, string? Model) ReadComputerSystem()
    {
        try
        {
            using ManagementObjectSearcher searcher = new(
                "SELECT Manufacturer, Model FROM Win32_ComputerSystem");
            WmiOperationOptions.Configure(searcher);
            using ManagementObjectCollection collection = searcher.Get();
            foreach (ManagementBaseObject item in collection)
            {
                using (item)
                {
                    return (
                        TryReadPropertyValue(item, "Manufacturer"),
                        TryReadPropertyValue(item, "Model"));
                }
            }

            return (null, null);
        }
        catch
        {
            return (null, null);
        }
    }

    private static string? ReadBiosVersion()
    {
        try
        {
            using ManagementObjectSearcher searcher = new(
                "SELECT SMBIOSBIOSVersion FROM Win32_BIOS");
            WmiOperationOptions.Configure(searcher);
            using ManagementObjectCollection collection = searcher.Get();
            foreach (ManagementBaseObject item in collection)
            {
                using (item)
                {
                    return TryReadPropertyValue(item, "SMBIOSBIOSVersion");
                }
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    private static string? TryReadPropertyValue(ManagementBaseObject item, string propertyName)
    {
        try
        {
            return item[propertyName]?.ToString();
        }
        catch
        {
            return null;
        }
    }
}
