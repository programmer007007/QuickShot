using System.Runtime.InteropServices;
using QuickShot.Core;

namespace QuickShot.UI;

/// <summary>
/// A read-only text box that records a global hotkey combination when the user presses it.
/// Backspace or Delete clears it. A modifier is required unless the key is PrintScreen or F1–F24.
/// </summary>
public sealed class HotkeyBox : TextBox
{
    private const int WM_KEYDOWN = 0x0100, WM_SYSKEYDOWN = 0x0104;
    private const int VK_LWIN = 0x5B, VK_RWIN = 0x5C;

    private HotkeyBinding _binding = HotkeyBinding.None;

    /// <summary>Raised when <see cref="Binding"/> changes through user input or the setter.</summary>
    public event EventHandler? BindingChanged;

    /// <summary>Creates an empty hotkey box.</summary>
    public HotkeyBox()
    {
        ReadOnly = true;
        ShortcutsEnabled = false;
        BackColor = SystemColors.Window;
        Cursor = Cursors.Arrow;
        PlaceholderText = "Press a shortcut…";
        UpdateText();
    }

    /// <summary>The recorded combination (<see cref="HotkeyBinding.None"/> when cleared).</summary>
    public HotkeyBinding Binding
    {
        get => _binding;
        set
        {
            value ??= HotkeyBinding.None;
            if (_binding == value) { UpdateText(); return; }
            _binding = value;
            UpdateText();
            BindingChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <inheritdoc />
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        try
        {
            if (msg.Msg is WM_KEYDOWN or WM_SYSKEYDOWN)
            {
                var key = keyData & Keys.KeyCode;
                var mods = keyData & Keys.Modifiers;
                // Keep plain Tab / Shift+Tab / Esc for dialog navigation.
                if ((key == Keys.Tab && (mods == Keys.None || mods == Keys.Shift)) || (key == Keys.Escape && mods == Keys.None))
                    return base.ProcessCmdKey(ref msg, keyData);
                HandleKey(keyData);
                return true;
            }
        }
        catch (Exception ex)
        {
            Log.Error("HotkeyBox key handling failed.", ex);
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        // Normally consumed by ProcessCmdKey; this catches anything that slipped through.
        e.Handled = e.SuppressKeyPress = true;
    }

    /// <inheritdoc />
    protected override void OnKeyPress(KeyPressEventArgs e) => e.Handled = true;

    /// <inheritdoc />
    protected override void OnKeyUp(KeyEventArgs e)
    {
        try
        {
            // PrintScreen frequently arrives only as WM_KEYUP / WM_SYSKEYUP.
            if (e.KeyCode == Keys.PrintScreen)
            {
                HandleKey(e.KeyData);
                e.Handled = true;
                return;
            }
            if (!IsAnyModifierDown()) UpdateText(); // drop the "Ctrl+…" preview once modifiers are released
        }
        catch (Exception ex)
        {
            Log.Error("HotkeyBox key-up handling failed.", ex);
        }
        base.OnKeyUp(e);
    }

    /// <inheritdoc />
    protected override void OnLeave(EventArgs e)
    {
        UpdateText();
        base.OnLeave(e);
    }

    private void HandleKey(Keys keyData)
    {
        var key = keyData & Keys.KeyCode;
        var mods = keyData & Keys.Modifiers;
        bool win = IsWinDown();

        if ((key is Keys.Back or Keys.Delete) && mods == Keys.None && !win)
        {
            Binding = HotkeyBinding.None;
            return;
        }

        var binding = HotkeyBinding.FromKeyData(keyData) with { Win = win };
        if (binding.IsEmpty)
        {
            // Only modifiers so far: show a live preview.
            Text = PreviewModifiers(binding) + "…";
            return;
        }

        bool hasModifier = binding.Ctrl || binding.Alt || binding.Shift || binding.Win;
        bool standalone = key == Keys.PrintScreen || (key >= Keys.F1 && key <= Keys.F24);
        if (!hasModifier && !standalone)
        {
            Text = "Add Ctrl, Alt, Shift or Win";
            return;
        }
        Binding = binding;
    }

    private static string PreviewModifiers(HotkeyBinding b) =>
        (b.Ctrl ? "Ctrl+" : "") + (b.Alt ? "Alt+" : "") + (b.Shift ? "Shift+" : "") + (b.Win ? "Win+" : "");

    private void UpdateText() => Text = _binding.IsEmpty ? string.Empty : _binding.ToString();

    private static bool IsWinDown() => (GetKeyState(VK_LWIN) & 0x8000) != 0 || (GetKeyState(VK_RWIN) & 0x8000) != 0;

    private static bool IsAnyModifierDown() => ModifierKeys != Keys.None || IsWinDown();

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int nVirtKey);
}
