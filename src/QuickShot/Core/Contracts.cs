using System.Drawing;
using QuickShot.Services;

namespace QuickShot.Core;

// ---------------------------------------------------------------------------------------------
// Service contracts. Every module talks to the others only through these interfaces and
// through AppServices. Do not change a signature here without updating every implementation.
// All UI-touching members must be called on the UI (STA) thread unless stated otherwise.
// ---------------------------------------------------------------------------------------------

public interface ISettingsService
{
    AppSettings Current { get; }
    void Save();
    /// <summary>Raised on the calling thread after Save().</summary>
    event EventHandler? Changed;
}

public interface IHotkeyService : IDisposable
{
    /// <summary>Registers a system-wide hotkey. Returns false if the combination is taken or invalid.</summary>
    bool Register(string id, HotkeyBinding binding, Action callback);
    void Unregister(string id);
    void UnregisterAll();
}

public interface IAutoStartService
{
    bool IsEnabled { get; }
    void SetEnabled(bool enabled);
}

public interface IHistoryService
{
    IReadOnlyList<HistoryEntry> Entries { get; }
    /// <summary>Adds an entry (newest first), trims to settings.HistoryLimit and persists.</summary>
    void Add(HistoryEntry entry);
    void Remove(HistoryEntry entry);
    void Clear();
    event EventHandler? Changed;
}

public interface INotificationService
{
    void Show(string title, string message, NotificationKind kind = NotificationKind.Info, Action? onClick = null);
    void PlayCaptureSound();
}

public interface IOutputService
{
    string BuildFileName(CaptureInfo info);
    string FileExtension { get; }
    byte[] Encode(Image image);
    /// <summary>Saves to settings.SaveFolder with the pattern name. Returns the full path.</summary>
    string SaveToDefaultFolder(Image image, CaptureInfo info);
    /// <summary>Saves to <paramref name="folder"/> (created if missing) with the pattern name. Returns the full path.</summary>
    string SaveToFolder(Image image, CaptureInfo info, string folder);
    /// <summary>Shows a SaveFileDialog. Returns the path, or null if cancelled.</summary>
    string? SaveAs(Image image, CaptureInfo info, IWin32Window? owner);
    /// <summary>Folder a Save As dialog should start in (last Save As folder, else the save folder), or null.</summary>
    string? GetSaveAsFolder();
    /// <summary>Remembers the folder of <paramref name="savedFilePath"/> for the next Save As.</summary>
    void RememberSaveAsFolder(string savedFilePath);
    /// <summary>Saves to %TEMP%\QuickShot. Returns the full path.</summary>
    string SaveToTemp(Image image, CaptureInfo info);
    void CopyImageToClipboard(Image image);
    /// <summary>Saves to the temp folder and puts both the path and the file on the clipboard. Returns the path. UI thread only.</summary>
    /// <param name="image">The screenshot.</param>
    /// <param name="info">Its metadata.</param>
    /// <param name="replace">A temp file from an earlier call to write over, or null for a new file.</param>
    string CopyTempFileToClipboard(Image image, CaptureInfo info, string? replace = null);
}

/// <summary>The screenshots kept in the temp folder. UI thread only.</summary>
public interface IRecentCapturesService
{
    /// <summary>Newest first.</summary>
    IReadOnlyList<RecentCapture> Items { get; }
    /// <summary>Keeps a copy of <paramref name="image"/>; the file is written in the background.</summary>
    RecentCapture Add(Bitmap image, CaptureInfo info);
    /// <summary>Takes an entry off the list (the file is not touched).</summary>
    void Remove(RecentCapture item);
    /// <summary>Deletes the kept file and its entry. Throws when the file can't be deleted; the entry then stays.</summary>
    void Delete(RecentCapture item);
    /// <summary>Deletes every kept screenshot, also those too old for the list. Returns how many files could not be deleted.</summary>
    int DeleteAll();
    /// <summary>Number of kept screenshots, also those too old for the list.</summary>
    int CountAll();
    event EventHandler? Changed;
}

/// <summary>
/// Group save: while a group is active every Save goes to the group's folder, until the user stops it.
/// Lives for the app session only. Use from the UI thread; <see cref="Changed"/> is raised there.
/// </summary>
public interface IGroupSaveService
{
    bool IsActive { get; }
    /// <summary>The group's folder, or null when no group is active.</summary>
    string? Folder { get; }
    /// <summary>Screenshots saved in the current group.</summary>
    int SavedCount { get; }
    /// <summary>Starts (or switches to) a group that saves into <paramref name="folder"/>.</summary>
    void Start(string folder);
    void Stop();
    /// <summary>Saves into the group's folder. Throws InvalidOperationException when no group is active.</summary>
    string Save(Image image, CaptureInfo info);
    event EventHandler? Changed;
}

