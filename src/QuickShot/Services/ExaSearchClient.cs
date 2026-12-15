using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using QuickShot.Core;

namespace QuickShot.Services;

/// <summary>Outcome of one Exa web search call.</summary>
internal sealed record ExaSearchResponse(bool Success, IReadOnlyList<AskSource> Sources, string? Error)
{
    public static ExaSearchResponse Ok(IReadOnlyList<AskSource> sources) => new(true, sources, null);
    public static ExaSearchResponse Fail(string error) => new(false, Array.Empty<AskSource>(), error);
}

/// <summary>
/// Minimal client for Exa's <c>POST https://api.exa.ai/search</c> endpoint. It asks for a few ranked
/// results with a short text excerpt and maps them to numbered <see cref="AskSource"/>s. Never throws
/// for network/provider failures; inspect <see cref="ExaSearchResponse.Error"/> instead.
/// </summary>
internal sealed class ExaSearchClient
{
    internal const string DefaultEndpoint = "https://api.exa.ai/search";
    internal const int MaxResults = 5;
    internal const int MaxCharactersPerResult = 1600;

    private readonly HttpClient _http;
    private readonly string _endpoint;

    public ExaSearchClient(HttpClient http, string? endpoint = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _endpoint = string.IsNullOrWhiteSpace(endpoint) ? DefaultEndpoint : endpoint.Trim();
    }

    public async Task<ExaSearchResponse> SearchAsync(string apiKey, string query, CancellationToken ct = default)
    {
        string key = (apiKey ?? string.Empty).Trim();
        string text = (query ?? string.Empty).Trim();
        if (key.Length == 0) return ExaSearchResponse.Fail("Exa web search needs an API key. Add it in Settings → Translation.");
        if (text.Length == 0) return ExaSearchResponse.Fail("Exa web search needs a query.");

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint)
            {
                Content = new StringContent(BuildSearchPayload(text), Encoding.UTF8, "application/json"),
            };
            request.Headers.TryAddWithoutValidation("x-api-key", key);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                string error = DescribeHttpError((int)response.StatusCode, body);
                Log.Warn($"Exa search failed: {error}");
                return ExaSearchResponse.Fail(error);
            }

            var sources = ParseResults(body);
            Log.Info($"Exa search returned {sources.Count} result(s).");
            return ExaSearchResponse.Ok(sources);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Log.Info("Exa search cancelled.");
            return ExaSearchResponse.Fail("Request cancelled.");
        }
        catch (Exception ex) when (ex is TaskCanceledException or TimeoutException)
        {
            Log.Warn("Exa search timed out.", ex);
            return ExaSearchResponse.Fail("The Exa search timed out. Check your connection and try again.");
        }
        catch (HttpRequestException ex)
        {
            Log.Warn("Could not reach Exa.", ex);
            return ExaSearchResponse.Fail($"Could not reach Exa: {ex.Message}");
        }
        catch (JsonException ex)
        {
            Log.Warn("Exa returned an unreadable response.", ex);
            return ExaSearchResponse.Fail("Exa returned an unreadable response.");
        }
        catch (Exception ex)
        {
            Log.Error("Exa search failed unexpectedly.", ex);
            return ExaSearchResponse.Fail($"Exa search failed: {ex.Message}");
        }
    }

    /// <summary>The JSON body sent to <see cref="DefaultEndpoint"/>.</summary>
    internal static string BuildSearchPayload(string query)
    {
        string text = (query ?? string.Empty).Trim();
        if (text.Length > 400) text = text[..400];
        return JsonSerializer.Serialize(new
        {
            query = text,
            type = "auto",
            numResults = MaxResults,
            contents = new
            {
                text = new { maxCharacters = MaxCharactersPerResult },
            },
        });
    }

    /// <summary>Maps Exa's <c>results</c> array to numbered sources, skipping entries without an http(s) URL.</summary>
    internal static IReadOnlyList<AskSource> ParseResults(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return Array.Empty<AskSource>();
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("results", out var results) ||
            results.ValueKind != JsonValueKind.Array)
            return Array.Empty<AskSource>();

        var list = new List<AskSource>();
        foreach (var item in results.EnumerateArray())
        {
            if (list.Count >= MaxResults) break;
            if (item.ValueKind != JsonValueKind.Object) continue;
            string url = ReadString(item, "url");
            if (!IsWebUrl(url)) continue;

            string title = ReadString(item, "title");
            if (title.Length == 0)
            {
                string host = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : string.Empty;
                title = host.Length > 0 ? host : "Source";
            }
            if (title.Length > 180) title = title[..180] + "…";

            string snippet = ReadString(item, "text");
            if (snippet.Length == 0 && item.TryGetProperty("highlights", out var highlights) &&
                highlights.ValueKind == JsonValueKind.Array)
            {
                var parts = new List<string>();
                foreach (var h in highlights.EnumerateArray())
                    if (h.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(h.GetString()))
                        parts.Add(Collapse(h.GetString()));
                snippet = string.Join(" … ", parts);
            }
            snippet = Collapse(snippet);
            if (snippet.Length > MaxCharactersPerResult) snippet = snippet[..MaxCharactersPerResult] + "…";

            string published = ReadString(item, "publishedDate");
            if (published.Length == 0) published = ReadString(item, "published_date");
            list.Add(new AskSource(list.Count + 1, title, url, snippet, published.Length > 0 ? published : null));
        }
        return list;
    }

    internal static string DescribeHttpError(int status, string? body)
    {
        string reason = status switch
        {
            400 => "search request rejected",
            401 or 403 => "API key was rejected or does not have search access",
            402 => "the Exa account is out of credits",
            404 => "search endpoint not found",
            408 => "the search timed out",
            429 => "rate limit or quota exceeded; try again shortly",
            >= 500 => "Exa server error; try again shortly",
            _ => "search failed",
        };
        string detail = TranslationService.ExtractErrorMessage(body) ?? CompactSnippet(body);
        return detail.Length > 0
            ? $"Exa returned HTTP {status}: {reason}. {detail}"
            : $"Exa returned HTTP {status}: {reason}.";
    }

    private static string ReadString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String) return string.Empty;
        return value.GetString()?.Trim() ?? string.Empty;
    }

    private static string Collapse(string? value) =>
        string.Join(' ', (value ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string CompactSnippet(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return string.Empty;
        string text = Collapse(body);
        return text.Length <= 300 ? text : text[..300] + "…";
    }

    private static bool IsWebUrl(string? text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
        !string.IsNullOrEmpty(uri.Host);
}
