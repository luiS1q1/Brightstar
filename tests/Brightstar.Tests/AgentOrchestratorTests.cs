using Brightstar.Core.Actions;
using Brightstar.Core.Models;
using Brightstar.Core.Orchestration;
using Xunit;

namespace Brightstar.Tests;

public sealed class AgentOrchestratorTests
{
    private static (AgentOrchestrator Orchestrator, FakeScreenCaptureService Capture, FakeUiAutomationService Uia, FakeInputEngine Input, FakeOverlayService Overlays, FakeCursorOverlay Cursor, FakeRouterProvider Router, FakeFastBrainProvider Fast, FakeSlowBrainProvider Slow)
        Create(bool withProviders = true, AgentOrchestratorOptions? options = null, string? windowTitle = "Testfenster")
    {
        var capture = new FakeScreenCaptureService(FakeScreenCaptureService.CreateFrame(new ScreenRect(0, 0, 2000, 1000)));
        var uia = new FakeUiAutomationService();
        var input = new FakeInputEngine();
        var cursor = new FakeCursorOverlay();
        var overlays = new FakeOverlayService(cursor);
        var grounder = new FakeGrounder();
        var decision = new FakeDecisionProvider();
        var router = new FakeRouterProvider();
        var fast = new FakeFastBrainProvider();
        var slow = new FakeSlowBrainProvider();

        var orchestrator = new AgentOrchestrator(
            capture,
            uia,
            input,
            overlays,
            withProviders ? router : null,
            withProviders ? fast : null,
            withProviders ? slow : null,
            grounder,
            decision,
            options ?? new AgentOrchestratorOptions { MaxSlowBrainSteps = 12 },
            debugLog: null,
            windowTitleProvider: () => windowTitle);

        return (orchestrator, capture, uia, input, overlays, cursor, router, fast, slow);
    }

    // ---- Stage 0 ---------------------------------------------------------------------------

    [Fact]
    public async Task SubmitAsync_InstantScroll_RunsLocallyWithoutProvidersOrCapture()
    {
        var (orchestrator, capture, _, input, overlays, _, _, _, _) = Create(withProviders: false);

        var result = await orchestrator.SubmitAsync("Bitte scrolle mal runter!");

        Assert.True(result.Success);
        Assert.Equal(OrchestrationPath.Instant, result.Path);
        Assert.Equal(0, capture.CaptureCount);
        var scroll = Assert.Single(input.Scrolls);
        Assert.Equal(-5, scroll.Vertical);
        Assert.Equal(0, scroll.Horizontal);
        Assert.Equal(AgentVisualState.Hidden, overlays.CurrentState);
    }

    [Fact]
    public async Task SubmitAsync_InstantCancel_HidesOverlaysAndReturnsAborted()
    {
        var (orchestrator, _, _, _, overlays, cursor, _, _, _) = Create(withProviders: false);

        var result = await orchestrator.SubmitAsync("Bitte abbrechen!");

        Assert.True(result.Success);
        Assert.Equal(OrchestrationPath.Instant, result.Path);
        Assert.Equal("Abgebrochen.", result.Message);
        Assert.True(overlays.HideAllCount >= 1);
        Assert.Equal(AgentVisualState.Hidden, overlays.CurrentState);
        Assert.True(cursor.Hides >= 1);
    }

    [Fact]
    public async Task SubmitAsync_InstantHotkeyAndVolume_UsesInputEngineAndHidesOverlays()
    {
        var (orchestrator, _, _, input, overlays, _, _, _, _) = Create(withProviders: false);

        await orchestrator.SubmitAsync("neuer Tab");
        await orchestrator.SubmitAsync("lauter");

        Assert.Equal("Ctrl+T", Assert.Single(input.Hotkeys).ToString());
        Assert.Equal(VolumeCommand.Up, Assert.Single(input.Volumes));
        Assert.Equal(AgentVisualState.Hidden, overlays.CurrentState);
    }

    [Fact]
    public async Task SubmitAsync_WithoutProviders_ReturnsMissingKeyMessageForNonInstantCommand()
    {
        var (orchestrator, capture, _, _, _, _, _, _, _) = Create(withProviders: false);

        var result = await orchestrator.SubmitAsync("Öffne die Einstellungen");

        Assert.False(result.Success);
        Assert.Contains("Kein Gemini API-Key", result.Message);
        Assert.Equal(0, capture.CaptureCount);
    }

    // ---- Stage 1 + 2: router and fast brain ------------------------------------------------

