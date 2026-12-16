using System.Globalization;
using System.Text;
using Brightstar.Core.Actions;
using Brightstar.Core.Configuration;
using Brightstar.Core.Models;

namespace Brightstar.Core.Providers.Gemini;

/// <summary>
/// Fast single-step planner (<c>gemini-3.5-flash-lite</c> by default). Translates a command from
/// the command palette plus screenshot and UIA list into 1–3 actions of the Brightstar action
/// schema. Prefers <c>click_id</c> when a matching UIA element exists, otherwise <c>click_target</c>.
/// </summary>
public sealed class GeminiSingleStepPlanner : IModelProvider
{
    public const int MaxActions = 3;

    private static readonly Dictionary<string, object?> PlannerSchema = BuildSchema();

    private readonly GeminiApiClient _client;
    private readonly string _model;

    public GeminiSingleStepPlanner(GeminiApiClient client, string? model = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _model = string.IsNullOrWhiteSpace(model) ? BrightstarConfig.DefaultFastModel : model.Trim();
    }

    public string ProviderName => $"Gemini Planner ({_model})";

    public string Model => _model;

    public async Task<ModelResponse> GenerateAsync(ModelRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var parts = new List<object>
        {
            new Dictionary<string, object?> { ["text"] = BuildUserText(request) }
        };

        if (request.Images is not null)
        {
            foreach (var image in request.Images)
            {
                parts.Add(new Dictionary<string, object?>
                {
                    ["inlineData"] = new Dictionary<string, object?>
                    {
                        ["mimeType"] = image.MediaType,
                        ["data"] = Convert.ToBase64String(image.JpegBytes)
                    }
                });
            }
        }

        var body = new Dictionary<string, object?>
        {
            ["systemInstruction"] = new Dictionary<string, object?>
            {
                ["parts"] = new object[]
                {
                    new Dictionary<string, object?> { ["text"] = request.SystemPrompt }
                }
            },
            ["contents"] = new object[]
            {
                new Dictionary<string, object?>
                {
                    ["role"] = "user",
                    ["parts"] = parts
                }
            },
            ["generationConfig"] = new Dictionary<string, object?>
            {
                ["responseMimeType"] = "application/json",
                ["responseJsonSchema"] = PlannerSchema
            }
        };

        var text = await _client.GenerateContentAsync(_model, body, cancellationToken).ConfigureAwait(false);

        // Validate early: malformed plans surface as ActionParseException at the provider boundary.
        _ = ActionParser.Parse(text);
        return new ModelResponse(text, "stop");
    }

    /// <summary>Returns the JSON schema sent as responseJsonSchema. Exposed for tests.</summary>
    public static IReadOnlyDictionary<string, object?> ResponseSchema => PlannerSchema;

    private static string BuildUserText(ModelRequest request)
    {
        var builder = new StringBuilder();
        builder.Append("Befehl: ").AppendLine(request.UserPrompt.Trim());
        builder.AppendLine();

        if (request.UiElements is { Count: > 0 })
        {
            builder.AppendLine("Sichtbare UIA-Elemente im Vordergrundfenster:");
            foreach (var element in request.UiElements)
            {
                builder.AppendLine(element.ToPromptLine());
            }
        }
        else
        {
            builder.AppendLine("Sichtbare UIA-Elemente: keine gefunden. Nutze click_target mit einer klaren Beschreibung.");
        }

        builder.AppendLine();
        builder.Append("Antworte nur mit JSON im Format {\"actions\":[...]} und maximal ")
            .Append(MaxActions.ToString(CultureInfo.InvariantCulture))
            .AppendLine(" Aktionen. Bevorzuge click_id, wenn das Ziel eindeutig in der UIA-Liste steht; sonst click_target. Beende den Plan mit done.");
        return builder.ToString();
    }

    private static Dictionary<string, object?> BuildSchema()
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
                ["keys"] = StringProperty("Tastenkombination, z. B. Ctrl+L")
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
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?>
            {
                ["actions"] = new Dictionary<string, object?>
                {
                    ["type"] = "array",
                    ["maxItems"] = MaxActions,
                    ["items"] = new Dictionary<string, object?>
                    {
                        ["type"] = "object",
                        ["properties"] = new Dictionary<string, object?>
                        {
                            ["click_id"] = clickId,
                            ["click_target"] = clickTarget,
                            ["double_click"] = doubleClick,
                            ["right_click"] = rightClick,
                            ["type_text"] = typeText,
                            ["hotkey"] = hotkey,
                            ["scroll"] = scroll,
                            ["wait"] = wait,
                            ["say"] = say,
                            ["done"] = done
                        }
                    }
                }
            },
            ["required"] = new[] { "actions" }
        };
    }
}
