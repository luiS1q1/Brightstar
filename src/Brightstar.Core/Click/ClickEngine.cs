using System.Diagnostics;
using Brightstar.Core.Automation;
using Brightstar.Core.Capture;
using Brightstar.Core.Input;
using Brightstar.Core.Interop;
using Brightstar.Core.Models;
using Brightstar.Core.Overlay;

namespace Brightstar.Core.Click;

/// <summary>
/// 3-stage click engine:
/// 1) UIA direct click in the centre of the element bounds (fast, no API call).
/// 2) Visual grounding with a screenshot when no unique UIA match exists; the custom cursor
///    glides to the mapped physical pixel, pulses and the click engine sends the real click.
/// 3) Post-click verification with before/after screenshots; a score below the threshold
///    triggers at most one retry with a fresh screenshot and a failure hint for the grounder.
/// </summary>
public sealed class ClickEngine
{
    private readonly IScreenCaptureService _capture;
    private readonly IUiAutomationService _uiAutomation;
    private readonly IInputEngine _input;
    private readonly IOverlayService _overlays;
    private readonly IGrounderProvider? _grounder;
    private readonly IDecisionProvider? _decision;
    private readonly ClickEngineOptions _options;
    private readonly ClickDebugLog? _debugLog;
    private readonly Func<ScreenPoint> _cursorPositionProvider;

    public ClickEngine(
        IScreenCaptureService capture,
        IUiAutomationService uiAutomation,
        IInputEngine input,
        IOverlayService overlays,
        IGrounderProvider? grounder,
        IDecisionProvider? decision,
        ClickEngineOptions? options = null,
        ClickDebugLog? debugLog = null,
        Func<ScreenPoint>? cursorPositionProvider = null)
    {
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
        _uiAutomation = uiAutomation ?? throw new ArgumentNullException(nameof(uiAutomation));
        _input = input ?? throw new ArgumentNullException(nameof(input));
        _overlays = overlays ?? throw new ArgumentNullException(nameof(overlays));
        _grounder = grounder;
        _decision = decision;
        _options = options ?? new ClickEngineOptions();
        _debugLog = debugLog;
        _cursorPositionProvider = cursorPositionProvider ?? MonitorService.GetCursorPosition;
    }

    public async Task<ClickOutcome> ClickAsync(ClickRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        var stopwatch = Stopwatch.StartNew();

        // ---- Stage 1: UIA direct click ------------------------------------------------
        var elements = request.UiElements;
        if (elements is null && (request.ElementId is not null || !string.IsNullOrWhiteSpace(request.Description)))
        {
            elements = await _uiAutomation.GetForegroundElementsAsync(cancellationToken).ConfigureAwait(true);
        }

        var target = ResolveUiaTarget(elements, request);
        if (target is not null)
        {
            var point = CenterOf(target.Bounds);
            try
            {
                // Same clean visual feedback as stage 2: glide to the target, pulse, click.
                var startPoint = _cursorPositionProvider();
                await _overlays.Cursor
                    .ShowAsync(startPoint, point, _options.ClickLabel, TimeSpan.FromMilliseconds(130), cancellationToken)
                    .ConfigureAwait(true);

                var pulseTask = _overlays.Cursor.PulseClickAsync(cancellationToken);
                if (!_options.DryRun)
                {
                    await ExecuteClickAsync(request.Kind, point, cancellationToken).ConfigureAwait(true);
                }

                await pulseTask.ConfigureAwait(true);
            }
            finally
            {
                _overlays.Cursor.Hide();
            }

            stopwatch.Stop();
            var outcome = new ClickOutcome(
                Success: true,
                Stage: ClickStage.Uia,
                Point: point,
                LatencyMilliseconds: stopwatch.Elapsed.TotalMilliseconds);
            WriteDebug(request, outcome, normalizedX: null, normalizedY: null);
            return outcome;
        }

        // A click_id without a label cannot be grounded visually.
        if (request.ElementId is not null && string.IsNullOrWhiteSpace(request.Description))
        {
            stopwatch.Stop();
            var missing = new ClickOutcome(
                Success: false,
                Stage: null,
                Point: null,
                LatencyMilliseconds: stopwatch.Elapsed.TotalMilliseconds,
                Message: $"Element #{request.ElementId} nicht gefunden.");
            WriteDebug(request, missing, normalizedX: null, normalizedY: null);
            return missing;
        }

        // ---- Stage 2 + 3: visual grounding, click, verification ------------------------
        return await VisualClickAsync(request, stopwatch, cancellationToken).ConfigureAwait(true);
    }

