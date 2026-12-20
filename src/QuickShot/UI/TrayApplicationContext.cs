using System.Drawing;
using System.Globalization;
using QuickShot.Core;

namespace QuickShot.UI;

/// <summary>
/// The application's message-loop owner: tray icon (left click = region capture, double click = main
/// window), tray menu, global hotkey registration, first-run experience and orderly shutdown.
/// </summary>
public sealed class TrayApplicationContext : ApplicationContext
{
    private static readonly string FirstRunMarker = Path.Combine(AppPaths.DataDir, "firstrun.done");

    private readonly AppServices _services;
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu = new();
    private readonly Control _invoker = new();
    private readonly System.Windows.Forms.Timer _clickTimer = new();

    private readonly Dictionary<CaptureMode, ToolStripMenuItem> _captureItems = new();
    private ToolStripMenuItem _openMainItem = null!;
    private ToolStripMenuItem _pinItem = null!;
    private ToolStripMenuItem _stopGroupItem = null!;
    private ToolStripMenuItem _autoStartItem = null!;

    private MainForm? _mainForm;
    private SettingsForm? _settingsForm;
    private string? _hotkeySignature;
    private bool _hotkeysSuspended;
    private bool _exiting;

    /// <summary>Creates the tray application.</summary>
    /// <param name="services">Application services.</param>
    /// <param name="startMinimized">True when started with --minimized or --capture.</param>
    /// <param name="startupCapture">A capture to run as soon as the message loop starts.</param>
    public TrayApplicationContext(AppServices services, bool startMinimized, CaptureMode? startupCapture)
    {
        _services = services;
        services.OpenSettings = ShowSettings;
        _invoker.CreateControl(); // a handle on the UI thread for marshalling (BeginInvoke)
        _ = _invoker.Handle;

        BuildMenu();
        _notifyIcon = new NotifyIcon
        {
            Icon = AppIcon.Get(SystemInformation.SmallIconSize),
            ContextMenuStrip = _menu,
            Text = "QuickShot",
            Visible = true,
        };
        _notifyIcon.MouseClick += OnTrayMouseClick;
        _notifyIcon.MouseDoubleClick += OnTrayMouseDoubleClick;
        _clickTimer.Interval = Math.Max(100, SystemInformation.DoubleClickTime);
        _clickTimer.Tick += OnClickTimerTick;

        try { ((Services.NotificationService)services.Notifications).Attach(_notifyIcon); }
        catch (Exception ex) { Log.Error("Attaching the notification service failed.", ex); }

        services.Settings.Changed += OnSettingsChanged;
        services.ActivationRequested += OnActivationRequested;
        services.GroupSave.Changed += (_, _) => Ui.Guard("Group save tooltip", UpdateTooltip);

        Ui.Guard("Register hotkeys", () => RegisterHotkeys(notifyFailures: true));
        Ui.Guard("Sync autostart", SyncAutoStart);
        UpdateTooltip();

        bool firstRun = false;
        Ui.Guard("First-run check", () =>
        {
            if (File.Exists(FirstRunMarker)) return;
            firstRun = true;
            File.WriteAllText(FirstRunMarker, DateTime.Now.ToString("o", CultureInfo.InvariantCulture));
        });

        // A manual launch shows the window; an autostart (--minimized) launch only when the user turned
        // "Start minimized to tray" off; a --capture launch never does. First run always introduces itself.
        bool showMain = startupCapture is null
                        && (!startMinimized || !services.Settings.Current.StartMinimized || firstRun);

        // Defer UI work until the message loop runs.
        _invoker.BeginInvoke(() =>
        {
            if (showMain) Ui.Guard("Show main window", ShowMainForm);
            if (firstRun) Ui.Guard("First-run balloon", ShowWelcome);
            if (startupCapture is { } mode) RunCapture(mode);
        });
    }

    // ------------------------------------------------------------------------------------------------
    // Menu
    // ------------------------------------------------------------------------------------------------

