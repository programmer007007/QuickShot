using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace QuickShot.Editor;

/// <summary>Colours and fonts of the editor's light theme.</summary>
internal static class EditorTheme
{
    public static readonly Color Accent = Color.FromArgb(0x1E, 0x88, 0xE5);
    public static readonly Color AccentHover = Color.FromArgb(0x19, 0x76, 0xD2);
    public static readonly Color AccentPressed = Color.FromArgb(0x15, 0x65, 0xC0);
    public static readonly Color AccentLight = Color.FromArgb(0xDC, 0xEB, 0xFA);
    public static readonly Color Bar = Color.FromArgb(0xFA, 0xFA, 0xFB);
    public static readonly Color Bar2 = Color.FromArgb(0xF2, 0xF3, 0xF5);
    public static readonly Color Hover = Color.FromArgb(0xE4, 0xE7, 0xEB);
    public static readonly Color Pressed = Color.FromArgb(0xD3, 0xD8, 0xDE);
    public static readonly Color Border = Color.FromArgb(0xC9, 0xCE, 0xD4);
    public static readonly Color Text = Color.FromArgb(0x20, 0x24, 0x28);
    public static readonly Color TextDim = Color.FromArgb(0x6B, 0x72, 0x7A);
    public static readonly Color Error = Color.FromArgb(0xC6, 0x28, 0x28);
    public static readonly Color LinkPanel = Color.FromArgb(0xEE, 0xF5, 0xFD);
    public static readonly Color TranslatePanel = Color.FromArgb(0xEF, 0xF7, 0xF2);

    private static string? _glyphFamily;

    /// <summary>"Segoe Fluent Icons" on Windows 11, else "Segoe MDL2 Assets".</summary>
    public static string GlyphFamily
    {
        get
        {
            if (_glyphFamily is not null) return _glyphFamily;
            using var installed = new InstalledFontCollection();
            _glyphFamily = installed.Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
            return _glyphFamily;
        }
    }

    public static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0.5f) { path.AddRectangle(r); return path; }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

/// <summary>Flat toolbar button with an icon (font glyph or painted) and an optional label. Never takes focus.</summary>
internal sealed class EditorButton : Control
{
    private bool _hover, _pressed, _checked, _primary;
    private string? _glyph;

