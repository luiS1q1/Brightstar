using Brightstar.Core.Click;
using Brightstar.Core.Models;
using Xunit;

namespace Brightstar.Tests;

public sealed class ClickEngineTests
{
    private static readonly ScreenRect Qhd = new(0, 0, 2000, 1000);

    private static (ClickEngine Engine, FakeScreenCaptureService Capture, FakeUiAutomationService Uia, FakeInputEngine Input, FakeOverlayService Overlays, FakeCursorOverlay Cursor, FakeGrounder Grounder, FakeDecisionProvider Decision)
        Create(ClickEngineOptions? options = null, ScreenFrame? frame = null, ClickDebugLog? debugLog = null, Func<ScreenPoint>? cursorPosition = null)
    {
        var capture = new FakeScreenCaptureService(frame ?? FakeScreenCaptureService.CreateFrame(Qhd));
        var uia = new FakeUiAutomationService();
        var input = new FakeInputEngine();
        var cursor = new FakeCursorOverlay();
        var overlays = new FakeOverlayService(cursor);
        var grounder = new FakeGrounder();
        var decision = new FakeDecisionProvider();
        var engine = new ClickEngine(
            capture,
            uia,
            input,
            overlays,
            grounder,
            decision,
            options ?? new ClickEngineOptions { VerifyDelayMs = 0 },
            debugLog,
            cursorPosition ?? (() => new ScreenPoint(5, 5)));
        return (engine, capture, uia, input, overlays, cursor, grounder, decision);
    }

    [Fact]
    public async Task ClickAsync_UiaIdHit_ClicksCenterImmediatelyWithoutGrounder()
    {
        var (engine, capture, uia, input, _, _, grounder, decision) = Create();
        uia.Elements = [new UiElementInfo(2, "Button", "Speichern", new ScreenRect(100, 200, 80, 40))];

        var outcome = await engine.ClickAsync(new ClickRequest("Speichern", ElementId: 2, UiElements: uia.Elements));

        Assert.True(outcome.Success);
        Assert.Equal(ClickStage.Uia, outcome.Stage);
        Assert.Equal(new ScreenPoint(140, 220), outcome.Point);
        Assert.Equal(new[] { new ScreenPoint(140, 220) }, input.Clicks);
        Assert.Empty(grounder.Requests);
        Assert.Empty(decision.Requests);
        Assert.Equal(0, capture.CaptureCount);
        Assert.True(outcome.LatencyMilliseconds < 50);
    }

    [Fact]
    public async Task ClickAsync_UniqueNameMatch_UsesUiaStage()
    {
        var (engine, _, uia, input, _, cursor, grounder, _) = Create();
        var elements = new[]
        {
            new UiElementInfo(1, "Button", "Speichern", new ScreenRect(10, 20, 100, 30)),
            new UiElementInfo(2, "Edit", "Name", new ScreenRect(200, 20, 120, 30))
        };

        var outcome = await engine.ClickAsync(new ClickRequest("Speichern", UiElements: elements));

        Assert.True(outcome.Success);
        Assert.Equal(ClickStage.Uia, outcome.Stage);
        Assert.Equal(new ScreenPoint(60, 35), outcome.Point);
        Assert.Single(input.Clicks);
        Assert.Empty(grounder.Requests);
    }

    [Fact]
    public async Task ClickAsync_UiaStage_ShowsCursorGlideAndPulseAndHidesCursor()
    {
        var (engine, _, uia, input, _, cursor, grounder, _) = Create();
        var elements = new[]
        {
            new UiElementInfo(1, "Button", "Speichern", new ScreenRect(10, 20, 100, 30))
        };

        var outcome = await engine.ClickAsync(new ClickRequest("Speichern", UiElements: elements));

        Assert.True(outcome.Success);
        Assert.Equal(ClickStage.Uia, outcome.Stage);
        var show = Assert.Single(cursor.Shows);
        Assert.Equal(new ScreenPoint(5, 5), show.Start);
        Assert.Equal(new ScreenPoint(60, 35), show.Target);
        Assert.Equal("Klicke…", show.Label);
        var glide = Assert.Single(cursor.ShowGlideDurations);
        Assert.NotNull(glide);
        Assert.InRange(glide!.Value.TotalMilliseconds, 120, 150);
        Assert.Equal(1, cursor.Pulses);
        Assert.True(cursor.Hides >= 1);
        Assert.False(cursor.IsVisible);
        Assert.Single(input.Clicks);
        Assert.Empty(grounder.Requests);
    }

