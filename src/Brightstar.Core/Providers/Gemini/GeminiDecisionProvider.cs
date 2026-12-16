using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Brightstar.Core.Configuration;
using Brightstar.Core.Models;

namespace Brightstar.Core.Providers.Gemini;

/// <summary>
/// Post-click verifier backed by the Gemini Decisions API (<c>gemini-decision-2</c> by default).
/// Sends before/after JPEGs with a binary <c>noul</c> question and returns the calibrated
/// probability (0..1) that the click caused the expected visible change.
/// </summary>
public sealed class GeminiDecisionProvider : IDecisionProvider
{
    public const string QuestionKey = "click_effect";

    private readonly GeminiApiClient _client;
    private readonly string _model;

    public GeminiDecisionProvider(GeminiApiClient client, string? model = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _model = string.IsNullOrWhiteSpace(model) ? BrightstarConfig.DefaultDecisionModel : model.Trim();
    }

    public string ProviderName => $"Gemini Decision ({_model})";

    public string Model => _model;

    public async Task<DecisionResult> VerifyAsync(DecisionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Before);
        ArgumentNullException.ThrowIfNull(request.After);

        var stopwatch = Stopwatch.StartNew();
        var body = BuildRequestBody(request);
        var json = await _client.SendJsonAsync("decisions", body, cancellationToken).ConfigureAwait(false);
        stopwatch.Stop();

        var probability = ParseProbability(json);
        return new DecisionResult(probability, stopwatch.Elapsed.TotalMilliseconds);
    }

    /// <summary>Builds the Decisions API request body. Pure and unit-testable.</summary>
    public Dictionary<string, object?> BuildRequestBody(DecisionRequest request)
    {
        var target = string.IsNullOrWhiteSpace(request.TargetDescription)
            ? "das Ziel"
            : request.TargetDescription.Trim();
        var question = $"Hat der Klick auf '{target}' die erwartete sichtbare Änderung auf dem Bildschirm ausgelöst?";

        return new Dictionary<string, object?>
        {
            ["model"] = _model,
            ["input"] = new object[]
            {
                new Dictionary<string, object?>
                {
                    ["type"] = "text",
                    ["text"] = "Vorher-Screenshot (vor dem Klick) und Nachher-Screenshot (nach dem Klick). " +
                               "Prüfe, ob der Nachher-Screenshot eine sichtbare Änderung gegenüber dem Vorher-Screenshot zeigt."
                },
                new Dictionary<string, object?>
                {
                    ["type"] = "image",
                    ["mime_type"] = request.Before.ContentType,
                    ["data"] = Convert.ToBase64String(request.Before.JpegBytes)
                },
                new Dictionary<string, object?>
                {
                    ["type"] = "image",
                    ["mime_type"] = request.After.ContentType,
                    ["data"] = Convert.ToBase64String(request.After.JpegBytes)
                }
            },
            ["questions"] = new Dictionary<string, object?>
            {
                [QuestionKey] = new Dictionary<string, object?>
                {
                    ["type"] = "noul",
                    ["instructions"] = question,
                    ["criteria"] = new Dictionary<string, object?>
                    {
                        ["true_description"] =
                            "Der Nachher-Screenshot zeigt eine sichtbare Änderung gegenüber dem Vorher-Screenshot " +
                            "(z. B. neues Fenster, Menü, Dialog, markierter Text oder anderer Bildschirminhalt).",
                        ["false_description"] =
                            "Der Nachher-Screenshot sieht praktisch unverändert aus; der Klick hatte keine sichtbare Wirkung."
                    }
                }
            }
        };
    }

    /// <summary>Parses the Decisions API response into a probability in 0..1. Pure and unit-testable.</summary>
    public static double ParseProbability(string json)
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

            if (!root.TryGetProperty("answers", out var answers) || answers.ValueKind != JsonValueKind.Object)
            {
                throw new GeminiResponseException("Decisions-Antwort enthält keine answers.");
            }

            if (!answers.TryGetProperty(QuestionKey, out var answer) || answer.ValueKind != JsonValueKind.Object)
            {
                throw new GeminiResponseException($"Decisions-Antwort enthält keine Antwort für '{QuestionKey}'.");
            }

            double value;
            if (answer.TryGetProperty("noul", out var noul) && noul.ValueKind == JsonValueKind.Number)
            {
                value = noul.GetDouble();
            }
            else if (answer.TryGetProperty("confidence", out var confidence) && confidence.ValueKind == JsonValueKind.Number)
            {
                value = confidence.GetDouble();
            }
            else
            {
                throw new GeminiResponseException("Decisions-Antwort enthält keine Wahrscheinlichkeit.");
            }

            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                throw new GeminiResponseException("Decisions-Antwort enthält eine ungültige Wahrscheinlichkeit.");
            }

            return Math.Clamp(value, 0.0, 1.0);
        }
        catch (JsonException ex)
        {
            throw new GeminiResponseException($"Decisions-Antwort ist kein gültiges JSON: {ex.Message}");
        }
    }
}
