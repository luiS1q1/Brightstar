using Brightstar.Core.Audio;
using Brightstar.Core.Diagnostics;
using Brightstar.Core.Models;
using Brightstar.Core.Overlay;
using Brightstar.Core.Speech;

namespace Brightstar.Core.Orchestration;

/// <summary>Runtime knobs for the streaming voice coordinator.</summary>
public sealed record StreamingVoiceOptions
{
    public bool EnableEagerExecution { get; init; } = true;

    public float EagerEmitThreshold { get; init; } = 0.85f;

    public int EagerStabilityCount { get; init; } = 2;
}

/// <summary>
/// Connects microphone PCM → local streaming STT → eager command splitter → AgentOrchestrator.
/// Eager execution fires only after a stable window of identical EmitPrefix partials and only for
/// safe, reversible commands. AbortReplace never triggers eager execution; a running task is
/// paused immediately and the final transcript is routed through barge-in handling.
/// </summary>
public sealed class StreamingVoiceCoordinator : IDisposable
{
    private static readonly string[] Connectors =
    {
        "und dann", "und danach", "als nächstes", "als naechstes",
        "danach", "anschließend", "anschliessend", "daraufhin",
        "und", "dann", "bitte", "noch", "mal"
    };

    private readonly IStreamingSpeechRecognizer _recognizer;
    private readonly IEagerCommandSplitter _splitter;
    private readonly AgentOrchestrator _orchestrator;
    private readonly IOverlayService _overlays;
    private readonly StreamingVoiceOptions _options;
    private readonly IMicrophoneCapture? _microphone;
    private readonly SynchronizationContext? _syncContext;

    private readonly object _sync = new();
    private readonly object _pendingLock = new();
    private CancellationTokenSource _abortCts = new();
    private Task _pending = Task.CompletedTask;

    private volatile bool _listening;
    private bool _flushingFinal;
    private bool _disposed;
    private long _epoch;
    private bool _utteranceHadFinal;
    private bool _bargeInDuringUtterance;
    private string? _candidateCmd1;
    private int _candidateCount;
    private bool _eagerTriggered;
    private string? _eagerExecutedCmd1;

    public StreamingVoiceCoordinator(
        IStreamingSpeechRecognizer recognizer,
        IEagerCommandSplitter splitter,
        AgentOrchestrator orchestrator,
        IOverlayService overlays,
        StreamingVoiceOptions? options = null,
        IMicrophoneCapture? microphone = null,
        SynchronizationContext? synchronizationContext = null)
    {
        _recognizer = recognizer ?? throw new ArgumentNullException(nameof(recognizer));
        _splitter = splitter ?? throw new ArgumentNullException(nameof(splitter));
        _orchestrator = orchestrator ?? throw new ArgumentNullException(nameof(orchestrator));
        _overlays = overlays ?? throw new ArgumentNullException(nameof(overlays));
        _options = options ?? new StreamingVoiceOptions();
        _microphone = microphone;
        _syncContext = synchronizationContext;

        _recognizer.PartialTranscriptReceived += OnPartialTranscriptReceived;
        _recognizer.FinalTranscriptReceived += OnFinalTranscriptReceived;
        if (_microphone is not null)
        {
            _microphone.SamplesAvailable += OnSamplesAvailable;
        }
    }

    public bool IsListening => _listening;

    public bool IsEagerEnabled => _options.EnableEagerExecution;

    public void StartListening()
    {
        if (_disposed) return;

        lock (_sync)
        {
            if (_disposed || _listening) return;

            _listening = true;
            _utteranceHadFinal = false;
            _bargeInDuringUtterance = false;
            ResetUtteranceEagerStateLocked();
        }

        try
        {
            _recognizer.Reset();
        }
        catch (Exception ex)
        {
            AppLog.Error("STT-Reset beim Start der Spracheingabe fehlgeschlagen", ex);
        }

        _overlays.SetState(AgentVisualState.Listening);

        try
        {
            _microphone?.Start();
        }
        catch (Exception ex)
        {
            AppLog.Error("Mikrofon konnte nicht gestartet werden", ex);
        }
    }

