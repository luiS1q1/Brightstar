using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Brightstar.Core.Actions;
using Brightstar.Core.Configuration;
using Brightstar.Core.Models;

namespace Brightstar.Core.Providers.Gemini;

/// <summary>
/// Stage 3 slow brain backed by a reasoning model (<c>gemini-4-hydrogen</c> by default). Plans the
/// next 1–3 actions for a multi-step task from the goal, the step history, a fresh screenshot and
/// a fresh UIA snapshot. Reasoning stays enabled (<c>thinkingConfig.thinkingBudget = -1</c>).
/// </summary>
public sealed class GeminiSlowBrainProvider : ISlowBrainProvider
{
    public const int MaxActionsPerTurn = 3;
    public const int MaxStatusWords = 4;
    public const int ThinkingBudget = -1;

    private const string SystemPrompt =
        "Du bist das langsame, sorgfältige Gehirn von Brightstar, einem präzisen Desktop-Agenten für Windows. " +
        "Du arbeitest ein Ziel Schritt für Schritt ab. Du bekommst das Ziel, den bisherigen Schrittverlauf, " +
        "einen frischen Screenshot und eine frische Liste sichtbarer UIA-Elemente des Vordergrundfensters. " +
        "Liefere pro Runde 1 bis 3 nächste Aktionen im Brightstar-Action-Schema, optional einen kurzen " +
        "deutschen Status (maximal 4 Wörter) und done=true mit einer kurzen Zusammenfassung, sobald das Ziel " +
        "erreicht ist. Wenn ein Schritt fehlgeschlagen ist, nutze den Verlauf und wähle einen anderen Weg. " +
        "Antworte ausschließlich mit JSON.\n\n" +
        GeminiActionSchema.ActionSyntax;

    private static readonly Dictionary<string, object?> SlowSchema = BuildSchema();

    private readonly GeminiApiClient _client;
    private readonly string _model;

    public GeminiSlowBrainProvider(GeminiApiClient client, string? model = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _model = string.IsNullOrWhiteSpace(model) ? BrightstarConfig.DefaultSlowModel : model.Trim();
    }

    public string ProviderName => $"Gemini Slow Brain ({_model})";

    public string Model => _model;

    /// <summary>JSON schema for one slow-brain turn. Exposed for tests.</summary>
    public static IReadOnlyDictionary<string, object?> ResponseSchema => SlowSchema;

    public async Task<SlowBrainTurn> PlanNextAsync(SlowBrainRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Frame);

