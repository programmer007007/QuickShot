using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace QuickShot.Editor;

/// <summary>
/// A vector object drawn over the base screenshot. Coordinates are in image pixels.
/// Annotations are mutable (moved/restyled through undoable commands) and may cache GDI resources.
/// </summary>
public abstract class Annotation : IDisposable
{
    /// <summary>Main colour.</summary>
    public Color Color { get; set; }

    /// <summary>Stroke width in image pixels (1–20); text size, step size and effect strength derive from it.</summary>
    public int StrokeWidth { get; set; }

    protected Annotation(Color color, int strokeWidth)
    {
        Color = color;
        StrokeWidth = Math.Clamp(strokeWidth, 1, 40);
    }

    /// <summary>Bounding box used for selection and invalidation (not inflated by the stroke).</summary>
    public abstract RectangleF Bounds { get; }

    /// <summary>Draws the annotation. <paramref name="g"/> is in image coordinates.</summary>
    public abstract void Draw(Graphics g, EditorDocument document);

    /// <summary>Translates the annotation.</summary>
    public abstract void Offset(float dx, float dy);

    /// <summary>True if the point (image pixels) touches the annotation.</summary>
    public virtual bool HitTest(PointF p, float tolerance)
    {
        var r = Bounds;
        r.Inflate(tolerance + StrokeWidth / 2f, tolerance + StrokeWidth / 2f);
        return r.Contains(p);
    }

    /// <summary>Bounds including stroke, arrowheads and antialiasing, for repainting.</summary>
    public virtual RectangleF RenderBounds
    {
        get
        {
            var r = Bounds;
            float m = StrokeWidth * 3 + 4;
            r.Inflate(m, m);
            return r;
        }
    }

    /// <summary>Releases cached resources.</summary>
    public virtual void Dispose() { }

    protected static bool OutlineHit(GraphicsPath path, PointF p, float width)
    {
        using var pen = new Pen(Color.Black, Math.Max(1f, width));
        return path.IsOutlineVisible(p, pen);
    }

    internal static RectangleF Normalize(PointF a, PointF b) =>
        RectangleF.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
}

/// <summary>The kind of a rectangle-based shape.</summary>
public enum ShapeKind { Rectangle, FilledBox, Ellipse }

/// <summary>Rectangle outline, filled/highlight box, or ellipse.</summary>
public sealed class ShapeAnnotation : Annotation
{
    public ShapeKind Kind { get; }
    public RectangleF Rect { get; set; }

    public ShapeAnnotation(ShapeKind kind, RectangleF rect, Color color, int width) : base(color, width)
    {
        Kind = kind;
        Rect = rect;
    }

    public override RectangleF Bounds => Rect;

    public override void Draw(Graphics g, EditorDocument document)
    {
        switch (Kind)
        {
            case ShapeKind.FilledBox:
            {
                // Semi-transparent fill so the box works as a highlight, with a solid thin edge.
                using var fill = new SolidBrush(Color.FromArgb(Color.A < 255 ? Color.A : 96, Color));
                g.FillRectangle(fill, Rect);
                break;
            }
            case ShapeKind.Rectangle:
            {
                using var pen = new Pen(Color, StrokeWidth) { LineJoin = LineJoin.Miter };
                g.DrawRectangle(pen, Rect.X, Rect.Y, Rect.Width, Rect.Height);
                break;
            }
            default:
            {
                using var pen = new Pen(Color, StrokeWidth);
                g.DrawEllipse(pen, Rect);
                break;
            }
        }
    }

    public override bool HitTest(PointF p, float tolerance)
    {
        if (Kind == ShapeKind.FilledBox) return base.HitTest(p, tolerance);
        using var path = new GraphicsPath();
        if (Kind == ShapeKind.Ellipse) path.AddEllipse(Rect); else path.AddRectangle(Rect);
        return OutlineHit(path, p, StrokeWidth + tolerance * 2);
    }

