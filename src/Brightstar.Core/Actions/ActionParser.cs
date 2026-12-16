using System.Text.Json;
using Brightstar.Core.Configuration;

namespace Brightstar.Core.Actions;

/// <summary>Thrown when model output cannot be parsed into valid actions.</summary>
public sealed class ActionParseException : Exception
{
    public ActionParseException(string message) : base(message)
    {
    }

    public ActionParseException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>
/// Robust parser for the Brightstar action schema. Accepts a single action object, an array of
/// actions, an <c>{"actions":[...]}</c> wrapper, multiple action keys in one object, markdown code
/// fences and JSON embedded in prose. Every action is validated strictly.
/// </summary>
public static class ActionParser
{
    public static IReadOnlyList<AgentAction> Parse(string? text)
    {
        if (!TryParse(text, out var actions, out var error))
        {
            throw new ActionParseException(error ?? "Aktion konnte nicht gelesen werden.");
        }

        return actions;
    }

    public static bool TryParse(string? text, out IReadOnlyList<AgentAction> actions, out string? error)
    {
        actions = Array.Empty<AgentAction>();
        error = null;

        var payload = JsonPayload.Extract(text);
        if (payload is null)
        {
            error = "Kein JSON in der Antwort gefunden.";
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            var parsed = new List<AgentAction>();
            ParseRoot(document.RootElement, parsed);
            if (parsed.Count == 0)
            {
                error = "Keine Aktionen gefunden.";
                return false;
            }

            actions = parsed;
            return true;
        }
        catch (JsonException ex)
        {
            error = $"Ungültiges JSON: {ex.Message}";
            return false;
        }
        catch (ActionParseException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static void ParseRoot(JsonElement root, List<AgentAction> actions)
    {
        switch (root.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in root.EnumerateArray())
                {
                    ParseActionObject(item, actions);
                }

                break;

            case JsonValueKind.Object:
                if (root.TryGetProperty("actions", out var wrapped) && wrapped.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in wrapped.EnumerateArray())
                    {
                        ParseActionObject(item, actions);
                    }

                    break;
                }

                ParseActionObject(root, actions);
                break;

            default:
                throw new ActionParseException("Das JSON muss ein Objekt oder ein Array sein.");
        }
    }

    private static void ParseActionObject(JsonElement element, List<AgentAction> actions)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new ActionParseException("Jede Aktion muss ein JSON-Objekt sein.");
        }

        var count = 0;
        foreach (var property in element.EnumerateObject())
        {
            actions.Add(ParseAction(property.Name, property.Value));
            count++;
        }