    public void StopListening()
    {
        if (_disposed) return;

        bool wasListening;
        lock (_sync)
        {
            wasListening = _listening;
            _listening = false;
            _flushingFinal = wasListening;
        }

        if (!wasListening) return;

        try
        {
            _microphone?.Stop();
        }
        catch (Exception ex)
        {
            AppLog.Error("Mikrofon konnte nicht gestoppt werden", ex);
        }

        try
        {
            // Flushes the pending partial as final transcript.
            _recognizer.CompleteUtterance();
        }
        catch (Exception ex)
        {
            AppLog.Error("STT-Abschluss fehlgeschlagen", ex);
        }
        finally
        {
            lock (_sync)
            {
                _flushingFinal = false;
            }
        }

        bool hadFinal;
        lock (_sync)
        {
            hadFinal = _utteranceHadFinal;
        }

        if (!hadFinal && !_orchestrator.IsBusy)
        {
            _overlays.SetState(AgentVisualState.Hidden);
        }
    }

    /// <summary>Immediate abort (double Esc): stops capture, resets STT and cancels pending work.</summary>
    public void Abort()
    {
        if (_disposed) return;

        CancellationTokenSource cts;
        lock (_sync)
        {
            _listening = false;
            _flushingFinal = false;
            _utteranceHadFinal = false;
            _bargeInDuringUtterance = false;
            ResetUtteranceEagerStateLocked();
            _epoch++;
            cts = _abortCts;
            _abortCts = new CancellationTokenSource();
        }

        try
        {
            _microphone?.Stop();
        }
        catch (Exception ex)
        {
            AppLog.Error("Mikrofon konnte beim Abbruch nicht gestoppt werden", ex);
        }

        try
        {
            _recognizer.Reset();
        }
        catch (Exception ex)
        {
            AppLog.Error("STT-Reset beim Abbruch fehlgeschlagen", ex);
        }

        try
        {
            cts.Cancel();
        }
        catch
        {
            // Cancellation must never throw during emergency stop.
        }
    }

    /// <summary>Waits for the currently queued eager/final command work (used by tests).</summary>
    public Task WaitForPendingAsync()
    {
        lock (_pendingLock)
        {
            return _pending;
        }
    }

    private void OnSamplesAvailable(float[] samples)
    {
        if (_disposed || !_listening || samples.Length == 0)
        {
            return;
        }

        try
        {
            _recognizer.AcceptWaveform(samples);
        }
        catch (Exception ex)
        {
            AppLog.Error("Audio-Feed an das STT fehlgeschlagen", ex);
        }
    }

    private void OnPartialTranscriptReceived(string text) => Dispatch(() => ProcessPartial(text));

    private void OnFinalTranscriptReceived(string text) => Dispatch(() => ProcessFinal(text));

    private void Dispatch(Action action)
    {
        if (_syncContext is not null && SynchronizationContext.Current != _syncContext)
        {
            _syncContext.Post(_ => action(), null);
        }
        else
        {
            action();
        }
    }

