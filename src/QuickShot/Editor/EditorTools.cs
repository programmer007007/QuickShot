using System.Drawing;
using System.Drawing.Drawing2D;

namespace QuickShot.Editor;

/// <summary>The annotation tools of the editor.</summary>
public enum ToolKind { Select, Rectangle, Box, Ellipse, Line, Arrow, Pen, Highlighter, Text, Step, Blur, Pixelate, Crop }

/// <summary>
/// Base class of the mouse-driven tool handlers. Points are in image pixels. A tool may draw a
/// transient overlay (previews, crop frame) in image coordinates.
/// </summary>
public abstract class EditorTool
{
    protected EditorTool(EditorCanvas canvas) => Canvas = canvas;

    protected EditorCanvas Canvas { get; }
    protected EditorDocument Doc => Canvas.Document;

    public virtual Cursor Cursor => Cursors.Cross;

    public virtual void OnMouseDown(PointF p, MouseEventArgs e) { }
    public virtual void OnMouseMove(PointF p, MouseEventArgs e) { }
    public virtual void OnMouseUp(PointF p, MouseEventArgs e) { }
    public virtual void OnDoubleClick(PointF p) { }

    /// <summary>Draws previews in image coordinates.</summary>
    public virtual void DrawOverlay(Graphics g) { }

    /// <summary>True while the tool holds an uncommitted operation that Enter would apply (e.g. a crop rectangle).</summary>
    public virtual bool HasPendingOperation => false;

    /// <summary>True while a mouse gesture is in progress.</summary>
    public virtual bool IsBusy => false;

    /// <summary>Applies the pending operation (Enter). Returns true if something was handled.</summary>
    public virtual bool Commit() => false;

    /// <summary>Cancels the current gesture/pending operation (Esc). Returns true if something was cancelled.</summary>
    public virtual bool Cancel() => false;

    /// <summary>Called when the user switches to another tool.</summary>
    public virtual void Deactivate() => Cancel();

    protected static PointF SnapAngle(PointF start, PointF p, double stepDegrees)
    {
        double dx = p.X - start.X, dy = p.Y - start.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        double step = stepDegrees * Math.PI / 180;
        double a = Math.Round(Math.Atan2(dy, dx) / step) * step;
        return new PointF((float)(start.X + Math.Cos(a) * len), (float)(start.Y + Math.Sin(a) * len));
    }

    protected static RectangleF RectFrom(PointF a, PointF b, bool square)
    {
        if (square)
        {
            float s = Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
            b = new PointF(a.X + Math.Sign(b.X - a.X) * s, a.Y + Math.Sign(b.Y - a.Y) * s);
        }
        return Annotation.Normalize(a, b);
    }
}

/// <summary>Select (V): click to select, drag to move, Delete to remove.</summary>
public sealed class SelectTool : EditorTool
{
    private Annotation? _dragging;
    private PointF _start, _last;

    public SelectTool(EditorCanvas canvas) : base(canvas) { }

    public override Cursor Cursor => Cursors.Default;
    public override bool IsBusy => _dragging is not null;

    public override void OnMouseDown(PointF p, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var hit = Doc.HitTest(p, 5f / Canvas.Zoom);
        Canvas.Selected = hit;
        if (hit is null) return;
        _dragging = hit;
        _start = _last = p;
        Canvas.SetLive(hit);
    }

    public override void OnMouseMove(PointF p, MouseEventArgs e)
    {
        if (_dragging is null)
        {
            Canvas.Cursor = Doc.HitTest(p, 5f / Canvas.Zoom) is null ? Cursors.Default : Cursors.SizeAll;
            return;
        }
        var before = _dragging.RenderBounds;
        _dragging.Offset(p.X - _last.X, p.Y - _last.Y);
        _last = p;
        Canvas.InvalidateImage(RectangleF.Union(before, _dragging.RenderBounds));
    }

    public override void OnMouseUp(PointF p, MouseEventArgs e)
    {
        if (_dragging is null) return;
        var a = _dragging;
        _dragging = null;
        Canvas.SetLive(null);
        float dx = _last.X - _start.X, dy = _last.Y - _start.Y;
        if (Math.Abs(dx) > 0.01f || Math.Abs(dy) > 0.01f)
            Doc.History.Execute(new MoveAnnotationCommand(Doc, a, dx, dy, alreadyApplied: true));
    }

    public override bool Cancel()
    {
        if (_dragging is null) return false;
        _dragging.Offset(_start.X - _last.X, _start.Y - _last.Y);
        _dragging = null;
        Canvas.SetLive(null);
        return true;
    }
}

/// <summary>Rectangle-dragged tools: rectangle, filled box, ellipse, blur, pixelate. Shift constrains to a square.</summary>
public sealed class RectTool : EditorTool
{
    private readonly ToolKind _kind;
    private PointF _start;
    private RectangleF? _rect;

