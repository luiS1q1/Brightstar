namespace Brightstar.Core.Models;

/// <summary>Visual states of the floating top-center pill.</summary>
public enum AgentVisualState
{
    /// <summary>Completely invisible. The default while the agent is idle.</summary>
    Hidden,

    /// <summary>Calm, gently breathing center line.</summary>
    Idle,

    /// <summary>Same calm center line, slightly more alert. The agent is working.</summary>
    Working,

    /// <summary>Animated sine waves, modulated by the current audio amplitude.</summary>
    Active,

    /// <summary>Push-to-talk / listening state. Animated waves driven by microphone amplitude.</summary>
    Listening,

    /// <summary>Morphed text pill showing a short answer or status message.</summary>
    Text
}
