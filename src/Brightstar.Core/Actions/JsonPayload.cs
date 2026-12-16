using System.Text.Json;
using System.Text.RegularExpressions;

namespace Brightstar.Core.Actions;

/// <summary>Extracts a JSON payload from plain text, markdown code fences or surrounding prose.</summary>
public static class JsonPayload
{
    private static readonly Regex FenceRegex = new(
        @"```(?:[a-zA-Z0-9_+\-]+)?\s*(.*?)```",
        RegexOptions.Singleline | RegexOptions.Compiled);

    public static string? Extract(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var trimmed = text.Trim();

        // 1) Markdown code fences: prefer the first block that contains valid JSON.
        var matches = FenceRegex.Matches(trimmed);
        if (matches.Count > 0)
        {
            foreach (Match match in matches)
            {
                var candidate = match.Groups[1].Value.Trim();
                if (candidate.Length > 0 && IsValidJson(candidate))
                {
                    return candidate;
                }
            }

            // Fences exist but the content is not valid JSON. Return the first block so the
            // caller reports a precise JSON error instead of "no JSON found".
            var first = matches[0].Groups[1].Value.Trim();
            if (first.Length > 0)
            {
                return first;
            }
        }

        if (IsValidJson(trimmed))
        {
            return trimmed;
        }

        // 2) Outermost JSON object/array inside surrounding prose.
        var span = ExtractJsonSpan(trimmed);
        return span is not null && IsValidJson(span) ? span : null;
    }

    public static bool IsValidJson(string text)
    {
        try
        {
            using var _ = JsonDocument.Parse(text);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string? ExtractJsonSpan(string text)
    {
        var start = -1;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is '{' or '[')
            {
                start = i;
                break;
            }
        }

        if (start < 0)
        {
            return null;
        }

        var stack = new Stack<char>();
        var inString = false;
        var escaped = false;

        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                    continue;
                }

                if (c == '\\')
                {
                    escaped = true;
                    continue;
                }

                if (c == '"')
                {
                    inString = false;
                }

                continue;
            }

            if (c == '"')
            {
                inString = true;
                continue;
            }

            if (c is '{' or '[')
            {
                stack.Push(c);
            }
            else if (c is '}' or ']')
            {
                if (stack.Count == 0)
                {
                    return null;
                }

                var open = stack.Pop();
                if ((open == '{' && c != '}') || (open == '[' && c != ']'))
                {
                    return null;
                }

                if (stack.Count == 0)
                {
                    return text[start..(i + 1)];
                }
            }
        }

        return null;
    }
}
