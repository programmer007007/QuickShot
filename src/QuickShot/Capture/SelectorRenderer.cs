using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace QuickShot.Capture;

/// <summary>
/// Everything the overlay draws in one frame, in client (= snapshot pixel) coordinates. Built by the
/// form's input state machine, compared with the previous frame to find dirty areas, and painted by
/// <see cref="SelectorRenderer"/>. Strings are pre-formatted so painting does not allocate.
/// </summary>
internal record struct SelectorFrame
{
    public float Scale;

    public bool HasCursor;
    public Point Cursor;

    /// <summary>The drag rectangle, or the hovered window/monitor; empty for none.</summary>
    public Rectangle Active;
    /// <summary>True when <see cref="Active"/> is a hover highlight rather than a drag.</summary>
    public bool ActiveIsHover;

    public Rectangle Label;
    public string? LabelText;

    public bool ShowMagnifier;
    public Rectangle Magnifier;
    public Rectangle Zoom;
    public Color PixelColor;
    public string? CoordText;
    public string? ColorText;

    public Rectangle Hint;
    public float HintAlpha;
    public string? HintText;

    public Rectangle Toast;
    public float ToastAlpha;
    public string? ToastText;
}

/// <summary>
/// Owns the overlay's bitmaps and GDI+ resources, computes layout rectangles and paints a
/// <see cref="SelectorFrame"/>. Has no input state.
/// </summary>
internal sealed class SelectorRenderer : IDisposable
{
    /// <summary>Number of source pixels across the magnifier (odd, so there is a centre pixel).</summary>
    public const int ZoomCells = 15;
    private const float BaseZoomCell = 8f;

    private static readonly Color Accent = Color.FromArgb(0x1E, 0x88, 0xE5);

    private readonly Bitmap _bright;
    private readonly Bitmap _dim;
    private readonly Rectangle _imageRect;

    private readonly SolidBrush _accentBrush = new(Accent);
    private readonly SolidBrush _whiteBrush = new(Color.White);
    private readonly SolidBrush _blackBrush = new(Color.Black);
    private readonly SolidBrush _crosshairBrush = new(Color.FromArgb(150, Accent));
    private readonly SolidBrush _gridBrush = new(Color.FromArgb(45, 255, 255, 255));
    private readonly SolidBrush _panelBrush = new(Color.FromArgb(215, 24, 24, 24));
    private readonly SolidBrush _scratchBrush = new(Color.White); // colour is set before each use
    private readonly GraphicsPath _path = new();
    private readonly StringFormat _format;
    private readonly Bitmap _measureBitmap = new(1, 1);
    private readonly Graphics _measure;
    private readonly Dictionary<int, Font> _fonts = new();

    /// <summary>Prepares the bright (PArgb copy) and dimmed versions of <paramref name="snapshot"/>. The snapshot is not retained.</summary>
    public SelectorRenderer(Bitmap snapshot)
    {
        _imageRect = new Rectangle(0, 0, snapshot.Width, snapshot.Height);
        _bright = new Bitmap(snapshot.Width, snapshot.Height, PixelFormat.Format32bppPArgb);
        _dim = new Bitmap(snapshot.Width, snapshot.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(_bright))
        {
            PrepareBlit(g);
            g.DrawImage(snapshot, _imageRect, _imageRect, GraphicsUnit.Pixel);
        }
        using (var g = Graphics.FromImage(_dim))
        {
            PrepareBlit(g);
            g.DrawImage(_bright, _imageRect, _imageRect, GraphicsUnit.Pixel);
            g.CompositingMode = CompositingMode.SourceOver;
            using var shade = new SolidBrush(Color.FromArgb(120, 0, 0, 0));
            g.FillRectangle(shade, _imageRect);
        }

        _format = (StringFormat)StringFormat.GenericTypographic.Clone();
        _format.FormatFlags |= StringFormatFlags.NoClip | StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces;
        _measure = Graphics.FromImage(_measureBitmap);
        _measure.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
    }

    /// <summary>Size of the frozen snapshot in pixels.</summary>
    public Size ImageSize => _imageRect.Size;

    /// <summary>Colour of the snapshot pixel at <paramref name="p"/> (clamped to the image).</summary>
    public Color GetPixel(Point p)
    {
        int x = Math.Clamp(p.X, 0, _imageRect.Width - 1);
        int y = Math.Clamp(p.Y, 0, _imageRect.Height - 1);
        var c = _bright.GetPixel(x, y);
        return Color.FromArgb(255, c.R, c.G, c.B);
    }

