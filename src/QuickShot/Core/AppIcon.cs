using System.Drawing;

namespace QuickShot.Core;

/// <summary>The application icon (embedded in the exe via ApplicationIcon). Use for every Form and the tray.</summary>
public static class AppIcon
{
    private static Icon? _icon;

    public static Icon Get()
    {
        if (_icon is not null) return _icon;
        try { _icon = Icon.ExtractAssociatedIcon(AppPaths.ExecutablePath); } catch { }
        return _icon ??= SystemIcons.Application;
    }

    /// <summary>Icon at the given size (e.g. SystemInformation.SmallIconSize for the tray).</summary>
    public static Icon Get(Size size)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "app.ico");
        try { if (File.Exists(path)) return new Icon(path, size); } catch { }
        return new Icon(Get(), size);
    }
}
