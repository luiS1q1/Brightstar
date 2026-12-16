using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Brightstar.Core.Actions;
using Brightstar.Core.Configuration;
using Brightstar.Core.Models;

namespace Brightstar.Core.Providers.Gemini;

/// <summary>
/// Stage 2 fast brain backed by <c>gemini-3.5-flash-lite</c> (or a configured fast model) with
/// reasoning explicitly disabled (<c>thinkingConfig.thinkingBudget = 0</c>) for minimal latency.
/// Handles direct 1–2 step execution, short <c>answer_only</c> answers and barge-in evaluation.
/// </summary>
public sealed class GeminiFastBrainProvider : IFastBrainProvider
{
    public const int MaxActions = 2;
    public const int ThinkingBudget = 0;

    private const string ExecutionSystemPrompt =
        "Du bist das schnelle Gehirn von Brightstar, einem präzisen Desktop-Agenten für Windows. " +
        "Du bekommst einen deutschen Befehl, einen Screenshot und eine Liste sichtbarer UIA-Elemente. " +
        "Übersetze den Befehl in 1 bis 2 sofort ausführbare Aktionen im Brightstar-Action-Schema. " +
        "Bei reinen Informationsfragen antworte knapp auf Deutsch mit genau einer say-Aktion und ohne Klicks. " +
        "Antworte ausschließlich mit JSON.\n\n" +
        GeminiActionSchema.ActionSyntax;

    private const string InterruptionSystemPrompt =
        "Du bist das schnelle Gehirn von Brightstar und bewertest eine Unterbrechung (Barge-in) " +
        "während einer laufenden Aufgabe. Du bekommst das laufende Ziel, die neue Eingabe des Nutzers, " +
        "den bisherigen Verlauf, einen aktuellen Screenshot und sichtbare UIA-Elemente. " +
        "Entscheide sofort:\n" +
        "- abort: sofort stoppen (z. B. bei \"stopp\", \"abbrechen\", \"hör auf\").\n" +
        "- correct_and_continue: 1 bis 2 Korrektur-Aktionen sofort ausführen und das laufende Ziel " +
        "mit aktualisiertem Ziel und Kontext korrigiert fortsetzen.\n" +
        "- replace_task: der Nutzer will einen anderen Auftrag; dieser wird neu übernommen.\n" +
        "Antworte ausschließlich mit JSON.\n\n" +
        GeminiActionSchema.ActionSyntax;

    private static readonly Dictionary<string, object?> ExecutionSchema = BuildExecutionSchema();
    private static readonly Dictionary<string, object?> InterruptionSchema = BuildInterruptionSchema();

    private readonly GeminiApiClient _client;
    private readonly string _model;

    public GeminiFastBrainProvider(GeminiApiClient client, string? model = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _model = string.IsNullOrWhiteSpace(model) ? BrightstarConfig.DefaultFastModel : model.Trim();
    }

    public string ProviderName => $"Gemini Fast Brain ({_model})";

    public string Model => _model;

    /// <summary>JSON schema for direct execution / answer_only responses. Exposed for tests.</summary>
    public static IReadOnlyDictionary<string, object?> ExecutionResponseSchema => ExecutionSchema;

    /// <summary>JSON schema for barge-in evaluation responses. Exposed for tests.</summary>
    public static IReadOnlyDictionary<string, object?> InterruptionResponseSchema => InterruptionSchema;

    public async Task<FastBrainResult> PlanAsync(FastBrainRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Frame);

        var stopwatch = Stopwatch.StartNew();
        var body = BuildRequestBody(
            ExecutionSystemPrompt,
            BuildPlanUserText(request),
            request.Frame,
            ExecutionSchema);
        var text = await _client.GenerateContentAsync(_model, body, cancellationToken).ConfigureAwait(false);
        stopwatch.Stop();

        var parsed = ActionParser.Parse(text);
        var actions = parsed.Take(MaxActions).ToList();
        string? answer = null;

        if (request.Mode == FastBrainMode.AnswerOnly)
        {
            answer = actions.OfType<SayAction>().Select(action => action.Text).FirstOrDefault(textValue => !string.IsNullOrWhiteSpace(textValue))
                ?? actions.OfType<DoneAction>().Select(action => action.Summary).FirstOrDefault(textValue => !string.IsNullOrWhiteSpace(textValue))
                ?? throw new GeminiResponseException("Fast-Brain-Antwort enthält keine say-Antwort.");
            actions = new List<AgentAction> { new SayAction(answer) };
        }

