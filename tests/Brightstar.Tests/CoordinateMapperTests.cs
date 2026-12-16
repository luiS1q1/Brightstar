using Brightstar.Core.Capture;
using Brightstar.Core.Interop;
using Brightstar.Core.Models;
using Xunit;

namespace Brightstar.Tests;

public sealed class CoordinateMapperTests
{
    private static readonly ScreenRect FullHd = new(0, 0, 1920, 1080);
    private static readonly ScreenRect Qhd = new(0, 0, 2560, 1440);
    private static readonly ScreenRect LeftSecondary = new(-1920, 0, 1920, 1080);

    [Fact]
    public void NormalizedToPhysical_MapsCornersAndCenterExactly()
    {
        var topLeft = CoordinateMapper.NormalizedToPhysical(0, 0, Qhd);
        var bottomRight = CoordinateMapper.NormalizedToPhysical(1000, 1000, Qhd);
        var center = CoordinateMapper.NormalizedToPhysical(500, 500, Qhd);

        Assert.Equal(new ScreenPoint(0, 0), topLeft);
        Assert.Equal(new ScreenPoint(2559, 1439), bottomRight);
        Assert.Equal(new ScreenPoint(1280, 720), center);
    }

    [Fact]
    public void NormalizedToPhysical_HandlesNegativeMultiMonitorOrigins()
    {
        Assert.Equal(new ScreenPoint(-1920, 0), CoordinateMapper.NormalizedToPhysical(0, 0, LeftSecondary));
        Assert.Equal(new ScreenPoint(-960, 540), CoordinateMapper.NormalizedToPhysical(500, 500, LeftSecondary));
        Assert.Equal(new ScreenPoint(-1, 1079), CoordinateMapper.NormalizedToPhysical(1000, 1000, LeftSecondary));
    }

    [Fact]
    public void NormalizedToPhysical_ClampsOutOfRangeNormalizedValues()
    {
        Assert.Equal(new ScreenPoint(0, 0), CoordinateMapper.NormalizedToPhysical(-250, -1, FullHd));
        Assert.Equal(new ScreenPoint(1919, 1079), CoordinateMapper.NormalizedToPhysical(1200, 5000, FullHd));
    }

    [Fact]
    public void PhysicalToNormalized_MapsEndpointsAndClampsOutsidePoints()
    {
        Assert.Equal((0, 0), CoordinateMapper.PhysicalToNormalized(new ScreenPoint(0, 0), FullHd));
        Assert.Equal((500, 500), CoordinateMapper.PhysicalToNormalized(new ScreenPoint(960, 540), FullHd));
        Assert.Equal((1000, 1000), CoordinateMapper.PhysicalToNormalized(new ScreenPoint(1919, 1079), FullHd));
        Assert.Equal((0, 0), CoordinateMapper.PhysicalToNormalized(new ScreenPoint(-500, -500), FullHd));
        Assert.Equal((1000, 1000), CoordinateMapper.PhysicalToNormalized(new ScreenPoint(9000, 9000), FullHd));
    }

    [Fact]
    public void PhysicalToNormalized_WorksOnMonitorWithNegativeOrigin()
    {
        Assert.Equal((0, 0), CoordinateMapper.PhysicalToNormalized(new ScreenPoint(-1920, 0), LeftSecondary));
        Assert.Equal((500, 500), CoordinateMapper.PhysicalToNormalized(new ScreenPoint(-960, 540), LeftSecondary));
        Assert.Equal((1000, 1000), CoordinateMapper.PhysicalToNormalized(new ScreenPoint(-1, 1079), LeftSecondary));
    }

    [Fact]
    public void NormalizedRectToPhysical_OrdersCornersAndClamps()
    {
        var rect = CoordinateMapper.NormalizedRectToPhysical(1000, 1000, 0, 0, FullHd);
        Assert.Equal(new ScreenRect(0, 0, 1919, 1079), rect);

        var partial = CoordinateMapper.NormalizedRectToPhysical(250, 250, 750, 750, FullHd);
        Assert.Equal(new ScreenRect(480, 270, 959, 539), partial);
    }

    [Fact]
    public void ImagePixelToPhysical_AccountsForDownscaledJpeg()
    {
        var frame = new ScreenFrame
        {
            JpegBytes = [1, 2, 3],
            ImageWidth = 1280,
            ImageHeight = 720,
            MonitorBounds = new ScreenRect(0, 0, 2560, 1440),
            SourceWidth = 2560,
            SourceHeight = 1440,
            Backend = "test"
        };

        Assert.Equal(new ScreenPoint(0, 0), CoordinateMapper.ImagePixelToPhysical(0, 0, frame));
        Assert.Equal(new ScreenPoint(2559, 1439), CoordinateMapper.ImagePixelToPhysical(1279, 719, frame));
        Assert.Equal(new ScreenPoint(1280, 720), CoordinateMapper.ImagePixelToPhysical(639.5, 359.5, frame));
    }