    [Fact]
    public async Task ClickAsync_UiaStage_DryRun_ShowsCursorAndPulseButSendsNoClick()
    {
        var options = new ClickEngineOptions { DryRun = true };
        var (engine, _, _, input, _, cursor, _, _) = Create(options);
        var elements = new[]
        {
            new UiElementInfo(1, "Button", "OK", new ScreenRect(100, 100, 40, 20))
        };

        var outcome = await engine.ClickAsync(new ClickRequest("OK", ElementId: 1, Kind: ClickKind.Right, UiElements: elements));

        Assert.True(outcome.Success);
        Assert.Equal(ClickStage.Uia, outcome.Stage);
        Assert.Equal(new ScreenPoint(120, 110), outcome.Point);
        Assert.Empty(input.Clicks);
        Assert.Empty(input.RightClicks);
        var show = Assert.Single(cursor.Shows);
        Assert.Equal(new ScreenPoint(120, 110), show.Target);
        Assert.Equal(1, cursor.Pulses);
        Assert.True(cursor.Hides >= 1);
        Assert.False(cursor.IsVisible);
    }

    [Fact]
    public async Task ClickAsync_TypeAndNameTokens_MatchUniqueElement()
    {
        var (engine, _, _, input, _, _, grounder, _) = Create();
        var elements = new[]
        {
            new UiElementInfo(1, "Button", "Speichern", new ScreenRect(0, 0, 40, 20)),
            new UiElementInfo(2, "Edit", "Speichern unter", new ScreenRect(0, 30, 40, 20))
        };

        var outcome = await engine.ClickAsync(new ClickRequest("Button Speichern", UiElements: elements));

        Assert.Equal(ClickStage.Uia, outcome.Stage);
        Assert.Equal(new ScreenPoint(20, 10), outcome.Point);
        Assert.Single(input.Clicks);
        Assert.Empty(grounder.Requests);
    }

    [Fact]
    public async Task ClickAsync_AmbiguousName_FallsBackToVisualGroundingAndVerifies()
    {
        var frame = FakeScreenCaptureService.CreateFrame(new ScreenRect(0, 0, 2560, 1440));
        var (engine, capture, uia, input, _, cursor, grounder, decision) = Create(frame: frame);
        var elements = new[]
        {
            new UiElementInfo(1, "Button", "Speichern", new ScreenRect(0, 0, 10, 10)),
            new UiElementInfo(2, "Button", "Speichern", new ScreenRect(20, 0, 10, 10))
        };
        grounder.Enqueue(new GroundingResult(true, 500, 500));
        decision.Enqueue(0.92);

        var outcome = await engine.ClickAsync(new ClickRequest("Speichern", UiElements: elements));

        Assert.True(outcome.Success);
        Assert.Equal(ClickStage.Visual, outcome.Stage);
        Assert.Equal(new ScreenPoint(1280, 720), outcome.Point);
        Assert.Equal(0.92, outcome.VerifyScore);
        Assert.Equal(0, outcome.Retries);
        Assert.Equal(new[] { new ScreenPoint(1280, 720) }, input.Clicks);
        var request = Assert.Single(grounder.Requests);
        Assert.Equal("Speichern", request.TargetDescription);
        Assert.Null(request.PreviousFailureHint);
        var show = Assert.Single(cursor.Shows);
        Assert.Equal(new ScreenPoint(5, 5), show.Start);
        Assert.Equal(new ScreenPoint(1280, 720), show.Target);
        Assert.Equal("Klicke…", show.Label);
        Assert.Equal(1, cursor.Pulses);
        Assert.True(cursor.Hides >= 1);
        Assert.Single(decision.Requests);
        Assert.Equal(2, capture.CaptureCount); // before + after
    }

    [Fact]
    public async Task ClickAsync_VerifyBelowThreshold_RetriesOnceWithFreshFrameAndFailureHint()
    {
        var (engine, capture, _, input, _, cursor, grounder, decision) = Create();
        grounder.Enqueue(new GroundingResult(true, 100, 100), new GroundingResult(true, 200, 200));
        decision.Enqueue(0.2, 0.9);

        var outcome = await engine.ClickAsync(new ClickRequest("Weiter", UiElements: []));

        Assert.True(outcome.Success);
        Assert.Equal(ClickStage.Visual, outcome.Stage);
        Assert.Equal(1, outcome.Retries);
        Assert.Equal(0.9, outcome.VerifyScore);
        Assert.Equal(new ScreenPoint(400, 200), outcome.Point);
        Assert.Equal(2, grounder.Requests.Count);
        Assert.Null(grounder.Requests[0].PreviousFailureHint);
        Assert.NotNull(grounder.Requests[1].PreviousFailureHint);
        Assert.Contains("(100, 100)", grounder.Requests[1].PreviousFailureHint);
        Assert.Contains("keinen sichtbaren Effekt", grounder.Requests[1].PreviousFailureHint);
        Assert.Equal(new[] { new ScreenPoint(200, 100), new ScreenPoint(400, 200) }, input.Clicks);
        Assert.Equal(4, capture.CaptureCount); // before + after for both attempts
        Assert.Single(cursor.Shows);
        var move = Assert.Single(cursor.Moves);
        Assert.Equal(new ScreenPoint(400, 200), move.Target);
        Assert.Equal("Nochmal…", move.Label);
        Assert.Equal(2, cursor.Pulses);
        Assert.Equal(2, decision.Requests.Count);
    }

