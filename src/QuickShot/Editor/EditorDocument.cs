using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace QuickShot.Editor;

/// <summary>
/// The editable screenshot: a base bitmap plus an ordered list of vector annotations and an undo stack.
/// Owns every bitmap it has ever held (including pre-crop bases kept for undo) and disposes them.
/// </summary>
public sealed class EditorDocument : IDisposable
{
    private readonly List<Annotation> _annotations = new();
    private readonly List<Bitmap> _ownedBitmaps = new();
    private readonly HashSet<Annotation> _everAdded = new();
    private bool _disposed;

    /// <summary>Takes ownership of <paramref name="image"/>.</summary>
    public EditorDocument(Bitmap image)
    {
        Base = image;
        _ownedBitmaps.Add(image);
        History = new UndoStack();
    }

    /// <summary>The current base image (changes on crop / undo crop).</summary>
    public Bitmap Base { get; private set; }

    /// <summary>Incremented whenever <see cref="Base"/> changes; used for effect caches.</summary>
    public int BaseVersion { get; private set; }

    public Size Size => Base.Size;

    /// <summary>Total offset of the current base inside the original capture (changes with crops).</summary>
    public Point CropOffset { get; internal set; }

    public IReadOnlyList<Annotation> Annotations => _annotations;

    public UndoStack History { get; }

    /// <summary>Raised after any change of the annotations or the base. The argument is true if the base changed.</summary>
    public event Action<bool>? Changed;

    internal void Insert(int index, Annotation a)
    {
        _annotations.Insert(Math.Clamp(index, 0, _annotations.Count), a);
        _everAdded.Add(a);
        Changed?.Invoke(false);
    }

    internal int Remove(Annotation a)
    {
        int i = _annotations.IndexOf(a);
        if (i >= 0) _annotations.RemoveAt(i);
        Changed?.Invoke(false);
        return i;
    }

    internal void SetBase(Bitmap bmp)
    {
        if (!_ownedBitmaps.Contains(bmp)) _ownedBitmaps.Add(bmp);
        Base = bmp;
        BaseVersion++;
        Changed?.Invoke(true);
    }

    /// <summary>Signals that annotation geometry/style changed without structural changes.</summary>
    internal void Touch() => Changed?.Invoke(false);

    /// <summary>Highest step number in use + 1.</summary>
    public int NextStepNumber() =>
        _annotations.OfType<StepAnnotation>().Select(s => s.Number).DefaultIfEmpty(0).Max() + 1;

    /// <summary>Topmost annotation under the point, or null.</summary>
    public Annotation? HitTest(PointF p, float tolerance)
    {
        for (int i = _annotations.Count - 1; i >= 0; i--)
            if (_annotations[i].HitTest(p, tolerance)) return _annotations[i];
        return null;
    }

    /// <summary>Applies the quality settings used for every annotation render.</summary>
    public static void PrepareGraphics(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        g.CompositingQuality = CompositingQuality.HighQuality;
    }

    /// <summary>Draws annotations (image coordinates), skipping those in <paramref name="skip"/>.</summary>
    public void DrawAnnotations(Graphics g, ICollection<Annotation>? skip = null)
    {
        PrepareGraphics(g);
        foreach (var a in _annotations)
        {
            if (skip is not null && skip.Contains(a)) continue;
            try { a.Draw(g, this); }
            catch (Exception ex) { QuickShot.Core.Log.Warn($"Annotation draw failed ({a.GetType().Name})", ex); }
        }
    }

    /// <summary>Renders base + annotations into a new 32-bpp bitmap the size of the image (caller disposes).</summary>
    public Bitmap RenderFlattened(ICollection<Annotation>? skip = null)
    {
        var bmp = new Bitmap(Base.Width, Base.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.CompositingMode = CompositingMode.SourceCopy;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(Base, new Rectangle(Point.Empty, Base.Size), new Rectangle(Point.Empty, Base.Size), GraphicsUnit.Pixel);
        g.CompositingMode = CompositingMode.SourceOver;
        g.PixelOffsetMode = PixelOffsetMode.Default;
        DrawAnnotations(g, skip);
        return bmp;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var a in _everAdded) a.Dispose();
        foreach (var b in _ownedBitmaps) b.Dispose();
        _annotations.Clear();
        _ownedBitmaps.Clear();
        _everAdded.Clear();
    }
}