    private async Task<ClickOutcome> VisualClickAsync(
        ClickRequest request,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        var description = request.Description?.Trim() ?? string.Empty;
        var maxAttempts = 1 + Math.Max(0, _options.MaxGroundingRetries);
        var retries = 0;
        string? failureHint = null;
        var lastNormalizedX = 0;
        var lastNormalizedY = 0;
        ScreenPoint? lastPoint = null;
        double? lastScore = null;

        try
        {
            for (var attempt = 0; attempt < maxAttempts; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (attempt > 0)
                {
                    retries++;
                }

                // Fresh screenshot for every attempt.
                var beforeFrame = await _capture.CaptureActiveMonitorAsync(cancellationToken).ConfigureAwait(true);
                cancellationToken.ThrowIfCancellationRequested();

                GroundingResult? grounding = null;
                if (_grounder is not null)
                {
                    grounding = await _grounder
                        .LocateAsync(new GroundingRequest(beforeFrame, description, failureHint), cancellationToken)
                        .ConfigureAwait(true);
                }

                int normalizedX;
                int normalizedY;
                if (grounding is { Found: true })
                {
                    normalizedX = Math.Clamp(grounding.NormalizedX, 0, CoordinateMapper.NormalizedMax);
                    normalizedY = Math.Clamp(grounding.NormalizedY, 0, CoordinateMapper.NormalizedMax);
                }
                else if (request.NormalizedX is int hintX && request.NormalizedY is int hintY)
                {
                    // Grounder did not find the target, but the planner supplied a coordinate hint.
                    normalizedX = Math.Clamp(hintX, 0, CoordinateMapper.NormalizedMax);
                    normalizedY = Math.Clamp(hintY, 0, CoordinateMapper.NormalizedMax);
                }
                else
                {
                    stopwatch.Stop();
                    var notFound = new ClickOutcome(
                        Success: false,
                        Stage: ClickStage.Visual,
                        Point: lastPoint,
                        LatencyMilliseconds: stopwatch.Elapsed.TotalMilliseconds,
                        VerifyScore: lastScore,
                        Retries: retries,
                        Message: $"Ziel nicht gefunden: {Shorten(description, 40)}");
                    WriteDebug(request, notFound, lastNormalizedX, lastNormalizedY);
                    return notFound;
                }

                var targetPoint = CoordinateMapper.NormalizedToPhysical(normalizedX, normalizedY, beforeFrame.MonitorBounds);
                lastNormalizedX = normalizedX;
                lastNormalizedY = normalizedY;
                lastPoint = targetPoint;

                // Cursor glides to the target; retries reuse the visible cursor.
                var label = attempt == 0 ? _options.ClickLabel : "Nochmal…";
                var startPoint = _cursorPositionProvider();
                if (attempt == 0)
                {
                    await _overlays.Cursor
                        .ShowAsync(startPoint, targetPoint, label, TimeSpan.FromMilliseconds(150), cancellationToken)
                        .ConfigureAwait(true);
                }
                else
                {
                    await _overlays.Cursor
                        .MoveToAsync(targetPoint, label, TimeSpan.FromMilliseconds(150), cancellationToken)
                        .ConfigureAwait(true);
                }

                // Start the white click ring, then send the real click (or only the pulse in dry-run).
                var pulseTask = _overlays.Cursor.PulseClickAsync(cancellationToken);
                if (!_options.DryRun)
                {
                    await ExecuteClickAsync(request.Kind, targetPoint, cancellationToken).ConfigureAwait(true);
                }

                await pulseTask.ConfigureAwait(true);

                // Dry-run and disabled verification finish after the visual click.
                if (_options.DryRun || !_options.VerifyVisualClicks || _decision is null)
                {
                    stopwatch.Stop();
                    var done = new ClickOutcome(
                        Success: true,
                        Stage: ClickStage.Visual,
                        Point: targetPoint,
                        LatencyMilliseconds: stopwatch.Elapsed.TotalMilliseconds,
                        VerifyScore: null,
                        Retries: retries);
                    WriteDebug(request, done, normalizedX, normalizedY);
                    return done;
                }

                // ---- Stage 3: post-click verification -----------------------------------
                await Task.Delay(Math.Max(0, _options.VerifyDelayMs), cancellationToken).ConfigureAwait(true);
                var afterFrame = await _capture.CaptureActiveMonitorAsync(cancellationToken).ConfigureAwait(true);
                var decision = await _decision
                    .VerifyAsync(new DecisionRequest(beforeFrame, afterFrame, description), cancellationToken)
                    .ConfigureAwait(true);
                lastScore = decision.Probability;

                if (decision.Probability >= _options.VerifyThreshold)
                {
                    stopwatch.Stop();
                    var verified = new ClickOutcome(
                        Success: true,
                        Stage: ClickStage.Visual,
                        Point: targetPoint,
                        LatencyMilliseconds: stopwatch.Elapsed.TotalMilliseconds,
                        VerifyScore: decision.Probability,
                        Retries: retries);
                    WriteDebug(request, verified, normalizedX, normalizedY);
                    return verified;
                }

                failureHint =
                    $"Der vorherige Klick bei ({normalizedX}, {normalizedY}) (normiert 0..1000) hatte keinen sichtbaren Effekt " +
                    $"(Wahrscheinlichkeit {decision.Probability:0.00}). Wähle eine andere Stelle oder ein anderes Element.";
            }

            // Both the initial click and the single retry failed verification: stop cleanly.
            stopwatch.Stop();
            var failed = new ClickOutcome(
                Success: false,
                Stage: ClickStage.Visual,
                Point: lastPoint,
                LatencyMilliseconds: stopwatch.Elapsed.TotalMilliseconds,
                VerifyScore: lastScore,
                Retries: retries,
                Message: "Klick hatte keine sichtbare Wirkung. Ich habe abgebrochen.");
            WriteDebug(request, failed, lastNormalizedX, lastNormalizedY);
            return failed;
        }
        finally
        {
            _overlays.Cursor.Hide();
        }
    }

