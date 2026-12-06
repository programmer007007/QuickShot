using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using QuickShot.Core;
using static QuickShot.Capture.CaptureNative;

namespace QuickShot.Capture;

/// <summary>GDI-based screen capture. All coordinates are physical virtual-screen pixels (PerMonitorV2).</summary>
public sealed class ScreenCapturer : ICaptureService
{
    private readonly ISettingsService _settings;

    /// <summary>Creates the capturer. <paramref name="settings"/> controls cursor inclusion.</summary>
    public ScreenCapturer(ISettingsService settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    /// <inheritdoc />
    public Rectangle VirtualScreenBounds
    {
        get
        {
            int w = GetSystemMetrics(SM_CXVIRTUALSCREEN);
            int h = GetSystemMetrics(SM_CYVIRTUALSCREEN);
            if (w <= 0 || h <= 0) return SystemInformation.VirtualScreen;
            return new Rectangle(GetSystemMetrics(SM_XVIRTUALSCREEN), GetSystemMetrics(SM_YVIRTUALSCREEN), w, h);
        }
    }

    /// <inheritdoc />
    public Bitmap CaptureRectangle(Rectangle bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
            throw new ArgumentException("Capture bounds must have a positive size.", nameof(bounds));

        IntPtr screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) throw new InvalidOperationException("GetDC failed.");
        IntPtr memDc = IntPtr.Zero, hBitmap = IntPtr.Zero, oldBitmap = IntPtr.Zero;
        try
        {
            memDc = CreateCompatibleDC(screenDc);
            hBitmap = CreateCompatibleBitmap(screenDc, bounds.Width, bounds.Height);
            if (memDc == IntPtr.Zero || hBitmap == IntPtr.Zero)
                throw new InvalidOperationException("Could not create a GDI bitmap for the capture.");

            oldBitmap = SelectObject(memDc, hBitmap);
            if (!BitBlt(memDc, 0, 0, bounds.Width, bounds.Height, screenDc, bounds.X, bounds.Y, SRCCOPY | CAPTUREBLT))
                Log.Warn($"BitBlt failed (error {Marshal.GetLastWin32Error()}) for {bounds}");

            if (_settings.Current.IncludeCursor)
                DrawCursor(memDc, bounds.Location);

            SelectObject(memDc, oldBitmap);
            oldBitmap = IntPtr.Zero;

            return ToArgbBitmap(hBitmap, bounds.Size);
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero) SelectObject(memDc, oldBitmap);
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            if (memDc != IntPtr.Zero) DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    /// <inheritdoc />
    public Rectangle GetMonitorBoundsAtCursor() => Screen.FromPoint(Control.MousePosition).Bounds;

    /// <inheritdoc />
    public RegionSelection? GetForegroundWindow()
    {
        IntPtr hwnd = CaptureNative.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;
        IntPtr root = GetAncestor(hwnd, GA_ROOT);
        if (root != IntPtr.Zero) hwnd = root;

        var info = WindowFinder.Describe(hwnd);
        if (info is null) return null;

        var bounds = Rectangle.Intersect(info.Bounds, VirtualScreenBounds);
        if (bounds.Width <= 0 || bounds.Height <= 0) return null;
        return new RegionSelection(bounds, info.Title, info.ProcessName);
    }

    /// <summary>Draws the current mouse cursor into <paramref name="hdc"/>, whose origin is <paramref name="origin"/> on screen.</summary>
    private static void DrawCursor(IntPtr hdc, Point origin)
    {
        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref ci) || (ci.flags & CURSOR_SHOWING) == 0 || ci.hCursor == IntPtr.Zero) return;
        if (!GetIconInfo(ci.hCursor, out var ii)) return;
        try
        {
            int x = ci.ptScreenPos.X - ii.xHotspot - origin.X;
            int y = ci.ptScreenPos.Y - ii.yHotspot - origin.Y;
            DrawIconEx(hdc, x, y, ci.hCursor, 0, 0, 0, IntPtr.Zero, DI_NORMAL);
        }
        finally
        {
            if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
            if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
        }
    }

    /// <summary>
    /// Copies a GDI bitmap into an opaque 32bpp ARGB <see cref="Bitmap"/>. (Image.FromHbitmap yields
    /// 32bppRgb; a SourceCopy draw gives every pixel alpha 255.)
    /// </summary>
    private static Bitmap ToArgbBitmap(IntPtr hBitmap, Size size)
    {
        using var rgb = Image.FromHbitmap(hBitmap);
        var result = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
        try
        {
            using var g = Graphics.FromImage(result);
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            var r = new Rectangle(Point.Empty, size);
            g.DrawImage(rgb, r, r, GraphicsUnit.Pixel);
        }
        catch
        {
            result.Dispose();
            throw;
        }
        return result;
    }
}
