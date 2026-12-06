using System.Text;

namespace QuickShot.Core;

/// <summary>A global hotkey: one non-modifier key plus modifiers. Text form: "Ctrl+Alt+Shift+Win+Key".</summary>
public sealed record HotkeyBinding(Keys Key, bool Ctrl, bool Alt, bool Shift, bool Win)
{
    public static readonly HotkeyBinding None = new(Keys.None, false, false, false, false);

    public bool IsEmpty => Key == Keys.None;

    /// <summary>Win32 MOD_* flags for RegisterHotKey (without MOD_NOREPEAT).</summary>
    public uint Win32Modifiers =>
        (Alt ? 0x1u : 0) | (Ctrl ? 0x2u : 0) | (Shift ? 0x4u : 0) | (Win ? 0x8u : 0);

    public static HotkeyBinding FromKeyData(Keys keyData)
    {
        var key = keyData & Keys.KeyCode;
        if (IsModifierKey(key)) key = Keys.None;
        return new HotkeyBinding(key,
            keyData.HasFlag(Keys.Control), keyData.HasFlag(Keys.Alt), keyData.HasFlag(Keys.Shift), false);
    }

    public static bool IsModifierKey(Keys k) => k is Keys.ControlKey or Keys.LControlKey or Keys.RControlKey
        or Keys.ShiftKey or Keys.LShiftKey or Keys.RShiftKey or Keys.Menu or Keys.LMenu or Keys.RMenu
        or Keys.LWin or Keys.RWin;

    public override string ToString()
    {
        if (IsEmpty) return string.Empty;
        var sb = new StringBuilder();
        if (Ctrl) sb.Append("Ctrl+");
        if (Alt) sb.Append("Alt+");
        if (Shift) sb.Append("Shift+");
        if (Win) sb.Append("Win+");
        sb.Append(KeyName(Key));
        return sb.ToString();
    }

    private static string KeyName(Keys k) => k switch
    {
        Keys.PrintScreen => "PrintScreen",
        >= Keys.D0 and <= Keys.D9 => ((char)('0' + (k - Keys.D0))).ToString(),
        _ => k.ToString(),
    };

    /// <summary>Parses "Ctrl+Shift+PrintScreen". Returns <see cref="None"/> for empty text, null if invalid.</summary>
    public static HotkeyBinding? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return None;
        bool ctrl = false, alt = false, shift = false, win = false;
        Keys key = Keys.None;
        foreach (var raw in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": ctrl = true; continue;
                case "alt": alt = true; continue;
                case "shift": shift = true; continue;
                case "win" or "windows": win = true; continue;
                case "prtsc" or "printscreen" or "print" or "snapshot": key = Keys.PrintScreen; continue;
            }
            if (key != Keys.None) return null; // two non-modifier keys
            if (raw.Length == 1 && char.IsDigit(raw[0])) { key = Keys.D0 + (raw[0] - '0'); continue; }
            if (!Enum.TryParse(raw, ignoreCase: true, out Keys parsed) || IsModifierKey(parsed)) return null;
            key = parsed;
        }
        return key == Keys.None ? null : new HotkeyBinding(key, ctrl, alt, shift, win);
    }
}
