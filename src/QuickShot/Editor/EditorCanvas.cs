using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace QuickShot.Editor;

/// <summary>
/// Scrollable, zoomable view of an <see cref="EditorDocument"/> that routes mouse input to the active tool.
/// Ctrl+wheel zooms around the cursor, the wheel alone scrolls (Shift+wheel sideways); middle-drag or Space+drag pans; Alt+drag raises <see cref="DragOutRequested"/>.
/// </summary>
public sealed class EditorCanvas : ScrollableControl
{
    private const float MinZoom = 0.05f, MaxZoom = 16f;
    private static readonly Color Backdrop = Color.FromArgb(232, 234, 237);
    private static readonly Color Accent = Color.FromArgb(30, 136, 229);

    private readonly Dictionary<ToolKind, EditorTool> _tools = new();
    private EditorTool _tool;
    private Bitmap? _composite;
    private bool _compositeDirty = true;
    private Annotation? _live;
    private Annotation? _selected;
    private float _zoom = 1f;
    private bool _panning;
    private Point _panStart, _panScrollStart;
    private Point _dragOrigin;
    private bool _altDragArmed;

    public EditorCanvas(EditorDocument document)
    {
        Document = document;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        AutoScroll = true;
        BackColor = Backdrop;
        TabStop = true;
        Document.Changed += OnDocumentChanged;
        _tool = GetTool(ToolKind.Select);
        UpdateScrollSize();
    }

    public EditorDocument Document { get; private set; }

    /// <summary>Shows another screenshot. Commit or cancel the active tool first.</summary>
    public void SetDocument(EditorDocument document)
    {
        if (ReferenceEquals(document, Document)) return;
        Selected = null;
        _live = null;
        Document.Changed -= OnDocumentChanged;
        Document = document;
        Document.Changed += OnDocumentChanged;
        _compositeDirty = true;
        UpdateScrollSize();
        Invalidate();
    }

    /// <summary>Colour for new annotations.</summary>
    public Color CurrentColor { get; set; } = Color.Red;

    /// <summary>Stroke width for new annotations.</summary>
    public int StrokeWidth { get; set; } = 4;

    public ToolKind CurrentTool { get; private set; } = ToolKind.Select;

    public EditorTool ActiveTool => _tool;

    /// <summary>True while Space is held (Space+drag pans).</summary>
    public bool SpaceHeld { get; set; }

    public float DpiScale => DeviceDpi / 96f;

    /// <summary>Raised when the zoom changes.</summary>
    public event EventHandler? ZoomChanged;

    /// <summary>Raised when the selected annotation changes.</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>Raised when a tool wants to show (or clear, with null) a hint in the status bar.</summary>
    public event Action<string?>? StatusHint;

    /// <summary>Raised when the user Alt+drags the image out of the window.</summary>
    public event EventHandler? DragOutRequested;

    public float Zoom => _zoom;

    public bool IsEditingText => _tool is TextTool { IsEditing: true };

