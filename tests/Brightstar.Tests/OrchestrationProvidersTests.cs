using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Brightstar.Core.Actions;
using Brightstar.Core.Models;
using Brightstar.Core.Providers.Gemini;
using Xunit;

namespace Brightstar.Tests;

public sealed class OrchestrationProvidersTests
{
    private const string BaseUrl = "https://example.test/v1beta";

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpResponseMessage>> _responses = new();

        public List<string> RequestUris { get; } = new();
        public List<string> RequestBodies { get; } = new();
        public List<string> ApiKeys { get; } = new();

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

    private static GeminiApiClient CreateClient(RecordingHandler handler, out HttpClient http)
    {
        http = new HttpClient(handler);
        return new GeminiApiClient(
            "test-key",
            http,
            BaseUrl,
            maxRetries: 1,
            baseRetryDelay: TimeSpan.FromMilliseconds(1),
            delay: (_, _) => Task.CompletedTask);
    }

    // ---- Stage 1: router -------------------------------------------------------------------

    [Fact]
    public async Task RouterProvider_SendsChoiceQuestionWithThreeCriteriaOptionsAndParsesSlow()
    {
        var handler = new RecordingHandler();
        handler.EnqueueJson(
            HttpStatusCode.OK,
            """{"answers":{"route":{"type":"choice","choice":"slow","probabilities":{"fast":0.05,"slow":0.9,"answer_only":0.05},"confidence":0.9}}}""");
        using var client = CreateClient(handler, out var http);
        using var httpLifetime = http;
        var provider = new GeminiRouterProvider(client);
        var frame = FakeScreenCaptureService.CreateFrame();

        var result = await provider.RouteAsync(new RouterRequest(
            "Öffne die Einstellungen und ändere die Sprache",
            "Editor – Dokument",
            frame));

        Assert.Equal(RouterRoute.Slow, result.Route);
        Assert.False(result.UsedFallback);
        Assert.Equal("https://example.test/v1beta/decisions", handler.RequestUris[0]);
        Assert.Equal("test-key", handler.ApiKeys[0]);

        using var document = JsonDocument.Parse(handler.RequestBodies[0]);
        var root = document.RootElement;
        Assert.Equal("gemini-decision-2", root.GetProperty("model").GetString());

        var input = root.GetProperty("input");
        Assert.Equal(2, input.GetArrayLength());
        var text = input[0].GetProperty("text").GetString();
        Assert.Contains("Öffne die Einstellungen und ändere die Sprache", text);
        Assert.Contains("Editor – Dokument", text);
        Assert.Equal("image", input[1].GetProperty("type").GetString());
        Assert.Equal("image/jpeg", input[1].GetProperty("mime_type").GetString());
        Assert.Equal(Convert.ToBase64String(frame.JpegBytes), input[1].GetProperty("data").GetString());

        var question = root.GetProperty("questions").GetProperty("route");
        Assert.Equal("choice", question.GetProperty("type").GetString());
        Assert.Contains("Öffne die Einstellungen", question.GetProperty("instructions").GetString());
        var criteria = question.GetProperty("criteria");
        var names = criteria.EnumerateObject().Select(property => property.Name).OrderBy(name => name).ToArray();
        Assert.Equal(new[] { "answer_only", "fast", "slow" }, names);
        Assert.All(criteria.EnumerateObject(), property =>
            Assert.False(string.IsNullOrWhiteSpace(property.Value.GetString())));
    }

    [Theory]
    [InlineData("fast", RouterRoute.Fast)]
    [InlineData("slow", RouterRoute.Slow)]
    [InlineData("answer_only", RouterRoute.AnswerOnly)]
    public void RouterParseChoice_ParsesAllOptions(string choice, RouterRoute expected)
    {
        var json = "{\"answers\":{\"route\":{\"type\":\"choice\",\"choice\":\"" + choice +
                   "\",\"confidence\":0.9}}}";

        Assert.Equal(expected, GeminiRouterProvider.ParseChoice(json));
    }

    [Fact]
    public async Task RouterProvider_ApiError_FallsBackToFast()
    {
        var handler = new RecordingHandler();
        handler.EnqueueJson(HttpStatusCode.InternalServerError, """{"error":{"message":"boom"}}""");
        using var client = CreateClient(handler, out var http);
        using var httpLifetime = http;
        var provider = new GeminiRouterProvider(client);

        var result = await provider.RouteAsync(new RouterRequest(
            "Klicke auf OK",
            "Fenster",
            FakeScreenCaptureService.CreateFrame()));

        Assert.Equal(RouterRoute.Fast, result.Route);
        Assert.True(result.UsedFallback);
        Assert.Contains("boom", result.Reason);
        Assert.Single(handler.RequestUris);
    }

