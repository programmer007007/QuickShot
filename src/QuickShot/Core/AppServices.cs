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
    public IUploadService Upload { get; }
    public ICaptureService Capture { get; }
    public IRegionSelector RegionSelector { get; }
    public IPinService Pins { get; }
    public IOcrService Ocr { get; }
    public IEditorLauncher Editor { get; }
    public ICaptureWorkflow Workflow { get; }

    /// <summary>Raised (on a background thread) when a second instance asks this one to show its window.</summary>
    public event EventHandler? ActivationRequested;

    public AppServices()
    {
        Settings = new JsonSettingsService(AppPaths.SettingsFile);
        Hotkeys = new GlobalHotkeyService();
        AutoStart = new RegistryAutoStartService(AppPaths.AppName, AppPaths.ExecutablePath);
        History = new HistoryService(AppPaths.HistoryFile, Settings);
        Notifications = new NotificationService(Settings);
        Output = new OutputService(Settings, History);
        Upload = new UploadService(Settings, Output, History);
        Capture = new ScreenCapturer(Settings);
        RegionSelector = new RegionSelector(Settings);
        Pins = new PinService(Output);
        Ocr = new OcrService();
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