    public Annotation? Selected
    {
        get => _selected;
        set
        {
            if (ReferenceEquals(_selected, value)) return;
            if (_selected is not null) InvalidateImage(_selected.RenderBounds);
            _selected = value;
            if (_selected is not null) InvalidateImage(_selected.RenderBounds);
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal void RaiseStatusHint(string? text) => StatusHint?.Invoke(text);

    // ---------------------------------------------------------------- tools

    private EditorTool GetTool(ToolKind kind)
    {
        if (_tools.TryGetValue(kind, out var t)) return t;
        t = kind switch
        {
            ToolKind.Select => new SelectTool(this),
            ToolKind.Line => new LineTool(this, arrow: false),
            ToolKind.Arrow => new LineTool(this, arrow: true),
            ToolKind.Pen => new FreehandTool(this, highlighter: false),
            ToolKind.Highlighter => new FreehandTool(this, highlighter: true),
            ToolKind.Text => new TextTool(this),
            ToolKind.Step => new StepTool(this),
            ToolKind.Crop => new CropTool(this),
            _ => new RectTool(this, kind),
        };
        _tools[kind] = t;
        return t;
    }

    public void SetTool(ToolKind kind)
    {
        if (kind == CurrentTool) return;
        _tool.Deactivate();
        CurrentTool = kind;
        _tool = GetTool(kind);
        if (kind != ToolKind.Select) Selected = null;
        Cursor = _tool.Cursor;
        Invalidate();
    }

    /// <summary>Marks an annotation as being edited live (drawn on top instead of from the cached composite).</summary>
    internal void SetLive(Annotation? a)
    {
        _live = a;
        _compositeDirty = true;
        Invalidate();
    }

    private void OnDocumentChanged(bool baseChanged)
    {
        _compositeDirty = true;
        if (_selected is not null && !Document.Annotations.Contains(_selected)) Selected = null;
        if (baseChanged)
        {
            UpdateScrollSize();
            ZoomChanged?.Invoke(this, EventArgs.Empty);
        }
        Invalidate();
    }

    // ---------------------------------------------------------------- geometry

    private int Margin2 => (int)(16 * DpiScale);

    private Size ContentSize => new(
        (int)Math.Ceiling(Document.Size.Width * _zoom) + Margin2 * 2,
        (int)Math.Ceiling(Document.Size.Height * _zoom) + Margin2 * 2);

    private void UpdateScrollSize() => AutoScrollMinSize = ContentSize;

    /// <summary>Client position of image pixel (0,0).</summary>
    private PointF Origin
    {
        get
        {
            var c = ContentSize;
            float x = ClientSize.Width > c.Width ? (ClientSize.Width - c.Width) / 2f : AutoScrollPosition.X;
            float y = ClientSize.Height > c.Height ? (ClientSize.Height - c.Height) / 2f : AutoScrollPosition.Y;
            return new PointF(x + Margin2, y + Margin2);
        }
    }

    public PointF ClientToImage(Point p)
    {
        var o = Origin;
        return new PointF((p.X - o.X) / _zoom, (p.Y - o.Y) / _zoom);
    }

    public PointF ImageToClient(PointF p)
    {
        var o = Origin;
        return new PointF(o.X + p.X * _zoom, o.Y + p.Y * _zoom);
    }

    /// <summary>Invalidates the client area covering an image-space rectangle.</summary>
    public void InvalidateImage(RectangleF r)
    {
        var a = ImageToClient(r.Location);
        var rc = Rectangle.FromLTRB((int)Math.Floor(a.X) - 2, (int)Math.Floor(a.Y) - 2,
            (int)Math.Ceiling(a.X + r.Width * _zoom) + 3, (int)Math.Ceiling(a.Y + r.Height * _zoom) + 3);
        Invalidate(rc);
    }

    // ---------------------------------------------------------------- zoom

    /// <summary>Zoom that fits the whole image in the viewport (never above 100%).</summary>
    public float FitZoom()
    {
        float w = Math.Max(1, ClientSize.Width - Margin2 * 2);
        float h = Math.Max(1, ClientSize.Height - Margin2 * 2);
        return Math.Min(1f, Math.Min(w / Document.Size.Width, h / Document.Size.Height));
    }

    public void FitToWindow() => SetZoom(FitZoom(), null);

    public void ZoomBy(float factor, Point? anchor = null) => SetZoom(_zoom * factor, anchor);

    /// <summary>Sets the zoom, keeping the image point under <paramref name="anchor"/> (client coords) fixed.</summary>
    public void SetZoom(float zoom, Point? anchor)
    {
        zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        if (Math.Abs(zoom - 1f) < 0.02f) zoom = 1f;
        if (IsEditingText) _tool.Commit();
        var a = anchor ?? new Point(ClientSize.Width / 2, ClientSize.Height / 2);
        var imgPt = ClientToImage(a);
        _zoom = zoom;
        UpdateScrollSize();
        // Scroll so imgPt lands back under the anchor.
        float sx = Margin2 + imgPt.X * _zoom - a.X;
        float sy = Margin2 + imgPt.Y * _zoom - a.Y;
        AutoScrollPosition = new Point((int)Math.Max(0, sx), (int)Math.Max(0, sy));
        Invalidate();
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---------------------------------------------------------------- painting

    private void EnsureComposite()
    {
        if (!_compositeDirty && _composite is not null && _composite.Size == Document.Size) return;
        _composite?.Dispose();
        _composite = null;
        var skip = _live is null ? null : new[] { _live };
        using var flat = Document.RenderFlattened(skip);
        // PArgb draws noticeably faster when scaled to the screen.
        _composite = flat.Clone(new Rectangle(Point.Empty, flat.Size), PixelFormat.Format32bppPArgb);
        _compositeDirty = false;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        try
        {
            EnsureComposite();
        }
        catch (Exception ex)
        {
            QuickShot.Core.Log.Error("Editor composite failed", ex);
            return;
        }
        var o = Origin;
        var size = new SizeF(Document.Size.Width * _zoom, Document.Size.Height * _zoom);
        var dest = new RectangleF(o, size);

        // Soft shadow around the page.
        using (var sh = new SolidBrush(Color.FromArgb(40, 0, 0, 0)))
            g.FillRectangle(sh, dest.X + 2, dest.Y + 3, dest.Width, dest.Height);

        // Only draw the visible part of the image.
        var clip = RectangleF.Intersect(dest, e.ClipRectangle);
        if (clip.Width > 0 && clip.Height > 0 && _composite is not null)
        {
            var src = new RectangleF((clip.X - o.X) / _zoom, (clip.Y - o.Y) / _zoom, clip.Width / _zoom, clip.Height / _zoom);
            // Snap the source to whole pixels so nearest-neighbour zooms stay crisp and aligned.
            var srcI = Rectangle.FromLTRB((int)Math.Floor(src.Left), (int)Math.Floor(src.Top),
                (int)Math.Ceiling(src.Right), (int)Math.Ceiling(src.Bottom));
            srcI.Intersect(new Rectangle(Point.Empty, _composite.Size));
            var destI = new RectangleF(o.X + srcI.X * _zoom, o.Y + srcI.Y * _zoom, srcI.Width * _zoom, srcI.Height * _zoom);
            g.InterpolationMode = _zoom >= 1f ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(_composite, destI, srcI, GraphicsUnit.Pixel);
            g.PixelOffsetMode = PixelOffsetMode.Default;
            g.InterpolationMode = InterpolationMode.Bilinear;
        }

        // Live annotation, tool overlay and selection in image coordinates.
        var state = g.Save();
        g.SetClip(dest);
        g.TranslateTransform(o.X, o.Y);
        g.ScaleTransform(_zoom, _zoom);
        try
        {
            if (_live is not null)
            {
                EditorDocument.PrepareGraphics(g);
                _live.Draw(g, Document);
            }
            g.ResetClip();
            _tool.DrawOverlay(g);
            if (_selected is not null) DrawSelection(g, _selected);
        }
        catch (Exception ex)
        {
            QuickShot.Core.Log.Warn("Editor overlay paint failed", ex);
        }
        g.Restore(state);
    }

    private void DrawSelection(Graphics g, Annotation a)
    {
        var r = a.Bounds;
        float pad = (a is PathAnnotation p ? p.EffectiveWidth : a.StrokeWidth) / 2f + 3f / _zoom;
        r.Inflate(pad, pad);
        float px = 1f / _zoom;
        g.SmoothingMode = SmoothingMode.None;
        using (var white = new Pen(Color.White, 1f * px)) g.DrawRectangle(white, r.X, r.Y, r.Width, r.Height);
        using (var pen = new Pen(Accent, 1f * px) { DashStyle = DashStyle.Dash }) g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
    }

    // ---------------------------------------------------------------- mouse

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (!IsEditingText && !Focused) Focus();
        if (e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && SpaceHeld))
        {
            _panning = true;
            _panStart = e.Location;
            _panScrollStart = new Point(-AutoScrollPosition.X, -AutoScrollPosition.Y);
            Cursor = Cursors.SizeAll;
            return;
        }
        if (e.Button == MouseButtons.Left && ModifierKeys.HasFlag(Keys.Alt))
        {
            _altDragArmed = true;
            _dragOrigin = e.Location;
            return;
        }
        SafeTool(() => _tool.OnMouseDown(ClientToImage(e.Location), e));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_panning)
        {
            AutoScrollPosition = new Point(_panScrollStart.X - (e.X - _panStart.X), _panScrollStart.Y - (e.Y - _panStart.Y));
            Invalidate();
            return;
        }
        if (_altDragArmed)
        {
            var drag = SystemInformation.DragSize;
            if (Math.Abs(e.X - _dragOrigin.X) > drag.Width || Math.Abs(e.Y - _dragOrigin.Y) > drag.Height)
            {
                _altDragArmed = false;
                DragOutRequested?.Invoke(this, EventArgs.Empty);
            }
            return;
        }
        SafeTool(() => _tool.OnMouseMove(ClientToImage(e.Location), e));
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_panning)
        {
            _panning = false;
            Cursor = SpaceHeld ? Cursors.Hand : _tool.Cursor;
            return;
        }
        _altDragArmed = false;
        SafeTool(() => _tool.OnMouseUp(ClientToImage(e.Location), e));
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button == MouseButtons.Left) SafeTool(() => _tool.OnDoubleClick(ClientToImage(e.Location)));
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        HandleWheel(e.Delta, e.Location, ModifierKeys);
        if (e is HandledMouseEventArgs h) h.Handled = true;
    }

    /// <summary>Ctrl+wheel zooms around the cursor, Shift+wheel scrolls sideways, the wheel alone scrolls up and down.</summary>
    internal void HandleWheel(int delta, Point location, Keys modifiers)
    {
        if (modifiers.HasFlag(Keys.Control))
        {
            ZoomBy(delta > 0 ? 1.25f : 0.8f, location);
            return;
        }
        if (IsEditingText) _tool.Commit();
        var p = AutoScrollPosition; // reads negative, is set positive
        AutoScrollPosition = modifiers.HasFlag(Keys.Shift) ? new Point(-p.X - delta, -p.Y) : new Point(-p.X, -p.Y - delta);
        Invalidate();
    }

    protected override void OnScroll(ScrollEventArgs se)
    {
        if (IsEditingText) _tool.Commit();
        base.OnScroll(se);
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Invalidate();
    }

    /// <summary>Updates the cursor for Space-pan mode.</summary>
    public void RefreshCursor() => Cursor = SpaceHeld ? Cursors.Hand : _tool.Cursor;

    private void SafeTool(Action action)
    {
        try { action(); }
        catch (Exception ex)
        {
            QuickShot.Core.Log.Error("Editor tool failed", ex);
            _tool.Cancel();
            Invalidate();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Document.Changed -= OnDocumentChanged;
            _composite?.Dispose();
            _composite = null;
        }
        base.Dispose(disposing);
    }
}
