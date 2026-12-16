using Brightstar.Core.Models;
using Brightstar.Core.Visualization;
using Xunit;

namespace Brightstar.Tests;

public sealed class LedMatrixEngineTests
{
    private const int Cols = LedMatrixEngine.DefaultColumns;
    private const int Rows = LedMatrixEngine.DefaultRows;

    private static float At(float[] frame, int col, int row, int columns = Cols) => frame[row * columns + col];

    [Theory]
    [InlineData(AgentVisualState.Hidden)]
    [InlineData(AgentVisualState.Text)]
    public void HiddenAndText_HaveNoActiveDots(AgentVisualState state)
    {
        var frame = LedMatrixEngine.ComputeFrame(state, 1.23, 0.9f);
        Assert.Equal(Cols * Rows, frame.Length);
        Assert.All(frame, value => Assert.Equal(0f, value));
    }

    [Fact]
    public void InvalidDimensions_Throw()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => LedMatrixEngine.ComputeFrame(AgentVisualState.Active, 0, 1, columns: 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => LedMatrixEngine.ComputeFrame(AgentVisualState.Active, 0, 1, rows: 1));
    }

    [Fact]
    public void Idle_IsABreathingCenterLine_WithFadedEdges()
    {
        // At t = 0 the idle breathing value is 0.68; at t = 0.78125 s it reaches its maximum.
        var low = LedMatrixEngine.ComputeFrame(AgentVisualState.Idle, 0.0);
        var high = LedMatrixEngine.ComputeFrame(AgentVisualState.Idle, 0.78125);

        Assert.All(low, value => Assert.InRange(value, 0f, 1f));
        Assert.All(high, value => Assert.InRange(value, 0f, 1f));

        // Center rows (4 and 5) around the vertical center (4.5) are the bright ones.
        var centerHigh = Math.Max(At(high, 20, 4), At(high, 20, 5));
        var outerHigh = Math.Max(At(high, 20, 0), At(high, 20, 9));
        Assert.True(centerHigh > 0.60f, $"center={centerHigh}");
        Assert.True(outerHigh < 0.01f, $"outer={outerHigh}");
        Assert.True(centerHigh > outerHigh * 50f);

        // Edges fade to inactive; the top row is not lit.
        Assert.Equal(0f, At(high, 0, 4), 5);
        Assert.Equal(0f, At(high, 0, 5), 5);
        Assert.Equal(0f, At(high, Cols - 1, 4), 5);
        Assert.Equal(0f, At(high, Cols - 1, 5), 5);
        Assert.True(At(high, 20, 4) > At(high, 2, 4));

        // Breathing changes brightness over time.
        Assert.True(At(high, 20, 4) > At(low, 20, 4) * 1.25f);
    }

    [Fact]
    public void Working_DiffersFromIdle_AndBreathesFaster()
    {
        // Working (0.58 Hz) is at its peak around t = 0.184 s and at its trough half a period later
        // (t = 1.046 s). Idle (0.32 Hz) moves much less over that same 0.862 s span.
        var start = 0.1841;
        var halfWorkingPeriodLater = 1.0460;

        var workingA = At(LedMatrixEngine.ComputeFrame(AgentVisualState.Working, start), 20, 4);
        var workingB = At(LedMatrixEngine.ComputeFrame(AgentVisualState.Working, halfWorkingPeriodLater), 20, 4);
        var idleA = At(LedMatrixEngine.ComputeFrame(AgentVisualState.Idle, start), 20, 4);
        var idleB = At(LedMatrixEngine.ComputeFrame(AgentVisualState.Idle, halfWorkingPeriodLater), 20, 4);

        Assert.True(Math.Abs(workingA - workingB) > Math.Abs(idleA - idleB) * 2f);
        Assert.NotEqual(
            At(LedMatrixEngine.ComputeFrame(AgentVisualState.Idle, 0.0), 20, 4),
            At(LedMatrixEngine.ComputeFrame(AgentVisualState.Working, 0.0), 20, 4),
            3);
    }

    [Theory]
    [InlineData(10, 4.5f)]
    [InlineData(4, 1.5f)]
    public void WaveEnvelope_PullsAllWavesFlatToTheVerticalCenterAtBothEnds(int rows, float expectedCenter)
    {
        foreach (var time in new[] { 0.0, 0.37, 1.9, 12.4 })
        {
            var left = LedMatrixEngine.ComputeWavePositions(0.0, time, 1f, rows);
            var right = LedMatrixEngine.ComputeWavePositions(1.0, time, 1f, rows);

            Assert.Equal(LedMatrixEngine.WaveCount, left.Length);
            Assert.Equal(LedMatrixEngine.WaveCount, right.Length);
            Assert.All(left, position => Assert.Equal(expectedCenter, position, 5));
            Assert.All(right, position => Assert.Equal(expectedCenter, position, 5));
        }
    }

    [Fact]
    public void Active_HasThreeBoundedWaves_AndFadesLeftAndRightEdges()
    {
        var frame = LedMatrixEngine.ComputeFrame(AgentVisualState.Active, 0.42, 0.85f);

        Assert.All(frame, value => Assert.InRange(value, 0f, 1f));

        // First and last dot columns are faded out completely.
        for (var row = 0; row < Rows; row++)
        {
            Assert.Equal(0f, At(frame, 0, row), 5);
            Assert.Equal(0f, At(frame, Cols - 1, row), 5);
        }

        Assert.Contains(frame, value => value > 0.55f);
        Assert.Contains(frame, value => value < 0.01f);

        // Every wave center stays within the dot row range for normalized amplitudes.
        var min = float.MaxValue;
        var max = float.MinValue;
        for (var i = 0; i <= 50; i++)
        {
            var x = i / 50.0;
            foreach (var position in LedMatrixEngine.ComputeWavePositions(x, 0.8, 1f, Rows))
            {
                min = Math.Min(min, position);
                max = Math.Max(max, position);
            }
        }

        Assert.InRange(min, 0f, Rows - 1f);
        Assert.InRange(max, 0f, Rows - 1f);
    }

    [Fact]
    public void Active_AmplitudeControlsWaveHeight()
    {
        var quiet = LedMatrixEngine.ComputeFrame(AgentVisualState.Active, 0.35, 0.15f);
        var loud = LedMatrixEngine.ComputeFrame(AgentVisualState.Active, 0.35, 1.0f);

        var quietSpread = WeightedVerticalSpread(quiet);
        var loudSpread = WeightedVerticalSpread(loud);

        Assert.True(loudSpread > quietSpread * 1.25f, $"loud={loudSpread}, quiet={quietSpread}");
        Assert.All(loud, value => Assert.InRange(value, 0f, 1f));
    }

    [Fact]
    public void ListeningAndActive_UseTheSameWaveEngine()
    {
        var active = LedMatrixEngine.ComputeFrame(AgentVisualState.Active, 1.2, 0.7f);
        var listening = LedMatrixEngine.ComputeFrame(AgentVisualState.Listening, 1.2, 0.7f);
        Assert.True(LedMatrixEngine.FramesEqual(active, listening));
    }

    [Fact]
    public void InvalidAmplitudeValues_AreSanitized()
    {
        foreach (var bad in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, -5f, 42f })
        {
            var frame = LedMatrixEngine.ComputeFrame(AgentVisualState.Active, 0.4, bad);
            Assert.All(frame, value => Assert.InRange(value, 0f, 1f));
        }
    }

    [Fact]
    public void CombineGaussianContributions_AddsSoftGlowOnOverlap_AndClampsToWhite()
    {
        var single = LedMatrixEngine.CombineGaussianContributions([0.8f, 0f, 0f]);
        var doubled = LedMatrixEngine.CombineGaussianContributions([0.8f, 0.8f, 0f]);
        var saturated = LedMatrixEngine.CombineGaussianContributions([0.95f, 0.95f, 0.95f]);

        Assert.Equal(0.8f, single, 5);
        Assert.Equal(0.8f + LedMatrixEngine.OverlapGlow * 0.8f, doubled, 5);
        Assert.True(doubled > single);
        Assert.Equal(1f, saturated, 5);
        Assert.Equal(0f, LedMatrixEngine.CombineGaussianContributions([]));
        Assert.Equal(0f, LedMatrixEngine.CombineGaussianContributions([0.8f, 0.4f], edgeFade: 0f));
    }

    [Fact]
    public void EdgeFade_IsZeroAtEnds_OneInTheMiddle_AndSoftInBetween()
    {
        Assert.Equal(0f, LedMatrixEngine.EdgeFade(0f), 6);
        Assert.Equal(0f, LedMatrixEngine.EdgeFade(1f), 6);
        Assert.Equal(1f, LedMatrixEngine.EdgeFade(0.5f), 6);

        var soft = LedMatrixEngine.EdgeFade(0.05f);
        Assert.InRange(soft, 0.05f, 0.95f);

        // Smooth, monotonic rise on the left edge.
        Assert.True(LedMatrixEngine.EdgeFade(0.03f) < soft);
        Assert.True(soft < LedMatrixEngine.EdgeFade(0.08f));
    }

    [Fact]
    public void MiniMatrix_UsesSameEngineIn12By4()
    {
        var frame = LedMatrixEngine.ComputeFrame(
            AgentVisualState.Active,
            0.6,
            0.8f,
            LedMatrixEngine.MiniColumns,
            LedMatrixEngine.MiniRows);

        Assert.Equal(12 * 4, frame.Length);
        Assert.All(frame, value => Assert.InRange(value, 0f, 1f));
        Assert.Contains(frame, value => value > 0.4f);

        // Mini edges are flat at row center 1.5.
        var edge = LedMatrixEngine.ComputeWavePositions(0.0, 0.6, 0.8f, LedMatrixEngine.MiniRows);
        Assert.All(edge, position => Assert.Equal(1.5f, position, 5));

        var idle = LedMatrixEngine.ComputeFrame(AgentVisualState.Idle, 0.78125, 0f, 12, 4);
        Assert.True(idle[1 * 12 + 6] > idle[0 * 12 + 6] * 5f);
        Assert.True(idle[2 * 12 + 6] > idle[3 * 12 + 6] * 5f);
    }

    private static float WeightedVerticalSpread(float[] frame)
    {
        var center = (Rows - 1) / 2f;
        var sum = 0f;
        for (var row = 0; row < Rows; row++)
        {
            var distance = MathF.Abs(row - center);
            for (var col = 0; col < Cols; col++)
            {
                sum += At(frame, col, row) * distance;
            }
        }

        return sum;
    }
}
