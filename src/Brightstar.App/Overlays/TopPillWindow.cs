using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Brightstar.Core.Interop;
using Brightstar.Core.Models;
using Brightstar.Core.Visualization;

namespace Brightstar.App.Overlays;

/// <summary>
/// Floating top-center LED pill. A borderless, click-through layered window rendered with a
/// DrawingVisual at the monitor refresh rate. Hidden by default.
/// </summary>
internal sealed class TopPillWindow : Window
{
    private const double StateFadeSeconds = 0.18;
    private const double StateMorphSeconds = 0.20;
    private const double HiddenScale = 0.94;

    private const double MatrixGridWidth = 154d;
    private const double MatrixGridHeight = 32d;
    private const double MatrixDotRadius = 1.05d;

    private static readonly CultureInfo GermanCulture = CultureInfo.GetCultureInfo("de-DE");

    private readonly OverlayRenderSurface _surface;
    private readonly IAudioLevelSource _audio;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private readonly AnimatedScalar _opacity = new(0d);
    private readonly AnimatedScalar _scale = new(HiddenScale);
    private readonly AnimatedScalar _width = new(OverlayTheme.PillWidth);
    private readonly AnimatedScalar _height = new(OverlayTheme.PillHeight);
    private readonly AnimatedScalar _textMix = new(0d);
    private readonly AnimatedScalar _modeBlend = new(1d);

    private AgentVisualState _state = AgentVisualState.Hidden;
    private AgentVisualState _matrixFrom = AgentVisualState.Idle;
    private AgentVisualState _matrixTo = AgentVisualState.Idle;

    private string _text = string.Empty;
    private double _textTargetWidth = OverlayTheme.PillWidth;
    private double _textTargetHeight = OverlayTheme.PillHeight;

    private bool _renderHooked;
    private bool _repositionQueued;
    private double _lastFrameTime;
    private float _smoothedAmplitude = 0.5f;

    public AgentVisualState CurrentState => _state;

    public bool IsPillVisible => IsVisible;

    public TopPillWindow(IAudioLevelSource audio)
    {
        _audio = audio ?? throw new ArgumentNullException(nameof(audio));

        Title = "Brightstar Top Pill";
        Width = OverlayTheme.TopCanvasWidth;
        Height = OverlayTheme.TopCanvasHeight;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;
        WindowPlacement.ParkOffScreen(this);

        _surface = new OverlayRenderSurface();
        Content = _surface;

        SourceInitialized += (_, _) =>
        {
            WindowPlacement.MakeClickThroughOverlay(WindowPlacement.GetHandle(this));
        };
        DpiChanged += (_, _) => QueueReposition();
    }

    /// <summary>Shows a matrix state (Hidden, Idle, Working, Active, Listening).</summary>
    public void ShowState(AgentVisualState newState)
    {
        if (newState == AgentVisualState.Text)
        {
            // Text always goes through ShowTextPill so the layout is known.
            return;
        }

        if (newState == _state)
        {
            return;
        }

        var now = _clock.Elapsed.TotalSeconds;
        var previous = _state;

        if (newState == AgentVisualState.Hidden)
        {
            _state = AgentVisualState.Hidden;
            _opacity.AnimateTo(0d, now, StateFadeSeconds, VisualMath.EaseInOutCubic);
            _scale.AnimateTo(HiddenScale, now, StateMorphSeconds, VisualMath.EaseOutCubic);
            HookRendering();
            return;
        }

        _state = newState;
        var wasHidden = previous == AgentVisualState.Hidden || !IsVisible;

        if (wasHidden)
        {
            _matrixFrom = newState;
            _matrixTo = newState;
            _modeBlend.Snap(1d);
            _textMix.Snap(0d);
            _width.Snap(OverlayTheme.PillWidth);
            _height.Snap(OverlayTheme.PillHeight);
            _opacity.Snap(0d);
            _scale.Snap(HiddenScale);
            _smoothedAmplitude = _audio.GetLevel(now);
        }
        else if (_matrixTo != newState)
        {
            _matrixFrom = _matrixTo;
            _matrixTo = newState;
            _modeBlend.Snap(0d);
            _modeBlend.AnimateTo(1d, now, StateMorphSeconds, VisualMath.EaseInOutCubic);
        }

        EnsureWindowShown(now);
        _opacity.AnimateTo(1d, now, StateFadeSeconds, VisualMath.EaseOutCubic);
        _scale.AnimateTo(1d, now, StateMorphSeconds, VisualMath.EaseOutCubic);
        _textMix.AnimateTo(0d, now, StateMorphSeconds, VisualMath.EaseInOutCubic);
        _width.AnimateTo(OverlayTheme.PillWidth, now, StateMorphSeconds, VisualMath.EaseOutCubic);
        _height.AnimateTo(OverlayTheme.PillHeight, now, StateMorphSeconds, VisualMath.EaseOutCubic);
    }