        var stopwatch = Stopwatch.StartNew();
        var body = BuildRequestBody(request);
        var text = await _client.GenerateContentAsync(_model, body, cancellationToken).ConfigureAwait(false);
        stopwatch.Stop();
        return ParseTurn(text, stopwatch.Elapsed.TotalMilliseconds);
    }

    /// <summary>Builds the generateContent body with reasoning enabled. Pure and unit-testable.</summary>
    public Dictionary<string, object?> BuildRequestBody(SlowBrainRequest request)
    {
        return new Dictionary<string, object?>
        {
            ["systemInstruction"] = new Dictionary<string, object?>
            {
                ["parts"] = new object[]
                {
                    new Dictionary<string, object?> { ["text"] = SystemPrompt }
                }
            },
            ["contents"] = new object[]
            {
                new Dictionary<string, object?>
                {
                    ["role"] = "user",
                    ["parts"] = new object[]
                    {
                        new Dictionary<string, object?> { ["text"] = BuildUserText(request) },
                        new Dictionary<string, object?>
                        {
                            ["inlineData"] = new Dictionary<string, object?>
                            {
                                ["mimeType"] = request.Frame.ContentType,
                                ["data"] = Convert.ToBase64String(request.Frame.JpegBytes)
                            }
                        }
                    }
                }
            },
            ["generationConfig"] = new Dictionary<string, object?>
            {
                ["responseMimeType"] = "application/json",
                ["responseJsonSchema"] = SlowSchema,
                ["thinkingConfig"] = new Dictionary<string, object?>
                {
                    ["thinkingBudget"] = ThinkingBudget
                }
            }
        };
    }

    /// <summary>Parses one slow-brain turn. Pure and unit-testable.</summary>
    public static SlowBrainTurn ParseTurn(string text, double latencyMilliseconds = 0)
    {
        var payload = JsonPayload.Extract(text) ?? throw new GeminiResponseException("Slow-Brain-Antwort enthält kein JSON.");
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new GeminiResponseException("Slow-Brain-Antwort muss ein JSON-Objekt sein.");
            }

            var actions = new List<AgentAction>();
            if (root.TryGetProperty("actions", out var actionsElement))
            {
                if (actionsElement.ValueKind != JsonValueKind.Array)
                {
                    throw new GeminiResponseException("Slow-Brain-Antwort: actions muss ein Array sein.");
                }

                if (actionsElement.GetArrayLength() > 0)
                {
                    actions.AddRange(ActionParser.Parse(actionsElement.GetRawText()).Take(MaxActionsPerTurn));
                }
            }

            if (!root.TryGetProperty("done", out var doneElement) ||
                doneElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                throw new GeminiResponseException("Slow-Brain-Antwort: done fehlt.");
            }

            var done = doneElement.GetBoolean();
            if (actions.Count == 0 && !done)
            {
                throw new GeminiResponseException("Slow-Brain-Antwort enthält keine Aktionen.");
            }

            var status = LimitWords(ReadOptionalString(root, "status"), MaxStatusWords);
            var summary = ReadOptionalString(root, "summary");

            if (actions.OfType<DoneAction>().FirstOrDefault() is { } doneAction)
            {
                done = true;
                summary ??= doneAction.Summary;
            }

            return new SlowBrainTurn(actions, status, done, summary, latencyMilliseconds);
        }
        catch (JsonException ex)
        {
            throw new GeminiResponseException($"Slow-Brain-Antwort ist kein gültiges JSON: {ex.Message}");
        }
    }

    internal static string? LimitWords(string? text, int maxWords)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? null : string.Join(' ', words.Take(maxWords));
    }

    private static Dictionary<string, object?> BuildSchema()
    {
        return new Dictionary<string, object?>
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?>
            {
                ["status"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["description"] = "Optionaler deutscher Status, maximal 4 Wörter."
                },
                ["actions"] = GeminiActionSchema.BuildActionsArray(MaxActionsPerTurn, minItems: 0),
                ["done"] = new Dictionary<string, object?>
                {
                    ["type"] = "boolean",
                    ["description"] = "True, wenn das Ziel erreicht ist."
                },
                ["summary"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["description"] = "Kurze deutsche Zusammenfassung, wenn done=true."
                }
            },
            ["required"] = new[] { "actions", "done" }
        };
    }

    private static string BuildUserText(SlowBrainRequest request)
    {
        var builder = new StringBuilder();
        builder.Append("Ziel: ").AppendLine(request.Goal.Trim());
        if (!string.IsNullOrWhiteSpace(request.WindowTitle))
        {
            builder.Append("Aktives Fenster: ").AppendLine(request.WindowTitle.Trim());
        }

        if (!string.IsNullOrWhiteSpace(request.Context))
        {
            builder.Append("Kontext: ").AppendLine(request.Context.Trim());
        }

        builder.AppendLine();
        if (request.History.Count > 0)
        {
            builder.AppendLine("Bisheriger Verlauf:");
            foreach (var step in request.History)
            {
                var outcome = step.Success ? "OK" : $"Fehler: {step.Error ?? "unbekannt"}";
                builder.Append("Schritt ").Append(step.Step).Append(": ")
                    .AppendLine(step.Summary + " → " + outcome);
            }
        }
        else
        {
            builder.AppendLine("Bisheriger Verlauf: noch keine Schritte.");
        }

        builder.AppendLine();
        if (request.UiElements.Count > 0)
        {
            builder.AppendLine("Sichtbare UIA-Elemente im Vordergrundfenster:");
            foreach (var element in request.UiElements)
            {
                builder.AppendLine(element.ToPromptLine());
            }
        }
        else
        {
            builder.AppendLine(
                "Sichtbare UIA-Elemente: keine gefunden. Nutze click_target mit einer klaren Beschreibung.");
        }

        builder.AppendLine();
        builder.Append(
            "Gib 1 bis 3 nächste Aktionen an, optional status (maximal 4 Wörter) und done=true mit summary, " +
            "sobald das Ziel erreicht ist (actions darf dann leer sein). Antworte nur mit JSON im Format " +
            "{\"status\":\"...\",\"actions\":[...],\"done\":false,\"summary\":\"...\"}.");
        return builder.ToString();
    }

    private static string? ReadOptionalString(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var element) || element.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var value = element.GetString()?.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }
}
