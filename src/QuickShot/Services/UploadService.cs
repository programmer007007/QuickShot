using System.Drawing;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using QuickShot.Core;

namespace QuickShot.Services;

/// <summary>
/// "Copy to tmp and get the link": uploads the image anonymously to a temporary file host
/// (Litterbox, tmpfiles.org or 0x0.st) and returns a direct https link. Never throws.
/// </summary>
public sealed partial class UploadService : IUploadService
{
    internal const string LitterboxEndpoint = "https://litterbox.catbox.moe/resources/internals/api.php";
    internal const string TmpFilesEndpoint = "https://tmpfiles.org/api/v1/upload";
    internal const string ZeroXZeroEndpoint = "https://0x0.st";

    private static readonly HttpClient Http = CreateClient();

    private readonly ISettingsService _settings;
    private readonly IOutputService _output;
    private readonly IHistoryService _history;

    /// <summary>Creates the service.</summary>
    public UploadService(ISettingsService settings, IOutputService output, IHistoryService history)
    {
        _settings = settings;
        _output = output;
        _history = history;
    }

    /// <inheritdoc />
    public string ProviderDisplayName => DisplayNameFor(_settings.Current.UploadProvider, _settings.Current.LitterboxExpiry);

    /// <inheritdoc />
    public async Task<UploadResult> UploadAsync(Image image, CaptureInfo info, CancellationToken ct = default)
    {
        var provider = _settings.Current.UploadProvider;
        var providerName = DisplayNameFor(provider, _settings.Current.LitterboxExpiry);
        try
        {
            ArgumentNullException.ThrowIfNull(image);
            var ext = _output.FileExtension;
            var fileName = _output.BuildFileName(info) + ext;
            var bytes = _output.Encode(image);
            var width = image.Width;
            var height = image.Height;
            Log.Info($"Uploading '{fileName}' ({bytes.Length:N0} bytes) to {providerName}.");

            // Encoding is done on the caller's thread (GDI+ images are not thread-safe); the network part is async.
            using var content = BuildContent(provider, _settings.Current.LitterboxExpiry, bytes, fileName, ext);
            using var response = await Http.PostAsync(EndpointFor(provider), content, ct).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var result = Parse(provider, (int)response.StatusCode, body);

            if (result.Success)
            {
                Log.Info($"Upload succeeded: {result.Url}");
                try
                {
                    _history.Add(new HistoryEntry
                    {
                        Timestamp = DateTime.Now,
                        Url = result.Url,
                        Width = width,
                        Height = height,
                        Mode = info.Mode,
                        WindowTitle = info.WindowTitle,
                    });
                }
                catch (Exception ex)
                {
                    Log.Warn("Could not add the upload to history.", ex);
                }
            }
            else
            {
                Log.Warn($"Upload to {providerName} failed: {result.Error}");
            }
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Log.Info("Upload cancelled.");
            return UploadResult.Fail("Upload cancelled.");
        }
        catch (Exception ex) when (ex is TaskCanceledException or TimeoutException)
        {
            Log.Warn($"Upload to {providerName} timed out.", ex);
            return UploadResult.Fail($"The upload to {ProviderShortName(provider)} timed out. Check your connection and try again.");
        }
        catch (HttpRequestException ex)
        {
            Log.Warn($"Upload to {providerName} failed (network).", ex);
            return UploadResult.Fail($"Could not reach {ProviderShortName(provider)}: {ex.Message}");
        }
        catch (Exception ex)
        {
            Log.Error($"Upload to {providerName} failed unexpectedly.", ex);
            return UploadResult.Fail($"Upload failed: {ex.Message}");
        }
    }

    // -------------------------------------------------------------------------------------------
    // Pure helpers (unit-tested)
    // -------------------------------------------------------------------------------------------

