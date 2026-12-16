using Brightstar.Core.Models;

namespace Brightstar.Core.Audio;

/// <summary>Deterministic synthetic microphone level used in Milestone 1 and preview mode.</summary>
public sealed class MockAudioLevelSource : IAudioLevelSource
{
    public string SourceName => "Mock-Amplitude";

    public bool IsMock => true;

    public float GetLevel(double timeSeconds)
    {
        var t = timeSeconds;

        // Syllable-like bursts: a slow carrier, a faster tremor and a third harmonic.
        var slow = 0.5 + 0.5 * Math.Sin(t * 2.35);
        var mid = 0.5 + 0.5 * Math.Sin(t * 5.1 + 1.2);
        var fast = 0.5 + 0.5 * Math.Sin(t * 9.7 + 0.4);

        var envelope = Math.Pow(slow, 0.65) * (0.72 + 0.28 * Math.Pow(mid, 0.8));
        var detail = 0.82 + 0.18 * fast;

        // Short pauses make the wave feel like natural speech, not a constant hum.
        var pause = SmoothPulse(t, period: 5.6, start: 1.9, length: 0.65, ramp: 0.25);
        var level = envelope * detail * (1.0 - 0.86 * pause);

        return (float)Math.Clamp(0.08 + 0.92 * level, 0d, 1d);
    }

    private static double SmoothPulse(double t, double period, double start, double length, double ramp)
    {
        var phase = (t - start) % period;
        if (phase < 0) phase += period;
        if (phase >= length) return 0;

        var fadeIn = Math.Clamp(phase / ramp, 0, 1);
        var fadeOut = Math.Clamp((length - phase) / ramp, 0, 1);
        var edge = Math.Min(fadeIn, fadeOut);
        return edge * edge * (3 - 2 * edge);
    }
}
