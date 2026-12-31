using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using QuickShot.Core;

namespace QuickShot.UI;

/// <summary>
/// The settings dialog (General / Output / Hotkeys / Upload / About) with OK, Cancel and Apply.
/// Applying writes into <see cref="ISettingsService.Current"/>, saves (which re-registers the
/// hotkeys in the tray) and syncs the Windows autostart entry.
/// </summary>
public sealed class SettingsForm : Form
{
    private static readonly (UploadProviderKind Kind, string Title, string Description)[] Providers =
    {
        (UploadProviderKind.Litterbox, "Litterbox (litterbox.catbox.moe)", "Temporary host; the link expires after the time you choose below."),
        (UploadProviderKind.TmpFiles, "tmpfiles.org (recommended)", "Simple temporary host; files are deleted after about 60 minutes."),
        (UploadProviderKind.ZeroXZero, "0x0.st", "Uploads currently disabled by the host (Dec 2026); kept here in case it returns."),
    };
    private static readonly string[] LitterboxExpiries = { "1h", "12h", "24h", "72h" };

    private readonly AppServices _services;
    private readonly Action<bool>? _suspendHotkeys;
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly Button _ok = new() { Text = "OK", DialogResult = DialogResult.None };
    private readonly Button _cancel = new() { Text = "Cancel", DialogResult = DialogResult.Cancel };
    private readonly Button _apply = new() { Text = "Apply", Enabled = false };

