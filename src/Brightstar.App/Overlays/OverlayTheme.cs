using System.Windows;
using System.Windows.Media;

namespace Brightstar.App.Overlays;

/// <summary>Single source of truth for the monochrome hardware / LED dot-matrix look.</summary>
internal static class OverlayTheme
{
    public static readonly Color BackgroundColor = Color.FromRgb(0x0E, 0x0E, 0x10);
    public static readonly Color BorderColor = Color.FromArgb(26, 255, 255, 255); // rgba(255,255,255,0.10)
    public static readonly Color TextColor = Color.FromRgb(0xF2, 0xF2, 0xF4);
    public static readonly Color CursorFillColor = Color.FromRgb(0x04, 0x04, 0x06);
    public static readonly Color CursorOutlineColor = Color.FromArgb(56, 255, 255, 255); // 0.22 opacity

    public static readonly SolidColorBrush BackgroundBrush = Freeze(new SolidColorBrush(BackgroundColor));
    public static readonly SolidColorBrush BorderBrush = Freeze(new SolidColorBrush(BorderColor));
    public static readonly Pen BorderPen = CreateBorderPen();
    public static readonly SolidColorBrush TextBrush = Freeze(new SolidColorBrush(TextColor));
    public static readonly SolidColorBrush CursorFillBrush = Freeze(new SolidColorBrush(CursorFillColor));
    public static readonly Pen CursorOutlinePen = CreateCursorOutlinePen();

    public static readonly Brush[] WhiteBrushes = CreateAlphaBrushes(255, 255, 255);
    public static readonly Brush[] BlackBrushes = CreateAlphaBrushes(0, 0, 0);

    public static readonly FontFamily UiFontFamily = new("Segoe UI Variable Text, Segoe UI");
    public static readonly Typeface UiTypeface = new(UiFontFamily, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);

    // Top pill: 180×48 in matrix mode, up to 420 wide and 68 high for two text lines.
    public const double PillWidth = 180d;
    public const double PillHeight = 48d;
    public const double MaxTextPillWidth = 420d;
    public const double MaxPillHeight = 68d;
    public const double TextHorizontalPadding = 22d;
    public const double TextVerticalPadding = 13d;
    public const double TextFontSize = 14d;
    public const double TextLineHeight = 20d;

    public const double ShadowPadding = 24d;
    public const double TopCanvasWidth = MaxTextPillWidth + ShadowPadding * 2d; // 468
    public const double TopCanvasHeight = MaxPillHeight + ShadowPadding * 2d;  // 116
    public const double TopVisualOffset = 12d; // visual pill top below the monitor work-area top

    // Custom cursor overlay canvas (all values in DIPs).
    public const double CursorCanvasWidth = 164d;
    public const double CursorCanvasHeight = 104d;
    public const double CursorHotspotX = 30d;
    public const double CursorHotspotY = 30d;
    public const double MiniPillWidth = 46d;
    public const double MiniPillHeight = 18d;
    public const double MiniPillRadius = 9d;
    public const double MiniPillOffsetX = 11d;
    public const double MiniPillOffsetY = 16d;

    public const double InactiveDotOpacity = 0.07;

    public static Brush WhiteBrushFromUnit(double opacity)
    {
        var alpha = (int)Math.Round(Math.Clamp(opacity, 0d, 1d) * 255d, MidpointRounding.AwayFromZero);
        return WhiteBrushes[Math.Clamp(alpha, 0, 255)];
    }

    public static Brush BlackBrushFromAlpha(int alpha) => BlackBrushes[Math.Clamp(alpha, 0, 255)];

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    private static Pen CreateBorderPen()
    {
        var pen = new Pen(BorderBrush, 1d);
        pen.Freeze();
        return pen;
    }

    private static Pen CreateCursorOutlinePen()
    {
        var brush = new SolidColorBrush(CursorOutlineColor);
        brush.Freeze();
        var pen = new Pen(brush, 1d)
        {
            LineJoin = PenLineJoin.Miter,
            StartLineCap = PenLineCap.Flat,
            EndLineCap = PenLineCap.Flat,
            MiterLimit = 6d
        };
        pen.Freeze();
        return pen;
    }

    private static Brush[] CreateAlphaBrushes(byte red, byte green, byte blue)
    {
        var brushes = new Brush[256];
        for (var alpha = 0; alpha < 256; alpha++)
        {
            var brush = new SolidColorBrush(Color.FromArgb((byte)alpha, red, green, blue));
            brush.Freeze();
            brushes[alpha] = brush;
        }

        return brushes;
    }
}
