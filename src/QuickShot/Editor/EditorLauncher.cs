using System.Drawing;
using QuickShot.Core;

namespace QuickShot.Editor;

/// <summary>Opens post-capture <see cref="EditorForm"/> windows (non-modal, several may be open at once).</summary>
public sealed class EditorLauncher : IEditorLauncher
{
    private readonly AppServices _services;
    private readonly Control _marshal;

    /// <summary>Must be constructed on the UI thread (it creates a hidden control used to marshal calls).</summary>
    public EditorLauncher(AppServices services)
    {
        _services = services;
        _marshal = new Control();
        _marshal.CreateControl();
        _ = _marshal.Handle;
    }

    /// <inheritdoc />
    public void Open(Bitmap image, CaptureInfo info)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (_marshal.InvokeRequired)
        {
            _marshal.BeginInvoke(new Action(() => Open(image, info)));
            return;
        }
        EditorForm? form = null;
        try
        {
            form = new EditorForm(_services, image, info);
            form.TopMost = true;
            form.Show();
            form.Activate();
            EditorNative.ForceForeground(form.Handle);
            var f = form;
            f.BeginInvoke(new Action(() =>
            {
                if (f.IsDisposed) return;
                f.TopMost = false;
                f.Activate();
            }));
        }
        catch (Exception ex)
        {
            Log.Error("Opening the editor failed", ex);
            if (form is null) image.Dispose(); // the form owns it once constructed
            else form.Dispose();
            try { _services.Notifications.Show("QuickShot", "Could not open the editor: " + ex.Message, NotificationKind.Error); }
            catch { }
        }
    }
}