    public override void Offset(float dx, float dy) { var r = Rect; r.Offset(dx, dy); Rect = r; }
}

/// <summary>A straight line, optionally ending in an arrowhead.</summary>
public sealed class LineAnnotation : Annotation
{
    public PointF Start { get; set; }
    public PointF End { get; set; }
    public bool Arrow { get; }

    public LineAnnotation(PointF start, PointF end, bool arrow, Color color, int width) : base(color, width)
    {
        Start = start; End = end; Arrow = arrow;
    }

    public override RectangleF Bounds => Normalize(Start, End);

    public override void Draw(Graphics g, EditorDocument document)
    {
        if (!Arrow)
        {
            using var pen = new Pen(Color, StrokeWidth) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(pen, Start, End);
            return;
        }
        float dx = End.X - Start.X, dy = End.Y - Start.Y;
        float len = MathF.Sqrt(dx * dx + dy * dy);
        if (len < 0.5f) return;
        float ux = dx / len, uy = dy / len;
        // Arrowhead scales with the stroke, but never exceeds ~60% of the line length.
        float headLen = Math.Min(Math.Max(12f, StrokeWidth * 4.2f), len * 0.6f);
        float headHalf = headLen * 0.45f;
        var tip = End;
        var baseC = new PointF(tip.X - ux * headLen, tip.Y - uy * headLen);
        var left = new PointF(baseC.X - uy * headHalf, baseC.Y + ux * headHalf);
        var right = new PointF(baseC.X + uy * headHalf, baseC.Y - ux * headHalf);
        var notch = new PointF(tip.X - ux * headLen * 0.78f, tip.Y - uy * headLen * 0.78f);
        var shaftEnd = new PointF(tip.X - ux * headLen * 0.7f, tip.Y - uy * headLen * 0.7f);
        using (var pen = new Pen(Color, StrokeWidth) { StartCap = LineCap.Round, EndCap = LineCap.Flat })
            g.DrawLine(pen, Start, shaftEnd);
        using var brush = new SolidBrush(Color);
        using var head = new GraphicsPath();
        head.AddPolygon(new[] { tip, left, notch, right });
        g.FillPath(brush, head);
        using var edge = new Pen(Color, 1f) { LineJoin = LineJoin.Round };
        g.DrawPath(edge, head);
    }

    public override bool HitTest(PointF p, float tolerance)
    {
        using var path = new GraphicsPath();
        path.AddLine(Start, End);
        return OutlineHit(path, p, Math.Max(StrokeWidth, Arrow ? StrokeWidth * 3 : 0) + tolerance * 2);
    }

    public override void Offset(float dx, float dy)
    {
        Start = new PointF(Start.X + dx, Start.Y + dy);
        End = new PointF(End.X + dx, End.Y + dy);
    }
}

/// <summary>Freehand pen stroke or translucent highlighter stroke.</summary>
public sealed class PathAnnotation : Annotation
{
    private readonly List<PointF> _points = new();

    public bool Highlighter { get; }
    public IReadOnlyList<PointF> Points => _points;

    public PathAnnotation(PointF start, bool highlighter, Color color, int width) : base(color, width)
    {
        Highlighter = highlighter;
        _points.Add(start);
    }

    /// <summary>Highlighter strokes are wider than the nominal width.</summary>
    public float EffectiveWidth => Highlighter ? Math.Max(12f, StrokeWidth * 3.5f) : StrokeWidth;

    public void AddPoint(PointF p) => _points.Add(p);

    /// <summary>Smooths the recorded points with a small moving average (endpoints preserved).</summary>
    public void Smooth()
    {
        if (_points.Count < 5) return;
        var src = _points.ToArray();
        for (int i = 2; i < src.Length - 2; i++)
        {
            _points[i] = new PointF(
                (src[i - 2].X + src[i - 1].X * 2 + src[i].X * 3 + src[i + 1].X * 2 + src[i + 2].X) / 9f,
                (src[i - 2].Y + src[i - 1].Y * 2 + src[i].Y * 3 + src[i + 1].Y * 2 + src[i + 2].Y) / 9f);
        }
    }