    private void ProcessPartial(string text)
    {
        if (_disposed || !_listening || string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        EagerSplitDecision decision;
        try
        {
            decision = _splitter.Decide(text);
        }
        catch (Exception ex)
        {
            AppLog.Error("Eager-Splitter fehlgeschlagen", ex);
            return;
        }

        AppLog.Info(
            $"STT partial: \"{Shorten(text, 160)}\" → {decision.Gate} ({decision.Confidence:0.00}), " +
            $"CMD1=\"{Shorten(decision.Cmd1Text, 60)}\", Rest=\"{Shorten(decision.RemainderText, 60)}\".");

        var busy = _orchestrator.IsBusy;

        if (decision.Gate == EagerGate.AbortReplace)
        {
            // AbortReplace never fires an eager trigger. A running task is paused right away;
            // the final transcript is then steered through barge-in handling.
            lock (_sync)
            {
                ResetStabilityLocked();
                if (busy)
                {
                    _bargeInDuringUtterance = true;
                }
            }

            if (busy)
            {
                _orchestrator.PauseActiveRun();
                AppLog.Info("Sprach-Barge-in: AbortReplace, laufender Task wird pausiert.");
            }

            return;
        }

        if (decision.Gate != EagerGate.EmitPrefix ||
            decision.Confidence < _options.EagerEmitThreshold ||
            string.IsNullOrWhiteSpace(decision.Cmd1Text))
        {
            lock (_sync)
            {
                ResetStabilityLocked();
            }

            return;
        }

        var cmd1 = decision.Cmd1Text.Trim();
        string? fireCommand = null;
        var guardBlocked = false;

        lock (_sync)
        {
            if (string.Equals(_candidateCmd1, cmd1, StringComparison.OrdinalIgnoreCase))
            {
                _candidateCount++;
            }
            else
            {
                _candidateCmd1 = cmd1;
                _candidateCount = 1;
            }

            var required = Math.Max(1, _options.EagerStabilityCount);
            var reversible = ReversibleActionGuard.IsReversible(cmd1);
            if (_options.EnableEagerExecution && _candidateCount >= required && !_eagerTriggered)
            {
                if (reversible)
                {
                    _eagerTriggered = true;
                    _eagerExecutedCmd1 = cmd1;
                    if (busy)
                    {
                        _bargeInDuringUtterance = true;
                    }

                    fireCommand = cmd1;
                }
                else if (_candidateCount == required)
                {
                    guardBlocked = true;
                }
            }
        }

        if (guardBlocked)
        {
            AppLog.Info(
                $"Eager-Guard: \"{Shorten(cmd1, 80)}\" ist nicht reversibel und wartet auf das Final-Transkript.");
        }

        if (fireCommand is null)
        {
            return;
        }

        if (busy)
        {
            _orchestrator.PauseActiveRun();
        }

        var epoch = CurrentEpoch();
        AppLog.Info(
            $"Eager-Trigger: \"{Shorten(fireCommand, 80)}\" " +
            $"(Confidence {decision.Confidence:0.00}, stabil nach {_candidateCount} Partials).");
        Enqueue(() => ExecuteCommandAsync(fireCommand, busy, epoch));
    }

    private void ProcessFinal(string text)
    {
        var trimmed = text?.Trim() ?? string.Empty;

        string? eagerCmd;
        bool hadEager;
        bool bargeIn;

        lock (_sync)
        {
            if (_disposed || (!_listening && !_flushingFinal)) return;

            _utteranceHadFinal = true;
            eagerCmd = _eagerExecutedCmd1;
            hadEager = _eagerTriggered;
            bargeIn = _bargeInDuringUtterance || _orchestrator.IsBusy;

            ResetStabilityLocked();
            _eagerTriggered = false;
            _eagerExecutedCmd1 = null;
            _bargeInDuringUtterance = false;
        }

        AppLog.Info($"STT final: \"{Shorten(trimmed, 180)}\"");

        if (trimmed.Length == 0)
        {
            _overlays.SetState(AgentVisualState.Hidden);
            return;
        }

        var epoch = CurrentEpoch();

        if (hadEager && !string.IsNullOrWhiteSpace(eagerCmd))
        {
            EagerSplitDecision? finalDecision = null;
            if (_splitter.IsAvailable)
            {
                try
                {
                    finalDecision = _splitter.Decide(trimmed);
                }
                catch (Exception ex)
                {
                    AppLog.Error("Eager-Splitter bei Final-Transkript fehlgeschlagen", ex);
                }
            }

            var remainder = ComputeRemainder(trimmed, eagerCmd!, finalDecision);
            if (string.IsNullOrWhiteSpace(remainder))
            {
                AppLog.Info("Sprachbefehl: CMD1 wurde bereits eager ausgeführt, kein Rest übrig.");
                return;
            }

            AppLog.Info($"Sprachbefehl: CMD1 eager ausgeführt, Rest=\"{Shorten(remainder, 120)}\".");
            Enqueue(() => ExecuteCommandAsync(remainder, bargeIn, epoch));
            return;
        }

        Enqueue(() => ExecuteCommandAsync(trimmed, bargeIn, epoch));
    }

    private async Task ExecuteCommandAsync(string command, bool bargeIn, long epoch)
    {
        CancellationToken ct;
        lock (_sync)
        {
            if (_disposed || epoch != _epoch)
            {
                return;
            }

            ct = _abortCts.Token;
        }

        try
        {
            OrchestrationResult result;
            if (bargeIn || _orchestrator.IsBusy)
            {
                _orchestrator.PauseActiveRun();
                result = await _orchestrator.HandleInterruptionAsync(command, ct).ConfigureAwait(true);
            }
            else
            {
                result = await _orchestrator.SubmitAsync(command, ct).ConfigureAwait(true);
            }

            AppLog.Info(
                $"Sprachbefehl abgeschlossen: Pfad={result.Path}, Erfolg={result.Success}, Schritte={result.Steps}.");

            if (!result.Success &&
                result.Path == OrchestrationPath.None &&
                !string.IsNullOrWhiteSpace(result.Message) &&
                !ct.IsCancellationRequested)
            {
                _overlays.ShowText(result.Message!);
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled by double Esc or shutdown.
        }
        catch (Exception ex)
        {
            AppLog.Error("Sprachbefehl fehlgeschlagen", ex);
            if (!ct.IsCancellationRequested)
            {
                _overlays.Cursor.Hide();
                _overlays.ShowText("Befehl fehlgeschlagen. Details im Log.");
            }
        }
    }

    private void Enqueue(Func<Task> action)
    {
        lock (_pendingLock)
        {
            _pending = RunAfterAsync(_pending, action);
        }
    }

    private static async Task RunAfterAsync(Task previous, Func<Task> action)
    {
        try
        {
            await previous;
        }
        catch
        {
            // Previous command errors are already logged by ExecuteCommandAsync.
        }

        await action();
    }

    private long CurrentEpoch()
    {
        lock (_sync)
        {
            return _epoch;
        }
    }

    private void ResetStabilityLocked()
    {
        _candidateCmd1 = null;
        _candidateCount = 0;
    }

    private void ResetUtteranceEagerStateLocked()
    {
        ResetStabilityLocked();
        _eagerTriggered = false;
        _eagerExecutedCmd1 = null;
    }

    /// <summary>
    /// Returns the part after the already executed CMD1 plus connector(s), or null when nothing
    /// remains. CMD1 is never submitted a second time.
    /// </summary>
    public static string? ComputeRemainder(string finalText, string eagerCmd1, EagerSplitDecision? finalDecision)
    {
        var final = finalText?.Trim() ?? string.Empty;
        var cmd = eagerCmd1?.Trim() ?? string.Empty;
        if (final.Length == 0 || cmd.Length == 0)
        {
            return null;
        }

        string remainder;

        if (finalDecision is not null &&
            !string.IsNullOrWhiteSpace(finalDecision.RemainderText) &&
            string.Equals(
                NormalizeSpaces(finalDecision.Cmd1Text),
                NormalizeSpaces(cmd),
                StringComparison.OrdinalIgnoreCase))
        {
            remainder = finalDecision.RemainderText;
        }
        else
        {
            var index = IndexOfWordSequence(final, cmd);
            if (index < 0)
            {
                // The final transcript no longer contains the eager prefix. Never run CMD1 twice.
                return finalDecision is not null && !string.IsNullOrWhiteSpace(finalDecision.RemainderText)
                    ? NullIfEmpty(StripConnectors(finalDecision.RemainderText))
                    : null;
            }

            remainder = final[(index + cmd.Length)..];
        }

        return NullIfEmpty(StripConnectors(remainder));
    }

    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string NormalizeSpaces(string? text) =>
        string.Join(' ', (text ?? string.Empty).ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static int IndexOfWordSequence(string text, string phrase)
    {
        var searchFrom = 0;
        while (searchFrom <= text.Length - phrase.Length)
        {
            var index = text.IndexOf(phrase, searchFrom, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                return -1;
            }

            var beforeOk = index == 0 || !char.IsLetterOrDigit(text[index - 1]);
            var afterIndex = index + phrase.Length;
            var afterOk = afterIndex >= text.Length || !char.IsLetterOrDigit(text[afterIndex]);
            if (beforeOk && afterOk)
            {
                return index;
            }

            searchFrom = index + 1;
        }

        return -1;
    }

    private static string StripConnectors(string text)
    {
        var trimmed = TrimLeadingSeparators(text);
        var changed = true;

        while (changed && trimmed.Length > 0)
        {
            changed = false;
            foreach (var connector in Connectors)
            {
                if (trimmed.StartsWith(connector, StringComparison.OrdinalIgnoreCase) &&
                    (trimmed.Length == connector.Length || !char.IsLetterOrDigit(trimmed[connector.Length])))
                {
                    trimmed = TrimLeadingSeparators(trimmed[connector.Length..]);
                    changed = true;
                    break;
                }
            }
        }

        return trimmed.Trim();
    }

    private static string TrimLeadingSeparators(string text)
    {
        var index = 0;
        while (index < text.Length &&
               (char.IsWhiteSpace(text[index]) || char.IsPunctuation(text[index]) || char.IsSymbol(text[index])))
        {
            index++;
        }

        return text[index..];
    }

    private static string Shorten(string text, int maxLength)
    {
        var singleLine = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return singleLine.Length <= maxLength ? singleLine : singleLine[..Math.Max(0, maxLength - 1)] + "…";
    }

    public void Dispose()
    {
        if (_disposed) return;

        Abort();
        _disposed = true;

        _recognizer.PartialTranscriptReceived -= OnPartialTranscriptReceived;
        _recognizer.FinalTranscriptReceived -= OnFinalTranscriptReceived;
        if (_microphone is not null)
        {
            _microphone.SamplesAvailable -= OnSamplesAvailable;
        }

        try
        {
            _recognizer.Dispose();
        }
        catch
        {
            // Best effort during shutdown.
        }

        try
        {
            _splitter.Dispose();
        }
        catch
        {
            // Best effort during shutdown.
        }

        lock (_sync)
        {
            _abortCts.Dispose();
        }
    }
}