        if (count == 0)
        {
            throw new ActionParseException("Leeres Aktionsobjekt.");
        }
    }

    private static AgentAction ParseAction(string name, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new ActionParseException($"Aktion '{name}' muss ein Objekt sein.");
        }

        switch (name.Trim().ToLowerInvariant())
        {
            case "click_id":
            {
                var id = RequireInt(value, "id", 1, int.MaxValue);
                var label = OptionalString(value, "label");
                return new ClickIdAction(id, label);
            }

            case "click_target":
            {
                var description = RequireString(value, "description", allowEmpty: false);
                var x = OptionalInt(value, "x", 0, 1000);
                var y = OptionalInt(value, "y", 0, 1000);
                if (x.HasValue != y.HasValue)
                {
                    throw new ActionParseException("click_target: x und y müssen gemeinsam angegeben werden.");
                }

                return new ClickTargetAction(description, x, y);
            }

            case "double_click":
            {
                var id = OptionalInt(value, "id", 1, int.MaxValue);
                var description = OptionalString(value, "description");
                if (id is null && string.IsNullOrWhiteSpace(description))
                {
                    throw new ActionParseException("double_click braucht id oder description.");
                }

                return new DoubleClickAction(id, description);
            }

            case "right_click":
            {
                var id = OptionalInt(value, "id", 1, int.MaxValue);
                var description = OptionalString(value, "description");
                if (id is null && string.IsNullOrWhiteSpace(description))
                {
                    throw new ActionParseException("right_click braucht id oder description.");
                }

                return new RightClickAction(id, description);
            }

            case "type_text":
            {
                var text = RequireString(value, "text", allowEmpty: true);
                var submit = OptionalBool(value, "submit") ?? false;
                return new TypeTextAction(text, submit);
            }

            case "hotkey":
            {
                var keys = RequireString(value, "keys", allowEmpty: false);
                if (!HotkeyGesture.TryParse(keys, out var gesture, allowBareKeys: true))
                {
                    throw new ActionParseException($"Ungültiger Hotkey: {keys}");
                }

                return new HotkeyAction(gesture.ToString());
            }

            case "volume":
            {
                var commandText = RequireString(value, "command", allowEmpty: false).ToLowerInvariant();
                var command = commandText switch
                {
                    "up" => VolumeCommand.Up,
                    "down" => VolumeCommand.Down,
                    "mute" => VolumeCommand.Mute,
                    _ => throw new ActionParseException($"Ungültiger Volume-Befehl: {commandText}")
                };
                return new VolumeAction(command);
            }

            case "scroll":
            {
                var directionText = RequireString(value, "direction", allowEmpty: false).ToLowerInvariant();
                var direction = directionText switch
                {
                    "up" => ScrollDirection.Up,
                    "down" => ScrollDirection.Down,
                    "left" => ScrollDirection.Left,
                    "right" => ScrollDirection.Right,
                    _ => throw new ActionParseException($"Ungültige Scroll-Richtung: {directionText}")
                };
                var amount = RequireInt(value, "amount", 1, 100);
                return new ScrollAction(direction, amount);
            }

            case "wait":
            {
                var ms = RequireInt(value, "ms", 0, 60000);
                return new WaitAction(ms);
            }

            case "say":
            {
                var text = RequireString(value, "text", allowEmpty: false);
                return new SayAction(text);
            }

            case "done":
            {
                var summary = OptionalString(value, "summary");
                return new DoneAction(summary);
            }

            default:
                throw new ActionParseException($"Unbekannte Aktion: {name}");
        }
    }

    private static string RequireString(JsonElement element, string propertyName, bool allowEmpty)
    {
        if (!element.TryGetProperty(propertyName, out var property) || property.ValueKind != JsonValueKind.String)
        {
            throw new ActionParseException($"Pflichtfeld '{propertyName}' fehlt oder ist kein Text.");
        }

        var value = property.GetString() ?? string.Empty;
        if (!allowEmpty && string.IsNullOrWhiteSpace(value))
        {
            throw new ActionParseException($"Pflichtfeld '{propertyName}' darf nicht leer sein.");
        }

        return allowEmpty ? value : value.Trim();
    }

    private static string? OptionalString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property) || property.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (property.ValueKind != JsonValueKind.String)
        {
            throw new ActionParseException($"Feld '{propertyName}' muss ein Text sein.");
        }

        var value = property.GetString()?.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static int RequireInt(JsonElement element, string propertyName, int min, int max)
    {
        if (!element.TryGetProperty(propertyName, out var property))
        {
            throw new ActionParseException($"Pflichtfeld '{propertyName}' fehlt.");
        }

        return ReadInt(property, propertyName, min, max);
    }

    private static int? OptionalInt(JsonElement element, string propertyName, int min, int max)
    {
        if (!element.TryGetProperty(propertyName, out var property) || property.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return ReadInt(property, propertyName, min, max);
    }

    private static int ReadInt(JsonElement property, string propertyName, int min, int max)
    {
        int value;
        if (property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out var integer))
        {
            value = integer;
        }
        else if (property.ValueKind == JsonValueKind.Number &&
                 property.TryGetDouble(out var number) &&
                 Math.Abs(number - Math.Round(number)) < 1e-9)
        {
            value = (int)Math.Round(number);
        }
        else
        {
            throw new ActionParseException($"Feld '{propertyName}' muss eine ganze Zahl sein.");
        }

        if (value < min || value > max)
        {
            throw new ActionParseException($"Feld '{propertyName}' liegt außerhalb von {min}..{max}.");
        }

        return value;
    }

    private static bool? OptionalBool(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property) || property.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return property.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new ActionParseException($"Feld '{propertyName}' muss true oder false sein.")
        };
    }
}
