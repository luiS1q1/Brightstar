using System.Globalization;

namespace Brightstar.Core.Models;

/// <summary>A visible, interactive UI Automation element in the foreground window.</summary>
public sealed record UiElementInfo(
    int Index,
    string ControlType,
    string Name,
    ScreenRect Bounds,
    bool IsEnabled = true,
    bool IsKeyboardFocusable = false)
{
    /// <summary>Compact numbered line: <c>#1 [Button] "Speichern" @(x,y,w,h)</c>.</summary>
    public string ToPromptLine()
    {
        var withoutQuotes = Name.Replace("\"", "'", StringComparison.Ordinal);
        var safeName = string.Join(' ', withoutQuotes.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        return string.Create(
            CultureInfo.InvariantCulture,
            $"#{Index} [{ControlType}] \"{safeName}\" @({Bounds.X},{Bounds.Y},{Bounds.Width},{Bounds.Height})");
    }

    public override string ToString() => ToPromptLine();
}

/// <summary>Raw candidate before visibility, interactivity and password filtering.</summary>
public sealed record UiElementCandidate(
    string ControlType,
    string Name,
    ScreenRect Bounds,
    bool IsEnabled = true,
    bool IsOffscreen = false,
    bool IsPassword = false,
    bool IsKeyboardFocusable = false,
    string? AutomationId = null);