    /// <summary>Morphs the same pill into a clean text pill (1–2 lines, max 420 px wide).</summary>
    public void ShowTextPill(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var normalized = NormalizeText(text);
        var layout = MeasureTextLayout(normalized);
        var now = _clock.Elapsed.TotalSeconds;
        var previous = _state;

        _text = normalized;
        _textTargetWidth = layout.Width;
        _textTargetHeight = layout.Height;

        if (previous == AgentVisualState.Text)
        {
            _width.AnimateTo(layout.Width, now, StateMorphSeconds, VisualMath.EaseOutCubic);
            _height.AnimateTo(layout.Height, now, StateMorphSeconds, VisualMath.EaseOutCubic);
            _textMix.AnimateTo(1d, now, 0.12, VisualMath.EaseOutCubic);
            _opacity.AnimateTo(1d, now, StateFadeSeconds, VisualMath.EaseOutCubic);
            _scale.AnimateTo(1d, now, StateMorphSeconds, VisualMath.EaseOutCubic);
            return;
        }

        _state = AgentVisualState.Text;
        var wasHidden = previous == AgentVisualState.Hidden || !IsVisible;

        if (wasHidden)
        {
            // Start as the standard 180×48 pill with a quiet center line, then morph to text.
            _matrixFrom = AgentVisualState.Idle;
            _matrixTo = AgentVisualState.Idle;
            _modeBlend.Snap(1d);
            _opacity.Snap(0d);
            _scale.Snap(HiddenScale);
            _width.Snap(OverlayTheme.PillWidth);
            _height.Snap(OverlayTheme.PillHeight);
            _textMix.Snap(0d);
        }

        EnsureWindowShown(now);
        _opacity.AnimateTo(1d, now, StateFadeSeconds, VisualMath.EaseOutCubic);
        _scale.AnimateTo(1d, now, StateMorphSeconds, VisualMath.EaseOutCubic);
        _width.AnimateTo(layout.Width, now, StateMorphSeconds, VisualMath.EaseOutCubic);
        _height.AnimateTo(layout.Height, now, StateMorphSeconds, VisualMath.EaseOutCubic);
        _textMix.AnimateTo(1d, now, StateMorphSeconds, VisualMath.EaseInOutCubic);
    }

    /// <summary>Emergency hide: everything disappears in the same frame.</summary>
    public void HideImmediately()
    {
        _state = AgentVisualState.Hidden;
        UnhookRendering();
        ResetVisualState();

        if (IsVisible)
        {
            Hide();
        }
    }

    private void EnsureWindowShown(double now)
    {
        if (!IsVisible)
        {
            _surface.Clear();
            _opacity.Snap(0d);
            _lastFrameTime = now;
            Show();
            var hwnd = WindowPlacement.GetHandle(this);
            WindowPlacement.MakeClickThroughOverlay(hwnd);
        }

        PositionWindow();
        HookRendering();
    }

    private void PositionWindow()
    {
        if (!IsVisible)
        {
            return;
        }

        var monitor = MonitorService.GetActiveMonitor();
        WindowPlacement.PlaceTopCentered(
            WindowPlacement.GetHandle(this),
            monitor,
            OverlayTheme.TopCanvasWidth,
            OverlayTheme.TopCanvasHeight,
            OverlayTheme.TopVisualOffset - OverlayTheme.ShadowPadding,
            topmost: true,
            noActivate: true);
    }