    [Fact]
    public void PhysicalToImagePixel_IsInverseOfMonitorMapping()
    {
        var frame = new ScreenFrame
        {
            JpegBytes = [1],
            ImageWidth = 1280,
            ImageHeight = 720,
            MonitorBounds = new ScreenRect(0, 0, 2560, 1440),
            SourceWidth = 2560,
            SourceHeight = 1440,
            Backend = "test"
        };

        var imagePoint = CoordinateMapper.PhysicalToImagePixel(new ScreenPoint(1280, 720), frame);
        Assert.Equal(640d, imagePoint.X, 3);
        Assert.Equal(360d, imagePoint.Y, 3);
    }

    [Theory]
    [InlineData(96u, 1.0)]
    [InlineData(120u, 1.25)]
    [InlineData(144u, 1.5)]
    [InlineData(192u, 2.0)]
    public void MonitorInfo_ScaleFactor_ComesFromEffectiveDpi(uint dpi, double expectedScale)
    {
        var monitor = new MonitorInfo(IntPtr.Zero, @"\\.\DISPLAY1", Qhd, Qhd, dpi, true);
        Assert.Equal(expectedScale, monitor.ScaleFactor, 6);
    }

    [Fact]
    public void TopCenteredPlacement_ScalesCanvasAndOffsetWithMonitorDpi()
    {
        var workArea = new ScreenRect(0, 0, 2560, 1400);
        var monitor = new MonitorInfo(IntPtr.Zero, @"\\.\DISPLAY1", Qhd, workArea, 144, true);

        // 468×116 DIP canvas at 150%: 702×174 px. Top offset -12 DIP = -18 px.
        var bounds = OverlayPlacementMath.TopCenteredWindowBounds(monitor, 468, 116, -12);

        Assert.Equal(702, bounds.Width);
        Assert.Equal(174, bounds.Height);
        Assert.Equal(929, bounds.X); // (2560 - 702) / 2
        Assert.Equal(-18, bounds.Y);

        // The visual 180×48 pill sits at shadow padding 24 DIP = 36 px inside the canvas.
        // Its top is therefore -18 + 36 = 18 px = 12 DIP, and it is centered horizontally.
        var pillLeft = bounds.X + (int)Math.Round((468 - 180) / 2d * 1.5);
        var pillWidth = (int)Math.Round(180 * 1.5);
        Assert.Equal(bounds.X + (bounds.Width - pillWidth) / 2, pillLeft);
        Assert.Equal(18, bounds.Y + (int)Math.Round(24 * 1.5));
    }

    [Fact]
    public void TopCenteredPlacement_UsesSecondaryMonitorWorkAreaAndNegativeOrigin()
    {
        var bounds = new ScreenRect(-1920, 0, 1920, 1080);
        var workArea = new ScreenRect(-1920, 0, 1920, 1040);
        var monitor = new MonitorInfo(IntPtr.Zero, @"\\.\DISPLAY2", bounds, workArea, 120, false);

        var placed = OverlayPlacementMath.TopCenteredWindowBounds(monitor, 468, 116, -12);

        Assert.Equal(585, placed.Width);  // 468 * 1.25
        Assert.Equal(145, placed.Height); // 116 * 1.25
        Assert.Equal(-1253, placed.X);    // -1920 + (1920 - 585) / 2
        Assert.Equal(-15, placed.Y);      // round(-12 * 1.25)
    }

    [Fact]
    public void CenteredPlacement_CentersDialogInWorkArea()
    {
        var workArea = new ScreenRect(0, 0, 1920, 1040);
        var monitor = new MonitorInfo(IntPtr.Zero, @"\\.\DISPLAY1", FullHd, workArea, 96, true);

        var placed = OverlayPlacementMath.CenteredWindowBounds(monitor, 540, 580);

        Assert.Equal(new ScreenRect(690, 230, 540, 580), placed);
    }

    [Fact]
    public void CursorPlacement_PutsHotspotOnPhysicalPointAt150Percent()
    {
        var monitor = new MonitorInfo(IntPtr.Zero, @"\\.\DISPLAY1", Qhd, new ScreenRect(0, 0, 2560, 1400), 144, true);
        var hotspot = new ScreenPoint(960, 540);

        var placed = OverlayPlacementMath.CursorWindowBounds(hotspot, monitor, 164, 104, 30, 30);

        Assert.Equal(246, placed.Width);  // 164 * 1.5
        Assert.Equal(156, placed.Height); // 104 * 1.5
        Assert.Equal(915, placed.X);      // 960 - 30 * 1.5
        Assert.Equal(495, placed.Y);      // 540 - 30 * 1.5
    }
}
