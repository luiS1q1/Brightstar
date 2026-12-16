namespace Brightstar.Core.Providers.Gemini;

/// <summary>Shared JSON schema fragments and prompt text for the Brightstar action schema.</summary>
internal static class GeminiActionSchema
{
    public const string ActionSyntax =
        "Erlaubte Aktionen (jeweils ein Objekt mit genau einem Schlüssel):\n" +
        "- {\"click_id\":{\"id\":3,\"label\":\"optional\"}}\n" +
        "- {\"click_target\":{\"description\":\"kurze Beschreibung\",\"x\":500,\"y\":500}} (x/y optional, 0..1000)\n" +
        "- {\"double_click\":{\"id\":3}} oder {\"double_click\":{\"description\":\"...\"}}\n" +
        "- {\"right_click\":{\"id\":3}} oder {\"right_click\":{\"description\":\"...\"}}\n" +
        "- {\"type_text\":{\"text\":\"...\",\"submit\":true}}\n" +
        "- {\"hotkey\":{\"keys\":\"Ctrl+L\"}} oder {\"hotkey\":{\"keys\":\"F5\"}}\n" +
        "- {\"scroll\":{\"direction\":\"down\",\"amount\":3}}\n" +
        "- {\"volume\":{\"command\":\"up\"|\"down\"|\"mute\"}}\n" +
        "- {\"wait\":{\"ms\":300}}\n" +
        "- {\"say\":{\"text\":\"kurzer deutscher Status\"}}\n" +
        "- {\"done\":{\"summary\":\"kurze deutsche Zusammenfassung\"}}\n" +
        "Regeln:\n" +
        "- Bevorzuge click_id, wenn das Ziel eindeutig in der UIA-Liste steht.\n" +
        "- Sonst click_target mit einer klaren Beschreibung.\n" +
        "- Nutze niemals Passwortfelder.";

    public static Dictionary<string, object?> BuildActionsArray(int maxItems, int minItems = 1)
    {
        var array = new Dictionary<string, object?>
        {
            ["type"] = "array",
            ["maxItems"] = maxItems,
            ["items"] = new Dictionary<string, object?>
            {
                ["type"] = "object",
                ["properties"] = BuildActionProperties()
            }
        };

        if (minItems > 0)
        {
            array["minItems"] = minItems;
        }

        return array;
    }

    private static Dictionary<string, object?> BuildActionProperties()
    {
        static Dictionary<string, object?> StringProperty(string description) => new()
        {
            ["type"] = "string",
            ["description"] = description
        };

        static Dictionary<string, object?> IntProperty(string description, int? min = null, int? max = null)
        {
            var property = new Dictionary<string, object?>
            {
                ["type"] = "integer",
                ["description"] = description
            };
            if (min is not null) property["minimum"] = min.Value;
            if (max is not null) property["maximum"] = max.Value;
            return property;
        }

        var clickId = new Dictionary<string, object?>
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?>
            {
                ["id"] = IntProperty("UIA-Element-ID aus der Liste", 1),
                ["label"] = StringProperty("Kurze Beschreibung des Ziels (Fallback für visuelles Grounding)")
            },
            ["required"] = new[] { "id" }
        };

        var clickTarget = new Dictionary<string, object?>
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?>
            {
                ["description"] = StringProperty("Kurze, eindeutige Beschreibung des Ziels"),
                ["x"] = IntProperty("Optionale normalisierte X-Koordinate (0..1000)", 0, 1000),
                ["y"] = IntProperty("Optionale normalisierte Y-Koordinate (0..1000)", 0, 1000)
            },
            ["required"] = new[] { "description" }
        };

        var doubleClick = new Dictionary<string, object?>
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?>
            {
                ["id"] = IntProperty("UIA-Element-ID aus der Liste", 1),
                ["description"] = StringProperty("Beschreibung des Ziels")
            }
        };

        var rightClick = new Dictionary<string, object?>
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?>
            {
                ["id"] = IntProperty("UIA-Element-ID aus der Liste", 1),
                ["description"] = StringProperty("Beschreibung des Ziels")
            }
        };

        var typeText = new Dictionary<string, object?>
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?>
            {
                ["text"] = StringProperty("Zu tippender Text"),
                ["submit"] = new Dictionary<string, object?>
                {
                    ["type"] = "boolean",
                    ["description"] = "True, um danach Enter zu drücken."
                }
            },
            ["required"] = new[] { "text" }
        };

        var hotkey = new Dictionary<string, object?>
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?>
            {
                ["keys"] = StringProperty("Tastenkombination, z. B. Ctrl+L oder F5")
            },
            ["required"] = new[] { "keys" }
        };

        var scroll = new Dictionary<string, object?>
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?>
            {
                ["direction"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["enum"] = new[] { "up", "down", "left", "right" }
                },
                ["amount"] = IntProperty("Anzahl der Scroll-Raster", 1, 100)
            },
            ["required"] = new[] { "direction", "amount" }
        };

        var volume = new Dictionary<string, object?>
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?>
            {
                ["command"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["enum"] = new[] { "up", "down", "mute" },
                    ["description"] = "Lautstärke erhöhen, senken oder stummschalten."
                }
            },
            ["required"] = new[] { "command" }
        };

        var wait = new Dictionary<string, object?>
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?>
            {
                ["ms"] = IntProperty("Wartezeit in Millisekunden", 0, 60000)
            },
            ["required"] = new[] { "ms" }
        };

        var say = new Dictionary<string, object?>
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?>
            {
                ["text"] = StringProperty("Kurzer deutscher Statustext")
            },
            ["required"] = new[] { "text" }
        };

        var done = new Dictionary<string, object?>
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?>
            {
                ["summary"] = StringProperty("Kurze deutsche Zusammenfassung")
            }
        };

        return new Dictionary<string, object?>
        {
            ["click_id"] = clickId,
            ["click_target"] = clickTarget,
            ["double_click"] = doubleClick,
            ["right_click"] = rightClick,
            ["type_text"] = typeText,
            ["hotkey"] = hotkey,
            ["scroll"] = scroll,
            ["volume"] = volume,
            ["wait"] = wait,
            ["say"] = say,
            ["done"] = done
        };
    }
}
