namespace Brightstar.App.Overlays;

internal static class VisualMath
{
    public static double EaseOutCubic(double t)
    {
        t = Math.Clamp(t, 0d, 1d);
        var u = 1d - t;
        return 1d - u * u * u;
    }

    public static double EaseInOutCubic(double t)
    {
        t = Math.Clamp(t, 0d, 1d);
        return t < 0.5
            ? 4d * t * t * t
            : 1d - Math.Pow(-2d * t + 2d, 3d) / 2d;
    }

    public static double EaseOutQuint(double t)
    {
        t = Math.Clamp(t, 0d, 1d);
        var u = 1d - t;
        return 1d - u * u * u * u * u;
    }
}

/// <summary>A single animated value driven by the shared 60 fps rendering clock.</summary>
internal sealed class AnimatedScalar
{
    private double _from;
    private double _to;
    private double _start;
    private double _duration;
    private Func<double, double> _ease = VisualMath.EaseOutCubic;

    public AnimatedScalar(double value = 0d)
    {
        Snap(value);
    }

    public double Target => _to;

    public double ValueAt(double now)
    {
        if (_duration <= 0d)
        {
            return _to;
        }

        var t = Math.Clamp((now - _start) / _duration, 0d, 1d);
        return _from + (_to - _from) * _ease(t);
    }

    public bool IsAnimating(double now) => _duration > 0d && now < _start + _duration;

    public void AnimateTo(double target, double now, double durationSeconds, Func<double, double>? ease = null)
    {
        if (durationSeconds <= 0d)
        {
            Snap(target);
            return;
        }

        _from = ValueAt(now);
        _to = target;
        _start = now;
        _duration = durationSeconds;
        _ease = ease ?? VisualMath.EaseOutCubic;
    }

    public void Snap(double value)
    {
        _from = value;
        _to = value;
        _start = 0d;
        _duration = 0d;
        _ease = VisualMath.EaseOutCubic;
    }
}
