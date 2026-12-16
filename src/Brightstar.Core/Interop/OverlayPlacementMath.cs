using Brightstar.Core.Models;

namespace Brightstar.Core.Interop;

/// <summary>
/// Pure physical-pixel placement math for DIP-sized overlay canvases. Kept free of WPF so
/// multi-monitor and per-monitor DPI placement can be unit-tested.
/// </summary>
public static class OverlayPlacementMath
{
    /// <summary>Window bounds for a canvas centered horizontally at the top of the monitor work area.</summary>
    public static ScreenRect TopCenteredWindowBounds(
        MonitorInfo monitor,
        double canvasWidthDip,
        double canvasHeightDip,
        double topOffsetDip)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        if (monitor.Bounds.IsEmpty || monitor.WorkArea.IsEmpty)
        {
            throw new ArgumentException("Monitor bounds and work area must not be empty.", nameof(monitor));
        }

        var scale = monitor.ScaleFactor;
        var width = DipToPhysicalPixels(canvasWidthDip, scale);
        var height = DipToPhysicalPixels(canvasHeightDip, scale);
        var left = monitor.WorkArea.X + (monitor.WorkArea.Width - width) / 2;
        var top = monitor.WorkArea.Y + (int)Math.Round(topOffsetDip * scale, MidpointRounding.AwayFromZero);

        return new ScreenRect(left, top, width, height);
    }

    /// <summary>Window bounds for a dialog centered inside the monitor work area.</summary>
    public static ScreenRect CenteredWindowBounds(MonitorInfo monitor, double widthDip, double heightDip)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        if (monitor.Bounds.IsEmpty || monitor.WorkArea.IsEmpty)
        {
            throw new ArgumentException("Monitor bounds and work area must not be empty.", nameof(monitor));
        }

        var scale = monitor.ScaleFactor;
        var width = DipToPhysicalPixels(widthDip, scale);
        var height = DipToPhysicalPixels(heightDip, scale);
        var left = monitor.WorkArea.X + (monitor.WorkArea.Width - width) / 2;
        var top = monitor.WorkArea.Y + (monitor.WorkArea.Height - height) / 2;

        return new ScreenRect(left, top, width, height);
    }

    /// <summary>
    /// Window bounds for the cursor overlay: the window is placed so that its local hotspot
    /// (DIPs inside the window) sits exactly on the given physical hotspot pixel.
    /// </summary>
    public static ScreenRect CursorWindowBounds(
        ScreenPoint hotspotPhysical,
        MonitorInfo monitor,
        double canvasWidthDip,
        double canvasHeightDip,
        double hotspotXDip,
        double hotspotYDip)
    {
        ArgumentNullException.ThrowIfNull(monitor);

        var scale = monitor.ScaleFactor;
        var width = DipToPhysicalPixels(canvasWidthDip, scale);
        var height = DipToPhysicalPixels(canvasHeightDip, scale);
        var x = (int)Math.Round(hotspotPhysical.X - hotspotXDip * scale, MidpointRounding.AwayFromZero);
        var y = (int)Math.Round(hotspotPhysical.Y - hotspotYDip * scale, MidpointRounding.AwayFromZero);

        return new ScreenRect(x, y, width, height);
    }

    public static int DipToPhysicalPixels(double dip, double scaleFactor) =>
        Math.Max(1, (int)Math.Round(dip * scaleFactor, MidpointRounding.AwayFromZero));
}
