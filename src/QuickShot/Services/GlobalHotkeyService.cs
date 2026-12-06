using System.Runtime.InteropServices;
using QuickShot.Core;

namespace QuickShot.Services;

/// <summary>
/// System-wide hotkeys through RegisterHotKey on a message-only window. Must be created and used on the UI thread.
/// Callbacks are posted back to the UI thread's message loop so a slow handler never blocks WM_HOTKEY delivery.
/// </summary>
public sealed class GlobalHotkeyService : IHotkeyService
{
    private readonly HotkeyWindow _window;
    private readonly SynchronizationContext? _context;
    private readonly Dictionary<string, int> _ids = new(StringComparer.Ordinal);
    private readonly Dictionary<int, Action> _callbacks = new();
    private int _nextId = 1;
    private bool _disposed;

    /// <summary>Creates the hidden message-only window. Call on the UI thread.</summary>
    public GlobalHotkeyService()
    {
        _context = SynchronizationContext.Current;
        _window = new HotkeyWindow(OnHotkey);
    }

    /// <inheritdoc />
    public bool Register(string id, HotkeyBinding binding, Action callback)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(callback);

        Unregister(id); // re-registering the same id replaces it
        if (binding is null || binding.IsEmpty) return false;

        var nativeId = _nextId++;
        if (_nextId > 0xBFFF) _nextId = 1; // application hotkey ids must be within 0x0000..0xBFFF
        var mods = ServicesNative.MOD_NOREPEAT | binding.Win32Modifiers;
        if (!ServicesNative.RegisterHotKey(_window.Handle, nativeId, mods, (uint)binding.Key))
        {
            var err = Marshal.GetLastWin32Error();
            Log.Warn($"RegisterHotKey failed for '{id}' ({binding}): Win32 error {err}.");
            return false;
        }
        _ids[id] = nativeId;
        _callbacks[nativeId] = callback;
        Log.Info($"Hotkey '{id}' registered as {binding}.");
        return true;
    }

    /// <inheritdoc />
    public void Unregister(string id)
    {
        if (_disposed || id is null || !_ids.Remove(id, out var nativeId)) return;
        _callbacks.Remove(nativeId);
        ServicesNative.UnregisterHotKey(_window.Handle, nativeId);
    }

    /// <inheritdoc />
    public void UnregisterAll()
    {
        if (_disposed) return;
        foreach (var nativeId in _ids.Values) ServicesNative.UnregisterHotKey(_window.Handle, nativeId);
        _ids.Clear();
        _callbacks.Clear();
    }

    /// <summary>Unregisters every hotkey and destroys the window.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        UnregisterAll();
        _disposed = true;
        _window.DestroyHandle();
    }

    private void OnHotkey(int nativeId)
    {
        if (!_callbacks.TryGetValue(nativeId, out var callback)) return;

        void Run()
        {
            try { callback(); }
            catch (Exception ex) { Log.Error("Hotkey callback failed.", ex); }
        }

        // Defer so WndProc returns immediately; WindowsFormsSynchronizationContext.Post uses BeginInvoke.
        if (_context is not null) _context.Post(_ => Run(), null);
        else Run();
    }

    /// <summary>Message-only window that receives WM_HOTKEY.</summary>
    private sealed class HotkeyWindow : NativeWindow
    {
        private readonly Action<int> _onHotkey;

        public HotkeyWindow(Action<int> onHotkey)
        {
            _onHotkey = onHotkey;
            CreateHandle(new CreateParams { Caption = "QuickShot.Hotkeys", Parent = ServicesNative.HWND_MESSAGE });
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == ServicesNative.WM_HOTKEY)
            {
                _onHotkey((int)m.WParam);
                return;
            }
            base.WndProc(ref m);
        }
    }
}
