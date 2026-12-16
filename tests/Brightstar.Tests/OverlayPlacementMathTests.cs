using Brightstar.Core.Interop;
using Brightstar.Core.Models;
using Xunit;

namespace Brightstar.Tests;

public sealed class OverlayPlacementMathTests
{
    private static MonitorInfo Monitor(int x, int y, int width, int height, int workHeight, uint dpi) =>
        new(
            new IntPtr(1),
            "\\\\.\\DISPLAY1",
            new ScreenRect(x, y, width, height),
            new ScreenRect(x, y, width, workHeight),
            dpi,
            IsPrimary: true);

    [Fact]
    public void TopCentered_At100Percent_CentersCanvasInWorkArea()
    {
        var monitor = Monitor(0, 0, 2560, 1440, 1392, 96);

        var bounds = OverlayPlacementMath.TopCenteredWindowBounds(monitor, 468, 116, 12);

        Assert.Equal(new ScreenRect(1046, 12, 468, 116), bounds);
    }

    [Fact]
    public void TopCentered_At150Percent_OnNegativeMonitor_UsesPhysicalPixels()
    {
        var monitor = Monitor(-2560, 0, 2560, 1440, 1392, 144);

        var bounds = OverlayPlacementMath.TopCenteredWindowBounds(monitor, 468, 116, 12);

        Assert.Equal(new ScreenRect(-1631, 18, 702, 174), bounds);
    }

    [Fact]
    public void Centered_At125Percent_CentersDialogInWorkArea()
    {
        var monitor = Monitor(0, 0, 1920, 1080, 1040, 120);

        var bounds = OverlayPlacementMath.CenteredWindowBounds(monitor, 540, 580);

        Assert.Equal(new ScreenRect(622, 157, 675, 725), bounds);
    }

    [Fact]
    public void CursorWindowBounds_PlacesLocalHotspotExactlyOnPhysicalPoint()
    {
        var monitor = Monitor(2560, 0, 2560, 1440, 1392, 144);

        var bounds = OverlayPlacementMath.CursorWindowBounds(
            new ScreenPoint(3000, 200),
            monitor,
            164,
            104,
            30,
            30);

        // 30 DIP * 1.5 = 45 px; canvas 164x104 DIP -> 246x156 px.
        Assert.Equal(new ScreenRect(2955, 155, 246, 156), bounds);
    }

    [Fact]
    public void CursorWindowBounds_WorksWithNegativeCoordinates()
    {
        var monitor = Monitor(-2560, 0, 2560, 1440, 1392, 96);

        var bounds = OverlayPlacementMath.CursorWindowBounds(
            new ScreenPoint(-1900, 50),
            monitor,
            164,
            104,
            30,
            30);

        Assert.Equal(new ScreenRect(-1930, 20, 164, 104), bounds);
    }

    [Theory]
    [InlineData(0.1, 1.0, 1)]
    [InlineData(10.4, 1.0, 10)]
    [InlineData(10.5, 1.0, 11)]
    [InlineData(468.0, 1.25, 585)]
    [InlineData(116.0, 1.5, 174)]
    public void DipToPhysicalPixels_RoundsAwayFromZero_AndNeverReturnsZero(double dip, double scale, int expected)
    {
        Assert.Equal(expected, OverlayPlacementMath.DipToPhysicalPixels(dip, scale));
    }

    [Fact]
    public void EmptyMonitorBounds_Throw()
    {
        var empty = new MonitorInfo(
            IntPtr.Zero,
            "\\\\.\\DISPLAY1",
            new ScreenRect(0, 0, 0, 0),
            new ScreenRect(0, 0, 0, 0),
            96,
            IsPrimary: true);

        Assert.Throws<ArgumentException>(() => OverlayPlacementMath.TopCenteredWindowBounds(empty, 468, 116, 12));
        Assert.Throws<ArgumentException>(() => OverlayPlacementMath.CenteredWindowBounds(empty, 540, 580));
    }
}
