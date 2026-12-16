using Brightstar.Core.Actions;
using Brightstar.Core.Click;
using Brightstar.Core.Models;
using Brightstar.Core.Providers.Gemini;
using Xunit;

namespace Brightstar.Tests;

public sealed class ActionExecutorTests
{
    private static (ActionExecutor Executor, FakeInputEngine Input, FakeOverlayService Overlays, FakeCursorOverlay Cursor, FakeGrounder Grounder, FakeDecisionProvider Decision, FakeUiAutomationService Uia)
        Create(ClickEngineOptions? options = null)
    {
        var capture = new FakeScreenCaptureService(FakeScreenCaptureService.CreateFrame(new ScreenRect(0, 0, 2000, 1000)));
        var uia = new FakeUiAutomationService();
        var input = new FakeInputEngine();
        var cursor = new FakeCursorOverlay();
        var overlays = new FakeOverlayService(cursor);
        var grounder = new FakeGrounder();
        var decision = new FakeDecisionProvider();
        var engineOptions = options ?? new ClickEngineOptions { VerifyDelayMs = 0 };
        var clickEngine = new ClickEngine(
            capture,
            uia,
            input,
            overlays,
            grounder,
            decision,
            engineOptions,
            cursorPositionProvider: () => new ScreenPoint(0, 0));
        var executor = new ActionExecutor(input, overlays, clickEngine, engineOptions);
        return (executor, input, overlays, cursor, grounder, decision, uia);
    }

    [Fact]
    public async Task ExecuteAsync_RunsActionsInOrder_AndStopsAtDone()
    {
        var (executor, input, overlays, _, _, _, _) = Create();
        var elements = new[] { new UiElementInfo(1, "Edit", "Suchfeld", new ScreenRect(0, 0, 100, 20)) };
        var actions = ActionParser.Parse(
            """
            {"actions":[
              {"click_id":{"id":1}},
              {"type_text":{"text":"Hallo","submit":true}},
              {"wait":{"ms":1}},
              {"done":{"summary":"Fertig."}},
              {"type_text":{"text":"nie ausführen"}}
            ]}
            """);

        var result = await executor.ExecuteAsync(actions, elements);

        Assert.True(result.Success);
        Assert.Equal("Fertig.", result.FinalMessage);
        Assert.Equal(4, result.ExecutedActions);
        Assert.Equal(new[] { new ScreenPoint(50, 10) }, input.Clicks);
        Assert.Equal(new[] { "Hallo\n" }, input.TypedTexts);
        Assert.Empty(overlays.Texts);
    }

    [Fact]
    public async Task ExecuteAsync_ClickTarget_UsesGrounderAndVerification()
    {
        var (executor, input, _, cursor, grounder, decision, _) = Create();
        grounder.Enqueue(new GroundingResult(true, 500, 500));
        decision.Enqueue(0.88);

        var result = await executor.ExecuteAsync([new ClickTargetAction("Weiter")], []);

        Assert.True(result.Success);
        Assert.Null(result.FinalMessage);
        Assert.Equal(new[] { new ScreenPoint(1000, 500) }, input.Clicks);
        Assert.Single(cursor.Shows);
        Assert.Single(decision.Requests);
    }

    [Fact]
    public async Task ExecuteAsync_ClickTargetFailed_ReturnsFailureMessage()
    {
        var (executor, _, _, _, grounder, decision, _) = Create();
        grounder.Enqueue(new GroundingResult(true, 100, 100), new GroundingResult(true, 200, 200));
        decision.Enqueue(0.1, 0.2);

        var result = await executor.ExecuteAsync([new ClickTargetAction("Weiter")], []);

        Assert.False(result.Success);
        Assert.Equal("Klick hatte keine sichtbare Wirkung. Ich habe abgebrochen.", result.FinalMessage);
    }

    [Fact]
    public async Task ExecuteAsync_DryRun_SkipsAllInputActions()
    {
        var options = new ClickEngineOptions { DryRun = true };
        var (executor, input, _, _, _, _, _) = Create(options);
        var actions = new AgentAction[]
        {
            new TypeTextAction("Hallo", true),
            new HotkeyAction("Ctrl+L"),
            new ScrollAction(ScrollDirection.Down, 3)
        };

        var result = await executor.ExecuteAsync(actions, []);

        Assert.True(result.Success);
        Assert.Empty(input.TypedTexts);
        Assert.Empty(input.Hotkeys);
        Assert.Empty(input.Scrolls);
    }

