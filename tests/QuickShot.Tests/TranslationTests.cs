using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Text;
using QuickShot.Core;
using QuickShot.Services;

namespace QuickShot.Tests;

public class TranslationTests
{
    // ---------------------------------------------------------------------------------------------
    // Provider catalogue
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Catalog_HasEveryKindOnce_WithUsableDefaults()
    {
        var all = TranslationProviders.All;
        Assert.Equal(Enum.GetValues<TranslationProviderKind>().Length, all.Count);
        Assert.Equal(all.Count, all.Select(p => p.Kind).Distinct().Count());

        foreach (var info in all)
        {
            Assert.False(string.IsNullOrWhiteSpace(info.DisplayName));
            if (info.Kind == TranslationProviderKind.CustomOpenAICompatible) continue;
            Assert.True(Uri.TryCreate(info.DefaultBaseUrl, UriKind.Absolute, out _), $"{info.Kind} base URL");
            Assert.False(string.IsNullOrWhiteSpace(info.DefaultModel), $"{info.Kind} model");
            if (info.RequiresApiKey) Assert.False(string.IsNullOrWhiteSpace(info.KeyUrl), $"{info.Kind} key URL");
        }

        Assert.Equal(TranslationProviderKind.OpenAI, TranslationProviders.Get(TranslationProviderKind.OpenAI).Kind);
    }

    // ---------------------------------------------------------------------------------------------
    // Settings persistence
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Settings_RoundTripTranslationProfiles_AndFillDefaults()
    {
        using var dir = new TestDir();
        var path = dir.File("settings.json");
        var service = new JsonSettingsService(path);
        service.Current.TranslationProvider = TranslationProviderKind.DeepSeek;
        service.Current.TranslationProfiles[TranslationProviderKind.CustomOpenAICompatible] =
            new TranslationProviderProfile { Model = "my-vision-model", BaseUrl = "http://localhost:8000/v1" };
        service.Current.TranslationProfiles.Remove(TranslationProviderKind.OpenAI);
        service.Save();

        var json = File.ReadAllText(path);
        Assert.Contains("\"DeepSeek\"", json);
        Assert.Contains("my-vision-model", json);
        Assert.DoesNotContain("sk-", json);

        var loaded = new JsonSettingsService(path).Current;
        Assert.Equal(TranslationProviderKind.DeepSeek, loaded.TranslationProvider);
        Assert.Equal("my-vision-model", loaded.TranslationProfiles[TranslationProviderKind.CustomOpenAICompatible].Model);
        Assert.Equal("http://localhost:8000/v1", loaded.TranslationProfiles[TranslationProviderKind.CustomOpenAICompatible].BaseUrl);
        Assert.Equal(TranslationProviders.Get(TranslationProviderKind.OpenAI).DefaultModel,
            loaded.TranslationProfiles[TranslationProviderKind.OpenAI].Model);
        Assert.Equal(TranslationProviders.Get(TranslationProviderKind.OpenRouter).DefaultBaseUrl,
            loaded.TranslationProfiles[TranslationProviderKind.OpenRouter].BaseUrl);
    }

