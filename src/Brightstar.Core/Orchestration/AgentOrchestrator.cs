using Brightstar.Core.Actions;
using Brightstar.Core.Automation;
using Brightstar.Core.Capture;
using Brightstar.Core.Click;
using Brightstar.Core.Diagnostics;
using Brightstar.Core.Input;
using Brightstar.Core.Models;
using Brightstar.Core.Overlay;

namespace Brightstar.Core.Orchestration;

/// <summary>
/// Central multi-LLM orchestrator: stage 0 instant matcher → stage 1 router → fast brain
/// (direct execution or answer_only) or slow brain (adaptive multi-step loop). When a new
/// command arrives during an active run, the run is paused through its cancellation token and
/// the fast brain evaluates the interruption (abort, correct_and_continue or replace_task).
/// </summary>
public sealed class AgentOrchestrator
{
    private const int FastBrainMaxActions = 2;
    private const string MaxSlowStepsMessage = "Maximale Schrittzahl erreicht. Ich habe abgebrochen.";

    private readonly IScreenCaptureService _capture;
    private readonly IUiAutomationService _uiAutomation;
    private readonly IInputEngine _input;
    private readonly IOverlayService _overlays;
    private readonly IRouterProvider? _router;
    private readonly IFastBrainProvider? _fastBrain;
    private readonly ISlowBrainProvider? _slowBrain;
    private readonly IGrounderProvider? _grounder;
    private readonly IDecisionProvider? _decision;
    private readonly AgentOrchestratorOptions _options;
    private readonly ClickDebugLog? _debugLog;
    private readonly Func<string?> _windowTitleProvider;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _sync = new();
    private CancellationTokenSource? _activeCts;
    private InterruptedRun? _interrupted;
    private string? _activeGoal;
    private bool _activeWasSlow;
    private List<SlowBrainStep>? _activeHistory;
    private string? _activeContext;

    public AgentOrchestrator(
        IScreenCaptureService capture,
        IUiAutomationService uiAutomation,
        IInputEngine input,
        IOverlayService overlays,
        IRouterProvider? router,
        IFastBrainProvider? fastBrain,
        ISlowBrainProvider? slowBrain,
        IGrounderProvider? grounder = null,
        IDecisionProvider? decision = null,
        AgentOrchestratorOptions? options = null,
        ClickDebugLog? debugLog = null,
        Func<string?>? windowTitleProvider = null)
    {
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
        _uiAutomation = uiAutomation ?? throw new ArgumentNullException(nameof(uiAutomation));
        _input = input ?? throw new ArgumentNullException(nameof(input));
        _overlays = overlays ?? throw new ArgumentNullException(nameof(overlays));
        _router = router;
        _fastBrain = fastBrain;
        _slowBrain = slowBrain;
        _grounder = grounder;
        _decision = decision;
        _options = options ?? new AgentOrchestratorOptions();
        _debugLog = debugLog;
        _windowTitleProvider = windowTitleProvider ?? Interop.ForegroundWindowInfo.GetForegroundWindowTitle;
    }

    /// <summary>True while a run (or its barge-in handling) is active.</summary>
    public bool IsBusy
    {
        get
        {
            lock (_sync)
            {
                return _activeCts is not null;
            }
        }
    }

    /// <summary>
    /// Immediately pauses the active run (barge-in). The next <see cref="SubmitAsync"/> evaluates
    /// the interruption through the fast brain before it handles the new command.
    /// </summary>
    public void PauseActiveRun()
    {
        lock (_sync)
        {
            _activeCts?.Cancel();
        }
    }

    /// <summary>
    /// Entry point for commands. If a run is active, it is paused immediately and the fast brain
    /// evaluates the interruption before the new command is handled.
    /// </summary>
    public async Task<OrchestrationResult> SubmitAsync(string command, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);

        // Pause an active run before waiting for the gate so barge-in is not delayed.
        PauseActiveRun();

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            InterruptedRun? interrupted;
            lock (_sync)
            {
                interrupted = _interrupted;
                _interrupted = null;
            }

            if (interrupted is not null)
            {
                AppLog.Info($"Barge-in: laufendes Ziel \"{Shorten(interrupted.Goal, 80)}\" wird ausgewertet.");
                return await RunAsActiveAsync(
                    interrupted.Goal,
                    ct => HandleInterruptionCoreAsync(interrupted, command, ct),
                    cancellationToken).ConfigureAwait(true);
            }

