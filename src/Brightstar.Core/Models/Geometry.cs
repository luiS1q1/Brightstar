namespace Brightstar.Core.Models;

/// <summary>A point in physical screen pixels (virtual-screen coordinates).</summary>
public readonly record struct ScreenPoint(int X, int Y);

/// <summary>A rectangle in physical screen pixels. Right/Bottom are exclusive edges.</summary>
public readonly record struct ScreenRect(int X, int Y, int Width, int Height)
{
    public int Left => X;
    public int Top => Y;
    public int Right => X + Width;
    public int Bottom => Y + Height;

    public bool IsEmpty => Width <= 0 || Height <= 0;

    public bool Contains(ScreenPoint point) =>
        point.X >= Left && point.X < Right && point.Y >= Top && point.Y < Bottom;

    public bool IntersectsWith(ScreenRect other) =>
        !IsEmpty && !other.IsEmpty &&
        Left < other.Right && Right > other.Left &&
        Top < other.Bottom && Bottom > other.Top;
}

/// <summary>Information about one physical monitor in virtual-screen coordinates.</summary>
public sealed record MonitorInfo(
    IntPtr Handle,
    string DeviceName,
    ScreenRect Bounds,
    ScreenRect WorkArea,
    uint Dpi,
    bool IsPrimary)
{
    public double ScaleFactor => Dpi / 96.0;

    public ScreenPoint CenterPhysical => new(Bounds.X + Bounds.Width / 2, Bounds.Y + Bounds.Height / 2);

    public ScreenPoint WorkAreaTopCenterPhysical => new(WorkArea.X + WorkArea.Width / 2, WorkArea.Y);
}
