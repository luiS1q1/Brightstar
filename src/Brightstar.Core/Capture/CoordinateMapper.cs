using Brightstar.Core.Models;

namespace Brightstar.Core.Capture;

/// <summary>
/// Maps normalized 0..1000 model coordinates to physical monitor pixels and back.
/// All monitor calculations use physical pixels in virtual-screen coordinates.
/// </summary>
public static class CoordinateMapper
{
    public const int NormalizedMax = 1000;

    /// <summary>Maps a normalized point to a physical pixel inside the monitor bounds.</summary>
    public static ScreenPoint NormalizedToPhysical(int normalizedX, int normalizedY, ScreenRect monitorBounds)
    {
        if (monitorBounds.Width <= 0 || monitorBounds.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(monitorBounds), "Monitor bounds must not be empty.");
        }

        var x = monitorBounds.X + ScaleNormalizedToAxis(normalizedX, monitorBounds.Width);
        var y = monitorBounds.Y + ScaleNormalizedToAxis(normalizedY, monitorBounds.Height);
        return new ScreenPoint(x, y);
    }

    public static ScreenPoint NormalizedToPhysical(int normalizedX, int normalizedY, ScreenFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return NormalizedToPhysical(normalizedX, normalizedY, frame.MonitorBounds);
    }

    /// <summary>Maps a physical pixel to a normalized point (0..1000), clamped to the monitor.</summary>
    public static (int X, int Y) PhysicalToNormalized(ScreenPoint point, ScreenRect monitorBounds)
    {
        if (monitorBounds.Width <= 0 || monitorBounds.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(monitorBounds), "Monitor bounds must not be empty.");
        }

        var nx = AxisToNormalized(point.X - monitorBounds.X, monitorBounds.Width);
        var ny = AxisToNormalized(point.Y - monitorBounds.Y, monitorBounds.Height);
        return (nx, ny);
    }

    /// <summary>Maps normalized corner coordinates to a physical rectangle (corners may be in any order).</summary>
    public static ScreenRect NormalizedRectToPhysical(
        int normalizedX1,
        int normalizedY1,
        int normalizedX2,
        int normalizedY2,
        ScreenRect monitorBounds)
    {
        var p1 = NormalizedToPhysical(normalizedX1, normalizedY1, monitorBounds);
        var p2 = NormalizedToPhysical(normalizedX2, normalizedY2, monitorBounds);

        var left = Math.Min(p1.X, p2.X);
        var top = Math.Min(p1.Y, p2.Y);
        var right = Math.Max(p1.X, p2.X);
        var bottom = Math.Max(p1.Y, p2.Y);

        return new ScreenRect(left, top, right - left, bottom - top);
    }

    /// <summary>
    /// Maps a pixel inside the scaled JPEG (e.g. a point from the model) back to physical monitor pixels.
    /// The JPEG always shows the complete monitor, so aspect ratio and downscaling are handled exactly.
    /// </summary>
    public static ScreenPoint ImagePixelToPhysical(double imageX, double imageY, ScreenFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (frame.ImageWidth <= 0 || frame.ImageHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frame), "Frame dimensions must not be empty.");
        }

        var nx = AxisToNormalized(imageX, frame.ImageWidth);
        var ny = AxisToNormalized(imageY, frame.ImageHeight);
        return NormalizedToPhysical(nx, ny, frame.MonitorBounds);
    }

    /// <summary>Maps a physical screen point to a continuous pixel position inside the scaled JPEG.</summary>
    public static (double X, double Y) PhysicalToImagePixel(ScreenPoint point, ScreenFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (frame.ImageWidth <= 0 || frame.ImageHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frame), "Frame dimensions must not be empty.");
        }

        var (nx, ny) = PhysicalToNormalized(point, frame.MonitorBounds);
        return (
            nx / (double)NormalizedMax * frame.ImageWidth,
            ny / (double)NormalizedMax * frame.ImageHeight);
    }

    private static int ScaleNormalizedToAxis(int normalized, int extent)
    {
        if (extent <= 1) return 0;

        var clamped = Math.Clamp(normalized, 0, NormalizedMax);
        var scaled = clamped / (double)NormalizedMax * (extent - 1);
        return Math.Clamp((int)Math.Round(scaled, MidpointRounding.AwayFromZero), 0, extent - 1);
    }

    private static int AxisToNormalized(double pixelOffset, int extent)
    {
        if (extent <= 1) return 0;

        var clamped = Math.Clamp(pixelOffset, 0d, extent - 1d);
        var scaled = clamped / (extent - 1d) * NormalizedMax;
        return Math.Clamp((int)Math.Round(scaled, MidpointRounding.AwayFromZero), 0, NormalizedMax);
    }
}