    private void QueueReposition()
    {
        if (_repositionQueued)
        {
            return;
        }

        _repositionQueued = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, new Action(() =>
        {
            _repositionQueued = false;
            if (IsVisible)
            {
                PositionWindow();
            }
        }));
    }

    private void HookRendering()
    {
        if (_renderHooked)
        {
            return;
        }

        CompositionTarget.Rendering += OnRendering;
        _renderHooked = true;
    }

    private void UnhookRendering()
    {
        if (!_renderHooked)
        {
            return;
        }

        CompositionTarget.Rendering -= OnRendering;
        _renderHooked = false;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var now = _clock.Elapsed.TotalSeconds;
        var delta = _lastFrameTime > 0d ? Math.Clamp(now - _lastFrameTime, 0d, 0.1d) : 1d / 60d;
        _lastFrameTime = now;

        RenderFrame(now, delta);

        if (_state == AgentVisualState.Hidden && !_opacity.IsAnimating(now))
        {
            FinishHide();
        }
    }

    private void FinishHide()
    {
        _state = AgentVisualState.Hidden;
        UnhookRendering();
        ResetVisualState();

        if (IsVisible)
        {
            Hide();
        }
    }

    private void ResetVisualState()
    {
        _opacity.Snap(0d);
        _scale.Snap(HiddenScale);
        _width.Snap(OverlayTheme.PillWidth);
        _height.Snap(OverlayTheme.PillHeight);
        _textMix.Snap(0d);
        _modeBlend.Snap(1d);
        _matrixFrom = AgentVisualState.Idle;
        _matrixTo = AgentVisualState.Idle;
        _text = string.Empty;
        _textTargetWidth = OverlayTheme.PillWidth;
        _textTargetHeight = OverlayTheme.PillHeight;
        _repositionQueued = false;
        _surface.Clear();
    }

    private void RenderFrame(double now, double delta)
    {
        var opacity = _opacity.ValueAt(now);
        if (opacity <= 0.0005d && _state == AgentVisualState.Hidden)
        {
            return;
        }

        var pillWidth = Math.Max(2d, _width.ValueAt(now));
        var pillHeight = Math.Max(2d, _height.ValueAt(now));
        var scale = Math.Max(0.01d, _scale.ValueAt(now));
        var radius = pillHeight / 2d;

        var centerX = OverlayTheme.TopCanvasWidth / 2d;
        var centerY = OverlayTheme.ShadowPadding + pillHeight / 2d;
        var pillX = centerX - pillWidth / 2d;
        var pillY = OverlayTheme.ShadowPadding;
        var pillRect = new Rect(pillX, pillY, pillWidth, pillHeight);

        var textMix = Math.Clamp(_textMix.ValueAt(now), 0d, 1d);
        var matrixOpacity = 1d - textMix;

        using var dc = _surface.BeginDraw();
        dc.PushOpacity(Math.Clamp(opacity, 0d, 1d));
        dc.PushTransform(new ScaleTransform(scale, scale, centerX, centerY));

        PillDrawing.DrawPillBody(dc, pillRect, radius);

        if (matrixOpacity > 0.001d)
        {
            DrawDotMatrix(dc, now, delta, centerX, centerY, matrixOpacity);
        }

        if (textMix > 0.001d && _text.Length > 0)
        {
            DrawText(dc, pillRect, radius, centerX, now, textMix);
        }

        dc.Pop();
        dc.Pop();
    }

    private void DrawDotMatrix(DrawingContext dc, double now, double delta, double centerX, double centerY, double matrixOpacity)
    {
        // Smooth attack/release amplitude coupling for the live microphone level.
        var targetAmplitude = _audio.GetLevel(now);
        var tau = targetAmplitude > _smoothedAmplitude ? 0.045d : 0.11d;
        var smoothing = 1d - Math.Exp(-delta / tau);
        _smoothedAmplitude += (float)((targetAmplitude - _smoothedAmplitude) * smoothing);
        var amplitude = Math.Clamp(_smoothedAmplitude, 0f, 1f);

        float[] fromFrame;
        float[] toFrame;
        double modeBlend;

        if (_matrixFrom == _matrixTo)
        {
            fromFrame = LedMatrixEngine.ComputeFrame(_matrixTo, now, amplitude);
            toFrame = fromFrame;
            modeBlend = 1d;
        }
        else
        {
            fromFrame = LedMatrixEngine.ComputeFrame(_matrixFrom, now, amplitude);
            toFrame = LedMatrixEngine.ComputeFrame(_matrixTo, now, amplitude);
            modeBlend = Math.Clamp(_modeBlend.ValueAt(now), 0d, 1d);
        }

        const int columns = LedMatrixEngine.DefaultColumns;
        const int rows = LedMatrixEngine.DefaultRows;
        var gridLeft = centerX - MatrixGridWidth / 2d;
        var gridTop = centerY - MatrixGridHeight / 2d;
        var stepX = MatrixGridWidth / (columns - 1);
        var stepY = MatrixGridHeight / (rows - 1);

        dc.PushOpacity(Math.Clamp(matrixOpacity, 0d, 1d));

        for (var row = 0; row < rows; row++)
        {
            var y = gridTop + row * stepY;
            for (var col = 0; col < columns; col++)
            {
                var index = row * columns + col;
                var intensity = (float)(fromFrame[index] * (1d - modeBlend) + toFrame[index] * modeBlend);
                var x = gridLeft + col * stepX;

                var coreRadius = MatrixDotRadius + 0.10d * intensity;
                var glowRadius = coreRadius * (1.6d + 0.8d * intensity);
                PillDrawing.DrawDot(dc, new Point(x, y), coreRadius, glowRadius, intensity);
            }
        }

        dc.Pop();
    }

    private void DrawText(DrawingContext dc, Rect pillRect, double radius, double centerX, double now, double textMix)
    {
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (pixelsPerDip <= 0d || double.IsNaN(pixelsPerDip))
        {
            pixelsPerDip = 1d;
        }

        var layoutWidth = Math.Max(20d, _textTargetWidth - 2d * OverlayTheme.TextHorizontalPadding);
        var formattedText = CreateConstrainedText(_text, layoutWidth, pixelsPerDip);

        var origin = new Point(
            centerX - layoutWidth / 2d,
            pillRect.Y + (pillRect.Height - formattedText.Height) / 2d);

        dc.PushOpacity(Math.Clamp(textMix, 0d, 1d));
        dc.PushClip(new RectangleGeometry(pillRect, radius, radius));
        dc.DrawText(formattedText, origin);
        dc.Pop();
        dc.Pop();
    }

    private static PillTextLayout MeasureTextLayout(string normalizedText)
    {
        var probe = CreateProbeText(normalizedText, 1d);
        var naturalWidth = probe.WidthIncludingTrailingWhitespace;

        var maxTextWidth = OverlayTheme.MaxTextPillWidth - 2d * OverlayTheme.TextHorizontalPadding;
        double targetWidth;
        if (naturalWidth <= maxTextWidth)
        {
            targetWidth = Math.Clamp(
                Math.Ceiling(naturalWidth) + 2d * OverlayTheme.TextHorizontalPadding,
                OverlayTheme.PillWidth,
                OverlayTheme.MaxTextPillWidth);
        }
        else
        {
            targetWidth = OverlayTheme.MaxTextPillWidth;
        }

        var layoutWidth = Math.Max(20d, targetWidth - 2d * OverlayTheme.TextHorizontalPadding);
        var measured = CreateConstrainedText(normalizedText, layoutWidth, 1d);
        var textHeight = measured.Height;

        var targetHeight = Math.Clamp(
            Math.Ceiling(textHeight) + 2d * OverlayTheme.TextVerticalPadding,
            OverlayTheme.PillHeight,
            OverlayTheme.MaxPillHeight);

        return new PillTextLayout(targetWidth, targetHeight);
    }

    private static FormattedText CreateProbeText(string text, double pixelsPerDip)
    {
        return new FormattedText(
            text,
            GermanCulture,
            FlowDirection.LeftToRight,
            OverlayTheme.UiTypeface,
            OverlayTheme.TextFontSize,
            OverlayTheme.TextBrush,
            pixelsPerDip)
        {
            LineHeight = OverlayTheme.TextLineHeight,
            TextAlignment = TextAlignment.Left
        };
    }

    private static FormattedText CreateConstrainedText(string text, double maxWidth, double pixelsPerDip)
    {
        var formatted = new FormattedText(
            text,
            GermanCulture,
            FlowDirection.LeftToRight,
            OverlayTheme.UiTypeface,
            OverlayTheme.TextFontSize,
            OverlayTheme.TextBrush,
            pixelsPerDip)
        {
            LineHeight = OverlayTheme.TextLineHeight,
            TextAlignment = TextAlignment.Center,
            MaxTextWidth = maxWidth,
            MaxLineCount = 2,
            Trimming = TextTrimming.CharacterEllipsis
        };

        return formatted;
    }

    private static string NormalizeText(string text)
    {
        var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', parts);
    }

    private sealed record PillTextLayout(double Width, double Height);
}
