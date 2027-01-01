using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.Text;
using QuickShot.Core;
using QuickShot.Services;
using QuickShot.UI;

namespace QuickShot.Editor;

/// <summary>
/// The post-capture window: one click / one key to Save, Copy, get a temporary link, copy a temp file,
/// pin, OCR or translate the screenshot, plus a compact annotation toolbar. Can hold several screenshots, one of
/// them open; owns (and disposes) their bitmaps.
/// </summary>
public sealed class EditorForm : Form
{
    private static readonly (Color Color, string Name)[] QuickColors =
    {
        (Color.FromArgb(0xE5, 0x39, 0x35), "Red"), (Color.FromArgb(0xFB, 0x8C, 0x00), "Orange"),
        (Color.FromArgb(0xFD, 0xD8, 0x35), "Yellow"), (Color.FromArgb(0x43, 0xA0, 0x47), "Green"),
        (Color.FromArgb(0x1E, 0x88, 0xE5), "Blue"), (Color.FromArgb(0x8E, 0x24, 0xAA), "Purple"),
        (Color.FromArgb(0x21, 0x21, 0x21), "Black"), (Color.FromArgb(0xFF, 0xFF, 0xFF), "White"),
    };

    private static readonly (ToolKind Kind, Keys Key, string Name)[] ToolDefs =
    {
        (ToolKind.Select, Keys.V, "Select / move"), (ToolKind.Rectangle, Keys.R, "Rectangle"),
        (ToolKind.Box, Keys.B, "Highlight box"), (ToolKind.Ellipse, Keys.E, "Ellipse"),
        (ToolKind.Line, Keys.L, "Line"), (ToolKind.Arrow, Keys.A, "Arrow"), (ToolKind.Pen, Keys.P, "Pen"),
        (ToolKind.Highlighter, Keys.H, "Highlighter"), (ToolKind.Text, Keys.T, "Text"),
        (ToolKind.Step, Keys.N, "Numbered step"), (ToolKind.Blur, Keys.U, "Blur"),
        (ToolKind.Pixelate, Keys.X, "Pixelate"), (ToolKind.Crop, Keys.C, "Crop (Enter applies, Esc cancels)"),
    };

    /// <summary>Session-wide "Keep open" toggle (not persisted).</summary>
    private static bool s_keepOpen;

    private readonly AppServices _services;
    private readonly List<Session> _sessions = new();
    private Session _session;
    private readonly EditorCanvas _canvas;
    private readonly ToolTip _tips = new() { InitialDelay = 400, ReshowDelay = 100, AutoPopDelay = 8000 };

    // Action bar
    private readonly FlowLayoutPanel _actionBar;
    private readonly EditorButton _btnSave, _btnSaveAs, _btnGroup, _btnCopy, _btnLink, _btnTemp, _btnPin, _btnOcr, _btnTranslate, _btnExplain, _btnAsk, _btnDiscard;
    private readonly SegmentedToggle _fmtToggle;
    private readonly ComboBox _cmbQuality;
    private readonly CheckBox _chkKeepOpen;

    // Link panel
    private readonly FlowLayoutPanel _linkPanel;
    private readonly ProgressBar _progress;
    private readonly Label _lblLinkState, _lblExpires;
    private readonly TextBox _txtLink;
    private readonly EditorButton _btnLinkCopy, _btnLinkOpen, _btnRetry, _btnCancelUpload, _btnHideLink;

    // Translation panel
    private readonly TableLayoutPanel _translatePanel, _translateBody;
    private readonly Label _lblTranslateState, _lblTranslateError, _lblOriginal, _lblEnglish;
    private readonly ProgressBar _translateProgress;
    private readonly FlowLayoutPanel _translateButtons;
    private readonly TextBox _txtTranslation, _txtOriginal;
    private readonly EditorButton _btnTranslateCopy, _btnTranslateShowOriginal, _btnTranslateSettings;
    private readonly EditorButton _btnTranslateRetry, _btnTranslateCancel, _btnTranslateHide;

    // Ask input (shares the result panel above with Translate and Explain)
    private readonly TableLayoutPanel _askInput;
    private readonly TextBox _txtQuestion;
    private readonly CheckBox _chkExa;
    private readonly LinkLabel _lnkExaSetup;
    private readonly EditorButton _btnAskSend;
    private readonly Label _lblSources;
    private readonly FlowLayoutPanel _sourcesFlow;

    // Annotation toolbar
    private readonly FlowLayoutPanel _toolBar;
    private readonly Dictionary<ToolKind, EditorButton> _toolButtons = new();
    private readonly List<ColorSwatch> _swatches = new();
    private readonly EditorButton _btnMoreColor, _btnUndo, _btnRedo, _btnDelete;
    private readonly NumericUpDown _numWidth;

    // Status bar
    private readonly StatusStrip _status;
    private readonly ToolStripStatusLabel _stDims, _stZoom, _stFormat, _stHint, _stLast;

    private bool _closeConfirmed;
    private bool _ocrBusy;
    private bool _suppressStyleCommands;
    private CancellationTokenSource? _uploadCts;
    private CancellationTokenSource? _translateCts;
    private AiTask _lastAiTask = AiTask.Translate;
    private string _lastAskQuestion = string.Empty;
    private bool _lastAskUseExa;
    private IReadOnlyList<AskSource> _lastAskSources = Array.Empty<AskSource>();
    private string? _lastTarget;
    private bool _lastIsUrl;
    private int _placedDpi;
    private readonly bool _isCapture;
    private readonly RecentStrip _strip;
    private readonly Panel _side;
    private readonly EditorButton _btnSaveAll, _btnClearAll;
    private bool _savingAll;
    /// <summary>Runs shortly after an edit, so several quick edits are copied once.</summary>
    private readonly System.Windows.Forms.Timer _autoCopy = new() { Interval = 400 };

    private enum AiTask { Translate, Explain, Ask }

    /// <summary>One screenshot held by this window, with its annotations and undo history.</summary>
    private sealed class Session
    {
        public Session(Bitmap image, CaptureInfo info, RecentCapture? kept)
        {
            Doc = new EditorDocument(image);
            Info = info;
            Kept = kept;
        }

        public EditorDocument Doc { get; }
        public CaptureInfo Info { get; }
        /// <summary>Its entry in the recent list, or null when it is not kept.</summary>
        public RecentCapture? Kept { get; }
        /// <summary>Changed since the last save, copy or upload.</summary>
        public bool Dirty { get; set; }
        /// <summary>The temp file auto-copy wrote for the edited version; later edits replace it.</summary>
        public string? EditedTempFile { get; set; }
        public bool HasUnsavedEdits => Dirty && Doc.History.CanUndo;
        /// <summary>Untouched and on disk, so it can be read again when the user comes back to it.</summary>
        public bool CanReload => Kept is { IsStored: true } && !Doc.History.CanUndo && !Doc.History.CanRedo;
    }

    private EditorDocument Doc => _session.Doc;
    private CaptureInfo Info => _session.Info;

    /// <summary>Creates the editor. Takes ownership of <paramref name="image"/>.</summary>
    /// <param name="services">Application services.</param>
    /// <param name="image">The screenshot.</param>
    /// <param name="info">Its metadata.</param>
    /// <param name="kept">Its entry in the recent list, or null.</param>
    /// <param name="isCapture">False for an image file opened by the user: it gets a window without previews.</param>
    public EditorForm(AppServices services, Bitmap image, CaptureInfo info, RecentCapture? kept = null, bool isCapture = false)
    {
        _services = services;
        _isCapture = isCapture;
        _session = NewSession(image, info, kept);

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9F);
        Icon = AppIcon.Get();
        Text = AppPaths.AppNameWithVersion;
        BackColor = EditorTheme.Bar;
        KeyPreview = true;
        StartPosition = FormStartPosition.Manual;
        MinimumSize = new Size(560, 380);
        ShowInTaskbar = true;

        var settings = services.Settings.Current;

