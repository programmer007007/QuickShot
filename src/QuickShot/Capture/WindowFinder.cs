using System.Runtime.InteropServices;
using System.Text;
using QuickShot.Core;
using static QuickShot.Capture.CaptureNative;

namespace QuickShot.Capture;

/// <summary>A visible top-level window, with bounds in physical virtual-screen pixels.</summary>
/// <param name="Handle">The window handle.</param>
/// <param name="Bounds">Visible bounds (DWM extended frame bounds, without the invisible resize border).</param>
/// <param name="Title">Window title (may be empty).</param>
/// <param name="ProcessName">Owning process name without extension (may be empty).</param>
public sealed record WindowInfo(IntPtr Handle, Rectangle Bounds, string Title, string ProcessName);

/// <summary>
/// Enumerates visible top-level windows in Z-order (topmost first) and hit-tests them.
/// Skips cloaked, minimized, zero-area, click-through and untitled tool windows, the desktop/shell
/// windows and every window of the current process.
/// </summary>
public sealed class WindowFinder
{
    private static readonly uint OwnProcessId = (uint)Environment.ProcessId;

    private readonly List<WindowInfo> _windows = new();

    /// <summary>The windows found by the last <see cref="Refresh"/>, topmost first.</summary>
    public IReadOnlyList<WindowInfo> Windows => _windows;

    /// <summary>
    /// Re-enumerates the windows. When <paramref name="clip"/> is given, bounds are clipped to it and
    /// windows entirely outside it are dropped.
    /// </summary>
    public void Refresh(Rectangle? clip = null)
    {
        _windows.Clear();
        var processNames = new Dictionary<uint, string>();
        var titleBuffer = new StringBuilder(256);

        EnumWindowsProc callback = (hwnd, _) =>
        {
            try
            {
                var info = TryDescribe(hwnd, processNames, titleBuffer, forEnumeration: true);
                if (info is null) return true;
                if (clip is { } c)
                {
                    var r = Rectangle.Intersect(info.Bounds, c);
                    if (r.Width <= 0 || r.Height <= 0) return true;
                    info = info with { Bounds = r };
                }
                _windows.Add(info);
            }
            catch (Exception ex)
            {
                Log.Warn($"WindowFinder: skipping window 0x{hwnd:X}", ex);
            }
            return true;
        };
        EnumWindows(callback, IntPtr.Zero);
        GC.KeepAlive(callback);
    }

    /// <summary>Returns the topmost window containing <paramref name="screenPoint"/>, or null.</summary>
    public WindowInfo? FindAt(Point screenPoint)
    {
        foreach (var w in _windows)
            if (w.Bounds.Contains(screenPoint))
                return w;
        return null;
    }

    /// <summary>
    /// Describes a single window (bounds via DWM, title, process name) without any visibility filtering
    /// beyond requiring a non-empty area. Returns null for the desktop/shell windows.
    /// </summary>
    public static WindowInfo? Describe(IntPtr hwnd) =>
        hwnd == IntPtr.Zero ? null : TryDescribe(hwnd, null, new StringBuilder(256), forEnumeration: false);

    /// <summary>Window bounds without the invisible DWM resize border (falls back to GetWindowRect).</summary>
    public static Rectangle GetVisibleBounds(IntPtr hwnd)
    {
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT r, Marshal.SizeOf<RECT>()) == 0)
        {
            var rect = r.ToRectangle();
            if (rect.Width > 0 && rect.Height > 0) return rect;
        }
        return GetWindowRect(hwnd, out var wr) ? wr.ToRectangle() : Rectangle.Empty;
    }

    /// <summary>True for the desktop, the shell window and the wallpaper host windows.</summary>
    public static bool IsShellWindow(IntPtr hwnd)
    {
        if (hwnd == GetDesktopWindow() || hwnd == GetShellWindow()) return true;
        var cls = GetClassName(hwnd);
        return cls is "Progman" or "WorkerW";
    }

    private static WindowInfo? TryDescribe(IntPtr hwnd, Dictionary<uint, string>? processNames, StringBuilder buffer, bool forEnumeration)
    {
        if (IsShellWindow(hwnd)) return null;

        GetWindowThreadProcessId(hwnd, out uint pid);

        if (forEnumeration)
        {
            if (pid == OwnProcessId) return null;
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return null;
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return null;
            long style = GetWindowLong(hwnd, GWL_STYLE);
            if ((style & WS_CHILD) != 0) return null;
            long exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
            if ((exStyle & WS_EX_TRANSPARENT) != 0) return null; // click-through overlays
        }

        var bounds = GetVisibleBounds(hwnd);
        if (bounds.Width <= 0 || bounds.Height <= 0) return null;

        string title = GetTitle(hwnd, buffer);
        if (forEnumeration && title.Length == 0 && (GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0)
            return null;

        string process;
        if (processNames is null)
            process = GetProcessName(pid);
        else if (!processNames.TryGetValue(pid, out process!))
            processNames[pid] = process = GetProcessName(pid);

        return new WindowInfo(hwnd, bounds, title, process);
    }

    private static string GetTitle(IntPtr hwnd, StringBuilder buffer)
    {
        int len = GetWindowTextLength(hwnd);
        if (len <= 0) return string.Empty;
        buffer.Clear();
        buffer.EnsureCapacity(len + 1);
        GetWindowText(hwnd, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    private static string GetClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(64);
        return CaptureNative.GetClassName(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : string.Empty;
    }

    /// <summary>Process name without extension, or empty if it can't be determined.</summary>
    internal static string GetProcessName(uint pid)
    {
        if (pid == 0) return string.Empty;
        IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h != IntPtr.Zero)
        {
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                if (QueryFullProcessImageName(h, 0, sb, ref size))
                    return Path.GetFileNameWithoutExtension(sb.ToString());
            }
            finally { CloseHandle(h); }
        }
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById((int)pid);
            return p.ProcessName;
        }
        catch
        {
            return string.Empty;
        }
    }
}