    public override RectangleF Bounds
    {
        get
        {
            float l = float.MaxValue, t = float.MaxValue, r = float.MinValue, b = float.MinValue;
            foreach (var p in _points) { l = Math.Min(l, p.X); t = Math.Min(t, p.Y); r = Math.Max(r, p.X); b = Math.Max(b, p.Y); }
            return RectangleF.FromLTRB(l, t, r, b);
        }
    }

    public override RectangleF RenderBounds
    {
        get { var r = Bounds; float m = EffectiveWidth + 4; r.Inflate(m, m); return r; }
    }

    private GraphicsPath BuildPath()
    {
        var path = new GraphicsPath();
        if (_points.Count == 1) path.AddLine(_points[0], new PointF(_points[0].X + 0.1f, _points[0].Y));
        else if (_points.Count == 2 || Highlighter) path.AddLines(_points.ToArray());
        else path.AddCurve(_points.ToArray(), 0.5f);
        return path;
    }

    public override void Draw(Graphics g, EditorDocument document)
    {
        using var path = BuildPath();
        if (Highlighter)
        {
            // One path stroke so overlapping segments don't darken; alpha gives a "multiply" marker look.
            using var pen = new Pen(Color.FromArgb(110, Color), EffectiveWidth)
            { StartCap = LineCap.Square, EndCap = LineCap.Square, LineJoin = LineJoin.Round };
            g.DrawPath(pen, path);
        }
        else
        {
            using var pen = new Pen(Color, StrokeWidth)
            { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawPath(pen, path);
        }
    }

    public override bool HitTest(PointF p, float tolerance)
    {
        using var path = BuildPath();
        return OutlineHit(path, p, EffectiveWidth + tolerance * 2);
    }

    public override void Offset(float dx, float dy)
    {
        for (int i = 0; i < _points.Count; i++) _points[i] = new PointF(_points[i].X + dx, _points[i].Y + dy);
    }
}

/// <summary>A block of (possibly multi-line) text. Font size follows the stroke width.</summary>
public sealed class TextAnnotation : Annotation
{
    private static readonly Bitmap MeasureBitmap = new(1, 1);

    public PointF Location { get; set; }
    public string Text { get; set; }

    public TextAnnotation(PointF location, string text, Color color, int width) : base(color, width)
    {
        Location = location;
        Text = text;
    }

    /// <summary>Font size in image pixels for a stroke width.</summary>
    public static float FontPixelsFor(int strokeWidth) => 12f + strokeWidth * 2.5f;

    public float FontPixels => FontPixelsFor(StrokeWidth);

    /// <summary>Creates the font used for this annotation (caller disposes).</summary>
    public Font CreateFont() => CreateFont(FontPixels);

    public static Font CreateFont(float pixels) => new("Segoe UI", pixels, FontStyle.Bold, GraphicsUnit.Pixel);

    public override RectangleF Bounds
    {
        get
        {
            using var font = CreateFont();
            lock (MeasureBitmap)
            {
                using var g = Graphics.FromImage(MeasureBitmap);
                var size = g.MeasureString(Text.Length == 0 ? " " : Text, font, PointF.Empty, StringFormat.GenericTypographic);
                return new RectangleF(Location, new SizeF(Math.Max(size.Width, FontPixels * 0.5f), Math.Max(size.Height, font.GetHeight(g))));
            }
        }
    }

    public override void Draw(Graphics g, EditorDocument document)
    {
        if (string.IsNullOrEmpty(Text)) return;
        using var font = CreateFont();
        using var brush = new SolidBrush(Color);
        var old = g.TextRenderingHint;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        g.DrawString(Text, font, brush, Location, StringFormat.GenericTypographic);
        g.TextRenderingHint = old;
    }

