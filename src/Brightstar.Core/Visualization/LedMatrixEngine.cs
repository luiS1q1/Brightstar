using Brightstar.Core.Models;

namespace Brightstar.Core.Visualization;

/// <summary>
/// Deterministic LED dot-matrix engine shared by the 40×10 top pill and the 12×4 mini cursor pill.
/// Intensities are row-major: index = row * columns + column, values in [0, 1].
/// </summary>
public static class LedMatrixEngine
{
    public const int DefaultColumns = 40;
    public const int DefaultRows = 10;
    public const int MiniColumns = 12;
    public const int MiniRows = 4;
    public const int WaveCount = 3;

    /// <summary>How strongly overlapping waves brighten a dot, beyond the nearest wave.</summary>
    public const float OverlapGlow = 0.22f;

    public const float EdgeFadeStart = 0.02f;
    public const float EdgeFadeEnd = 0.09f;

    private const float WaveSigmaRows = 0.55f;
    private const float CenterLineSigmaRows = 0.62f;
    private const float TwoPi = MathF.PI * 2f;

    /// <summary>Computes one frame of dot brightness for a given visual state.</summary>
    /// <param name="amplitude">Normalized audio amplitude (0..1). Used only by Active and Listening.</param>
    public static float[] ComputeFrame(
        AgentVisualState state,
        double timeSeconds,
        float amplitude = 1f,
        int columns = DefaultColumns,
        int rows = DefaultRows)
    {
        if (columns < 2) throw new ArgumentOutOfRangeException(nameof(columns));
        if (rows < 2) throw new ArgumentOutOfRangeException(nameof(rows));

        var frame = new float[columns * rows];

        switch (state)
        {
            case AgentVisualState.Idle:
            case AgentVisualState.Working:
                FillCenterLine(frame, timeSeconds, state == AgentVisualState.Working, columns, rows);
                break;

            case AgentVisualState.Active:
            case AgentVisualState.Listening:
                FillWaves(frame, timeSeconds, amplitude, columns, rows);
                break;

            // Hidden and Text do not show the matrix; all dots stay inactive.
            default:
                break;
        }

        return frame;
    }

    /// <summary>
    /// Returns the three wave center lines in row coordinates for a normalized x position.
    /// The sin(pi*x)^2 envelope pulls every wave to the vertical center at x = 0 and x = 1.
    /// </summary>
    public static float[] ComputeWavePositions(double x, double timeSeconds, float amplitude, int rows)
    {
        x = Math.Clamp(x, 0.0, 1.0);
        amplitude = SanitizeAmplitude(amplitude);

        var center = (rows - 1) * 0.5f;
        var envelope = MathF.Sin(MathF.PI * (float)x);
        envelope *= envelope;

        // Even at amplitude 0 the waves keep a quiet baseline instead of collapsing completely.
        var effective = 0.22f + 0.78f * amplitude;
        var peakOffsetRows = rows * 0.30f * effective;
        var t = timeSeconds;

        var wave0 = center + envelope * peakOffsetRows * 0.95f * MathF.Sin(TwoPi * 1.15f * (float)x + (float)t * 2.25f);
        var wave1 = center + envelope * peakOffsetRows * 0.78f * MathF.Sin(TwoPi * 1.72f * (float)x - (float)t * 1.55f + 1.9f);
        var wave2 = center + envelope * peakOffsetRows * 0.58f * MathF.Sin(TwoPi * 2.55f * (float)x + (float)t * 1.15f + 3.6f);

        return [wave0, wave1, wave2];
    }

    /// <summary>
    /// Converts Gaussian wave contributions at one dot into final intensity.
    /// The nearest wave dominates. Overlap with other waves adds a soft white glow.
    /// </summary>
    public static float CombineGaussianContributions(ReadOnlySpan<float> contributions, float edgeFade = 1f)
    {
        if (contributions.IsEmpty)
        {
            return 0f;
        }

        float max = 0f;
        float sum = 0f;
        for (var i = 0; i < contributions.Length; i++)
        {
            var value = contributions[i];
            if (value > max) max = value;
            sum += value;
        }

        var combined = max + OverlapGlow * MathF.Max(0f, sum - max);
        return Math.Clamp(combined * Math.Clamp(edgeFade, 0f, 1f), 0f, 1f);
    }

    /// <summary>Soft fade of the left and right edges of the dot grid.</summary>
    public static float EdgeFade(float x)
    {
        var left = SmoothStep(EdgeFadeStart, EdgeFadeEnd, x);
        var right = SmoothStep(EdgeFadeStart, EdgeFadeEnd, 1f - x);
        return left * right;
    }

    /// <summary>Compares two frames to check whether two states differ visibly.</summary>
    public static bool FramesEqual(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length != b.Length) return false;
        for (var i = 0; i < a.Length; i++)
        {
            if (MathF.Abs(a[i] - b[i]) > 1e-6f) return false;
        }

        return true;
    }

    private static void FillCenterLine(float[] frame, double timeSeconds, bool working, int columns, int rows)
    {
        var center = (rows - 1) * 0.5f;
        var t = (float)timeSeconds;

        // Slow, calm breathing. Working is a little faster and slightly more alert.
        var breath = working
            ? 0.74f + 0.26f * MathF.Sin(TwoPi * 0.58f * t + 0.9f)
            : 0.68f + 0.32f * MathF.Sin(TwoPi * 0.32f * t);

        for (var col = 0; col < columns; col++)
        {
            var x = col / (float)(columns - 1);
            var fade = EdgeFade(x);
            var rowLight = fade * breath;

            for (var row = 0; row < rows; row++)
            {
                var d = row - center;
                var g = MathF.Exp(-0.5f * d * d / (CenterLineSigmaRows * CenterLineSigmaRows));
                frame[row * columns + col] = Math.Clamp(g * rowLight, 0f, 1f);
            }
        }
    }

    private static void FillWaves(float[] frame, double timeSeconds, float amplitude, int columns, int rows)
    {
        amplitude = SanitizeAmplitude(amplitude);
        var contribution = new float[WaveCount];

        for (var col = 0; col < columns; col++)
        {
            var x = col / (float)(columns - 1);
            var fade = EdgeFade(x);
            var wavePositions = ComputeWavePositions(x, timeSeconds, amplitude, rows);

            for (var row = 0; row < rows; row++)
            {
                for (var w = 0; w < WaveCount; w++)
                {
                    var d = row - wavePositions[w];
                    contribution[w] = MathF.Exp(-0.5f * d * d / (WaveSigmaRows * WaveSigmaRows));
                }

                // A slightly brighter frame at high amplitude makes the motion feel alive.
                var levelLift = 0.88f + 0.12f * amplitude;
                frame[row * columns + col] = CombineGaussianContributions(contribution, fade * levelLift);
            }
        }
    }

    private static float SanitizeAmplitude(float amplitude)
    {
        if (float.IsNaN(amplitude) || float.IsInfinity(amplitude))
        {
            return 0f;
        }

        return Math.Clamp(amplitude, 0f, 1f);
    }

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