    [Fact]
    public async Task ExecuteAsync_HotkeyAndScroll_UseInputEngine()
    {
        var (executor, input, _, _, _, _, _) = Create();
        var actions = new AgentAction[]
        {
            new HotkeyAction("Ctrl+L"),
            new ScrollAction(ScrollDirection.Down, 3),
            new ScrollAction(ScrollDirection.Left, 2)
        };

        var result = await executor.ExecuteAsync(actions, []);

        Assert.True(result.Success);
        var hotkey = Assert.Single(input.Hotkeys);
        Assert.Equal("Ctrl+L", hotkey.ToString());
        Assert.Equal(2, input.Scrolls.Count);
        Assert.Equal(-3, input.Scrolls[0].Vertical);
        Assert.Equal(0, input.Scrolls[0].Horizontal);
        Assert.Equal(0, input.Scrolls[1].Vertical);
        Assert.Equal(-2, input.Scrolls[1].Horizontal);
    }

    [Fact]
    public async Task ExecuteAsync_Say_ShowsTextInTopPill()
    {
        var (executor, _, overlays, _, _, _, _) = Create();

        var result = await executor.ExecuteAsync([new SayAction("Einen Moment…")], []);

        Assert.True(result.Success);
        Assert.Equal(new[] { "Einen Moment…" }, overlays.Texts);
    }

    [Fact]
    public async Task ExecuteAsync_InvalidHotkeyAction_ReturnsFailureWithoutInput()
    {
        var (executor, input, _, _, _, _, _) = Create();

        var result = await executor.ExecuteAsync([new HotkeyAction("KeinHotkey")], []);

        Assert.False(result.Success);
        Assert.Contains("Ungültiger Hotkey", result.FinalMessage);
        Assert.Empty(input.Hotkeys);
    }

    [Fact]
    public async Task ExecuteAsync_RateLimitedGrounder_ReturnsApiLimitMessage()
    {
        var (executor, _, _, _, grounder, _, _) = Create();
        grounder.ThrowOnLocate = new GeminiRateLimitException();

        var result = await executor.ExecuteAsync([new ClickTargetAction("Weiter")], []);

        Assert.False(result.Success);
        Assert.Equal("API-Limit erreicht.", result.FinalMessage);
    }

    [Theory]
    [InlineData(0.1)]
    [InlineData(0.49)]
    public async Task ExecuteAsync_LowVerifyScoreAfterRetry_ReturnsAbortMessage(double probability)
    {
        var (executor, _, _, _, grounder, decision, _) = Create();
        grounder.Enqueue(new GroundingResult(true, 100, 100), new GroundingResult(true, 200, 200));
        decision.Enqueue(probability, probability);

        var result = await executor.ExecuteAsync([new ClickTargetAction("Weiter")], []);

        Assert.False(result.Success);
        Assert.Equal("Klick hatte keine sichtbare Wirkung. Ich habe abgebrochen.", result.FinalMessage);
    }

    [Fact]
    public async Task ExecuteAsync_GeminiApiError_ReturnsHttpCodeMessage()
    {
        var (executor, _, _, _, grounder, _, _) = Create();
        grounder.ThrowOnLocate = new GeminiApiException(500, "boom");

        var result = await executor.ExecuteAsync([new ClickTargetAction("Weiter")], []);

        Assert.False(result.Success);
        Assert.Equal("Gemini-Fehler (HTTP 500).", result.FinalMessage);
    }

    [Fact]
    public async Task ExecuteAsync_GeminiResponseError_ReturnsInvalidResponseMessage()
    {
        var (executor, _, _, _, grounder, _, _) = Create();
        grounder.ThrowOnLocate = new GeminiResponseException("bad");

        var result = await executor.ExecuteAsync([new ClickTargetAction("Weiter")], []);

        Assert.False(result.Success);
        Assert.Equal("Ungültige Antwort vom Modell.", result.FinalMessage);
    }

    [Fact]
    public async Task ExecuteAsync_CancelledToken_PropagatesOperationCanceledException()
    {
        var (executor, _, _, _, _, _, _) = Create();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => executor.ExecuteAsync([new WaitAction(10)], [], cts.Token));
    }
}
