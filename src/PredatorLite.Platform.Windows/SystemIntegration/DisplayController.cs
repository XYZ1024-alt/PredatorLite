using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace PredatorLite.Platform.Windows.SystemIntegration;

internal static class DisplayController
{
    internal const short DevModeSize = 220;

    private const int EnumCurrentSettings = -1;
    private const int DmDisplayFrequency = 0x00400000;
    private const int CdsUpdateRegistry = 0x00000001;
    private const int DispChangeSuccessful = 0;

    public static IReadOnlyList<int> GetSupportedRefreshRates()
    {
        DevMode current = CreateDevMode();
        if (!EnumDisplaySettings(null, EnumCurrentSettings, ref current))
        {
            return [];
        }

        List<int> rates = [];
        for (int modeIndex = 0; ; modeIndex++)
        {
            DevMode mode = CreateDevMode();
            if (!EnumDisplaySettings(null, modeIndex, ref mode))
            {
                break;
            }

            if (mode.PelsWidth == current.PelsWidth &&
                mode.PelsHeight == current.PelsHeight &&
                mode.DisplayFrequency is >= 30 and <= 1000 &&
                !rates.Contains(mode.DisplayFrequency))
            {
                rates.Add(mode.DisplayFrequency);
            }
        }

        rates.Sort();
        return rates.ToArray();
    }

    public static int? GetCurrentRefreshRate()
    {
        DevMode current = CreateDevMode();
        return EnumDisplaySettings(null, EnumCurrentSettings, ref current)
            ? current.DisplayFrequency
            : null;
    }

    public static bool SetRefreshRate(int refreshRate)
    {
        if (!GetSupportedRefreshRates().Contains(refreshRate))
        {
            return false;
        }

        DevMode current = CreateDevMode();
        if (!EnumDisplaySettings(null, EnumCurrentSettings, ref current))
        {
            return false;
        }

        current.DisplayFrequency = refreshRate;
        current.Fields = DmDisplayFrequency;
        return ChangeDisplaySettingsEx(null, ref current, IntPtr.Zero, CdsUpdateRegistry, IntPtr.Zero) ==
            DispChangeSuccessful;
    }

    private static DevMode CreateDevMode() => new()
    {
        Size = DevModeSize
    };

    [DllImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettings(string? deviceName, int modeNumber, ref DevMode devMode);

    [DllImport("user32.dll", EntryPoint = "ChangeDisplaySettingsExW", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(
        string? deviceName,
        ref DevMode devMode,
        IntPtr window,
        int flags,
        IntPtr parameters);

    [InlineArray(32)]
    internal struct WideCharBuffer32
    {
        private ushort _element0;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DevMode
    {
        public WideCharBuffer32 DeviceName;
        public short SpecVersion;
        public short DriverVersion;
        public short Size;
        public short DriverExtra;
        public int Fields;
        public int PositionX;
        public int PositionY;
        public int DisplayOrientation;
        public int DisplayFixedOutput;
        public short Color;
        public short Duplex;
        public short YResolution;
        public short TtOption;
        public short Collate;
        public WideCharBuffer32 FormName;
        public short LogPixels;
        public int BitsPerPel;
        public int PelsWidth;
        public int PelsHeight;
        public int DisplayFlags;
        public int DisplayFrequency;
        public int IcmMethod;
        public int IcmIntent;
        public int MediaType;
        public int DitherType;
        public int Reserved1;
        public int Reserved2;
        public int PanningWidth;
        public int PanningHeight;
    }
}