    /// <summary>Human-readable provider name with its retention.</summary>
    internal static string DisplayNameFor(UploadProviderKind provider, string? litterboxExpiry) => provider switch
    {
        UploadProviderKind.TmpFiles => "tmpfiles.org (expires in ~60 min)",
        UploadProviderKind.ZeroXZero => "0x0.st (expiry depends on size)",
        _ => $"Litterbox (expires in {(string.IsNullOrWhiteSpace(litterboxExpiry) ? "24h" : litterboxExpiry)})",
    };

    /// <summary>Short provider name for error messages.</summary>
    internal static string ProviderShortName(UploadProviderKind provider) => provider switch
    {
        UploadProviderKind.TmpFiles => "tmpfiles.org",
        UploadProviderKind.ZeroXZero => "0x0.st",
        _ => "Litterbox",
    };

    /// <summary>Upload endpoint for a provider.</summary>
    internal static Uri EndpointFor(UploadProviderKind provider) => new(provider switch
    {
        UploadProviderKind.TmpFiles => TmpFilesEndpoint,
        UploadProviderKind.ZeroXZero => ZeroXZeroEndpoint,
        _ => LitterboxEndpoint,
    });

    /// <summary>Builds the multipart body expected by the provider.</summary>
    internal static MultipartFormDataContent BuildContent(UploadProviderKind provider, string? litterboxExpiry,
        byte[] bytes, string fileName, string extension)
    {
        var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(MimeTypeFor(extension));
        switch (provider)
        {
            case UploadProviderKind.TmpFiles:
            case UploadProviderKind.ZeroXZero:
                content.Add(file, "file", fileName);
                break;
            default:
                var expiry = JsonSettingsService.LitterboxExpiries.Contains(litterboxExpiry ?? "") ? litterboxExpiry! : "24h";
                content.Add(new StringContent("fileupload"), "reqtype");
                content.Add(new StringContent(expiry), "time");
                content.Add(file, "fileToUpload", fileName);
                break;
        }
        return content;
    }

    /// <summary>MIME type for an image extension.</summary>
    internal static string MimeTypeFor(string extension) => extension.TrimStart('.').ToLowerInvariant() switch
    {
        "jpg" or "jpeg" => "image/jpeg",
        "bmp" => "image/bmp",
        _ => "image/png",
    };

    /// <summary>Dispatches to the provider-specific parser.</summary>
    internal static UploadResult Parse(UploadProviderKind provider, int statusCode, string? body) => provider switch
    {
        UploadProviderKind.TmpFiles => ParseTmpFiles(statusCode, body),
        UploadProviderKind.ZeroXZero => ParseZeroXZero(statusCode, body),
        _ => ParseLitterbox(statusCode, body),
    };

    /// <summary>Litterbox replies with the file URL as plain text.</summary>
    internal static UploadResult ParseLitterbox(int statusCode, string? body) =>
        ParsePlainUrl("Litterbox", statusCode, body);

    /// <summary>0x0.st replies with the file URL as plain text.</summary>
    internal static UploadResult ParseZeroXZero(int statusCode, string? body) =>
        ParsePlainUrl("0x0.st", statusCode, body);

