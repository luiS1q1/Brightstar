using Brightstar.Core.Models;

namespace Brightstar.Core.Click;

/// <summary>Stage of the 3-stage click engine: 1 = UIA direct click, 2 = visual grounding.</summary>
public enum ClickStage
{
    Uia = 1,
    Visual = 2
}

public enum ClickKind
{
    Left,
    Double,
    Right
}

/// <summary>One click request, optionally backed by a UIA snapshot.</summary>
public sealed record ClickRequest(
    string Description,
    int? ElementId = null,
    int? NormalizedX = null,
    int? NormalizedY = null,
    ClickKind Kind = ClickKind.Left,
    IReadOnlyList<UiElementInfo>? UiElements = null);

/// <summary>Outcome of one click including stage, coordinates, latency and verify score.</summary>
public sealed record ClickOutcome(
    bool Success,
    ClickStage? Stage,
    ScreenPoint? Point,
    double LatencyMilliseconds,
    double? VerifyScore = null,
    int Retries = 0,
    string? Message = null);

/// <summary>Tuning knobs for the click engine and action executor.</summary>
public sealed record ClickEngineOptions
{
    /// <summary>No real mouse/keyboard input; visual clicks only show cursor and pulse.</summary>
    public bool DryRun { get; init; }

    /// <summary>Run stage 3 (post-click verification) after a stage 2 click.</summary>
    public bool VerifyVisualClicks { get; init; } = true;

    /// <summary>Write clicks.jsonl debug lines.</summary>
    public bool DebugClickLog { get; init; }

    /// <summary>Delay between a stage 2 click and the after screenshot.</summary>
    public int VerifyDelayMs { get; init; } = 200;

    /// <summary>Verify scores below this value trigger at most one retry.</summary>
    public double VerifyThreshold { get; init; } = 0.5;

    /// <summary>Maximum number of extra visual attempts after a failed verification (default 1).</summary>
    public int MaxGroundingRetries { get; init; } = 1;

    /// <summary>Short cursor label while gliding to a visual target.</summary>
    public string ClickLabel { get; init; } = "Klicke…";
}

/// <summary>Result of executing an action plan.</summary>
public sealed record ActionExecutionResult(bool Success, string? FinalMessage = null, int ExecutedActions = 0);
