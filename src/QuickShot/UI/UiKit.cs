using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using QuickShot.Core;

namespace QuickShot.UI;

/// <summary>Colours, fonts and small drawing helpers shared by the QuickShot windows.</summary>
internal static class Theme
{
    public static readonly Color Accent = Color.FromArgb(0x1E, 0x88, 0xE5);
    public static readonly Color AccentHover = Color.FromArgb(0x42, 0xA5, 0xF5);
    public static readonly Color AccentPressed = Color.FromArgb(0x15, 0x65, 0xC0);
    public static readonly Color AccentLight = Color.FromArgb(0xE3, 0xF2, 0xFD);
    public static readonly Color Background = Color.FromArgb(0xF7, 0xF9, 0xFC);
    public static readonly Color Surface = Color.White;
    public static readonly Color Border = Color.FromArgb(0xDA, 0xE1, 0xEA);
    public static readonly Color Text = Color.FromArgb(0x1F, 0x29, 0x37);
    public static readonly Color SubtleText = Color.FromArgb(0x6B, 0x72, 0x80);
    public static readonly Color Error = Color.FromArgb(0xC6, 0x28, 0x28);

    public const string FontName = "Segoe UI";

    private static string? _iconFontName;

    /// <summary>"Segoe Fluent Icons" on Windows 11, "Segoe MDL2 Assets" on Windows 10.</summary>
    public static string IconFontName => _iconFontName ??= ResolveIconFont();

    private static string ResolveIconFont()
    {
        try
        {
            using var fonts = new InstalledFontCollection();
            foreach (var family in fonts.Families)
                if (family.Name.Equals("Segoe Fluent Icons", StringComparison.OrdinalIgnoreCase))
                    return family.Name;
        }
        catch (Exception ex)
        {
            Log.Warn("Could not enumerate installed fonts.", ex);
        }
        return "Segoe MDL2 Assets";
    }

    /// <summary>Segoe MDL2 / Fluent glyph code points.</summary>
    public static class Glyph
    {
        public const string Crop = "";
        public const string Window = "";
        public const string FullScreen = "";
        public const string Monitor = "";
        public const string Repeat = "";
        public const string Folder = "";
        public const string Settings = "";
        public const string Link = "";
        public const string Picture = "";
    }

    public static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Max(1f, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

/// <summary>Exception guards, shell helpers and clipboard helpers for UI code.</summary>
internal static class Ui
{
    /// <summary>Runs <paramref name="action"/> and logs (never rethrows) any exception.</summary>
    public static void Guard(string context, Action action)
    {
        try { action(); }
        catch (Exception ex) { Log.Error($"{context} failed.", ex); }
    }

    /// <summary>Awaits <paramref name="action"/> and logs (never rethrows) any exception.</summary>
    public static async void GuardAsync(string context, Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { Log.Error($"{context} failed.", ex); }
    }

    /// <summary>Opens a folder in Explorer (creating it if needed).</summary>
    public static void OpenFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }

    /// <summary>Opens Explorer with <paramref name="file"/> selected (falls back to its folder).</summary>
    public static void ShowInFolder(string file)
    {
        if (File.Exists(file))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = true });
        else if (Path.GetDirectoryName(file) is { } dir && Directory.Exists(dir))
            OpenFolder(dir);
    }

    /// <summary>Opens a URL in the default browser.</summary>
    public static void OpenUrl(string url) =>
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    /// <summary>Sets clipboard text with retries (the clipboard is often briefly locked by other apps).</summary>
    public static void SetClipboardText(string text) => Clipboard.SetDataObject(text, true, 10, 100);

    /// <summary>Loads an image file into an independent 32bpp bitmap without keeping the file locked.</summary>
    public static Bitmap LoadBitmapNoLock(string path)
    {
        var bytes = File.ReadAllBytes(path);
        using var ms = new MemoryStream(bytes);
        using var img = Image.FromStream(ms, useEmbeddedColorManagement: false, validateImageData: true);
        var bmp = new Bitmap(img.Width, img.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        bmp.SetResolution(96, 96);
        using (var g = Graphics.FromImage(bmp))
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImage(img, new Rectangle(0, 0, img.Width, img.Height), 0, 0, img.Width, img.Height, GraphicsUnit.Pixel);
        }
        return bmp;
    }

    /// <summary>True if the path has an image extension QuickShot can open.</summary>
    public static bool IsImageFile(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".tif" or ".tiff";

    public const string ImageFileFilter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|All files|*.*";

    /// <summary>Brings a form to the foreground reliably, even when called from the tray.</summary>
    public static void ShowAndActivate(Form form)
    {
        if (!form.Visible) form.Show();
        if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;
        form.TopMost = true;   // work around foreground-lock when activated from the tray/another process
        form.TopMost = false;
        form.Activate();
        form.BringToFront();
    }

    /// <summary>DPI of the monitor containing <paramref name="pt"/> (physical coordinates).</summary>
    public static int DpiAt(Point pt)
    {
        try
        {
            var mon = MonitorFromPoint(pt, 2 /* MONITOR_DEFAULTTONEAREST */);
            if (GetDpiForMonitor(mon, 0 /* MDT_EFFECTIVE_DPI */, out uint x, out _) == 0 && x > 0) return (int)x;
        }
        catch (Exception ex)
        {
            Log.Warn("GetDpiForMonitor failed.", ex);
        }
        return 96;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(Point pt, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);
}

/// <summary>The global hotkey actions, with accessors into <see cref="AppSettings"/>.</summary>
internal sealed record HotkeyAction(
    string Id,
    string DisplayName,
    CaptureMode? Mode,
    Func<AppSettings, string> Get,
    Action<AppSettings, string> Set)
{
    public static readonly IReadOnlyList<HotkeyAction> All = new HotkeyAction[]
    {
        new("region", "Capture region", CaptureMode.Region, s => s.HotkeyRegion, (s, v) => s.HotkeyRegion = v),
        new("window", "Capture window", CaptureMode.Window, s => s.HotkeyWindow, (s, v) => s.HotkeyWindow = v),
        new("fullscreen", "Capture full screen", CaptureMode.FullScreen, s => s.HotkeyFullScreen, (s, v) => s.HotkeyFullScreen = v),
        new("monitor", "Capture active monitor", CaptureMode.ActiveMonitor, s => s.HotkeyActiveMonitor, (s, v) => s.HotkeyActiveMonitor = v),
        new("lastregion", "Repeat last region", CaptureMode.LastRegion, s => s.HotkeyLastRegion, (s, v) => s.HotkeyLastRegion = v),
        new("openmain", "Open QuickShot", null, s => s.HotkeyOpenMainWindow, (s, v) => s.HotkeyOpenMainWindow = v),
    };

    public static HotkeyAction For(CaptureMode mode) => All.First(a => a.Mode == mode);

    /// <summary>Normalised display text of the current binding ("" when disabled or invalid).</summary>
    public string DisplayText(AppSettings s) => HotkeyBinding.Parse(Get(s))?.ToString() ?? string.Empty;
}

/// <summary>Settings tabs, used to open <see cref="SettingsForm"/> on a given page.</summary>
public enum SettingsTab { General, Output, Hotkeys, Upload, Translation, About }
