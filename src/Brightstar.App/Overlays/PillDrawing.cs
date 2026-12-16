using System.Windows;
using System.Windows.Media;

namespace Brightstar.App.Overlays;

/// <summary>Shared low-level drawing helpers for the pill surfaces.</summary>
internal static class PillDrawing
{
    /// <summary>Soft layered drop shadow built from nested rounded rectangles.</summary>
    public static void DrawSoftShadow(
        DrawingContext dc,
        Rect pillRect,
        double radius,
        int layers = 10,
        double maxSpread = 10d,
        double yOffset = 4d,
        int alphaPerLayer = 8)
    {
        for (var layer = layers; layer >= 1; layer--)
        {
            var spread = maxSpread * (layer / (double)layers);
            var rect = new Rect(
                pillRect.X - spread,
                pillRect.Y - spread + yOffset,
                pillRect.Width + spread * 2d,
                pillRect.Height + spread * 2d);

            dc.DrawRoundedRectangle(
                OverlayTheme.BlackBrushFromAlpha(alphaPerLayer),
                null,
                rect,
                radius + spread,
                radius + spread);
        }
    }

    /// <summary>
    /// Draws an LED dot: inactive rgba(255,255,255,0.07), brighter with intensity,
    /// plus a soft white glow around active dots.
    /// </summary>
    public static void DrawDot(DrawingContext dc, Point center, double coreRadius, double glowRadius, double intensity)
    {
        intensity = Math.Clamp(intensity, 0d, 1d);

        if (intensity > 0.04d)
        {
            var glowOpacity = intensity * 0.24d;
            dc.DrawEllipse(OverlayTheme.WhiteBrushFromUnit(glowOpacity), null, center, glowRadius, glowRadius);
        }

        var coreOpacity = OverlayTheme.InactiveDotOpacity +
                          (1d - OverlayTheme.InactiveDotOpacity) * Math.Pow(intensity, 0.82d);
        dc.DrawEllipse(OverlayTheme.WhiteBrushFromUnit(coreOpacity), null, center, coreRadius, coreRadius);
    }

    public static void DrawPillBody(DrawingContext dc, Rect pillRect, double radius, bool withShadow = true)
    {
        if (withShadow)
        {
            DrawSoftShadow(dc, pillRect, radius);
        }

        dc.DrawRoundedRectangle(OverlayTheme.BackgroundBrush, null, pillRect, radius, radius);

        var borderRect = new Rect(
            pillRect.X + 0.5d,
            pillRect.Y + 0.5d,
            Math.Max(0d, pillRect.Width - 1d),
            Math.Max(0d, pillRect.Height - 1d));
        var borderRadius = Math.Max(0d, radius - 0.5d);
        dc.DrawRoundedRectangle(null, OverlayTheme.BorderPen, borderRect, borderRadius, borderRadius);
    }
}
