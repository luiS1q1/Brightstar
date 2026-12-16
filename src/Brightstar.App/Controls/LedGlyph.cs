using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using Brightstar.App.Overlays;
using Brightstar.Core.Models;
using Brightstar.Core.Visualization;

namespace Brightstar.App.Controls;

/// <summary>Tiny animated 12×4 LED glyph used inside the command palette pill.</summary>
public sealed class LedGlyph : FrameworkElement
{
    private readonly VisualCollection _visuals;
    private readonly DrawingVisual _visual = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private bool _hooked;

    public LedGlyph()
    {
        _visuals = new VisualCollection(this) { _visual };
        IsHitTestVisible = false;
        Focusable = false;

        Loaded += (_, _) =>
        {
            if (IsVisible) Hook();
        };
        Unloaded += (_, _) => Unhook();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) Hook();
            else Unhook();
        };
    }

    protected override int VisualChildrenCount => _visuals.Count;

    protected override Visual GetVisualChild(int index) => _visuals[index];

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 28d : availableSize.Width;
        var height = double.IsInfinity(availableSize.Height) ? 10d : availableSize.Height;
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize) => finalSize;

    private void Hook()
    {
        if (_hooked) return;
        CompositionTarget.Rendering += OnRendering;
        _hooked = true;
    }

    private void Unhook()
    {
        if (!_hooked) return;
        CompositionTarget.Rendering -= OnRendering;
        _hooked = false;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var now = _clock.Elapsed.TotalSeconds;
        var width = ActualWidth > 0d ? ActualWidth : Width;
        var height = ActualHeight > 0d ? ActualHeight : Height;
        if (width <= 0d || height <= 0d || double.IsInfinity(width) || double.IsInfinity(height))
        {
            return;
        }

        using var dc = _visual.RenderOpen();

        var amplitude = 0.42f + 0.18f * (float)(0.5 + 0.5 * Math.Sin(now * 2.1));
        const int columns = LedMatrixEngine.MiniColumns;
        const int rows = LedMatrixEngine.MiniRows;
        var frame = LedMatrixEngine.ComputeFrame(AgentVisualState.Active, now, amplitude, columns, rows);

        var left = 1.0d;
        var top = 1.0d;
        var gridWidth = Math.Max(1d, width - 2.0d);
        var gridHeight = Math.Max(1d, height - 2.0d);
        var stepX = gridWidth / (columns - 1);
        var stepY = gridHeight / (rows - 1);

        for (var row = 0; row < rows; row++)
        {
            var y = top + row * stepY;
            for (var col = 0; col < columns; col++)
            {
                var intensity = frame[row * columns + col];
                var x = left + col * stepX;
                var core = 0.55d + 0.05d * intensity;
                var glow = core * (1.6d + 0.7d * intensity);
                PillDrawing.DrawDot(dc, new Point(x, y), core, glow, intensity);
            }
        }
    }
}
