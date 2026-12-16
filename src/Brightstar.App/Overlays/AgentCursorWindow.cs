using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Brightstar.Core.Audio;
using Brightstar.Core.Interop;
using Brightstar.Core.Models;
using Brightstar.Core.Overlay;
using Brightstar.Core.Visualization;

namespace Brightstar.App.Overlays;

/// <summary>
/// Sharp black vector cursor with a tiny 12×4 LED pill. Hidden by default and only shown while the
/// agent acts. Click-through, layered, topmost and never activated.
/// </summary>
internal sealed class AgentCursorWindow : Window, ICursorOverlay
{
    private const double FadeInSeconds = 0.09;
    private const double FadeOutSeconds = 0.12;
    private const double DefaultGlideSeconds = 0.15;
    private const double MinGlideSeconds = 0.12;
    private const double MaxGlideSeconds = 0.18;
    private const double PulseSeconds = 0.30;
    private const int MaxLabelCharacters = 16;

    private static readonly CultureInfo GermanCulture = CultureInfo.GetCultureInfo("de-DE");
    private static readonly Typeface LabelTypeface = new(OverlayTheme.UiFontFamily, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);

    private readonly OverlayRenderSurface _surface;
    private readonly IAudioLevelSource _mockAudio = new MockAudioLevelSource();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly AnimatedScalar _opacity = new(0d);
    private readonly StreamGeometry _arrowGeometry;

    private bool _logicalVisible;
    private bool _hideRequested;
    private bool _renderHooked;
    private bool _gliding;
    private string? _label;

    private double _hotspotX;
    private double _hotspotY;
    private double _glideFromX;
    private double _glideFromY;
    private double _glideToX;
    private double _glideToY;
    private double _glideStart;
    private double _glideDuration = DefaultGlideSeconds;
    private double _pulseStart = double.NegativeInfinity;

    private double _lastFrameTime;
    private float _smoothedAmplitude = 0.30f;

    private bool _boundsValid;
    private int _lastWindowX;
    private int _lastWindowY;
    private int _lastWindowWidth;
    private int _lastWindowHeight;

    bool ICursorOverlay.IsVisible => _logicalVisible;

    public AgentCursorWindow()
    {
        Title = "Brightstar Cursor";
        Width = OverlayTheme.CursorCanvasWidth;
        Height = OverlayTheme.CursorCanvasHeight;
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

        _arrowGeometry = CreateArrowGeometry();
        _surface = new OverlayRenderSurface();
        Content = _surface;

        SourceInitialized += (_, _) =>
        {
            WindowPlacement.MakeClickThroughOverlay(WindowPlacement.GetHandle(this));
            _boundsValid = false;
        };
        DpiChanged += (_, _) => _boundsValid = false;
    }

    public async Task ShowAsync(
        ScreenPoint startPhysical,
        ScreenPoint targetPhysical,
        string? label = null,
        TimeSpan? glideDuration = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var now = _clock.Elapsed.TotalSeconds;
        var duration = ClampGlideSeconds(glideDuration);

        _label = SanitizeLabel(label);
        _hotspotX = startPhysical.X;
        _hotspotY = startPhysical.Y;
        _glideFromX = startPhysical.X;
        _glideFromY = startPhysical.Y;
        _glideToX = targetPhysical.X;
        _glideToY = targetPhysical.Y;
        _glideStart = now;
        _glideDuration = duration;
        _gliding = true;
        _pulseStart = double.NegativeInfinity;
        _hideRequested = false;
        _logicalVisible = true;

        EnsureWindowShown(now);
        _opacity.AnimateTo(1d, now, FadeInSeconds, VisualMath.EaseOutCubic);

        await Task.Delay((int)Math.Round(duration * 1000d), cancellationToken).ConfigureAwait(true);
    }

    public async Task MoveToAsync(
        ScreenPoint targetPhysical,
        string? label = null,
        TimeSpan? glideDuration = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!_logicalVisible)
        {
            await ShowAsync(targetPhysical, targetPhysical, label, glideDuration, cancellationToken).ConfigureAwait(true);
            return;
        }

