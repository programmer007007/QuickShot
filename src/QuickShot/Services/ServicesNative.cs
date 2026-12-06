using System.Runtime.InteropServices;

namespace QuickShot.Services;

/// <summary>Win32 interop used by the services layer.</summary>
internal static class ServicesNative
{
    /// <summary>Posted to the registering window when a hotkey is pressed.</summary>
    public const int WM_HOTKEY = 0x0312;

    /// <summary>Suppresses auto-repeat notifications while the key combination is held down.</summary>
    public const uint MOD_NOREPEAT = 0x4000;

    /// <summary>Parent handle that creates a message-only window.</summary>
    public static readonly IntPtr HWND_MESSAGE = new(-3);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
