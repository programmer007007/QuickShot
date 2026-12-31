using System.Drawing;

namespace QuickShot.Core;

public enum ImageFormatKind { Png, Jpeg, Bmp }

/// <summary>Anonymous temporary file hosts used for "copy to tmp and get the link".</summary>
public enum UploadProviderKind
{
    /// <summary>litterbox.catbox.moe — temporary (1h/12h/24h/72h).</summary>
    Litterbox,
    /// <summary>tmpfiles.org — deleted after ~60 minutes.</summary>
    TmpFiles,
    /// <summary>0x0.st — retention scales with file size.</summary>
    ZeroXZero,
}

/// <summary>The wire protocol used by a translation provider.</summary>
public enum TranslationProtocol
{
    /// <summary>OpenAI-style <c>POST /chat/completions</c> (OpenRouter, OpenAI, Groq, Ollama, …).</summary>
    OpenAICompatible,
    /// <summary>Anthropic-style <c>POST /messages</c>.</summary>
    Anthropic,
    /// <summary>Google Gemini-style <c>POST /models/{model}:generateContent</c>.</summary>
    GoogleGemini,
}

/// <summary>AI providers that can read and translate screenshot text.</summary>
public enum TranslationProviderKind
{
    OpenRouter,
    OpenAI,
    Anthropic,
    GoogleGemini,
    Groq,
    Mistral,
    DeepSeek,
    XAI,
    Together,
    Cerebras,
    Ollama,
    CustomOpenAICompatible,
}

/// <summary>Per-provider model and endpoint. API keys are kept separately in an encrypted vault.</summary>
public sealed class TranslationProviderProfile
{
    public string Model { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = string.Empty;
}

public enum CaptureMode { Region, Window, FullScreen, ActiveMonitor, LastRegion }

/// <summary>What happens right after a capture.</summary>
public enum AfterCaptureBehavior
{
    /// <summary>Open the editor, which offers Save / Save As / Copy / Upload &amp; copy link / Pin.</summary>
    OpenEditor,
    /// <summary>Save to the default folder and copy the image to the clipboard, no window.</summary>
    AutoSaveAndCopy,
    /// <summary>Copy the image to the clipboard only.</summary>
    CopyToClipboard,
    /// <summary>Upload to the temporary host and copy the link.</summary>
    UploadAndCopyLink,
}

/// <summary>What is put on the clipboard by itself right after a capture.</summary>
public enum CaptureClipboard
{
    Off,
    /// <summary>The image, as with the editor's Copy button.</summary>
    Image,
    /// <summary>A temp file and its path, as with the editor's Temp file button.</summary>
    TempFile,
}

public enum NotificationKind { Info, Success, Warning, Error }

/// <summary>Metadata about one capture. Bounds are in physical virtual-screen pixels.</summary>
public sealed record CaptureInfo(
    CaptureMode Mode,
    Rectangle Bounds,
    DateTime Timestamp,
    string? WindowTitle = null,
    string? ProcessName = null);

/// <summary>Result of the interactive region/window selector. Bounds are in virtual-screen coordinates.</summary>
public sealed record RegionSelection(Rectangle Bounds, string? WindowTitle = null, string? ProcessName = null);

public sealed record UploadResult(bool Success, string? Url, string? Error)
{
    public static UploadResult Ok(string url) => new(true, url, null);
    public static UploadResult Fail(string error) => new(false, null, error);
}

/// <summary>Result of reading a screenshot and translating its text to English.</summary>
public sealed record TranslationResult(
    bool Success,
    string? SourceLanguage,
    string? OriginalText,
    string? TranslatedText,
    string? Error)
{
    public static TranslationResult Ok(string? sourceLanguage, string originalText, string translatedText) =>
        new(true, sourceLanguage, originalText, translatedText, null);

    public static TranslationResult Fail(string error) => new(false, null, null, null, error);
}

/// <summary>Result of explaining what a screenshot is about.</summary>
public sealed record ImageExplanationResult(bool Success, string? Explanation, string? Error)
{
    public static ImageExplanationResult Ok(string explanation) => new(true, explanation, null);
    public static ImageExplanationResult Fail(string error) => new(false, null, error);
}

/// <summary>One numbered web source returned by Exa and shown under a grounded answer.</summary>
public sealed record AskSource(int Index, string Title, string Url, string? Snippet = null, string? PublishedDate = null);

/// <summary>Result of asking a question about a screenshot, optionally grounded with an Exa web search.</summary>
public sealed record ImageQuestionResult(
    bool Success,
    string? Answer,
    string? Error,
    bool WebSearchUsed = false,
    IReadOnlyList<AskSource>? Sources = null)
{
    public static ImageQuestionResult Ok(string answer, bool webSearchUsed = false, IReadOnlyList<AskSource>? sources = null) =>
        new(true, answer, null, webSearchUsed, sources);

    public static ImageQuestionResult Fail(string error) => new(false, null, error);
}

public sealed class HistoryEntry
{
    public DateTime Timestamp { get; set; }
    public string? FilePath { get; set; }
    public string? Url { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public CaptureMode Mode { get; set; }
    public string? WindowTitle { get; set; }
}

/// <summary>All user settings. Persisted as JSON in %AppData%\QuickShot\settings.json.</summary>
public sealed class AppSettings
{
    // Output
    public string SaveFolder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "QuickShot");
    /// <summary>Tokens: {yyyy} {MM} {dd} {HH} {mm} {ss} {fff} {mode} {window} {process} {w} {h} {counter}</summary>
    /// <summary>Folder last used in a Save As dialog; empty until the first Save As.</summary>
    public string LastSaveAsFolder { get; set; } = string.Empty;
    /// <summary>Folder last chosen for a group save; the folder picker starts there.</summary>
    public string LastGroupFolder { get; set; } = string.Empty;
    public string FileNamePattern { get; set; } = "QuickShot_{yyyy}-{MM}-{dd}_{HH}-{mm}-{ss}";
    public ImageFormatKind ImageFormat { get; set; } = ImageFormatKind.Png;
    public int JpegQuality { get; set; } = 90;
    public int Counter { get; set; } = 1;