    [Fact]
    public async Task SubmitAsync_FastRoute_ExecutesClickWithCursorFeedbackAndShowsSummary()
    {
        var (orchestrator, capture, uia, input, overlays, cursor, router, fast, slow) = Create();
        uia.Elements = [new UiElementInfo(1, "Button", "Speichern", new ScreenRect(100, 200, 80, 40))];
        router.Enqueue(new RouterResult(RouterRoute.Fast));
        fast.EnqueuePlan(new FastBrainResult([new ClickIdAction(1, "Speichern"), new DoneAction("Gespeichert.")]));

        var result = await orchestrator.SubmitAsync("Klicke auf Speichern");

        Assert.True(result.Success);
        Assert.Equal(OrchestrationPath.Fast, result.Path);
        Assert.Equal("Gespeichert.", result.Message);
        Assert.Equal(new[] { new ScreenPoint(140, 220) }, input.Clicks);
        var show = Assert.Single(cursor.Shows);
        Assert.Equal(new ScreenPoint(140, 220), show.Target);
        Assert.Equal(1, cursor.Pulses);
        Assert.True(cursor.Hides >= 1);
        Assert.False(cursor.IsVisible);
        Assert.Contains("Gespeichert.", overlays.Texts);
        Assert.Equal(AgentVisualState.Text, overlays.CurrentState);

        var routerRequest = Assert.Single(router.Requests);
        Assert.Equal("Klicke auf Speichern", routerRequest.Command);
        Assert.Equal("Testfenster", routerRequest.WindowTitle);
        Assert.Equal(1, capture.CaptureCount);
        Assert.Empty(slow.Requests);
        var fastRequest = Assert.Single(fast.PlanRequests);
        Assert.Equal(FastBrainMode.Execute, fastRequest.Mode);
        Assert.Equal("Testfenster", fastRequest.WindowTitle);
        Assert.Single(fastRequest.UiElements);
    }

    [Fact]
    public async Task SubmitAsync_FastRouteWithoutMessage_HidesPillAndCursor()
    {
        var (orchestrator, _, uia, input, overlays, cursor, router, fast, _) = Create();
        uia.Elements = [new UiElementInfo(1, "Button", "OK", new ScreenRect(0, 0, 40, 20))];
        router.Enqueue(new RouterResult(RouterRoute.Fast));
        fast.EnqueuePlan(new FastBrainResult([new ClickIdAction(1)]));

        var result = await orchestrator.SubmitAsync("Klicke OK");

        Assert.True(result.Success);
        Assert.Null(result.Message);
        Assert.Single(input.Clicks);
        Assert.True(overlays.HideAllCount >= 1);
        Assert.Equal(AgentVisualState.Hidden, overlays.CurrentState);
        Assert.True(cursor.Hides >= 1);
    }

    [Fact]
    public async Task SubmitAsync_AnswerOnly_ShowsAnswerWithoutExecutingActions()
    {
        var (orchestrator, _, _, input, overlays, cursor, router, fast, _) = Create();
        router.Enqueue(new RouterResult(RouterRoute.AnswerOnly));
        fast.EnqueuePlan(new FastBrainResult(
            [new SayAction("Das ist ein Testfenster.")],
            "Das ist ein Testfenster."));

        var result = await orchestrator.SubmitAsync("Was sehe ich?");

        Assert.True(result.Success);
        Assert.Equal(OrchestrationPath.AnswerOnly, result.Path);
        Assert.Equal("Das ist ein Testfenster.", result.Message);
        Assert.Empty(input.Clicks);
        Assert.Empty(input.Hotkeys);
        Assert.Equal(new[] { "Das ist ein Testfenster." }, overlays.Texts);
        Assert.Equal(AgentVisualState.Text, overlays.CurrentState);
        Assert.True(cursor.Hides >= 1);
        Assert.Equal(FastBrainMode.AnswerOnly, Assert.Single(fast.PlanRequests).Mode);
    }

    // ---- Stage 3: slow brain loop ----------------------------------------------------------

