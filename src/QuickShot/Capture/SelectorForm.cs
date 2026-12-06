using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using QuickShot.Core;
using static QuickShot.Capture.CaptureNative;

namespace QuickShot.Capture;

/// <summary>
/// The frozen-screen overlay. Covers the whole virtual screen; client coordinates equal snapshot pixel
/// coordinates. This class holds the input state machine and dirty-area tracking; drawing lives in
/// <see cref="SelectorRenderer"/>.
/// </summary>
internal sealed class SelectorForm : Form
{
    private const int ClickSlop = 4;      // movement below this is a click, not a drag
    private const int MinSelection = 2;   // smaller drags are treated as a click
    private const float HintFadeStep = 0.12f;
    private const float ToastFadeStep = 0.08f;
    private const int ToastMillis = 1200;

    private const string RegionHint = "Drag to select · Click a window · F full monitor · A all screens · C copy colour · Esc cancel";
    private const string WindowHint = "Click a window · F full monitor · A all screens · C copy colour · Esc cancel";

    private enum DragState { None, Pressed, Dragging }

    private sealed record Monitor(Rectangle Bounds, float Scale);

    private readonly SelectorRenderer _renderer;
    private readonly Rectangle _virtualBounds;
    private readonly Rectangle _clientBounds;
    private readonly bool _windowMode;
    private readonly WindowFinder _windows;
    private readonly Monitor[] _monitors;
    private readonly System.Windows.Forms.Timer _animTimer;

    // Input state
    private bool _showMagnifier;
    private DragState _drag;
    private Point _anchor;
    private Point _cursor;
    private bool _hasCursor;
    private Rectangle _dragRect;
    private WindowInfo? _hoverWindow;
    private Rectangle _hoverRect;

    // Transient UI state
    private float _hintAlpha = 1f;
    private string? _toastText;
    private float _toastAlpha;
    private long _toastHideAt;

    // Rendering state
    private SelectorFrame _frame;
    private IntPtr _updateRgn;
    private Region? _paintRegion;

    // Cached strings (avoid formatting on every mouse move)
    private Size _labelSize = new(-1, -1);
    private string? _labelText;
    private Point _infoPoint = new(int.MinValue, int.MinValue);
    private string? _coordText;
    private string? _colorText;
    private Color _pixelColor;

    /// <summary>The confirmed selection in virtual-screen coordinates, or null if cancelled.</summary>
    public RegionSelection? Result { get; private set; }

    public SelectorForm(Bitmap snapshot, Rectangle virtualBounds, bool windowMode, bool showMagnifier, WindowFinder windows)
    {
        _virtualBounds = virtualBounds;
        _clientBounds = new Rectangle(Point.Empty, virtualBounds.Size);
        _windowMode = windowMode;
        _windows = windows;
        _showMagnifier = showMagnifier;
        _renderer = new SelectorRenderer(snapshot);
        _monitors = BuildMonitors(virtualBounds);

        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        Text = "QuickShot selection";
        BackColor = Color.Black;
        Cursor = Cursors.Cross;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
        Bounds = virtualBounds; // may be clamped by WinForms; corrected with SetWindowPos once the handle exists

        _animTimer = new System.Windows.Forms.Timer { Interval = 16 };
        _animTimer.Tick += (_, _) => Animate();
    }

    // ---- window setup --------------------------------------------------------------------------

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        PlaceWindow();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        PlaceWindow();
        ForceForeground();

