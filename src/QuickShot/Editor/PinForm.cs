using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using QuickShot.Core;

namespace QuickShot.Editor;

/// <summary>
/// A borderless, always-on-top window showing a pinned screenshot. Left-drag moves, wheel zooms (25–400%),
/// Ctrl+wheel changes opacity (20–100%), double-click or Esc closes; right-click shows a menu.
/// </summary>
public sealed class PinForm : Form
{
    private const int Border = 1;
    private readonly Bitmap _image;
    private readonly PinService _owner;
    private readonly ContextMenuStrip _menu;
    private float _zoom = 1f;
    private bool _dragging;
    private Point _dragOffset;

    /// <summary>Takes ownership of <paramref name="image"/>.</summary>
    public PinForm(Bitmap image, Rectangle? screenBounds, PinService owner)
    {
        _image = image;
        _owner = owner;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        Icon = AppIcon.Get();
        Text = "QuickShot pin";
        BackColor = EditorTheme.Accent;
        KeyPreview = true;
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

        var size = new Size(image.Width + Border * 2, image.Height + Border * 2);
        Point location;
        if (screenBounds is { } b && b.Width > 0 && b.Height > 0)
        {
            location = new Point(b.X - Border, b.Y - Border);
        }
        else
        {
            var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            location = new Point(wa.X + (wa.Width - size.Width) / 2, wa.Y + (wa.Height - size.Height) / 2);
        }
        Bounds = new Rectangle(location, size);

        _menu = BuildMenu();
        ContextMenuStrip = _menu;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= EditorNative.CS_DROPSHADOW;
            cp.ExStyle |= EditorNative.WS_EX_TOOLWINDOW; // keep pins out of Alt+Tab
            return cp;
        }
    }

    private ContextMenuStrip BuildMenu()
    {
        var m = new ContextMenuStrip();
        m.Items.Add("Copy", null, (_, _) => Safe("Copy", () => Clipboard.SetImage(_image)));
        m.Items.Add("Save As…", null, (_, _) => Safe("Save As", SaveAs));
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Zoom 100%", null, (_, _) => SetZoom(1f, null));
        var opacity = new ToolStripMenuItem("Opacity");
        foreach (var pct in new[] { 100, 80, 60, 40, 20 })
        {
            var item = new ToolStripMenuItem($"{pct}%") { Tag = pct };
            item.Click += (_, _) => Opacity = pct / 100.0;
            opacity.DropDownItems.Add(item);
        }
        opacity.DropDownOpening += (_, _) =>
        {
            foreach (ToolStripMenuItem i in opacity.DropDownItems)
                i.Checked = Math.Abs((int)i.Tag! - Opacity * 100) < 3;
        };
        m.Items.Add(opacity);
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Close", null, (_, _) => Close());
        m.Items.Add("Close all pins", null, (_, _) => BeginInvoke(new Action(_owner.CloseAll)));
        return m;
    }

    private void Safe(string name, Action action)
    {
        try { action(); }
        catch (Exception ex)
        {
            Log.Error($"Pin action '{name}' failed", ex);
            MessageBox.Show(this, $"{name} failed: {ex.Message}", "QuickShot", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void SaveAs()
    {
        using var dlg = new SaveFileDialog
        {
            Filter = "PNG image (*.png)|*.png|JPEG image (*.jpg)|*.jpg;*.jpeg|Bitmap (*.bmp)|*.bmp",
            FileName = $"QuickShot_pin_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.png",
            AddExtension = true,
            OverwritePrompt = true,
        };
        var startFolder = _owner.Output?.GetSaveAsFolder();
        if (startFolder is not null) dlg.InitialDirectory = startFolder;
        bool top = TopMost;
        TopMost = false;
        try
        {
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
        }
        finally { TopMost = top; }
        var ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
        if (ext is ".jpg" or ".jpeg")
        {
            var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using var p = new EncoderParameters(1);
            p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 92L);
            using var rgb = new Bitmap(_image.Width, _image.Height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(rgb)) { g.Clear(Color.White); g.DrawImage(_image, 0, 0, _image.Width, _image.Height); }
            rgb.Save(dlg.FileName, codec, p);
        }
        else
        {
            _image.Save(dlg.FileName, ext == ".bmp" ? ImageFormat.Bmp : ImageFormat.Png);
        }
        _owner.Output?.RememberSaveAsFolder(dlg.FileName);
    }

    private void SetZoom(float zoom, Point? screenAnchor)
    {
        zoom = Math.Clamp(zoom, 0.25f, 4f);
        if (Math.Abs(zoom - 1f) < 0.04f) zoom = 1f;
        if (Math.Abs(zoom - _zoom) < 0.0001f) return;
        var anchor = screenAnchor ?? new Point(Left + Width / 2, Top + Height / 2);
        float ratio = zoom / _zoom;
        _zoom = zoom;
        var size = new Size((int)Math.Round(_image.Width * _zoom) + Border * 2, (int)Math.Round(_image.Height * _zoom) + Border * 2);
        var loc = new Point((int)Math.Round(anchor.X - (anchor.X - Left) * ratio), (int)Math.Round(anchor.Y - (anchor.Y - Top) * ratio));
        Bounds = new Rectangle(loc, size);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using (var pen = new Pen(EditorTheme.Accent)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        g.InterpolationMode = Math.Abs(_zoom - 1f) < 0.001f ? InterpolationMode.NearestNeighbor
            : _zoom > 1f ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(_image, new Rectangle(Border, Border, Width - Border * 2, Height - Border * 2),
            new Rectangle(Point.Empty, _image.Size), GraphicsUnit.Pixel);
    }

    protected override void OnPaintBackground(PaintEventArgs e) { /* everything is painted in OnPaint */ }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left && e.Clicks == 1)
        {
            _dragging = true;
            _dragOffset = e.Location;
            Cursor = Cursors.SizeAll;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging) return;
        var p = Cursor.Position;
        Location = new Point(p.X - _dragOffset.X, p.Y - _dragOffset.Y);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _dragging = false;
        Cursor = Cursors.Default;
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button == MouseButtons.Left) Close();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        int notches = Math.Sign(e.Delta);
        if (ModifierKeys.HasFlag(Keys.Control))
            Opacity = Math.Clamp(Math.Round(Opacity * 20 + notches) / 20.0, 0.2, 1.0);
        else
            SetZoom(_zoom * (notches > 0 ? 1.1f : 1 / 1.1f), Cursor.Position);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape: Close(); return true;
            case Keys.Control | Keys.C: Safe("Copy", () => Clipboard.SetImage(_image)); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _menu.Dispose();
            _image.Dispose();
        }
        base.Dispose(disposing);
    }
}