    // General
    private readonly CheckBox _autoStart = Check("Start with Windows");
    private readonly CheckBox _startMinimized = Check("Start minimized to the tray");
    private readonly CheckBox _playSound = Check("Play a sound on capture");
    private readonly CheckBox _showNotifications = Check("Show notifications");
    private readonly CheckBox _includeCursor = Check("Include the mouse cursor in captures");
    private readonly CheckBox _showMagnifier = Check("Show the magnifier while selecting");
    private readonly ComboBox _clipboard = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    private readonly CheckBox _keepRecent = Check("Keep every screenshot in the temp folder for 7 days");
    private readonly CheckBox _showStrip = Check("Show them as small previews in the editor");
    private readonly CheckBox _singleEditor = Check("Use one editor window for all screenshots");
    private readonly NumericUpDown _delay = new() { Minimum = 0, Maximum = 60, Width = 60 };
    private readonly ComboBox _afterCapture = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };

    // Output
    private readonly TextBox _saveFolder = new() { Dock = DockStyle.Fill };
    private readonly TextBox _pattern = new() { Dock = DockStyle.Fill };
    private readonly Label _preview = new() { AutoSize = true, ForeColor = Theme.SubtleText };
    private readonly RadioButton _png = new() { Text = "PNG (lossless)", AutoSize = true };
    private readonly RadioButton _jpg = new() { Text = "JPG (smaller)", AutoSize = true };
    private readonly RadioButton _bmp = new() { Text = "BMP", AutoSize = true };
    private readonly TrackBar _quality = new() { Minimum = 10, Maximum = 100, TickFrequency = 10, SmallChange = 1, LargeChange = 5, Width = 220, AutoSize = false, Height = 32 };
    private readonly Label _qualityValue = new() { AutoSize = true, Margin = new Padding(4, 8, 0, 0) };
    private readonly CheckBox _openFolderAfterSave = Check("Open the folder after saving");

    // Hotkeys
    private readonly Dictionary<string, HotkeyBox> _hotkeyBoxes = new();
    private readonly Label _hotkeyError = new() { AutoSize = true, ForeColor = Theme.Error, MaximumSize = new Size(440, 0) };

    // Upload
    private readonly Dictionary<UploadProviderKind, RadioButton> _providers = new();
    private readonly ComboBox _expiry = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
    private readonly CheckBox _openLink = Check("Open the link in the browser after upload");

    // Translation
    private readonly ComboBox _trProvider = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 320 };
    private readonly Label _trProviderNote = Note(string.Empty);
    private readonly TextBox _trModel = new() { Dock = DockStyle.Fill };
    private readonly TextBox _trBaseUrl = new() { Dock = DockStyle.Fill };
    private readonly TextBox _trApiKey = new() { Dock = DockStyle.Fill, UseSystemPasswordChar = true };
    private readonly CheckBox _trShowKey = Check("Show API key");
    private readonly LinkLabel _trKeyLink = new() { AutoSize = true, Margin = new Padding(12, 4, 0, 0), LinkColor = Theme.Accent };
    private readonly Button _trTest = new() { Text = "Test connection", AutoSize = true };
    private readonly Label _trTestResult = new()
    {
        AutoSize = true,
        MaximumSize = new Size(450, 0),
        ForeColor = Theme.SubtleText,
        Margin = new Padding(0, 6, 0, 4),
    };
    private readonly Dictionary<TranslationProviderKind, TranslationProviderProfile> _trProfiles = new();
    private readonly Dictionary<TranslationProviderKind, string> _trKeys = new();
    private readonly TextBox _exaApiKey = new() { Dock = DockStyle.Fill, UseSystemPasswordChar = true, PlaceholderText = "Optional — for web-grounded Ask answers" };
    private readonly CheckBox _exaShowKey = Check("Show Exa key");
    private readonly LinkLabel _exaKeyLink = new() { AutoSize = true, Margin = new Padding(12, 4, 0, 0), LinkColor = Theme.Accent };
    private TranslationProviderKind _uiTranslationProvider = TranslationProviderKind.OpenRouter;
    private bool _trTesting;

    private bool _loading;
    private int _suspendCount;

    /// <summary>Creates the dialog.</summary>
    /// <param name="services">Application services.</param>
    /// <param name="tab">Initially selected tab.</param>
    /// <param name="suspendHotkeys">
    /// Called with true while a hotkey box has focus (so global hotkeys don't swallow the keys) and with
    /// false afterwards.
    /// </param>
    public SettingsForm(AppServices services, SettingsTab tab = SettingsTab.General, Action<bool>? suspendHotkeys = null)
    {
        _services = services;
        _suspendHotkeys = suspendHotkeys;

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font(Theme.FontName, 9F);
        Text = $"{AppPaths.AppNameWithVersion} Settings";
        Icon = AppIcon.Get();
        ClientSize = new Size(540, 520);
        MinimumSize = new Size(500, 460);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = true;
        BackColor = Theme.Background;

        _tabs.TabPages.Add(BuildGeneral());
        _tabs.TabPages.Add(BuildOutput());
        _tabs.TabPages.Add(BuildHotkeys());
        _tabs.TabPages.Add(BuildUpload());
        _tabs.TabPages.Add(BuildTranslation());
        _tabs.TabPages.Add(BuildAbout());

        Controls.Add(_tabs);
        Controls.Add(BuildButtons());
        AcceptButton = _ok;
        CancelButton = _cancel;
        ResumeLayout(true);

        LoadFromSettings();
        HookDirtyTracking(this);
        SelectTab(tab);
        _services.Settings.Changed += OnSettingsChanged;
    }

    /// <summary>Switches to the given tab.</summary>
    public void SelectTab(SettingsTab tab)
    {
        int index = (int)tab;
        if (index >= 0 && index < _tabs.TabPages.Count) _tabs.SelectedIndex = index;
    }

    // ------------------------------------------------------------------------------------------------
    // Layout helpers
    // ------------------------------------------------------------------------------------------------

    private static CheckBox Check(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(0, 4, 0, 4) };

    private static TableLayoutPanel NewPage(string title, out TabPage page)
    {
        page = new TabPage(title) { BackColor = Theme.Surface, UseVisualStyleBackColor = false };
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            AutoScroll = true,
            Padding = new Padding(12, 12, 12, 12),
            BackColor = Theme.Surface,
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        page.Controls.Add(table);
        return table;
    }

    private static void AddRow(TableLayoutPanel table, string? label, Control control)
    {
        int row = table.RowCount++;
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        if (label is null)
        {
            table.Controls.Add(control, 0, row);
            table.SetColumnSpan(control, 2);
        }
        else
        {
            table.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(0, 7, 12, 0) }, 0, row);
            table.Controls.Add(control, 1, row);
        }
    }

    private static Label Note(string text, Color? color = null) => new()
    {
        Text = text,
        AutoSize = true,
        ForeColor = color ?? Theme.SubtleText,
        MaximumSize = new Size(470, 0),
        Margin = new Padding(0, 2, 0, 8),
    };

    private static FlowLayoutPanel Row(params Control[] controls)
    {
        var flow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = Padding.Empty };
        flow.Controls.AddRange(controls);
        return flow;
    }

    private static Control Spacer(int height = 8) => new Panel { Height = height, Width = 1, Margin = Padding.Empty };

    // ------------------------------------------------------------------------------------------------
    // Tabs
    // ------------------------------------------------------------------------------------------------

    private TabPage BuildGeneral()
    {
        var t = NewPage("General", out var page);
        AddRow(t, null, _autoStart);
        AddRow(t, null, _startMinimized);
        AddRow(t, null, _playSound);
        AddRow(t, null, _showNotifications);
        AddRow(t, null, _includeCursor);
        AddRow(t, null, _showMagnifier);
        AddRow(t, null, Spacer());
        AddRow(t, "Default delay", Row(_delay, new Label { Text = "seconds", AutoSize = true, Margin = new Padding(6, 7, 0, 0) }));
        foreach (var choice in MainFormChoices.AfterCapture) _afterCapture.Items.Add(choice.Text);
        AddRow(t, "After capture", _afterCapture);
        foreach (var choice in MainFormChoices.Clipboard) _clipboard.Items.Add(choice.Text);
        AddRow(t, "Auto-copy", _clipboard);
        AddRow(t, null, Spacer());
        _keepRecent.CheckedChanged += (_, _) => _showStrip.Enabled = _keepRecent.Checked;
        AddRow(t, null, Row(_keepRecent, KeptFolderLink()));
        _showStrip.Margin = new Padding(18, 4, 0, 4);
        AddRow(t, null, _showStrip);
        AddRow(t, null, _singleEditor);
        return page;
    }

    private TabPage BuildOutput()
    {
        var t = NewPage("Output", out var page);

        var browse = new Button { Text = "Browse…", AutoSize = true, Margin = new Padding(6, 2, 0, 2) };
        browse.Click += (_, _) => Ui.Guard("Browse save folder", BrowseFolder);
        var open = new Button { Text = "Open", AutoSize = true, Margin = new Padding(6, 2, 0, 2) };
        open.Click += (_, _) => Ui.Guard("Open save folder", () => Ui.OpenFolder(_saveFolder.Text.Trim()));
        var folderRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, Margin = Padding.Empty };
        folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _saveFolder.Margin = new Padding(0, 3, 0, 3);
        folderRow.Controls.Add(_saveFolder, 0, 0);
        folderRow.Controls.Add(browse, 1, 0);
        folderRow.Controls.Add(open, 2, 0);
        AddRow(t, "Save folder", folderRow);

        _pattern.Margin = new Padding(0, 3, 0, 3);
        AddRow(t, "File name", _pattern);
        AddRow(t, "", Note("Tokens: {yyyy} {MM} {dd} {HH} {mm} {ss} {fff} {mode} {window} {process} {w} {h} {counter}"));
        _preview.Margin = new Padding(0, 0, 0, 10);
        AddRow(t, "Preview", _preview);
        _pattern.TextChanged += (_, _) => Ui.Guard("Pattern preview", UpdatePreview);

        _png.Margin = _jpg.Margin = _bmp.Margin = new Padding(0, 4, 14, 4);
        AddRow(t, "Format", Row(_png, _jpg, _bmp));
        foreach (var rb in new[] { _png, _jpg, _bmp })
            rb.CheckedChanged += (_, _) => Ui.Guard("Format change", () => { UpdatePreview(); UpdateQualityEnabled(); });

        _quality.ValueChanged += (_, _) => _qualityValue.Text = $"{_quality.Value}%";
        AddRow(t, "JPG quality", Row(_quality, _qualityValue));
        AddRow(t, null, Spacer(4));
        AddRow(t, null, _openFolderAfterSave);
        return page;
    }

    private TabPage BuildHotkeys()
    {
        var t = NewPage("Hotkeys", out var page);
        AddRow(t, null, Note("Click a box and press the new shortcut. Backspace clears it. PrintScreen and F-keys may be used alone."));
        foreach (var action in HotkeyAction.All)
        {
            var box = new HotkeyBox { Width = 220, Margin = new Padding(0, 4, 0, 4) };
            box.BindingChanged += (_, _) => Ui.Guard("Hotkey change", () => ValidateHotkeys());
            box.Enter += (_, _) => Ui.Guard("Suspend hotkeys", () => SetHotkeysSuspended(true));
            box.Leave += (_, _) => Ui.Guard("Resume hotkeys", () => SetHotkeysSuspended(false));
            var clear = new Button
            {
                Text = "×",
                Width = 28,
                Height = box.PreferredHeight + 2,
                Margin = new Padding(4, 3, 0, 3),
                FlatStyle = FlatStyle.Flat,
                TabStop = false,
                AccessibleName = $"Clear {action.DisplayName} shortcut",
            };
            clear.FlatAppearance.BorderColor = Theme.Border;
            clear.Click += (_, _) => Ui.Guard("Clear hotkey", () => box.Binding = HotkeyBinding.None);
            _hotkeyBoxes[action.Id] = box;
            AddRow(t, action.DisplayName, Row(box, clear));
        }
        AddRow(t, null, _hotkeyError);
        var reset = new Button { Text = "Reset to defaults", AutoSize = true, Margin = new Padding(0, 10, 0, 0) };
        reset.Click += (_, _) => Ui.Guard("Reset hotkeys", ResetHotkeys);
        AddRow(t, null, reset);
        return page;
    }

    private TabPage BuildUpload()
    {
        var t = NewPage("Upload", out var page);
        AddRow(t, null, Note("Used by \"Upload & copy temp link\". The image is uploaded anonymously and the link is copied."));
        foreach (var (kind, title, description) in Providers)
        {
            var rb = new RadioButton { Text = title, AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
            rb.CheckedChanged += (_, _) => Ui.Guard("Provider change", UpdateExpiryEnabled);
            _providers[kind] = rb;
            AddRow(t, null, rb);
            var desc = Note(description);
            desc.Margin = new Padding(18, 0, 0, 4);
            AddRow(t, null, desc);
        }
        _expiry.Items.AddRange(LitterboxExpiries.Select(e => (object)e).ToArray());
        AddRow(t, null, Spacer(4));
        AddRow(t, "Litterbox link expires after", _expiry);
        AddRow(t, null, _openLink);
        AddRow(t, null, Note("Anyone with the link can view the image until it expires.", Theme.Error));
        return page;
    }

    private TabPage BuildTranslation()
    {
        var t = NewPage("Translation", out var page);
        foreach (var info in TranslationProviders.All) _trProvider.Items.Add(info.DisplayName);
        _trProvider.SelectedIndexChanged += (_, _) => Ui.Guard("Translation provider change", OnTranslationProviderChanged);

        AddRow(t, "Provider", _trProvider);
        AddRow(t, null, _trProviderNote);
        AddRow(t, "Model", _trModel);
        AddRow(t, null, Note("Used by Translate, Explain and Ask. Choose a vision-capable model; the defaults are current at release and can be edited."));
        AddRow(t, "API key", _trApiKey);

        _trShowKey.Margin = new Padding(0, 4, 12, 4);
        _trShowKey.CheckedChanged += (_, _) => _trApiKey.UseSystemPasswordChar = !_trShowKey.Checked;
        _trKeyLink.LinkClicked += (_, _) => Ui.Guard("Open provider key page", OpenTranslationKeyPage);
        AddRow(t, null, Row(_trShowKey, _trKeyLink));

        AddRow(t, "Base URL", _trBaseUrl);
        AddRow(t, null, Note("Advanced: keep the provider default unless you use a proxy, gateway or self-hosted endpoint."));
        AddRow(t, null, Spacer(4));

        _trTest.Click += (_, _) => TestTranslation();
        AddRow(t, null, Row(_trTest));
        _trTestResult.Visible = false;
        AddRow(t, null, _trTestResult);

        AddRow(t, null, Spacer(10));
        AddRow(t, null, new Label
        {
            Text = "Web search for Ask (Exa)",
            AutoSize = true,
            Font = new Font(Theme.FontName, 9.5F, FontStyle.Bold),
            Margin = new Padding(0, 6, 0, 2),
        });
        AddRow(t, null, Note("Optional. Used only when \"Search the web with Exa\" is ticked in the Ask panel. " +
                             "The question and a few short search queries written from the image are sent to Exa; the screenshot itself stays with the AI provider."));
        AddRow(t, "Exa API key", _exaApiKey);
        _exaShowKey.Margin = new Padding(0, 4, 12, 4);
        _exaShowKey.CheckedChanged += (_, _) => _exaApiKey.UseSystemPasswordChar = !_exaShowKey.Checked;
        _exaKeyLink.Text = "Get an Exa API key";
        _exaKeyLink.LinkClicked += (_, _) => Ui.Guard("Open Exa key page",
            () => Ui.OpenUrl("https://dashboard.exa.ai/api-keys"));
        AddRow(t, null, Row(_exaShowKey, _exaKeyLink));
        AddRow(t, null, Note("Screenshots are sent to this provider only when you press Translate, Explain or Ask. " +
                             "API keys are encrypted with Windows DPAPI and stored locally; they are never written to settings.json."));
        return page;
    }

    private TabPage BuildAbout()
    {
        var t = NewPage("About", out var page);
        var version = AppPaths.Version;

        var icon = new PictureBox
        {
            Image = AppIcon.Get(new Size(48, 48)).ToBitmap(),
            SizeMode = PictureBoxSizeMode.Zoom,
            Size = new Size(48, 48),
            Margin = new Padding(0, 0, 12, 0),
        };
        var title = new Label { Text = $"QuickShot {version}", AutoSize = true, Font = new Font(Theme.FontName, 13F, FontStyle.Bold), Margin = new Padding(0, 4, 0, 0) };
        var subtitle = Note("Lightweight screenshot tool with editor, hotkeys, AI translation and temporary share links.");
        var head = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, RowCount = 2, Margin = new Padding(0, 0, 0, 10) };
        head.Controls.Add(icon, 0, 0);
        head.SetRowSpan(icon, 2);
        head.Controls.Add(title, 1, 0);
        head.Controls.Add(subtitle, 1, 1);
        AddRow(t, null, head);

        AddRow(t, "Data folder", FolderLink(AppPaths.DataDir));
        AddRow(t, "Log folder", FolderLink(AppPaths.LogDir));

        var help = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            Dock = DockStyle.Fill,
            Height = 110,
            BackColor = Theme.Background,
            Font = new Font("Consolas", 9F),
            Margin = new Padding(0, 10, 0, 0),
            Text = string.Join(Environment.NewLine,
                "QuickShot.exe [options]",
                "",
                "  --minimized         start in the tray (used by Start with Windows)",
                "  --capture <mode>    capture immediately; mode is one of",
                "                      region | window | fullscreen | monitor | last",
                "",
                "Running QuickShot again while it is open shows its window."),
        };
        AddRow(t, null, help);
        return page;
    }

    private static LinkLabel KeptFolderLink()
    {
        var link = new LinkLabel { Text = "Open folder", AutoSize = true, Margin = new Padding(8, 5, 0, 0), LinkColor = Theme.Accent };
        link.LinkClicked += (_, _) => Ui.Guard("Open captures folder", () => Ui.OpenFolder(AppPaths.CapturesDir));
        return link;
    }

    private static LinkLabel FolderLink(string folder)
    {
        var link = new LinkLabel { Text = folder, AutoSize = true, Margin = new Padding(0, 7, 0, 0), LinkColor = Theme.Accent, MaximumSize = new Size(380, 0) };
        link.LinkClicked += (_, _) => Ui.Guard("Open folder", () => Ui.OpenFolder(folder));
        return link;
    }

    private Control BuildButtons()
    {
        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            Padding = new Padding(8, 8, 8, 8),
            BackColor = Theme.Background,
        };
        foreach (var b in new[] { _apply, _cancel, _ok })
        {
            b.MinimumSize = new Size(84, 28);
            b.AutoSize = true;
            b.Margin = new Padding(6, 0, 0, 0);
        }
        _ok.Click += (_, _) => Ui.Guard("Settings OK", () => { if (ApplySettings()) Close(); });
        _apply.Click += (_, _) => Ui.Guard("Settings Apply", () => ApplySettings());
        _cancel.Click += (_, _) => Close();
        bar.Controls.Add(_apply);
        bar.Controls.Add(_cancel);
        bar.Controls.Add(_ok);
        return bar;
    }

    // ------------------------------------------------------------------------------------------------
    // Load / apply
    // ------------------------------------------------------------------------------------------------

    private void LoadFromSettings()
    {
        _loading = true;
        try
        {
            var s = _services.Settings.Current;
            _autoStart.Checked = s.AutoStart;
            _startMinimized.Checked = s.StartMinimized;
            _playSound.Checked = s.PlaySound;
            _showNotifications.Checked = s.ShowNotifications;
            _includeCursor.Checked = s.IncludeCursor;
            _showMagnifier.Checked = s.ShowMagnifier;
            _clipboard.SelectedIndex = Array.FindIndex(MainFormChoices.Clipboard, c => c.Value == s.ClipboardAfterCapture);
            _keepRecent.Checked = s.KeepRecentCaptures;
            _showStrip.Checked = s.ShowRecentStrip;
            _showStrip.Enabled = s.KeepRecentCaptures;
            _singleEditor.Checked = s.SingleEditorWindow;
            _delay.Value = Math.Clamp(s.CaptureDelaySeconds, (int)_delay.Minimum, (int)_delay.Maximum);
            _afterCapture.SelectedIndex = Array.FindIndex(MainFormChoices.AfterCapture, c => c.Value == s.AfterCapture);

            _saveFolder.Text = s.SaveFolder;
            _pattern.Text = s.FileNamePattern;
            _png.Checked = s.ImageFormat == ImageFormatKind.Png;
            _jpg.Checked = s.ImageFormat == ImageFormatKind.Jpeg;
            _bmp.Checked = s.ImageFormat == ImageFormatKind.Bmp;
            _quality.Value = Math.Clamp(s.JpegQuality, _quality.Minimum, _quality.Maximum);
            _qualityValue.Text = $"{_quality.Value}%";
            _openFolderAfterSave.Checked = s.OpenFolderAfterSave;

            foreach (var action in HotkeyAction.All)
                _hotkeyBoxes[action.Id].Binding = HotkeyBinding.Parse(action.Get(s)) ?? HotkeyBinding.None;

            foreach (var (kind, rb) in _providers) rb.Checked = kind == s.UploadProvider;
            _expiry.SelectedItem = LitterboxExpiries.Contains(s.LitterboxExpiry) ? s.LitterboxExpiry : "24h";
            _openLink.Checked = s.OpenLinkInBrowserAfterUpload;

            LoadTranslationSettings();
            UpdatePreview();
            UpdateQualityEnabled();
            UpdateExpiryEnabled();
            ValidateHotkeys();
        }
        finally
        {
            _loading = false;
        }
        _apply.Enabled = false;
    }

    /// <summary>Validates and writes the dialog into the settings. Returns false if something is invalid.</summary>
    private bool ApplySettings()
    {
        if (!ValidateHotkeys())
        {
            SelectTab(SettingsTab.Hotkeys);
            return false;
        }

        var folder = _saveFolder.Text.Trim();
        if (!IsValidFolder(folder))
        {
            SelectTab(SettingsTab.Output);
            MessageBox.Show(this, "Please choose a valid save folder (a full path such as C:\\Users\\you\\Pictures).",
                "QuickShot", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            _saveFolder.Focus();
            return false;
        }

        var pattern = _pattern.Text.Trim();
        if (pattern.Length == 0 || PreviewName(pattern).IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            SelectTab(SettingsTab.Output);
            MessageBox.Show(this, "The file name pattern is empty or contains characters that are not allowed in file names (\\ / : * ? \" < > |).",
                "QuickShot", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            _pattern.Focus();
            return false;
        }

        var s = _services.Settings.Current;
        s.AutoStart = _autoStart.Checked;
        s.StartMinimized = _startMinimized.Checked;
        s.PlaySound = _playSound.Checked;
        s.ShowNotifications = _showNotifications.Checked;
        s.IncludeCursor = _includeCursor.Checked;
        s.ShowMagnifier = _showMagnifier.Checked;
        if (_clipboard.SelectedIndex >= 0) s.ClipboardAfterCapture = MainFormChoices.Clipboard[_clipboard.SelectedIndex].Value;
        s.KeepRecentCaptures = _keepRecent.Checked;
        s.ShowRecentStrip = _showStrip.Checked;
        s.SingleEditorWindow = _singleEditor.Checked;
        s.CaptureDelaySeconds = (int)_delay.Value;
        if (_afterCapture.SelectedIndex >= 0) s.AfterCapture = MainFormChoices.AfterCapture[_afterCapture.SelectedIndex].Value;

        s.SaveFolder = folder;
        s.FileNamePattern = pattern;
        s.ImageFormat = _jpg.Checked ? ImageFormatKind.Jpeg : _bmp.Checked ? ImageFormatKind.Bmp : ImageFormatKind.Png;
        s.JpegQuality = _quality.Value;
        s.OpenFolderAfterSave = _openFolderAfterSave.Checked;

        foreach (var action in HotkeyAction.All)
            action.Set(s, _hotkeyBoxes[action.Id].Binding.ToString());

        s.UploadProvider = _providers.FirstOrDefault(p => p.Value.Checked).Key;
        s.LitterboxExpiry = _expiry.SelectedItem as string ?? "24h";
        s.OpenLinkInBrowserAfterUpload = _openLink.Checked;

        StoreTranslationUi(_uiTranslationProvider);
        s.TranslationProfiles ??= new();
        foreach (var info in TranslationProviders.All)
        {
            var profile = _trProfiles.TryGetValue(info.Kind, out var known) ? known : new TranslationProviderProfile();
            s.TranslationProfiles[info.Kind] = new TranslationProviderProfile
            {
                Model = string.IsNullOrWhiteSpace(profile.Model) ? info.DefaultModel : profile.Model.Trim(),
                BaseUrl = string.IsNullOrWhiteSpace(profile.BaseUrl) ? info.DefaultBaseUrl : profile.BaseUrl.Trim(),
            };
        }
        s.TranslationProvider = _uiTranslationProvider;
        try
        {
            _services.Translation.SaveApiKeys(_trKeys);
            _services.Translation.SaveExaApiKey(_exaApiKey.Text);
        }
        catch (Exception ex)
        {
            Log.Error("Saving the translation API keys failed.", ex);
            SelectTab(SettingsTab.Translation);
            MessageBox.Show(this, $"Could not save the API keys securely:\n{ex.Message}", "QuickShot",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        _loading = true; // ignore our own Changed notification
        try { _services.Settings.Save(); }
        finally { _loading = false; }

        try
        {
            _services.AutoStart.SetEnabled(s.AutoStart);
        }
        catch (Exception ex)
        {
            Log.Error("Updating autostart failed.", ex);
            MessageBox.Show(this, $"Could not update \"Start with Windows\":\n{ex.Message}", "QuickShot",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        _apply.Enabled = false;
        return true;
    }

    private static bool IsValidFolder(string folder)
    {
        if (folder.Length == 0 || !Path.IsPathFullyQualified(folder)) return false;
        try
        {
            _ = Path.GetFullPath(folder);
            return folder.IndexOfAny(Path.GetInvalidPathChars()) < 0;
        }
        catch
        {
            return false;
        }
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        // Reload if settings changed elsewhere (e.g. the main window's quick options) and the user
        // has no pending edits here.
        if (_loading || IsDisposed || _apply.Enabled) return;
        if (InvokeRequired) { if (IsHandleCreated) BeginInvoke(LoadFromSettings); return; }
        Ui.Guard("Reload settings", LoadFromSettings);
    }

    private void HookDirtyTracking(Control parent)
    {
        foreach (Control c in parent.Controls)
        {
            switch (c)
            {
                case HotkeyBox hk: hk.BindingChanged += MarkDirty; break;
                case CheckBox cb: cb.CheckedChanged += MarkDirty; break;
                case RadioButton rb: rb.CheckedChanged += MarkDirty; break;
                case ComboBox combo: combo.SelectedIndexChanged += MarkDirty; break;
                case NumericUpDown num: num.ValueChanged += MarkDirty; break;
                case TrackBar tb: tb.ValueChanged += MarkDirty; break;
                case TextBox tx when !tx.ReadOnly: tx.TextChanged += MarkDirty; break;
            }
            HookDirtyTracking(c);
        }
    }

    private void MarkDirty(object? sender, EventArgs e)
    {
        if (!_loading) _apply.Enabled = true;
    }

    // ------------------------------------------------------------------------------------------------
    // Output helpers
    // ------------------------------------------------------------------------------------------------

    private void BrowseFolder()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Choose where QuickShot saves screenshots",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
        };
        var current = _saveFolder.Text.Trim();
        if (Directory.Exists(current)) dialog.InitialDirectory = current;
        if (dialog.ShowDialog(this) == DialogResult.OK) _saveFolder.Text = dialog.SelectedPath;
    }

    private string SelectedExtension => _jpg.Checked ? ".jpg" : _bmp.Checked ? ".bmp" : ".png";

    /// <summary>Local preview of the file name pattern (mirrors the documented tokens).</summary>
    private string PreviewName(string pattern)
    {
        var now = DateTime.Now;
        var counter = _services.Settings.Current.Counter;
        return Regex.Replace(pattern, @"\{(\w+)\}", m => m.Groups[1].Value switch
        {
            "yyyy" or "yy" or "MM" or "dd" or "HH" or "hh" or "mm" or "ss" or "fff" =>
                now.ToString(m.Groups[1].Value, CultureInfo.InvariantCulture),
            "mode" => "Region",
            "window" => "Untitled - Notepad",
            "process" => "notepad",
            "w" => "1920",
            "h" => "1080",
            "counter" => counter.ToString(CultureInfo.InvariantCulture),
            _ => m.Value,
        });
    }

    private void UpdatePreview()
    {
        var pattern = _pattern.Text.Trim();
        if (pattern.Length == 0)
        {
            _preview.Text = "Enter a file name pattern.";
            _preview.ForeColor = Theme.Error;
            return;
        }
        var name = PreviewName(pattern);
        bool invalid = name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0;
        _preview.Text = invalid ? name + SelectedExtension + "   (contains characters not allowed in file names)" : name + SelectedExtension;
        _preview.ForeColor = invalid ? Theme.Error : Theme.SubtleText;
    }

    private void UpdateQualityEnabled() => _quality.Enabled = _qualityValue.Enabled = _jpg.Checked;

    private void UpdateExpiryEnabled() =>
        _expiry.Enabled = _providers.TryGetValue(UploadProviderKind.Litterbox, out var rb) && rb.Checked;

    // ------------------------------------------------------------------------------------------------
    // Translation helpers
    // ------------------------------------------------------------------------------------------------

    private void LoadTranslationSettings()
    {
        _trProfiles.Clear();
        _trKeys.Clear();
        var s = _services.Settings.Current;
        foreach (var info in TranslationProviders.All)
        {
            s.TranslationProfiles.TryGetValue(info.Kind, out var stored);
            _trProfiles[info.Kind] = new TranslationProviderProfile
            {
                Model = string.IsNullOrWhiteSpace(stored?.Model) ? info.DefaultModel : stored!.Model.Trim(),
                BaseUrl = string.IsNullOrWhiteSpace(stored?.BaseUrl) ? info.DefaultBaseUrl : stored!.BaseUrl.Trim(),
            };
            _trKeys[info.Kind] = _services.Translation.GetApiKey(info.Kind);
        }
        _exaApiKey.Text = _services.Translation.GetExaApiKey();
        _exaShowKey.Checked = false;
        _exaApiKey.UseSystemPasswordChar = true;

        _uiTranslationProvider = TranslationProviders.IndexOf(s.TranslationProvider) >= 0
            ? s.TranslationProvider
            : TranslationProviderKind.OpenRouter;
        _trProvider.SelectedIndex = TranslationProviders.IndexOf(_uiTranslationProvider);
        LoadTranslationUi();
        _trTestResult.Text = string.Empty;
        _trTestResult.Visible = false;
    }

    private void OnTranslationProviderChanged()
    {
        if (_loading || _trTesting) return;
        int index = _trProvider.SelectedIndex;
        if (index < 0 || index >= TranslationProviders.All.Count) return;
        var next = TranslationProviders.All[index].Kind;
        if (next == _uiTranslationProvider) return;

        StoreTranslationUi(_uiTranslationProvider);
        _uiTranslationProvider = next;
        LoadTranslationUi();
        _trTestResult.Text = string.Empty;
        _trTestResult.Visible = false;
    }

    private void LoadTranslationUi()
    {
        var info = TranslationProviders.Get(_uiTranslationProvider);
        _trProfiles.TryGetValue(_uiTranslationProvider, out var profile);
        _trModel.Text = string.IsNullOrWhiteSpace(profile?.Model) ? info.DefaultModel : profile!.Model;
        _trBaseUrl.Text = string.IsNullOrWhiteSpace(profile?.BaseUrl) ? info.DefaultBaseUrl : profile!.BaseUrl;
        _trApiKey.Text = _trKeys.TryGetValue(_uiTranslationProvider, out var key) ? key : string.Empty;
        _trProviderNote.Text = info.Description;
        _trApiKey.PlaceholderText = info.RequiresApiKey ? "Required" : "Optional";
        _trKeyLink.Text = info.KeyLinkText;
        _trKeyLink.Tag = info.KeyUrl;
        _trKeyLink.Visible = !string.IsNullOrWhiteSpace(info.KeyUrl);
        _trShowKey.Checked = false;
        _trApiKey.UseSystemPasswordChar = true;
    }

    private void StoreTranslationUi(TranslationProviderKind provider)
    {
        if (!_trProfiles.TryGetValue(provider, out var profile))
        {
            profile = new TranslationProviderProfile();
            _trProfiles[provider] = profile;
        }
        profile.Model = _trModel.Text.Trim();
        profile.BaseUrl = _trBaseUrl.Text.Trim();
        _trKeys[provider] = _trApiKey.Text.Trim();
    }

    private void SetTranslationInputsEnabled(bool enabled)
    {
        _trProvider.Enabled = _trModel.Enabled = _trBaseUrl.Enabled = _trApiKey.Enabled =
            _trShowKey.Enabled = _trKeyLink.Enabled = _trTest.Enabled = enabled;
    }

    private void OpenTranslationKeyPage()
    {
        if (_trKeyLink.Tag is string url && Uri.TryCreate(url, UriKind.Absolute, out _)) Ui.OpenUrl(url);
    }

    private async void TestTranslation()
    {
        if (_trTesting) return;
        StoreTranslationUi(_uiTranslationProvider);
        var provider = _uiTranslationProvider;
        var profile = _trProfiles[provider];
        var info = TranslationProviders.Get(provider);
        _trTesting = true;
        SetTranslationInputsEnabled(false);
        _trTestResult.Visible = true;
        _trTestResult.ForeColor = Theme.SubtleText;
        _trTestResult.Text = $"Testing {info.DisplayName} with a tiny generated image…";
        try
        {
            var result = await _services.Translation.TestAsync(provider, profile.BaseUrl, profile.Model, _trKeys[provider]);
            if (IsDisposed) return;
            if (result.Success)
            {
                string translated = string.Join(' ', (result.TranslatedText ?? string.Empty)
                    .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                if (translated.Length > 160) translated = translated[..160] + "…";
                _trTestResult.ForeColor = Color.FromArgb(0x2E, 0x7D, 0x32);
                _trTestResult.Text = translated.Length > 0
                    ? $"✓ Connected. The test image translated to: {translated}"
                    : "✓ Connected, but no text was returned. The model may not support images.";
            }
            else
            {
                _trTestResult.ForeColor = Theme.Error;
                _trTestResult.Text = "⚠ " + (result.Error ?? "The translation test failed.");
            }
        }
        catch (Exception ex)
        {
            Log.Error("Translating the test image failed.", ex);
            if (!IsDisposed)
            {
                _trTestResult.ForeColor = Theme.Error;
                _trTestResult.Text = "⚠ " + ex.Message;
            }
        }
        finally
        {
            _trTesting = false;
            if (!IsDisposed) SetTranslationInputsEnabled(true);
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Hotkey helpers
    // ------------------------------------------------------------------------------------------------

    private bool ValidateHotkeys()
    {
        var problems = HotkeyAction.All
            .Select(a => (Action: a, Binding: _hotkeyBoxes[a.Id].Binding))
            .Where(x => !x.Binding.IsEmpty)
            .GroupBy(x => x.Binding)
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key} is used by both {string.Join(" and ", g.Select(x => x.Action.DisplayName.ToLowerInvariant()))}.")
            .ToList();

        foreach (var box in _hotkeyBoxes.Values) box.BackColor = SystemColors.Window;
        foreach (var action in HotkeyAction.All)
        {
            var b = _hotkeyBoxes[action.Id].Binding;
            if (!b.IsEmpty && HotkeyAction.All.Count(a => _hotkeyBoxes[a.Id].Binding == b) > 1)
                _hotkeyBoxes[action.Id].BackColor = Color.FromArgb(0xFF, 0xEB, 0xEE);
        }

        _hotkeyError.Text = string.Join(Environment.NewLine, problems);
        _hotkeyError.Visible = problems.Count > 0;
        return problems.Count == 0;
    }

    private void ResetHotkeys()
    {
        var defaults = new AppSettings();
        foreach (var action in HotkeyAction.All)
            _hotkeyBoxes[action.Id].Binding = HotkeyBinding.Parse(action.Get(defaults)) ?? HotkeyBinding.None;
    }

    private void SetHotkeysSuspended(bool suspended)
    {
        if (_suspendHotkeys is null) return;
        if (suspended)
        {
            if (_suspendCount++ == 0) _suspendHotkeys(true);
        }
        else if (_suspendCount > 0 && --_suspendCount == 0)
        {
            _suspendHotkeys(false);
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Lifetime
    // ------------------------------------------------------------------------------------------------

    /// <inheritdoc />
    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        if (_suspendCount > 0)
        {
            _suspendCount = 1;
            Ui.Guard("Resume hotkeys", () => SetHotkeysSuspended(false));
        }
        base.OnFormClosed(e);
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing) _services.Settings.Changed -= OnSettingsChanged;
        base.Dispose(disposing);
    }
}

/// <summary>Shared after-capture choices for the main window and the settings dialog.</summary>
internal static class MainFormChoices
{
    public static readonly (AfterCaptureBehavior Value, string Text)[] AfterCapture =
    {
        (AfterCaptureBehavior.OpenEditor, "Open editor (ask to save / get link)"),
        (AfterCaptureBehavior.AutoSaveAndCopy, "Save + copy automatically"),
        (AfterCaptureBehavior.CopyToClipboard, "Copy to clipboard only"),
        (AfterCaptureBehavior.UploadAndCopyLink, "Upload & copy temp link"),
    };

    public static readonly (CaptureClipboard Value, string Text)[] Clipboard =
    {
        (CaptureClipboard.Off, "Nothing"),
        (CaptureClipboard.Image, "The image"),
        (CaptureClipboard.TempFile, "A temp file and its path"),
    };
}