    // Behaviour
    public AfterCaptureBehavior AfterCapture { get; set; } = AfterCaptureBehavior.OpenEditor;
    public CaptureClipboard ClipboardAfterCapture { get; set; } = CaptureClipboard.Image;
    /// <summary>Keep every screenshot in the temp folder for some days.</summary>
    public bool KeepRecentCaptures { get; set; } = true;
    /// <summary>Show the kept screenshots as small previews in the editor (needs <see cref="KeepRecentCaptures"/>).</summary>
    public bool ShowRecentStrip { get; set; } = true;
    /// <summary>A new screenshot goes to the open editor instead of opening another window.</summary>
    public bool SingleEditorWindow { get; set; } = true;
    public bool IncludeCursor { get; set; } = false;
    public int CaptureDelaySeconds { get; set; } = 0;
    public bool PlaySound { get; set; } = true;
    public bool ShowNotifications { get; set; } = true;
    public bool ShowMagnifier { get; set; } = true;
    public bool AutoStart { get; set; } = false;
    public bool StartMinimized { get; set; } = true;
    public bool OpenFolderAfterSave { get; set; } = false;
    public int HistoryLimit { get; set; } = 200;

    // Temporary link upload
    public UploadProviderKind UploadProvider { get; set; } = UploadProviderKind.TmpFiles;
    /// <summary>Litterbox only: 1h, 12h, 24h or 72h.</summary>
    public string LitterboxExpiry { get; set; } = "24h";
    public bool OpenLinkInBrowserAfterUpload { get; set; } = false;

    // Screenshot translation (text OCR + English translation through a vision model)
    public TranslationProviderKind TranslationProvider { get; set; } = TranslationProviderKind.OpenRouter;
    /// <summary>Model and endpoint per provider. Empty strings fall back to the provider defaults.</summary>
    public Dictionary<TranslationProviderKind, TranslationProviderProfile> TranslationProfiles { get; set; } = new();
    /// <summary>Whether the Ask panel's "Search the web with Exa" option was last left ticked.</summary>
    public bool AskUseExa { get; set; } = false;

    // Global hotkeys (HotkeyBinding text form; empty = disabled)
    public string HotkeyRegion { get; set; } = "Ctrl+PrintScreen";
    public string HotkeyWindow { get; set; } = "Alt+Shift+PrintScreen";
    public string HotkeyFullScreen { get; set; } = "PrintScreen";
    public string HotkeyActiveMonitor { get; set; } = "Shift+PrintScreen";
    public string HotkeyLastRegion { get; set; } = "Ctrl+Alt+PrintScreen";
    public string HotkeyOpenMainWindow { get; set; } = "Ctrl+Alt+Shift+S";

    // Editor
    public int EditorColorArgb { get; set; } = unchecked((int)0xFFE53935);
    public int EditorStrokeWidth { get; set; } = 4;

    // State
    public Rectangle? LastRegion { get; set; }
}