        return new FastBrainResult(actions, answer, stopwatch.Elapsed.TotalMilliseconds);
    }

    public async Task<InterruptionResult> EvaluateInterruptionAsync(
        InterruptionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Frame);

        var stopwatch = Stopwatch.StartNew();
        var body = BuildRequestBody(
            InterruptionSystemPrompt,
            BuildInterruptionUserText(request),
            request.Frame,
            InterruptionSchema);
        var text = await _client.GenerateContentAsync(_model, body, cancellationToken).ConfigureAwait(false);
        stopwatch.Stop();
        return ParseInterruption(text, stopwatch.Elapsed.TotalMilliseconds);
    }

    /// <summary>Builds the generateContent body with reasoning disabled. Pure and unit-testable.</summary>
    public Dictionary<string, object?> BuildRequestBody(
        string systemPrompt,
        string userText,
        ScreenFrame frame,
        Dictionary<string, object?> schema)
    {
        return new Dictionary<string, object?>
        {
            ["systemInstruction"] = new Dictionary<string, object?>
            {
                ["parts"] = new object[]
                {
                    new Dictionary<string, object?> { ["text"] = systemPrompt }
                }
            },
            ["contents"] = new object[]
            {
                new Dictionary<string, object?>
                {
                    ["role"] = "user",
                    ["parts"] = new object[]
                    {
                        new Dictionary<string, object?> { ["text"] = userText },
                        new Dictionary<string, object?>
                        {
                            ["inlineData"] = new Dictionary<string, object?>
                            {
                                ["mimeType"] = frame.ContentType,
                                ["data"] = Convert.ToBase64String(frame.JpegBytes)
                            }
                        }
                    }
                }
            },
            ["generationConfig"] = new Dictionary<string, object?>
            {
                ["responseMimeType"] = "application/json",
                ["responseJsonSchema"] = schema,
                ["thinkingConfig"] = new Dictionary<string, object?>
                {
                    ["thinkingBudget"] = ThinkingBudget
                }
            }
        };
    }

    /// <summary>Parses a barge-in evaluation response. Pure and unit-testable.</summary>
    public static InterruptionResult ParseInterruption(string text, double latencyMilliseconds = 0)
    {
        var payload = JsonPayload.Extract(text) ?? throw new GeminiResponseException("Fast-Brain-Antwort enthält kein JSON.");
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new GeminiResponseException("Fast-Brain-Antwort muss ein JSON-Objekt sein.");
            }

            var actionText = root.TryGetProperty("action", out var actionElement) && actionElement.ValueKind == JsonValueKind.String
                ? actionElement.GetString()?.Trim().ToLowerInvariant()
                : null;
            var outcome = actionText switch
            {
                "abort" => InterruptionOutcome.Abort,
                "correct_and_continue" => InterruptionOutcome.CorrectAndContinue,
                "replace_task" => InterruptionOutcome.ReplaceTask,
                _ => throw new GeminiResponseException($"Unbekannte Barge-in-Entscheidung: {actionText}")
            };

            var actions = new List<AgentAction>();
            if (root.TryGetProperty("actions", out var actionsElement) &&
                actionsElement.ValueKind == JsonValueKind.Array &&
                actionsElement.GetArrayLength() > 0)
            {
                actions.AddRange(ActionParser.Parse(actionsElement.GetRawText()).Take(MaxActions));
            }

            return new InterruptionResult(
                outcome,
                actions,
                ReadOptionalString(root, "updated_goal"),
                ReadOptionalString(root, "message"),
                latencyMilliseconds);
        }
        catch (JsonException ex)
        {
            throw new GeminiResponseException($"Fast-Brain-Antwort ist kein gültiges JSON: {ex.Message}");
        }
    }

    private static Dictionary<string, object?> BuildExecutionSchema()
    {
        return new Dictionary<string, object?>
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?>
            {
                ["actions"] = GeminiActionSchema.BuildActionsArray(MaxActions)
            },
            ["required"] = new[] { "actions" }
        };
    }

    private static Dictionary<string, object?> BuildInterruptionSchema()
    {
        return new Dictionary<string, object?>
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?>
            {
                ["action"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["enum"] = new[] { "abort", "correct_and_continue", "replace_task" },
                    ["description"] = "Entscheidung für die Unterbrechung."
                },
                ["actions"] = GeminiActionSchema.BuildActionsArray(MaxActions, minItems: 0),
                ["updated_goal"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["description"] = "Aktualisiertes Ziel bei correct_and_continue (optional)."
                },
                ["message"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["description"] = "Optionaler kurzer deutscher Hinweis."
                }
            },
            ["required"] = new[] { "action" }
        };
    }

    private static string BuildPlanUserText(FastBrainRequest request)
    {
        var builder = new StringBuilder();
        builder.Append("Befehl: ").AppendLine(request.Command.Trim());
        if (!string.IsNullOrWhiteSpace(request.WindowTitle))
        {
            builder.Append("Aktives Fenster: ").AppendLine(request.WindowTitle.Trim());
        }

        if (!string.IsNullOrWhiteSpace(request.Context))
        {
            builder.Append("Kontext: ").AppendLine(request.Context.Trim());
        }

        builder.AppendLine();
        AppendUiaElements(builder, request.UiElements);
        builder.AppendLine();

        if (request.Mode == FastBrainMode.AnswerOnly)
        {
            builder.Append(
                "Beantworte die Informationsfrage knapp auf Deutsch in 1–2 Sätzen mit genau einer say-Aktion. " +
                "Führe keine Klicks aus. Antworte nur mit JSON im Format {\"actions\":[...]}.");
        }
        else
        {
            builder.Append(
                "Antworte nur mit JSON im Format {\"actions\":[...]} und maximal 2 sofort ausführbaren Aktionen. " +
                "Bevorzuge click_id, wenn das Ziel eindeutig in der UIA-Liste steht; sonst click_target.");
        }

        return builder.ToString();
    }

    private static string BuildInterruptionUserText(InterruptionRequest request)
    {
        var builder = new StringBuilder();
        builder.Append("Laufendes Ziel: ").AppendLine(request.RunningGoal.Trim());
        builder.Append("Neue Eingabe des Nutzers: ").AppendLine(request.NewInput.Trim());
        if (!string.IsNullOrWhiteSpace(request.WindowTitle))
        {
            builder.Append("Aktives Fenster: ").AppendLine(request.WindowTitle.Trim());
        }

        if (!string.IsNullOrWhiteSpace(request.Context))
        {
            builder.Append("Kontext: ").AppendLine(request.Context.Trim());
        }

        if (request.History is { Count: > 0 })
        {
            builder.AppendLine("Bisheriger Verlauf:");
            foreach (var step in request.History)
            {
                var outcome = step.Success ? "OK" : $"Fehler: {step.Error ?? "unbekannt"}";
                builder.Append("Schritt ").Append(step.Step).Append(": ")
                    .AppendLine(step.Summary + " → " + outcome);
            }
        }

        builder.AppendLine();
        AppendUiaElements(builder, request.UiElements);
        builder.AppendLine();
        builder.Append(
            "Entscheide, wie auf die Unterbrechung reagiert wird: abort, correct_and_continue oder replace_task. " +
            "Antworte nur mit JSON im Format " +
            "{\"action\":\"abort|correct_and_continue|replace_task\",\"actions\":[...],\"updated_goal\":\"...\",\"message\":\"...\"}. " +
            "actions enthält bei correct_and_continue 1 bis 2 Korrektur-Aktionen, sonst höchstens optional.");
        return builder.ToString();
    }

    private static void AppendUiaElements(StringBuilder builder, IReadOnlyList<UiElementInfo>? elements)
    {
        if (elements is { Count: > 0 })
        {
            builder.AppendLine("Sichtbare UIA-Elemente im Vordergrundfenster:");
            foreach (var element in elements)
            {
                builder.AppendLine(element.ToPromptLine());
            }
        }
        else
        {
            builder.AppendLine(
                "Sichtbare UIA-Elemente: keine gefunden. Nutze click_target mit einer klaren Beschreibung.");
        }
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
