using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using QuickShot.Core;

namespace QuickShot.UI;

/// <summary>
/// A large flat tile button with an icon glyph, a label and a small hint line (the hotkey).
/// Keeps Button semantics (focus, Enter/Space, accessibility) but paints itself.
/// </summary>
public sealed class TileButton : Button
{
    private bool _hover, _pressed;
    private string _glyph = string.Empty;
    private string _hint = string.Empty;
    private Font? _glyphFont, _hintFont;
    private float _fontKey;

    /// <summary>Creates a tile.</summary>
    public TileButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        BackColor = Theme.Surface;
        ForeColor = Theme.Text;
        Cursor = Cursors.Hand;
        UseVisualStyleBackColor = false;
    }

    /// <summary>Icon glyph (Segoe MDL2 / Fluent code point).</summary>
    public string Glyph { get => _glyph; set { _glyph = value; Invalidate(); } }

    /// <summary>Small secondary text under the label (e.g. the hotkey).</summary>
    public string Hint { get => _hint; set { _hint = value ?? string.Empty; Invalidate(); } }

    /// <inheritdoc />
    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }

    /// <inheritdoc />
    protected override void OnMouseLeave(EventArgs e) { _hover = _pressed = false; Invalidate(); base.OnMouseLeave(e); }

    /// <inheritdoc />
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } base.OnMouseDown(e); }

    /// <inheritdoc />
    protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }

    /// <inheritdoc />
    protected override void OnFontChanged(EventArgs e) { DisposeFonts(); base.OnFontChanged(e); }

    private void EnsureFonts()
    {
        if (_glyphFont is not null && Math.Abs(_fontKey - Font.Size) < 0.01f) return;
        DisposeFonts();
        _fontKey = Font.Size;
        _glyphFont = new Font(Theme.IconFontName, Font.Size * 2.1f, FontStyle.Regular, Font.Unit);
        _hintFont = new Font(Font.FontFamily, Font.Size * 0.82f, FontStyle.Regular, Font.Unit);
    }

    private void DisposeFonts()
    {
        _glyphFont?.Dispose(); _glyphFont = null;
        _hintFont?.Dispose(); _hintFont = null;
    }

    /// <inheritdoc />
    protected override void OnPaint(PaintEventArgs e)
    {
        try
        {
            EnsureFonts();
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? Theme.Background);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            float scale = DeviceDpi / 96f;
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using var path = Theme.RoundedRect(r, 8 * scale);
            var fill = _pressed ? Theme.AccentLight : _hover ? Color.FromArgb(0xF0, 0xF7, 0xFE) : Theme.Surface;
            using (var b = new SolidBrush(fill)) g.FillPath(b, path);
            var borderColor = _hover || Focused ? Theme.Accent : Theme.Border;
            using (var p = new Pen(borderColor, Focused ? 2 * scale : 1)) g.DrawPath(p, path);

            int glyphH = (int)(_glyphFont!.GetHeight(g) * 1.05f);
            int labelH = TextRenderer.MeasureText(g, "Ag", Font).Height;
            int hintH = string.IsNullOrEmpty(_hint) ? 0 : TextRenderer.MeasureText(g, "Ag", _hintFont).Height;
            int gap = (int)(4 * scale);
            int total = glyphH + gap + labelH + hintH;
            int y = Math.Max(0, (Height - total) / 2);

            var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding
                        | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
            TextRenderer.DrawText(g, _glyph, _glyphFont, new Rectangle(0, y, Width, glyphH), Theme.Accent, flags);
            y += glyphH + gap;
            TextRenderer.DrawText(g, Text, Font, new Rectangle(2, y, Width - 4, labelH), Theme.Text, flags);
            y += labelH;
            if (hintH > 0)
                TextRenderer.DrawText(g, _hint, _hintFont, new Rectangle(2, y, Width - 4, hintH), Theme.SubtleText, flags);
        }
        catch (Exception ex)
        {
            Log.Error("TileButton paint failed.", ex);
        }
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing) DisposeFonts();
        base.Dispose(disposing);
    }
}

/// <summary>A row of toggle buttons where exactly one is selected (e.g. [PNG | JPG]).</summary>
public sealed class SegmentedControl : FlowLayoutPanel
{
    private readonly List<RadioButton> _buttons = new();
    private bool _suppress;

    /// <summary>Raised when the user picks a segment (not when <see cref="SelectedIndex"/> is set in code).</summary>
    public event EventHandler? SelectedIndexChanged;

    /// <summary>Creates the control with the given segment labels.</summary>
    public SegmentedControl(params string[] items)
    {
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        WrapContents = false;
        Margin = new Padding(0, 3, 12, 3);
        Padding = Padding.Empty;
        foreach (var item in items)
        {
            var rb = new RadioButton
            {
                Text = item,
                Appearance = Appearance.Button,
                FlatStyle = FlatStyle.Flat,
                AutoSize = true,
                MinimumSize = new Size(40, 26),
                TextAlign = ContentAlignment.MiddleCenter,
                Margin = new Padding(0),
                Padding = new Padding(6, 0, 6, 0),
                BackColor = Theme.Surface,
                ForeColor = Theme.Text,
                Cursor = Cursors.Hand,
                TabStop = true,
            };
            rb.FlatAppearance.BorderColor = Theme.Border;
            rb.FlatAppearance.CheckedBackColor = Theme.Accent;
            rb.FlatAppearance.MouseOverBackColor = Theme.AccentLight;
            rb.CheckedChanged += OnCheckedChanged;
            _buttons.Add(rb);
            Controls.Add(rb);
        }
    }

    /// <summary>Selected segment, or -1 if none.</summary>
    public int SelectedIndex
    {
        get => _buttons.FindIndex(b => b.Checked);
        set
        {
            _suppress = true;
            try
            {
                for (int i = 0; i < _buttons.Count; i++) _buttons[i].Checked = i == value;
            }
            finally { _suppress = false; }
        }
    }

    private void OnCheckedChanged(object? sender, EventArgs e)
    {
        try
        {
            if (sender is not RadioButton rb) return;
            rb.ForeColor = rb.Checked ? Color.White : Theme.Text;
            rb.FlatAppearance.MouseOverBackColor = rb.Checked ? Theme.AccentHover : Theme.AccentLight;
            if (rb.Checked && !_suppress) SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            Log.Error("Segmented control change failed.", ex);
        }
    }
}