    public EditorButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
        AutoSize = true;
        Margin = new Padding(2);
        Cursor = Cursors.Hand;
        BackColor = Color.Transparent;
    }

    /// <summary>Icon glyph from the Segoe MDL2/Fluent icon font.</summary>
    public string? Glyph { get => _glyph; set { _glyph = value; Invalidate(); } }

    /// <summary>Custom icon painter: (graphics, icon rectangle, foreground colour).</summary>
    public Action<Graphics, RectangleF, Color>? IconPainter { get; set; }

    /// <summary>Show only the icon (square button).</summary>
    public bool IconOnly { get; set; }

    /// <summary>Accent-filled primary style.</summary>
    public bool Primary { get => _primary; set { _primary = value; Invalidate(); } }

    /// <summary>Toggle state (tool buttons).</summary>
    public bool Checked { get => _checked; set { if (_checked != value) { _checked = value; Invalidate(); } } }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        if (AutoSize) Parent?.PerformLayout();
        Invalidate();
    }

    private int Dpi(int v) => LogicalToDeviceUnits(v);

    public override Size GetPreferredSize(Size proposedSize)
    {
        int icon = Dpi(16);
        int h = Math.Max(Dpi(32), Font.Height + Dpi(12));
        if (IconOnly || string.IsNullOrEmpty(Text)) return new Size(h, h);
        int textW = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
        bool hasIcon = _glyph is not null || IconPainter is not null;
        int w = Dpi(10) + (hasIcon ? icon + Dpi(6) : 0) + textW + Dpi(12);
        return new Size(w, h);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; _pressed = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _pressed = false; Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        Color bg, fg;
        if (_primary)
        {
            bg = !Enabled ? Color.FromArgb(0x9C, 0xC7, 0xEE) : _pressed ? EditorTheme.AccentPressed : _hover ? EditorTheme.AccentHover : EditorTheme.Accent;
            fg = Color.White;
        }
        else
        {
            bg = _pressed ? EditorTheme.Pressed : _checked ? EditorTheme.AccentLight : _hover ? EditorTheme.Hover : Color.Transparent;
            fg = !Enabled ? Color.FromArgb(0xA8, 0xAD, 0xB3) : _checked ? EditorTheme.AccentPressed : EditorTheme.Text;
        }
        if (bg.A > 0)
        {
            using var path = EditorTheme.RoundedRect(rect, Dpi(4));
            using var b = new SolidBrush(bg);
            g.FillPath(b, path);
            if (_checked && !_primary)
            {
                using var p = new Pen(Color.FromArgb(0x90, EditorTheme.Accent), 1f);
                g.DrawPath(p, path);
            }
        }

        int icon = Dpi(16);
        bool textVisible = !IconOnly && !string.IsNullOrEmpty(Text);
        bool hasIcon = _glyph is not null || IconPainter is not null;
        float x = textVisible ? Dpi(10) : (Width - icon) / 2f;
        var iconRect = new RectangleF(x, (Height - icon) / 2f, icon, icon);
        if (IconPainter is not null)
        {
            IconPainter(g, iconRect, fg);
        }
        else if (_glyph is not null)
        {
            using var font = new Font(EditorTheme.GlyphFamily, icon * 0.78f, GraphicsUnit.Pixel);
            var r = Rectangle.Round(new RectangleF(iconRect.X - Dpi(4), iconRect.Y - Dpi(4), iconRect.Width + Dpi(8), iconRect.Height + Dpi(8)));
            TextRenderer.DrawText(g, _glyph, font, r, fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }
        if (textVisible)
        {
            float tx = hasIcon ? iconRect.Right + Dpi(6) : Dpi(10);
            var tr = new Rectangle((int)tx, 0, Width - (int)tx, Height);
            TextRenderer.DrawText(g, Text, Font, tr, fg, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }
    }
}

/// <summary>Two-or-more-option segmented toggle (e.g. [PNG | JPG]).</summary>
internal sealed class SegmentedToggle : Control
{
    private readonly string[] _options;
    private int _selected = -1, _hover = -1;

    public SegmentedToggle(params string[] options)
    {
        _options = options;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
        AutoSize = true;
        Cursor = Cursors.Hand;
        BackColor = Color.Transparent;
        Margin = new Padding(2, 4, 2, 4);
    }

    /// <summary>Index of the selected option; -1 for none.</summary>
    public int SelectedIndex
    {
        get => _selected;
        set { if (_selected != value) { _selected = value; Invalidate(); } }
    }

    /// <summary>Raised when the user picks an option.</summary>
    public event EventHandler? SelectedIndexChanged;

    private int SegmentWidth => Math.Max(LogicalToDeviceUnits(40),
        _options.Max(o => TextRenderer.MeasureText(o, Font).Width) + LogicalToDeviceUnits(10));

    public override Size GetPreferredSize(Size proposedSize) =>
        new(SegmentWidth * _options.Length + 1, Math.Max(LogicalToDeviceUnits(24), Font.Height + LogicalToDeviceUnits(8)));

    private int IndexAt(Point p) => Math.Clamp(p.X / Math.Max(1, Width / _options.Length), 0, _options.Length - 1);

    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int i = IndexAt(e.Location); if (i != _hover) { _hover = i; Invalidate(); } }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = -1; Invalidate(); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        int i = IndexAt(e.Location);
        if (i == _selected) return;
        SelectedIndex = i;
        SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var outer = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        float radius = LogicalToDeviceUnits(4);
        using (var path = EditorTheme.RoundedRect(outer, radius))
        using (var bg = new SolidBrush(Color.White))
            g.FillPath(bg, path);
        float segW = outer.Width / _options.Length;
        for (int i = 0; i < _options.Length; i++)
        {
            var seg = new RectangleF(outer.X + i * segW, outer.Y, segW, outer.Height);
            bool sel = i == _selected;
            if (sel || i == _hover)
            {
                using var path = EditorTheme.RoundedRect(RectangleF.Inflate(seg, -2, -2), radius - 1);
                using var b = new SolidBrush(sel ? EditorTheme.Accent : EditorTheme.Hover);
                g.FillPath(b, path);
            }
            TextRenderer.DrawText(g, _options[i], Font, Rectangle.Round(seg), sel ? Color.White : EditorTheme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
        using var border = new Pen(EditorTheme.Border);
        using var outline = EditorTheme.RoundedRect(outer, radius);
        g.DrawPath(border, outline);
    }
}

/// <summary>A colour swatch button.</summary>
internal sealed class ColorSwatch : Control
{
    private bool _hover, _checked;

    public ColorSwatch(Color color)
    {
        Swatch = color;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
        AutoSize = true;
        Cursor = Cursors.Hand;
        BackColor = Color.Transparent;
        Margin = new Padding(1, 4, 1, 4);
    }

    public Color Swatch { get; }

    public bool Checked { get => _checked; set { if (_checked != value) { _checked = value; Invalidate(); } } }

    public override Size GetPreferredSize(Size proposedSize) => new(LogicalToDeviceUnits(24), LogicalToDeviceUnits(24));

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float inset = LogicalToDeviceUnits(_checked ? 3 : _hover ? 3 : 4);
        var r = new RectangleF(inset, inset, Width - inset * 2 - 1, Height - inset * 2 - 1);
        if (_checked)
        {
            using var ring = new Pen(EditorTheme.Accent, LogicalToDeviceUnits(2));
            g.DrawEllipse(ring, 1, 1, Width - 3, Height - 3);
        }
        using (var b = new SolidBrush(Swatch)) g.FillEllipse(b, r);
        using var edge = new Pen(Color.FromArgb(70, 0, 0, 0));
        g.DrawEllipse(edge, r);
    }
}