            return await RunAsActiveAsync(
                command,
                ct => ExecuteCoreAsync(command, ct),
                cancellationToken).ConfigureAwait(true);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Pauses the active run and evaluates the new command as a barge-in (or runs it normally
    /// when no run is active). Used by the streaming voice coordinator for live barge-in.
    /// </summary>
    public Task<OrchestrationResult> HandleInterruptionAsync(
        string newCommand,
        CancellationToken cancellationToken = default) =>
        SubmitAsync(newCommand, cancellationToken);

    /// <summary>Evaluates a barge-in for a previously paused run (directly testable).</summary>
    public async Task<OrchestrationResult> HandleInterruptionAsync(
        InterruptedRun interrupted,
        string newCommand,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(interrupted);
        ArgumentException.ThrowIfNullOrWhiteSpace(newCommand);

        PauseActiveRun();

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return await RunAsActiveAsync(
                interrupted.Goal,
                ct => HandleInterruptionCoreAsync(interrupted, newCommand, ct),
                cancellationToken).ConfigureAwait(true);
        }
        finally
        {
            _gate.Release();
        }
    }

    // ---------------------------------------------------------------------
    // Active run wrapper (pause / barge-in snapshot)
    // ---------------------------------------------------------------------

    private async Task<OrchestrationResult> RunAsActiveAsync(
        string goal,
        Func<CancellationToken, Task<OrchestrationResult>> body,
        CancellationToken externalToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
        lock (_sync)
        {
            _activeCts = linked;
            _interrupted = null;
            _activeGoal = goal;
            _activeWasSlow = false;
            _activeHistory = new List<SlowBrainStep>();
            _activeContext = null;
        }

        var ct = linked.Token;
        try
        {
            var result = await body(ct).ConfigureAwait(true);
            ClearActive(linked);
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            var steps = 0;
            lock (_sync)
            {
                if (ReferenceEquals(_activeCts, linked))
                {
                    _activeCts = null;
                }

                if (!externalToken.IsCancellationRequested)
                {
                    var snapshot = (_activeHistory ?? new List<SlowBrainStep>()).ToArray();
                    steps = snapshot.Length;
                    _interrupted = new InterruptedRun(
                        _activeGoal ?? goal,
                        _activeWasSlow,
                        snapshot,
                        _activeContext);
                }
                else
                {
                    _interrupted = null;
                    ResetActiveLocked();
                }
            }

            if (externalToken.IsCancellationRequested)
            {
                throw;
            }

            return new OrchestrationResult(false, null, OrchestrationPath.None, steps, Paused: true);
        }
        catch
        {
            ClearActive(linked);
            throw;
        }
    }

    private void ClearActive(CancellationTokenSource linked)
    {
        lock (_sync)
        {
            if (ReferenceEquals(_activeCts, linked))
            {
                _activeCts = null;
            }

            _interrupted = null;
            ResetActiveLocked();
        }
    }

    private void ResetActiveLocked()
    {
        _activeGoal = null;
        _activeWasSlow = false;
        _activeHistory = null;
        _activeContext = null;
    }

    private void UpdateActiveSlowState(string goal, List<SlowBrainStep> history, string? context)
    {
        lock (_sync)
        {
            _activeGoal = goal;
            _activeWasSlow = true;
            _activeHistory = history.ToList();
            _activeContext = context;
        }
    }

    // ---------------------------------------------------------------------
    // Stage 0 → stage 1 → fast / slow
    // ---------------------------------------------------------------------

