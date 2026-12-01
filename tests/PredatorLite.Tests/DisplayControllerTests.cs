using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using PredatorLite.Platform.Windows.SystemIntegration;

namespace PredatorLite.Tests;

public sealed class DisplayControllerTests
{
    [Fact]
    public void DevModeStructIsBlittableAndMatchesWin32DevModeWLayout()
    {
        Assert.Equal(220, DisplayController.DevModeSize);
        Assert.Equal(220, Unsafe.SizeOf<DisplayController.DevMode>());
        Assert.Equal(220, Marshal.SizeOf<DisplayController.DevMode>());

        // Pinning via GCHandle succeeds only when the struct is strictly blittable.
        GCHandle pinned = GCHandle.Alloc(new DisplayController.DevMode(), GCHandleType.Pinned);
        try
        {
            Assert.NotEqual(IntPtr.Zero, pinned.AddrOfPinnedObject());
        }
        finally
        {
            pinned.Free();
        }

        Assert.Equal(68, Marshal.OffsetOf<DisplayController.DevMode>(nameof(DisplayController.DevMode.Size)).ToInt32());
        Assert.Equal(72, Marshal.OffsetOf<DisplayController.DevMode>(nameof(DisplayController.DevMode.Fields)).ToInt32());
        Assert.Equal(102, Marshal.OffsetOf<DisplayController.DevMode>(nameof(DisplayController.DevMode.FormName)).ToInt32());
        Assert.Equal(166, Marshal.OffsetOf<DisplayController.DevMode>(nameof(DisplayController.DevMode.LogPixels)).ToInt32());
        Assert.Equal(168, Marshal.OffsetOf<DisplayController.DevMode>(nameof(DisplayController.DevMode.BitsPerPel)).ToInt32());
        Assert.Equal(172, Marshal.OffsetOf<DisplayController.DevMode>(nameof(DisplayController.DevMode.PelsWidth)).ToInt32());
        Assert.Equal(176, Marshal.OffsetOf<DisplayController.DevMode>(nameof(DisplayController.DevMode.PelsHeight)).ToInt32());
        Assert.Equal(184, Marshal.OffsetOf<DisplayController.DevMode>(nameof(DisplayController.DevMode.DisplayFrequency)).ToInt32());
    }

    [Fact]
    public void GetCurrentRefreshRateAndGetSupportedRefreshRatesReturnValidRates()
    {
        int? currentRate = DisplayController.GetCurrentRefreshRate();
        IReadOnlyList<int> supportedRates = DisplayController.GetSupportedRefreshRates();

        if (currentRate is null)
        {
            // Headless environments without an attached display may return null/empty.
            return;
        }

        Assert.InRange(currentRate.Value, 30, 1000);
        Assert.NotEmpty(supportedRates);
        Assert.Contains(currentRate.Value, supportedRates);
        Assert.Equal(supportedRates.Distinct().OrderBy(rate => rate).ToArray(), supportedRates.ToArray());
    }
}
