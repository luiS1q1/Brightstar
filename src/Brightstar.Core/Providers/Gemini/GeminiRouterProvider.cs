using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using Brightstar.Core.Configuration;
using Brightstar.Core.Diagnostics;
using Brightstar.Core.Models;

namespace Brightstar.Core.Providers.Gemini;

/// <summary>
/// Stage 1 router backed by the Gemini Decisions API (<c>gemini-decision-2</c> by default).
/// Sends the German command, the active window title and the current screenshot with a
/// three-option <c>choice</c> question (fast, slow, answer_only). API errors fall back to
/// <c>fast</c> so the agent never blocks on routing.
/// </summary>
public sealed class GeminiRouterProvider : IRouterProvider
{
    public const string QuestionKey = "route";
    public const string FastOption = "fast";
    public const string SlowOption = "slow";
    public const string AnswerOnlyOption = "answer_only";

    private readonly GeminiApiClient _client;
    private readonly string _model;

    public GeminiRouterProvider(GeminiApiClient client, string? model = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _model = string.IsNullOrWhiteSpace(model) ? BrightstarConfig.DefaultRouterModel : model.Trim();
    }

    public string ProviderName => $"Gemini Router ({_model})";

    public string Model => _model;

    public async Task<RouterResult> RouteAsync(RouterRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Frame);

        var stopwatch = Stopwatch.StartNew();
        try
        {
            var body = BuildRequestBody(request);
            var json = await _client.SendJsonAsync("decisions", body, cancellationToken).ConfigureAwait(false);
            stopwatch.Stop();
            var route = ParseChoice(json);
            return new RouterResult(route, LatencyMilliseconds: stopwatch.Elapsed.TotalMilliseconds);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is GeminiApiException or GeminiRateLimitException or GeminiResponseException or HttpRequestException)
        {
            stopwatch.Stop();
            AppLog.Warn($"Router fehlgeschlagen, Fallback auf fast: {ex.Message}");
            return new RouterResult(
                RouterRoute.Fast,
                $"Fallback: {ex.Message}",
                stopwatch.Elapsed.TotalMilliseconds,
                UsedFallback: true);
        }
    }

    /// <summary>Builds the Decisions API request body. Pure and unit-testable.</summary>
    public Dictionary<string, object?> BuildRequestBody(RouterRequest request)
    {
        var command = request.Command?.Trim() ?? string.Empty;
        var windowTitle = string.IsNullOrWhiteSpace(request.WindowTitle)
            ? "(unbekannt)"
            : request.WindowTitle.Trim();

        var text =
            $"Befehl des Nutzers: \"{command}\"\n" +
            $"Aktives Fenster: \"{windowTitle}\"\n\n" +
            "Der Screenshot zeigt den aktuellen Bildschirm. Klassifiziere, wie der Befehl ausgeführt werden soll:\n" +
            "- fast: direkte 1–2-Schritt-Aktion auf dem aktuell sichtbaren Bildschirm.\n" +
            "- slow: mehrstufige oder komplexe Aufgabe über mehrere Klicks, Ansichten oder Apps hinweg.\n" +
            "- answer_only: reine Verständnis- oder Informationsfrage zum aktuellen Bildschirm (nur Textantwort, keine Klicks).\n" +
            "Wähle genau eine Option.";

        return new Dictionary<string, object?>
        {
            ["model"] = _model,
            ["input"] = new object[]
            {
                new Dictionary<string, object?>
                {
                    ["type"] = "text",
                    ["text"] = text
                },
                new Dictionary<string, object?>
                {
                    ["type"] = "image",
                    ["mime_type"] = request.Frame.ContentType,
                    ["data"] = Convert.ToBase64String(request.Frame.JpegBytes)
                }
            },
            ["questions"] = new Dictionary<string, object?>
            {
                [QuestionKey] = new Dictionary<string, object?>
                {
                    ["type"] = "choice",
                    ["instructions"] =
                        $"Welche Ausführungsart passt zum Befehl \"{command}\" auf dem aktuellen Bildschirm?",
                    ["criteria"] = new Dictionary<string, object?>
                    {
                        [FastOption] =
                            "Direkte 1–2-Schritt-Aktion auf dem aktuell sichtbaren Bildschirm, " +
                            "z. B. ein Klick, eine Eingabe oder ein Hotkey.",
                        [SlowOption] =
                            "Mehrstufige oder komplexe Aufgabe über mehrere Klicks, Ansichten oder Apps hinweg.",
                        [AnswerOnlyOption] =
                            "Reine Verständnis- oder Informationsfrage zum aktuellen Bildschirm; " +
                            "Antwort nur als Text, keine Klicks."
                    }
                }
            }
        };
    }

    /// <summary>Parses the Decisions API choice answer into a route. Pure and unit-testable.</summary>
    public static RouterRoute ParseChoice(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
            {
                var message = error.TryGetProperty("message", out var errorMessage) ? errorMessage.GetString() : null;
                throw new GeminiResponseException(message ?? "Decisions-API-Fehler.");
            }

            if (!root.TryGetProperty("answers", out var answers) ||
                answers.ValueKind != JsonValueKind.Object ||
                !answers.TryGetProperty(QuestionKey, out var answer) ||
                answer.ValueKind != JsonValueKind.Object)
            {
                throw new GeminiResponseException("Router-Antwort enthält keine Antwort für 'route'.");
            }

            if (!answer.TryGetProperty("choice", out var choiceElement) || choiceElement.ValueKind != JsonValueKind.String)
            {
                throw new GeminiResponseException("Router-Antwort enthält keine Wahl.");
            }

            var choice = choiceElement.GetString()?.Trim().ToLowerInvariant();
            return choice switch
            {
                FastOption => RouterRoute.Fast,
                SlowOption => RouterRoute.Slow,
                AnswerOnlyOption => RouterRoute.AnswerOnly,
                _ => throw new GeminiResponseException($"Unbekannte Router-Option: {choice}")
            };
        }
        catch (JsonException ex)
        {
            throw new GeminiResponseException($"Router-Antwort ist kein gültiges JSON: {ex.Message}");
        }
    }
}