    [Fact]
    public async Task ClickAsync_VerifyFailsTwice_StopsAfterOneRetryAndReturnsMessage()
    {
        var (engine, capture, _, input, _, cursor, grounder, decision) = Create();
        grounder.Enqueue(new GroundingResult(true, 100, 100), new GroundingResult(true, 200, 200));
        decision.Enqueue(0.1, 0.3);

        var outcome = await engine.ClickAsync(new ClickRequest("Weiter", UiElements: []));

        Assert.False(outcome.Success);
        Assert.Equal(ClickStage.Visual, outcome.Stage);
        Assert.Equal(1, outcome.Retries);
        Assert.Equal(0.3, outcome.VerifyScore);
        Assert.Equal("Klick hatte keine sichtbare Wirkung. Ich habe abgebrochen.", outcome.Message);
        Assert.Equal(2, grounder.Requests.Count); // initial + exactly one retry
        Assert.Equal(2, input.Clicks.Count);
        Assert.Equal(4, capture.CaptureCount);
        Assert.Equal(2, decision.Requests.Count);
        Assert.True(cursor.Hides >= 1);
    }

    [Fact]
    public async Task ClickAsync_VerifyScoreExactlyAtThreshold_CountsAsSuccess()
    {
        var (engine, _, _, _, _, _, grounder, decision) = Create();
        grounder.Enqueue(new GroundingResult(true, 500, 500));
        decision.Enqueue(0.5);

        var outcome = await engine.ClickAsync(new ClickRequest("Weiter", UiElements: []));

        Assert.True(outcome.Success);
        Assert.Equal(0, outcome.Retries);
        Assert.Equal(0.5, outcome.VerifyScore);
        Assert.Single(grounder.Requests);
        Assert.Single(decision.Requests);
    }

    [Fact]
    public async Task ClickAsync_DryRun_ShowsCursorAndPulseButSendsNoClickOrVerify()
    {
        var options = new ClickEngineOptions { DryRun = true, VerifyDelayMs = 0 };
        var (engine, capture, _, input, _, cursor, grounder, decision) = Create(options);
        grounder.Enqueue(new GroundingResult(true, 500, 500));

        var outcome = await engine.ClickAsync(new ClickRequest("Weiter", UiElements: []));

        Assert.True(outcome.Success);
        Assert.Equal(ClickStage.Visual, outcome.Stage);
        Assert.Empty(input.Clicks);
        Assert.Empty(decision.Requests);
        Assert.Equal(1, cursor.Pulses);
        Assert.Single(cursor.Shows);
        Assert.Equal(1, capture.CaptureCount);
    }

    [Fact]
    public async Task ClickAsync_VerifyDisabled_SkipsDecisionStage()
    {
        var options = new ClickEngineOptions { VerifyVisualClicks = false, VerifyDelayMs = 0 };
        var (engine, capture, _, input, _, _, grounder, decision) = Create(options);
        grounder.Enqueue(new GroundingResult(true, 500, 500));

        var outcome = await engine.ClickAsync(new ClickRequest("Weiter", UiElements: []));

        Assert.True(outcome.Success);
        Assert.Null(outcome.VerifyScore);
        Assert.Empty(decision.Requests);
        Assert.Equal(1, capture.CaptureCount);
        Assert.Single(input.Clicks);
    }

    [Fact]
    public async Task ClickAsync_GrounderNotFound_ReturnsGermanFailureMessage()
    {
        var (engine, capture, _, input, _, cursor, grounder, decision) = Create();
        grounder.Enqueue(new GroundingResult(false, 0, 0));

        var outcome = await engine.ClickAsync(new ClickRequest("Unbekanntes Ziel", UiElements: []));

        Assert.False(outcome.Success);
        Assert.Equal(ClickStage.Visual, outcome.Stage);
        Assert.Contains("Ziel nicht gefunden", outcome.Message);
        Assert.Empty(input.Clicks);
        Assert.Empty(decision.Requests);
        Assert.Equal(1, capture.CaptureCount);
        Assert.True(cursor.Hides >= 1);
    }

    [Fact]
    public async Task ClickAsync_GrounderNotFound_UsesPlannerCoordinateHint()
    {
        var (engine, _, _, input, _, _, grounder, decision) = Create();
        grounder.Enqueue(new GroundingResult(false, 0, 0));
        decision.Enqueue(0.8);

        var outcome = await engine.ClickAsync(new ClickRequest("Weiter", NormalizedX: 250, NormalizedY: 500, UiElements: []));

        Assert.True(outcome.Success);
        Assert.Equal(new ScreenPoint(500, 500), outcome.Point);
        Assert.Single(input.Clicks);
    }

