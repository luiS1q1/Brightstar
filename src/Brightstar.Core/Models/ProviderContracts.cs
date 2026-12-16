using Brightstar.Core.Actions;

namespace Brightstar.Core.Models;

/// <summary>A JPEG image passed to a multimodal model provider.</summary>
public sealed record ModelImage(byte[] JpegBytes, string MediaType, int Width, int Height);

/// <summary>Provider-neutral model request. Model providers are replaceable behind <see cref="IModelProvider"/>.</summary>
public sealed record ModelRequest(
    string SystemPrompt,
    string UserPrompt,
    IReadOnlyList<ModelImage>? Images = null,
    IReadOnlyList<UiElementInfo>? UiElements = null);

/// <summary>Provider-neutral model response.</summary>
public sealed record ModelResponse(string Text, string? FinishReason = null);

/// <summary>Abstraction for any language / multimodal model (Gemini, a local model, or a mock).</summary>
public interface IModelProvider
{
    string ProviderName { get; }

    Task<ModelResponse> GenerateAsync(ModelRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Request to locate a described target in a screenshot.</summary>
public sealed record GroundingRequest(
    ScreenFrame Frame,
    string TargetDescription,
    string? PreviousFailureHint = null);

/// <summary>Normalized (0..1000) target coordinates returned by a visual grounder.</summary>
public sealed record GroundingResult(
    bool Found,
    int NormalizedX,
    int NormalizedY,
    string? Reason = null,
    double LatencyMilliseconds = 0);

/// <summary>Visual grounding provider (stage 2 of the click engine).</summary>
public interface IGrounderProvider
{
    string ProviderName { get; }

    Task<GroundingResult> LocateAsync(GroundingRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Before/after screenshots for post-click verification (stage 3).</summary>
public sealed record DecisionRequest(
    ScreenFrame Before,
    ScreenFrame After,
    string TargetDescription);

/// <summary>Calibrated probability (0..1) that the click caused a visible change.</summary>
public sealed record DecisionResult(double Probability, double LatencyMilliseconds);

/// <summary>Decision provider that verifies whether a click had a visible effect.</summary>
public interface IDecisionProvider
{
    string ProviderName { get; }

    Task<DecisionResult> VerifyAsync(DecisionRequest request, CancellationToken cancellationToken = default);
}

// ---------------------------------------------------------------------------
// Milestone 3: router, fast brain and slow brain
// ---------------------------------------------------------------------------

/// <summary>Execution path chosen by the stage 1 router.</summary>
public enum RouterRoute
{
    Fast,
    Slow,
    AnswerOnly
}

/// <summary>Router input: German command, foreground window title and current screen.</summary>
public sealed record RouterRequest(string Command, string? WindowTitle, ScreenFrame Frame);

/// <summary>Router decision with optional reason, latency and fallback flag.</summary>
public sealed record RouterResult(
    RouterRoute Route,
    string? Reason = null,
    double LatencyMilliseconds = 0,
    bool UsedFallback = false);

/// <summary>Stage 1 router (fast vs. slow vs. answer-only).</summary>
public interface IRouterProvider
{
    string ProviderName { get; }

    Task<RouterResult> RouteAsync(RouterRequest request, CancellationToken cancellationToken = default);
}

public enum FastBrainMode
{
    Execute,
    AnswerOnly
}

/// <summary>Request to the fast brain: direct execution or an answer-only question.</summary>
public sealed record FastBrainRequest(
    string Command,
    ScreenFrame Frame,
    IReadOnlyList<UiElementInfo> UiElements,
    string? WindowTitle = null,
    FastBrainMode Mode = FastBrainMode.Execute,
    string? Context = null);

/// <summary>Fast brain result: 1–2 actions or a short German answer text.</summary>
public sealed record FastBrainResult(
    IReadOnlyList<AgentAction> Actions,
    string? AnswerText = null,
    double LatencyMilliseconds = 0);

public enum InterruptionOutcome
{
    Abort,
    CorrectAndContinue,
    ReplaceTask
}

/// <summary>Input for the fast brain's barge-in evaluation while a run is active.</summary>
public sealed record InterruptionRequest(
    string RunningGoal,
    string NewInput,
    ScreenFrame Frame,
    IReadOnlyList<UiElementInfo> UiElements,
    IReadOnlyList<SlowBrainStep>? History = null,
    string? WindowTitle = null,
    string? Context = null);

/// <summary>Fast brain decision for an interruption including optional correction actions.</summary>
public sealed record InterruptionResult(
    InterruptionOutcome Outcome,
    IReadOnlyList<AgentAction> Actions,
    string? UpdatedGoal = null,
    string? Message = null,
    double LatencyMilliseconds = 0);

/// <summary>Fast brain: direct 1–2 step actions, answer_only responses and barge-in evaluation.</summary>
public interface IFastBrainProvider
{
    string ProviderName { get; }

    Task<FastBrainResult> PlanAsync(FastBrainRequest request, CancellationToken cancellationToken = default);

    Task<InterruptionResult> EvaluateInterruptionAsync(InterruptionRequest request, CancellationToken cancellationToken = default);
}

/// <summary>One executed step in a slow-brain run (short summary plus result or error).</summary>
public sealed record SlowBrainStep(int Step, string Summary, bool Success = true, string? Error = null);

/// <summary>Input for one slow-brain round: goal, history, fresh screenshot and fresh UIA snapshot.</summary>
public sealed record SlowBrainRequest(
    string Goal,
    ScreenFrame Frame,
    IReadOnlyList<UiElementInfo> UiElements,
    IReadOnlyList<SlowBrainStep> History,
    string? WindowTitle = null,
    string? Context = null);

/// <summary>Slow-brain turn: 1–3 next actions, optional short status, done flag and summary.</summary>
public sealed record SlowBrainTurn(
    IReadOnlyList<AgentAction> Actions,
    string? Status = null,
    bool Done = false,
    string? Summary = null,
    double LatencyMilliseconds = 0);

/// <summary>Slow brain: plans the next 1–3 actions of a multi-step task.</summary>
public interface ISlowBrainProvider
{
    string ProviderName { get; }

    Task<SlowBrainTurn> PlanNextAsync(SlowBrainRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Result of a speech-to-text transcription.</summary>
public sealed record TranscriptionResult(string Text, string Language, double? Confidence = null);

/// <summary>Abstraction for speech-to-text engines.</summary>
public interface ISpeechToTextService
{
    string ProviderName { get; }

    Task<TranscriptionResult> TranscribeAsync(
        ReadOnlyMemory<byte> pcm16Audio,
        int sampleRate,
        string language = "de",
        CancellationToken cancellationToken = default);
}

/// <summary>Source of normalized (0..1) audio amplitude for the wave visualizer.</summary>
public interface IAudioLevelSource
{
    string SourceName { get; }

    /// <summary>True for synthetic test amplitude, false for a real microphone.</summary>
    bool IsMock { get; }

    /// <summary>Returns the current normalized level between 0 and 1.</summary>
    float GetLevel(double timeSeconds);
}