    public override void Offset(float dx, float dy) => Location = new PointF(Location.X + dx, Location.Y + dy);
}

/// <summary>A filled circle with an auto-incremented number (1, 2, 3 …).</summary>
public sealed class StepAnnotation : Annotation
{
    public PointF Center { get; set; }
    public int Number { get; }

    public StepAnnotation(PointF center, int number, Color color, int width) : base(color, width)
    {
        Center = center;
        Number = number;
    }

    public float Radius => 11f + StrokeWidth * 1.6f;

    public override RectangleF Bounds => new(Center.X - Radius, Center.Y - Radius, Radius * 2, Radius * 2);

    public override void Draw(Graphics g, EditorDocument document)
    {
        var r = Bounds;
        using (var shadow = new SolidBrush(Color.FromArgb(60, 0, 0, 0)))
            g.FillEllipse(shadow, r.X + 1.5f, r.Y + 2f, r.Width, r.Height);
        using (var fill = new SolidBrush(Color)) g.FillEllipse(fill, r);
        bool light = Color.GetBrightness() > 0.7f;
        using (var ring = new Pen(light ? Color.FromArgb(120, 0, 0, 0) : Color.White, Math.Max(1.5f, Radius / 9f)))
            g.DrawEllipse(ring, r);
        string text = Number.ToString();
        using var font = new Font("Segoe UI", Radius * (text.Length > 1 ? 0.95f : 1.15f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(light ? Color.Black : Color.White);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        var old = g.TextRenderingHint;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        g.DrawString(text, font, brush, new RectangleF(r.X, r.Y + Radius * 0.04f, r.Width, r.Height), sf);
        g.TextRenderingHint = old;
    }

    public override void Offset(float dx, float dy) => Center = new PointF(Center.X + dx, Center.Y + dy);
}

/// <summary>The kind of a region effect.</summary>
public enum EffectKind { Blur, Pixelate }

/// <summary>Blur or pixelate the base image under a rectangle. Computed from the base at render time and cached.</summary>
public sealed class EffectAnnotation : Annotation
{
    private Bitmap? _cache;
    private (Rectangle Rect, int Strength, int Version) _cacheKey;

    public EffectKind Kind { get; }
    public RectangleF Rect { get; set; }

    public EffectAnnotation(EffectKind kind, RectangleF rect, int width) : base(Color.Gray, width)
    {
        Kind = kind;
        Rect = rect;
    }

    /// <summary>Blur radius or mosaic block size in pixels.</summary>
    public int Strength => Kind == EffectKind.Blur ? 4 + StrokeWidth * 2 : 6 + StrokeWidth * 2;

    public override RectangleF Bounds => Rect;

    public override RectangleF RenderBounds { get { var r = Rect; r.Inflate(2, 2); return r; } }

    public override void Draw(Graphics g, EditorDocument document)
    {
        var baseImg = document.Base;
        var rect = Rectangle.Intersect(Rectangle.Round(Rect), new Rectangle(Point.Empty, baseImg.Size));
        if (rect.Width < 1 || rect.Height < 1) return;
        var key = (rect, Strength, document.BaseVersion);
        if (_cache is null || _cacheKey != key)
        {
            _cache?.Dispose();
            _cache = Kind == EffectKind.Blur
                ? ImageEffects.Blur(baseImg, rect, Strength)
                : ImageEffects.Pixelate(baseImg, rect, Strength);
            _cacheKey = key;
        }
        var oldMode = g.InterpolationMode;
        var oldOffset = g.PixelOffsetMode;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(_cache, rect, new Rectangle(Point.Empty, _cache.Size), GraphicsUnit.Pixel);
        g.InterpolationMode = oldMode;
        g.PixelOffsetMode = oldOffset;
    }

    public override bool HitTest(PointF p, float tolerance)
    {
        var r = Rect;
        r.Inflate(tolerance, tolerance);
        return r.Contains(p);
    }

    public override void Offset(float dx, float dy) { var r = Rect; r.Offset(dx, dy); Rect = r; }

    public override void Dispose()
    {
        _cache?.Dispose();
        _cache = null;
    }
}