    public RectTool(EditorCanvas canvas, ToolKind kind) : base(canvas) => _kind = kind;

    public override bool IsBusy => _rect is not null;

    public override void OnMouseDown(PointF p, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        _start = p;
        _rect = new RectangleF(p, SizeF.Empty);
    }

    public override void OnMouseMove(PointF p, MouseEventArgs e)
    {
        if (_rect is not { } old) return;
        var r = RectFrom(_start, p, Control.ModifierKeys.HasFlag(Keys.Shift));
        _rect = r;
        var inv = RectangleF.Union(old, r);
        inv.Inflate(Canvas.StrokeWidth * 2 + 4, Canvas.StrokeWidth * 2 + 4);
        Canvas.InvalidateImage(inv);
    }

    public override void OnMouseUp(PointF p, MouseEventArgs e)
    {
        if (_rect is not { } r) return;
        _rect = null;
        Canvas.InvalidateImage(Inflated(r));
        if (r.Width < 3 || r.Height < 3) return;
        var a = Create(r);
        Doc.History.Execute(new AddAnnotationCommand(Doc, a));
    }

    private Annotation Create(RectangleF r) => _kind switch
    {
        ToolKind.Box => new ShapeAnnotation(ShapeKind.FilledBox, r, Canvas.CurrentColor, Canvas.StrokeWidth),
        ToolKind.Ellipse => new ShapeAnnotation(ShapeKind.Ellipse, r, Canvas.CurrentColor, Canvas.StrokeWidth),
        ToolKind.Blur => new EffectAnnotation(EffectKind.Blur, r, Canvas.StrokeWidth),
        ToolKind.Pixelate => new EffectAnnotation(EffectKind.Pixelate, r, Canvas.StrokeWidth),
        _ => new ShapeAnnotation(ShapeKind.Rectangle, r, Canvas.CurrentColor, Canvas.StrokeWidth),
    };

    private RectangleF Inflated(RectangleF r) { r.Inflate(Canvas.StrokeWidth * 2 + 4, Canvas.StrokeWidth * 2 + 4); return r; }

    public override void DrawOverlay(Graphics g)
    {
        if (_rect is not { } r || r.Width < 1 || r.Height < 1) return;
        if (_kind is ToolKind.Blur or ToolKind.Pixelate)
        {
            // Effects are computed on release; show a light preview frame while dragging.
            using var fill = new HatchBrush(HatchStyle.Percent20, Color.FromArgb(120, 90, 90, 90), Color.FromArgb(60, 255, 255, 255));
            g.FillRectangle(fill, r);
            using var pen = new Pen(Color.FromArgb(220, 30, 136, 229), 1.5f / Canvas.Zoom) { DashStyle = DashStyle.Dash };
            g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
            return;
        }
        using var a = Create(r);
        EditorDocument.PrepareGraphics(g);
        a.Draw(g, Doc);
    }

    public override bool Cancel()
    {
        if (_rect is not { } r) return false;
        _rect = null;
        Canvas.InvalidateImage(Inflated(r));
        return true;
    }
}

/// <summary>Line (L) and Arrow (A). Shift snaps to 15° steps.</summary>
public sealed class LineTool : EditorTool
{
    private readonly bool _arrow;
    private LineAnnotation? _preview;

    public LineTool(EditorCanvas canvas, bool arrow) : base(canvas) => _arrow = arrow;

    public override bool IsBusy => _preview is not null;

    public override void OnMouseDown(PointF p, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        _preview = new LineAnnotation(p, p, _arrow, Canvas.CurrentColor, Canvas.StrokeWidth);
    }

    public override void OnMouseMove(PointF p, MouseEventArgs e)
    {
        if (_preview is null) return;
        var before = _preview.RenderBounds;
        _preview.End = Control.ModifierKeys.HasFlag(Keys.Shift) ? SnapAngle(_preview.Start, p, 15) : p;
        Canvas.InvalidateImage(RectangleF.Union(before, _preview.RenderBounds));
    }

    public override void OnMouseUp(PointF p, MouseEventArgs e)
    {
        if (_preview is null) return;
        var a = _preview;
        _preview = null;
        Canvas.InvalidateImage(a.RenderBounds);
        float dx = a.End.X - a.Start.X, dy = a.End.Y - a.Start.Y;
        if (dx * dx + dy * dy < 9) { a.Dispose(); return; }
        Doc.History.Execute(new AddAnnotationCommand(Doc, a));
    }

    public override void DrawOverlay(Graphics g)
    {
        if (_preview is null) return;
        EditorDocument.PrepareGraphics(g);
        _preview.Draw(g, Doc);
    }

    public override bool Cancel()
    {
        if (_preview is null) return false;
        Canvas.InvalidateImage(_preview.RenderBounds);
        _preview = null;
        return true;
    }
}