    [Fact]
    public async Task RouterProvider_InvalidChoice_FallsBackToFast()
    {
        var handler = new RecordingHandler();
        handler.EnqueueJson(HttpStatusCode.OK, """{"answers":{"route":{"type":"choice","choice":"unknown"}}}""");
        using var client = CreateClient(handler, out var http);
        using var httpLifetime = http;
        var provider = new GeminiRouterProvider(client);

        var result = await provider.RouteAsync(new RouterRequest(
            "Klicke auf OK",
            "Fenster",
            FakeScreenCaptureService.CreateFrame()));

        Assert.Equal(RouterRoute.Fast, result.Route);
        Assert.True(result.UsedFallback);
    }

    // ---- Stage 2: fast brain ---------------------------------------------------------------

    [Fact]
    public async Task FastBrainProvider_DisablesReasoningAndParsesDirectActions()
    {
        var plan = """{"actions":[{"click_id":{"id":1,"label":"Speichern"}},{"done":{"summary":"Gespeichert."}}]}""";
        var handler = new RecordingHandler();
        handler.EnqueueJson(HttpStatusCode.OK, GenerateContentResponse(plan));
        using var client = CreateClient(handler, out var http);
        using var httpLifetime = http;
        var provider = new GeminiFastBrainProvider(client);
        var frame = FakeScreenCaptureService.CreateFrame();

        var result = await provider.PlanAsync(new FastBrainRequest(
            "Klicke auf Speichern",
            frame,
            [new UiElementInfo(1, "Button", "Speichern", new ScreenRect(10, 20, 80, 30))],
            "Editor"));

        Assert.Equal(2, result.Actions.Count);
        Assert.Equal(new ClickIdAction(1, "Speichern"), result.Actions[0]);
        Assert.Equal(new DoneAction("Gespeichert."), result.Actions[1]);
        Assert.Null(result.AnswerText);
        Assert.Equal("https://example.test/v1beta/models/gemini-3.5-flash-lite:generateContent", handler.RequestUris[0]);

        using var document = JsonDocument.Parse(handler.RequestBodies[0]);
        var root = document.RootElement;
        var config = root.GetProperty("generationConfig");
        Assert.Equal("application/json", config.GetProperty("responseMimeType").GetString());
        Assert.Equal(0, config.GetProperty("thinkingConfig").GetProperty("thinkingBudget").GetInt32());

        var actionsSchema = config.GetProperty("responseJsonSchema").GetProperty("properties").GetProperty("actions");
        Assert.Equal(2, actionsSchema.GetProperty("maxItems").GetInt32());
        var actionProperties = actionsSchema.GetProperty("items").GetProperty("properties");
        Assert.True(actionProperties.TryGetProperty("click_id", out _));
        Assert.True(actionProperties.TryGetProperty("click_target", out _));
        Assert.True(actionProperties.TryGetProperty("volume", out _));

        var parts = root.GetProperty("contents")[0].GetProperty("parts");
        var userText = parts[0].GetProperty("text").GetString();
        Assert.Contains("Befehl: Klicke auf Speichern", userText);
        Assert.Contains("Aktives Fenster: Editor", userText);
        Assert.Contains("#1 [Button] \"Speichern\"", userText);
        Assert.Equal("image/jpeg", parts[1].GetProperty("inlineData").GetProperty("mimeType").GetString());
        Assert.Equal(Convert.ToBase64String(frame.JpegBytes), parts[1].GetProperty("inlineData").GetProperty("data").GetString());
    }

    [Fact]
    public async Task FastBrainProvider_AnswerOnly_ReturnsSayAnswer()
    {
        var plan = """{"actions":[{"say":{"text":"Das Fenster zeigt einen Editor."}}]}""";
        var handler = new RecordingHandler();
        handler.EnqueueJson(HttpStatusCode.OK, GenerateContentResponse(plan));
        using var client = CreateClient(handler, out var http);
        using var httpLifetime = http;
        var provider = new GeminiFastBrainProvider(client);

        var result = await provider.PlanAsync(new FastBrainRequest(
            "Was sehe ich?",
            FakeScreenCaptureService.CreateFrame(),
            [],
            "Editor",
            FastBrainMode.AnswerOnly));

        Assert.Equal("Das Fenster zeigt einen Editor.", result.AnswerText);
        var say = Assert.IsType<SayAction>(Assert.Single(result.Actions));
        Assert.Equal("Das Fenster zeigt einen Editor.", say.Text);

        using var document = JsonDocument.Parse(handler.RequestBodies[0]);
        var userText = document.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString();
        Assert.Contains("say-Aktion", userText);
        Assert.Contains("Führe keine Klicks aus", userText);
        Assert.Equal(0, document.RootElement.GetProperty("generationConfig").GetProperty("thinkingConfig").GetProperty("thinkingBudget").GetInt32());
    }

