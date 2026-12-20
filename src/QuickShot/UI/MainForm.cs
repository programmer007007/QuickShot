using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using QuickShot.Core;

namespace QuickShot.UI;

/// <summary>
/// The compact main window: one-click capture tiles, quick options (delay, format, after-capture
/// action), the recent-captures list and shortcuts to the folder and settings. Closing hides it to
/// the tray.
/// </summary>
public sealed class MainForm : Form
{
    private static readonly int[] Delays = { 0, 3, 5, 10 };
    private static readonly int[] Qualities = { 100, 95, 90, 85, 80, 70, 60 };

    private const int LoadingImage = 0, LinkImage = 1, MissingImage = 2;
    private const int MaxCachedThumbnails = 400;
    private static readonly string HideHintMarker = Path.Combine(AppPaths.DataDir, "hide-hint.done");

    private readonly AppServices _services;
    private readonly Action<SettingsTab> _openSettings;

    private readonly Dictionary<CaptureMode, TileButton> _tiles = new();
    private readonly SegmentedControl _delay = new("0s", "3s", "5s", "10s");
    private readonly SegmentedControl _format = new("PNG", "JPG");
    private readonly ComboBox _quality = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    private readonly ComboBox _afterCapture = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 250 };
    private readonly ListView _list = new();
    private readonly ImageList _thumbs = new() { ColorDepth = ColorDepth.Depth32Bit };
    /// <summary>Bitmaps added to <see cref="_thumbs"/>. ImageList keeps the originals (it re-reads them when its
    /// handle is created or recreated), so they may only be disposed after the list has been cleared.</summary>
    private readonly List<Image> _thumbImages = new();
    private readonly Label _emptyHint = new();
    private readonly LinkLabel _tip = new();
    private readonly ContextMenuStrip _listMenu = new();
    private readonly List<int> _qualityValues = new();
    private readonly Dictionary<string, int> _thumbIndex = new(StringComparer.OrdinalIgnoreCase);
    private readonly Size _thumbSize;

    private bool _syncing;
    private int _loadVersion;

    /// <summary>When true, closing really closes the form (used when the application exits).</summary>
    public bool AllowClose { get; set; }

    /// <summary>Creates the main window.</summary>
    /// <param name="services">Application services.</param>
    /// <param name="openSettings">Opens the settings window on the given tab.</param>
    public MainForm(AppServices services, Action<SettingsTab> openSettings)
    {
        _services = services;
        _openSettings = openSettings;
        _thumbSize = new Size(64 * DeviceDpi / 96, 44 * DeviceDpi / 96);

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font(Theme.FontName, 9F);
        Text = AppPaths.AppNameWithVersion;
        Icon = AppIcon.Get();
        ClientSize = new Size(560, 520);
        MinimumSize = new Size(500, 440);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        AllowDrop = true;

        BuildLayout();
        ResumeLayout(true);

        BuildListMenu();
        InitThumbnails();
        HookDragDrop(this);
        SyncFromSettings();
        RefreshHistory();

        _services.Settings.Changed += OnSettingsChanged;
        _services.History.Changed += OnHistoryChanged;
    }

    // ------------------------------------------------------------------------------------------------
    // Layout
    // ------------------------------------------------------------------------------------------------

    private void BuildLayout()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            Padding = new Padding(12, 12, 12, 8),
            BackColor = Theme.Background,
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        root.Controls.Add(BuildTiles(), 0, 0);
        root.Controls.Add(BuildOptions(), 0, 1);
        root.Controls.Add(new Label
        {
            Text = "Recent captures",
            AutoSize = true,
            Font = new Font(Theme.FontName, 10F, FontStyle.Bold),
            Margin = new Padding(0, 10, 0, 4),
        }, 0, 2);
        root.Controls.Add(BuildList(), 0, 3);
        root.Controls.Add(BuildBottomBar(), 0, 4);
        Controls.Add(root);
    }

    private Control BuildTiles()
    {
        var tiles = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 5, RowCount = 1, Margin = Padding.Empty };
        for (int i = 0; i < 5; i++) tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20));
        tiles.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        void Add(CaptureMode mode, string glyph, string label, int col)
        {
            var tile = new TileButton
            {
                Text = label,
                Glyph = glyph,
                Dock = DockStyle.Fill,
                MinimumSize = new Size(60, 92),
                Margin = new Padding(col == 0 ? 0 : 4, 0, col == 4 ? 0 : 4, 0),
                AccessibleName = label + " capture",
            };
            tile.Click += (_, _) => StartCapture(mode);
            _tiles[mode] = tile;
            tiles.Controls.Add(tile, col, 0);
        }

        Add(CaptureMode.Region, Theme.Glyph.Crop, "Region", 0);
        Add(CaptureMode.Window, Theme.Glyph.Window, "Window", 1);
        Add(CaptureMode.FullScreen, Theme.Glyph.FullScreen, "Full screen", 2);
        Add(CaptureMode.ActiveMonitor, Theme.Glyph.Monitor, "Monitor", 3);
        Add(CaptureMode.LastRegion, Theme.Glyph.Repeat, "Last region", 4);
        return tiles;
    }

    private static Label OptionLabel(string text) => new()
    {
        Text = text,
        AutoSize = true,
        ForeColor = Theme.SubtleText,
        Margin = new Padding(0, 8, 6, 0),
    };

    private Control BuildOptions()
    {
        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            Margin = new Padding(0, 10, 0, 0),
        };

        flow.Controls.Add(OptionLabel("Delay"));
        flow.Controls.Add(_delay);
        flow.Controls.Add(OptionLabel("Format"));
        flow.Controls.Add(_format);
        _quality.Margin = new Padding(0, 4, 0, 3);
        foreach (var q in Qualities) { _qualityValues.Add(q); _quality.Items.Add(QualityText(q)); }
        flow.Controls.Add(_quality);
        flow.SetFlowBreak(_quality, true);

        flow.Controls.Add(OptionLabel("After capture"));
        foreach (var choice in MainFormChoices.AfterCapture) _afterCapture.Items.Add(choice.Text);
        _afterCapture.Margin = new Padding(0, 4, 0, 3);
        flow.Controls.Add(_afterCapture);

        _delay.SelectedIndexChanged += (_, _) => UpdateSetting("delay", s =>
        {
            if (_delay.SelectedIndex >= 0) s.CaptureDelaySeconds = Delays[_delay.SelectedIndex];
        });
        _format.SelectedIndexChanged += (_, _) => UpdateSetting("format", s =>
        {
            s.ImageFormat = _format.SelectedIndex == 1 ? ImageFormatKind.Jpeg : ImageFormatKind.Png;
        });
        _quality.SelectedIndexChanged += (_, _) => UpdateSetting("quality", s =>
        {
            if (_quality.SelectedIndex >= 0 && _quality.SelectedIndex < _qualityValues.Count)
                s.JpegQuality = _qualityValues[_quality.SelectedIndex];
        });
        _afterCapture.SelectedIndexChanged += (_, _) => UpdateSetting("after-capture", s =>
        {
            if (_afterCapture.SelectedIndex >= 0) s.AfterCapture = MainFormChoices.AfterCapture[_afterCapture.SelectedIndex].Value;
        });
        return flow;
    }

    private static string QualityText(int q) => $"Quality {q}%";

    private Control BuildList()
    {
        var host = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Theme.Surface };
        _list.Dock = DockStyle.Fill;
        _list.View = View.Details;
        _list.FullRowSelect = true;
        _list.MultiSelect = false;
        _list.HideSelection = false;
        _list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        _list.BorderStyle = BorderStyle.FixedSingle;
        _list.SmallImageList = _thumbs;
        _list.AllowDrop = true;
        _list.ShowItemToolTips = true;
        _list.Columns.Add("Time", 170);
        _list.Columns.Add("Size", 90);
        _list.Columns.Add("File / link", 240);
        _list.ContextMenuStrip = _listMenu;
        _list.ItemActivate += (_, _) => Ui.Guard("Open history item", OpenSelected);
        _list.Resize += (_, _) => Ui.Guard("Resize list columns", FitLastColumn);

        _emptyHint.Text = "No captures yet. Click a tile above, or press the capture shortcut from anywhere.";
        _emptyHint.ForeColor = Theme.SubtleText;
        _emptyHint.BackColor = Theme.Surface;
        _emptyHint.TextAlign = ContentAlignment.MiddleCenter;
        _emptyHint.Dock = DockStyle.Fill;
        _emptyHint.Visible = false;
        _emptyHint.AllowDrop = true;

        host.Controls.Add(_emptyHint);
        host.Controls.Add(_list);
        _emptyHint.BringToFront();
        return host;
    }

    private Control BuildBottomBar()
    {
        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 3,
            RowCount = 1,
            Margin = new Padding(0, 8, 0, 0),
        };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var openFolder = BarButton("Open folder");
        openFolder.Click += (_, _) => Ui.Guard("Open folder", () => Ui.OpenFolder(_services.Settings.Current.SaveFolder));
        var settings = BarButton("Settings");
        settings.Click += (_, _) => Ui.Guard("Open settings", () => _openSettings(SettingsTab.General));

        _tip.AutoSize = true;
        _tip.Anchor = AnchorStyles.Right;
        _tip.LinkColor = Theme.Accent;
        _tip.ActiveLinkColor = Theme.AccentPressed;
        _tip.ForeColor = Theme.SubtleText;
        _tip.LinkBehavior = LinkBehavior.HoverUnderline;
        _tip.Margin = new Padding(8, 8, 0, 0);
        _tip.LinkClicked += (_, _) => Ui.Guard("Open hotkey settings", () => _openSettings(SettingsTab.Hotkeys));

        bar.Controls.Add(openFolder, 0, 0);
        bar.Controls.Add(settings, 1, 0);
        bar.Controls.Add(_tip, 2, 0);
        return bar;
    }

    private static Button BarButton(string text)
    {
        var b = new Button
        {
            Text = text,
            AutoSize = true,
            MinimumSize = new Size(96, 30),
            FlatStyle = FlatStyle.Flat,
            BackColor = Theme.Surface,
            ForeColor = Theme.Text,
            Margin = new Padding(0, 0, 8, 0),
            Cursor = Cursors.Hand,
            UseVisualStyleBackColor = false,
        };
        b.FlatAppearance.BorderColor = Theme.Border;
        b.FlatAppearance.MouseOverBackColor = Theme.AccentLight;
        return b;
    }

    private void BuildListMenu()
    {
        ToolStripMenuItem Item(string text, Action action, bool bold = false)
        {
            var item = new ToolStripMenuItem(text);
            if (bold) item.Font = new Font(item.Font, FontStyle.Bold);
            item.Click += (_, _) => Ui.Guard(text, action);
            return item;
        }

        var open = Item("Open in editor", OpenSelected, bold: true);
        var copyImage = Item("Copy image", () => Ui.GuardAsync("Copy image", CopySelectedImageAsync));
        var copyPath = Item("Copy file path", () => { if (Selected?.FilePath is { } p) Ui.SetClipboardText(p); });
        var copyLink = Item("Copy link", () => { if (Selected?.Url is { } u) Ui.SetClipboardText(u); });
        var getLink = Item("Get temp link", () => Ui.GuardAsync("Get temp link", UploadSelectedAsync));
        var showFolder = Item("Show in folder", () => { if (Selected?.FilePath is { } p) Ui.ShowInFolder(p); });
        var remove = Item("Remove from history", () => { if (Selected is { } e) _services.History.Remove(e); });
        var clear = Item("Clear history", ClearHistory);

        _listMenu.Items.AddRange(new ToolStripItem[]
        {
            open, copyImage, copyPath, copyLink, getLink, showFolder, new ToolStripSeparator(), remove, clear,
        });
        _listMenu.Opening += (_, e) => Ui.Guard("History menu", () =>
        {
            var entry = Selected;
            bool hasFile = entry?.FilePath is { } p && File.Exists(p);
            open.Enabled = hasFile;
            open.Text = hasFile || entry?.Url is null ? "Open in editor" : "Open link";
            if (!hasFile && entry?.Url is not null) open.Enabled = true;
            copyImage.Enabled = hasFile;
            copyPath.Enabled = entry?.FilePath is not null;
            copyLink.Enabled = !string.IsNullOrEmpty(entry?.Url);
            getLink.Enabled = hasFile;
            showFolder.Enabled = hasFile;
            remove.Enabled = entry is not null;
            clear.Enabled = _services.History.Entries.Count > 0;
        });
    }

    // ------------------------------------------------------------------------------------------------
    // Settings sync
    // ------------------------------------------------------------------------------------------------

    private void UpdateSetting(string what, Action<AppSettings> apply)
    {
        if (_syncing) return;
        try
        {
            apply(_services.Settings.Current);
            _services.Settings.Save();
        }
        catch (Exception ex)
        {
            Log.Error($"Saving the {what} option failed.", ex);
        }
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { if (IsHandleCreated) BeginInvoke(SyncFromSettings); return; }
        SyncFromSettings();
    }

    private void SyncFromSettings()
    {
        _syncing = true;
        try
        {
            var s = _services.Settings.Current;
            _delay.SelectedIndex = Array.IndexOf(Delays, s.CaptureDelaySeconds);
            _format.SelectedIndex = s.ImageFormat switch { ImageFormatKind.Png => 0, ImageFormatKind.Jpeg => 1, _ => -1 };
            _quality.Visible = s.ImageFormat == ImageFormatKind.Jpeg;

            int qIndex = _qualityValues.IndexOf(s.JpegQuality);
            if (qIndex < 0)
            {
                _qualityValues.Add(s.JpegQuality);
                _quality.Items.Add(QualityText(s.JpegQuality));
                qIndex = _qualityValues.Count - 1;
            }
            _quality.SelectedIndex = qIndex;

            _afterCapture.SelectedIndex = Array.FindIndex(MainFormChoices.AfterCapture, c => c.Value == s.AfterCapture);

            foreach (var (mode, tile) in _tiles)
            {
                var hotkey = HotkeyAction.For(mode).DisplayText(s);
                tile.Hint = string.IsNullOrEmpty(hotkey) ? "No shortcut" : hotkey;
            }

            var region = HotkeyAction.For(CaptureMode.Region).DisplayText(s);
            if (string.IsNullOrEmpty(region))
            {
                _tip.Text = "Tip: set a capture shortcut in Settings";
                _tip.LinkArea = new LinkArea(_tip.Text.IndexOf("Settings", StringComparison.Ordinal), "Settings".Length);
            }
            else
            {
                _tip.Text = $"Tip: {region} works from anywhere";
                _tip.LinkArea = new LinkArea(5, region.Length);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Syncing the main window with settings failed.", ex);
        }
        finally
        {
            _syncing = false;
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Capture & files
    // ------------------------------------------------------------------------------------------------

    private void StartCapture(CaptureMode mode) =>
        Ui.GuardAsync($"Capture {mode}", () => _services.Workflow.RunAsync(mode));

    private void HookDragDrop(Control control)
    {
        if (control != this && control is not (ListView or Label or Panel or TableLayoutPanel or FlowLayoutPanel)) return;
        control.AllowDrop = true;
        control.DragEnter += OnDragEnter;
        control.DragDrop += OnDragDrop;
        foreach (Control child in control.Controls) HookDragDrop(child);
    }

    private static string[] DroppedImages(DragEventArgs e) =>
        e.Data?.GetData(DataFormats.FileDrop) is string[] files ? files.Where(Ui.IsImageFile).ToArray() : Array.Empty<string>();

    private void OnDragEnter(object? sender, DragEventArgs e)
    {
        try { e.Effect = DroppedImages(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None; }
        catch (Exception ex) { Log.Error("Drag enter failed.", ex); }
    }

    private void OnDragDrop(object? sender, DragEventArgs e)
    {
        try
        {
            var files = DroppedImages(e);
            // Defer so Explorer is released from the drag operation before the editor opens.
            BeginInvoke(() =>
            {
                foreach (var file in files.Take(10)) _services.Workflow.OpenFile(file);
            });
        }
        catch (Exception ex)
        {
            Log.Error("Drop failed.", ex);
        }
    }

    // ------------------------------------------------------------------------------------------------
    // History list
    // ------------------------------------------------------------------------------------------------

    private HistoryEntry? Selected => _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as HistoryEntry : null;

    private void OnHistoryChanged(object? sender, EventArgs e)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { if (IsHandleCreated) BeginInvoke(RefreshHistory); return; }
        RefreshHistory();
    }

    private void RefreshHistory()
    {
        try
        {
            if (_thumbIndex.Count > MaxCachedThumbnails) InitThumbnails();

            var entries = _services.History.Entries.ToList();
            var pending = new List<string>();
            _list.BeginUpdate();
            try
            {
                _list.Items.Clear();
                foreach (var entry in entries)
                {
                    int image;
                    if (string.IsNullOrEmpty(entry.FilePath)) image = LinkImage;
                    else if (!_thumbIndex.TryGetValue(entry.FilePath, out image))
                    {
                        image = LoadingImage;
                        pending.Add(entry.FilePath);
                    }

                    var item = new ListViewItem(FormatTime(entry.Timestamp), image) { Tag = entry };
                    item.SubItems.Add(entry.Width > 0 ? $"{entry.Width} Ã— {entry.Height}" : "");
                    item.SubItems.Add(DescribeTarget(entry));
                    item.ToolTipText = entry.FilePath ?? entry.Url ?? "";
                    _list.Items.Add(item);
                }
            }
            finally
            {
                _list.EndUpdate();
            }
            _emptyHint.Visible = entries.Count == 0;
            FitLastColumn();
            if (pending.Count > 0) LoadThumbnails(pending.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        }
        catch (Exception ex)
        {
            Log.Error("Refreshing the history list failed.", ex);
        }
    }

    private static string FormatTime(DateTime t)
    {
        var today = DateTime.Today;
        if (t.Date == today) return "Today " + t.ToString("HH:mm:ss", CultureInfo.CurrentCulture);
        if (t.Date == today.AddDays(-1)) return "Yesterday " + t.ToString("HH:mm", CultureInfo.CurrentCulture);
        return t.ToString("g", CultureInfo.CurrentCulture);
    }

    private static string DescribeTarget(HistoryEntry e)
    {
        var file = string.IsNullOrEmpty(e.FilePath) ? null : Path.GetFileName(e.FilePath);
        if (file is not null && !string.IsNullOrEmpty(e.Url)) return $"{file}  Â·  {e.Url}";
        return file ?? e.Url ?? "(clipboard)";
    }

    private void FitLastColumn()
    {
        if (_list.Columns.Count < 3) return;
        int used = _list.Columns[0].Width + _list.Columns[1].Width;
        int width = _list.ClientSize.Width - used - 4;
        _list.Columns[2].Width = Math.Max(120 * DeviceDpi / 96, width);
    }

    private void InitThumbnails()
    {
        _loadVersion++;
        _thumbIndex.Clear();
        _thumbs.Images.Clear();
        foreach (var img in _thumbImages) img.Dispose();
        _thumbImages.Clear();
        _thumbs.ImageSize = _thumbSize;
        AddThumb(Placeholder(null));
        AddThumb(Placeholder(Theme.Glyph.Link));
        AddThumb(Placeholder(Theme.Glyph.Picture));
    }

    private void AddThumb(Image image)
    {
        _thumbs.Images.Add(image);
        _thumbImages.Add(image);
    }

    private Bitmap Placeholder(string? glyph)
    {
        var bmp = new Bitmap(_thumbSize.Width, _thumbSize.Height);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        var r = new RectangleF(1, 2, bmp.Width - 3, bmp.Height - 5);
        using (var path = Theme.RoundedRect(r, 4))
        using (var fill = new SolidBrush(Color.FromArgb(0xEE, 0xF2, 0xF7)))
            g.FillPath(fill, path);
        if (glyph is not null)
        {
            using var font = new Font(Theme.IconFontName, bmp.Height * 0.36f, GraphicsUnit.Pixel);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            using var brush = new SolidBrush(Theme.SubtleText);
            g.DrawString(glyph, font, brush, r, sf);
        }
        return bmp;
    }

    private async void LoadThumbnails(List<string> paths)
    {
        int version = ++_loadVersion;
        var size = _thumbSize;
        foreach (var path in paths)
        {
            Bitmap? thumb;
            try
            {
                thumb = await Task.Run(() => MakeThumbnail(path, size));
            }
            catch (Exception ex)
            {
                Log.Warn($"Thumbnail for {path} failed.", ex);
                thumb = null;
            }

            if (IsDisposed || version != _loadVersion)
            {
                thumb?.Dispose();
                return;
            }

            try
            {
                int index = MissingImage;
                if (thumb is not null)
                {
                    AddThumb(thumb);
                    index = _thumbs.Images.Count - 1;
                }
                _thumbIndex[path] = index;
                foreach (ListViewItem item in _list.Items)
                    if (item.Tag is HistoryEntry e && string.Equals(e.FilePath, path, StringComparison.OrdinalIgnoreCase))
                        item.ImageIndex = index;
            }
            catch (Exception ex)
            {
                Log.Error("Applying a thumbnail failed.", ex);
            }
        }
    }

    /// <summary>Background thread: decodes and letterboxes a thumbnail, or null if the file is gone.</summary>
    private static Bitmap? MakeThumbnail(string path, Size size)
    {
        if (!File.Exists(path)) return null;
        using var ms = new MemoryStream(File.ReadAllBytes(path));
        using var img = Image.FromStream(ms, false, false);
        var thumb = new Bitmap(size.Width, size.Height);
        using var g = Graphics.FromImage(thumb);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float scale = Math.Min((size.Width - 4f) / img.Width, (size.Height - 6f) / img.Height);
        scale = Math.Min(scale, 1f);
        float w = Math.Max(1, img.Width * scale), h = Math.Max(1, img.Height * scale);
        var dest = new RectangleF((size.Width - w) / 2, (size.Height - h) / 2, w, h);
        g.DrawImage(img, dest);
        using var pen = new Pen(Color.FromArgb(40, 0, 0, 0));
        g.DrawRectangle(pen, dest.X, dest.Y, dest.Width - 1, dest.Height - 1);
        return thumb;
    }

    private void OpenSelected()
    {
        var entry = Selected;
        if (entry is null) return;
        if (!string.IsNullOrEmpty(entry.FilePath) && File.Exists(entry.FilePath))
            _services.Workflow.OpenFile(entry.FilePath);
        else if (!string.IsNullOrEmpty(entry.Url))
            Ui.OpenUrl(entry.Url);
        else
            _services.Notifications.Show("File not found", "That capture is no longer on disk.", NotificationKind.Warning);
    }

    private async Task CopySelectedImageAsync()
    {
        if (Selected?.FilePath is not { } path) return;
        using var bmp = await Task.Run(() => Ui.LoadBitmapNoLock(path));
        _services.Output.CopyImageToClipboard(bmp);
    }

    private async Task UploadSelectedAsync()
    {
        var entry = Selected;
        if (entry?.FilePath is not { } path) return;
        var oldTip = _tip.Text;
        var oldArea = _tip.LinkArea;
        _tip.Text = "Uploadingâ€¦";
        _tip.LinkArea = new LinkArea(0, 0);
        try
        {
            using var bmp = await Task.Run(() => Ui.LoadBitmapNoLock(path));
            var info = new CaptureInfo(entry.Mode, new Rectangle(0, 0, bmp.Width, bmp.Height), entry.Timestamp, entry.WindowTitle);
            if (_services.Workflow is CaptureWorkflow workflow)
            {
                await workflow.UploadAndCopyLinkAsync(bmp, info);
            }
            else
            {
                var result = await _services.Upload.UploadAsync(bmp, info);
                if (result.Success && result.Url is { } url)
                {
                    Ui.SetClipboardText(url);
                    _services.Notifications.Show("Link copied", url, NotificationKind.Success);
                }
                else
                {
                    _services.Notifications.Show("Upload failed", result.Error ?? "Unknown error", NotificationKind.Error);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("Uploading a history item failed.", ex);
            _services.Notifications.Show("Upload failed", ex.Message, NotificationKind.Error);
        }
        finally
        {
            if (!IsDisposed && _tip.Text == "Uploadingâ€¦")
            {
                _tip.Text = oldTip;
                _tip.LinkArea = oldArea;
            }
        }
    }

    private void ClearHistory()
    {
        if (_services.History.Entries.Count == 0) return;
        var answer = MessageBox.Show(this, "Remove all entries from the recent captures list?\nThe image files are not deleted.",
            "Clear history", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (answer == DialogResult.OK) _services.History.Clear();
    }

    // ------------------------------------------------------------------------------------------------
    // Window lifetime
    // ------------------------------------------------------------------------------------------------

    /// <inheritdoc />
    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Ui.Guard("Size list columns", SizeColumnsToContent);
    }

    /// <inheritdoc />
    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Ui.Guard("Size list columns", SizeColumnsToContent);
    }

    /// <summary>Sizes the fixed columns from the current font, which is DPI-correct at any scale.</summary>
    private void SizeColumnsToContent()
    {
        int pad = LogicalToDeviceUnits(16);
        _list.Columns[0].Width = _thumbSize.Width + TextRenderer.MeasureText("Yesterday 00:00:00", _list.Font).Width + pad;
        _list.Columns[1].Width = TextRenderer.MeasureText("8888 × 8888", _list.Font).Width + pad;
        FitLastColumn();
    }

    /// <inheritdoc />
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!AllowClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            Ui.Guard("Tray hint", ShowHideHintOnce);
        }
        base.OnFormClosing(e);
    }

    private void ShowHideHintOnce()
    {
        if (File.Exists(HideHintMarker)) return;
        File.WriteAllText(HideHintMarker, DateTime.Now.ToString("o", CultureInfo.InvariantCulture));
        var hotkey = HotkeyAction.For(CaptureMode.Region).DisplayText(_services.Settings.Current);
        _services.Notifications.Show("QuickShot is still running",
            string.IsNullOrEmpty(hotkey)
                ? "It lives in the tray. Click the tray icon to capture."
                : $"It lives in the tray. Press {hotkey} or click the tray icon to capture.");
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _services.Settings.Changed -= OnSettingsChanged;
            _services.History.Changed -= OnHistoryChanged;
            _loadVersion++;
            _listMenu.Dispose();
            _thumbs.Dispose();
            foreach (var img in _thumbImages) img.Dispose();
        }
        base.Dispose(disposing);
    }
}