/// <summary>Pen (P) and Highlighter (H) freehand strokes.</summary>
public sealed class FreehandTool : EditorTool
{
    private static readonly Color HighlightYellow = Color.FromArgb(255, 255, 235, 0);
    private readonly bool _highlighter;
    private PathAnnotation? _path;
    private PointF _last;

    public FreehandTool(EditorCanvas canvas, bool highlighter) : base(canvas) => _highlighter = highlighter;

    public override bool IsBusy => _path is not null;

    public override void OnMouseDown(PointF p, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var color = _highlighter ? HighlightYellow : Canvas.CurrentColor;
        _path = new PathAnnotation(p, _highlighter, color, Canvas.StrokeWidth);
        _last = p;
        Canvas.InvalidateImage(_path.RenderBounds);
    }

    public override void OnMouseMove(PointF p, MouseEventArgs e)
    {
        if (_path is null) return;
        float dx = p.X - _last.X, dy = p.Y - _last.Y;
        if (dx * dx + dy * dy < Math.Pow(1.5 / Canvas.Zoom, 2)) return;
        _path.AddPoint(p);
        var seg = Annotation.Normalize(_last, p);
        float m = _path.EffectiveWidth + 4;
        seg.Inflate(m, m);
        _last = p;
        Canvas.InvalidateImage(seg);
    }

    public override void OnMouseUp(PointF p, MouseEventArgs e)
    {
        if (_path is null) return;
        var a = _path;
        _path = null;
        a.Smooth();
        Canvas.InvalidateImage(a.RenderBounds);
        Doc.History.Execute(new AddAnnotationCommand(Doc, a));
    }

    public override void DrawOverlay(Graphics g)
    {
        if (_path is null) return;
        EditorDocument.PrepareGraphics(g);
        _path.Draw(g, Doc);
    }

    public override bool Cancel()
    {
        if (_path is null) return false;
        Canvas.InvalidateImage(_path.RenderBounds);
        _path.Dispose();
        _path = null;
        return true;
    }
}

/// <summary>Numbered step (N): each click drops the next number.</summary>
public sealed class StepTool : EditorTool
{
    public StepTool(EditorCanvas canvas) : base(canvas) { }

    public override Cursor Cursor => Cursors.Hand;

    public override void OnMouseDown(PointF p, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var a = new StepAnnotation(p, Doc.NextStepNumber(), Canvas.CurrentColor, Canvas.StrokeWidth);
        Doc.History.Execute(new AddAnnotationCommand(Doc, a));
    }
}

/// <summary>Text (T): click to place an inline text box. Enter commits, Shift+Enter adds a line, Esc cancels.</summary>
public sealed class TextTool : EditorTool
{
    private TextBox? _box;
    private Font? _font;
    private PointF _anchor;
    private bool _closing;

    public TextTool(EditorCanvas canvas) : base(canvas) { }

    public override Cursor Cursor => Cursors.IBeam;

    /// <summary>True while the inline text box is open.</summary>
    public bool IsEditing => _box is not null;

    public override bool HasPendingOperation => IsEditing;

    public override void OnMouseDown(PointF p, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        if (IsEditing) { Commit(); return; }
        Begin(p);
    }

    private void Begin(PointF p)
    {
        _anchor = p;
        _font = TextAnnotation.CreateFont(Math.Max(6f, TextAnnotation.FontPixelsFor(Canvas.StrokeWidth) * Canvas.Zoom));
        var c = Canvas.CurrentColor;
        _box = new TextBox
        {
            Multiline = true,
            AcceptsReturn = true,
            AcceptsTab = false,
            WordWrap = false,
            BorderStyle = BorderStyle.None,
            Font = _font,
            ForeColor = c,
            BackColor = c.GetBrightness() > 0.75f ? Color.FromArgb(70, 70, 70) : Color.FromArgb(250, 250, 250),
            ScrollBars = ScrollBars.None,
        };
        var client = Canvas.ImageToClient(p);
        _box.Location = new Point((int)client.X, (int)client.Y);
        Resize();
        _box.TextChanged += (_, _) => Resize();
        _box.KeyDown += OnBoxKeyDown;
        _box.LostFocus += (_, _) =>
        {
            if (_closing) return;
            Canvas.BeginInvoke(new Action(() => { if (IsEditing) Commit(); }));
        };
        Canvas.Controls.Add(_box);
        _box.Focus();
    }

    private void Resize()
    {
        if (_box is null || _font is null) return;
        var text = _box.Text.Length == 0 ? "Wg" : _box.Text + "W";
        var size = TextRenderer.MeasureText(text, _font, Size.Empty, TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding);
        _box.Size = new Size(Math.Max(size.Width + 8, (int)(_font.Height * 2)), size.Height + 6);
    }