    [Fact]
    public async Task FastBrainProvider_EvaluateInterruption_ParsesCorrectAndContinueWithActions()
    {
        var response = """
            {"action":"correct_and_continue","actions":[{"hotkey":{"keys":"Ctrl+Z"}}],"updated_goal":"Rückgängig machen und speichern","message":"Korrigiere."}
            """;
        var handler = new RecordingHandler();
        handler.EnqueueJson(HttpStatusCode.OK, GenerateContentResponse(response));
        using var client = CreateClient(handler, out var http);
        using var httpLifetime = http;
        var provider = new GeminiFastBrainProvider(client);
        var frame = FakeScreenCaptureService.CreateFrame();

        var result = await provider.EvaluateInterruptionAsync(new InterruptionRequest(
            "Lösche die Datei",
            "Nein, rückgängig und dann speichern",
            frame,
            [new UiElementInfo(1, "Button", "Speichern", new ScreenRect(10, 20, 80, 30))],
            [new SlowBrainStep(1, "Klick Löschen", false, "Klick hatte keine sichtbare Wirkung.")],
            "Editor",
            "Kontext"));

        Assert.Equal(InterruptionOutcome.CorrectAndContinue, result.Outcome);
        Assert.Equal(new HotkeyAction("Ctrl+Z"), Assert.Single(result.Actions));
        Assert.Equal("Rückgängig machen und speichern", result.UpdatedGoal);
        Assert.Equal("Korrigiere.", result.Message);
        Assert.Equal("https://example.test/v1beta/models/gemini-3.5-flash-lite:generateContent", handler.RequestUris[0]);

        using var document = JsonDocument.Parse(handler.RequestBodies[0]);
        var root = document.RootElement;
        var config = root.GetProperty("generationConfig");
        Assert.Equal(0, config.GetProperty("thinkingConfig").GetProperty("thinkingBudget").GetInt32());
        var schema = config.GetProperty("responseJsonSchema");
        var actionProperty = schema.GetProperty("properties").GetProperty("action");
        var options = actionProperty.GetProperty("enum").EnumerateArray().Select(element => element.GetString()).ToArray();
        Assert.Equal(new[] { "abort", "correct_and_continue", "replace_task" }, options);
        Assert.Equal(2, schema.GetProperty("properties").GetProperty("actions").GetProperty("maxItems").GetInt32());

        var parts = root.GetProperty("contents")[0].GetProperty("parts");
        var prompt = parts[0].GetProperty("text").GetString();
        Assert.Contains("Laufendes Ziel: Lösche die Datei", prompt);
        Assert.Contains("Neue Eingabe des Nutzers: Nein, rückgängig und dann speichern", prompt);
        Assert.Contains("Schritt 1: Klick Löschen → Fehler: Klick hatte keine sichtbare Wirkung.", prompt);
        Assert.Contains("#1 [Button] \"Speichern\"", prompt);
        Assert.Equal(Convert.ToBase64String(frame.JpegBytes), parts[1].GetProperty("inlineData").GetProperty("data").GetString());
    }

    [Theory]
    [InlineData("""{"action":"abort"}""", InterruptionOutcome.Abort)]
    [InlineData("""{"action":"replace_task","message":"Neuer Auftrag"}""", InterruptionOutcome.ReplaceTask)]
    public void FastBrainParseInterruption_ParsesAbortAndReplace(string json, InterruptionOutcome expected)
    {
        var result = GeminiFastBrainProvider.ParseInterruption(json);

        Assert.Equal(expected, result.Outcome);
        Assert.Empty(result.Actions);
    }

    [Fact]
    public void FastBrainParseInterruption_UnknownAction_ThrowsGeminiResponseException()
    {
        Assert.Throws<GeminiResponseException>(() => GeminiFastBrainProvider.ParseInterruption("""{"action":"pause"}"""));
    }

