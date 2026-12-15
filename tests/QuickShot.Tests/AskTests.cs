using System.Drawing;
using System.Net;
using System.Text;
using System.Text.Json;
using QuickShot.Core;
using QuickShot.Services;

namespace QuickShot.Tests;

public class AskTests
{
    // ---------------------------------------------------------------------------------------------
    // Settings and the encrypted key vault
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Settings_AskUseExa_DefaultsFalse_AndRoundTrips()
    {
        using var dir = new TestDir();
        var path = dir.File("settings.json");
        var first = new JsonSettingsService(path);
        Assert.False(first.Current.AskUseExa);

        first.Current.AskUseExa = true;
        first.Save();

        Assert.True(new JsonSettingsService(path).Current.AskUseExa);
    }

    [Fact]
    public void SecretStore_RoundTripsExaKey_AndKeepsItWhenProviderKeysChange()
    {
        using var dir = new TestDir();
        var path = dir.File("keys.dat");
        var store = new TranslationSecretStore(path);
        store.SaveApiKeys(new Dictionary<TranslationProviderKind, string>
        {
            [TranslationProviderKind.OpenAI] = "sk-openai-test",
        });
        store.SaveExaApiKey("  exa-test-secret-123  ");

        Assert.Equal("exa-test-secret-123", store.GetExaApiKey());
        string raw = File.ReadAllText(path);
        Assert.DoesNotContain("exa-test-secret-123", raw);
        Assert.DoesNotContain("sk-openai-test", raw);

        var reloaded = new TranslationSecretStore(path);
        Assert.Equal("exa-test-secret-123", reloaded.GetExaApiKey());

        // Saving provider keys must not overwrite the Exa key, and saving the Exa key must not
        // drop the provider keys.
        reloaded.SaveApiKeys(new Dictionary<TranslationProviderKind, string>
        {
            [TranslationProviderKind.OpenRouter] = "sk-openrouter-test",
        });
        Assert.Equal("exa-test-secret-123", new TranslationSecretStore(path).GetExaApiKey());
        Assert.Equal("sk-openrouter-test", new TranslationSecretStore(path).GetApiKey(TranslationProviderKind.OpenRouter));

        reloaded.SaveExaApiKey("   ");
        var cleared = new TranslationSecretStore(path);
        Assert.Equal(string.Empty, cleared.GetExaApiKey());
        Assert.Equal("sk-openrouter-test", cleared.GetApiKey(TranslationProviderKind.OpenRouter));
    }

    // ---------------------------------------------------------------------------------------------
    // Research plan parsing
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void ParseAskPlan_CodeFencedSearchPlan_NormalizesAndDeduplicatesQueries()
    {
        var plan = TranslationService.ParseAskPlan(
            """
            ```json
            {"needs_search": true, "queries": ["  Mazu   statue origin ", "mazu statue origin", "Mazu temple Taiwan"], "answer": ""}
            ```
            """);

        Assert.True(plan.NeedsSearch);
        Assert.Equal(new[] { "Mazu statue origin", "Mazu temple Taiwan" }, plan.Queries);
        Assert.Equal(string.Empty, plan.DirectAnswer);
    }

    [Fact]
    public void ParseAskPlan_DirectAnswer_DoesNotSearch()
    {
        var plan = TranslationService.ParseAskPlan(
            """{"needsSearch":false,"queries":[],"answer":"It is a red apple on a table."}""");

        Assert.False(plan.NeedsSearch);
        Assert.Empty(plan.Queries);
        Assert.Equal("It is a red apple on a table.", plan.DirectAnswer);
    }

    [Fact]
    public void ParseAskPlan_QueriesWithoutFlag_ImpliesSearch()
    {
        var plan = TranslationService.ParseAskPlan(
            """{"queries":["who painted this mural"],"answer":""}""");

        Assert.True(plan.NeedsSearch);
        Assert.Equal(new[] { "who painted this mural" }, plan.Queries);
    }

    [Fact]
    public void ParseAskPlan_PlainReply_IsTreatedAsTheAnswer()
    {
        var plan = TranslationService.ParseAskPlan("  The sign is a stop sign.  ");

        Assert.False(plan.NeedsSearch);
        Assert.Empty(plan.Queries);
        Assert.Equal("The sign is a stop sign.", plan.DirectAnswer);
    }

