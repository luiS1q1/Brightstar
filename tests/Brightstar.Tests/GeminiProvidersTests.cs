using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Brightstar.Core.Actions;
using Brightstar.Core.Click;
using Brightstar.Core.Models;
using Brightstar.Core.Providers.Gemini;
using Xunit;

namespace Brightstar.Tests;

public sealed class GeminiProvidersTests
{
    private const string BaseUrl = "https://example.test/v1beta";

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpResponseMessage>> _responses = new();

        public List<string> RequestUris { get; } = new();
        public List<string> RequestBodies { get; } = new();
        public List<string> ApiKeys { get; } = new();

        public void Enqueue(Func<HttpResponseMessage> factory) => _responses.Enqueue(factory);

        public void EnqueueJson(HttpStatusCode status, string json) =>
            _responses.Enqueue(() => new HttpResponseMessage(status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUris.Add(request.RequestUri!.ToString());
            RequestBodies.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));
            ApiKeys.Add(request.Headers.TryGetValues("x-goog-api-key", out var values) ? string.Join(",", values) : string.Empty);
            if (_responses.Count == 0)
            {
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            }

            return _responses.Dequeue()();
        }
    }

    private static string GenerateContentResponse(string text) =>
        JsonSerializer.Serialize(new
        {
            candidates = new[]
            {
                new
                {
                    content = new
                    {
                        parts = new[] { new { text } }
                    }
                }
            }
        });

    private static GeminiApiClient CreateClient(
        RecordingHandler handler,
        out HttpClient http,
        int maxRetries = 2,
        TimeSpan? baseRetryDelay = null,
        List<TimeSpan>? delays = null)
    {
        http = new HttpClient(handler);
        return new GeminiApiClient(
            "test-key",
            http,
            BaseUrl,
            maxRetries,
            baseRetryDelay ?? TimeSpan.FromMilliseconds(500),
            (delay, _) =>
            {
                delays?.Add(delay);
                return Task.CompletedTask;
            });
    }

    [Fact]
    public async Task GenerateContent_Retries429WithExponentialBackoff_ThenSucceeds()
    {
        var handler = new RecordingHandler();
        handler.EnqueueJson(HttpStatusCode.TooManyRequests, "{}");
        handler.EnqueueJson(HttpStatusCode.TooManyRequests, "{}");
        handler.EnqueueJson(HttpStatusCode.OK, GenerateContentResponse("ok"));
        var delays = new List<TimeSpan>();
        using var client = CreateClient(handler, out var http, delays: delays);
        using var httpLifetime = http;

        var text = await client.GenerateContentAsync("gemini-3.5-flash-lite", new Dictionary<string, object?> { ["contents"] = "hi" });

        Assert.Equal("ok", text);
        Assert.Equal(3, handler.RequestUris.Count);
        Assert.All(handler.RequestUris, uri =>
            Assert.Equal("https://example.test/v1beta/models/gemini-3.5-flash-lite:generateContent", uri));
        Assert.All(handler.ApiKeys, key => Assert.Equal("test-key", key));
        Assert.Equal(new[] { TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(1000) }, delays);
    }

    [Fact]
    public async Task SendJson_429Exhausted_ThrowsGeminiRateLimitExceptionAfterShortRetries()
    {
        var handler = new RecordingHandler();
        handler.EnqueueJson(HttpStatusCode.TooManyRequests, "{}");
        handler.EnqueueJson(HttpStatusCode.TooManyRequests, "{}");
        handler.EnqueueJson(HttpStatusCode.TooManyRequests, "{}");
        var delays = new List<TimeSpan>();
        using var client = CreateClient(handler, out var http, maxRetries: 2, baseRetryDelay: TimeSpan.FromMilliseconds(100), delays: delays);
        using var httpLifetime = http;

        await Assert.ThrowsAsync<GeminiRateLimitException>(() => client.SendJsonAsync("decisions", new { model = "gemini-decision-2" }));

        Assert.Equal(3, handler.RequestUris.Count);
        Assert.Equal(new[] { TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200) }, delays);
        Assert.Equal("https://example.test/v1beta/decisions", handler.RequestUris[0]);
    }

    [Fact]
    public async Task SendJson_RespectsRetryAfterHeader()
    {
        var handler = new RecordingHandler();
        handler.Enqueue(() =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(2));
            return response;
        });
        handler.EnqueueJson(HttpStatusCode.OK, """{"answers":{"click_effect":{"noul":0.7}}}""");
        var delays = new List<TimeSpan>();
        using var client = CreateClient(handler, out var http, delays: delays);
        using var httpLifetime = http;

        var json = await client.SendJsonAsync("decisions", new { });

        Assert.Contains("0.7", json);
        var delay = Assert.Single(delays);
        Assert.Equal(TimeSpan.FromSeconds(2), delay);
    }

    [Fact]
    public async Task SendJson_Non429Error_ThrowsGeminiApiExceptionWithoutRetry()
    {
        var handler = new RecordingHandler();
        handler.EnqueueJson(HttpStatusCode.BadRequest, """{"error":{"code":400,"message":"API key not valid. Please pass a valid API key."}}""");
        var delays = new List<TimeSpan>();
        using var client = CreateClient(handler, out var http, delays: delays);
        using var httpLifetime = http;

        var exception = await Assert.ThrowsAsync<GeminiApiException>(
            () => client.SendJsonAsync("decisions", new { }));

        Assert.Equal(400, exception.StatusCode);
        Assert.Contains("API key not valid", exception.Message);
        Assert.Single(handler.RequestUris);
        Assert.Empty(delays);
    }

    [Fact]
    public void ExtractText_SkipsThoughtPartsAndConcatenatesText()
    {
        var json = """
            {"candidates":[{"content":{"parts":[
              {"thought":true,"text":"Denken"},
              {"text":"Hal"},
              {"text":"lo"}
            ]}}]}
            """;

        Assert.Equal("Hallo", GeminiApiClient.ExtractText(json));
    }

    [Fact]
    public async Task DecisionProvider_PostsNoulQuestionWithBeforeAfterImagesAndParsesProbability()
    {
        var handler = new RecordingHandler();
        handler.EnqueueJson(HttpStatusCode.OK, """{"answers":{"click_effect":{"type":"noul","confidence":0.97,"noul":0.87}}}""");
        using var client = CreateClient(handler, out var http);
        using var httpLifetime = http;
        var provider = new GeminiDecisionProvider(client);
        var before = FakeScreenCaptureService.CreateFrame(tag: 1);
        var after = FakeScreenCaptureService.CreateFrame(tag: 2);

        var result = await provider.VerifyAsync(new DecisionRequest(before, after, "Speichern"));

        Assert.Equal(0.87, result.Probability, 6);
        Assert.True(result.LatencyMilliseconds >= 0);
        Assert.Equal("https://example.test/v1beta/decisions", handler.RequestUris[0]);
        Assert.Equal("test-key", handler.ApiKeys[0]);

        using var document = JsonDocument.Parse(handler.RequestBodies[0]);
        var root = document.RootElement;
        Assert.Equal("gemini-decision-2", root.GetProperty("model").GetString());
        var question = root.GetProperty("questions").GetProperty("click_effect");
        Assert.Equal("noul", question.GetProperty("type").GetString());
        var instructions = question.GetProperty("instructions").GetString();
        Assert.Contains("Speichern", instructions);
        Assert.Contains("sichtbare Änderung", instructions);
        Assert.Contains("false", instructions);
        // Official noul schema: only type + instructions, no criteria block.
        Assert.False(question.TryGetProperty("criteria", out _));
        var questionFields = question.EnumerateObject().Select(property => property.Name).OrderBy(name => name).ToArray();
        Assert.Equal(new[] { "instructions", "type" }, questionFields);

        var input = root.GetProperty("input");
        Assert.Equal(3, input.GetArrayLength());
        Assert.Equal("text", input[0].GetProperty("type").GetString());
        Assert.Equal("image", input[1].GetProperty("type").GetString());
        Assert.Equal("image/jpeg", input[1].GetProperty("mime_type").GetString());
        Assert.Equal(Convert.ToBase64String(before.JpegBytes), input[1].GetProperty("data").GetString());
        Assert.Equal(Convert.ToBase64String(after.JpegBytes), input[2].GetProperty("data").GetString());
    }

    [Theory]
    [InlineData("""{"answers":{"click_effect":{"noul":0.42}}}""", 0.42)]
    [InlineData("""{"answers":{"click_effect":{"noul":1.5}}}""", 1.0)]
    [InlineData("""{"answers":{"click_effect":{"noul":-0.2}}}""", 0.0)]
    [InlineData("""{"answers":{"click_effect":{"confidence":0.66}}}""", 0.66)]
    public void DecisionParseProbability_ReadsAndClampsNoul(string json, double expected)
    {
        Assert.Equal(expected, GeminiDecisionProvider.ParseProbability(json), 6);
    }

    [Theory]
    [InlineData("""{"answers":{}}""")]
    [InlineData("""{"answers":{"click_effect":{}}}""")]
    [InlineData("kein json")]
    public void DecisionParseProbability_InvalidResponse_ThrowsGeminiResponseException(string json)
    {
        Assert.Throws<GeminiResponseException>(() => GeminiDecisionProvider.ParseProbability(json));
    }

    [Fact]
    public async Task GrounderProvider_SendsJpegAndStrictSchemaAndParsesCoordinates()
    {
        var handler = new RecordingHandler();
        handler.EnqueueJson(
            HttpStatusCode.OK,
            GenerateContentResponse("""{"found":true,"x":512,"y":340,"reason":"Button sichtbar"}"""));
        using var client = CreateClient(handler, out var http);
        using var httpLifetime = http;
        var provider = new GeminiGrounderProvider(client);
        var frame = FakeScreenCaptureService.CreateFrame();

        var result = await provider.LocateAsync(new GroundingRequest(
            frame,
            "Speichern-Button",
            "Der vorherige Klick bei (100, 100) hatte keinen sichtbaren Effekt."));

        Assert.True(result.Found);
        Assert.Equal(512, result.NormalizedX);
        Assert.Equal(340, result.NormalizedY);
        Assert.Equal("Button sichtbar", result.Reason);
        Assert.True(result.LatencyMilliseconds >= 0);
        Assert.Equal("https://example.test/v1beta/models/gemini-4-hydrogen:generateContent", handler.RequestUris[0]);

        using var document = JsonDocument.Parse(handler.RequestBodies[0]);
        var root = document.RootElement;
        var parts = root.GetProperty("contents")[0].GetProperty("parts");
        var prompt = parts[0].GetProperty("text").GetString();
        Assert.Contains("Speichern-Button", prompt);
        Assert.Contains("Der vorherige Klick bei (100, 100)", prompt);
        Assert.Equal("image/jpeg", parts[1].GetProperty("inlineData").GetProperty("mimeType").GetString());
        Assert.Equal(Convert.ToBase64String(frame.JpegBytes), parts[1].GetProperty("inlineData").GetProperty("data").GetString());

        var config = root.GetProperty("generationConfig");
        Assert.Equal("application/json", config.GetProperty("responseMimeType").GetString());
        var schema = config.GetProperty("responseJsonSchema");
        var properties = schema.GetProperty("properties");
        Assert.Equal("boolean", properties.GetProperty("found").GetProperty("type").GetString());
        Assert.Equal(0, properties.GetProperty("x").GetProperty("minimum").GetInt32());
        Assert.Equal(1000, properties.GetProperty("x").GetProperty("maximum").GetInt32());
        Assert.Equal(1000, properties.GetProperty("y").GetProperty("maximum").GetInt32());
        var required = schema.GetProperty("required").EnumerateArray().Select(element => element.GetString()).ToArray();
        Assert.Contains("found", required);
        Assert.Contains("x", required);
        Assert.Contains("y", required);
    }

    [Fact]
    public void GrounderParseResult_StripsCodeFencesAndClampsCoordinates()
    {
        var result = GeminiGrounderProvider.ParseResult("```json\n{\"found\": true, \"x\": 1200, \"y\": -5}\n```");

        Assert.True(result.Found);
        Assert.Equal(1000, result.NormalizedX);
        Assert.Equal(0, result.NormalizedY);
    }

    [Fact]
    public void GrounderParseResult_NotFoundReturnsZeroCoordinates()
    {
        var result = GeminiGrounderProvider.ParseResult("""{"found":false,"x":500,"y":500,"reason":"nicht da"}""");

        Assert.False(result.Found);
        Assert.Equal(0, result.NormalizedX);
        Assert.Equal(0, result.NormalizedY);
        Assert.Equal("nicht da", result.Reason);
    }

    [Fact]
    public async Task GrounderProvider_429Exhausted_ThrowsGeminiRateLimitException()
    {
        var handler = new RecordingHandler();
        handler.EnqueueJson(HttpStatusCode.TooManyRequests, "{}");
        handler.EnqueueJson(HttpStatusCode.TooManyRequests, "{}");
        using var client = CreateClient(handler, out var http, maxRetries: 1, baseRetryDelay: TimeSpan.FromMilliseconds(1));
        using var httpLifetime = http;
        var provider = new GeminiGrounderProvider(client);

        await Assert.ThrowsAsync<GeminiRateLimitException>(
            () => provider.LocateAsync(new GroundingRequest(FakeScreenCaptureService.CreateFrame(), "Weiter")));

        Assert.Equal(2, handler.RequestUris.Count);
    }

    [Fact]
    public async Task PlannerProvider_SendsCommandScreenshotAndUiaListAndValidatesPlan()
    {
        var plan = """{"actions":[{"click_id":{"id":1,"label":"Speichern"}},{"done":{"summary":"Fertig."}}]}""";
        var handler = new RecordingHandler();
        handler.EnqueueJson(HttpStatusCode.OK, GenerateContentResponse(plan));
        using var client = CreateClient(handler, out var http);
        using var httpLifetime = http;
        var planner = new GeminiSingleStepPlanner(client);
        var request = new ModelRequest(
            "SYSTEM-PROMPT",
            "Klicke auf Speichern",
            [new ModelImage([9, 8, 7], "image/jpeg", 1000, 500)],
            [new UiElementInfo(1, "Button", "Speichern", new ScreenRect(10, 20, 80, 30))]);

        var response = await planner.GenerateAsync(request);

        Assert.Equal(plan, response.Text);
        Assert.Equal("https://example.test/v1beta/models/gemini-3.5-flash-lite:generateContent", handler.RequestUris[0]);

        using var document = JsonDocument.Parse(handler.RequestBodies[0]);
        var root = document.RootElement;
        Assert.Equal("SYSTEM-PROMPT", root.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString());
        var parts = root.GetProperty("contents")[0].GetProperty("parts");
        var userText = parts[0].GetProperty("text").GetString();
        Assert.Contains("Befehl: Klicke auf Speichern", userText);
        Assert.Contains("#1 [Button] \"Speichern\" @(10,20,80,30)", userText);
        Assert.Equal("image/jpeg", parts[1].GetProperty("inlineData").GetProperty("mimeType").GetString());
        Assert.Equal(Convert.ToBase64String(new byte[] { 9, 8, 7 }), parts[1].GetProperty("inlineData").GetProperty("data").GetString());

        var config = root.GetProperty("generationConfig");
        Assert.Equal("application/json", config.GetProperty("responseMimeType").GetString());
        var actionsSchema = config.GetProperty("responseJsonSchema").GetProperty("properties").GetProperty("actions");
        Assert.Equal(3, actionsSchema.GetProperty("maxItems").GetInt32());
        var actionProperties = actionsSchema.GetProperty("items").GetProperty("properties");
        foreach (var name in new[]
                 {
                     "click_id", "click_target", "double_click", "right_click", "type_text",
                     "hotkey", "scroll", "wait", "say", "done"
                 })
        {
            Assert.True(actionProperties.TryGetProperty(name, out _), $"Schema fehlt: {name}");
        }
    }

    [Fact]
    public async Task PlannerProvider_InvalidJson_ThrowsActionParseException()
    {
        var handler = new RecordingHandler();
        handler.EnqueueJson(HttpStatusCode.OK, GenerateContentResponse("Das ist kein JSON."));
        using var client = CreateClient(handler, out var http);
        using var httpLifetime = http;
        var planner = new GeminiSingleStepPlanner(client);

        await Assert.ThrowsAsync<ActionParseException>(
            () => planner.GenerateAsync(new ModelRequest("system", "Befehl")));
    }

    [Fact]
    public async Task PlannerProvider_PlanInCodeFence_IsAccepted()
    {
        var plan = "```json\n{\"actions\":[{\"done\":{\"summary\":\"Fertig.\"}}]}\n```";
        var handler = new RecordingHandler();
        handler.EnqueueJson(HttpStatusCode.OK, GenerateContentResponse(plan));
        using var client = CreateClient(handler, out var http);
        using var httpLifetime = http;
        var planner = new GeminiSingleStepPlanner(client);

        var response = await planner.GenerateAsync(new ModelRequest("system", "Befehl"));

        var actions = ActionParser.Parse(response.Text);
        Assert.Equal(new DoneAction("Fertig."), Assert.Single(actions));
    }
}
