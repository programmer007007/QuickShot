using System.Drawing;
using System.Text.Json;
using System.Text.Json.Serialization;
using QuickShot.Core;

namespace QuickShot.Services;

/// <summary>
/// Stores <see cref="AppSettings"/> as indented JSON. Loads in the constructor, recovers from a corrupt
/// file by moving it aside, clamps out-of-range values and saves atomically.
/// </summary>
public sealed class JsonSettingsService : ISettingsService
{
    /// <summary>Allowed values of <see cref="AppSettings.LitterboxExpiry"/>.</summary>
    internal static readonly string[] LitterboxExpiries = ["1h", "12h", "24h", "72h"];

    /// <summary>Serializer options shared by settings and history files.</summary>
    internal static readonly JsonSerializerOptions JsonOptions = CreateOptions();

    private readonly string _path;
    private readonly object _saveGate = new();

    /// <summary>Creates the service and loads settings from <paramref name="path"/>.</summary>
    /// <param name="path">Full path of the settings JSON file.</param>
    public JsonSettingsService(string path)
    {
        _path = path;
        Current = Load(path);
    }

    /// <inheritdoc />
    public AppSettings Current { get; }

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <summary>Validates <see cref="Current"/>, writes it atomically and raises <see cref="Changed"/>.</summary>
    public void Save()
    {
        lock (_saveGate)
        {
            Normalize(Current);
            var json = JsonSerializer.Serialize(Current, JsonOptions);
            WriteAtomic(_path, json);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Loads settings from disk; missing file gives defaults, a corrupt file is renamed aside and gives defaults.</summary>
    internal static AppSettings Load(string path)
    {
        AppSettings? settings = null;
        if (File.Exists(path))
        {
            try
            {
                var json = File.ReadAllText(path);
                settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions)
                           ?? throw new JsonException("Settings file contains null.");
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
            {
                var dir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".";
                var backup = Path.Combine(dir, $"settings.corrupt-{DateTime.Now:yyyyMMdd-HHmmss-fff}.json");
                try
                {
                    File.Move(path, backup, overwrite: true);
                    Log.Warn($"Settings file was corrupt; moved to '{backup}' and using defaults.", ex);
                }
                catch (Exception moveEx)
                {
                    Log.Warn($"Settings file was corrupt and could not be moved aside ({moveEx.Message}); using defaults.", ex);
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"Could not read settings file '{path}'; using defaults.", ex);
            }
        }

        settings ??= new AppSettings();
        Normalize(settings);
        return settings;
    }

    /// <summary>Clamps numeric values and replaces invalid or missing strings with defaults.</summary>
    internal static void Normalize(AppSettings s)
    {
        var defaults = new AppSettings();
        s.JpegQuality = Math.Clamp(s.JpegQuality, 1, 100);
        s.CaptureDelaySeconds = Math.Clamp(s.CaptureDelaySeconds, 0, 60);
        s.EditorStrokeWidth = Math.Clamp(s.EditorStrokeWidth, 1, 20);
        s.HistoryLimit = Math.Clamp(s.HistoryLimit, 10, 5000);
        if (s.Counter < 1) s.Counter = 1;

        var expiry = s.LitterboxExpiry?.Trim().ToLowerInvariant();
        s.LitterboxExpiry = expiry is not null && LitterboxExpiries.Contains(expiry) ? expiry : defaults.LitterboxExpiry;

        if (string.IsNullOrWhiteSpace(s.SaveFolder)) s.SaveFolder = defaults.SaveFolder;
        s.LastSaveAsFolder ??= string.Empty;
        s.LastGroupFolder ??= string.Empty;
        if (string.IsNullOrWhiteSpace(s.FileNamePattern)) s.FileNamePattern = defaults.FileNamePattern;
        if (!Enum.IsDefined(s.ImageFormat)) s.ImageFormat = defaults.ImageFormat;
        if (!Enum.IsDefined(s.UploadProvider)) s.UploadProvider = defaults.UploadProvider;
        if (!Enum.IsDefined(s.AfterCapture)) s.AfterCapture = defaults.AfterCapture;
        if (!Enum.IsDefined(s.ClipboardAfterCapture)) s.ClipboardAfterCapture = defaults.ClipboardAfterCapture;
        NormalizeTranslation(s, defaults);

        // A JSON null would leave these null despite the non-nullable annotation; empty means "disabled".
        s.HotkeyRegion ??= string.Empty;
        s.HotkeyWindow ??= string.Empty;
        s.HotkeyFullScreen ??= string.Empty;
        s.HotkeyActiveMonitor ??= string.Empty;
        s.HotkeyLastRegion ??= string.Empty;
        s.HotkeyOpenMainWindow ??= string.Empty;
    }

    /// <summary>Repairs the provider map and fills missing provider defaults.</summary>
    private static void NormalizeTranslation(AppSettings s, AppSettings defaults)
    {
        if (!Enum.IsDefined(s.TranslationProvider)) s.TranslationProvider = defaults.TranslationProvider;
        s.TranslationProfiles ??= new();

        foreach (var kind in s.TranslationProfiles.Keys.Where(k => !Enum.IsDefined(k)).ToList())
            s.TranslationProfiles.Remove(kind);

        foreach (var info in TranslationProviders.All)
        {
            if (!s.TranslationProfiles.TryGetValue(info.Kind, out var profile) || profile is null)
            {
                profile = new TranslationProviderProfile();
                s.TranslationProfiles[info.Kind] = profile;
            }
            if (string.IsNullOrWhiteSpace(profile.Model)) profile.Model = info.DefaultModel;
            if (string.IsNullOrWhiteSpace(profile.BaseUrl)) profile.BaseUrl = info.DefaultBaseUrl;
            profile.Model = profile.Model.Trim();
            profile.BaseUrl = profile.BaseUrl.Trim();
        }
    }

    /// <summary>Writes <paramref name="contents"/> to a sibling .tmp file, then swaps it into place.</summary>
    internal static void WriteAtomic(string path, string contents)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = full + ".tmp";
        File.WriteAllText(tmp, contents);
        if (File.Exists(full))
        {
            try
            {
                File.Replace(tmp, full, destinationBackupFileName: null, ignoreMetadataErrors: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                // File.Replace is unsupported on some file systems; fall back to an overwriting move.
            }
        }
        File.Move(tmp, full, overwrite: true);
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var o = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
        o.Converters.Add(new JsonStringEnumConverter());
        o.Converters.Add(new RectangleJsonConverter());
        return o;
    }
}

/// <summary>
/// Serializes <see cref="Rectangle"/> as <c>{"x":0,"y":0,"w":0,"h":0}</c>.
/// System.Text.Json applies it to <c>Rectangle?</c> automatically (null is written as <c>null</c>).
/// </summary>
internal sealed class RectangleJsonConverter : JsonConverter<Rectangle>
{
    /// <inheritdoc />
    public override Rectangle Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException("Expected an object for Rectangle.");
        int x = 0, y = 0, w = 0, h = 0;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject) return new Rectangle(x, y, w, h);
            if (reader.TokenType != JsonTokenType.PropertyName) throw new JsonException("Malformed Rectangle.");
            var name = reader.GetString()?.ToLowerInvariant();
            reader.Read();
            switch (name)
            {
                case "x": x = reader.GetInt32(); break;
                case "y": y = reader.GetInt32(); break;
                case "w" or "width": w = reader.GetInt32(); break;
                case "h" or "height": h = reader.GetInt32(); break;
                default: reader.Skip(); break;
            }
        }
        throw new JsonException("Unterminated Rectangle.");
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, Rectangle value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteNumber("x", value.X);
        writer.WriteNumber("y", value.Y);
        writer.WriteNumber("w", value.Width);
        writer.WriteNumber("h", value.Height);
        writer.WriteEndObject();
    }
}
