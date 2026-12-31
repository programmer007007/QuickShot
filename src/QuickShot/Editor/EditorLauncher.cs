using System.Drawing;
using QuickShot.Core;
using QuickShot.Services;

namespace QuickShot.Editor;

/// <summary>Opens post-capture <see cref="EditorForm"/> windows (non-modal), or reuses the open one for a new screenshot.</summary>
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
    public void Open(Bitmap image, CaptureInfo info) => OpenWindow(image, info, null, isCapture: false, null);

    /// <inheritdoc />
    public void OpenCapture(Bitmap image, CaptureInfo info, RecentCapture? kept, string? status)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (_marshal.InvokeRequired)
        {
            _marshal.BeginInvoke(new Action(() => OpenCapture(image, info, kept, status)));
            return;
        }
        if (_services.Settings.Current.SingleEditorWindow &&
            Application.OpenForms.OfType<EditorForm>().LastOrDefault(f => f.CanTakeCapture) is { } open)
        {
            try
            {
                open.ShowCapture(image, info, kept);
                open.ShowStatus(status);
                if (open.WindowState == FormWindowState.Minimized) open.WindowState = FormWindowState.Normal;
                BringToFront(open);
            }
            catch (Exception ex)
            {
                Log.Error("Showing the screenshot in the open editor failed", ex);
                Report(ex);
            }
            return;
        }
        OpenWindow(image, info, kept, isCapture: true, status);
    }

    private static void BringToFront(EditorForm form)
    {
        form.TopMost = true;
        form.Show();
        form.Activate();
        EditorNative.ForceForeground(form.Handle);
        form.BeginInvoke(new Action(() =>
        {
            if (form.IsDisposed) return;
            form.TopMost = false;
            form.Activate();
        }));
    }

    private void Report(Exception ex)
    {
        try { _services.Notifications.Show("QuickShot", "Could not open the editor: " + ex.Message, NotificationKind.Error); }
        catch { }
    }

    private void OpenWindow(Bitmap image, CaptureInfo info, RecentCapture? kept, bool isCapture, string? status)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (_marshal.InvokeRequired)
        {
            _marshal.BeginInvoke(new Action(() => OpenWindow(image, info, kept, isCapture, status)));
            return;
        }
        EditorForm? form = null;
        try
        {
            form = new EditorForm(_services, image, info, kept, isCapture);
            if (status is not null) form.ShowStatus(status);
            BringToFront(form);
        }
        catch (Exception ex)
        {
            Log.Error("Opening the editor failed", ex);
            if (form is null) image.Dispose(); // the form owns it once constructed
            else form.Dispose();
            Report(ex);
        }
    }
}
