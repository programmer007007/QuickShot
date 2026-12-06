using System.Drawing;
using QuickShot.Core;

namespace QuickShot.Editor;

/// <summary>Keeps track of the always-on-top pinned screenshots (<see cref="PinForm"/>).</summary>
public sealed class PinService : IPinService
{
    private readonly List<PinForm> _pins = new();

    public PinService() { }

    /// <inheritdoc />
    public void Pin(Image image, Rectangle? screenBounds = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        var clone = new Bitmap(image);
        PinForm? form = null;
        try
        {
            form = new PinForm(clone, screenBounds, this);
            form.FormClosed += (_, _) => _pins.Remove(form);
            _pins.Add(form);
            form.Show();
            form.Activate();
        }
        catch (Exception ex)
        {
            Log.Error("Pinning failed", ex);
            if (form is null) clone.Dispose();
            else { _pins.Remove(form); form.Dispose(); }
            throw;
        }
    }

    /// <inheritdoc />
    public void CloseAll()
    {
        foreach (var p in _pins.ToArray())
        {
            try { if (!p.IsDisposed) p.Close(); }
            catch (Exception ex) { Log.Warn("Closing a pin failed", ex); }
        }
        _pins.Clear();
    }
}