        // ------------------------------------------------------------ canvas
        _canvas = new EditorCanvas(Doc)
        {
            Dock = DockStyle.Fill,
            CurrentColor = Color.FromArgb(settings.EditorColorArgb | unchecked((int)0xFF000000)),
            StrokeWidth = Math.Clamp(settings.EditorStrokeWidth, 1, 20),
        };
        _canvas.ZoomChanged += (_, _) => UpdateStatus();
        _autoCopy.Tick += (_, _) =>
        {
            if (MouseButtons == MouseButtons.None) FlushAutoCopy(); // not in the middle of drawing the next one
        };
        _canvas.SelectionChanged += (_, _) => UpdateCommandStates();
        _canvas.StatusHint += hint => _stHint!.Text = hint ?? string.Empty;
        _canvas.DragOutRequested += (_, _) => RunAction("Drag out", DoDragOut);
        _strip = new RecentStrip { Dock = DockStyle.Fill, HasUnsavedEdits = HasUnsavedEdits };
        _strip.Picked += item => RunAction("Open screenshot", () => OpenKept(item));
        _strip.DeleteClicked += item => RunAction("Delete screenshot", () => AskDeleteKept(item));
        _btnSaveAll = NewButton("Save all", "\uE74E", "Save all these screenshots, with their annotations, into one folder",
            (_, _) => RunAction("Save all", AskSaveAll));
        _btnClearAll = NewButton("Clear all", "\uE74D", "Delete all kept screenshots from the temp folder", (_, _) => RunAction("Clear all", AskClearAll));
        var sideButtons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, BackColor = EditorTheme.Bar2, Padding = new Padding(4, 4, 0, 4),
        };
        sideButtons.Controls.AddRange(new Control[] { _btnSaveAll, _btnClearAll });
        sideButtons.Paint += (_, e) =>
        {
            using var line = new Pen(EditorTheme.Border);
            e.Graphics.DrawLine(line, 0, 0, sideButtons.Width, 0);
            e.Graphics.DrawLine(line, 0, 0, 0, sideButtons.Height);
        };
        _side = new Panel { Dock = DockStyle.Right, Width = 110, Visible = false };
        _side.Controls.Add(_strip);
        _side.Controls.Add(sideButtons);

        // ------------------------------------------------------------ action bar
        _actionBar = NewBar(EditorTheme.Bar, new Padding(8, 6, 8, 4));

        _btnSave = NewButton("Save", "", "Save to the default folder and close (Enter / Ctrl+S)", (_, _) => RunAction("Save", DoSave));
        _btnSave.Primary = true;
        _btnSave.Font = new Font("Segoe UI Semibold", 9.75F);

        _fmtToggle = new SegmentedToggle("PNG", "JPG");
        _tips.SetToolTip(_fmtToggle, "File format used by Save, temp file and temp link");
        _fmtToggle.SelectedIndex = FormatIndex(settings.ImageFormat);
        _fmtToggle.SelectedIndexChanged += (_, _) => OnFormatChanged();

        _cmbQuality = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 58, Margin = new Padding(2, 7, 2, 0), TabStop = false };
        foreach (var q in new[] { 100, 95, 90, 80, 70 }) _cmbQuality.Items.Add(q.ToString());
        if (!_cmbQuality.Items.Contains(settings.JpegQuality.ToString())) _cmbQuality.Items.Add(settings.JpegQuality.ToString());
        _cmbQuality.SelectedItem = settings.JpegQuality.ToString();
        _cmbQuality.SelectionChangeCommitted += (_, _) => OnQualityChanged();
        _tips.SetToolTip(_cmbQuality, "JPEG quality");

        _btnSaveAs = NewButton("Save As…", "", "Choose file name and format (Ctrl+Shift+S)", (_, _) => RunAction("Save As", DoSaveAs));
        _btnGroup = NewButton("Group save", "\uE8F4", "", (_, _) => RunAction("Group save", DoGroupToggle));
        _btnCopy = NewButton("Copy", "", "Copy the image and close (Ctrl+C)", (_, _) => RunAction("Copy", DoCopy));
        _btnLink = NewButton("Get temp link", "", "Upload to a temporary host and copy the link (Ctrl+U)", (_, _) => DoUpload());
        _btnTemp = NewButton("Temp file", "", "Save to a temp file and copy its path + the file (Ctrl+T)", (_, _) => RunAction("Copy temp file", DoTempFile));
        _btnPin = NewButton("Pin", "", "Pin on screen, always on top (Ctrl+P)", (_, _) => RunAction("Pin", DoPin));
        _btnOcr = NewButton("Text", "", "Recognise text (OCR) and copy it (Ctrl+O)", (_, _) => DoOcr());
        _btnOcr.Visible = SafeOcrAvailable();
        _btnTranslate = NewButton("Translate", "\uE774",
            "Read and translate the screenshot text into English (Ctrl+Shift+O). " +
            "Sends this image to your selected AI provider.", (_, _) => DoTranslate());
        _btnExplain = NewButton("Explain", "\uE890",
            "Explain what the image is about and what is in it (Ctrl+Shift+E). " +
            "Sends this image to your selected AI provider.", (_, _) => DoExplain());
        _btnAsk = NewButton("Ask", "\uE8BD",
            "Ask a question about this image (Ctrl+Shift+A). " +
            "Turn on Exa web search to ground the answer in outside facts.", (_, _) => DoAsk());

        _chkKeepOpen = new CheckBox
        {
            Text = "Keep open", AutoSize = true, Checked = s_keepOpen, TabStop = false,
            Margin = new Padding(10, 9, 4, 0), ForeColor = EditorTheme.TextDim,
        };
        _chkKeepOpen.CheckedChanged += (_, _) => { s_keepOpen = _chkKeepOpen.Checked; _canvas.Focus(); };
        _tips.SetToolTip(_chkKeepOpen, "Keep the editor open after Save / Copy (this session)");

        _btnDiscard = NewButton("Discard", "", "Close without saving (Esc)", (_, _) => Discard());

        _actionBar.Controls.AddRange(new Control[]
        {
            _btnSave, _fmtToggle, _cmbQuality, _btnSaveAs, _btnGroup, Separator(), _btnCopy, _btnLink, _btnTemp, _btnPin, _btnOcr, _btnTranslate, _btnExplain, _btnAsk,
            Separator(), _chkKeepOpen, _btnDiscard,
        });

        // ------------------------------------------------------------ link panel
        _linkPanel = NewBar(EditorTheme.LinkPanel, new Padding(8, 3, 8, 3));
        _linkPanel.Visible = false;
        _progress = new ProgressBar { Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 25, Size = new Size(110, 8), Margin = new Padding(4, 14, 6, 0) };
        _lblLinkState = NewLabel("", EditorTheme.Text);
        _txtLink = new TextBox { ReadOnly = true, Width = 380, Margin = new Padding(4, 7, 4, 0), BackColor = Color.White, TabStop = false };
        _btnLinkCopy = NewButton("Copy", "", "Copy the link", (_, _) => RunAction("Copy link", () =>
        {
            if (_txtLink.Text.Length == 0) return;
            ClipboardText(_txtLink.Text);
            _lblLinkState.Text = "Link copied ✓";
        }));
        _btnLinkOpen = NewButton("Open", "", "Open the link in the browser", (_, _) => RunAction("Open link", () => OpenUrl(_txtLink.Text)));
        _btnRetry = NewButton("Retry", "", "Try the upload again", (_, _) => DoUpload());
        _btnCancelUpload = NewButton("Cancel", "", "Cancel the upload", (_, _) => _uploadCts?.Cancel());
        _lblExpires = NewLabel("", EditorTheme.TextDim);
        _btnHideLink = NewButton("", "", "Hide", (_, _) => _linkPanel.Visible = false);
        _btnHideLink.IconOnly = true;
        _linkPanel.Controls.AddRange(new Control[]
        {
            _progress, _lblLinkState, _txtLink, _btnLinkCopy, _btnLinkOpen, _btnRetry, _btnCancelUpload, _lblExpires, _btnHideLink,
        });

        // ------------------------------------------------------------ translation panel
        _translatePanel = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = EditorTheme.TranslatePanel,
            Padding = new Padding(8, 4, 8, 6),
            Margin = Padding.Empty,
            Visible = false,
        };
        _translatePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _translatePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _translatePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _translatePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _translatePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _translateProgress = new ProgressBar
        {
            Style = ProgressBarStyle.Marquee,
            MarqueeAnimationSpeed = 25,
            Size = new Size(80, 8),
            Margin = new Padding(0, 10, 8, 0),
            Visible = false,
        };
        _lblTranslateState = new Label
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = EditorTheme.Text,
            UseMnemonic = false,
            Margin = new Padding(0, 0, 10, 0),
            Text = "Read the screenshot and translate all text into English.",
        };
        var statusLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
            BackColor = Color.Transparent,
        };
        statusLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        statusLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        statusLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        statusLayout.Controls.Add(_translateProgress, 0, 0);
        statusLayout.Controls.Add(_lblTranslateState, 1, 0);

        _btnTranslateCopy = NewButton("Copy English", "\uE8C8", "Copy the English translation", (_, _) => CopyTranslation());
        _btnTranslateShowOriginal = NewButton("Show original", "\uE8A5", "Show or hide the transcribed original text", (_, _) => ToggleOriginalText());
        _btnTranslateSettings = NewButton("Settings", "\uE713", "Change the translation provider or API key",
            (_, _) => RunAction("Open translation settings", () => _services.OpenSettings?.Invoke(SettingsTab.Translation)));
        _btnTranslateRetry = NewButton("Retry", "\uE72C", "Run the last AI action again", (_, _) => RetryAiTask());
        _btnTranslateCancel = NewButton("Cancel", "\uE711", "Cancel the AI request", (_, _) => _translateCts?.Cancel());
        _btnTranslateHide = NewButton("Hide", "\uE89F", "Hide the result panel", (_, _) => HideTranslationPanel());
        _btnTranslateCopy.Visible = _btnTranslateShowOriginal.Visible = _btnTranslateSettings.Visible = false;
        _btnTranslateRetry.Visible = _btnTranslateCancel.Visible = false;

        _translateButtons = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            FlowDirection = FlowDirection.RightToLeft,
            Margin = Padding.Empty,
            BackColor = Color.Transparent,
        };
        _translateButtons.Controls.AddRange(new Control[]
        {
            _btnTranslateHide, _btnTranslateCancel, _btnTranslateRetry, _btnTranslateSettings,
            _btnTranslateShowOriginal, _btnTranslateCopy,
        });

        var translateHeader = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
            BackColor = Color.Transparent,
        };
        translateHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        translateHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        translateHeader.Controls.Add(statusLayout, 0, 0);
        translateHeader.Controls.Add(_translateButtons, 1, 0);

        _lblTranslateError = new Label
        {
            AutoSize = true,
            Visible = false,
            ForeColor = EditorTheme.Error,
            UseMnemonic = false,
            Margin = new Padding(0, 2, 0, 2),
            MaximumSize = new Size(760, 0),
        };

        // ------------------------------------------------------------ Ask input
        _txtQuestion = new TextBox
        {
            Multiline = true,
            AcceptsReturn = true,
            WordWrap = true,
            ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Color.White,
            Height = 58,
            MaxLength = 4000,
            PlaceholderText = "Ask anything about this image…  (Ctrl+Enter to send)",
            Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,
            Margin = new Padding(0, 2, 0, 4),
        };
        _chkExa = new CheckBox
        {
            Text = "Search the web with Exa",
            AutoSize = true,
            Margin = new Padding(0, 8, 0, 0),
            ForeColor = EditorTheme.Text,
        };
        _tips.SetToolTip(_chkExa, "Let Exa search the web when the answer needs outside facts. " +
                                   "Requires an Exa API key (Settings → Translation).");
        _lnkExaSetup = new LinkLabel
        {
            Text = "Add Exa key…",
            AutoSize = true,
            LinkColor = EditorTheme.Accent,
            ActiveLinkColor = EditorTheme.AccentPressed,
            LinkBehavior = LinkBehavior.HoverUnderline,
            TabStop = false,
            Visible = false,
            Margin = new Padding(8, 9, 0, 0),
        };
        _tips.SetToolTip(_lnkExaSetup, "Open Settings → Translation to add an Exa API key");
        _lnkExaSetup.LinkClicked += (_, _) =>
            RunAction("Open Exa settings", () => _services.OpenSettings?.Invoke(SettingsTab.Translation));
        _btnAskSend = NewButton("Ask", "\uE8BD", "Send the question about this image (Ctrl+Enter)", (_, _) => SubmitAskQuestion());
        _btnAskSend.Primary = true;
        _btnAskSend.Margin = new Padding(4, 2, 0, 0);
        var askFooter = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 4,
            RowCount = 1,
            Margin = Padding.Empty,
            BackColor = Color.Transparent,
        };
        askFooter.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        askFooter.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        askFooter.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        askFooter.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        askFooter.Controls.Add(_chkExa, 0, 0);
        askFooter.Controls.Add(_lnkExaSetup, 1, 0);
        askFooter.Controls.Add(new Panel { Width = 1, Height = 1, Margin = Padding.Empty, BackColor = Color.Transparent }, 2, 0);
        askFooter.Controls.Add(_btnAskSend, 3, 0);

        _askInput = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty,
            BackColor = Color.Transparent,
            Visible = false,
        };
        _askInput.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _askInput.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _askInput.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _askInput.Controls.Add(_txtQuestion, 0, 0);
        _askInput.Controls.Add(askFooter, 0, 1);

        _chkExa.Checked = settings.AskUseExa;
        _chkExa.CheckedChanged += (_, _) => OnExaOptionChanged();

        _translateBody = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 6,
            Margin = new Padding(0, 4, 0, 0),
            BackColor = Color.Transparent,
            Visible = false,
        };
        _translateBody.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _lblEnglish = new Label
        {
            Text = "ENGLISH",
            AutoSize = true,
            ForeColor = EditorTheme.TextDim,
            Font = new Font("Segoe UI Semibold", 8F),
            UseMnemonic = false,
            Margin = new Padding(0, 0, 0, 2),
        };
        _txtTranslation = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            WordWrap = true,
            ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Color.White,
            Height = 68,
            Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,
            Margin = new Padding(0, 0, 0, 4),
            TabStop = false,
        };
        _lblOriginal = new Label
        {
            AutoSize = true,
            ForeColor = EditorTheme.TextDim,
            Font = new Font("Segoe UI Semibold", 8F),
            UseMnemonic = false,
            Margin = new Padding(0, 0, 0, 2),
            Visible = false,
        };
        _txtOriginal = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            WordWrap = true,
            ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Color.White,
            Height = 54,
            Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,
            Margin = new Padding(0, 0, 0, 4),
            TabStop = false,
            Visible = false,
        };
        _lblSources = new Label
        {
            Text = "SOURCES · EXA WEB SEARCH",
            AutoSize = true,
            ForeColor = EditorTheme.TextDim,
            Font = new Font("Segoe UI Semibold", 8F),
            UseMnemonic = false,
            Margin = new Padding(0, 4, 0, 2),
            Visible = false,
        };
        _sourcesFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 2),
            BackColor = Color.Transparent,
            Visible = false,
        };
        _translateBody.Controls.Add(_lblEnglish, 0, 0);
        _translateBody.Controls.Add(_txtTranslation, 0, 1);
        _translateBody.Controls.Add(_lblOriginal, 0, 2);
        _translateBody.Controls.Add(_txtOriginal, 0, 3);
        _translateBody.Controls.Add(_lblSources, 0, 4);
        _translateBody.Controls.Add(_sourcesFlow, 0, 5);

        _translatePanel.Controls.Add(translateHeader, 0, 0);
        _translatePanel.Controls.Add(_askInput, 0, 1);
        _translatePanel.Controls.Add(_lblTranslateError, 0, 2);
        _translatePanel.Controls.Add(_translateBody, 0, 3);

        // ------------------------------------------------------------ annotation toolbar
        _toolBar = NewBar(EditorTheme.Bar2, new Padding(8, 2, 8, 2));
        foreach (var (kind, key, name) in ToolDefs)
        {
            var b = new EditorButton { IconOnly = true, IconPainter = ToolIcons.For(kind), Margin = new Padding(1, 2, 1, 2) };
            var k = kind;
            b.Click += (_, _) => SelectTool(k);
            _tips.SetToolTip(b, $"{name} ({key})");
            _toolButtons[kind] = b;
            _toolBar.Controls.Add(b);
            if (kind is ToolKind.Select or ToolKind.Highlighter or ToolKind.Step or ToolKind.Pixelate) _toolBar.Controls.Add(Separator());
        }
        foreach (var (color, name) in QuickColors)
        {
            var sw = new ColorSwatch(color);
            sw.Click += (_, _) => SetColor(color);
            _tips.SetToolTip(sw, name);
            _swatches.Add(sw);
            _toolBar.Controls.Add(sw);
        }
        _btnMoreColor = new EditorButton { IconOnly = true, Margin = new Padding(1, 2, 1, 2) };
        _btnMoreColor.IconPainter = (g, r, fg) =>
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var b = new SolidBrush(_canvas.CurrentColor);
            g.FillEllipse(b, r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2);
            using var p = new Pen(Color.FromArgb(90, 0, 0, 0));
            g.DrawEllipse(p, r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2);
            var dot = _canvas.CurrentColor.GetBrightness() > 0.6f ? Brushes.Black : Brushes.White;
            float d = r.Width / 8f;
            for (int i = -1; i <= 1; i++)
                g.FillEllipse(dot, r.X + r.Width / 2 + i * d * 2 - d / 2, r.Y + r.Height / 2 - d / 2, d, d);
        };
        _btnMoreColor.Click += (_, _) => PickCustomColor();
        _tips.SetToolTip(_btnMoreColor, "More colours…");
        _toolBar.Controls.Add(_btnMoreColor);
        _toolBar.Controls.Add(Separator());

        _toolBar.Controls.Add(NewLabel("Width", EditorTheme.TextDim));
        _numWidth = new NumericUpDown { Minimum = 1, Maximum = 20, Value = _canvas.StrokeWidth, Width = 48, Margin = new Padding(2, 7, 6, 0), TabStop = false };
        _numWidth.ValueChanged += (_, _) => OnWidthChanged();
        _tips.SetToolTip(_numWidth, "Stroke width / text size / step size / effect strength (1–20)");
        _toolBar.Controls.Add(_numWidth);
        _toolBar.Controls.Add(Separator());

        _btnUndo = NewIconButton("", "Undo (Ctrl+Z)", (_, _) => Undo());
        _btnRedo = NewIconButton("", "Redo (Ctrl+Y)", (_, _) => Redo());
        _btnDelete = NewIconButton("", "Delete selected (Del)", (_, _) => DeleteSelected());
        _toolBar.Controls.AddRange(new Control[] { _btnUndo, _btnRedo, _btnDelete });

        // ------------------------------------------------------------ status bar
        _status = new StatusStrip { SizingGrip = true, BackColor = EditorTheme.Bar2, Font = Font };
        _stDims = new ToolStripStatusLabel { BorderSides = ToolStripStatusLabelBorderSides.Right };
        _stZoom = new ToolStripStatusLabel { BorderSides = ToolStripStatusLabelBorderSides.Right, IsLink = false };
        _stZoom.ToolTipText = "Ctrl+wheel zooms · wheel scrolls · Ctrl+0 fit · Ctrl+1 100%";
        _stFormat = new ToolStripStatusLabel { BorderSides = ToolStripStatusLabelBorderSides.Right };
        _stHint = new ToolStripStatusLabel { ForeColor = EditorTheme.Accent };
        _stLast = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft, IsLink = true, LinkBehavior = LinkBehavior.HoverUnderline };
        _stLast.Click += (_, _) => OpenLastTarget();
        _status.Items.AddRange(new ToolStripItem[] { _stDims, _stZoom, _stFormat, _stHint, _stLast });
        _status.ShowItemToolTips = true;

        // Dock order: the fill control first, then outer bars (the last added docks outermost).
        Controls.Add(_canvas);
        Controls.Add(_side);
        Controls.Add(_toolBar);
        Controls.Add(_linkPanel);
        Controls.Add(_translatePanel);
        Controls.Add(_actionBar);
        Controls.Add(_status);

        ResumeLayout(false);
        PerformLayout();

        _services.GroupSave.Changed += OnGroupSaveChanged;
        UpdateGroupUi();
        _services.Settings.Changed += OnRecentChanged;
        _services.Recent.Changed += OnRecentChanged;
        UpdateStrip();

        SelectTool(ToolKind.Arrow);
        UpdateSwatches();
        UpdateFormatUi();
        UpdateCommandStates();
        UpdateStatus();
        SetLast(DefaultHint, null, false);
    }

    private const string DefaultHint = "Enter = Save · Ctrl+C = Copy · Ctrl+U = temp link · Esc = discard";

    // ================================================================= several screenshots in one window

    private Session NewSession(Bitmap image, CaptureInfo info, RecentCapture? kept)
    {
        var session = new Session(image, info, kept);
        session.Doc.History.Changed += (_, _) =>
        {
            session.Dirty = true;
            if (!ReferenceEquals(session, _session)) return;
            UpdateCommandStates();
            UpdateStatus();
            _strip.Invalidate();
            ScheduleAutoCopy();
        };
        _sessions.Add(session);
        return session;
    }

    /// <summary>An edited screenshot goes to the clipboard again, the way Settings > Auto-copy says.</summary>
    private void ScheduleAutoCopy()
    {
        _autoCopy.Stop();
        if (_isCapture && _services.Settings.Current.ClipboardAfterCapture != CaptureClipboard.Off) _autoCopy.Start();
    }

    /// <summary>Copies the edited screenshot now, if an edit is still waiting to be copied.</summary>
    private void FlushAutoCopy()
    {
        if (!_autoCopy.Enabled) return;
        _autoCopy.Stop();
        RunAction("Auto-copy", () =>
        {
            // Not RenderFlattened(): that would end a text the user is still typing.
            using var img = Doc.RenderFlattened();
            switch (_services.Settings.Current.ClipboardAfterCapture)
            {
                case CaptureClipboard.Image:
                    _services.Output.CopyImageToClipboard(img);
                    SetLast("Image copied with your changes", null, false);
                    break;
                case CaptureClipboard.TempFile:
                    var path = _services.Output.CopyTempFileToClipboard(img, Info, _session.EditedTempFile);
                    _session.EditedTempFile = path;
                    SetLast("Temp file copied with your changes: " + path, path, false);
                    break;
            }
        });
    }

    /// <summary>The previews are on, so every screenshot of this window can be reached again.</summary>
    private bool StripWanted => _isCapture && _services.Settings.Current is { KeepRecentCaptures: true, ShowRecentStrip: true };

    /// <summary>
    /// Whether a new screenshot may take this window over. Not while it is closing or a dialog is open on it,
    /// and not when that would put unsaved annotations out of reach.
    /// </summary>
    internal bool CanTakeCapture =>
        _isCapture && !IsDisposed && !_closeConfirmed && EditorNative.IsWindowEnabled(Handle)
        && (!_session.HasUnsavedEdits && !_canvas.IsEditingText || (StripWanted && IsListed(_session)));

    /// <summary>The user can come back to it through the previews.</summary>
    private bool IsListed(Session s) => s.Kept is not null && _services.Recent.Items.Contains(s.Kept);

    /// <summary>Shows a new screenshot in this window. Takes ownership of <paramref name="image"/>.</summary>
    internal void ShowCapture(Bitmap image, CaptureInfo info, RecentCapture? kept)
    {
        SwitchTo(NewSession(image, info, kept));
        GrowToFit();
        _canvas.FitToWindow();
    }

    internal void ShowStatus(string? text) => SetLast(text ?? DefaultHint, null, false);

    /// <summary>The recent entry of the open screenshot.</summary>
    internal RecentCapture? CurrentKept => _session.Kept;

    internal EditorDocument CurrentDocument => Doc;

    /// <summary>Opens a screenshot of the recent list, with its annotations if it was edited in this window.</summary>
    internal void OpenKept(RecentCapture item)
    {
        if (ReferenceEquals(item, _session.Kept)) return;
        var session = _sessions.Find(s => ReferenceEquals(s.Kept, item));
        if (session is null)
        {
            if (!item.IsStored) { ShowError("This screenshot is still being written. Try again in a moment."); return; }
            Bitmap image;
            try { image = Ui.LoadBitmapNoLock(item.Path); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                _services.Recent.Remove(item);
                ShowError("This screenshot is no longer in the temp folder.");
                return;
            }
            session = NewSession(image, item.Info, item);
        }
        CommitPendingText();
        FlushAutoCopy();
        SwitchTo(session);
        _canvas.FitToWindow();
        ShowStatus(null);
        _canvas.Focus();
    }

    /// <summary>Opens the next newer (-1) or older (+1) screenshot.</summary>
    private void StepKept(int direction)
    {
        if (!StripWanted) return;
        var items = _services.Recent.Items;
        int index = -1;
        for (int i = 0; i < items.Count; i++)
            if (ReferenceEquals(items[i], _session.Kept)) index = i;
        int next = index + direction;
        if (next >= 0 && next < items.Count) OpenKept(items[next]);
    }

    private void SwitchTo(Session next)
    {
        CommitPendingText();
        _autoCopy.Stop(); // a new capture is already on the clipboard; the old one must not replace it
        _canvas.ActiveTool.Cancel();
        // An AI answer belongs to the screenshot it was asked about. An upload goes on: its link is copied anyway.
        _translateCts?.Cancel();
        _translatePanel.Visible = false;
        if (_uploadCts is null) _linkPanel.Visible = false;

        _session = next;
        _canvas.SetDocument(next.Doc);
        // Only edited screenshots stay in memory; the others are read from disk again.
        foreach (var s in _sessions.Where(s => !ReferenceEquals(s, next) && (s.CanReload || (!IsListed(s) && !s.HasUnsavedEdits))).ToList())
        {
            _sessions.Remove(s);
            s.Doc.Dispose();
        }
        UpdateCommandStates();
        UpdateStatus();
        UpdateStrip();
    }

    private bool HasUnsavedEdits(RecentCapture item) =>
        _sessions.Exists(s => ReferenceEquals(s.Kept, item) && s.HasUnsavedEdits);

    private void OnRecentChanged(object? sender, EventArgs e)
    {
        if (!IsDisposed) UpdateStrip();
    }

    private void UpdateStrip()
    {
        bool show = StripWanted;
        if (show) _strip.Update(_services.Recent.Items, _session.Kept);
        if (_side.Visible != show) _side.Visible = show;
        _btnSaveAll.Enabled = _btnClearAll.Enabled = !_savingAll && _services.Recent.Items.Count > 0;
    }

    // ================================================================= delete / save all kept screenshots

    private bool Confirm(string question) =>
        MessageBox.Show(this, question, "QuickShot", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private void AskDeleteKept(RecentCapture item)
    {
        string unsaved = HasUnsavedEdits(item) ? "\nIts annotations are not saved yet." : "";
        if (Confirm($"Delete this screenshot?\n\n{RecentStrip.Describe(item)}{unsaved}\n\nCopies you saved elsewhere stay."))
            DeleteKept(item);
    }

    /// <summary>Deletes one kept screenshot. If it is the open one, the next one opens; after the last one the window closes.</summary>
    internal void DeleteKept(RecentCapture item)
    {
        var items = _services.Recent.Items.ToList();
        int index = items.IndexOf(item);
        _services.Recent.Delete(item);
        if (ReferenceEquals(item, _session.Kept))
        {
            // The older neighbour first, then the newer ones.
            foreach (var next in items.Skip(index + 1).Concat(items.Take(Math.Max(0, index)).Reverse()))
            {
                OpenKept(next);
                if (ReferenceEquals(next, _session.Kept)) break;
            }
            if (ReferenceEquals(item, _session.Kept)) { CloseWithoutAsking(); return; }
        }
        ForgetDeleted();
        SetLast("Screenshot deleted", null, false);
    }

    private void AskClearAll()
    {
        int count = _services.Recent.CountAll();
        if (count == 0) return;
        int unsaved = UnsavedCount;
        string note = unsaved == 0 ? "" : $"\n{unsaved} of them {(unsaved == 1 ? "has" : "have")} annotations that are not saved yet.";
        string what = count == 1 ? "the 1 kept screenshot" : $"all {count} kept screenshots";
        if (Confirm($"Delete {what} from the temp folder?{note}\n\nCopies you saved elsewhere stay.")) ClearAll();
    }

    /// <summary>Deletes every kept screenshot and closes the window.</summary>
    internal void ClearAll()
    {
        int failed = _services.Recent.DeleteAll();
        if (failed > 0)
        {
            ShowError($"{failed} screenshot{(failed == 1 ? "" : "s")} could not be deleted (in use by another program?).");
            return;
        }
        CloseWithoutAsking();
    }

    private void CloseWithoutAsking()
    {
        _closeConfirmed = true;
        BeginInvoke(new Action(Close));
    }

    /// <summary>Frees the deleted screenshots this window still holds, except the open one.</summary>
    private void ForgetDeleted()
    {
        foreach (var s in _sessions.Where(s => !ReferenceEquals(s, _session) && s.Kept is { Deleted: true }).ToList())
        {
            _sessions.Remove(s);
            s.Doc.Dispose();
        }
    }

    private async void AskSaveAll()
    {
        var group = _services.GroupSave;
        var folder = group.IsActive ? group.Folder : PickGroupFolder();
        if (folder is null) { _canvas.Focus(); return; }
        try { await SaveAllAsync(folder); }
        catch (Exception ex)
        {
            Log.Error("Saving all screenshots failed", ex);
            if (!IsDisposed) ShowError("Save all failed: " + ex.Message);
        }
    }

    /// <summary>Saves every listed screenshot into the folder, oldest first, with the annotations made in this window.</summary>
    internal async Task SaveAllAsync(string folder)
    {
        if (_savingAll) return;
        CommitPendingText();
        var items = _services.Recent.Items.Reverse().ToList();
        int saved = 0;
        _savingAll = true;
        UpdateStrip();
        try
        {
            foreach (var item in items)
            {
                if (IsDisposed) break;
                if (item.Deleted) continue;
                SetLast($"Saving {saved + 1} of {items.Count}…", null, false);
                try
                {
                    var session = _sessions.Find(s => ReferenceEquals(s.Kept, item));
                    using var image = session is not null
                        ? session.Doc.RenderFlattened()
                        : await Task.Run(() => Ui.LoadBitmapNoLock(item.Path));
                    var group = _services.GroupSave;
                    if (group.IsActive && string.Equals(group.Folder, folder, StringComparison.OrdinalIgnoreCase)) group.Save(image, item.Info);
                    else _services.Output.SaveToFolder(image, item.Info, folder);
                    if (session is not null) session.Dirty = false;
                    saved++;
                }
                catch (Exception ex) { Log.Error($"Saving '{item.Path}' to '{folder}' failed", ex); }
                await Task.Delay(1); // lets the window breathe between two files
            }
        }
        finally
        {
            _savingAll = false;
            if (!IsDisposed) { UpdateStrip(); _strip.Invalidate(); }
        }

        string result = saved == items.Count ? $"All {saved} screenshots saved: {folder}" : $"{saved} of {items.Count} screenshots saved: {folder}";
        if (!IsDisposed)
        {
            if (saved == items.Count) SetLast(result, folder, false);
            else ShowError(result);
        }
        _services.Notifications.Show(saved == items.Count ? "Screenshots saved" : "Not all screenshots were saved", result,
            saved == items.Count ? NotificationKind.Success : NotificationKind.Warning, () => Ui.OpenFolder(folder));
    }

    /// <summary>Makes the window larger (never smaller) when the new screenshot needs it; it stays on its monitor.</summary>
    private void GrowToFit()
    {
        if (WindowState != FormWindowState.Normal) return;
        var wa = Screen.FromControl(this).WorkingArea;
        var wanted = WantedSize(wa);
        int w = Math.Max(Width, wanted.Width), h = Math.Max(Height, wanted.Height);
        if (w == Width && h == Height) return;
        int x = Math.Clamp(Left - (w - Width) / 2, wa.Left, Math.Max(wa.Left, wa.Right - w));
        int y = Math.Clamp(Top - (h - Height) / 2, wa.Top, Math.Max(wa.Top, wa.Bottom - h));
        Bounds = new Rectangle(x, y, w, h);
    }

    // ================================================================= construction helpers

    private static FlowLayoutPanel NewBar(Color back, Padding padding) => new()
    {
        Dock = DockStyle.Top,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        WrapContents = true,
        BackColor = back,
        Padding = padding,
        Margin = Padding.Empty,
    };

    private EditorButton NewButton(string text, string glyph, string tip, EventHandler onClick)
    {
        var b = new EditorButton { Text = text, Glyph = glyph };
        b.Click += onClick;
        _tips.SetToolTip(b, tip);
        return b;
    }

    private EditorButton NewIconButton(string glyph, string tip, EventHandler onClick)
    {
        var b = NewButton("", glyph, tip, onClick);
        b.IconOnly = true;
        b.Margin = new Padding(1, 2, 1, 2);
        return b;
    }

    private static Label NewLabel(string text, Color color) => new()
    {
        Text = text, AutoSize = true, ForeColor = color, Margin = new Padding(6, 10, 4, 0),
    };

    private static Control Separator() => new Panel
    {
        Width = 1, Height = 22, BackColor = EditorTheme.Border, Margin = new Padding(6, 7, 6, 4),
    };

    private static int FormatIndex(ImageFormatKind f) => f switch { ImageFormatKind.Png => 0, ImageFormatKind.Jpeg => 1, _ => -1 };

    private bool SafeOcrAvailable()
    {
        try { return _services.Ocr.IsAvailable; }
        catch (Exception ex) { Log.Warn("OCR availability check failed", ex); return false; }
    }

    // ================================================================= window placement

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        PlaceWindow();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (DeviceDpi != _placedDpi) PlaceWindow();
        _canvas.FitToWindow();
        _canvas.Focus();
    }

    /// <summary>Sizes the window to the image (max 85% of the working area) and centres it over the capture.</summary>
    private void PlaceWindow()
    {
        try
        {
            _placedDpi = DeviceDpi;
            var b = Info.Bounds;
            var screen = b.Width > 0 && b.Height > 0 ? Screen.FromRectangle(b) : Screen.FromPoint(Cursor.Position);
            var wa = screen.WorkingArea;
            var (w, h) = WantedSize(wa);
            var center = b.Width > 0 ? new Point(b.X + b.Width / 2, b.Y + b.Height / 2) : new Point(wa.X + wa.Width / 2, wa.Y + wa.Height / 2);
            int x = Math.Clamp(center.X - w / 2, wa.Left, Math.Max(wa.Left, wa.Right - w));
            int y = Math.Clamp(center.Y - h / 2, wa.Top, Math.Max(wa.Top, wa.Bottom - h));
            Bounds = new Rectangle(x, y, w, h);
        }
        catch (Exception ex)
        {
            Log.Warn("Editor placement failed", ex);
        }
    }

    /// <summary>Window size that shows the whole screenshot at 100%, at most 85% of the working area.</summary>
    private (int Width, int Height) WantedSize(Rectangle wa)
    {
        int maxW = (int)(wa.Width * 0.85), maxH = (int)(wa.Height * 0.85);
        int chromeW = Width - _canvas.Width;
        int chromeH = Height - _canvas.Height;
        int pad = LogicalToDeviceUnits(32) + SystemInformation.VerticalScrollBarWidth;
        int barW = _actionBar.GetPreferredSize(new Size(int.MaxValue, 0)).Width + (Width - ClientSize.Width);
        int w = Math.Max(Doc.Size.Width + pad + chromeW, barW);
        int h = Doc.Size.Height + pad + chromeH;
        return (Math.Max(Math.Min(w, maxW), Math.Min(MinimumSize.Width, wa.Width)),
                Math.Max(Math.Min(h, maxH), Math.Min(MinimumSize.Height, wa.Height)));
    }

    // ================================================================= keyboard

    private static bool IsTextInputFocused()
    {
        var c = EditorNative.FocusedControl();
        return c is TextBoxBase or ComboBox or NumericUpDown or CheckBox || c?.Parent is NumericUpDown;
    }

    /// <summary>True while one of the read-only translation result boxes has keyboard focus.</summary>
    private bool IsTranslationTextFocused(out TextBox box)
    {
        if (EditorNative.FocusedControl() is TextBox text &&
            (ReferenceEquals(text, _txtTranslation) || ReferenceEquals(text, _txtOriginal)))
        {
            box = text;
            return true;
        }
        box = null!;
        return false;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        try
        {
            if (HandleKey(keyData)) return true;
        }
        catch (Exception ex)
        {
            Log.Error("Editor key handler failed", ex);
            ShowError(ex.Message);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private bool HandleKey(Keys keyData)
    {
        var key = keyData & Keys.KeyCode;
        var mods = keyData & Keys.Modifiers;

        if (_canvas.IsEditingText)
        {
            if (keyData == Keys.Escape) { _canvas.ActiveTool.Cancel(); return true; }
            return false; // the inline text box handles everything else (Enter commits there)
        }

        if (IsTranslationTextFocused(out var translationBox))
        {
            if (keyData == Keys.Escape) { _canvas.Focus(); return true; }
            if (keyData == (Keys.Control | Keys.C)) { CopyTranslationSelection(translationBox); return true; }
            if (keyData == (Keys.Control | Keys.A)) { translationBox.SelectAll(); return true; }
        }

        if (ReferenceEquals(EditorNative.FocusedControl(), _txtQuestion))
        {
            if (keyData == (Keys.Control | Keys.Enter)) { SubmitAskQuestion(); return true; }
            if (keyData == Keys.Escape)
            {
                if (_translateCts is not null) _translateCts.Cancel();
                else HideAskPanel();
                return true;
            }
            if (keyData == Keys.Enter) return false; // let the multiline question box add a new line
        }

        bool textFocus = IsTextInputFocused();

        // Ctrl shortcuts that work everywhere.
        switch (keyData)
        {
            case Keys.Control | Keys.S: RunAction("Save", DoSave); return true;
            case Keys.Control | Keys.Shift | Keys.S: RunAction("Save As", DoSaveAs); return true;
            case Keys.Control | Keys.G: RunAction("Group save", DoGroupToggle); return true;
            case Keys.Control | Keys.U: DoUpload(); return true;
            case Keys.Control | Keys.T: RunAction("Copy temp file", DoTempFile); return true;
            case Keys.Control | Keys.P: RunAction("Pin", DoPin); return true;
            case Keys.Control | Keys.O: if (_btnOcr.Visible) DoOcr(); return true;
            case Keys.Control | Keys.Shift | Keys.O: DoTranslate(); return true;
            case Keys.Control | Keys.Shift | Keys.E: DoExplain(); return true;
            case Keys.Control | Keys.Shift | Keys.A: DoAsk(); return true;
            case Keys.Control | Keys.D0: case Keys.Control | Keys.NumPad0: _canvas.FitToWindow(); return true;
            case Keys.Control | Keys.D1: case Keys.Control | Keys.NumPad1: _canvas.SetZoom(1f, null); return true;
            case Keys.Control | Keys.Oemplus: case Keys.Control | Keys.Add: _canvas.ZoomBy(1.25f); return true;
            case Keys.Control | Keys.OemMinus: case Keys.Control | Keys.Subtract: _canvas.ZoomBy(0.8f); return true;
        }

        if (keyData == Keys.Escape)
        {
            if (_translateCts is not null)
            {
                _translateCts.Cancel();
                return true;
            }
            if (textFocus && EditorNative.FocusedControl() is ComboBox { DroppedDown: true }) return false;
            if (_canvas.ActiveTool.IsBusy || _canvas.ActiveTool.HasPendingOperation)
            {
                _canvas.ActiveTool.Cancel();
                return true;
            }
            Discard();
            return true;
        }

        if (textFocus)
        {
            if (keyData == Keys.Enter) { _canvas.Focus(); return true; } // commit the numeric value, back to canvas
            return false;
        }

        switch (keyData)
        {
            case Keys.Enter:
                if (_canvas.ActiveTool.HasPendingOperation) { _canvas.ActiveTool.Commit(); return true; }
                if (_canvas.ActiveTool.IsBusy) return true;
                RunAction("Save", DoSave);
                return true;
            case Keys.Control | Keys.C: RunAction("Copy", DoCopy); return true;
            case Keys.Control | Keys.Z: Undo(); return true;
            case Keys.Control | Keys.Y: case Keys.Control | Keys.Shift | Keys.Z: Redo(); return true;
            case Keys.Delete: DeleteSelected(); return true;
            case Keys.PageUp: RunAction("Newer screenshot", () => StepKept(-1)); return true;
            case Keys.PageDown: RunAction("Older screenshot", () => StepKept(+1)); return true;
        }

        if (mods == Keys.None)
        {
            foreach (var (kind, k, _) in ToolDefs)
                if (k == key) { SelectTool(kind); return true; }
        }
        return false;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Space && !_canvas.IsEditingText && !IsTextInputFocused())
        {
            if (!_canvas.SpaceHeld) { _canvas.SpaceHeld = true; _canvas.RefreshCursor(); }
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.KeyCode == Keys.Space && _canvas.SpaceHeld)
        {
            _canvas.SpaceHeld = false;
            _canvas.RefreshCursor();
            e.Handled = true;
        }
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        FlushAutoCopy(); // the user may paste in the other window at once
        if (_canvas.SpaceHeld) { _canvas.SpaceHeld = false; _canvas.RefreshCursor(); }
    }

    // ================================================================= tools & style

    private void SelectTool(ToolKind kind)
    {
        _canvas.SetTool(kind);
        foreach (var (k, b) in _toolButtons) b.Checked = k == kind;
        _stHint.Text = string.Empty;
        if (!_canvas.IsEditingText) _canvas.Focus();
    }

    private void SetColor(Color color)
    {
        _canvas.CurrentColor = color;
        UpdateSwatches();
        try
        {
            _services.Settings.Current.EditorColorArgb = color.ToArgb();
            _services.Settings.Save();
        }
        catch (Exception ex) { Log.Warn("Saving editor colour failed", ex); }
        if (_canvas.Selected is { } sel and not EffectAnnotation && sel.Color.ToArgb() != color.ToArgb())
            Doc.History.Execute(new StyleCommand(Doc, sel, color, sel.StrokeWidth));
        _canvas.Focus();
    }

    private void PickCustomColor()
    {
        using var dlg = new ColorDialog { Color = _canvas.CurrentColor, FullOpen = true, AnyColor = true };
        if (dlg.ShowDialog(this) == DialogResult.OK) SetColor(Color.FromArgb(255, dlg.Color));
    }

    private void UpdateSwatches()
    {
        int argb = _canvas.CurrentColor.ToArgb();
        foreach (var s in _swatches) s.Checked = s.Swatch.ToArgb() == argb;
        _btnMoreColor.Checked = !_swatches.Any(s => s.Checked);
        _btnMoreColor.Invalidate();
    }

    private void OnWidthChanged()
    {
        int w = (int)_numWidth.Value;
        _canvas.StrokeWidth = w;
        try
        {
            _services.Settings.Current.EditorStrokeWidth = w;
            _services.Settings.Save();
        }
        catch (Exception ex) { Log.Warn("Saving stroke width failed", ex); }
        if (!_suppressStyleCommands && _canvas.Selected is { } sel && sel.StrokeWidth != w)
            Doc.History.Execute(new StyleCommand(Doc, sel, sel.Color, w));
    }

    private void Undo()
    {
        if (_canvas.ActiveTool.IsBusy || _canvas.ActiveTool.HasPendingOperation) _canvas.ActiveTool.Cancel();
        Doc.History.Undo();
    }

    private void Redo()
    {
        if (_canvas.ActiveTool.IsBusy) return;
        Doc.History.Redo();
    }

    private void DeleteSelected()
    {
        if (_canvas.Selected is not { } sel) return;
        _canvas.Selected = null;
        Doc.History.Execute(new RemoveAnnotationCommand(Doc, sel));
    }

    // ================================================================= format

    private void OnFormatChanged()
    {
        try
        {
            _services.Settings.Current.ImageFormat = _fmtToggle.SelectedIndex == 1 ? ImageFormatKind.Jpeg : ImageFormatKind.Png;
            _services.Settings.Save();
        }
        catch (Exception ex) { Log.Error("Saving image format failed", ex); ShowError(ex.Message); }
        UpdateFormatUi();
        _canvas.Focus();
    }

    private void OnQualityChanged()
    {
        if (int.TryParse(_cmbQuality.SelectedItem as string, out int q))
        {
            try
            {
                _services.Settings.Current.JpegQuality = q;
                _services.Settings.Save();
            }
            catch (Exception ex) { Log.Error("Saving JPEG quality failed", ex); }
        }
        UpdateFormatUi();
        _canvas.Focus();
    }

    private void UpdateFormatUi()
    {
        var s = _services.Settings.Current;
        _fmtToggle.SelectedIndex = FormatIndex(s.ImageFormat);
        _cmbQuality.Visible = s.ImageFormat == ImageFormatKind.Jpeg;
        _stFormat.Text = s.ImageFormat switch
        {
            ImageFormatKind.Jpeg => $"JPG {s.JpegQuality}%",
            ImageFormatKind.Bmp => "BMP",
            _ => "PNG",
        };
    }

    // ================================================================= status

    private void UpdateStatus()
    {
        var size = Doc.Size;
        _stDims.Text = $"{size.Width} × {size.Height}";
        _stZoom.Text = $"{_canvas.Zoom * 100:0}%";
        string title = string.IsNullOrWhiteSpace(Info.WindowTitle) ? "" : $" — {Info.WindowTitle}";
        Text = $"{AppPaths.AppNameWithVersion} · {size.Width} × {size.Height}{title}";
    }

    private void UpdateCommandStates()
    {
        _btnUndo.Enabled = Doc.History.CanUndo;
        _btnRedo.Enabled = Doc.History.CanRedo;
        _btnDelete.Enabled = _canvas.Selected is not null;
        if (_canvas.Selected is { } sel && sel.StrokeWidth >= 1 && sel.StrokeWidth <= 20)
        {
            // Reflect the selected annotation's width without creating a style command.
            _suppressStyleCommands = true;
            try { _numWidth.Value = sel.StrokeWidth; }
            finally { _suppressStyleCommands = false; }
        }
    }

    private void SetLast(string text, string? target, bool isUrl, bool error = false)
    {
        _stLast.Text = text;
        _stLast.ForeColor = error ? EditorTheme.Error : target is null ? EditorTheme.TextDim : EditorTheme.Accent;
        _stLast.IsLink = target is not null;
        _stLast.ToolTipText = target is null ? text : isUrl ? "Open in browser" : "Show in Explorer";
        _lastTarget = target;
        _lastIsUrl = isUrl;
    }

    private void ShowError(string message) => SetLast("⚠ " + message, null, false, error: true);

    private void OpenLastTarget()
    {
        if (_lastTarget is null) return;
        RunAction("Open", () => { if (_lastIsUrl) OpenUrl(_lastTarget); else ShowInExplorer(_lastTarget); });
    }

    // ================================================================= actions

    private void RunAction(string name, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Log.Error($"Editor action '{name}' failed", ex);
            if (!IsDisposed) ShowError($"{name} failed: {ex.Message}");
        }
    }

    /// <summary>Commits any pending inline text so it is part of the output.</summary>
    private void CommitPendingText()
    {
        if (_canvas.IsEditingText) _canvas.ActiveTool.Commit();
    }

    /// <summary>Base + annotations as one bitmap (caller disposes).</summary>
    public Bitmap RenderFlattened()
    {
        CommitPendingText();
        return Doc.RenderFlattened();
    }

    private void DoSave()
    {
        using var img = RenderFlattened();
        var group = _services.GroupSave;
        bool toGroup = group.IsActive;
        var path = toGroup ? group.Save(img, Info) : _services.Output.SaveToDefaultFolder(img, Info);
        _session.Dirty = false;
        SetLast("Saved: " + path, path, false);
        // A group save is silent: the Save button already names the folder, so no toast per shot.
        if (!toGroup)
            _services.Notifications.Show("Screenshot saved", path, NotificationKind.Success, () => ShowInExplorer(path));
        if (!s_keepOpen) CloseEditor();
    }

    /// <summary>
    /// No group: pick a folder, start a group there and save this screenshot into it (then close).
    /// Group active: stop it, so Save goes back to the default folder.
    /// </summary>
    private void DoGroupToggle()
    {
        var group = _services.GroupSave;
        if (group.IsActive)
        {
            int count = group.SavedCount;
            var name = GroupSaveService.DisplayName(group.Folder!);
            group.Stop();
            SetLast($"Group save stopped ({count} saved to {name}). Save uses the default folder again.", null, false);
            _canvas.Focus();
            return;
        }

        var folder = PickGroupFolder();
        if (folder is null) { _canvas.Focus(); return; }
        group.Start(folder);
        DoSave();
    }

    private string? PickGroupFolder()
    {
        var s = _services.Settings.Current;
        using var dlg = new FolderBrowserDialog
        {
            Description = "Choose the folder for this group of screenshots",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
        };
        try
        {
            var start = Directory.Exists(s.LastGroupFolder) ? s.LastGroupFolder
                : Directory.Exists(s.SaveFolder) ? s.SaveFolder : null;
            if (start is not null) dlg.InitialDirectory = start;
        }
        catch (Exception ex) { Log.Warn("Setting the group folder start directory failed", ex); }
        return dlg.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath) ? dlg.SelectedPath : null;
    }

    private void OnGroupSaveChanged(object? sender, EventArgs e)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(UpdateGroupUi); return; }
        UpdateGroupUi();
    }

    /// <summary>While a group is active, Save names the group folder and Group save becomes Stop group.</summary>
    private void UpdateGroupUi()
    {
        var group = _services.GroupSave;
        if (group.IsActive)
        {
            var folder = group.Folder!;
            _btnSave.Text = "Save to " + Ellipsize(GroupSaveService.DisplayName(folder), 22);
            _tips.SetToolTip(_btnSave, $"Save into the group folder and close (Enter / Ctrl+S)\n{folder}");
            _btnGroup.Text = group.SavedCount > 0 ? $"Stop group ({group.SavedCount})" : "Stop group";
            _btnGroup.Glyph = "\uE71A";
            _tips.SetToolTip(_btnGroup, $"Stop group save (Ctrl+G). Save goes back to the default folder.\nGroup folder: {folder}");
        }
        else
        {
            _btnSave.Text = "Save";
            _tips.SetToolTip(_btnSave, "Save to the default folder and close (Enter / Ctrl+S)");
            _btnGroup.Text = "Group save";
            _btnGroup.Glyph = "\uE8F4";
            _tips.SetToolTip(_btnGroup, "Pick a folder and save this and every next screenshot there until you stop (Ctrl+G)");
        }
    }

    private static string Ellipsize(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "\u2026";

    private void DoSaveAs()
    {
        using var img = RenderFlattened();
        var path = _services.Output.SaveAs(img, Info, this);
        if (path is null) return;
        _session.Dirty = false;
        SetLast("Saved: " + path, path, false);
        _services.Notifications.Show("Screenshot saved", path, NotificationKind.Success, () => ShowInExplorer(path));
        if (!s_keepOpen) CloseEditor();
    }

    private void DoCopy()
    {
        using var img = RenderFlattened();
        _autoCopy.Stop();
        _services.Output.CopyImageToClipboard(img);
        _session.Dirty = false;
        SetLast("Image copied to the clipboard", null, false);
        if (!s_keepOpen) CloseEditor();
    }

    private void DoTempFile()
    {
        using var img = RenderFlattened();
        _autoCopy.Stop();
        var path = _services.Output.CopyTempFileToClipboard(img, Info);
        _session.Dirty = false;
        SetLast("Temp file copied: " + path, path, false);
        _services.Notifications.Show("Temp file copied", "Path and file are on the clipboard:\n" + path, NotificationKind.Success, () => ShowInExplorer(path));
    }

    private void DoPin()
    {
        using var img = RenderFlattened();
        Rectangle? bounds = null;
        if (Info.Bounds.Width > 0 && Info.Bounds.Height > 0)
            bounds = new Rectangle(Info.Bounds.X + Doc.CropOffset.X, Info.Bounds.Y + Doc.CropOffset.Y, img.Width, img.Height);
        _services.Pins.Pin(img, bounds);
        _session.Dirty = false;
        CloseEditor();
    }

    private async void DoUpload()
    {
        if (_uploadCts is not null)
        {
            _uploadCts.Cancel();
            return;
        }
        var cts = new CancellationTokenSource();
        _uploadCts = cts;
        var session = _session; // the user may open another screenshot while this one uploads
        Bitmap? img = null;
        try
        {
            string provider = SafeProviderName();
            ShowLinkPanelUploading(provider);
            _btnLink.Text = "Uploading…";
            _tips.SetToolTip(_btnLink, "Click to cancel the upload");
            img = RenderFlattened();
            var result = await _services.Upload.UploadAsync(img, Info, cts.Token);
            if (IsDisposed) return;
            if (result.Success && !string.IsNullOrEmpty(result.Url))
            {
                ClipboardText(result.Url);
                session.Dirty = false;
                _strip.Invalidate();
                ShowLinkSuccess(result.Url, provider);
                SetLast("Link: " + result.Url, result.Url, true);
                var url = result.Url;
                _services.Notifications.Show("Link copied", url, NotificationKind.Success, () => OpenUrl(url));
            }
            else
            {
                ShowLinkFailure(result.Error ?? "Upload failed.");
            }
        }
        catch (OperationCanceledException)
        {
            if (!IsDisposed) ShowLinkFailure("Upload cancelled.");
        }
        catch (Exception ex)
        {
            Log.Error("Editor upload failed", ex);
            if (!IsDisposed) ShowLinkFailure(ex.Message);
        }
        finally
        {
            img?.Dispose();
            if (ReferenceEquals(_uploadCts, cts)) _uploadCts = null;
            cts.Dispose();
            if (!IsDisposed)
            {
                _btnLink.Text = "Get temp link";
                _tips.SetToolTip(_btnLink, "Upload to a temporary host and copy the link (Ctrl+U)");
            }
        }
    }

    private string SafeProviderName()
    {
        try { return _services.Upload.ProviderDisplayName; }
        catch { return "temporary host"; }
    }

    private void ShowLinkPanelUploading(string provider)
    {
        _linkPanel.SuspendLayout();
        _progress.Visible = true;
        _lblLinkState.ForeColor = EditorTheme.Text;
        _lblLinkState.Text = $"Uploading to {provider}…";
        _txtLink.Visible = _btnLinkCopy.Visible = _btnLinkOpen.Visible = _btnRetry.Visible = false;
        _btnCancelUpload.Visible = true;
        _lblExpires.Text = string.Empty;
        _lblExpires.Visible = false;
        _linkPanel.ResumeLayout();
        _linkPanel.Visible = true;
    }

    private void ShowLinkSuccess(string url, string provider)
    {
        _linkPanel.SuspendLayout();
        _progress.Visible = false;
        _btnCancelUpload.Visible = _btnRetry.Visible = false;
        _lblLinkState.ForeColor = Color.FromArgb(0x2E, 0x7D, 0x32);
        _lblLinkState.Text = "✓ Link copied";
        _txtLink.Text = url;
        _txtLink.Visible = _btnLinkCopy.Visible = _btnLinkOpen.Visible = true;
        _lblExpires.Text = $"Expires per host policy ({provider})";
        _lblExpires.Visible = true;
        _linkPanel.ResumeLayout();
        _linkPanel.Visible = true;
    }

    private void ShowLinkFailure(string error)
    {
        _linkPanel.SuspendLayout();
        _progress.Visible = false;
        _btnCancelUpload.Visible = false;
        _txtLink.Visible = _btnLinkCopy.Visible = _btnLinkOpen.Visible = false;
        _lblLinkState.ForeColor = EditorTheme.Error;
        _lblLinkState.Text = "⚠ " + error;
        _btnRetry.Visible = true;
        _lblExpires.Visible = false;
        _linkPanel.ResumeLayout();
        _linkPanel.Visible = true;
    }

    private async void DoOcr()
    {
        if (_ocrBusy) return;
        _ocrBusy = true;
        string label = _btnOcr.Text;
        try
        {
            _btnOcr.Text = "Reading…";
            _btnOcr.Enabled = false;
            using var img = RenderFlattened();
            var text = (await _services.Ocr.RecognizeAsync(img)).Trim();
            if (IsDisposed) return;
            if (text.Length == 0)
            {
                SetLast("No text found", null, false);
                _services.Notifications.Show("No text found", "OCR did not recognise any text.", NotificationKind.Warning);
                return;
            }
            ClipboardText(text);
            string preview = text.Replace("\r", " ").Replace("\n", " ");
            if (preview.Length > 80) preview = preview[..80] + "…";
            SetLast($"Text copied ({text.Length} chars)", null, false);
            _services.Notifications.Show("Text copied", preview, NotificationKind.Success);
        }
        catch (Exception ex)
        {
            Log.Error("Editor OCR failed", ex);
            if (!IsDisposed) ShowError("OCR failed: " + ex.Message);
        }
        finally
        {
            _ocrBusy = false;
            if (!IsDisposed)
            {
                _btnOcr.Text = label;
                _btnOcr.Enabled = true;
            }
        }
    }

    // ================================================================= AI actions (translate / explain / ask)

    private bool EnsureAiConfigured()
    {
        try
        {
            if (_services.Translation.IsConfigured) return true;
        }
        catch (Exception ex)
        {
            Log.Warn("Checking the translation configuration failed", ex);
        }

        var answer = MessageBox.Show(this,
            "Translate, Explain and Ask need a vision-capable AI provider and an API key.\n\n" +
            "Open Settings → Translation to choose a provider and add your credentials?",
            "QuickShot AI", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
        if (answer == DialogResult.Yes)
        {
            try { _services.OpenSettings?.Invoke(SettingsTab.Translation); }
            catch (Exception ex) { Log.Warn("Opening translation settings failed", ex); }
        }
        return false;
    }

    private string SafeAiProviderName()
    {
        try { return _services.Translation.ProviderDisplayName; }
        catch { return "AI provider"; }
    }

    private async void DoTranslate() => await RunAiTaskAsync(AiTask.Translate);

    private async void DoExplain() => await RunAiTaskAsync(AiTask.Explain);

    private bool SafeHasExaKey()
    {
        try { return _services.Translation.HasExaKey; }
        catch (Exception ex) { Log.Warn("Checking the Exa configuration failed", ex); return false; }
    }

    private void UpdateExaSetupLink() => _lnkExaSetup.Visible = _chkExa.Checked && !SafeHasExaKey();

    private void OnExaOptionChanged()
    {
        if (IsDisposed) return;
        try
        {
            _services.Settings.Current.AskUseExa = _chkExa.Checked;
            _services.Settings.Save();
        }
        catch (Exception ex)
        {
            Log.Warn("Saving the Ask web-search option failed", ex);
        }
        UpdateExaSetupLink();
    }

    private void DoAsk()
    {
        if (_translateCts is not null) return;
        if (_translatePanel.Visible && _askInput.Visible)
        {
            // Already showing the question box (possibly with its last answer): just start typing.
            _txtQuestion.Focus();
            _txtQuestion.SelectionStart = _txtQuestion.TextLength;
            return;
        }
        ShowAskEditor();
    }

    /// <summary>Opens the shared result panel in question-entry mode without sending anything.</summary>
    private void ShowAskEditor()
    {
        _translatePanel.SuspendLayout();
        _translatePanel.Visible = true;
        _askInput.Visible = true;
        _txtQuestion.ReadOnly = false;
        _txtQuestion.Enabled = true;
        _chkExa.Enabled = true;
        _btnAskSend.Enabled = true;
        _btnAskSend.Text = "Ask";
        _translateProgress.Visible = false;
        _lblTranslateError.Visible = false;
        _translateBody.Visible = false;
        _lblTranslateState.Text = "Ask a question about this image  ·  Ctrl+Enter to send";
        _btnTranslateCopy.Visible = _btnTranslateShowOriginal.Visible = false;
        _btnTranslateSettings.Visible = _btnTranslateRetry.Visible = _btnTranslateCancel.Visible = false;
        _btnTranslateHide.Visible = true;
        _tips.SetToolTip(_btnTranslateHide, "Close the Ask panel");
        ClearAskSources();
        UpdateExaSetupLink();
        _translatePanel.ResumeLayout(true);
        _translatePanel.PerformLayout();
        _txtQuestion.Focus();
    }

    private void HideAskPanel()
    {
        if (_translateCts is not null)
        {
            _translateCts.Cancel();
            return;
        }
        CloseTranslationPanel();
    }

    private async void SubmitAskQuestion()
    {
        if (_translateCts is not null) return;
        string question = _txtQuestion.Text.Trim();
        if (question.Length == 0)
        {
            SetLast("Type a question about the image first", null, false);
            _txtQuestion.Focus();
            return;
        }
        if (!EnsureAiConfigured()) return;

        bool useExa = _chkExa.Checked;
        if (useExa && !SafeHasExaKey())
        {
            var answer = MessageBox.Show(this,
                "Web search with Exa needs an Exa API key.\n\n" +
                "Open Settings → Translation to add your Exa API key?",
                "QuickShot Ask", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (answer == DialogResult.Yes)
            {
                try { _services.OpenSettings?.Invoke(SettingsTab.Translation); }
                catch (Exception ex) { Log.Warn("Opening Exa settings failed", ex); }
            }
            return;
        }
        await RunAskAsync(question, useExa);
    }

    private void RetryAiTask()
    {
        switch (_lastAiTask)
        {
            case AiTask.Translate: DoTranslate(); break;
            case AiTask.Explain: DoExplain(); break;
            case AiTask.Ask:
                if (_lastAskQuestion.Length > 0) _ = RunAskAsync(_lastAskQuestion, _lastAskUseExa);
                break;
        }
    }

    private async Task RunAiTaskAsync(AiTask task)
    {
        if (_translateCts is not null) return;
        if (!EnsureAiConfigured()) return;

        _lastAiTask = task;
        var cts = new CancellationTokenSource();
        _translateCts = cts;
        string provider = SafeAiProviderName();
        try
        {
            _btnTranslate.Enabled = _btnExplain.Enabled = _btnAsk.Enabled = false;
            if (task == AiTask.Translate) _btnTranslate.Text = "Translating…";
            else _btnExplain.Text = "Explaining…";
            ShowAiBusy(provider, task);
            using var img = RenderFlattened();

            if (task == AiTask.Translate)
            {
                var result = await _services.Translation.TranslateAsync(img, cts.Token);
                if (IsDisposed) return;
                if (cts.IsCancellationRequested)
                {
                    CloseTranslationPanel();
                    SetLast("Translation cancelled", null, false);
                    return;
                }
                if (!result.Success)
                {
                    ShowAiFailure(result.Error ?? "Translation failed.");
                    SetLast("Translation failed", null, false, error: true);
                    return;
                }

                string english = (result.TranslatedText ?? string.Empty).Trim();
                if (english.Length == 0)
                {
                    ShowAiFailure("No legible text was found in the screenshot.");
                    SetLast("No text found to translate", null, false);
                    return;
                }

                ShowTranslationResult(result);
                SetLast("Translated to English ✓", null, false);
                NotifyAiSuccess("Translated to English", english);
            }
            else
            {
                var result = await _services.Translation.ExplainAsync(img, cts.Token);
                if (IsDisposed) return;
                if (cts.IsCancellationRequested)
                {
                    CloseTranslationPanel();
                    SetLast("Explanation cancelled", null, false);
                    return;
                }
                if (!result.Success)
                {
                    ShowAiFailure(result.Error ?? "Explanation failed.");
                    SetLast("Explanation failed", null, false, error: true);
                    return;
                }

                string explanation = (result.Explanation ?? string.Empty).Trim();
                if (explanation.Length == 0)
                {
                    ShowAiFailure("The model returned an empty explanation.");
                    SetLast("Explanation failed", null, false, error: true);
                    return;
                }

                ShowExplanationResult(explanation);
                SetLast("Image explained ✓", null, false);
                NotifyAiSuccess("Image explained", explanation);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Editor AI action failed", ex);
            if (!IsDisposed)
            {
                ShowAiFailure(ex.Message);
                SetLast("AI request failed", null, false, error: true);
            }
        }
        finally
        {
            if (ReferenceEquals(_translateCts, cts)) _translateCts = null;
            cts.Dispose();
            if (!IsDisposed)
            {
                _btnTranslate.Text = "Translate";
                _btnExplain.Text = "Explain";
                _btnTranslate.Enabled = _btnExplain.Enabled = _btnAsk.Enabled = true;
            }
        }
    }

    private async Task RunAskAsync(string question, bool useExa)
    {
        if (_translateCts is not null) return;
        if (!EnsureAiConfigured()) return;

        _lastAiTask = AiTask.Ask;
        _lastAskQuestion = question;
        _lastAskUseExa = useExa;
        var cts = new CancellationTokenSource();
        _translateCts = cts;
        string provider = SafeAiProviderName();
        try
        {
            _btnTranslate.Enabled = _btnExplain.Enabled = _btnAsk.Enabled = false;
            _btnAsk.Text = "Asking…";
            _txtQuestion.ReadOnly = true;
            _chkExa.Enabled = false;
            _btnAskSend.Enabled = false;
            ShowAskBusy(provider, useExa);

            using var img = RenderFlattened();
            var progress = new Progress<string>(message =>
            {
                if (!IsDisposed && ReferenceEquals(_translateCts, cts) && _translateProgress.Visible)
                    _lblTranslateState.Text = message;
            });
            var result = await _services.Translation.AskAsync(img, question, useExa, cts.Token, progress);
            if (IsDisposed) return;
            if (cts.IsCancellationRequested)
            {
                CloseTranslationPanel();
                SetLast("Question cancelled", null, false);
                return;
            }
            if (!result.Success)
            {
                ShowAiFailure(result.Error ?? "The question could not be answered.");
                SetLast("Question failed", null, false, error: true);
                return;
            }

            string answer = (result.Answer ?? string.Empty).Trim();
            if (answer.Length == 0)
            {
                ShowAiFailure("The model returned an empty answer.");
                SetLast("Question failed", null, false, error: true);
                return;
            }

            ShowAskResult(answer, result, provider, useExa);
            SetLast("Question answered ✓", null, false);
            NotifyAiSuccess("Question answered", answer);
        }
        catch (Exception ex)
        {
            Log.Error("Editor Ask action failed", ex);
            if (!IsDisposed)
            {
                ShowAiFailure(ex.Message);
                SetLast("Question failed", null, false, error: true);
            }
        }
        finally
        {
            if (ReferenceEquals(_translateCts, cts)) _translateCts = null;
            cts.Dispose();
            if (!IsDisposed)
            {
                _btnTranslate.Enabled = _btnExplain.Enabled = _btnAsk.Enabled = true;
                _btnAsk.Text = "Ask";
                _btnAskSend.Text = "Ask";
                _btnAskSend.Enabled = true;
                _txtQuestion.ReadOnly = false;
                _chkExa.Enabled = true;
            }
        }
    }

    private void NotifyAiSuccess(string title, string text)
    {
        string preview = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (preview.Length > 100) preview = preview[..100] + "…";
        _services.Notifications.Show(title, preview, NotificationKind.Success);
    }

    private void ShowAiBusy(string provider, AiTask task)
    {
        _translatePanel.SuspendLayout();
        _translatePanel.Visible = true;
        _askInput.Visible = false;
        _translateProgress.Visible = true;
        _lblTranslateState.Text = task == AiTask.Translate
            ? $"Reading and translating with {provider}…"
            : $"Reading and explaining with {provider}…";
        _lblTranslateError.Visible = false;
        _translateBody.Visible = false;
        ClearAskSources();
        _btnTranslateCopy.Visible = _btnTranslateShowOriginal.Visible = false;
        _btnTranslateSettings.Visible = _btnTranslateRetry.Visible = false;
        _btnTranslateCancel.Visible = true;
        _btnTranslateHide.Visible = false;
        _translatePanel.ResumeLayout();
    }

    private void ShowAskBusy(string provider, bool useExa)
    {
        _translatePanel.SuspendLayout();
        _translatePanel.Visible = true;
        _askInput.Visible = true;
        _btnAskSend.Text = "Asking…";
        _translateProgress.Visible = true;
        _lblTranslateState.Text = useExa
            ? $"Researching with {provider} and Exa…"
            : $"Asking {provider} about this image…";
        _lblTranslateError.Visible = false;
        _translateBody.Visible = false;
        ClearAskSources();
        _btnTranslateCopy.Visible = _btnTranslateShowOriginal.Visible = false;
        _btnTranslateSettings.Visible = _btnTranslateRetry.Visible = false;
        _btnTranslateCancel.Visible = true;
        _btnTranslateHide.Visible = false;
        _translatePanel.ResumeLayout();
        _translatePanel.PerformLayout();
    }

    private void ShowTranslationResult(TranslationResult result)
    {
        string original = (result.OriginalText ?? string.Empty).Trim();
        string english = (result.TranslatedText ?? string.Empty).Trim();
        string language = (result.SourceLanguage ?? string.Empty).Trim();
        string provider = SafeAiProviderName();

        _translatePanel.SuspendLayout();
        _translatePanel.Visible = true;
        _askInput.Visible = false;
        _translateProgress.Visible = false;
        _lblTranslateError.Visible = false;
        ClearAskSources();
        _lblEnglish.Text = "ENGLISH";
        _txtTranslation.Height = 68;
        _btnTranslateCopy.Text = "Copy English";
        _tips.SetToolTip(_btnTranslateCopy, "Copy the English translation");
        _lblTranslateState.Text = language.Length > 0
            ? $"{language} → English  ·  {provider}"
            : $"Translated to English  ·  {provider}";
        _txtTranslation.Text = english;
        _txtOriginal.Text = original;
        _txtTranslation.Select(0, 0);
        _txtOriginal.Select(0, 0);
        _lblOriginal.Text = language.Length > 0 ? $"ORIGINAL · {language.ToUpperInvariant()}" : "ORIGINAL";
        _lblOriginal.Visible = _txtOriginal.Visible = false;
        _btnTranslateShowOriginal.Text = "Show original";
        _translateBody.Visible = true;
        _btnTranslateCopy.Visible = true;
        _btnTranslateShowOriginal.Visible = original.Length > 0;
        _btnTranslateSettings.Visible = false;
        _btnTranslateRetry.Visible = _btnTranslateCancel.Visible = false;
        _btnTranslateHide.Visible = true;
        _tips.SetToolTip(_btnTranslateHide, "Hide the result panel");
        _translatePanel.ResumeLayout();
        _translatePanel.PerformLayout();
    }

    private void ShowExplanationResult(string explanation)
    {
        string provider = SafeAiProviderName();

        _translatePanel.SuspendLayout();
        _translatePanel.Visible = true;
        _askInput.Visible = false;
        _translateProgress.Visible = false;
        _lblTranslateError.Visible = false;
        ClearAskSources();
        _lblTranslateState.Text = $"What this image is about  ·  {provider}";
        _lblEnglish.Text = "EXPLANATION";
        _txtTranslation.Height = 140;
        _txtTranslation.Text = explanation;
        _txtTranslation.Select(0, 0);
        _txtOriginal.Text = string.Empty;
        _lblOriginal.Visible = _txtOriginal.Visible = false;
        _btnTranslateShowOriginal.Visible = false;
        _btnTranslateCopy.Text = "Copy explanation";
        _tips.SetToolTip(_btnTranslateCopy, "Copy the explanation");
        _translateBody.Visible = true;
        _btnTranslateCopy.Visible = true;
        _btnTranslateSettings.Visible = false;
        _btnTranslateRetry.Visible = _btnTranslateCancel.Visible = false;
        _btnTranslateHide.Visible = true;
        _tips.SetToolTip(_btnTranslateHide, "Hide the result panel");
        _translatePanel.ResumeLayout();
        _translatePanel.PerformLayout();
    }

    private void ShowAskResult(string answer, ImageQuestionResult result, string provider, bool useExa)
    {
        var sources = result.Sources ?? Array.Empty<AskSource>();
        _translatePanel.SuspendLayout();
        _translatePanel.Visible = true;
        _askInput.Visible = true;
        _translateProgress.Visible = false;
        _lblTranslateError.Visible = false;
        _lblEnglish.Text = "ANSWER";
        _txtTranslation.Height = 140;
        _txtTranslation.Text = answer;
        _txtTranslation.Select(0, 0);
        _txtOriginal.Text = string.Empty;
        _lblOriginal.Visible = _txtOriginal.Visible = false;
        _btnTranslateShowOriginal.Visible = false;
        _btnTranslateCopy.Text = "Copy answer";
        _tips.SetToolTip(_btnTranslateCopy, "Copy the answer, including its sources");
        _btnTranslateCopy.Visible = true;
        _btnTranslateSettings.Visible = false;
        _btnTranslateRetry.Visible = _btnTranslateCancel.Visible = false;
        _btnTranslateHide.Visible = true;
        _tips.SetToolTip(_btnTranslateHide, "Close the Ask panel");
        _lblTranslateState.Text = result.WebSearchUsed
            ? sources.Count > 0
                ? $"Web-grounded with Exa  ·  {provider}"
                : $"Exa found no results; answered from the image  ·  {provider}"
            : useExa
                ? $"Answered from the image  ·  {provider}"
                : $"Answer  ·  {provider}";
        PopulateAskSources(result);
        _translateBody.Visible = true;
        _translatePanel.ResumeLayout();
        _translatePanel.PerformLayout();
    }

    private void PopulateAskSources(ImageQuestionResult result)
    {
        ClearAskSources();
        var sources = result.Sources ?? Array.Empty<AskSource>();
        _lastAskSources = sources;
        if (!result.WebSearchUsed || sources.Count == 0) return;

        int linkWidth = Math.Max(220, _translatePanel.ClientSize.Width - 40);
        _sourcesFlow.SuspendLayout();
        foreach (var source in sources)
        {
            string title = string.IsNullOrWhiteSpace(source.Title) ? source.Url : source.Title;
            string host = Uri.TryCreate(source.Url, UriKind.Absolute, out var uri) ? uri.Host : string.Empty;
            string label = $"[{source.Index}] {title}" + (host.Length > 0 ? $"  ·  {host}" : string.Empty);
            string url = source.Url;
            var link = new LinkLabel
            {
                Text = label,
                AutoSize = true,
                MaximumSize = new Size(linkWidth, 0),
                LinkColor = EditorTheme.Accent,
                ActiveLinkColor = EditorTheme.AccentPressed,
                VisitedLinkColor = EditorTheme.Accent,
                UseMnemonic = false,
                Margin = new Padding(0, 0, 0, 1),
            };
            _tips.SetToolTip(link, url);
            link.LinkClicked += (_, _) => RunAction("Open source", () => OpenUrl(url));
            _sourcesFlow.Controls.Add(link);
        }
        _sourcesFlow.ResumeLayout();
        _lblSources.Visible = _sourcesFlow.Visible = true;
    }

    private void ClearAskSources()
    {
        _lastAskSources = Array.Empty<AskSource>();
        _sourcesFlow.SuspendLayout();
        foreach (Control old in _sourcesFlow.Controls.Cast<Control>().ToArray()) old.Dispose();
        _sourcesFlow.Controls.Clear();
        _lblSources.Visible = _sourcesFlow.Visible = false;
        _sourcesFlow.ResumeLayout();
    }

    private void ShowAiFailure(string error)
    {
        _translatePanel.SuspendLayout();
        _translatePanel.Visible = true;
        _askInput.Visible = _lastAiTask == AiTask.Ask;
        _translateProgress.Visible = false;
        _translateBody.Visible = false;
        ClearAskSources();
        _lblTranslateError.Text = "⚠ " + error;
        _lblTranslateError.Visible = true;
        _lblTranslateState.Text = _lastAiTask switch
        {
            AiTask.Translate => "Translation failed",
            AiTask.Explain => "Explanation failed",
            _ => "Question failed",
        };
        _btnTranslateCopy.Visible = _btnTranslateShowOriginal.Visible = false;
        _btnTranslateSettings.Visible = true;
        _btnTranslateRetry.Visible = true;
        _btnTranslateCancel.Visible = false;
        _btnTranslateHide.Visible = true;
        _tips.SetToolTip(_btnTranslateHide, "Hide the result panel");
        _translatePanel.ResumeLayout();
        _translatePanel.PerformLayout();
    }

    private void HideTranslationPanel()
    {
        if (_translateCts is not null)
        {
            _translateCts.Cancel();
            return;
        }
        CloseTranslationPanel();
    }

    private void CloseTranslationPanel()
    {
        _translatePanel.Visible = false;
        _lblTranslateError.Visible = false;
        if (!_canvas.IsDisposed) _canvas.Focus();
    }

    private void ToggleOriginalText()
    {
        bool show = !_txtOriginal.Visible;
        _lblOriginal.Visible = _txtOriginal.Visible = show;
        _btnTranslateShowOriginal.Text = show ? "Hide original" : "Show original";
        _translatePanel.PerformLayout();
        _canvas.Focus();
    }

    private void CopyTranslation()
    {
        string text = _txtTranslation.Text;
        if (text.Length == 0) return;
        bool isAnswer = string.Equals(_lblEnglish.Text, "ANSWER", StringComparison.Ordinal);
        if (isAnswer && _lastAskSources.Count > 0)
        {
            var sb = new StringBuilder(text);
            sb.AppendLine().AppendLine().AppendLine("Sources:");
            foreach (var source in _lastAskSources)
                sb.Append('[').Append(source.Index).Append("] ").AppendLine(source.Title)
                    .Append("    ").AppendLine(source.Url);
            text = sb.ToString().TrimEnd();
        }
        string copiedStatus = isAnswer
            ? "Answer copied"
            : string.Equals(_lblEnglish.Text, "EXPLANATION", StringComparison.Ordinal)
                ? "Explanation copied"
                : "English translation copied";
        RunAction("Copy AI result", () =>
        {
            ClipboardText(text);
            SetLast(copiedStatus, null, false);
        });
        _canvas.Focus();
    }

    private void CopyTranslationSelection(TextBox box)
    {
        string text = box.SelectedText.Length > 0 ? box.SelectedText : box.Text;
        if (text.Length == 0) return;
        try
        {
            ClipboardText(text);
            SetLast("Text copied", null, false);
        }
        catch (Exception ex)
        {
            Log.Error("Copying AI result text failed", ex);
            ShowError("Copy failed: " + ex.Message);
        }
    }

    private void DoDragOut()
    {
        string path;
        using (var img = RenderFlattened())
            path = _services.Output.SaveToTemp(img, Info);
        var data = new DataObject();
        data.SetFileDropList(new StringCollection { path });
        DoDragDrop(data, DragDropEffects.Copy);
    }

    private void Discard()
    {
        if (UnsavedCount > 0 && !ConfirmDiscard()) return;
        _autoCopy.Stop();
        _closeConfirmed = true;
        BeginInvoke(new Action(Close));
    }

    private bool ConfirmDiscard() =>
        MessageBox.Show(this, UnsavedCount > 1
                ? $"Discard your annotations on {UnsavedCount} screenshots? They haven't been saved."
                : _session.HasUnsavedEdits
                    ? "Discard your annotations? They haven't been saved."
                    : "Discard your annotations on another screenshot (orange dot)? They haven't been saved.",
            "QuickShot",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private int UnsavedCount => _sessions.Count(s => s.HasUnsavedEdits);

    /// <summary>Closes after Save, Copy or Pin, unless other screenshots here still have unsaved annotations.</summary>
    private void CloseEditor()
    {
        if (UnsavedCount > 0)
        {
            _strip.Invalidate();
            _stHint.Text = $"Still open: {UnsavedCount} other screenshot{(UnsavedCount == 1 ? "" : "s")} with unsaved annotations";
            return;
        }
        _closeConfirmed = true;
        BeginInvoke(new Action(Close));
    }

    // ================================================================= helpers

    private void ClipboardText(string text)
    {
        _autoCopy.Stop(); // text or a link the user asked for wins over a waiting auto-copy
        Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, text), true, 5, 100);
    }

    private static void OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
    }

    private static void ShowInExplorer(string path)
    {
        try
        {
            if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"")?.Dispose();
            else if (Path.GetDirectoryName(path) is { } dir && Directory.Exists(dir)) Process.Start("explorer.exe", $"\"{dir}\"")?.Dispose();
        }
        catch (Exception ex) { Log.Warn("Opening Explorer failed", ex); }
    }

    // ================================================================= lifetime

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_closeConfirmed && e.CloseReason == CloseReason.UserClosing && UnsavedCount > 0)
        {
            if (!ConfirmDiscard()) { e.Cancel = true; return; }
            _autoCopy.Stop();
        }
        FlushAutoCopy();
        _uploadCts?.Cancel();
        _translateCts?.Cancel();
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        try { _canvas.ActiveTool.Cancel(); } catch { }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _services.GroupSave.Changed -= OnGroupSaveChanged;
            _services.Settings.Changed -= OnRecentChanged;
            _services.Recent.Changed -= OnRecentChanged;
            _tips.Dispose();
            _autoCopy.Dispose();
            foreach (var session in _sessions) session.Doc.Dispose();
        }
        base.Dispose(disposing);
    }
}