    private void OnBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter && !e.Shift)
        {
            e.SuppressKeyPress = true;
            e.Handled = true;
            Commit();
        }
        else if (e.KeyCode == Keys.Escape)
        {
            e.SuppressKeyPress = true;
            Cancel();
        }
    }

    public override bool Commit()
    {
        if (_box is null) return false;
        var text = _box.Text.TrimEnd('\r', '\n', ' ');
        Close();
        if (text.Length > 0)
        {
            var a = new TextAnnotation(_anchor, text, Canvas.CurrentColor, Canvas.StrokeWidth);
            Doc.History.Execute(new AddAnnotationCommand(Doc, a));
        }
        return true;
    }

    public override bool Cancel()
    {
        if (_box is null) return false;
        Close();
        return true;
    }

    private void Close()
    {
        if (_box is null) return;
        _closing = true;
        var box = _box;
        _box = null;
        Canvas.Controls.Remove(box);
        box.Dispose();
        _font?.Dispose();
        _font = null;
        _closing = false;
        if (!Canvas.IsDisposed) Canvas.Focus();
    }

    public override void Deactivate() => Commit();
}

/// <summary>Crop (C): drag a rectangle, Enter (or double-click) applies, Esc cancels. Undoable.</summary>
public sealed class CropTool : EditorTool
{
    private PointF _start;
    private bool _dragging;
    private RectangleF? _rect;

    public CropTool(EditorCanvas canvas) : base(canvas) { }

    public override bool HasPendingOperation => _rect is not null;
    public override bool IsBusy => _dragging;

    public override void OnMouseDown(PointF p, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        _start = Clamp(p);
        _dragging = true;
        _rect = new RectangleF(_start, SizeF.Empty);
        Canvas.Invalidate();
    }

    public override void OnMouseMove(PointF p, MouseEventArgs e)
    {
        if (!_dragging) return;
        _rect = RectFrom(_start, Clamp(p), Control.ModifierKeys.HasFlag(Keys.Shift));
        Canvas.Invalidate();
    }

    public override void OnMouseUp(PointF p, MouseEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        if (_rect is { } r && (r.Width < 2 || r.Height < 2)) _rect = null;
        Canvas.Invalidate();
        Canvas.RaiseStatusHint(_rect is null ? null : "Press Enter to crop, Esc to cancel");
    }

    public override void OnDoubleClick(PointF p)
    {
        if (_rect is { } r && r.Contains(p)) Commit();
    }

    private PointF Clamp(PointF p) =>
        new(Math.Clamp(p.X, 0, Doc.Size.Width), Math.Clamp(p.Y, 0, Doc.Size.Height));

    public override bool Commit()
    {
        if (_rect is not { } r) return false;
        _rect = null;
        var rect = Rectangle.Intersect(Rectangle.Round(r), new Rectangle(Point.Empty, Doc.Size));
        Canvas.RaiseStatusHint(null);
        if (rect.Width < 2 || rect.Height < 2 || rect.Size == Doc.Size) { Canvas.Invalidate(); return true; }
        Canvas.Selected = null;
        Doc.History.Execute(new CropCommand(Doc, rect));
        return true;
    }

    public override bool Cancel()
    {
        if (_rect is null && !_dragging) return false;
        _rect = null;
        _dragging = false;
        Canvas.RaiseStatusHint(null);
        Canvas.Invalidate();
        return true;
    }

    public override void DrawOverlay(Graphics g)
    {
        if (_rect is not { } r) return;
        var full = new RectangleF(PointF.Empty, Doc.Size);
        using (var region = new Region(full))
        {
            region.Exclude(r);
            using var dim = new SolidBrush(Color.FromArgb(140, 0, 0, 0));
            g.FillRegion(dim, region);
        }
        float px = 1f / Canvas.Zoom;
        using (var white = new Pen(Color.White, 1.5f * px))
            g.DrawRectangle(white, r.X, r.Y, r.Width, r.Height);
        using (var dash = new Pen(Color.FromArgb(30, 136, 229), 1.5f * px) { DashStyle = DashStyle.Dash })
            g.DrawRectangle(dash, r.X, r.Y, r.Width, r.Height);
        // Size label above the frame.
        string label = $"{(int)Math.Round(r.Width)} × {(int)Math.Round(r.Height)}";
        using var font = new Font("Segoe UI", 11f * px * Canvas.DpiScale, GraphicsUnit.Pixel);
        var size = g.MeasureString(label, font);
        var pos = new PointF(r.X, Math.Max(0, r.Y - size.Height - 4 * px));
        using (var bg = new SolidBrush(Color.FromArgb(200, 20, 20, 20)))
            g.FillRectangle(bg, pos.X, pos.Y, size.Width, size.Height);
        g.DrawString(label, font, Brushes.White, pos);
    }
}