public interface IUploadService
{
    /// <summary>Uploads to the configured temporary host. Safe to call from the UI thread (async).</summary>
    Task<UploadResult> UploadAsync(Image image, CaptureInfo info, CancellationToken ct = default);
    string ProviderDisplayName { get; }
}

public interface ICaptureService
{
    /// <summary>Bounding rectangle of all monitors, physical pixels.</summary>
    Rectangle VirtualScreenBounds { get; }
    /// <summary>Captures a screen rectangle (physical pixels). Draws the cursor when settings.IncludeCursor.</summary>
    Bitmap CaptureRectangle(Rectangle bounds);
    Rectangle GetMonitorBoundsAtCursor();
    /// <summary>Foreground window bounds without the invisible DWM border, or null.</summary>
    RegionSelection? GetForegroundWindow();
}

public interface IRegionSelector
{
    /// <summary>
    /// Shows a full-screen frozen overlay over <paramref name="desktopSnapshot"/> (which covers
    /// <paramref name="virtualBounds"/>) and lets the user pick a region. In window mode a click picks
    /// the window under the cursor. Modal; returns null if cancelled (Esc / right click).
    /// </summary>
    RegionSelection? Select(Bitmap desktopSnapshot, Rectangle virtualBounds, bool windowMode);
}

public interface IEditorLauncher
{
    /// <summary>Opens the post-capture editor (non-modal). The editor takes ownership of <paramref name="image"/>.</summary>
    void Open(Bitmap image, CaptureInfo info);

    /// <summary>
    /// Shows a new screenshot, in the open editor when settings.SingleEditorWindow is on. Takes ownership of
    /// <paramref name="image"/>. <paramref name="kept"/> is its entry in the recent list, if it is kept;
    /// <paramref name="status"/> is shown in the status bar.
    /// </summary>
    void OpenCapture(Bitmap image, CaptureInfo info, RecentCapture? kept, string? status);
}

public interface IPinService
{
    /// <summary>Shows the image as an always-on-top borderless window. Clones the image.</summary>
    void Pin(Image image, Rectangle? screenBounds = null);
    void CloseAll();
}

public interface IOcrService
{
    bool IsAvailable { get; }
    Task<string> RecognizeAsync(Bitmap image, CancellationToken ct = default);
}

public interface ITranslationService
{
    /// <summary>True when the active provider has a model, a valid base URL and (when required) an API key.</summary>
    bool IsConfigured { get; }

    /// <summary>Display name of the active provider.</summary>
    string ProviderDisplayName { get; }

    /// <summary>Returns the saved API key for a provider, or an empty string.</summary>
    string GetApiKey(TranslationProviderKind provider);

    /// <summary>Encrypts and persists API keys. Empty values remove a provider's saved key.</summary>
    void SaveApiKeys(IReadOnlyDictionary<TranslationProviderKind, string> apiKeys);

    /// <summary>
    /// Reads every visible text in <paramref name="image"/> and translates it to English.
    /// Never throws for network/provider failures; inspect <see cref="TranslationResult.Error"/> instead.
    /// </summary>
    Task<TranslationResult> TranslateAsync(Bitmap image, CancellationToken ct = default);

    /// <summary>
    /// Explains what the image is about and what is in it (in English) with the same vision provider.
    /// Never throws for network/provider failures; inspect <see cref="ImageExplanationResult.Error"/> instead.
    /// </summary>
    Task<ImageExplanationResult> ExplainAsync(Bitmap image, CancellationToken ct = default);

    /// <summary>True when an Exa API key has been saved for web-grounded Ask answers.</summary>
    bool HasExaKey { get; }

    /// <summary>Returns the saved Exa API key, or an empty string.</summary>
    string GetExaApiKey();

    /// <summary>Encrypts and persists the Exa API key. An empty value removes it.</summary>
    void SaveExaApiKey(string apiKey);

    /// <summary>
    /// Answers a question about <paramref name="image"/> with the same vision provider. When
    /// <paramref name="useWebSearch"/> is true, the model may look up outside facts through Exa
    /// (if the question needs them) and the answer cites the numbered <see cref="AskSource"/>s.
    /// Never throws for network/provider failures; inspect <see cref="ImageQuestionResult.Error"/> instead.
    /// </summary>
    Task<ImageQuestionResult> AskAsync(Bitmap image, string question, bool useWebSearch = false,
        CancellationToken ct = default, IProgress<string>? progress = null);

    /// <summary>Tests unsaved provider/model/key values with a tiny generated test image.</summary>
    Task<TranslationResult> TestAsync(TranslationProviderKind provider, string baseUrl, string model, string apiKey, CancellationToken ct = default);
}

public interface ICaptureWorkflow
{
    /// <summary>Runs a full capture: optional delay → capture/select → after-capture behaviour.</summary>
    Task RunAsync(CaptureMode mode, int? delaySecondsOverride = null);
    /// <summary>Opens an existing image file in the editor.</summary>
    void OpenFile(string path);
}
