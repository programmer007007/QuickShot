using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using QuickShot.Core;
using QuickShot.Services;

namespace QuickShot.UI;

/// <summary>
/// Orchestrates a capture: hide QuickShot's own windows → optional countdown → capture or interactive
/// selection → after-capture behaviour (editor, save, copy or upload). Call on the UI thread.
/// Never throws: failures are logged and reported as notifications.
/// </summary>
public sealed class CaptureWorkflow : ICaptureWorkflow
{
    private const int FadeDelayMs = 200;
    private const int BadgeGoneDelayMs = 100;

    private readonly AppServices _services;
    private int _busy;

    /// <summary>Creates the workflow. Called by the composition root.</summary>
    public CaptureWorkflow(AppServices services) => _services = services;

    private AppSettings Settings => _services.Settings.Current;

    /// <inheritdoc />
    public async Task RunAsync(CaptureMode mode, int? delaySecondsOverride = null)
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1)
        {
            Log.Info($"Capture {mode} ignored: another capture is in progress.");
            return;
        }

        var hidden = new List<Form>();
        Bitmap? image = null;
        bool guardReleased = false;
        try
        {
            hidden = HideOwnWindows();
            if (hidden.Count > 0) await Task.Delay(FadeDelayMs);

            int delay = Math.Max(0, delaySecondsOverride ?? Settings.CaptureDelaySeconds);
            if (delay > 0)
            {
                if (!await CountdownForm.RunAsync(delay)) { Log.Info("Delayed capture cancelled."); return; }
                await Task.Delay(BadgeGoneDelayMs);
            }

            CaptureInfo? info;
            (image, info) = Capture(mode);
            if (image is null || info is null) return; // cancelled

            RestoreWindows(hidden);
            Interlocked.Exchange(ref _busy, 0); // capture is done; allow the next one during an upload
            guardReleased = true;

            var owned = image;
            image = null; // ownership passes to HandleAfterCaptureAsync
            await HandleAfterCaptureAsync(owned, info);
        }
        catch (Exception ex)
        {
            Log.Error($"Capture {mode} failed.", ex);
            Notify("Capture failed", ex.Message, NotificationKind.Error);
        }
        finally
        {
            image?.Dispose();
            RestoreWindows(hidden);
            if (!guardReleased) Interlocked.Exchange(ref _busy, 0);
        }
    }

    /// <inheritdoc />
    public void OpenFile(string path)
    {
        try
        {
            var bmp = Ui.LoadBitmapNoLock(path);
            _services.Editor.Open(bmp, new CaptureInfo(CaptureMode.Region, new Rectangle(0, 0, bmp.Width, bmp.Height),
                DateTime.Now, Path.GetFileNameWithoutExtension(path)));
        }
        catch (Exception ex)
        {
            Log.Error($"Opening {path} failed.", ex);
            Notify("Could not open image", $"{Path.GetFileName(path)}: {ex.Message}", NotificationKind.Error);
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Capture
    // ------------------------------------------------------------------------------------------------

    private (Bitmap? Image, CaptureInfo? Info) Capture(CaptureMode mode)
    {
        var capture = _services.Capture;
        switch (mode)
        {
            case CaptureMode.Region:
            case CaptureMode.Window:
                return CaptureInteractive(mode);

            case CaptureMode.FullScreen:
            {
                var fg = ForegroundOrNull();
                var vb = capture.VirtualScreenBounds;
                return (capture.CaptureRectangle(vb), MakeInfo(mode, vb, fg));
            }

            case CaptureMode.ActiveMonitor:
            {
                var fg = ForegroundOrNull();
                var bounds = capture.GetMonitorBoundsAtCursor();
                return (capture.CaptureRectangle(bounds), MakeInfo(mode, bounds, fg));
            }

            case CaptureMode.LastRegion:
            {
                var last = Settings.LastRegion;
                if (last is null) return CaptureInteractive(CaptureMode.Region);
                var bounds = Rectangle.Intersect(last.Value, capture.VirtualScreenBounds);
                if (bounds.Width < 1 || bounds.Height < 1) return CaptureInteractive(CaptureMode.Region);
                var fg = ForegroundOrNull();
                return (capture.CaptureRectangle(bounds), MakeInfo(mode, bounds, fg));
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(mode), mode, null);
        }
    }

    private (Bitmap? Image, CaptureInfo? Info) CaptureInteractive(CaptureMode mode)
    {
        var capture = _services.Capture;
        var vb = capture.VirtualScreenBounds;
        using var snapshot = capture.CaptureRectangle(vb);
        var selection = _services.RegionSelector.Select(snapshot, vb, mode == CaptureMode.Window);
        if (selection is null) return (null, null);

        var local = selection.Bounds;
        local.Offset(-vb.X, -vb.Y);
        local = Rectangle.Intersect(local, new Rectangle(0, 0, snapshot.Width, snapshot.Height));
        if (local.Width < 1 || local.Height < 1) return (null, null);

        var cropped = new Bitmap(local.Width, local.Height, PixelFormat.Format32bppArgb);
        cropped.SetResolution(snapshot.HorizontalResolution, snapshot.VerticalResolution);
        using (var g = Graphics.FromImage(cropped))
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(snapshot, new Rectangle(0, 0, local.Width, local.Height), local, GraphicsUnit.Pixel);
        }

        var virtualRect = new Rectangle(local.X + vb.X, local.Y + vb.Y, local.Width, local.Height);
        try
        {
            Settings.LastRegion = virtualRect;
            _services.Settings.Save();
        }
        catch (Exception ex)
        {
            Log.Warn("Saving the last region failed.", ex);
        }
        return (cropped, new CaptureInfo(mode, virtualRect, DateTime.Now, selection.WindowTitle, selection.ProcessName));
    }

    private RegionSelection? ForegroundOrNull()
    {
        try { return _services.Capture.GetForegroundWindow(); }
        catch (Exception ex) { Log.Warn("Reading the foreground window failed.", ex); return null; }
    }

    private static CaptureInfo MakeInfo(CaptureMode mode, Rectangle bounds, RegionSelection? fg) =>
        new(mode, bounds, DateTime.Now, fg?.WindowTitle, fg?.ProcessName);

    // ------------------------------------------------------------------------------------------------
    // After capture
    // ------------------------------------------------------------------------------------------------

    private async Task HandleAfterCaptureAsync(Bitmap image, CaptureInfo info)
    {
        bool ownsImage = true;
        try
        {
            TryRun("Capture sound", () => _services.Notifications.PlayCaptureSound());

            var s = Settings;
            // Neither step may cost the user the screenshot: on failure they are told and it goes on.
            string? copied = null;
            try { copied = CopyAfterCapture(s.ClipboardAfterCapture, image, info); }
            catch (Exception ex)
            {
                Log.Error("Copying after the capture failed.", ex);
                Notify("Could not copy the screenshot", ex.Message, NotificationKind.Error);
            }
            RecentCapture? kept = null;
            if (s.KeepRecentCaptures) TryRun("Keep screenshot", () => kept = _services.Recent.Add(image, info));

            switch (s.AfterCapture)
            {
                case AfterCaptureBehavior.OpenEditor:
                    ownsImage = false; // the editor takes ownership
                    _services.Editor.OpenCapture(image, info, kept, copied);
                    break;

                case AfterCaptureBehavior.AutoSaveAndCopy:
                {
                    var group = _services.GroupSave;
                    bool toGroup = group.IsActive;
                    var path = toGroup ? group.Save(image, info) : _services.Output.SaveToDefaultFolder(image, info);
                    if (copied is null) _services.Output.CopyImageToClipboard(image);
                    if (!toGroup) Notify("Saved " + Path.GetFileName(path), "Copied to the clipboard. Click to show it in its folder.",
                        NotificationKind.Success, () => TryRun("Show in folder", () => Ui.ShowInFolder(path)));
                    break;
                }

                case AfterCaptureBehavior.CopyToClipboard:
                    if (copied is null) _services.Output.CopyImageToClipboard(image);
                    Notify("Copied to clipboard", $"{image.Width} × {image.Height} screenshot is ready to paste.",
                        NotificationKind.Success);
                    break;

                case AfterCaptureBehavior.UploadAndCopyLink:
                    await UploadAndCopyLinkAsync(image, info);
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error("After-capture action failed.", ex);
            Notify("Capture failed", ex.Message, NotificationKind.Error);
        }
        finally
        {
            if (ownsImage) image.Dispose();
        }
    }

    /// <summary>Does what the user chose for the clipboard. Returns a status text, or null when nothing was copied.</summary>
    private string? CopyAfterCapture(CaptureClipboard choice, Bitmap image, CaptureInfo info)
    {
        switch (choice)
        {
            case CaptureClipboard.Image:
                _services.Output.CopyImageToClipboard(image);
                return "Image copied to the clipboard";
            case CaptureClipboard.TempFile:
                return "Temp file copied: " + _services.Output.CopyTempFileToClipboard(image, info);
            default:
                return null;
        }
    }

    /// <summary>
    /// Uploads an image to the temporary host, copies the link and notifies. Never throws.
    /// Shared with the main window's "Get temp link".
    /// </summary>
    internal async Task UploadAndCopyLinkAsync(Image image, CaptureInfo info)
    {
        try
        {
            var result = await _services.Upload.UploadAsync(image, info);
            if (result.Success && !string.IsNullOrEmpty(result.Url))
            {
                var url = result.Url;
                TryRun("Copy link", () => Ui.SetClipboardText(url));
                Notify("Link copied", url, NotificationKind.Success, () => TryRun("Open link", () => Ui.OpenUrl(url)));
                if (Settings.OpenLinkInBrowserAfterUpload) TryRun("Open link", () => Ui.OpenUrl(url));
            }
            else
            {
                Notify("Upload failed", result.Error ?? "The upload service did not return a link.", NotificationKind.Error);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Upload failed.", ex);
            Notify("Upload failed", ex.Message, NotificationKind.Error);
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------------------------------------

    private static List<Form> HideOwnWindows()
    {
        var hidden = new List<Form>();
        foreach (var form in Application.OpenForms.Cast<Form>().ToList())
        {
            if (form is not (MainForm or SettingsForm)) continue;
            if (!form.Visible || form.WindowState == FormWindowState.Minimized) continue;
            form.Hide();
            hidden.Add(form);
        }
        return hidden;
    }

    private static void RestoreWindows(List<Form> forms)
    {
        foreach (var form in forms)
        {
            try { if (!form.IsDisposed) form.Show(); }
            catch (Exception ex) { Log.Warn("Restoring a window after capture failed.", ex); }
        }
        forms.Clear();
    }

    private void Notify(string title, string message, NotificationKind kind, Action? onClick = null) =>
        TryRun("Notification", () => _services.Notifications.Show(title, message, kind, onClick));

    private static void TryRun(string context, Action action)
    {
        try { action(); }
        catch (Exception ex) { Log.Error($"{context} failed.", ex); }
    }
}
