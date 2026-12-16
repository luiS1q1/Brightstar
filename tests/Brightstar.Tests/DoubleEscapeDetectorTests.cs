using Brightstar.Core.Hotkeys;
using Xunit;

namespace Brightstar.Tests;

public sealed class DoubleEscapeDetectorTests
{
    private const int Esc = DoubleEscapeDetector.VirtualKeyEscape;

    private static void Press(DoubleEscapeDetector detector, int vk, long atMs, ref bool triggered)
    {
        triggered = detector.OnKeyDown(vk, atMs);
        detector.OnKeyUp(vk);
    }

    [Fact]
    public void DefaultWindowIs600Milliseconds()
    {
        var detector = new DoubleEscapeDetector();
        Assert.Equal(600, detector.WindowMs);
    }

    [Fact]
    public void TwoEscapePressesWithin600Ms_TriggerAbort()
    {
        var detector = new DoubleEscapeDetector();
        var triggered = false;

        Press(detector, Esc, 1000, ref triggered);
        Assert.False(triggered);

        Press(detector, Esc, 1599, ref triggered);
        Assert.True(triggered);
    }

    [Fact]
    public void Exactly600Ms_IsStillInsideTheWindow()
    {
        var detector = new DoubleEscapeDetector();
        var triggered = false;

        Press(detector, Esc, 100, ref triggered);
        Press(detector, Esc, 700, ref triggered);

        Assert.True(triggered);
    }

    [Fact]
    public void MoreThan600MsApart_DoesNotTrigger_ButStartsANewWindow()
    {
        var detector = new DoubleEscapeDetector();
        var triggered = false;

        Press(detector, Esc, 0, ref triggered);
        Press(detector, Esc, 601, ref triggered);
        Assert.False(triggered);

        // The second press at 601 becomes the new first press. 1100 is 499 ms later.
        Press(detector, Esc, 1100, ref triggered);
        Assert.True(triggered);
    }

    [Fact]
    public void HoldingEscape_AutoRepeatDoesNotCountAsSecondPress()
    {
        var detector = new DoubleEscapeDetector();

        Assert.False(detector.OnKeyDown(Esc, 0));
        Assert.False(detector.OnKeyDown(Esc, 100)); // auto-repeat while still held
        Assert.False(detector.OnKeyDown(Esc, 200));
        detector.OnKeyUp(Esc);

        // First real release + second physical press within 600 ms of the first press.
        Assert.True(detector.OnKeyDown(Esc, 350));
    }

    [Fact]
    public void AfterTrigger_AutoRepeatAndNextPressDoNotDoubleFire()
    {
        var detector = new DoubleEscapeDetector();

        Assert.False(detector.OnKeyDown(Esc, 0));
        detector.OnKeyUp(Esc);
        Assert.True(detector.OnKeyDown(Esc, 200));

        // Still held after triggering: repeats are ignored.
        Assert.False(detector.OnKeyDown(Esc, 250));
        detector.OnKeyUp(Esc);

        // New chain starts, so the next quick press is only the first press again.
        Assert.False(detector.OnKeyDown(Esc, 400));
        detector.OnKeyUp(Esc);
        Assert.False(detector.OnKeyDown(Esc, 1100)); // 700 ms later > 600 ms
    }

    [Fact]
    public void OtherKeys_DoNotAffectTheEscapeSequence()
    {
        var detector = new DoubleEscapeDetector();

        Assert.False(detector.OnKeyDown(0x41, 0));
        Assert.False(detector.OnKeyDown(0x5A, 50));
        detector.OnKeyUp(0x41);
        detector.OnKeyUp(0x5A);

        Assert.False(detector.OnKeyDown(Esc, 100));
        Assert.False(detector.OnKeyDown(0x41, 150));
        detector.OnKeyUp(Esc);
        Assert.True(detector.OnKeyDown(Esc, 300));
    }

    [Fact]
    public void Reset_ClearsPendingFirstPress()
    {
        var detector = new DoubleEscapeDetector();

        Assert.False(detector.OnKeyDown(Esc, 0));
        detector.OnKeyUp(Esc);
        detector.Reset();

        Assert.False(detector.OnKeyDown(Esc, 100));
    }

    [Fact]
    public void CustomWindow_IsRespected()
    {
        var detector = new DoubleEscapeDetector(windowMs: 100);
        var triggered = false;

        Press(detector, Esc, 0, ref triggered);
        Press(detector, Esc, 101, ref triggered);
        Assert.False(triggered);

        Press(detector, Esc, 190, ref triggered);
        Assert.True(triggered);
    }

    [Fact]
    public void NonPositiveWindow_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DoubleEscapeDetector(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DoubleEscapeDetector(-5));
    }
}