    [Fact]
    public async Task SubmitAsync_SlowRoute_RunsMultiStepLoopWithFreshCaptureAndHistoryUntilDone()
    {
        var (orchestrator, capture, uia, input, overlays, _, router, _, slow) = Create();
        uia.Elements = [new UiElementInfo(1, "Button", "Speichern", new ScreenRect(0, 0, 100, 40))];
        router.Enqueue(new RouterResult(RouterRoute.Slow));
        slow.Enqueue(
            new SlowBrainTurn([new HotkeyAction("Ctrl+S")], "Speichern starten", Done: false),
            new SlowBrainTurn([new ClickIdAction(1, "Speichern")], "Dialog bestätigen", Done: false),
            new SlowBrainTurn([], "Fertig", Done: true, Summary: "Datei gespeichert."));

        var result = await orchestrator.SubmitAsync("Speichere die Datei");

        Assert.True(result.Success);
        Assert.Equal(OrchestrationPath.Slow, result.Path);
        Assert.Equal(3, result.Steps);
        Assert.Equal("Datei gespeichert.", result.Message);
        Assert.Equal(3, slow.Requests.Count);
        Assert.Equal(4, capture.CaptureCount); // 1 router capture + 3 fresh slow captures
        Assert.Equal(3, uia.Calls);
        Assert.Equal("Ctrl+S", Assert.Single(input.Hotkeys).ToString());
        Assert.Equal(new[] { new ScreenPoint(50, 20) }, input.Clicks);
        Assert.Equal("Speichere die Datei", slow.Requests[0].Goal);
        Assert.Empty(slow.Requests[0].History);
        Assert.Single(slow.Requests[1].History);
        Assert.Equal("Speichern starten", slow.Requests[1].History[0].Summary);
        Assert.Equal(2, slow.Requests[2].History.Count);
        Assert.All(slow.Requests, request => Assert.Single(request.UiElements));
        Assert.Contains("Datei gespeichert.", overlays.Texts);
        Assert.Equal(AgentVisualState.Text, overlays.CurrentState);
    }

    [Fact]
    public async Task SubmitAsync_SlowRoute_AbortsAtMaxSlowBrainSteps()
    {
        var options = new AgentOrchestratorOptions { MaxSlowBrainSteps = 3 };
        var (orchestrator, _, _, input, overlays, _, router, _, slow) = Create(options: options);
        router.Enqueue(new RouterResult(RouterRoute.Slow));
        slow.Enqueue(
            new SlowBrainTurn([new HotkeyAction("Ctrl+Tab")], "Nächster Tab", Done: false),
            new SlowBrainTurn([new HotkeyAction("Ctrl+Tab")], "Nächster Tab", Done: false),
            new SlowBrainTurn([new HotkeyAction("Ctrl+Tab")], "Nächster Tab", Done: false));

        var result = await orchestrator.SubmitAsync("Gehe alle Tabs durch");

        Assert.False(result.Success);
        Assert.Equal(OrchestrationPath.Slow, result.Path);
        Assert.Equal(3, result.Steps);
        Assert.Equal(3, slow.Requests.Count);
        Assert.Equal(3, input.Hotkeys.Count);
        Assert.Contains("Maximale Schrittzahl", result.Message);
        Assert.Contains(result.Message!, overlays.Texts);
        Assert.Equal(2, slow.Requests[2].History.Count);
    }

    [Fact]
    public async Task SubmitAsync_SlowRoute_RecordsFailedStepAndContinues()
    {
        var (orchestrator, _, uia, input, overlays, _, router, _, slow) = Create();
        uia.Elements = [new UiElementInfo(1, "Button", "Weiter", new ScreenRect(0, 0, 40, 20))];
        router.Enqueue(new RouterResult(RouterRoute.Slow));
        slow.Enqueue(
            new SlowBrainTurn([new ClickTargetAction("Nicht sichtbar")], "Erster Versuch", Done: false),
            new SlowBrainTurn([new HotkeyAction("Ctrl+S")], "Zweiter Versuch", Done: false),
            new SlowBrainTurn([], "Fertig", Done: true, Summary: "Erledigt."));
        // Grounder finds nothing and no coordinate hint exists -> click fails, then the loop continues.
        var result = await orchestrator.SubmitAsync("Speichere das Dokument");

        Assert.True(result.Success);
        Assert.Equal("Erledigt.", result.Message);
        Assert.Equal(3, slow.Requests.Count);
        Assert.Single(slow.Requests[1].History);
        Assert.False(slow.Requests[1].History[0].Success);
        Assert.Contains("Ziel nicht gefunden", slow.Requests[1].History[0].Error ?? string.Empty);
        Assert.Equal(2, slow.Requests[2].History.Count);
        Assert.Contains("Ziel nicht gefunden", slow.Requests[2].History[0].Error ?? string.Empty);
        Assert.Contains("Erledigt.", overlays.Texts);
    }

    // ---- Barge-in --------------------------------------------------------------------------

    [Fact]
    public async Task SubmitAsync_BargeIn_AbortPausesSlowRunImmediatelyAndHidesOverlays()
    {
        var (orchestrator, _, _, _, overlays, cursor, router, fast, slow) = Create();
        router.Enqueue(new RouterResult(RouterRoute.Slow));

        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        slow.Handler = async (_, ct) =>
        {
            started.TrySetResult(true);
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                cancelled.TrySetResult(true);
                throw;
            }

            return new SlowBrainTurn([], "Fertig", Done: true);
        };
        fast.EnqueueInterruption(new InterruptionResult(InterruptionOutcome.Abort, []));

