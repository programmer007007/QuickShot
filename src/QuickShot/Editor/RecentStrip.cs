using System.Drawing;
using System.Drawing.Drawing2D;
using QuickShot.Services;

namespace QuickShot.Editor;

/// <summary>The column of small previews at the right of the editor, newest on top. Never takes focus.</summary>
internal sealed class RecentStrip : ScrollableControl
{
    private readonly ToolTip _tip = new() { InitialDelay = 400, ReshowDelay = 100 };
    private IReadOnlyList<RecentCapture> _items = Array.Empty<RecentCapture>();
    private RecentCapture? _current;
    private int _hover = -1;
    private bool _hoverCross;

    public RecentStrip()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
        AutoScroll = true;
        BackColor = EditorTheme.Bar2;
        AccessibleName = "Recent screenshots";
    }

    /// <summary>Raised when the user clicks a preview.</summary>
    public event Action<RecentCapture>? Picked;

    /// <summary>Raised when the user clicks the × of a preview.</summary>
    public event Action<RecentCapture>? DeleteClicked;

    /// <summary>Tells whether a screenshot has annotations that were not saved yet (shown as a dot).</summary>
    public Func<RecentCapture, bool>? HasUnsavedEdits { get; set; }

    private int Gap => LogicalToDeviceUnits(8);
    private int BoxWidth => LogicalToDeviceUnits(76);
    private int BoxHeight => LogicalToDeviceUnits(54);

    /// <summary>Shows the list and marks the open screenshot; scrolls to it when it changed.</summary>
    public void Update(IReadOnlyList<RecentCapture> items, RecentCapture? current)
    {
        bool moved = !ReferenceEquals(current, _current) || items.Count != _items.Count;
        _items = items.ToArray();
        _current = current;
        _hover = -1;
        AutoScrollMinSize = new Size(0, Gap + _items.Count * (BoxHeight + Gap));
        if (moved) ScrollToCurrent();
        Invalidate();
    }

    private void ScrollToCurrent()
    {
        int index = IndexOf(_current);
        if (index < 0) return;
        int top = index * (BoxHeight + Gap), bottom = top + BoxHeight + Gap * 2;
        int offset = -AutoScrollPosition.Y;
        if (top < offset) AutoScrollPosition = new Point(0, top);
        else if (bottom > offset + ClientSize.Height) AutoScrollPosition = new Point(0, bottom - ClientSize.Height);
    }

    private int IndexOf(RecentCapture? item)
    {
        for (int i = 0; i < _items.Count; i++)
            if (ReferenceEquals(_items[i], item)) return i;
        return -1;
    }

    private Rectangle BoxAt(int index) =>
        new(Gap, Gap + index * (BoxHeight + Gap) + AutoScrollPosition.Y, BoxWidth, BoxHeight);

    /// <summary>The × in the corner of a preview.</summary>
    private Rectangle CrossOf(Rectangle box)
    {
        int d = LogicalToDeviceUnits(18);
        return new Rectangle(box.Right - d - 2, box.Top + 2, d, d);
    }

    private int IndexAt(Point p)
    {
        for (int i = 0; i < _items.Count; i++)
            if (BoxAt(i).Contains(p)) return i;
        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        HoverAt(e.Location);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        SetHover(-1, false);
    }

    private void HoverAt(Point p)
    {
        int index = IndexAt(p);
        SetHover(index, index >= 0 && CrossOf(BoxAt(index)).Contains(p));
    }

    private void SetHover(int index, bool cross)
    {
        if (index == _hover && cross == _hoverCross) return;
        _hover = index;
        _hoverCross = cross;
        Cursor = index >= 0 ? Cursors.Hand : Cursors.Default;
        _tip.SetToolTip(this, index < 0 ? null : cross ? "Delete this screenshot" : Describe(_items[index]));
        Invalidate();
    }

    internal static string Describe(RecentCapture item)
    {
        var when = item.Info.Timestamp;
        string text = when.Date == DateTime.Today ? when.ToString("HH:mm:ss") : when.ToString("d MMM, HH:mm");
        if (!item.Size.IsEmpty) text += $" · {item.Size.Width} × {item.Size.Height}";
        return string.IsNullOrWhiteSpace(item.Info.WindowTitle) ? text : text + "\n" + item.Info.WindowTitle;
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        int index = IndexAt(e.Location);
        if (e.Button != MouseButtons.Left || index < 0) return;
        if (CrossOf(BoxAt(index)).Contains(e.Location)) DeleteClicked?.Invoke(_items[index]);
        else Picked?.Invoke(_items[index]);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        HoverAt(e.Location);
        Invalidate();
    }

    protected override void OnScroll(ScrollEventArgs se)
    {
        base.OnScroll(se);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using (var line = new Pen(EditorTheme.Border)) g.DrawLine(line, 0, 0, 0, Height);
        for (int i = 0; i < _items.Count; i++)
        {
            var box = BoxAt(i);
            if (box.Bottom < 0 || box.Top > ClientSize.Height) continue;
            var item = _items[i];
            bool current = ReferenceEquals(item, _current);

            g.FillRectangle(Brushes.White, box);
            if (item.Thumbnail is { } thumb)
            {
                float scale = Math.Min(1f, Math.Min((box.Width - 4f) / thumb.Width, (box.Height - 4f) / thumb.Height));
                float w = thumb.Width * scale, h = thumb.Height * scale;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(thumb, box.X + (box.Width - w) / 2f, box.Y + (box.Height - h) / 2f, w, h);
            }

            int weight = current ? LogicalToDeviceUnits(2) : 1;
            using (var pen = new Pen(current || i == _hover ? EditorTheme.Accent : EditorTheme.Border, weight) { Alignment = PenAlignment.Inset })
                g.DrawRectangle(pen, box);

            if (HasUnsavedEdits?.Invoke(item) == true)
            {
                int d = LogicalToDeviceUnits(9);
                var dot = new Rectangle(box.Left + 4, box.Top + 4, d, d);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using var fill = new SolidBrush(Color.FromArgb(0xFB, 0x8C, 0x00));
                g.FillEllipse(fill, dot);
                g.DrawEllipse(Pens.White, dot);
                g.SmoothingMode = SmoothingMode.Default;
            }
            if (current || i == _hover) DrawCross(g, CrossOf(box), i == _hover && _hoverCross);
        }
    }

    private void DrawCross(Graphics g, Rectangle r, bool hot)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var back = new SolidBrush(hot ? EditorTheme.Error : Color.FromArgb(170, 0x20, 0x24, 0x28))) g.FillEllipse(back, r);
        int inset = LogicalToDeviceUnits(6);
        using (var pen = new Pen(Color.White, LogicalToDeviceUnits(2)))
        {
            g.DrawLine(pen, r.Left + inset, r.Top + inset, r.Right - inset, r.Bottom - inset);
            g.DrawLine(pen, r.Right - inset, r.Top + inset, r.Left + inset, r.Bottom - inset);
        }
        g.SmoothingMode = SmoothingMode.Default;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tip.Dispose();
        base.Dispose(disposing);
    }
}
