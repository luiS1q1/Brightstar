using System.Globalization;
using Brightstar.Core.Models;

namespace Brightstar.Core.Automation;

/// <summary>
/// Pure filtering logic for UI Automation candidates. Keeps only visible, enabled, interactive
/// elements and strictly removes password fields. Unit-testable without a live UI tree.
/// </summary>
public static class UiElementFilter
{
    public const int DefaultMaxElements = 60;

    private static readonly HashSet<string> InteractiveControlTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Button",
        "CheckBox",
        "ComboBox",
        "DataItem",
        "Edit",
        "Hyperlink",
        "ListItem",
        "MenuItem",
        "RadioButton",
        "Slider",
        "Spinner",
        "SplitButton",
        "TabItem",
        "TreeItem"
    };

    public static IReadOnlyList<UiElementInfo> Filter(
        IEnumerable<UiElementCandidate> candidates,
        int maxElements = DefaultMaxElements)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        if (maxElements <= 0) return Array.Empty<UiElementInfo>();

        var result = new List<UiElementInfo>(Math.Min(maxElements, 64));
        foreach (var candidate in candidates)
        {
            if (result.Count >= maxElements) break;
            if (!ShouldInclude(candidate)) continue;

            result.Add(new UiElementInfo(
                result.Count + 1,
                NormalizeControlType(candidate.ControlType),
                ResolveName(candidate),
                candidate.Bounds,
                candidate.IsEnabled,
                candidate.IsKeyboardFocusable));
        }

        return result;
    }

    public static bool ShouldInclude(UiElementCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        // Strict password protection: never include a password field, whatever its control type.
        if (candidate.IsPassword)
        {
            return false;
        }

        if (candidate.IsOffscreen || !candidate.IsEnabled)
        {
            return false;
        }

        if (candidate.Bounds.IsEmpty)
        {
            return false;
        }

        var controlType = NormalizeControlType(candidate.ControlType);
        if (controlType.Contains("Password", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return InteractiveControlTypes.Contains(controlType);
    }

    public static bool InteractiveControlTypesContains(string controlType) =>
        InteractiveControlTypes.Contains(NormalizeControlType(controlType));

    public static string NormalizeControlType(string? controlType)
    {
        if (string.IsNullOrWhiteSpace(controlType))
        {
            return "Unknown";
        }

        const string prefix = "ControlType.";
        var trimmed = controlType.Trim();
        return trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? trimmed[prefix.Length..]
            : trimmed;
    }

    private static string ResolveName(UiElementCandidate candidate)
    {
        var name = candidate.Name?.Trim();
        if (!string.IsNullOrEmpty(name))
        {
            return Truncate(name, 96);
        }

        var id = candidate.AutomationId?.Trim();
        return string.IsNullOrEmpty(id) ? "(ohne Name)" : Truncate(id, 96);
    }

    private static string Truncate(string value, int maxLength)
    {
        return value.Length <= maxLength
            ? value
            : string.Create(CultureInfo.InvariantCulture, $"{value.AsSpan(0, maxLength - 1)}…");
    }
}
