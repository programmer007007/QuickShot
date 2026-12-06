using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using QuickShot.Core;

namespace QuickShot.Editor;

/// <summary>
/// The post-capture window: one click / one key to Save, Copy, get a temporary link, copy a temp file,
/// pin or OCR the screenshot, plus a compact annotation toolbar. Owns (and disposes) the captured bitmap.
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
    private readonly CaptureInfo _info;
    private readonly EditorDocument _doc;
    private readonly EditorCanvas _canvas;
    private readonly ToolTip _tips = new() { InitialDelay = 400, ReshowDelay = 100, AutoPopDelay = 8000 };

    // Action bar
    private readonly FlowLayoutPanel _actionBar;
    private readonly EditorButton _btnSave, _btnSaveAs, _btnCopy, _btnLink, _btnTemp, _btnPin, _btnOcr, _btnDiscard;
    private readonly SegmentedToggle _fmtToggle;
    private readonly ComboBox _cmbQuality;
    private readonly CheckBox _chkKeepOpen;

    // Link panel
    private readonly FlowLayoutPanel _linkPanel;
    private readonly ProgressBar _progress;
    private readonly Label _lblLinkState, _lblExpires;
    private readonly TextBox _txtLink;
    private readonly EditorButton _btnLinkCopy, _btnLinkOpen, _btnRetry, _btnCancelUpload, _btnHideLink;

    // Annotation toolbar
    private readonly FlowLayoutPanel _toolBar;
    private readonly Dictionary<ToolKind, EditorButton> _toolButtons = new();
    private readonly List<ColorSwatch> _swatches = new();
    private readonly EditorButton _btnMoreColor, _btnUndo, _btnRedo, _btnDelete;
    private readonly NumericUpDown _numWidth;

    // Status bar
    private readonly StatusStrip _status;
    private readonly ToolStripStatusLabel _stDims, _stZoom, _stFormat, _stHint, _stLast;

    private bool _dirty;
    private bool _closeConfirmed;
    private bool _ocrBusy;
    private bool _suppressStyleCommands;
    private CancellationTokenSource? _uploadCts;
    private string? _lastTarget;
    private bool _lastIsUrl;
    private int _placedDpi;

    /// <summary>Creates the editor. Takes ownership of <paramref name="image"/>.</summary>
    public EditorForm(AppServices services, Bitmap image, CaptureInfo info)
    {
        _services = services;
        _info = info;
        _doc = new EditorDocument(image);

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9F);
        Icon = AppIcon.Get();
        Text = "QuickShot";
        BackColor = EditorTheme.Bar;
        KeyPreview = true;
        StartPosition = FormStartPosition.Manual;
        MinimumSize = new Size(560, 380);
        ShowInTaskbar = true;

        var settings = services.Settings.Current;

        // ------------------------------------------------------------ canvas
        _canvas = new EditorCanvas(_doc)
        {
            Dock = DockStyle.Fill,
            CurrentColor = Color.FromArgb(settings.EditorColorArgb | unchecked((int)0xFF000000)),
            StrokeWidth = Math.Clamp(settings.EditorStrokeWidth, 1, 20),
        };
        _canvas.ZoomChanged += (_, _) => UpdateStatus();
        _canvas.SelectionChanged += (_, _) => UpdateCommandStates();
        _canvas.StatusHint += hint => _stHint!.Text = hint ?? string.Empty;
        _canvas.DragOutRequested += (_, _) => RunAction("Drag out", DoDragOut);
        _doc.History.Changed += (_, _) => { _dirty = true; UpdateCommandStates(); UpdateStatus(); };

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
        _btnCopy = NewButton("Copy", "", "Copy the image and close (Ctrl+C)", (_, _) => RunAction("Copy", DoCopy));
        _btnLink = NewButton("Get temp link", "", "Upload to a temporary host and copy the link (Ctrl+U)", (_, _) => DoUpload());
        _btnTemp = NewButton("Temp file", "", "Save to a temp file and copy its path + the file (Ctrl+T)", (_, _) => RunAction("Copy temp file", DoTempFile));
        _btnPin = NewButton("Pin", "", "Pin on screen, always on top (Ctrl+P)", (_, _) => RunAction("Pin", DoPin));
        _btnOcr = NewButton("Text", "", "Recognise text (OCR) and copy it (Ctrl+O)", (_, _) => DoOcr());
        _btnOcr.Visible = SafeOcrAvailable();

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
            _btnSave, _fmtToggle, _cmbQuality, _btnSaveAs, Separator(), _btnCopy, _btnLink, _btnTemp, _btnPin, _btnOcr,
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
        _stZoom.ToolTipText = "Ctrl+wheel zooms · Ctrl+0 fit · Ctrl+1 100%";
        _stFormat = new ToolStripStatusLabel { BorderSides = ToolStripStatusLabelBorderSides.Right };
        _stHint = new ToolStripStatusLabel { ForeColor = EditorTheme.Accent };
        _stLast = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft, IsLink = true, LinkBehavior = LinkBehavior.HoverUnderline };
        _stLast.Click += (_, _) => OpenLastTarget();
        _status.Items.AddRange(new ToolStripItem[] { _stDims, _stZoom, _stFormat, _stHint, _stLast });
        _status.ShowItemToolTips = true;

        // Dock order: the fill control first, then outer bars (the last added docks outermost).
        Controls.Add(_canvas);
        Controls.Add(_toolBar);
        Controls.Add(_linkPanel);
        Controls.Add(_actionBar);
        Controls.Add(_status);

        ResumeLayout(false);
        PerformLayout();

        SelectTool(ToolKind.Arrow);
        UpdateSwatches();
        UpdateFormatUi();
        UpdateCommandStates();
        UpdateStatus();
        SetLast("Enter = Save · Ctrl+C = Copy · Ctrl+U = temp link · Esc = discard", null, false);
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
            var b = _info.Bounds;
            var screen = b.Width > 0 && b.Height > 0 ? Screen.FromRectangle(b) : Screen.FromPoint(Cursor.Position);
            var wa = screen.WorkingArea;
            int maxW = (int)(wa.Width * 0.85), maxH = (int)(wa.Height * 0.85);
            int chromeW = Width - _canvas.ClientSize.Width;
            int chromeH = Height - _canvas.ClientSize.Height;
            int pad = LogicalToDeviceUnits(32) + SystemInformation.VerticalScrollBarWidth;
            int barW = _actionBar.GetPreferredSize(new Size(int.MaxValue, 0)).Width + (Width - ClientSize.Width);
            int w = Math.Max(_doc.Size.Width + pad + chromeW, barW);
            int h = _doc.Size.Height + pad + chromeH;
            w = Math.Max(Math.Min(w, maxW), Math.Min(MinimumSize.Width, wa.Width));
            h = Math.Max(Math.Min(h, maxH), Math.Min(MinimumSize.Height, wa.Height));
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

    // ================================================================= keyboard

    private static bool IsTextInputFocused()
    {
        var c = EditorNative.FocusedControl();
        return c is TextBoxBase or ComboBox or NumericUpDown || c?.Parent is NumericUpDown;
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

        bool textFocus = IsTextInputFocused();

        // Ctrl shortcuts that work everywhere.
        switch (keyData)
        {
            case Keys.Control | Keys.S: RunAction("Save", DoSave); return true;
            case Keys.Control | Keys.Shift | Keys.S: RunAction("Save As", DoSaveAs); return true;
            case Keys.Control | Keys.U: DoUpload(); return true;
            case Keys.Control | Keys.T: RunAction("Copy temp file", DoTempFile); return true;
            case Keys.Control | Keys.P: RunAction("Pin", DoPin); return true;
            case Keys.Control | Keys.O: if (_btnOcr.Visible) DoOcr(); return true;
            case Keys.Control | Keys.D0: case Keys.Control | Keys.NumPad0: _canvas.FitToWindow(); return true;
            case Keys.Control | Keys.D1: case Keys.Control | Keys.NumPad1: _canvas.SetZoom(1f, null); return true;
            case Keys.Control | Keys.Oemplus: case Keys.Control | Keys.Add: _canvas.ZoomBy(1.25f); return true;
            case Keys.Control | Keys.OemMinus: case Keys.Control | Keys.Subtract: _canvas.ZoomBy(0.8f); return true;
        }

        if (keyData == Keys.Escape)
        {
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
            _doc.History.Execute(new StyleCommand(_doc, sel, color, sel.StrokeWidth));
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
            _doc.History.Execute(new StyleCommand(_doc, sel, sel.Color, w));
    }

    private void Undo()
    {
        if (_canvas.ActiveTool.IsBusy || _canvas.ActiveTool.HasPendingOperation) _canvas.ActiveTool.Cancel();
        _doc.History.Undo();
    }

    private void Redo()
    {
        if (_canvas.ActiveTool.IsBusy) return;
        _doc.History.Redo();
    }

    private void DeleteSelected()
    {
        if (_canvas.Selected is not { } sel) return;
        _canvas.Selected = null;
        _doc.History.Execute(new RemoveAnnotationCommand(_doc, sel));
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
        var size = _doc.Size;
        _stDims.Text = $"{size.Width} × {size.Height}";
        _stZoom.Text = $"{_canvas.Zoom * 100:0}%";
        string title = string.IsNullOrWhiteSpace(_info.WindowTitle) ? "" : $" — {_info.WindowTitle}";
        Text = $"QuickShot · {size.Width} × {size.Height}{title}";
    }

    private void UpdateCommandStates()
    {
        _btnUndo.Enabled = _doc.History.CanUndo;
        _btnRedo.Enabled = _doc.History.CanRedo;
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
        return _doc.RenderFlattened();
    }

    private void DoSave()
    {
        using var img = RenderFlattened();
        var path = _services.Output.SaveToDefaultFolder(img, _info);
        _dirty = false;
        SetLast("Saved: " + path, path, false);
        _services.Notifications.Show("Screenshot saved", path, NotificationKind.Success, () => ShowInExplorer(path));
        if (!s_keepOpen) CloseEditor();
    }

    private void DoSaveAs()
    {
        using var img = RenderFlattened();
        var path = _services.Output.SaveAs(img, _info, this);
        if (path is null) return;
        _dirty = false;
        SetLast("Saved: " + path, path, false);
        _services.Notifications.Show("Screenshot saved", path, NotificationKind.Success, () => ShowInExplorer(path));
        if (!s_keepOpen) CloseEditor();
    }

    private void DoCopy()
    {
        using var img = RenderFlattened();
        _services.Output.CopyImageToClipboard(img);
        _dirty = false;
        SetLast("Image copied to the clipboard", null, false);
        if (!s_keepOpen) CloseEditor();
    }

    private void DoTempFile()
    {
        using var img = RenderFlattened();
        var path = _services.Output.SaveToTemp(img, _info);
        var data = new DataObject();
        data.SetText(path, TextDataFormat.UnicodeText);
        data.SetFileDropList(new StringCollection { path });
        Clipboard.SetDataObject(data, true, 5, 100);
        _dirty = false;
        SetLast("Temp file copied: " + path, path, false);
        _services.Notifications.Show("Temp file copied", "Path and file are on the clipboard:\n" + path, NotificationKind.Success, () => ShowInExplorer(path));
    }

    private void DoPin()
    {
        using var img = RenderFlattened();
        Rectangle? bounds = null;
        if (_info.Bounds.Width > 0 && _info.Bounds.Height > 0)
            bounds = new Rectangle(_info.Bounds.X + _doc.CropOffset.X, _info.Bounds.Y + _doc.CropOffset.Y, img.Width, img.Height);
        _services.Pins.Pin(img, bounds);
        _dirty = false;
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
        Bitmap? img = null;
        try
        {
            string provider = SafeProviderName();
            ShowLinkPanelUploading(provider);
            _btnLink.Text = "Uploading…";
            _tips.SetToolTip(_btnLink, "Click to cancel the upload");
            img = RenderFlattened();
            var result = await _services.Upload.UploadAsync(img, _info, cts.Token);
            if (IsDisposed) return;
            if (result.Success && !string.IsNullOrEmpty(result.Url))
            {
                ClipboardText(result.Url);
                _dirty = false;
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

    private void DoDragOut()
    {
        string path;
        using (var img = RenderFlattened())
            path = _services.Output.SaveToTemp(img, _info);
        var data = new DataObject();
        data.SetFileDropList(new StringCollection { path });
        DoDragDrop(data, DragDropEffects.Copy);
    }

    private void Discard()
    {
        if (_dirty && _doc.History.CanUndo && !ConfirmDiscard()) return;
        CloseEditor();
    }

    private bool ConfirmDiscard() =>
        MessageBox.Show(this, "Discard your annotations? They haven't been saved, copied or uploaded.", "QuickShot",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private void CloseEditor()
    {
        _closeConfirmed = true;
        BeginInvoke(new Action(Close));
    }

    // ================================================================= helpers

    private static void ClipboardText(string text) =>
        Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, text), true, 5, 100);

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
        if (!_closeConfirmed && e.CloseReason == CloseReason.UserClosing && _dirty && _doc.History.CanUndo)
        {
            if (!ConfirmDiscard()) { e.Cancel = true; return; }
        }
        _uploadCts?.Cancel();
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
            _tips.Dispose();
            _doc.Dispose();
        }
        base.Dispose(disposing);
    }
}