        var p = MousePosition;
        p.Offset(-_virtualBounds.X, -_virtualBounds.Y);
        _cursor = Clamp(p);
        _hasCursor = true;
        UpdateHover();
        UpdateFrame();
    }

    /// <summary>Positions the window in physical pixels, bypassing WinForms size clamping and DPI scaling.</summary>
    private void PlaceWindow()
    {
        if (!SetWindowPos(Handle, HWND_TOPMOST, _virtualBounds.X, _virtualBounds.Y,
                _virtualBounds.Width, _virtualBounds.Height, SWP_NOACTIVATE))
            Log.Warn($"SelectorForm: SetWindowPos failed ({Marshal.GetLastWin32Error()})");
    }

    /// <summary>Brings the overlay to the foreground so it receives keys even when opened from a global hotkey.</summary>
    private void ForceForeground()
    {
        IntPtr fg = CaptureNative.GetForegroundWindow();
        if (fg != Handle)
        {
            uint fgThread = GetWindowThreadProcessId(fg, out _);
            uint me = GetCurrentThreadId();
            bool attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
            try
            {
                BringWindowToTop(Handle);
                SetForegroundWindow(Handle);
            }
            finally
            {
                if (attached) AttachThreadInput(me, fgThread, false);
            }

            if (CaptureNative.GetForegroundWindow() != Handle)
            {
                // Alt-key trick: a synthetic key press makes this process the last input receiver.
                keybd_event(VK_MENU, 0, KEYEVENTF_EXTENDEDKEY, UIntPtr.Zero);
                keybd_event(VK_MENU, 0, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP, UIntPtr.Zero);
                SetForegroundWindow(Handle);
            }
        }
        Activate();
        Focus();
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WM_DPICHANGED:
                // A PMv2 window spanning mixed-DPI monitors must not be rescaled/moved.
                m.Result = IntPtr.Zero;
                return;

            case WM_GETMINMAXINFO:
                base.WndProc(ref m);
                var mmi = Marshal.PtrToStructure<MINMAXINFO>(m.LParam);
                mmi.ptMaxTrackSize.X = Math.Max(mmi.ptMaxTrackSize.X, _virtualBounds.Width);
                mmi.ptMaxTrackSize.Y = Math.Max(mmi.ptMaxTrackSize.Y, _virtualBounds.Height);
                mmi.ptMaxSize.X = Math.Max(mmi.ptMaxSize.X, _virtualBounds.Width);
                mmi.ptMaxSize.Y = Math.Max(mmi.ptMaxSize.Y, _virtualBounds.Height);
                Marshal.StructureToPtr(mmi, m.LParam, false);
                return;

            case WM_PAINT:
                CaptureUpdateRegion();
                break;

            case WM_SYSCOMMAND when ((long)m.WParam & 0xFFF0) == SC_KEYMENU:
                // Don't enter menu mode on Alt (including the synthetic Alt used for activation).
                m.Result = IntPtr.Zero;
                return;
        }
        base.WndProc(ref m);
    }

    /// <summary>Grabs the exact update region so OnPaint only redraws invalidated pixels, not their bounding box.</summary>
    private void CaptureUpdateRegion()
    {
        _paintRegion?.Dispose();
        _paintRegion = null;
        if (_updateRgn == IntPtr.Zero) _updateRgn = CreateRectRgn(0, 0, 0, 0);
        if (_updateRgn == IntPtr.Zero) return;
        int kind = GetUpdateRgn(Handle, _updateRgn, false);
        if (kind > NULLREGION) _paintRegion = Region.FromHrgn(_updateRgn);
    }

    // ---- painting ------------------------------------------------------------------------------

    protected override void OnPaintBackground(PaintEventArgs e) { }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (_paintRegion is not null) g.SetClip(_paintRegion, CombineMode.Intersect);
        _renderer.Paint(g, e.ClipRectangle, in _frame);
    }

    // ---- mouse ---------------------------------------------------------------------------------

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        HandlePointer(e.Location);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left && _drag == DragState.None)
        {
            _anchor = _cursor = Clamp(e.Location);
            _hasCursor = true;
            _drag = DragState.Pressed;
        }
        else if (e.Button == MouseButtons.Right)
        {
            if (_drag != DragState.None)
            {
                // Mid-drag right-click cancels just the drag.
                _drag = DragState.None;
                _dragRect = Rectangle.Empty;
                UpdateHover();
                UpdateFrame();
            }
            else
            {
                Cancel();
            }
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || _drag == DragState.None) return;

        HandlePointer(e.Location);
        var state = _drag;
        var rect = _dragRect;
        _drag = DragState.None;
        _dragRect = Rectangle.Empty;

        if (state == DragState.Dragging && rect.Width >= MinSelection && rect.Height >= MinSelection)
            Confirm(rect, null); // release confirms immediately
        else
            ConfirmHover();      // a click picks the window (or monitor) under the cursor
    }

    private void HandlePointer(Point clientPoint)
    {
        _cursor = Clamp(clientPoint);
        _hasCursor = true;

        if (_drag == DragState.Pressed && !_windowMode &&
            (Math.Abs(_cursor.X - _anchor.X) >= ClickSlop || Math.Abs(_cursor.Y - _anchor.Y) >= ClickSlop))
            _drag = DragState.Dragging;

        if (_drag == DragState.Dragging)
            _dragRect = RectFromPoints(_anchor, _cursor);
        else
            UpdateHover();

        UpdateFrame();
    }

    // ---- keyboard ------------------------------------------------------------------------------

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        int step = (keyData & Keys.Shift) != 0 ? 10 : 1;
        switch (keyData & Keys.KeyCode)
        {
            case Keys.Escape: Cancel(); return true;
            case Keys.Left: MoveCursorBy(-step, 0); return true;
            case Keys.Right: MoveCursorBy(step, 0); return true;
            case Keys.Up: MoveCursorBy(0, -step); return true;
            case Keys.Down: MoveCursorBy(0, step); return true;
            case Keys.F:
            case Keys.Space: Confirm(MonitorAt(_cursor).Bounds, null); return true;
            case Keys.A: Confirm(_clientBounds, null); return true;
            case Keys.C: CopyColour(); return true;
            case Keys.M: _showMagnifier = !_showMagnifier; UpdateFrame(); return true;
            case Keys.Enter: ConfirmCurrent(); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void MoveCursorBy(int dx, int dy)
    {
        var p = Clamp(new Point(_cursor.X + dx, _cursor.Y + dy));
        System.Windows.Forms.Cursor.Position = new Point(p.X + _virtualBounds.X, p.Y + _virtualBounds.Y);
        HandlePointer(p);
    }

    private void CopyColour()
    {
        var c = _renderer.GetPixel(_cursor);
        string hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        try
        {
            Clipboard.SetText(hex);
            ShowToast($"Copied {hex}");
        }
        catch (Exception ex) when (ex is ExternalException or ThreadStateException)
        {
            Log.Warn("SelectorForm: clipboard unavailable", ex);
            ShowToast("Clipboard is busy");
        }
    }

    // ---- results -------------------------------------------------------------------------------

    private void ConfirmCurrent()
    {
        if (_drag == DragState.Dragging && _dragRect.Width >= MinSelection && _dragRect.Height >= MinSelection)
            Confirm(_dragRect, null);
        else
            ConfirmHover();
    }

    private void ConfirmHover()
    {
        UpdateHover();
        Confirm(_hoverRect, _hoverWindow);
    }

    private void Confirm(Rectangle clientRect, WindowInfo? window)
    {
        var r = Rectangle.Intersect(clientRect, _clientBounds);
        if (r.Width <= 0 || r.Height <= 0) return;
        r.Offset(_virtualBounds.Location);
        Result = new RegionSelection(r,
            string.IsNullOrEmpty(window?.Title) ? null : window.Title,
            string.IsNullOrEmpty(window?.ProcessName) ? null : window.ProcessName);
        DialogResult = DialogResult.OK;
    }

    private void Cancel()
    {
        Result = null;
        DialogResult = DialogResult.Cancel;
    }

    // ---- state → frame -------------------------------------------------------------------------

    /// <summary>Hover target: the topmost window under the cursor, else the monitor under it.</summary>
    private void UpdateHover()
    {
        var screen = new Point(_cursor.X + _virtualBounds.X, _cursor.Y + _virtualBounds.Y);
        _hoverWindow = _windows.FindAt(screen);
        if (_hoverWindow is not null)
        {
            var r = _hoverWindow.Bounds;
            r.Offset(-_virtualBounds.X, -_virtualBounds.Y);
            _hoverRect = Rectangle.Intersect(r, _clientBounds);
        }
        else
        {
            _hoverRect = MonitorAt(_cursor).Bounds;
        }
    }

    private void UpdateFrame()
    {
        var mon = MonitorAt(_cursor);
        float scale = mon.Scale;
        bool dragging = _drag == DragState.Dragging;

        var f = new SelectorFrame
        {
            Scale = scale,
            HasCursor = _hasCursor,
            Cursor = _cursor,
            Active = dragging ? _dragRect : _hoverRect,
            ActiveIsHover = !dragging,
        };

        if (!f.Active.IsEmpty)
        {
            if (f.Active.Size != _labelSize)
            {
                _labelSize = f.Active.Size;
                _labelText = $"{_labelSize.Width} × {_labelSize.Height}";
            }
            f.LabelText = _labelText;
            f.Label = _renderer.LayoutLabel(f.Active, _labelText!, scale, MonitorAt(f.Active.Location).Bounds);
        }

        if (_showMagnifier && _hasCursor)
        {
            if (_cursor != _infoPoint)
            {
                _infoPoint = _cursor;
                _pixelColor = _renderer.GetPixel(_cursor);
                _coordText = $"{_cursor.X + _virtualBounds.X}, {_cursor.Y + _virtualBounds.Y}";
                _colorText = $"#{_pixelColor.R:X2}{_pixelColor.G:X2}{_pixelColor.B:X2}";
            }
            f.ShowMagnifier = true;
            f.Magnifier = _renderer.LayoutMagnifier(_cursor, scale, mon.Bounds, out f.Zoom);
            f.PixelColor = _pixelColor;
            f.CoordText = _coordText;
            f.ColorText = _colorText;
        }

        f.HintText = _windowMode ? WindowHint : RegionHint;
        f.Hint = _renderer.LayoutHint(f.HintText, scale, mon.Bounds);
        f.HintAlpha = _hintAlpha;

        if (_toastText is not null)
        {
            f.ToastText = _toastText;
            f.ToastAlpha = _toastAlpha;
            f.Toast = _renderer.LayoutToast(_toastText, scale, mon.Bounds, f.Hint);
        }

        InvalidateChanges(_frame, f);
        _frame = f;

        if (Math.Abs(HintTarget(f) - _hintAlpha) > 0.001f) _animTimer.Start();
    }

    /// <summary>The hint bar fades out when the cursor (or the drag) gets close to it.</summary>
    private float HintTarget(in SelectorFrame f)
    {
        if (!_hasCursor) return 1f;
        int m = SelectorRenderer.Px(60, f.Scale);
        var zone = Rectangle.Inflate(f.Hint, m, m);
        bool near = zone.Contains(f.Cursor) || (_drag == DragState.Dragging && zone.IntersectsWith(_dragRect));
        return near ? 0f : 1f;
    }

    private void ShowToast(string text)
    {
        _toastText = text;
        _toastAlpha = 1f;
        _toastHideAt = Environment.TickCount64 + ToastMillis;
        _animTimer.Start();
        UpdateFrame();
    }

    private void Animate()
    {
        bool busy = false;

        float target = HintTarget(_frame);
        if (Math.Abs(target - _hintAlpha) > 0.001f)
        {
            _hintAlpha = target > _hintAlpha
                ? Math.Min(target, _hintAlpha + HintFadeStep)
                : Math.Max(target, _hintAlpha - HintFadeStep);
            busy = true;
        }

        if (_toastText is not null)
        {
            if (Environment.TickCount64 >= _toastHideAt)
            {
                _toastAlpha -= ToastFadeStep;
                if (_toastAlpha <= 0f)
                {
                    _toastAlpha = 0f;
                    _toastText = null;
                }
            }
            busy |= _toastText is not null;
        }

        UpdateFrame();
        if (!busy && Math.Abs(HintTarget(_frame) - _hintAlpha) <= 0.001f) _animTimer.Stop();
    }

    // ---- dirty-area tracking -------------------------------------------------------------------

    /// <summary>Invalidates exactly the areas that differ between two frames.</summary>
    private void InvalidateChanges(in SelectorFrame a, in SelectorFrame b)
    {
        if (a.Active != b.Active || a.ActiveIsHover != b.ActiveIsHover || a.Scale != b.Scale)
            InvalidateActive(a.Active, b.Active, Math.Max(SelectorRenderer.SelectionMargin(a.Scale), SelectorRenderer.SelectionMargin(b.Scale)));

        if (a.HasCursor != b.HasCursor || a.Cursor != b.Cursor)
        {
            InvalidateCrosshair(a);
            InvalidateCrosshair(b);
        }

        if (a.Label != b.Label || !ReferenceEquals(a.LabelText, b.LabelText))
            InvalidatePair(a.Label, b.Label);

        if (a.ShowMagnifier != b.ShowMagnifier || a.Magnifier != b.Magnifier || (b.ShowMagnifier && a.Cursor != b.Cursor))
            InvalidatePair(a.ShowMagnifier ? a.Magnifier : Rectangle.Empty, b.ShowMagnifier ? b.Magnifier : Rectangle.Empty);

        if (a.Hint != b.Hint || a.HintAlpha != b.HintAlpha)
            InvalidatePair(a.Hint, b.Hint);

        if (a.Toast != b.Toast || a.ToastAlpha != b.ToastAlpha || !ReferenceEquals(a.ToastText, b.ToastText))
            InvalidatePair(a.Toast, b.Toast);
    }

    /// <summary>
    /// Invalidates the union of both selection outlines minus their shared interior, which looks the
    /// same in both frames (bright snapshot pixels).
    /// </summary>
    private void InvalidateActive(Rectangle oldRect, Rectangle newRect, int margin)
    {
        if (oldRect.IsEmpty && newRect.IsEmpty) return;
        using var region = new Region(Rectangle.Empty);
        if (!oldRect.IsEmpty) region.Union(Rectangle.Inflate(oldRect, margin, margin));
        if (!newRect.IsEmpty) region.Union(Rectangle.Inflate(newRect, margin, margin));
        if (!oldRect.IsEmpty && !newRect.IsEmpty)
        {
            var inner = Rectangle.Intersect(Rectangle.Inflate(oldRect, -margin, -margin), Rectangle.Inflate(newRect, -margin, -margin));
            if (inner.Width > 0 && inner.Height > 0) region.Exclude(inner);
        }
        Invalidate(region);
    }

    private void InvalidateCrosshair(in SelectorFrame f)
    {
        if (!f.HasCursor) return;
        Invalidate(new Rectangle(f.Cursor.X - 1, 0, 3, _clientBounds.Height));
        Invalidate(new Rectangle(0, f.Cursor.Y - 1, _clientBounds.Width, 3));
    }

    private void InvalidatePair(Rectangle a, Rectangle b)
    {
        if (!a.IsEmpty) Invalidate(Rectangle.Inflate(a, 2, 2));
        if (!b.IsEmpty) Invalidate(Rectangle.Inflate(b, 2, 2));
    }

    // ---- geometry helpers ----------------------------------------------------------------------

    private Point Clamp(Point p) => new(
        Math.Clamp(p.X, 0, _clientBounds.Width - 1),
        Math.Clamp(p.Y, 0, _clientBounds.Height - 1));

    /// <summary>Rectangle covering both end pixels inclusively, clamped to the client area.</summary>
    private Rectangle RectFromPoints(Point a, Point b)
    {
        var r = Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X) + 1, Math.Max(a.Y, b.Y) + 1);
        return Rectangle.Intersect(r, _clientBounds);
    }

    private Monitor MonitorAt(Point clientPoint)
    {
        Monitor? best = null;
        long bestDist = long.MaxValue;
        foreach (var m in _monitors)
        {
            if (m.Bounds.Contains(clientPoint)) return m;
            long dx = Math.Max(0, Math.Max(m.Bounds.Left - clientPoint.X, clientPoint.X - m.Bounds.Right + 1));
            long dy = Math.Max(0, Math.Max(m.Bounds.Top - clientPoint.Y, clientPoint.Y - m.Bounds.Bottom + 1));
            long d = dx * dx + dy * dy;
            if (d < bestDist) { bestDist = d; best = m; }
        }
        return best ?? new Monitor(_clientBounds, 1f);
    }

    private static Monitor[] BuildMonitors(Rectangle virtualBounds)
    {
        var list = new List<Monitor>();
        foreach (var screen in Screen.AllScreens)
        {
            var b = Rectangle.Intersect(screen.Bounds, virtualBounds);
            if (b.Width <= 0 || b.Height <= 0) continue;
            b.Offset(-virtualBounds.X, -virtualBounds.Y);
            list.Add(new Monitor(b, GetMonitorScale(screen.Bounds)));
        }
        return list.ToArray();
    }

    private static float GetMonitorScale(Rectangle screenBounds)
    {
        try
        {
            var centre = new POINT(screenBounds.X + screenBounds.Width / 2, screenBounds.Y + screenBounds.Height / 2);
            IntPtr hmon = MonitorFromPoint(centre, MONITOR_DEFAULTTONEAREST);
            if (hmon != IntPtr.Zero && GetDpiForMonitor(hmon, MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 && dpiX > 0)
                return dpiX / 96f;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
        }
        return 1f;
    }

    // ---- cleanup -------------------------------------------------------------------------------

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _animTimer.Stop();
            _animTimer.Dispose();
            _renderer.Dispose();
            _paintRegion?.Dispose();
            _paintRegion = null;
        }
        if (_updateRgn != IntPtr.Zero)
        {
            DeleteObject(_updateRgn);
            _updateRgn = IntPtr.Zero;
        }
        base.Dispose(disposing);
    }
}