    /// <summary>
    /// tmpfiles.org replies with <c>{"status":"success","data":{"url":"https://tmpfiles.org/&lt;id&gt;/&lt;name&gt;"}}</c>;
    /// the page URL is converted to the direct link <c>https://tmpfiles.org/dl/&lt;id&gt;/&lt;name&gt;</c>.
    /// </summary>
    internal static UploadResult ParseTmpFiles(int statusCode, string? body)
    {
        const string name = "tmpfiles.org";
        if (!IsSuccess(statusCode)) return HttpFailure(name, statusCode, body);

        string? url = null;
        string? status = null;
        try
        {
            using var doc = JsonDocument.Parse(body ?? string.Empty);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.String) status = st.GetString();
                if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object &&
                    data.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String)
                    url = u.GetString();
            }
        }
        catch (JsonException)
        {
            return UploadResult.Fail($"{name} returned an unexpected response (HTTP {statusCode}): {Snippet(body)}");
        }

        if (!string.Equals(status, "success", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(url))
            return UploadResult.Fail($"{name} did not return a link (HTTP {statusCode}, status '{status ?? "none"}'): {Snippet(body)}");

        var direct = ToTmpFilesDirectLink(url);
        return direct is not null
            ? UploadResult.Ok(direct)
            : UploadResult.Fail($"{name} returned an invalid link (HTTP {statusCode}): {Snippet(body)}");
    }

    /// <summary>
    /// Converts <c>http(s)://tmpfiles.org/&lt;id&gt;/&lt;name&gt;</c> to <c>https://tmpfiles.org/dl/&lt;id&gt;/&lt;name&gt;</c>.
    /// Returns null if the URL is not a tmpfiles.org link.
    /// </summary>
    internal static string? ToTmpFilesDirectLink(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
        if (!uri.Host.Equals("tmpfiles.org", StringComparison.OrdinalIgnoreCase) &&
            !uri.Host.EndsWith(".tmpfiles.org", StringComparison.OrdinalIgnoreCase)) return null;

        var path = uri.AbsolutePath.TrimStart('/');
        if (path.Length == 0) return null;
        if (!path.StartsWith("dl/", StringComparison.OrdinalIgnoreCase)) path = "dl/" + path;
        return new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps, Port = -1, Path = "/" + path }.Uri.AbsoluteUri;
    }

    /// <summary>True if <paramref name="text"/> is an absolute https URL with a host.</summary>
    internal static bool IsHttpsUrl(string? text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && !string.IsNullOrEmpty(uri.Host);

    // -------------------------------------------------------------------------------------------

    private static UploadResult ParsePlainUrl(string name, int statusCode, string? body)
    {
        if (!IsSuccess(statusCode)) return HttpFailure(name, statusCode, body);
        var text = body?.Trim() ?? string.Empty;
        return IsHttpsUrl(text) && !text.Contains(' ') && !text.Contains('\n')
            ? UploadResult.Ok(text)
            : UploadResult.Fail($"{name} did not return a link (HTTP {statusCode}): {Snippet(body)}");
    }

    private static bool IsSuccess(int statusCode) => statusCode is >= 200 and <= 299;

    private static UploadResult HttpFailure(string name, int statusCode, string? body)
    {
        var reason = statusCode switch
        {
            (int)HttpStatusCode.RequestEntityTooLarge => " (file too large)",
            (int)HttpStatusCode.TooManyRequests => " (rate limited, try again later)",
            (int)HttpStatusCode.Forbidden => " (refused by the host)",
            >= 500 => " (server error)",
            _ => string.Empty,
        };
        return UploadResult.Fail($"{name} rejected the upload: HTTP {statusCode}{reason}. {Snippet(body)}".TrimEnd());
    }

    /// <summary>
    /// First 200 characters of the body on one line. For HTML error pages (e.g. a WAF block page) the
    /// &lt;title&gt; is used, followed by the visible text, so the message stays readable.
    /// </summary>
    internal static string Snippet(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "(empty response)";
        var text = body;
        if (HtmlRegex().IsMatch(body))
        {
            var title = TitleRegex().Match(body);
            var visible = TagRegex().Replace(StyleScriptRegex().Replace(body, " "), " ");
            text = (title.Success ? WebUtility.HtmlDecode(title.Groups[1].Value).Trim() + ": " : string.Empty)
                   + WebUtility.HtmlDecode(visible);
        }
        var oneLine = SpaceRegex().Replace(text, " ").Trim();
        return oneLine.Length <= 200 ? oneLine : oneLine[..200] + "…";
    }

    [GeneratedRegex(@"<!doctype\s+html|<html[\s>]", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlRegex();

    [GeneratedRegex(@"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TitleRegex();

    [GeneratedRegex(@"<(style|script|head)\b[^>]*>.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex StyleScriptRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRegex();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        })
        {
            Timeout = TimeSpan.FromSeconds(100),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("QuickShot/1.0 (+https://github.com)");
        return client;
    }
}
