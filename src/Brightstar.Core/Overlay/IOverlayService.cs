using Brightstar.Core.Models;

namespace Brightstar.Core.Overlay;

/// <summary>Top-center pill and custom cursor overlays. Idle means everything is completely hidden.</summary>
public interface IOverlayService
{
    AgentVisualState CurrentState { get; }

    ICursorOverlay Cursor { get; }

    /// <summary>Shows a visual state (Hidden, Idle, Working, Active, Listening). Use ShowText for Text.</summary>
    void SetState(AgentVisualState state);

    /// <summary>Morphs the pill to a clean text pill. It hides itself automatically after 3–4 seconds.</summary>
    void ShowText(string text);

    void ShowText(string text, TimeSpan duration);

    void HideTop();

    /// <summary>Immediate emergency hide: top pill and cursor vanish at once, without animation.</summary>
    void HideAll();
}

/// <summary>Action cursor that is visible only while the agent acts.</summary>
public interface ICursorOverlay
{
    bool IsVisible { get; }

    /// <summary>Fades in at the start point, glides to the target (120–180 ms) and resolves afterwards.</summary>
    Task ShowAsync(
        ScreenPoint startPhysical,
        ScreenPoint targetPhysical,
        string? label = null,
        TimeSpan? glideDuration = null,
        CancellationToken cancellationToken = default);

    /// <summary>Glides from the current position to the new target with smooth easing.</summary>
    Task MoveToAsync(
        ScreenPoint targetPhysical,
        string? label = null,
        TimeSpan? glideDuration = null,
        CancellationToken cancellationToken = default);

    /// <summary>Shows one sharp white ring impulse at the current cursor position.</summary>
    Task PulseClickAsync(CancellationToken cancellationToken = default);

    void SetLabel(string? label);

    /// <summary>Fades the cursor out and hides it completely.</summary>
    void Hide();

    /// <summary>Emergency hide without animation.</summary>
    void HideImmediately();
}
