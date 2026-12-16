using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Brightstar.Core.Actions;
using Brightstar.Core.Configuration;
using Brightstar.Core.Models;

namespace Brightstar.Core.Providers.Gemini;

/// <summary>
/// Visual grounder backed by Gemini (<c>gemini-4-hydrogen</c> by default). Sends the scaled JPEG
/// screenshot plus a short target description and asks for strict JSON with normalized
/// coordinates (x, y) in 0..1000 and a <c>found</c> flag. Coordinate mapping to physical monitor
/// pixels happens in <c>ClickEngine</c> via <c>CoordinateMapper</c>.
/// </summary>
public sealed class GeminiGrounderProvider : IGrounderProvider
{
    private const string SystemPrompt =
        "Du bist ein präziser visueller Grounder für Desktop-Screenshots. " +
        "Finde das beschriebene UI-Ziel im Screenshot und gib seine Mitte als normalisierte " +
        "Koordinaten (x, y) im Bereich 0..1000 an. (0,0) ist oben links, (1000,1000) ist unten rechts. " +
        "Wenn das Ziel nicht sichtbar ist, setze found=false und x=0, y=0. " +
        "Antworte ausschließlich mit JSON.";

    private static readonly Dictionary<string, object?> GroundingSchema = new()
    {
        ["type"] = "object",
        ["properties"] = new Dictionary<string, object?>
        {
            ["found"] = new Dictionary<string, object?>
            {
                ["type"] = "boolean",
                ["description"] = "True, wenn das Ziel im Screenshot sichtbar ist."
            },
            ["x"] = new Dictionary<string, object?>
            {
                ["type"] = "integer",
                ["minimum"] = 0,
                ["maximum"] = 1000,
                ["description"] = "Normalisierte X-Koordinate (0 links, 1000 rechts)."
            },
            ["y"] = new Dictionary<string, object?>
            {
                ["type"] = "integer",
                ["minimum"] = 0,
                ["maximum"] = 1000,
                ["description"] = "Normalisierte Y-Koordinate (0 oben, 1000 unten)."
            },
            ["reason"] = new Dictionary<string, object?>
            {
                ["type"] = "string",
                ["description"] = "Kurze Begründung."
            }
        },
        ["required"] = new[] { "found", "x", "y" }
    };

    private readonly GeminiApiClient _client;
    private readonly string _model;

    public GeminiGrounderProvider(GeminiApiClient client, string? model = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _model = string.IsNullOrWhiteSpace(model) ? BrightstarConfig.DefaultGrounderModel : model.Trim();
    }

    public string ProviderName => $"Gemini Grounder ({_model})";

    public string Model => _model;

    public async Task<GroundingResult> LocateAsync(GroundingRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Frame);

        var stopwatch = Stopwatch.StartNew();
        var prompt = BuildPrompt(request);

        var body = new Dictionary<string, object?>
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
                        new Dictionary<string, object?> { ["text"] = prompt },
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
                ["responseJsonSchema"] = GroundingSchema
            }
        };

        var text = await _client.GenerateContentAsync(_model, body, cancellationToken).ConfigureAwait(false);
        stopwatch.Stop();
        var result = ParseResult(text);
        return result with { LatencyMilliseconds = stopwatch.Elapsed.TotalMilliseconds };
    }

    /// <summary>Parses the strict JSON grounding answer. Pure and unit-testable.</summary>
    public static GroundingResult ParseResult(string text)
    {
        var payload = JsonPayload.Extract(text) ?? throw new GeminiResponseException("Grounder-Antwort enthält kein JSON.");
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new GeminiResponseException("Grounder-Antwort muss ein JSON-Objekt sein.");
            }

            var found = root.TryGetProperty("found", out var foundElement) &&
                        foundElement.ValueKind == JsonValueKind.True;
            var x = ReadCoordinate(root, "x");
            var y = ReadCoordinate(root, "y");
            var reason = root.TryGetProperty("reason", out var reasonElement) && reasonElement.ValueKind == JsonValueKind.String
                ? reasonElement.GetString()
                : null;

            if (!found)
            {
                return new GroundingResult(false, 0, 0, reason);
            }

            return new GroundingResult(true, x, y, reason);
        }
        catch (JsonException ex)
        {
            throw new GeminiResponseException($"Grounder-Antwort ist kein gültiges JSON: {ex.Message}");
        }
    }

    private static int ReadCoordinate(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var element) || element.ValueKind != JsonValueKind.Number)
        {
            return 0;
        }

        double value;
        if (!element.TryGetDouble(out value) || double.IsNaN(value) || double.IsInfinity(value))
        {
            return 0;
        }

        var rounded = (int)Math.Round(value, MidpointRounding.AwayFromZero);
        return Math.Clamp(rounded, 0, 1000);
    }

    private static string BuildPrompt(GroundingRequest request)
    {
        var description = string.IsNullOrWhiteSpace(request.TargetDescription)
            ? "(keine Beschreibung)"
            : request.TargetDescription.Trim();

        var prompt =
            "Ziel: \"" + description + "\"\n" +
            "Der Screenshot zeigt einen kompletten Monitor. " +
            "Gib die normalisierte Mitte des Ziels als x und y (0..1000) an. " +
            "Antworte nur mit JSON: {\"found\": true, \"x\": 123, \"y\": 456, \"reason\": \"...\"}";

        if (!string.IsNullOrWhiteSpace(request.PreviousFailureHint))
        {
            prompt += "\nWichtiger Hinweis: " + request.PreviousFailureHint.Trim();
        }

        return prompt;
    }
}