    private async Task<OrchestrationResult> ExecuteCoreAsync(string command, CancellationToken ct)
    {
        var trimmed = command.Trim();

        // ---- Stage 0: local instant matcher (0 API calls, < 5 ms) --------------------------
        var instant = InstantCommandMatcher.Match(trimmed);
        if (instant.Matched)
        {
            return await ExecuteInstantAsync(trimmed, instant, ct).ConfigureAwait(true);
        }

        if (_router is null || _fastBrain is null || _slowBrain is null)
        {
            return new OrchestrationResult(
                false,
                "Kein Gemini API-Key gesetzt. Bitte in den Einstellungen hinterlegen.",
                OrchestrationPath.None);
        }

        _overlays.SetState(AgentVisualState.Working);

        // ---- Stage 1: router ---------------------------------------------------------------
        var frame = await _capture.CaptureActiveMonitorAsync(ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        var title = SafeWindowTitle();

        var route = await _router
            .RouteAsync(new RouterRequest(trimmed, title, frame), ct)
            .ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();

        AppLog.Info(
            $"Router: {route.Route} ({(route.UsedFallback ? "Fallback" : "OK")}, {route.LatencyMilliseconds:0} ms).");

        if (route.Route == RouterRoute.Slow)
        {
            return await RunSlowLoopAsync(trimmed, context: null, new List<SlowBrainStep>(), title, ct)
                .ConfigureAwait(true);
        }

        // ---- Stage 2: fast brain (execute or answer_only) ----------------------------------
        var elements = await _uiAutomation.GetForegroundElementsAsync(ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();

        var mode = route.Route == RouterRoute.AnswerOnly ? FastBrainMode.AnswerOnly : FastBrainMode.Execute;
        var fast = await _fastBrain
            .PlanAsync(new FastBrainRequest(trimmed, frame, elements, title, mode), ct)
            .ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();

        if (mode == FastBrainMode.AnswerOnly)
        {
            var answer = !string.IsNullOrWhiteSpace(fast.AnswerText)
                ? fast.AnswerText!.Trim()
                : fast.Actions.OfType<SayAction>().Select(action => action.Text).FirstOrDefault()
                  ?? "Keine Antwort erhalten.";
            _overlays.Cursor.Hide();
            _overlays.ShowText(answer);
            AppLog.Info($"Fast Brain (answer_only): {Shorten(answer, 100)}");
            return new OrchestrationResult(true, answer, OrchestrationPath.AnswerOnly, 1);
        }

        var actions = fast.Actions.Take(FastBrainMaxActions).ToList();
        if (actions.Count == 0)
        {
            const string noAction = "Das Modell hat keine Aktion geliefert.";
            _overlays.Cursor.Hide();
            _overlays.ShowText(noAction);
            return new OrchestrationResult(false, noAction, OrchestrationPath.Fast, 0);
        }

        AppLog.Info($"Fast Brain: {DescribeActions(actions)}.");
        var executor = CreateExecutor();
        var execution = await executor.ExecuteAsync(actions, elements, ct).ConfigureAwait(true);
        return CompleteExecution(execution, actions, OrchestrationPath.Fast, steps: 1);
    }

    private async Task<OrchestrationResult> ExecuteInstantAsync(
        string command,
        InstantCommandResult instant,
        CancellationToken ct)
    {
        if (instant.IsCancel)
        {
            _overlays.Cursor.Hide();
            _overlays.HideAll();
            AppLog.Info($"Sofortbefehl: {Shorten(command, 80)} → Cancel.");
            return new OrchestrationResult(true, "Abgebrochen.", OrchestrationPath.Instant, 0);
        }

        var executor = CreateExecutor();
        var actions = instant.Actions;
        var execution = await executor.ExecuteAsync(actions, uiElements: null, ct).ConfigureAwait(true);
        var result = CompleteExecution(execution, actions, OrchestrationPath.Instant, steps: actions.Count);
        AppLog.Info($"Sofortbefehl: {Shorten(command, 80)} → {DescribeActions(actions)}, Erfolg={result.Success}.");
        return result;
    }

    private OrchestrationResult CompleteExecution(
        ActionExecutionResult execution,
        IReadOnlyList<AgentAction> actions,
        OrchestrationPath path,
        int steps)
    {
        var hadSay = actions.Any(action => action is SayAction);
        _overlays.Cursor.Hide();

        if (!string.IsNullOrWhiteSpace(execution.FinalMessage))
        {
            var message = execution.FinalMessage!.Trim();
            _overlays.ShowText(message);
            return new OrchestrationResult(execution.Success, message, path, steps);
        }

        if (!execution.Success)
        {
            const string fallback = "Aktion fehlgeschlagen.";
            _overlays.ShowText(fallback);
            return new OrchestrationResult(false, fallback, path, steps);
        }

        if (!hadSay)
        {
            _overlays.HideAll();
        }

        return new OrchestrationResult(true, null, path, steps);
    }

    // ---------------------------------------------------------------------
    // Stage 3: slow brain loop
    // ---------------------------------------------------------------------

    private async Task<OrchestrationResult> RunSlowLoopAsync(
        string goal,
        string? context,
        List<SlowBrainStep> history,
        string? initialTitle,
        CancellationToken ct)
    {
        if (_slowBrain is null)
        {
            return new OrchestrationResult(false, "Kein langsames Modell konfiguriert.", OrchestrationPath.Slow, 0);
        }

        _overlays.SetState(AgentVisualState.Working);
        UpdateActiveSlowState(goal, history, context);

        var maxSteps = Math.Max(1, _options.MaxSlowBrainSteps);

        while (history.Count < maxSteps)
        {
            ct.ThrowIfCancellationRequested();

            // Fresh screenshot and fresh UIA snapshot for every round.
            var frame = await _capture.CaptureActiveMonitorAsync(ct).ConfigureAwait(true);
            var elements = await _uiAutomation.GetForegroundElementsAsync(ct).ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();
            var title = SafeWindowTitle() ?? initialTitle;

            var stepIndex = history.Count + 1;
            var turn = await _slowBrain
                .PlanNextAsync(new SlowBrainRequest(goal, frame, elements, history.ToArray(), title, context), ct)
                .ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();

            var actions = turn.Actions;
            var hasDoneAction = actions.Any(action => action is DoneAction);
            var summary = string.IsNullOrWhiteSpace(turn.Status)
                ? DescribeActions(actions)
                : Shorten(turn.Status!.Trim(), 60);

            ActionExecutionResult execution;
            if (actions.Count > 0)
            {
                var executor = CreateExecutor();
                execution = await executor.ExecuteAsync(actions, elements, ct).ConfigureAwait(true);
            }
            else
            {
                execution = new ActionExecutionResult(true, turn.Summary, 0);
            }

            var completed = turn.Done || hasDoneAction;
            history.Add(execution.Success
                ? new SlowBrainStep(stepIndex, summary, Success: true)
                : new SlowBrainStep(stepIndex, summary, Success: false, Error: execution.FinalMessage));

            UpdateActiveSlowState(goal, history, context);
            AppLog.Info(
                $"Slow Brain Schritt {stepIndex}/{maxSteps}: {Shorten(summary, 80)} " +
                $"[{DescribeActions(actions)}] → Erfolg={execution.Success}, Fertig={completed}.");

            if (completed && execution.Success)
            {
                var message = execution.FinalMessage ?? turn.Summary ?? turn.Status;
                _overlays.Cursor.Hide();
                if (!string.IsNullOrWhiteSpace(message))
                {
                    _overlays.ShowText(message.Trim());
                }
                else
                {
                    _overlays.HideAll();
                }

                return new OrchestrationResult(true, message, OrchestrationPath.Slow, stepIndex);
            }
        }

        _overlays.Cursor.Hide();
        _overlays.ShowText(MaxSlowStepsMessage);
        AppLog.Warn($"Slow Brain nach {maxSteps} Schritten ohne Abschluss abgebrochen.");
        return new OrchestrationResult(false, MaxSlowStepsMessage, OrchestrationPath.Slow, history.Count);
    }

    // ---------------------------------------------------------------------
    // Barge-in: fast brain evaluates, then abort / correct / replace
    // ---------------------------------------------------------------------

    private async Task<OrchestrationResult> HandleInterruptionCoreAsync(
        InterruptedRun interrupted,
        string newCommand,
        CancellationToken ct)
    {
        var trimmed = newCommand.Trim();

        if (_fastBrain is null)
        {
            return await ExecuteCoreAsync(trimmed, ct).ConfigureAwait(true);
        }

        _overlays.SetState(AgentVisualState.Working);
        UpdateActiveSlowState(interrupted.Goal, interrupted.History.ToList(), interrupted.Context);

        var frame = await _capture.CaptureActiveMonitorAsync(ct).ConfigureAwait(true);
        var elements = await _uiAutomation.GetForegroundElementsAsync(ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        var title = SafeWindowTitle();

        var evaluation = await _fastBrain
            .EvaluateInterruptionAsync(
                new InterruptionRequest(
                    interrupted.Goal,
                    trimmed,
                    frame,
                    elements,
                    interrupted.History,
                    title,
                    interrupted.Context),
                ct)
            .ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();

        AppLog.Info($"Barge-in-Entscheidung: {evaluation.Outcome} ({DescribeActions(evaluation.Actions)}).");

        switch (evaluation.Outcome)
        {
            case InterruptionOutcome.Abort:
            {
                _overlays.Cursor.Hide();
                _overlays.HideAll();
                return new OrchestrationResult(true, "Abgebrochen.", OrchestrationPath.None, interrupted.History.Count);
            }

            case InterruptionOutcome.CorrectAndContinue:
            {
                var history = interrupted.History.ToList();
                if (evaluation.Actions.Count > 0)
                {
                    var actions = evaluation.Actions.Take(FastBrainMaxActions).ToList();
                    var executor = CreateExecutor();
                    var execution = await executor.ExecuteAsync(actions, elements, ct).ConfigureAwait(true);
                    var summary = string.IsNullOrWhiteSpace(evaluation.Message)
                        ? $"Korrektur: {Shorten(trimmed, 40)}"
                        : Shorten(evaluation.Message!.Trim(), 60);
                    history.Add(execution.Success
                        ? new SlowBrainStep(history.Count + 1, summary, Success: true)
                        : new SlowBrainStep(history.Count + 1, summary, Success: false, Error: execution.FinalMessage));
                }

                var goal = string.IsNullOrWhiteSpace(evaluation.UpdatedGoal)
                    ? interrupted.Goal
                    : evaluation.UpdatedGoal!.Trim();
                var context = BuildContinuationContext(
                    interrupted.Context,
                    trimmed,
                    evaluation.UpdatedGoal,
                    evaluation.Message);

                return await RunSlowLoopAsync(goal, context, history, title, ct).ConfigureAwait(true);
            }

            case InterruptionOutcome.ReplaceTask:
            default:
                return await ExecuteCoreAsync(trimmed, ct).ConfigureAwait(true);
        }
    }

    private static string? BuildContinuationContext(
        string? previous,
        string newCommand,
        string? updatedGoal,
        string? message)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(previous))
        {
            parts.Add(previous.Trim());
        }

        parts.Add($"Der Nutzer hat unterbrochen mit: \"{Shorten(newCommand, 120)}\".");
        if (!string.IsNullOrWhiteSpace(updatedGoal))
        {
            parts.Add($"Aktualisiertes Ziel: {updatedGoal!.Trim()}.");
        }

        if (!string.IsNullOrWhiteSpace(message))
        {
            parts.Add($"Hinweis: {message!.Trim()}.");
        }

        return string.Join(' ', parts);
    }

    // ---------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------

    private ActionExecutor CreateExecutor()
    {
        var clickOptions = new ClickEngineOptions
        {
            DryRun = _options.DryRun,
            VerifyVisualClicks = _options.VerifyVisualClicks,
            DebugClickLog = _options.DebugClickLog
        };
        var clickEngine = new ClickEngine(
            _capture,
            _uiAutomation,
            _input,
            _overlays,
            _grounder,
            _decision,
            clickOptions,
            _debugLog);
        return new ActionExecutor(_input, _overlays, clickEngine, clickOptions);
    }

    private string? SafeWindowTitle()
    {
        try
        {
            var title = _windowTitleProvider();
            return string.IsNullOrWhiteSpace(title) ? null : title.Trim();
        }
        catch
        {
            return null;
        }
    }

    private static string DescribeActions(IReadOnlyList<AgentAction> actions)
    {
        if (actions.Count == 0)
        {
            return "Keine Aktion";
        }

        var parts = actions.Select(action => action switch
        {
            ClickIdAction click => $"Klick #{click.Id}",
            ClickTargetAction click => $"Klick auf {Shorten(click.Description, 30)}",
            DoubleClickAction => "Doppelklick",
            RightClickAction => "Rechtsklick",
            TypeTextAction => "Text eingeben",
            HotkeyAction hotkey => $"Hotkey {hotkey.Keys}",
            ScrollAction scroll => $"Scrollen {scroll.Direction}",
            VolumeAction volume => $"Lautstärke {volume.Command}",
            WaitAction wait => $"Warten {wait.Ms} ms",
            SayAction => "Status anzeigen",
            DoneAction => "Fertig",
            _ => "Aktion"
        });

        return Shorten(string.Join(", ", parts), 80);
    }

    private static string Shorten(string text, int maxLength)
    {
        var singleLine = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (singleLine.Length <= maxLength)
        {
            return singleLine;
        }

        return singleLine[..Math.Max(0, maxLength - 1)] + "…";
    }
}