    // ---------------------------------------------------------------------------------------------
    // Exa request and response handling
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void ExaPayload_AsksForRankedResultsWithExcerpts()
    {
        string json = ExaSearchClient.BuildSearchPayload("  who is the statue  ");
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal("who is the statue", root.GetProperty("query").GetString());
        Assert.Equal("auto", root.GetProperty("type").GetString());
        Assert.Equal(ExaSearchClient.MaxResults, root.GetProperty("numResults").GetInt32());
        Assert.Equal(ExaSearchClient.MaxCharactersPerResult,
            root.GetProperty("contents").GetProperty("text").GetProperty("maxCharacters").GetInt32());
    }

    [Fact]
    public void ExaParseResults_MapsNumberedSources_AndSkipsNonWebUrls()
    {
        const string body = """
            {
              "results": [
                {"title":"Mazu - Wikipedia","url":"https://en.wikipedia.org/wiki/Mazu","publishedDate":"2026-01-02","text":"  Mazu is a Chinese sea goddess.  "},
                {"title":"","url":"https://example.org/story","highlights":["First highlight.","Second highlight."]},
                {"title":"Bad script","url":"javascript:alert(1)","text":"skip me"},
                {"title":"Bad scheme","url":"ftp://example.com/file","text":"skip me too"},
                {"url":"https://example.net/no-title","text":"No title here."}
              ]
            }
            """;

        var sources = ExaSearchClient.ParseResults(body);

        Assert.Equal(3, sources.Count);
        Assert.Equal(new[] { 1, 2, 3 }, sources.Select(s => s.Index));
        Assert.Equal("Mazu - Wikipedia", sources[0].Title);
        Assert.Equal("https://en.wikipedia.org/wiki/Mazu", sources[0].Url);
        Assert.Equal("Mazu is a Chinese sea goddess.", sources[0].Snippet);
        Assert.Equal("2026-01-02", sources[0].PublishedDate);
        Assert.Equal("First highlight. … Second highlight.", sources[1].Snippet);
        Assert.Equal("example.net", sources[2].Title);
        Assert.Null(sources[2].PublishedDate);
    }

    [Fact]
    public async Task ExaClient_SendsApiKeyHeader_AndDescribesHttpErrors()
    {
        using var dir = new TestDir();
        var handler = new RoutingHandler((_, _, _) =>
            Json("""{"error":{"message":"Invalid API key"}}""", HttpStatusCode.Unauthorized));
        using var http = new HttpClient(handler);
        var client = new ExaSearchClient(http, "https://exa.test/search");

        var result = await client.SearchAsync("exa-key-test", "who is this statue");

        Assert.False(result.Success);
        Assert.Contains("HTTP 401", result.Error);
        Assert.Contains("API key was rejected", result.Error);
        Assert.Contains("Invalid API key", result.Error);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://exa.test/search", request.Uri);
        Assert.Equal("exa-key-test", request.ExaKey);
        Assert.Contains("who is this statue", request.Body);
    }

    // ---------------------------------------------------------------------------------------------
    // AskAsync orchestration
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task AskAsync_WithoutExa_AnswersFromImageAndQuestion()
    {
        using var dir = new TestDir();
        var settings = SettingsFor(dir);
        var handler = new RoutingHandler((_, _, _) => Json(OpenAiContent("The sign on the door says OPEN.")));
        using var http = new HttpClient(handler);
        var service = new TranslationService(settings, new TranslationSecretStore(dir.File("keys.dat")), http,
            "https://exa.test/search");
        using var image = new Bitmap(32, 32);

        var result = await service.AskAsync(image, "What does the sign say?");

        Assert.True(result.Success, result.Error);
        Assert.Equal("The sign on the door says OPEN.", result.Answer);
        Assert.False(result.WebSearchUsed);
        Assert.True(result.Sources is null or { Count: 0 });
        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://ai.test/v1/chat/completions", request.Uri);
        Assert.Equal("Bearer sk-ai-test", request.Authorization);
        Assert.Contains("image_url", request.Body);
        Assert.Contains("data:image/png;base64,", request.Body);
        Assert.Contains("image assistant", request.Body);
        Assert.Contains("What does the sign say?", request.Body);
        Assert.DoesNotContain("Exa web search results", request.Body);
    }