        var firstTask = orchestrator.SubmitAsync("Räume den Schreibtisch auf");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var secondResult = await orchestrator.SubmitAsync("stopp, hör auf");
        var firstResult = await firstTask;

        Assert.True(firstResult.Paused);
        Assert.True(await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(secondResult.Success);
        Assert.Equal("Abgebrochen.", secondResult.Message);
        Assert.True(overlays.HideAllCount >= 1);
        Assert.Equal(AgentVisualState.Hidden, overlays.CurrentState);
        Assert.True(cursor.Hides >= 1);
        Assert.Single(slow.Requests);

        var interruption = Assert.Single(fast.InterruptionRequests);
        Assert.Equal("Räume den Schreibtisch auf", interruption.RunningGoal);
        Assert.Equal("stopp, hör auf", interruption.NewInput);
        Assert.NotNull(interruption.Frame);
    }

    [Fact]
    public async Task HandleInterruptionAsync_CorrectAndContinue_ExecutesCorrectionAndResumesWithUpdatedGoal()
    {
        var (orchestrator, capture, _, input, overlays, _, _, fast, slow) = Create();
        fast.EnqueueInterruption(new InterruptionResult(
            InterruptionOutcome.CorrectAndContinue,
            [new HotkeyAction("Ctrl+Z")],
            UpdatedGoal: "Rückgängig machen und speichern",
            Message: "Korrigiere."));
        slow.Enqueue(new SlowBrainTurn(
            [new DoneAction("Alles gespeichert.")],
            "Fertig",
            Done: true,
            Summary: "Alles gespeichert."));

        var interrupted = new InterruptedRun(
            "Löschen",
            WasSlow: true,
            History: [new SlowBrainStep(1, "Klick Löschen", false, "Klick hatte keine sichtbare Wirkung. Ich habe abgebrochen.")]);

        var result = await orchestrator.HandleInterruptionAsync(interrupted, "nein, rückgängig und dann speichern");

        Assert.True(result.Success);
        Assert.Equal(OrchestrationPath.Slow, result.Path);
        Assert.Equal("Alles gespeichert.", result.Message);
        Assert.Equal("Ctrl+Z", Assert.Single(input.Hotkeys).ToString());
        Assert.Equal(2, capture.CaptureCount); // fresh frame for interruption + fresh slow-loop round

        var request = Assert.Single(slow.Requests);
        Assert.Equal("Rückgängig machen und speichern", request.Goal);
        Assert.Contains("nein, rückgängig und dann speichern", request.Context ?? string.Empty);
        Assert.Contains("Aktualisiertes Ziel", request.Context ?? string.Empty);
        Assert.Equal(2, request.History.Count);
        Assert.False(request.History[0].Success);
        Assert.Equal("Klick Löschen", request.History[0].Summary);
        Assert.True(request.History[1].Success);
        Assert.Contains("Korrigiere.", request.History[1].Summary);

        var interruption = Assert.Single(fast.InterruptionRequests);
        Assert.Equal("Löschen", interruption.RunningGoal);
        Assert.Equal("nein, rückgängig und dann speichern", interruption.NewInput);
        Assert.Single(interruption.History!);
        Assert.Contains("Alles gespeichert.", overlays.Texts);
        Assert.Equal(AgentVisualState.Text, overlays.CurrentState);
    }

    [Fact]
    public async Task HandleInterruptionAsync_ReplaceTask_RunsNewCommandFromScratch()
    {
        var (orchestrator, _, _, input, _, _, router, fast, slow) = Create();
        fast.EnqueueInterruption(new InterruptionResult(InterruptionOutcome.ReplaceTask, []));
        router.Enqueue(new RouterResult(RouterRoute.Fast));
        fast.EnqueuePlan(new FastBrainResult([new HotkeyAction("Ctrl+T"), new DoneAction("Neuer Tab geöffnet.")]));

        var result = await orchestrator.HandleInterruptionAsync(
            new InterruptedRun("Alte Aufgabe", WasSlow: true, History: []),
            "Mach stattdessen einen neuen Tab auf");

        Assert.True(result.Success);
        Assert.Equal(OrchestrationPath.Fast, result.Path);
        Assert.Equal("Neuer Tab geöffnet.", result.Message);
        Assert.Equal("Ctrl+T", Assert.Single(input.Hotkeys).ToString());
        Assert.Empty(slow.Requests);
        var routeRequest = Assert.Single(router.Requests);
        Assert.Equal("Mach stattdessen einen neuen Tab auf", routeRequest.Command);
    }
}
