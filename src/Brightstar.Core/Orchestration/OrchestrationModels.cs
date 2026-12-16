using Brightstar.Core.Configuration;
using Brightstar.Core.Models;

namespace Brightstar.Core.Orchestration;

/// <summary>Path that produced the final result of an orchestrated command.</summary>
public enum OrchestrationPath
{
    None,
    Instant,
    Fast,
    Slow,
    AnswerOnly
}

/// <summary>Final result of one orchestrated command. <see cref="Paused"/> marks a barge-in pause.</summary>
public sealed record OrchestrationResult(
    bool Success,
    string? Message = null,
    OrchestrationPath Path = OrchestrationPath.None,
    int Steps = 0,
    bool Paused = false);

/// <summary>Snapshot of a paused run used for barge-in evaluation.</summary>
public sealed record InterruptedRun(
    string Goal,
    bool WasSlow,
    IReadOnlyList<SlowBrainStep> History,
    string? Context = null);

/// <summary>Runtime knobs for <see cref="AgentOrchestrator"/>.</summary>
public sealed record AgentOrchestratorOptions
{
    public bool DryRun { get; init; }

    public bool VerifyVisualClicks { get; init; } = true;

    public bool DebugClickLog { get; init; }

    public int MaxSlowBrainSteps { get; init; } = BrightstarConfig.DefaultMaxSlowBrainSteps;
}
