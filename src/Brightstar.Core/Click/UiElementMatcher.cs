using System.Text;
using Brightstar.Core.Models;

namespace Brightstar.Core.Click;

/// <summary>
/// Pure matching logic for stage 1 of the click engine. Finds a UIA element only when the
/// description matches exactly one element: by index (e.g. "#3"), exact name, name containment
/// or type+name tokens. Ambiguous descriptions return null so the click escalates to visual grounding.
/// </summary>
public static class UiElementMatcher
{
    private static readonly char[] TokenSeparators =
        [' ', '\t', '\r', '\n', '-', '_', '/', ',', '.', ':', ';', '|', '(', ')', '[', ']', '"', '\''];

    public static UiElementInfo? FindUnique(IReadOnlyList<UiElementInfo>? elements, string? description)
    {
        if (elements is null || elements.Count == 0 || string.IsNullOrWhiteSpace(description))
        {
            return null;
        }

        var trimmed = description.Trim();

        // "#3" refers directly to the numbered snapshot line.
        if (trimmed.Length > 1 && trimmed[0] == '#' && int.TryParse(trimmed.AsSpan(1), out var index))
        {
            return elements.FirstOrDefault(element => element.Index == index);
        }

        var query = Normalize(trimmed);
        if (query.Length == 0)
        {
            return null;
        }

        // 1) Exact name match.
        var matches = elements.Where(element => Normalize(element.Name) == query).ToList();
        if (matches.Count > 0)
        {
            return matches.Count == 1 ? matches[0] : null;
        }

        // 2) Name containment (both directions), ignoring very short names.
        matches = elements
            .Where(element =>
            {
                var name = Normalize(element.Name);
                return name.Length >= 2 &&
                       (name.Contains(query, StringComparison.Ordinal) ||
                        query.Contains(name, StringComparison.Ordinal));
            })
            .ToList();
        if (matches.Count > 0)
        {
            return matches.Count == 1 ? matches[0] : null;
        }

        // 3) All query tokens appear in "controlType name".
        var tokens = query.Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
        {
            return null;
        }

        matches = elements
            .Where(element =>
            {
                var haystack = Normalize(element.ControlType + " " + element.Name);
                return tokens.All(token => haystack.Contains(token, StringComparison.Ordinal));
            })
            .ToList();

        return matches.Count == 1 ? matches[0] : null;
    }

    private static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(value.Length);
        var pendingSpace = false;
        foreach (var ch in value.Trim().ToLowerInvariant())
        {
            if (char.IsWhiteSpace(ch))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(ch);
        }

        return builder.ToString();
    }
}