/// <summary>Vector icons for the annotation tools, drawn in a 16×16 logical box.</summary>
internal static class ToolIcons
{
    public static Action<Graphics, RectangleF, Color> For(ToolKind kind) => kind switch
    {
        ToolKind.Select => Select,
        ToolKind.Rectangle => (g, r, c) => { using var p = P(c, r); g.DrawRectangle(p, X(r, 2), Y(r, 3.5f), S(r, 12), S(r, 9)); },
        ToolKind.Box => (g, r, c) =>
        {
            using var b = new SolidBrush(Color.FromArgb(110, c));
            g.FillRectangle(b, X(r, 2), Y(r, 3.5f), S(r, 12), S(r, 9));
            using var p = P(c, r, 1f); g.DrawRectangle(p, X(r, 2), Y(r, 3.5f), S(r, 12), S(r, 9));
        },
        ToolKind.Ellipse => (g, r, c) => { using var p = P(c, r); g.DrawEllipse(p, X(r, 1.5f), Y(r, 3), S(r, 13), S(r, 10)); },
        ToolKind.Line => (g, r, c) => { using var p = P(c, r); p.StartCap = p.EndCap = LineCap.Round; g.DrawLine(p, X(r, 2.5f), Y(r, 13.5f), X(r, 13.5f), Y(r, 2.5f)); },
        ToolKind.Arrow => Arrow,
        ToolKind.Pen => (g, r, c) =>
        {
            using var p = P(c, r); p.StartCap = p.EndCap = LineCap.Round;
            g.DrawBezier(p, X(r, 1.5f), Y(r, 12), X(r, 5), Y(r, 1), X(r, 9), Y(r, 17), X(r, 14.5f), Y(r, 4));
        },
        ToolKind.Highlighter => (g, r, c) =>
        {
            using var p = new Pen(Color.FromArgb(150, 255, 214, 0), S(r, 5)) { StartCap = LineCap.Square, EndCap = LineCap.Square };
            g.DrawLine(p, X(r, 3), Y(r, 11), X(r, 13), Y(r, 11));
            using var p2 = P(c, r); g.DrawLine(p2, X(r, 4), Y(r, 4), X(r, 12), Y(r, 4));
        },
        ToolKind.Text => (g, r, c) =>
        {
            using var f = new Font("Segoe UI", S(r, 14), FontStyle.Bold, GraphicsUnit.Pixel);
            using var b = new SolidBrush(c);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            g.DrawString("T", f, b, new RectangleF(r.X, r.Y + S(r, 0.5f), r.Width, r.Height), sf);
        },
        ToolKind.Step => (g, r, c) =>
        {
            using var b = new SolidBrush(c);
            g.FillEllipse(b, X(r, 1), Y(r, 1), S(r, 14), S(r, 14));
            using var f = new Font("Segoe UI", S(r, 10), FontStyle.Bold, GraphicsUnit.Pixel);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            g.DrawString("1", f, Brushes.White, new RectangleF(r.X, r.Y + S(r, 0.5f), r.Width, r.Height), sf);
        },
        ToolKind.Blur => (g, r, c) =>
        {
            for (int i = 0; i < 3; i++)
            {
                using var b = new SolidBrush(Color.FromArgb(60 + i * 60, c));
                float inset = 1 + i * 2.5f;
                g.FillEllipse(b, X(r, inset), Y(r, inset), S(r, 14 - inset * 2), S(r, 14 - inset * 2));
            }
        },
        ToolKind.Pixelate => (g, r, c) =>
        {
            for (int y = 0; y < 3; y++)
            for (int x = 0; x < 3; x++)
            {
                using var b = new SolidBrush(Color.FromArgb((x + y) % 2 == 0 ? 220 : 90, c));
                g.FillRectangle(b, X(r, 1.5f + x * 4.5f), Y(r, 1.5f + y * 4.5f), S(r, 4.2f), S(r, 4.2f));
            }
        },
        ToolKind.Crop => (g, r, c) =>
        {
            using var p = P(c, r);
            g.DrawLines(p, new[] { new PointF(X(r, 4), Y(r, 1)), new PointF(X(r, 4), Y(r, 12)), new PointF(X(r, 15), Y(r, 12)) });
            g.DrawLines(p, new[] { new PointF(X(r, 1), Y(r, 4)), new PointF(X(r, 12), Y(r, 4)), new PointF(X(r, 12), Y(r, 15)) });
        },
        _ => (_, _, _) => { },
    };