    private void BuildMenu()
    {
        ToolStripMenuItem Item(string text, Action action)
        {
            var item = new ToolStripMenuItem(text);
            item.Click += (_, _) => Ui.Guard(text, action);
            return item;
        }

        ToolStripMenuItem CaptureItem(string text, CaptureMode mode)
        {
            var item = Item(text, () => RunCapture(mode, fromMenu: true));
            _captureItems[mode] = item;
            return item;
        }

        var region = CaptureItem("Capture region", CaptureMode.Region);
        region.Font = new Font(region.Font, FontStyle.Bold);

        var delayed = new ToolStripMenuItem("Capture with delay");
        foreach (var seconds in new[] { 3, 5, 10 })
            delayed.DropDownItems.Add(Item($"{seconds} seconds", () => RunCapture(CaptureMode.Region, fromMenu: true, delay: seconds)));

        _pinItem = Item("Pin image from clipboard", PinFromClipboard);
        _stopGroupItem = Item("Stop group save", () => _services.GroupSave.Stop());
        _stopGroupItem.Visible = false;
        _openMainItem = Item("Open QuickShot", ShowMainForm);
        _autoStartItem = Item("Start with Windows", ToggleAutoStart);

        _menu.Items.AddRange(new ToolStripItem[]
        {
            region,
            CaptureItem("Capture window", CaptureMode.Window),
            CaptureItem("Capture full screen", CaptureMode.FullScreen),
            CaptureItem("Capture active monitor", CaptureMode.ActiveMonitor),
            CaptureItem("Repeat last region", CaptureMode.LastRegion),
            delayed,
            _stopGroupItem,
            new ToolStripSeparator(),
            Item("Open image in editor…", OpenImageFile),
            _pinItem,
            Item("Open screenshots folder", () => Ui.OpenFolder(_services.Settings.Current.SaveFolder)),
            _openMainItem,
            Item("Settings…", () => ShowSettings(SettingsTab.General)),
            new ToolStripSeparator(),
            _autoStartItem,
            new ToolStripSeparator(),
            Item("Exit", ExitThread),
        });
        _menu.Opening += (_, _) => Ui.Guard("Tray menu opening", UpdateMenuState);
    }

    private void UpdateMenuState()
    {
        var s = _services.Settings.Current;
        foreach (var (mode, item) in _captureItems)
            item.ShortcutKeyDisplayString = HotkeyAction.For(mode).DisplayText(s);
        _openMainItem.ShortcutKeyDisplayString = HotkeyAction.All.First(a => a.Mode is null).DisplayText(s);

        bool hasImage = false;
        try { hasImage = Clipboard.ContainsImage(); }
        catch (Exception ex) { Log.Warn("Reading the clipboard failed.", ex); }
        _pinItem.Visible = hasImage;

        var group = _services.GroupSave;
        _stopGroupItem.Visible = group.IsActive;
        if (group.IsActive)
        {
            _stopGroupItem.Text = $"Stop group save \u201C{Services.GroupSaveService.DisplayName(group.Folder!)}\u201D ({group.SavedCount})";
            _stopGroupItem.ToolTipText = group.Folder;
        }

        _autoStartItem.Checked = s.AutoStart;
    }

    private void PinFromClipboard()
    {
        using var image = Clipboard.GetImage();
        if (image is null)
        {
            _services.Notifications.Show("Nothing to pin", "The clipboard does not contain an image.", NotificationKind.Warning);
            return;
        }
        _services.Pins.Pin(image);
    }