    [Fact]
    public async Task ClickAsync_MissingElementIdWithoutLabel_ReturnsFailure()
    {
        var (engine, capture, _, input, _, _, grounder, _) = Create();
        var elements = new[] { new UiElementInfo(1, "Button", "A", new ScreenRect(0, 0, 10, 10)) };

        var outcome = await engine.ClickAsync(new ClickRequest(string.Empty, ElementId: 99, UiElements: elements));

        Assert.False(outcome.Success);
        Assert.Contains("#99", outcome.Message);
        Assert.Empty(grounder.Requests);
        Assert.Empty(input.Clicks);
        Assert.Equal(0, capture.CaptureCount);
    }

    [Fact]
    public async Task ClickAsync_MissingElementIdWithLabel_FallsBackToGrounderWithLabel()
    {
        var (engine, capture, uia, _, _, _, grounder, decision) = Create();
        grounder.Enqueue(new GroundingResult(true, 250, 250));
        decision.Enqueue(0.8);
        uia.Elements = [new UiElementInfo(1, "Button", "Andere", new ScreenRect(0, 0, 10, 10))];

        var outcome = await engine.ClickAsync(new ClickRequest("Schließen", ElementId: 99, UiElements: uia.Elements));

        Assert.True(outcome.Success);
        Assert.Equal(ClickStage.Visual, outcome.Stage);
        Assert.Equal("Schließen", grounder.Requests[0].TargetDescription);
        Assert.Equal(2, capture.CaptureCount);
    }

    [Fact]
    public async Task ClickAsync_DoubleClick_UsesDoubleClickInput()
    {
        var (engine, _, _, input, _, _, _, _) = Create();
        var elements = new[] { new UiElementInfo(1, "ListItem", "Datei", new ScreenRect(100, 50, 200, 20)) };

        var outcome = await engine.ClickAsync(new ClickRequest("Datei", ElementId: 1, Kind: ClickKind.Double, UiElements: elements));

        Assert.True(outcome.Success);
        Assert.Equal(new[] { new ScreenPoint(200, 60) }, input.DoubleClicks);
        Assert.Empty(input.Clicks);
    }

    [Fact]
    public async Task ClickAsync_RightClick_UsesRightClickInput()
    {
        var (engine, _, _, input, _, _, _, _) = Create();
        var elements = new[] { new UiElementInfo(1, "ListItem", "Datei", new ScreenRect(100, 50, 200, 20)) };

        var outcome = await engine.ClickAsync(new ClickRequest("Datei", ElementId: 1, Kind: ClickKind.Right, UiElements: elements));

        Assert.True(outcome.Success);
        Assert.Equal(new[] { new ScreenPoint(200, 60) }, input.RightClicks);
        Assert.Empty(input.Clicks);
    }

    [Fact]
    public async Task ClickAsync_UiAutomationFetchedWhenNoSnapshotProvided()
    {
        var (engine, _, uia, input, _, _, _, _) = Create();
        uia.Elements = [new UiElementInfo(1, "Button", "OK", new ScreenRect(10, 10, 20, 10))];

        var outcome = await engine.ClickAsync(new ClickRequest("OK"));

        Assert.True(outcome.Success);
        Assert.Equal(1, uia.Calls);
        Assert.Equal(new ScreenPoint(20, 15), outcome.Point);
        Assert.Single(input.Clicks);
    }

    [Fact]
    public async Task ClickAsync_DebugLogEnabled_WritesJsonLine()
    {
        var directory = Path.Combine(Path.GetTempPath(), "brightstar-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "clicks.jsonl");
        try
        {
            var debugLog = new ClickDebugLog(path);
            var options = new ClickEngineOptions { DebugClickLog = true, VerifyDelayMs = 0 };
            var (engine, _, _, _, _, _, grounder, decision) = Create(options, debugLog: debugLog);
            grounder.Enqueue(new GroundingResult(true, 500, 500));
            decision.Enqueue(0.9);

            await engine.ClickAsync(new ClickRequest("Weiter", UiElements: []));

            var line = Assert.Single(await File.ReadAllLinesAsync(path));
            Assert.Contains("\"stage\":2", line);
            Assert.Contains("\"latencyMs\":", line);
            Assert.Contains("\"x\":1000", line);
            Assert.Contains("\"y\":500", line);
            Assert.Contains("\"normalizedX\":500", line);
            Assert.Contains("\"normalizedY\":500", line);
            Assert.Contains("\"verifyScore\":0.9", line);
            Assert.Contains("\"retries\":0", line);
            Assert.Contains("\"success\":true", line);
            Assert.Contains("\"target\":\"Weiter\"", line);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