    // ---- Stage 3: slow brain ---------------------------------------------------------------

    [Fact]
    public async Task SlowBrainProvider_SendsReasoningRequestWithHistoryAndFreshUiaAndParsesTurn()
    {
        var turnJson = """{"status":"Klicke auf Speichern","actions":[{"click_id":{"id":1,"label":"Speichern"}}],"done":false}""";
        var handler = new RecordingHandler();
        handler.EnqueueJson(HttpStatusCode.OK, GenerateContentResponse(turnJson));
        using var client = CreateClient(handler, out var http);
        using var httpLifetime = http;
        var provider = new GeminiSlowBrainProvider(client);
        var frame = FakeScreenCaptureService.CreateFrame();
        var history = new[]
        {
            new SlowBrainStep(1, "Klick Öffnen", true),
            new SlowBrainStep(2, "Klick Speichern", false, "Klick hatte keine sichtbare Wirkung.")
        };

        var turn = await provider.PlanNextAsync(new SlowBrainRequest(
            "Speichere die Datei",
            frame,
            [new UiElementInfo(1, "Button", "Speichern", new ScreenRect(10, 20, 80, 30))],
            history,
            "Editor",
            "Nutzerkorrektur beachten"));

        Assert.Equal("Klicke auf Speichern", turn.Status);
        Assert.False(turn.Done);
        Assert.Equal(new ClickIdAction(1, "Speichern"), Assert.Single(turn.Actions));
        Assert.Equal("https://example.test/v1beta/models/gemini-4-hydrogen:generateContent", handler.RequestUris[0]);

        using var document = JsonDocument.Parse(handler.RequestBodies[0]);
        var root = document.RootElement;
        var config = root.GetProperty("generationConfig");
        Assert.Equal(-1, config.GetProperty("thinkingConfig").GetProperty("thinkingBudget").GetInt32());
        var schema = config.GetProperty("responseJsonSchema");
        var properties = schema.GetProperty("properties");
        Assert.Equal(3, properties.GetProperty("actions").GetProperty("maxItems").GetInt32());
        Assert.True(properties.GetProperty("actions").GetProperty("items").GetProperty("properties").TryGetProperty("volume", out _));
        var required = schema.GetProperty("required").EnumerateArray().Select(element => element.GetString()).ToArray();
        Assert.Contains("actions", required);
        Assert.Contains("done", required);

        var parts = root.GetProperty("contents")[0].GetProperty("parts");
        var prompt = parts[0].GetProperty("text").GetString();
        Assert.Contains("Ziel: Speichere die Datei", prompt);
        Assert.Contains("Schritt 1: Klick Öffnen → OK", prompt);
        Assert.Contains("Schritt 2: Klick Speichern → Fehler: Klick hatte keine sichtbare Wirkung.", prompt);
        Assert.Contains("Kontext: Nutzerkorrektur beachten", prompt);
        Assert.Contains("#1 [Button] \"Speichern\"", prompt);
        Assert.Equal(Convert.ToBase64String(frame.JpegBytes), parts[1].GetProperty("inlineData").GetProperty("data").GetString());
    }

    [Fact]
    public void SlowBrainParseTurn_TruncatesStatusToFourWordsAndAcceptsDoneWithoutActions()
    {
        var turn = GeminiSlowBrainProvider.ParseTurn(
            """{"status":"Das ist ein viel zu langer Status","actions":[],"done":true,"summary":"Fertig."}""");

        Assert.True(turn.Done);
        Assert.Equal("Das ist ein viel", turn.Status);
        Assert.Empty(turn.Actions);
        Assert.Equal("Fertig.", turn.Summary);

        var withDoneAction = GeminiSlowBrainProvider.ParseTurn(
            """{"actions":[{"done":{"summary":"Gespeichert."}}],"done":false}""");

        Assert.True(withDoneAction.Done);
        Assert.Equal("Gespeichert.", withDoneAction.Summary);
        Assert.Equal(new DoneAction("Gespeichert."), Assert.Single(withDoneAction.Actions));
    }

    [Fact]
    public void SlowBrainParseTurn_NoActionsAndNotDone_ThrowsGeminiResponseException()
    {
        Assert.Throws<GeminiResponseException>(() =>
            GeminiSlowBrainProvider.ParseTurn("""{"actions":[],"done":false}"""));
        Assert.Throws<GeminiResponseException>(() =>
            GeminiSlowBrainProvider.ParseTurn("""{"actions":[]}"""));
    }
}