    [Fact]
    public async Task AskAsync_EmptyQuestion_IsRejectedWithoutNetwork()
    {
        using var dir = new TestDir();
        var settings = SettingsFor(dir, exaKey: "exa-test-key");
        var handler = new RoutingHandler((_, _, _) => throw new InvalidOperationException("Network must not be called"));
        using var http = new HttpClient(handler);
        var service = new TranslationService(settings, new TranslationSecretStore(dir.File("keys.dat")), http,
            "https://exa.test/search");
        using var image = new Bitmap(32, 32);

        var result = await service.AskAsync(image, "   ", useWebSearch: true);

        Assert.False(result.Success);
        Assert.Contains("question", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task AskAsync_WithExa_MissingKey_FailsWithoutCallingTheNetwork()
    {
        using var dir = new TestDir();
        var settings = SettingsFor(dir);
        var handler = new RoutingHandler((_, _, _) => throw new InvalidOperationException("Network must not be called"));
        using var http = new HttpClient(handler);
        var service = new TranslationService(settings, new TranslationSecretStore(dir.File("keys.dat")), http,
            "https://exa.test/search");
        using var image = new Bitmap(32, 32);

        Assert.False(service.HasExaKey);
        var result = await service.AskAsync(image, "Who is this?", useWebSearch: true);

        Assert.False(result.Success);
        Assert.Contains("Exa", result.Error);
        Assert.Contains("API key", result.Error);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task AskAsync_WithExa_WhenSearchIsNeeded_SearchesThenReturnsGroundedAnswerWithSources()
    {
        using var dir = new TestDir();
        var settings = SettingsFor(dir, exaKey: "exa-key-test");
        var handler = new RoutingHandler((request, body, _) =>
        {
            if (request.RequestUri!.Host == "exa.test")
            {
                if (body.Contains("Mazu statue origin"))
                    return Json("""
                        {"results":[
                          {"title":"Mazu - Wikipedia","url":"https://en.wikipedia.org/wiki/Mazu","publishedDate":"2026-01-02","text":"Mazu is a Chinese sea goddess."},
                          {"title":"Shared source","url":"https://shared.test/a","text":"Shared source text."}
                        ]}
                        """);
                return Json("""
                    {"results":[
                      {"title":"Shared source","url":"https://shared.test/a","text":"Shared source text."},
                      {"title":"Mazu temple guide","url":"https://temple.test/mazu","text":"The temple honours Mazu."}
                    ]}
                    """);
            }
            if (body.Contains("research planner"))
                return Json(OpenAiContent("""
                    {"needs_search":true,"queries":["Mazu statue origin","Mazu temple Taiwan"],"answer":""}
                    """));
            return Json(OpenAiContent("The statue is Mazu, a Chinese sea goddess [1]. The temple honours her [2]."));
        });
        using var http = new HttpClient(handler);
        var service = new TranslationService(settings, new TranslationSecretStore(dir.File("keys.dat")), http,
            "https://exa.test/search");
        using var image = new Bitmap(32, 32);
        var progress = new SyncProgress();

        var result = await service.AskAsync(image, "Who is this statue?", useWebSearch: true, progress: progress);

        Assert.True(result.Success, result.Error);
        Assert.True(result.WebSearchUsed);
        Assert.Contains("[1]", result.Answer);
        Assert.Contains("[2]", result.Answer);
        Assert.NotNull(result.Sources);
        Assert.Equal(3, result.Sources!.Count);
        Assert.Equal(new[] { 1, 2, 3 }, result.Sources.Select(s => s.Index));
        Assert.Equal(new[] { "https://en.wikipedia.org/wiki/Mazu", "https://shared.test/a", "https://temple.test/mazu" },
            result.Sources.Select(s => s.Url));
        Assert.Equal(new[] { "Mazu - Wikipedia", "Shared source", "Mazu temple guide" },
            result.Sources.Select(s => s.Title));

        Assert.Equal(4, handler.Requests.Count);
        var planRequest = handler.Requests[0];
        Assert.Equal("https://ai.test/v1/chat/completions", planRequest.Uri);
        Assert.Equal("Bearer sk-ai-test", planRequest.Authorization);
        Assert.Contains("research planner", planRequest.Body);
        Assert.Contains("needs_search", planRequest.Body);
        Assert.Contains("Who is this statue?", planRequest.Body);

        var searches = handler.Requests.Where(r => r.Uri == "https://exa.test/search").ToList();
        Assert.Equal(2, searches.Count);
        Assert.All(searches, s => Assert.Equal("exa-key-test", s.ExaKey));
        Assert.Contains("Mazu statue origin", searches[0].Body);
        Assert.Contains("Mazu temple Taiwan", searches[1].Body);

        var groundedRequest = handler.Requests[3];
        Assert.Equal("Bearer sk-ai-test", groundedRequest.Authorization);
        Assert.Contains("Exa web search results", groundedRequest.Body);
        Assert.Contains("Who is this statue?", groundedRequest.Body);
        Assert.Contains("Mazu - Wikipedia", groundedRequest.Body);
        Assert.Contains("https://en.wikipedia.org/wiki/Mazu", groundedRequest.Body);
        Assert.Contains("2026-01-02", groundedRequest.Body);
        Assert.Contains("image_url", groundedRequest.Body);
        Assert.Contains("square brackets", groundedRequest.Body);

        Assert.Contains(progress.Messages, m => m.Contains("Exa"));
        Assert.Contains(progress.Messages, m => m.Contains("grounded answer"));
    }

    [Fact]
    public async Task AskAsync_WithExa_WhenNoSearchIsNeeded_SkipsExaEntirely()
    {
        using var dir = new TestDir();
        var settings = SettingsFor(dir, exaKey: "exa-key-test");
        var handler = new RoutingHandler((request, _, _) =>
        {
            if (request.RequestUri!.Host == "exa.test")
                throw new InvalidOperationException("Exa must not be called when the planner returns an answer.");
            return Json(OpenAiContent(
                """{"needs_search":false,"queries":[],"answer":"It is a red apple on a wooden table."}"""));
        });
        using var http = new HttpClient(handler);
        var service = new TranslationService(settings, new TranslationSecretStore(dir.File("keys.dat")), http,
            "https://exa.test/search");
        using var image = new Bitmap(32, 32);

        var result = await service.AskAsync(image, "What is on the table?", useWebSearch: true);

        Assert.True(result.Success, result.Error);
        Assert.Equal("It is a red apple on a wooden table.", result.Answer);
        Assert.False(result.WebSearchUsed);
        Assert.True(result.Sources is null or { Count: 0 });
        var request = Assert.Single(handler.Requests);
        Assert.Contains("research planner", request.Body);
        Assert.Contains("What is on the table?", request.Body);
    }

    [Fact]
    public async Task AskAsync_WithExa_SearchError_IsReturnedWithoutAFollowUpAiCall()
    {
        using var dir = new TestDir();
        var settings = SettingsFor(dir, exaKey: "exa-bad-key");
        var handler = new RoutingHandler((request, _, _) =>
        {
            if (request.RequestUri!.Host == "exa.test")
                return Json("""{"error":{"message":"Invalid API key"}}""", HttpStatusCode.Unauthorized);
            return Json(OpenAiContent(
                """{"needs_search":true,"queries":["some lookup"],"answer":""}"""));
        });
        using var http = new HttpClient(handler);
        var service = new TranslationService(settings, new TranslationSecretStore(dir.File("keys.dat")), http,
            "https://exa.test/search");
        using var image = new Bitmap(32, 32);

        var result = await service.AskAsync(image, "Who is this?", useWebSearch: true);

        Assert.False(result.Success);
        Assert.Contains("Exa returned HTTP 401", result.Error);
        Assert.Contains("API key was rejected", result.Error);
        Assert.Equal(2, handler.Requests.Count); // plan + failed search; no grounded answer request
    }

    [Fact]
    public async Task AskAsync_WithExa_NoSearchResults_FallsBackToAnsweringFromTheImage()
    {
        using var dir = new TestDir();
        var settings = SettingsFor(dir, exaKey: "exa-key-test");
        var handler = new RoutingHandler((request, body, _) =>
        {
            if (request.RequestUri!.Host == "exa.test") return Json("""{"results":[]}""");
            if (body.Contains("research planner"))
                return Json(OpenAiContent(
                    """{"needs_search":true,"queries":["some unlikely lookup"],"answer":""}"""));
            return Json(OpenAiContent("From the screenshot alone, it looks like a red apple."));
        });
        using var http = new HttpClient(handler);
        var service = new TranslationService(settings, new TranslationSecretStore(dir.File("keys.dat")), http,
            "https://exa.test/search");
        using var image = new Bitmap(32, 32);

        var result = await service.AskAsync(image, "What is this?", useWebSearch: true);

        Assert.True(result.Success, result.Error);
        Assert.True(result.WebSearchUsed);
        Assert.Empty(result.Sources!);
        Assert.Equal("From the screenshot alone, it looks like a red apple.", result.Answer);
        Assert.Equal(3, handler.Requests.Count); // plan + empty search + image-only answer
        Assert.DoesNotContain("Exa web search results", handler.Requests[2].Body);
        Assert.Contains("What is this?", handler.Requests[2].Body);
    }

    [Fact]
    public async Task AskAsync_WithExa_GeminiPlanUsesJsonMode_ButGroundedAnswerUsesPlainTextMode()
    {
        using var dir = new TestDir();
        var settings = SettingsFor(dir, exaKey: "exa-key-test", provider: TranslationProviderKind.GoogleGemini,
            baseUrl: "https://ai.test/v1beta", model: "gemini-test", aiKey: "sk-gemini-test");
        var handler = new RoutingHandler((request, body, _) =>
        {
            if (request.RequestUri!.Host == "exa.test")
                return Json("""{"results":[{"title":"Source one","url":"https://source.test/one","text":"Useful fact."}]}""");
            if (body.Contains("research planner"))
                return Json(JsonSerializer.Serialize(new
                {
                    candidates = new[]
                    {
                        new
                        {
                            content = new
                            {
                                parts = new object[]
                                {
                                    new { thought = true, text = "thinking" },
                                    new { text = """{"needs_search":true,"queries":["useful lookup"],"answer":""}""" },
                                },
                            },
                        },
                    },
                }));
            return Json("""
                {"candidates":[{"content":{"parts":[{"text":"Grounded answer from Gemini and Exa [1]."}]}}]}
                """);
        });
        using var http = new HttpClient(handler);
        var service = new TranslationService(settings, new TranslationSecretStore(dir.File("keys.dat")), http,
            "https://exa.test/search");
        using var image = new Bitmap(32, 32);

        var result = await service.AskAsync(image, "What is this?", useWebSearch: true);

        Assert.True(result.Success, result.Error);
        Assert.Equal("Grounded answer from Gemini and Exa [1].", result.Answer);
        Assert.Single(result.Sources!);
        Assert.Equal(3, handler.Requests.Count); // plan + Exa + grounded answer
        Assert.Equal("sk-gemini-test", handler.Requests[0].GeminiKey);
        Assert.Contains("\"responseMimeType\":\"application/json\"", handler.Requests[0].Body);
        Assert.Contains("research planner", handler.Requests[0].Body);
        Assert.DoesNotContain("responseMimeType", handler.Requests[2].Body);
        Assert.Contains("Exa web search results", handler.Requests[2].Body);
        Assert.Contains("Source one", handler.Requests[2].Body);
    }

    // ---------------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------------

    private static JsonSettingsService SettingsFor(TestDir dir, string exaKey = "",
        TranslationProviderKind provider = TranslationProviderKind.OpenRouter, string baseUrl = "https://ai.test/v1",
        string model = "vision-test", string aiKey = "sk-ai-test")
    {
        var settings = new JsonSettingsService(dir.File("settings.json"));
        settings.Current.TranslationProvider = provider;
        settings.Current.TranslationProfiles[provider] =
            new TranslationProviderProfile { BaseUrl = baseUrl, Model = model };
        var store = new TranslationSecretStore(dir.File("keys.dat"));
        store.SaveApiKeys(new Dictionary<TranslationProviderKind, string>
        {
            [provider] = aiKey,
        });
        if (exaKey.Length > 0) store.SaveExaApiKey(exaKey);
        return settings;
    }

    private static string OpenAiContent(string content) => JsonSerializer.Serialize(new
    {
        choices = new[] { new { message = new { content } } },
    });

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed record RecordedRequest(string Uri, string Body, string? ExaKey, string? Authorization, string? GeminiKey);

    private sealed class RoutingHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, string, int, HttpResponseMessage> _respond;
        private int _calls;

        public RoutingHandler(Func<HttpRequestMessage, string, int, HttpResponseMessage> respond) => _respond = respond;

        public List<RecordedRequest> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            string? exaKey = request.Headers.TryGetValues("x-api-key", out var keys) ? keys.FirstOrDefault() : null;
            string? geminiKey = request.Headers.TryGetValues("x-goog-api-key", out var geminiKeys)
                ? geminiKeys.FirstOrDefault()
                : null;
            Requests.Add(new RecordedRequest(request.RequestUri!.ToString(), body, exaKey,
                request.Headers.Authorization?.ToString(), geminiKey));
            return _respond(request, body, _calls++);
        }
    }

    private sealed class SyncProgress : IProgress<string>
    {
        public List<string> Messages { get; } = new();
        public void Report(string value)
        {
            lock (Messages) Messages.Add(value);
        }
    }
}