    private static float S(RectangleF r, float v) => v * r.Width / 16f;
    private static float X(RectangleF r, float v) => r.X + S(r, v);
    private static float Y(RectangleF r, float v) => r.Y + S(r, v);
    private static Pen P(Color c, RectangleF r, float w = 1.6f) => new(c, S(r, w)) { LineJoin = LineJoin.Round };

    private static void Select(Graphics g, RectangleF r, Color c)
    {
        var pts = new[]
        {
            new PointF(X(r, 3), Y(r, 1)), new PointF(X(r, 3), Y(r, 13.5f)), new PointF(X(r, 6.2f), Y(r, 10.4f)),
            new PointF(X(r, 8.6f), Y(r, 15)), new PointF(X(r, 10.6f), Y(r, 14)), new PointF(X(r, 8.3f), Y(r, 9.6f)),
            new PointF(X(r, 12.6f), Y(r, 9.6f)),
        };
        using var p = P(c, r, 1.3f);
        g.DrawPolygon(p, pts);
    }

    private static void Arrow(Graphics g, RectangleF r, Color c)
    {
        using var p = P(c, r, 1.8f);
        p.StartCap = LineCap.Round;
        g.DrawLine(p, X(r, 2.5f), Y(r, 13.5f), X(r, 10.5f), Y(r, 5.5f));
        using var b = new SolidBrush(c);
        g.FillPolygon(b, new[] { new PointF(X(r, 14.5f), Y(r, 1.5f)), new PointF(X(r, 6.5f), Y(r, 4)), new PointF(X(r, 12), Y(r, 9.5f)) });
    }
}
