namespace Brightstar.Core.Actions;

public enum ScrollDirection
{
    Up,
    Down,
    Left,
    Right
}

public enum VolumeCommand
{
    Up,
    Down,
    Mute
}

/// <summary>One strongly typed action from the Brightstar action schema.</summary>
public abstract record AgentAction;

/// <summary>Clicks a UIA element by its snapshot index. <c>{"click_id":{"id":3,"label":"..."}}</c></summary>
public sealed record ClickIdAction(int Id, string? Label = null) : AgentAction;

/// <summary>Clicks a described target. Optional normalized coordinates (0..1000) are a fallback.</summary>
public sealed record ClickTargetAction(string Description, int? X = null, int? Y = null) : AgentAction;

/// <summary>Double-clicks a UIA element or a described target.</summary>
public sealed record DoubleClickAction(int? Id = null, string? Description = null) : AgentAction;

/// <summary>Right-clicks a UIA element or a described target.</summary>
public sealed record RightClickAction(int? Id = null, string? Description = null) : AgentAction;

/// <summary>Types Unicode text. With <paramref name="Submit"/> an Enter key press follows.</summary>
public sealed record TypeTextAction(string Text, bool Submit = false) : AgentAction;

/// <summary>Presses a key combination such as "Ctrl+L".</summary>
public sealed record HotkeyAction(string Keys) : AgentAction;

/// <summary>Scrolls the mouse wheel by <paramref name="Amount"/> notches.</summary>
public sealed record ScrollAction(ScrollDirection Direction, int Amount) : AgentAction;

/// <summary>Presses a media volume key (up, down or mute).</summary>
public sealed record VolumeAction(VolumeCommand Command) : AgentAction;

/// <summary>Waits for the given number of milliseconds.</summary>
public sealed record WaitAction(int Ms) : AgentAction;

/// <summary>Shows a short German status text in the top pill.</summary>
public sealed record SayAction(string Text) : AgentAction;

/// <summary>Finishes the plan with an optional short summary.</summary>
public sealed record DoneAction(string? Summary = null) : AgentAction;