    [Fact]
    public void Normalize_RepairsTranslationProfiles()
    {
        var s = new AppSettings
        {
            TranslationProvider = (TranslationProviderKind)999,
            TranslationProfiles = null!,
        };
        JsonSettingsService.Normalize(s);
        Assert.Equal(TranslationProviderKind.OpenRouter, s.TranslationProvider);
        Assert.Equal(TranslationProviders.All.Count, s.TranslationProfiles.Count);
        foreach (var info in TranslationProviders.All)
        {
            Assert.Equal(info.DefaultModel, s.TranslationProfiles[info.Kind].Model);
            Assert.Equal(info.DefaultBaseUrl, s.TranslationProfiles[info.Kind].BaseUrl);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Secure key vault
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void SecretStore_RoundTrips_AndEncryptsKeysOnDisk()
    {
        using var dir = new TestDir();
        var path = dir.File("translation-secrets.dat");
        var store = new TranslationSecretStore(path);
        store.SaveApiKeys(new Dictionary<TranslationProviderKind, string>
        {
            [TranslationProviderKind.OpenRouter] = "sk-or-test-secret-123",
            [TranslationProviderKind.Ollama] = "   ",
        });

        Assert.Equal("sk-or-test-secret-123", store.GetApiKey(TranslationProviderKind.OpenRouter));
        Assert.Equal(string.Empty, store.GetApiKey(TranslationProviderKind.Ollama));
        string raw = File.ReadAllText(path);
        Assert.DoesNotContain("sk-or-test-secret-123", raw);

        var reloaded = new TranslationSecretStore(path);
        Assert.Equal("sk-or-test-secret-123", reloaded.GetApiKey(TranslationProviderKind.OpenRouter));

        reloaded.SaveApiKeys(new Dictionary<TranslationProviderKind, string>
        {
            [TranslationProviderKind.OpenRouter] = "",
        });
        Assert.Equal(string.Empty, new TranslationSecretStore(path).GetApiKey(TranslationProviderKind.OpenRouter));
    }

    // ---------------------------------------------------------------------------------------------
    // Model response parsing
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void ParsePayload_ValidCodeFencedJson()
    {
        var (language, original, translated) = TranslationService.ParseTranslationPayload(
            """
            ```json
            {"detected_language":"Spanish","original_text":"Hola\nmundo","translated_text":"Hello\nworld"}
            ```
            """);
        Assert.Equal("Spanish", language);
        Assert.Equal("Hola\nmundo", original);
        Assert.Equal("Hello\nworld", translated);
    }

    [Fact]
    public void ParsePayload_LeadingProseAndArrayValues()
    {
        var (language, original, translated) = TranslationService.ParseTranslationPayload(
            """
            Here is the result:
            {"language":"Japanese","originalText":["こんにちは","世界"],"translation":["Hello","world"]}
            """);
        Assert.Equal("Japanese", language);
        Assert.Equal("こんにちは\n世界", original);
        Assert.Equal("Hello\nworld", translated);
    }

    [Fact]
    public void ParsePayload_PlainReply_BecomesTranslation()
    {
        var (language, original, translated) = TranslationService.ParseTranslationPayload("Bonjour le monde");
        Assert.Null(language);
        Assert.Equal(string.Empty, original);
        Assert.Equal("Bonjour le monde", translated);
    }

    [Fact]
    public void ParsePayload_EmptyJson_IsNoText()
    {
        var (language, original, translated) = TranslationService.ParseTranslationPayload(
            """{"detectedLanguage":"","originalText":"","translatedText":""}""");
        Assert.Null(language);
        Assert.Equal(string.Empty, original);
        Assert.Equal(string.Empty, translated);
    }

    [Fact]
    public void ParsePayload_MissingTranslation_FallsBackToOriginal()
    {
        var (_, original, translated) = TranslationService.ParseTranslationPayload(
            """{"language":"Spanish","originalText":"Hola","translatedText":""}""");
        Assert.Equal("Hola", original);
        Assert.Equal("Hola", translated);
    }

    [Theory]
    [InlineData("""{"choices":[{"message":{"content":"{\"translatedText\":\"Hello\"}"}}]}""", "{\"translatedText\":\"Hello\"}")]
    [InlineData("""{"choices":[{"message":{"content":[{"type":"text","text":"one"},{"type":"text","text":"two"}]}}]}""", "one\ntwo")]
    public void ExtractOpenAiContent_HandlesStringAndParts(string body, string expected)
    {
        Assert.Equal(expected, TranslationService.ExtractCompletionText(TranslationProtocol.OpenAICompatible, body));
    }

    [Fact]
    public void ExtractAnthropicContent_SkipsThinkingBlocks()
    {
        const string body = """
            {"content":[{"type":"thinking","thinking":"not this"},{"type":"text","text":"{\"translatedText\":\"Hello\"}"}]}
            """;
        Assert.Equal("{\"translatedText\":\"Hello\"}",
            TranslationService.ExtractCompletionText(TranslationProtocol.Anthropic, body));
    }

    [Fact]
    public void ExtractGeminiContent_SkipsThoughtParts()
    {
        const string body = """
            {"candidates":[{"content":{"parts":[{"thought":true,"text":"thinking"},{"text":"{\"translatedText\":\"Hello\"}"}]}}]}
            """;
        Assert.Equal("{\"translatedText\":\"Hello\"}",
            TranslationService.ExtractCompletionText(TranslationProtocol.GoogleGemini, body));
    }

    [Fact]
    public void ExtractErrorMessage_HandlesProviderShapes()
    {
        Assert.Equal("Invalid API key",
            TranslationService.ExtractErrorMessage("""{"error":{"message":"Invalid API key","type":"authentication_error"}}"""));
        Assert.Equal("Blocked by Gemini: SAFETY",
            TranslationService.ExtractErrorMessage("""{"promptFeedback":{"blockReason":"SAFETY"}}"""));
        Assert.Equal("I cannot help with that.",
            TranslationService.ExtractErrorMessage("""{"choices":[{"message":{"content":null,"refusal":"I cannot help with that."}}]}"""));
        Assert.Null(TranslationService.ExtractErrorMessage("<html>bad gateway</html>"));
        Assert.Null(TranslationService.ExtractErrorMessage(""));
    }

    // ---------------------------------------------------------------------------------------------
    // Endpoints, payloads and HTTP protocols
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void BuildEndpoint_ForEachProtocol()
    {
        var openRouter = TranslationProviders.Get(TranslationProviderKind.OpenRouter);
        Assert.Equal("https://openrouter.ai/api/v1/chat/completions",
            TranslationService.BuildEndpoint(openRouter, openRouter.DefaultBaseUrl, "m").ToString());
        Assert.Equal("https://openrouter.ai/api/v1/chat/completions",
            TranslationService.BuildEndpoint(openRouter, "https://openrouter.ai/api/v1/chat/completions", "m").ToString());

        var anthropic = TranslationProviders.Get(TranslationProviderKind.Anthropic);
        Assert.Equal("https://api.anthropic.com/v1/messages",
            TranslationService.BuildEndpoint(anthropic, anthropic.DefaultBaseUrl, "m").ToString());

        var gemini = TranslationProviders.Get(TranslationProviderKind.GoogleGemini);
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/models/gemini-3-flash-preview:generateContent",
            TranslationService.BuildEndpoint(gemini, gemini.DefaultBaseUrl, gemini.DefaultModel).ToString());
        Assert.Equal("https://example.test/v1beta/models/x:generateContent",
            TranslationService.BuildEndpoint(gemini, "https://example.test/v1beta/models", "models/x").ToString());
    }

    [Fact]
    public void BuildPayload_ContainsImageAndPromptsForEachProtocol()
    {
        const string mime = "image/png";
        const string data = "AAAA";
        foreach (var protocol in Enum.GetValues<TranslationProtocol>())
        {
            string json = TranslationService.BuildPayload(protocol, "test-model", mime, data);
            if (protocol != TranslationProtocol.GoogleGemini) Assert.Contains("test-model", json);
            Assert.Contains(mime, json);
            Assert.Contains(data, json);
            Assert.Contains("originalText", json);
            Assert.Contains("translatedText", json);
        }

        Assert.Contains("\"image_url\"", TranslationService.BuildPayload(TranslationProtocol.OpenAICompatible, "m", mime, data));
        Assert.Contains("\"source\"", TranslationService.BuildPayload(TranslationProtocol.Anthropic, "m", mime, data));
        Assert.Contains("\"inlineData\"", TranslationService.BuildPayload(TranslationProtocol.GoogleGemini, "m", mime, data));
    }

    [Fact]
    public async Task OpenRouter_Request_UsesBearerImageAndParsesAnswer()
    {
        using var dir = new TestDir();
        var settings = SettingsFor(dir, TranslationProviderKind.OpenRouter, "https://fake.test/v1", "vision-model",
            ("OpenRouter", "sk-or-test"));
        var handler = new StubHandler((_, _) => Json(
            """{"choices":[{"message":{"content":"{\"detectedLanguage\":\"Spanish\",\"originalText\":\"Hola\",\"translatedText\":\"Hello\"}"}}]}"""));
        using var http = new HttpClient(handler);
        var service = new TranslationService(settings, new TranslationSecretStore(dir.File("keys.dat")), http);
        using var image = new Bitmap(32, 32);

        var result = await service.TranslateAsync(image);

        Assert.True(result.Success, result.Error);
        Assert.Equal("Spanish", result.SourceLanguage);
        Assert.Equal("Hola", result.OriginalText);
        Assert.Equal("Hello", result.TranslatedText);
        Assert.Equal("https://fake.test/v1/chat/completions", handler.LastRequest!.RequestUri!.ToString());
        Assert.Equal("Bearer", handler.LastRequest.Headers.Authorization?.Scheme);
        Assert.Equal("sk-or-test", handler.LastRequest.Headers.Authorization?.Parameter);
        Assert.Equal("QuickShot", handler.LastRequest.Headers.GetValues("X-Title").Single());
        Assert.Contains("\"image_url\"", handler.LastBody);
        Assert.Contains("data:image/png;base64,", handler.LastBody);
        Assert.Contains("vision-model", handler.LastBody);
    }

    [Fact]
    public async Task Anthropic_Request_UsesApiKeyHeaderAndMessagesProtocol()
    {
        using var dir = new TestDir();
        var settings = SettingsFor(dir, TranslationProviderKind.Anthropic, "https://fake.test/v1", "claude-test",
            ("Anthropic", "sk-ant-test"));
        var handler = new StubHandler((_, _) => Json(
            """{"content":[{"type":"thinking","thinking":"hmm"},{"type":"text","text":"{\"detectedLanguage\":\"French\",\"originalText\":\"Bonjour\",\"translatedText\":\"Hello\"}"}]}"""));
        using var http = new HttpClient(handler);
        var service = new TranslationService(settings, new TranslationSecretStore(dir.File("keys.dat")), http);
        using var image = new Bitmap(32, 32);

        var result = await service.TranslateAsync(image);

        Assert.True(result.Success, result.Error);
        Assert.Equal("Hello", result.TranslatedText);
        Assert.Equal("https://fake.test/v1/messages", handler.LastRequest!.RequestUri!.ToString());
        Assert.Equal("sk-ant-test", handler.LastRequest.Headers.GetValues("x-api-key").Single());
        Assert.Equal("2023-06-01", handler.LastRequest.Headers.GetValues("anthropic-version").Single());
        Assert.Null(handler.LastRequest.Headers.Authorization);
        Assert.Contains("\"max_tokens\":4096", handler.LastBody);
        Assert.Contains("\"source\"", handler.LastBody);
    }

    [Fact]
    public async Task Gemini_Request_UsesKeyHeaderAndInlineData()
    {
        using var dir = new TestDir();
        var settings = SettingsFor(dir, TranslationProviderKind.GoogleGemini, "https://fake.test/v1beta", "gemini-test",
            ("GoogleGemini", "sk-gemini-test"));
        var handler = new StubHandler((_, _) => Json(
            """{"candidates":[{"content":{"parts":[{"thought":true,"text":"thinking"},{"text":"{\"detectedLanguage\":\"German\",\"originalText\":\"Hallo\",\"translatedText\":\"Hello\"}"}]}}]}"""));
        using var http = new HttpClient(handler);
        var service = new TranslationService(settings, new TranslationSecretStore(dir.File("keys.dat")), http);
        using var image = new Bitmap(32, 32);

        var result = await service.TranslateAsync(image);

        Assert.True(result.Success, result.Error);
        Assert.Equal("Hello", result.TranslatedText);
        Assert.Equal("https://fake.test/v1beta/models/gemini-test:generateContent", handler.LastRequest!.RequestUri!.ToString());
        Assert.Equal("sk-gemini-test", handler.LastRequest.Headers.GetValues("x-goog-api-key").Single());
        Assert.Null(handler.LastRequest.Headers.Authorization);
        Assert.Contains("\"inlineData\"", handler.LastBody);
        Assert.Contains("\"systemInstruction\"", handler.LastBody);
        Assert.Contains("\"responseMimeType\":\"application/json\"", handler.LastBody);
    }

    [Fact]
    public async Task HttpError_IsReturnedAsFriendlyFailure()
    {
        using var dir = new TestDir();
        var settings = SettingsFor(dir, TranslationProviderKind.OpenAI, "https://fake.test/v1", "gpt-test",
            ("OpenAI", "sk-bad"));
        var handler = new StubHandler((_, _) => Json("""{"error":{"message":"Invalid API key"}}""", HttpStatusCode.Unauthorized));
        using var http = new HttpClient(handler);
        var service = new TranslationService(settings, new TranslationSecretStore(dir.File("keys.dat")), http);
        using var image = new Bitmap(32, 32);

        var result = await service.TranslateAsync(image);

        Assert.False(result.Success);
        Assert.Contains("HTTP 401", result.Error);
        Assert.Contains("API key was rejected", result.Error);
        Assert.Contains("Invalid API key", result.Error);
    }

    [Fact]
    public async Task MissingApiKey_IsRejectedWithoutCallingTheNetwork()
    {
        using var dir = new TestDir();
        var settings = SettingsFor(dir, TranslationProviderKind.OpenAI, "https://fake.test/v1", "gpt-test");
        var handler = new StubHandler((_, _) => throw new InvalidOperationException("Network must not be called"));
        using var http = new HttpClient(handler);
        var service = new TranslationService(settings, new TranslationSecretStore(dir.File("keys.dat")), http);

        Assert.False(service.IsConfigured);
        Assert.False((await service.TestAsync(TranslationProviderKind.OpenAI, "https://fake.test/v1", "gpt-test", string.Empty)).Success);
        Assert.Null(handler.LastRequest);
    }

    [Fact]
    public async Task TestAsync_UsesUnsavedValuesAndGeneratedImage()
    {
        using var dir = new TestDir();
        var settings = new JsonSettingsService(dir.File("settings.json"));
        var handler = new StubHandler((_, _) => Json(
            """{"choices":[{"message":{"content":"{\"detectedLanguage\":\"Spanish\",\"originalText\":\"Hola mundo\",\"translatedText\":\"Hello world\"}"}}]}"""));
        using var http = new HttpClient(handler);
        var service = new TranslationService(settings, new TranslationSecretStore(dir.File("keys.dat")), http);

        var result = await service.TestAsync(TranslationProviderKind.OpenAI, "https://fake.test/v1", "direct-model", "sk-direct");

        Assert.True(result.Success, result.Error);
        Assert.Equal("Hello world", result.TranslatedText);
        Assert.Equal("https://fake.test/v1/chat/completions", handler.LastRequest!.RequestUri!.ToString());
        Assert.Equal("sk-direct", handler.LastRequest.Headers.Authorization?.Parameter);
        Assert.Contains("direct-model", handler.LastBody);
        Assert.Contains("data:image/png;base64,", handler.LastBody);
    }

    [Fact]
    public async Task Explain_ReturnsPlainTextAndUsesExplainPrompt()
    {
        using var dir = new TestDir();
        var settings = SettingsFor(dir, TranslationProviderKind.OpenRouter, "https://fake.test/v1", "vision-model",
            ("OpenRouter", "sk-or-explain"));
        var handler = new StubHandler((_, _) => Json(
            """{"choices":[{"message":{"content":"This screenshot shows a movie poster.\n\nThe title is in Chinese and means The Great Queen of China."}}]}"""));
        using var http = new HttpClient(handler);
        var service = new TranslationService(settings, new TranslationSecretStore(dir.File("keys.dat")), http);
        using var image = new Bitmap(32, 32);

        var result = await service.ExplainAsync(image);

        Assert.True(result.Success, result.Error);
        Assert.StartsWith("This screenshot shows a movie poster.", result.Explanation);
        Assert.Contains("image explainer", handler.LastBody);
        Assert.Contains("what the image is about", handler.LastBody);
        Assert.Contains("Explain this screenshot", handler.LastBody);
        Assert.DoesNotContain("translatedText", handler.LastBody);
        Assert.Equal("sk-or-explain", handler.LastRequest!.Headers.Authorization?.Parameter);
    }

    [Fact]
    public async Task Explain_Gemini_LeavesPlainTextMode()
    {
        using var dir = new TestDir();
        var settings = SettingsFor(dir, TranslationProviderKind.GoogleGemini, "https://fake.test/v1beta", "gemini-test",
            ("GoogleGemini", "sk-gemini-explain"));
        var handler = new StubHandler((_, _) => Json(
            """{"candidates":[{"content":{"parts":[{"thought":true,"text":"thinking"},{"text":"A screenshot of a terminal window."}]}}]}"""));
        using var http = new HttpClient(handler);
        var service = new TranslationService(settings, new TranslationSecretStore(dir.File("keys.dat")), http);
        using var image = new Bitmap(32, 32);

        var result = await service.ExplainAsync(image);

        Assert.True(result.Success, result.Error);
        Assert.Equal("A screenshot of a terminal window.", result.Explanation);
        Assert.DoesNotContain("responseMimeType", handler.LastBody);
        Assert.Contains("\"systemInstruction\"", handler.LastBody);
    }

    [Fact]
    public async Task Explain_EmptyReply_IsFailure()
    {
        using var dir = new TestDir();
        var settings = SettingsFor(dir, TranslationProviderKind.OpenAI, "https://fake.test/v1", "gpt-test",
            ("OpenAI", "sk-test"));
        var handler = new StubHandler((_, _) => Json("""{"choices":[{"message":{"content":"   "}}]}"""));
        using var http = new HttpClient(handler);
        var service = new TranslationService(settings, new TranslationSecretStore(dir.File("keys.dat")), http);
        using var image = new Bitmap(32, 32);

        var result = await service.ExplainAsync(image);

        Assert.False(result.Success);
        Assert.Contains("no explanation", result.Error);
    }

    [Fact]
    public void NormalizeExplanation_UnwrapsFencesAndJsonWrappers()
    {
        Assert.Equal("A simple chart.",
            TranslationService.NormalizeExplanation("```text\nA simple chart.\n```"));
        Assert.Equal("A simple chart.",
            TranslationService.NormalizeExplanation("""{"explanation":"A simple chart."}"""));
        Assert.Equal(string.Empty, TranslationService.NormalizeExplanation("   "));
    }

    [Fact]
    public void PrepareImage_CapsLargeImagesAndKeepsPayloadSmall()
    {
        using var image = new Bitmap(3000, 1500, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(image)) g.Clear(Color.White);

        var prepared = TranslationService.PrepareImage(image);

        Assert.InRange(prepared.Bytes.Length, 1, (int)TranslationService.MaxEncodedImageBytes);
        Assert.StartsWith("image/", prepared.MimeType);
        using var ms = new MemoryStream(prepared.Bytes);
        using var decoded = Image.FromStream(ms);
        Assert.True(Math.Max(decoded.Width, decoded.Height) <= TranslationService.MaxImageDimension);
    }

    // ---------------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------------

    private static JsonSettingsService SettingsFor(TestDir dir, TranslationProviderKind provider, string baseUrl,
        string model, params (string Provider, string Key)[] keys)
    {
        var settings = new JsonSettingsService(dir.File("settings.json"));
        settings.Current.TranslationProvider = provider;
        settings.Current.TranslationProfiles[provider] = new TranslationProviderProfile { BaseUrl = baseUrl, Model = model };
        if (keys.Length > 0)
        {
            var store = new TranslationSecretStore(dir.File("keys.dat"));
            var map = keys.ToDictionary(k => Enum.Parse<TranslationProviderKind>(k.Provider), k => k.Key);
            store.SaveApiKeys(map);
        }
        return settings;
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, string, HttpResponseMessage> _respond;

        public StubHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) => _respond = respond;

        public HttpRequestMessage? LastRequest { get; private set; }
        public string LastBody { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            LastBody = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            return _respond(request, LastBody);
        }
    }
}
