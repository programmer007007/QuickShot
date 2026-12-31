using QuickShot.Capture;
using QuickShot.Editor;
using QuickShot.Services;
using QuickShot.UI;

namespace QuickShot.Core;

/// <summary>Composition root. One instance for the process lifetime, created on the UI thread.</summary>
public sealed class AppServices : IDisposable
{
    public ISettingsService Settings { get; }
    public IHotkeyService Hotkeys { get; }
    public IAutoStartService AutoStart { get; }
    public IHistoryService History { get; }
    public INotificationService Notifications { get; }
    public IOutputService Output { get; }
    public IGroupSaveService GroupSave { get; }
    public IRecentCapturesService Recent { get; }
    public IUploadService Upload { get; }
    public ICaptureService Capture { get; }
    public IRegionSelector RegionSelector { get; }
    public IPinService Pins { get; }
    public IOcrService Ocr { get; }
    public ITranslationService Translation { get; }
    public IEditorLauncher Editor { get; }
    public ICaptureWorkflow Workflow { get; }

    /// <summary>
    /// Set by the tray application so windows (the editor, for example) can open a Settings tab.
    /// May be null in unit tests or before the tray is created.
    /// </summary>
    public Action<SettingsTab>? OpenSettings { get; set; }

    /// <summary>Raised (on a background thread) when a second instance asks this one to show its window.</summary>
    public event EventHandler? ActivationRequested;

    public AppServices() : this(AppPaths.DataDir, AppPaths.CapturesDir) { }

    /// <summary>Uses other folders for settings and kept screenshots (tests).</summary>
    internal AppServices(string dataDir, string capturesDir)
    {
        Settings = new JsonSettingsService(Path.Combine(dataDir, Path.GetFileName(AppPaths.SettingsFile)));
        Hotkeys = new GlobalHotkeyService();
        AutoStart = new RegistryAutoStartService(AppPaths.AppName, AppPaths.ExecutablePath);
        History = new HistoryService(Path.Combine(dataDir, Path.GetFileName(AppPaths.HistoryFile)), Settings);
        Notifications = new NotificationService(Settings);
        Output = new OutputService(Settings, History);
        GroupSave = new GroupSaveService(Output, Settings);
        Recent = new RecentCapturesService(capturesDir);
        Upload = new UploadService(Settings, Output, History);
        Capture = new ScreenCapturer(Settings);
        RegionSelector = new RegionSelector(Settings);
        Pins = new PinService(Output);
        Ocr = new OcrService();
        Translation = new TranslationService(Settings, new TranslationSecretStore(Path.Combine(dataDir, Path.GetFileName(AppPaths.TranslationSecretsFile))));
        Editor = new EditorLauncher(this);
        Workflow = new CaptureWorkflow(this);
    }

    internal void RaiseActivationRequested() => ActivationRequested?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        Hotkeys.Dispose();
        Pins.CloseAll();
    }
}
