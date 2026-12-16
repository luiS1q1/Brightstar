using System.Globalization;

namespace Brightstar.Core.Configuration;

[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Control = 1,
    Shift = 2,
    Alt = 4,
    Windows = 8
}

/// <summary>Parses, normalizes and matches configurable global hotkeys such as "Ctrl+Shift+Space".</summary>
public readonly record struct HotkeyGesture(HotkeyModifiers Modifiers, int VirtualKey)
{
    public const uint ModAlt = 0x0001;
    public const uint ModControl = 0x0002;
    public const uint ModShift = 0x0004;
    public const uint ModWin = 0x0008;

    private static readonly Dictionary<string, int> KeyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = 0x20,
        ["Enter"] = 0x0D,
        ["Return"] = 0x0D,
        ["Tab"] = 0x09,
        ["Escape"] = 0x1B,
        ["Esc"] = 0x1B,
        ["Backspace"] = 0x08,
        ["Delete"] = 0x2E,
        ["Del"] = 0x2E,
        ["Insert"] = 0x2D,
        ["Ins"] = 0x2D,
        ["Home"] = 0x24,
        ["End"] = 0x23,
        ["PageUp"] = 0x21,
        ["PgUp"] = 0x21,
        ["PageDown"] = 0x22,
        ["PgDn"] = 0x22,
        ["Up"] = 0x26,
        ["Down"] = 0x28,
        ["Left"] = 0x25,
        ["Right"] = 0x27,
        ["PrintScreen"] = 0x2C,
        ["Pause"] = 0x13,
        ["ScrollLock"] = 0x91
    };

    private static readonly Dictionary<int, string> KeyDisplayNames = new()
    {
        [0x20] = "Space",
        [0x0D] = "Enter",
        [0x09] = "Tab",
        [0x1B] = "Escape",
        [0x08] = "Backspace",
        [0x2E] = "Delete",
        [0x2D] = "Insert",
        [0x24] = "Home",
        [0x23] = "End",
        [0x21] = "PageUp",
        [0x22] = "PageDown",
        [0x26] = "Up",
        [0x28] = "Down",
        [0x25] = "Left",
        [0x27] = "Right",
        [0x2C] = "PrintScreen",
        [0x13] = "Pause",
        [0x91] = "ScrollLock"
    };

    public uint Win32Modifiers
    {
        get
        {
            uint value = 0;
            if (Modifiers.HasFlag(HotkeyModifiers.Alt)) value |= ModAlt;
            if (Modifiers.HasFlag(HotkeyModifiers.Control)) value |= ModControl;
            if (Modifiers.HasFlag(HotkeyModifiers.Shift)) value |= ModShift;
            if (Modifiers.HasFlag(HotkeyModifiers.Windows)) value |= ModWin;
            return value;
        }
    }

    public bool Matches(HotkeyModifiers modifiers, int virtualKey) =>
        VirtualKey == virtualKey && (Modifiers & AllModifiers) == (modifiers & AllModifiers);

    public static HotkeyModifiers AllModifiers =>
        HotkeyModifiers.Control | HotkeyModifiers.Shift | HotkeyModifiers.Alt | HotkeyModifiers.Windows;

    public static bool TryParse(string? text, out HotkeyGesture gesture, bool allowBareKeys = false)
    {
        gesture = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 && !allowBareKeys)
        {
            // At least one modifier is required for global hotkeys. This avoids hijacking normal typing.
            return false;
        }

        var modifiers = HotkeyModifiers.None;
        int? virtualKey = null;

        foreach (var part in parts)
        {
            if (TryParseModifier(part, out var modifier))
            {
                if (modifiers.HasFlag(modifier))
                {
                    return false;
                }

                modifiers |= modifier;
                continue;
            }

            if (virtualKey is not null || !TryParseKey(part, out var key))
            {
                return false;
            }

            virtualKey = key;
        }

        if (virtualKey is null)
        {
            return false;
        }

        if (modifiers == HotkeyModifiers.None && (!allowBareKeys || !IsBareAllowedKey(virtualKey.Value)))
        {
            return false;
        }

        gesture = new HotkeyGesture(modifiers, virtualKey.Value);
        return true;
    }

    /// <summary>Bare keys are only allowed for action hotkeys (e.g. F5), never for global hotkeys.</summary>
    private static bool IsBareAllowedKey(int virtualKey) => virtualKey is >= 0x70 and <= 0x87;

    public override string ToString()
    {
        var parts = new List<string>(5);
        if (Modifiers.HasFlag(HotkeyModifiers.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(HotkeyModifiers.Windows)) parts.Add("Win");
        parts.Add(GetKeyDisplayName(VirtualKey));
        return string.Join('+', parts);
    }

    private static bool TryParseModifier(string token, out HotkeyModifiers modifier)
    {
        switch (token.ToUpperInvariant())
        {
            case "CTRL":
            case "CONTROL":
                modifier = HotkeyModifiers.Control;
                return true;
            case "SHIFT":
                modifier = HotkeyModifiers.Shift;
                return true;
            case "ALT":
                modifier = HotkeyModifiers.Alt;
                return true;
            case "WIN":
            case "WINDOWS":
            case "META":
                modifier = HotkeyModifiers.Windows;
                return true;
            default:
                modifier = HotkeyModifiers.None;
                return false;
        }
    }

    private static bool TryParseKey(string token, out int virtualKey)
    {
        if (KeyNames.TryGetValue(token, out virtualKey))
        {
            return true;
        }

        if (token.Length == 1)
        {
            var c = char.ToUpperInvariant(token[0]);
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9')
            {
                virtualKey = c;
                return true;
            }
        }

        if (token.Length is 2 or 3 &&
            (token[0] == 'F' || token[0] == 'f') &&
            int.TryParse(token.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var fn) &&
            fn is >= 1 and <= 24)
        {
            virtualKey = 0x70 + (fn - 1);
            return true;
        }

        virtualKey = 0;
        return false;
    }

    private static string GetKeyDisplayName(int virtualKey)
    {
        if (KeyDisplayNames.TryGetValue(virtualKey, out var name))
        {
            return name;
        }

        if (virtualKey is >= 'A' and <= 'Z' or >= '0' and <= '9')
        {
            return ((char)virtualKey).ToString();
        }

        if (virtualKey is >= 0x70 and <= 0x87)
        {
            return "F" + (virtualKey - 0x70 + 1).ToString(CultureInfo.InvariantCulture);
        }

        return "Key" + virtualKey.ToString("X2", CultureInfo.InvariantCulture);
    }
}