    private static UiElementInfo? ResolveUiaTarget(IReadOnlyList<UiElementInfo>? elements, ClickRequest request)
    {
        if (elements is null || elements.Count == 0)
        {
            return null;
        }

        if (request.ElementId is int id)
        {
            var byId = elements.FirstOrDefault(element => element.Index == id);
            if (byId is not null)
            {
                return byId;
            }
        }

        if (!string.IsNullOrWhiteSpace(request.Description))
        {
            return UiElementMatcher.FindUnique(elements, request.Description);
        }

        return null;
    }

    private Task ExecuteClickAsync(ClickKind kind, ScreenPoint point, CancellationToken cancellationToken) => kind switch
    {
        ClickKind.Double => _input.DoubleClickAsync(point, cancellationToken),
        ClickKind.Right => _input.RightClickAsync(point, cancellationToken),
        _ => _input.ClickAsync(point, cancellationToken)
    };

    private static ScreenPoint CenterOf(ScreenRect bounds) =>
        new(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);

    private static string Shorten(string text, int maxLength)
    {
        var singleLine = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (singleLine.Length == 0)
        {
            return "unbenannt";
        }

        return singleLine.Length <= maxLength ? singleLine : singleLine[..(maxLength - 1)] + "…";
    }

    private void WriteDebug(ClickRequest request, ClickOutcome outcome, int? normalizedX, int? normalizedY)
    {
        if (!_options.DebugClickLog || _debugLog is null)
        {
            return;
        }

        _debugLog.Write(new ClickDebugEntry(
            Timestamp: DateTimeOffset.Now,
            Stage: outcome.Stage is null ? 0 : (int)outcome.Stage.Value,
            LatencyMs: outcome.LatencyMilliseconds,
            X: outcome.Point?.X,
            Y: outcome.Point?.Y,
            NormalizedX: normalizedX,
            NormalizedY: normalizedY,
            VerifyScore: outcome.VerifyScore,
            Retries: outcome.Retries,
            Success: outcome.Success,
            Target: Shorten(request.Description, 120),
            DryRun: _options.DryRun));
    }
}