    // ---- metrics & layout ----------------------------------------------------------------------

    /// <summary>Scales a 96-DPI length to device pixels (at least 1).</summary>
    public static int Px(float value, float scale) => Math.Max(1, (int)MathF.Round(value * scale));

    private static int BorderWidth(float scale) => Px(2, scale);
    private static int HandleSize(float scale) => Px(7, scale) | 1;

    /// <summary>How far selection decorations (border, handles) extend beyond/into the selection rectangle.</summary>
    public static int SelectionMargin(float scale) => HandleSize(scale) / 2 + BorderWidth(scale) + 2;

    private Font GetFont(float scale)
    {
        int key = (int)MathF.Round(scale * 100);
        if (!_fonts.TryGetValue(key, out var font))
        {
            font = new Font("Segoe UI", 12f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            _fonts[key] = font;
        }
        return font;
    }

    private Size MeasureText(string text, float scale)
    {
        var font = GetFont(scale);
        var s = _measure.MeasureString(text, font, PointF.Empty, _format);
        return new Size((int)MathF.Ceiling(s.Width), (int)MathF.Ceiling(Math.Max(s.Height, font.GetHeight(_measure))));
    }

    /// <summary>Places the "W × H" label above the selection's top-left corner, or inside it if there is no room.</summary>
    public Rectangle LayoutLabel(Rectangle active, string text, float scale, Rectangle monitor)
    {
        var t = MeasureText(text, scale);
        int padX = Px(6, scale), padY = Px(3, scale), gap = Px(4, scale) + BorderWidth(scale);
        var r = new Rectangle(active.X, active.Y - gap - t.Height - padY * 2, t.Width + padX * 2, t.Height + padY * 2);
        if (r.Y < monitor.Top) r.Y = active.Y + gap;
        if (r.Right > monitor.Right) r.X = monitor.Right - r.Width;
        if (r.X < monitor.Left) r.X = monitor.Left;
        return r;
    }

    /// <summary>Places the magnifier next to the cursor, flipping sides to stay on the monitor.</summary>
    public Rectangle LayoutMagnifier(Point cursor, float scale, Rectangle monitor, out Rectangle zoom)
    {
        int cell = Px(BaseZoomCell, scale);
        int zoomSize = cell * ZoomCells;
        int pad = Px(6, scale);
        int lineH = MeasureText("0", scale).Height;
        int width = zoomSize + 2;
        int height = zoomSize + 2 + pad * 2 + lineH * 2 + Px(2, scale);
        int offset = Px(24, scale);

        int x = cursor.X + offset;
        if (x + width > monitor.Right) x = cursor.X - offset - width;
        int y = cursor.Y + offset;
        if (y + height > monitor.Bottom) y = cursor.Y - offset - height;
        x = Math.Clamp(x, monitor.Left, Math.Max(monitor.Left, monitor.Right - width));
        y = Math.Clamp(y, monitor.Top, Math.Max(monitor.Top, monitor.Bottom - height));

        zoom = new Rectangle(x + 1, y + 1, zoomSize, zoomSize);
        return new Rectangle(x, y, width, height);
    }

    /// <summary>Places the hint bar at the top centre of <paramref name="monitor"/>.</summary>
    public Rectangle LayoutHint(string text, float scale, Rectangle monitor)
    {
        var t = MeasureText(text, scale);
        int w = t.Width + Px(28, scale), h = t.Height + Px(14, scale);
        return new Rectangle(monitor.Left + (monitor.Width - w) / 2, monitor.Top + Px(16, scale), w, h);
    }

    /// <summary>Places the toast centred below the hint bar.</summary>
    public Rectangle LayoutToast(string text, float scale, Rectangle monitor, Rectangle hint)
    {
        var t = MeasureText(text, scale);
        int w = t.Width + Px(32, scale), h = t.Height + Px(18, scale);
        return new Rectangle(monitor.Left + (monitor.Width - w) / 2, hint.Bottom + Px(12, scale), w, h);
    }

    // ---- painting ------------------------------------------------------------------------------

    /// <summary>Paints every layer of <paramref name="f"/> that intersects <paramref name="clip"/>.</summary>
    public void Paint(Graphics g, Rectangle clip, in SelectorFrame f)
    {
        // 1. Frozen background: dimmed everywhere, bright inside the active rectangle.
        var saved = g.Save();
        PrepareBlit(g);
        var bg = Rectangle.Intersect(clip, _imageRect);
        if (bg != clip) g.FillRectangle(_blackBrush, clip);
        if (bg.Width > 0 && bg.Height > 0) g.DrawImage(_dim, bg, bg, GraphicsUnit.Pixel);
        var bright = Rectangle.Intersect(Rectangle.Intersect(f.Active, clip), _imageRect);
        if (bright.Width > 0 && bright.Height > 0) g.DrawImage(_bright, bright, bright, GraphicsUnit.Pixel);
        g.Restore(saved);

        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        // 2. Decorations, back to front.
        if (!f.Active.IsEmpty) DrawSelectionFrame(g, clip, f.Active, f.ActiveIsHover, f.Scale);
        if (f.HasCursor) DrawCrosshair(g, clip, f.Cursor);
        if (f.LabelText is not null && f.Label.IntersectsWith(clip)) DrawLabel(g, f.Label, f.LabelText, f.Scale);
        if (f.HintText is not null && f.HintAlpha > 0.01f && f.Hint.IntersectsWith(clip))
            DrawPanelText(g, f.Hint, f.HintText, f.HintAlpha, f.Scale, Px(8, f.Scale));
        if (f.ToastText is not null && f.ToastAlpha > 0.01f && f.Toast.IntersectsWith(clip))
            DrawPanelText(g, f.Toast, f.ToastText, f.ToastAlpha, f.Scale, Px(10, f.Scale));
        if (f.ShowMagnifier && f.Magnifier.IntersectsWith(clip)) DrawMagnifier(g, f);
    }

    private static void PrepareBlit(Graphics g)
    {
        g.CompositingMode = CompositingMode.SourceCopy;
        g.CompositingQuality = CompositingQuality.HighSpeed;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.SmoothingMode = SmoothingMode.None;
    }

    private void DrawSelectionFrame(Graphics g, Rectangle clip, Rectangle r, bool hover, float scale)
    {
        int m = SelectionMargin(scale);
        var outer = Rectangle.Inflate(r, m, m);
        if (!outer.IntersectsWith(clip)) return;

        int bw = BorderWidth(scale);
        FillOutline(g, _accentBrush, Rectangle.Inflate(r, bw, bw), bw);
        if (hover) return;

        int hs = HandleSize(scale), half = hs / 2;
        DrawHandle(g, r.Left - half, r.Top - half, hs);
        DrawHandle(g, r.Right - half - 1, r.Top - half, hs);
        DrawHandle(g, r.Left - half, r.Bottom - half - 1, hs);
        DrawHandle(g, r.Right - half - 1, r.Bottom - half - 1, hs);
    }

    private void DrawHandle(Graphics g, int x, int y, int size)
    {
        g.FillRectangle(_accentBrush, x, y, size, size);
        g.FillRectangle(_whiteBrush, x + 1, y + 1, size - 2, size - 2);
    }

    private void DrawCrosshair(Graphics g, Rectangle clip, Point p)
    {
        if (p.X >= clip.Left && p.X < clip.Right) g.FillRectangle(_crosshairBrush, p.X, clip.Top, 1, clip.Height);
        if (p.Y >= clip.Top && p.Y < clip.Bottom) g.FillRectangle(_crosshairBrush, clip.Left, p.Y, clip.Width, 1);
    }

    private void DrawLabel(Graphics g, Rectangle r, string text, float scale)
    {
        g.FillRectangle(_panelBrush, r);
        g.DrawString(text, GetFont(scale), _whiteBrush, r.X + Px(6, scale), r.Y + Px(3, scale), _format);
    }

    private void DrawPanelText(Graphics g, Rectangle r, string text, float alpha, float scale, int radius)
    {
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        _scratchBrush.Color = Color.FromArgb((int)(200 * alpha), 24, 24, 24);
        BuildRoundedRect(r, radius);
        g.FillPath(_scratchBrush, _path);
        g.SmoothingMode = smoothing;

        var font = GetFont(scale);
        var t = _measure.MeasureString(text, font, PointF.Empty, _format);
        _scratchBrush.Color = Color.FromArgb((int)(255 * alpha), 240, 240, 240);
        g.DrawString(text, font, _scratchBrush, r.X + (r.Width - t.Width) / 2f, r.Y + (r.Height - t.Height) / 2f, _format);
    }

    private void DrawMagnifier(Graphics g, in SelectorFrame f)
    {
        var box = f.Magnifier;
        var zoom = f.Zoom;
        int cell = zoom.Width / ZoomCells;
        int half = ZoomCells / 2;

        g.FillRectangle(_panelBrush, box);
        g.FillRectangle(_blackBrush, zoom);

        // Nearest-neighbour zoom of the pixels around the cursor (partially outside the image at edges).
        var src = new Rectangle(f.Cursor.X - half, f.Cursor.Y - half, ZoomCells, ZoomCells);
        var visible = Rectangle.Intersect(src, _imageRect);
        if (visible.Width > 0 && visible.Height > 0)
        {
            var dest = new Rectangle(zoom.X + (visible.X - src.X) * cell, zoom.Y + (visible.Y - src.Y) * cell,
                visible.Width * cell, visible.Height * cell);
            var saved = g.Save();
            PrepareBlit(g);
            g.DrawImage(_bright, dest, visible, GraphicsUnit.Pixel);
            g.Restore(saved);
        }

        // Pixel grid and centre pixel.
        for (int i = 1; i < ZoomCells; i++)
        {
            g.FillRectangle(_gridBrush, zoom.X + i * cell, zoom.Y, 1, zoom.Height);
            g.FillRectangle(_gridBrush, zoom.X, zoom.Y + i * cell, zoom.Width, 1);
        }
        var centre = new Rectangle(zoom.X + half * cell, zoom.Y + half * cell, cell, cell);
        FillOutline(g, _blackBrush, Rectangle.Inflate(centre, 1, 1), 1);
        FillOutline(g, _whiteBrush, centre, 1);
        FillOutline(g, _accentBrush, box, 1);

        // Info: position and colour.
        var font = GetFont(f.Scale);
        int pad = Px(6, f.Scale);
        float lineH = font.GetHeight(g);
        int y = zoom.Bottom + pad;
        if (f.CoordText is not null)
            g.DrawString(f.CoordText, font, _whiteBrush, box.X + pad, y, _format);
        int sw = (int)lineH - 2;
        int sy = y + (int)lineH + Px(2, f.Scale) + 1;
        _scratchBrush.Color = f.PixelColor;
        g.FillRectangle(_whiteBrush, box.X + pad, sy, sw, sw);
        g.FillRectangle(_scratchBrush, box.X + pad + 1, sy + 1, sw - 2, sw - 2);
        if (f.ColorText is not null)
            g.DrawString(f.ColorText, font, _whiteBrush, box.X + pad + sw + Px(5, f.Scale), sy - 1, _format);
    }

    /// <summary>Fills a <paramref name="thickness"/>-pixel outline just inside <paramref name="r"/>.</summary>
    private static void FillOutline(Graphics g, Brush b, Rectangle r, int thickness)
    {
        g.FillRectangle(b, r.X, r.Y, r.Width, thickness);
        g.FillRectangle(b, r.X, r.Bottom - thickness, r.Width, thickness);
        g.FillRectangle(b, r.X, r.Y + thickness, thickness, r.Height - 2 * thickness);
        g.FillRectangle(b, r.Right - thickness, r.Y + thickness, thickness, r.Height - 2 * thickness);
    }

    private void BuildRoundedRect(Rectangle r, int radius)
    {
        int d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        _path.Reset();
        _path.AddArc(r.X, r.Y, d, d, 180, 90);
        _path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        _path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        _path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        _path.CloseFigure();
    }

    /// <summary>Releases the bitmaps and all GDI+ objects.</summary>
    public void Dispose()
    {
        _bright.Dispose();
        _dim.Dispose();
        _accentBrush.Dispose();
        _whiteBrush.Dispose();
        _blackBrush.Dispose();
        _crosshairBrush.Dispose();
        _gridBrush.Dispose();
        _panelBrush.Dispose();
        _scratchBrush.Dispose();
        _path.Dispose();
        _format.Dispose();
        _measure.Dispose();
        _measureBitmap.Dispose();
        foreach (var font in _fonts.Values) font.Dispose();
        _fonts.Clear();
    }
}
