using System.Windows;
using System.Windows.Media;

namespace Brightstar.App.Overlays;

/// <summary>Minimal FrameworkElement host for one DrawingVisual that is redrawn every frame.</summary>
internal sealed class OverlayRenderSurface : FrameworkElement
{
    private readonly VisualCollection _visuals;
    private readonly DrawingVisual _visual = new();

    public OverlayRenderSurface()
    {
        _visuals = new VisualCollection(this) { _visual };
        IsHitTestVisible = false;
        Focusable = false;
        ClipToBounds = false;
    }

    public DrawingContext BeginDraw() => _visual.RenderOpen();

    public void Clear()
    {
        using var dc = _visual.RenderOpen();
    }

    protected override int VisualChildrenCount => _visuals.Count;

    protected override Visual GetVisualChild(int index) => _visuals[index];

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 0d : availableSize.Width;
        var height = double.IsInfinity(availableSize.Height) ? 0d : availableSize.Height;
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize) => finalSize;
}