        var now = _clock.Elapsed.TotalSeconds;
        var duration = ClampGlideSeconds(glideDuration);

        _label = SanitizeLabel(label);
        _glideFromX = _hotspotX;
        _glideFromY = _hotspotY;
        _glideToX = targetPhysical.X;
        _glideToY = targetPhysical.Y;
        _glideStart = now;
        _glideDuration = duration;
        _gliding = true;
        _hideRequested = false;

        EnsureWindowShown(now);
        _opacity.AnimateTo(1d, now, FadeInSeconds, VisualMath.EaseOutCubic);

        await Task.Delay((int)Math.Round(duration * 1000d), cancellationToken).ConfigureAwait(true);
    }

    public async Task PulseClickAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_logicalVisible)
        {
            return;
        }

        _pulseStart = _clock.Elapsed.TotalSeconds;
        HookRendering();
        _lastFrameTime = _pulseStart;

        await Task.Delay((int)Math.Round(PulseSeconds * 1000d), cancellationToken).ConfigureAwait(true);
    }

    public void SetLabel(string? label)
    {
        _label = SanitizeLabel(label);
        if (_logicalVisible)
        {
            HookRendering();
        }
    }

    void ICursorOverlay.Hide()
    {
        if (!_logicalVisible && !_hideRequested)
        {
            return;
        }

        _logicalVisible = false;
        _gliding = false;
        _pulseStart = double.NegativeInfinity;
        _hideRequested = true;

        if (!base.IsVisible)
        {
            FinishHide();
            return;
        }

        var now = _clock.Elapsed.TotalSeconds;
        _opacity.AnimateTo(0d, now, FadeOutSeconds, VisualMath.EaseInOutCubic);
        HookRendering();
    }

    public void HideImmediately()
    {
        _logicalVisible = false;
        _hideRequested = false;
        _gliding = false;
        _pulseStart = double.NegativeInfinity;
        _label = null;
        _opacity.Snap(0d);
        UnhookRendering();
        _surface.Clear();

        if (base.IsVisible)
        {
            Hide();
        }

        _boundsValid = false;
    }

    private static double ClampGlideSeconds(TimeSpan? glideDuration)
    {
        var seconds = glideDuration?.TotalSeconds ?? DefaultGlideSeconds;
        return Math.Clamp(seconds, MinGlideSeconds, MaxGlideSeconds);
    }

    private static string? SanitizeLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return null;
        }

        var words = label.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return null;
        }

        var shortLabel = string.Join(' ', words.Take(2));
        if (shortLabel.Length > MaxLabelCharacters)
        {
            shortLabel = shortLabel[..(MaxLabelCharacters - 1)].TrimEnd() + "…";
        }

        return shortLabel;
    }

    private void EnsureWindowShown(double now)
    {
        if (!base.IsVisible)
        {
            _surface.Clear();
            _opacity.Snap(0d);
            _lastFrameTime = now;
            Show();
            WindowPlacement.MakeClickThroughOverlay(WindowPlacement.GetHandle(this));
        }

        _boundsValid = false;
        HookRendering();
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

        UpdateHotspot(now);

        if (!_hideRequested || _opacity.ValueAt(now) > 0.0005d)
        {
            RenderFrame(now, delta);
        }

        if (_hideRequested && !_opacity.IsAnimating(now))
        {
            FinishHide();
        }
    }

    private void UpdateHotspot(double now)
    {
        if (!_gliding)
        {
            return;
        }

        var t = Math.Clamp((now - _glideStart) / _glideDuration, 0d, 1d);
        var eased = VisualMath.EaseInOutCubic(t);
        _hotspotX = _glideFromX + (_glideToX - _glideFromX) * eased;
        _hotspotY = _glideFromY + (_glideToY - _glideFromY) * eased;

        if (t >= 1d)
        {
            _hotspotX = _glideToX;
            _hotspotY = _glideToY;
            _gliding = false;
        }
    }

    private void RenderFrame(double now, double delta)
    {
        UpdateWindowPosition();

        var hotspot = new Point(OverlayTheme.CursorHotspotX, OverlayTheme.CursorHotspotY);
        var opacity = Math.Clamp(_opacity.ValueAt(now), 0d, 1d);
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (pixelsPerDip <= 0d || double.IsNaN(pixelsPerDip))
        {
            pixelsPerDip = 1d;
        }

        using var dc = _surface.BeginDraw();
        dc.PushOpacity(opacity);

        DrawArrow(dc, hotspot);
        DrawMiniPill(dc, hotspot, now, delta, pixelsPerDip);
        DrawPulseRing(dc, hotspot, now);

        dc.Pop();
    }

    private void UpdateWindowPosition()
    {
        var hwnd = WindowPlacement.GetHandle(this);
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        var hotspotPhysical = new ScreenPoint((int)Math.Round(_hotspotX), (int)Math.Round(_hotspotY));
        var monitor = MonitorService.GetMonitorForPoint(hotspotPhysical);
        var bounds = OverlayPlacementMath.CursorWindowBounds(
            hotspotPhysical,
            monitor,
            OverlayTheme.CursorCanvasWidth,
            OverlayTheme.CursorCanvasHeight,
            OverlayTheme.CursorHotspotX,
            OverlayTheme.CursorHotspotY);

        if (_boundsValid &&
            bounds.X == _lastWindowX && bounds.Y == _lastWindowY &&
            bounds.Width == _lastWindowWidth && bounds.Height == _lastWindowHeight)
        {
            return;
        }

        WindowPlacement.SetPhysicalBounds(hwnd, bounds.X, bounds.Y, bounds.Width, bounds.Height, topmost: true, noActivate: true);

        _lastWindowX = bounds.X;
        _lastWindowY = bounds.Y;
        _lastWindowWidth = bounds.Width;
        _lastWindowHeight = bounds.Height;
        _boundsValid = true;
    }

    private void DrawArrow(DrawingContext dc, Point hotspot)
    {
        dc.PushTransform(new TranslateTransform(hotspot.X, hotspot.Y));

        // Subtle shadow so the arrow stays readable on light backgrounds.
        dc.PushOpacity(0.38d);
        dc.PushTransform(new TranslateTransform(1.0d, 1.5d));
        dc.DrawGeometry(OverlayTheme.BlackBrushFromAlpha(255), null, _arrowGeometry);
        dc.Pop();
        dc.Pop();

        dc.DrawGeometry(OverlayTheme.CursorFillBrush, OverlayTheme.CursorOutlinePen, _arrowGeometry);
        dc.Pop();
    }

    private void DrawMiniPill(DrawingContext dc, Point hotspot, double now, double delta, double pixelsPerDip)
    {
        var hasLabel = !string.IsNullOrEmpty(_label);
        FormattedText? labelText = null;
        const double pillHeight = OverlayTheme.MiniPillHeight;
        var pillWidth = OverlayTheme.MiniPillWidth;
        const double gridWidthWithLabel = 22d;
        const double leftPaddingWithLabel = 10d;
        const double gapAfterGrid = 6d;
        const double rightPaddingWithLabel = 11d;

        if (hasLabel)
        {
            labelText = CreateLabelText(_label!, pixelsPerDip);
            pillWidth = Math.Ceiling(
                leftPaddingWithLabel + gridWidthWithLabel + gapAfterGrid +
                labelText.WidthIncludingTrailingWhitespace + rightPaddingWithLabel);
        }

        var pillRect = new Rect(
            hotspot.X + OverlayTheme.MiniPillOffsetX,
            hotspot.Y + OverlayTheme.MiniPillOffsetY,
            pillWidth,
            pillHeight);
        var radius = pillHeight / 2d;

        PillDrawing.DrawSoftShadow(dc, pillRect, radius, layers: 7, maxSpread: 5d, yOffset: 2d, alphaPerLayer: 7);
        PillDrawing.DrawPillBody(dc, pillRect, radius, withShadow: false);

        double gridLeft;
        double gridTop;
        double gridWidth;
        double gridHeight;
        double baseDotRadius;

        if (hasLabel)
        {
            gridLeft = pillRect.X + leftPaddingWithLabel;
            gridTop = pillRect.Y + 5d;
            gridWidth = gridWidthWithLabel;
            gridHeight = 8d;
            baseDotRadius = 0.58d;
        }
        else
        {
            gridLeft = pillRect.X + 6.5d;
            gridTop = pillRect.Y + 4.5d;
            gridWidth = 33d;
            gridHeight = 9d;
            baseDotRadius = 0.70d;
        }

        // The mini matrix uses the same sine-wave engine with a deliberately restrained amplitude.
        var targetAmplitude = 0.22f + 0.56f * _mockAudio.GetLevel(now);
        var smoothing = 1d - Math.Exp(-delta / 0.07d);
        _smoothedAmplitude += (float)((targetAmplitude - _smoothedAmplitude) * smoothing);
        var frame = LedMatrixEngine.ComputeFrame(
            AgentVisualState.Active,
            now,
            _smoothedAmplitude,
            LedMatrixEngine.MiniColumns,
            LedMatrixEngine.MiniRows);

        const int columns = LedMatrixEngine.MiniColumns;
        const int rows = LedMatrixEngine.MiniRows;
        var stepX = gridWidth / (columns - 1);
        var stepY = gridHeight / (rows - 1);

        for (var row = 0; row < rows; row++)
        {
            var y = gridTop + row * stepY;
            for (var col = 0; col < columns; col++)
            {
                var intensity = frame[row * columns + col] * 0.84f;
                var x = gridLeft + col * stepX;
                var coreRadius = baseDotRadius + 0.06d * intensity;
                var glowRadius = coreRadius * (1.65d + 0.85d * intensity);
                PillDrawing.DrawDot(dc, new Point(x, y), coreRadius, glowRadius, intensity);
            }
        }

        if (labelText is not null)
        {
            var textX = gridLeft + gridWidth + gapAfterGrid;
            var textY = pillRect.Y + (pillRect.Height - labelText.Height) / 2d;
            dc.DrawText(labelText, new Point(textX, textY));
        }
    }

    private void DrawPulseRing(DrawingContext dc, Point hotspot, double now)
    {
        var progress = (now - _pulseStart) / PulseSeconds;
        if (progress < 0d || progress >= 1d)
        {
            return;
        }

        var eased = VisualMath.EaseOutCubic(progress);
        var radius = 4.5d + 20d * eased;
        var alpha = Math.Pow(1d - progress, 1.7d) * 0.92d;
        var thickness = 1.6d - 0.7d * eased;

        var ringBrush = OverlayTheme.WhiteBrushFromUnit(alpha);
        var ringPen = new Pen(ringBrush, thickness);
        ringPen.Freeze();
        dc.DrawEllipse(null, ringPen, hotspot, radius, radius);

        var flash = Math.Pow(1d - progress, 3d) * 0.8d;
        dc.DrawEllipse(OverlayTheme.WhiteBrushFromUnit(flash), null, hotspot, 1.6d, 1.6d);
    }

    private static FormattedText CreateLabelText(string label, double pixelsPerDip)
    {
        return new FormattedText(
            label,
            GermanCulture,
            FlowDirection.LeftToRight,
            LabelTypeface,
            10.5d,
            OverlayTheme.TextBrush,
            pixelsPerDip)
        {
            TextAlignment = TextAlignment.Left
        };
    }

    private static StreamGeometry CreateArrowGeometry()
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(0d, 0d), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(0d, 16.5d), true, false);
            ctx.LineTo(new Point(4.0d, 12.9d), true, false);
            ctx.LineTo(new Point(6.8d, 19.3d), true, false);
            ctx.LineTo(new Point(9.4d, 18.1d), true, false);
            ctx.LineTo(new Point(6.6d, 11.9d), true, false);
            ctx.LineTo(new Point(12.0d, 11.9d), true, false);
        }

        geometry.Freeze();
        return geometry;
    }

    private void FinishHide()
    {
        _hideRequested = false;
        _logicalVisible = false;
        _gliding = false;
        _pulseStart = double.NegativeInfinity;
        _label = null;
        _opacity.Snap(0d);
        UnhookRendering();
        _surface.Clear();

        if (base.IsVisible)
        {
            Hide();
        }

        _boundsValid = false;
    }
}