    private void OpenImageFile()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Open image in QuickShot editor",
            Filter = Ui.ImageFileFilter,
            Multiselect = false,
        };
        var folder = _services.Settings.Current.SaveFolder;
        if (Directory.Exists(folder)) dialog.InitialDirectory = folder;
        var owner = _mainForm is { Visible: true } ? _mainForm : null;
        if (dialog.ShowDialog(owner) == DialogResult.OK) _services.Workflow.OpenFile(dialog.FileName);
    }

    private void ToggleAutoStart()
    {
        var s = _services.Settings.Current;
        s.AutoStart = !s.AutoStart;
        _services.Settings.Save();
        try
        {
            _services.AutoStart.SetEnabled(s.AutoStart);
        }
        catch (Exception ex)
        {
            Log.Error("Updating autostart failed.", ex);
            _services.Notifications.Show("Start with Windows", $"Could not update the startup entry: {ex.Message}", NotificationKind.Error);
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Tray clicks: single = region capture (after the double-click window), double = main window
    // ------------------------------------------------------------------------------------------------

    private void OnTrayMouseClick(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        _clickTimer.Stop();
        _clickTimer.Start();
    }

    private void OnTrayMouseDoubleClick(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        _clickTimer.Stop();
        Ui.Guard("Tray double-click", ShowMainForm);
    }

    private void OnClickTimerTick(object? sender, EventArgs e)
    {
        _clickTimer.Stop();
        RunCapture(CaptureMode.Region);
    }

    // ------------------------------------------------------------------------------------------------
    // Captures & windows
    // ------------------------------------------------------------------------------------------------

    private void RunCapture(CaptureMode mode, bool fromMenu = false, int? delay = null)
    {
        Ui.GuardAsync($"Capture {mode}", async () =>
        {
            if (fromMenu) await Task.Delay(150); // let the menu fade out so it isn't captured
            await _services.Workflow.RunAsync(mode, delay);
        });
    }

    /// <summary>Shows and activates the main window (creating it if needed).</summary>
    private void ShowMainForm()
    {
        if (_exiting) return;
        if (_mainForm is null || _mainForm.IsDisposed)
            _mainForm = new MainForm(_services, ShowSettings);
        Ui.ShowAndActivate(_mainForm);
    }

    /// <summary>Shows the settings window on the given tab (single instance).</summary>
    private void ShowSettings(SettingsTab tab)
    {
        if (_exiting) return;
        if (_invoker.InvokeRequired) { _invoker.BeginInvoke(() => ShowSettings(tab)); return; }
        if (_settingsForm is null || _settingsForm.IsDisposed)
        {
            _settingsForm = new SettingsForm(_services, tab, SetHotkeysSuspended);
            _settingsForm.FormClosed += (_, _) =>
            {
                var closed = _settingsForm;
                _settingsForm = null;
                closed?.Dispose();
            };
        }
        else
        {
            _settingsForm.SelectTab(tab);
        }
        Ui.ShowAndActivate(_settingsForm);
    }

    private void ShowWelcome()
    {
        var hotkey = HotkeyAction.For(CaptureMode.Region).DisplayText(_services.Settings.Current);
        _services.Notifications.Show("QuickShot is in the tray",
            string.IsNullOrEmpty(hotkey)
                ? "Click the tray icon to capture a region."
                : $"Press {hotkey} to capture, or click the tray icon.");
    }

    private void OnActivationRequested(object? sender, EventArgs e)
    {
        try
        {
            if (_exiting || _invoker.IsDisposed) return;
            _invoker.BeginInvoke(() => Ui.Guard("Activation request", ShowMainForm));
        }
        catch (Exception ex)
        {
            Log.Error("Handling an activation request failed.", ex);
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Hotkeys & settings
    // ------------------------------------------------------------------------------------------------

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        if (_invoker.InvokeRequired) { _invoker.BeginInvoke(() => OnSettingsChanged(sender, e)); return; }
        Ui.Guard("Settings changed", () =>
        {
            UpdateTooltip();
            if (Signature() != _hotkeySignature) RegisterHotkeys(notifyFailures: true);
        });
    }

    private string Signature()
    {
        var s = _services.Settings.Current;
        return string.Join("|", HotkeyAction.All.Select(a => a.Get(s)));
    }

    /// <summary>(Re)registers all global hotkeys from settings; optionally reports failures once.</summary>
    private void RegisterHotkeys(bool notifyFailures)
    {
        _hotkeySignature = Signature();
        _services.Hotkeys.UnregisterAll();
        if (_hotkeysSuspended || _exiting) return;

        var s = _services.Settings.Current;
        var failed = new List<string>();
        foreach (var action in HotkeyAction.All)
        {
            var text = action.Get(s);
            if (string.IsNullOrWhiteSpace(text)) continue;
            var binding = HotkeyBinding.Parse(text);
            if (binding is null || binding.IsEmpty)
            {
                failed.Add($"{text} (invalid)");
                continue;
            }
            Action callback = action.Mode is { } mode
                ? () => RunCapture(mode)
                : () => Ui.Guard("Hotkey: open main window", ShowMainForm);
            bool ok;
            try { ok = _services.Hotkeys.Register(action.Id, binding, callback); }
            catch (Exception ex) { Log.Error($"Registering {binding} failed.", ex); ok = false; }
            if (!ok) failed.Add(binding.ToString());
        }

        if (failed.Count > 0)
        {
            Log.Warn("Hotkeys not registered: " + string.Join(", ", failed));
            if (notifyFailures)
            {
                var list = string.Join(", ", failed);
                var verb = failed.Count == 1 ? "is" : "are";
                _services.Notifications.Show("Shortcut unavailable",
                    $"{list} {verb} used by another app; change it in Settings.",
                    NotificationKind.Warning, () => ShowSettings(SettingsTab.Hotkeys));
            }
        }
    }

    /// <summary>Temporarily releases the global hotkeys while the user records a new one.</summary>
    private void SetHotkeysSuspended(bool suspended)
    {
        if (_hotkeysSuspended == suspended) return;
        _hotkeysSuspended = suspended;
        if (suspended) _services.Hotkeys.UnregisterAll();
        else RegisterHotkeys(notifyFailures: Signature() != _hotkeySignature);
    }

    private void SyncAutoStart()
    {
        // Re-writing the entry also fixes the path if the executable was moved.
        bool wanted = _services.Settings.Current.AutoStart;
        if (wanted || _services.AutoStart.IsEnabled) _services.AutoStart.SetEnabled(wanted);
    }

    private void UpdateTooltip()
    {
        var hotkey = HotkeyAction.For(CaptureMode.Region).DisplayText(_services.Settings.Current);
        var name = AppPaths.AppNameWithVersion;
        var text = string.IsNullOrEmpty(hotkey) ? $"{name} — click to capture" : $"{name} — {hotkey} to capture";
        var group = _services.GroupSave;
        if (group.IsActive) text += $"\nGroup save: {Services.GroupSaveService.DisplayName(group.Folder!)} ({group.SavedCount})";
        _notifyIcon.Text = text.Length > 127 ? text[..127] : text;
    }

    // ------------------------------------------------------------------------------------------------
    // Shutdown
    // ------------------------------------------------------------------------------------------------

    /// <inheritdoc />
    protected override void ExitThreadCore()
    {
        if (_exiting) { base.ExitThreadCore(); return; }
        _exiting = true;
        Ui.Guard("Unregister hotkeys", () => _services.Hotkeys.UnregisterAll());
        _services.Settings.Changed -= OnSettingsChanged;
        _services.ActivationRequested -= OnActivationRequested;
        _clickTimer.Stop();

        Ui.Guard("Hide tray icon", () =>
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
        });
        Ui.Guard("Close windows", () =>
        {
            if (_mainForm is { IsDisposed: false })
            {
                _mainForm.AllowClose = true;
                _mainForm.Close();
                _mainForm.Dispose();
            }
            _settingsForm?.Close();
            foreach (var form in Application.OpenForms.Cast<Form>().ToList())
                if (!form.IsDisposed) form.Close();
        });
        base.ExitThreadCore();
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _clickTimer.Dispose();
            _menu.Dispose();
            _notifyIcon.Dispose();
            _invoker.Dispose();
        }
        base.Dispose(disposing);
    }
}
