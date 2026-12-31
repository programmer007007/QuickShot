using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using QuickShot.Core;
using QuickShot.UI;

namespace QuickShot.Services;

/// <summary>One screenshot kept in the temp folder, with a small preview for the editor's strip.</summary>
public sealed class RecentCapture
{
    internal RecentCapture(string path, CaptureInfo info, Size size)
    {
        Path = path;
        Info = info;
        Size = size;
    }

    /// <summary>The lossless PNG in the captures folder (it exists once <see cref="IsStored"/> is true).</summary>
    public string Path { get; }
    public CaptureInfo Info { get; internal set; }
    /// <summary>Image size; empty until the preview of an older file has been read.</summary>
    public Size Size { get; internal set; }
    /// <summary>Small preview, or null while it is being read. Owned by the service.</summary>
    public Bitmap? Thumbnail { get; internal set; }
    /// <summary>True once the file is completely written.</summary>
    public bool IsStored { get; internal set; }
    /// <summary>Deleted by the user, maybe before the background writer was done.</summary>
    internal bool Deleted { get; set; }
}

/// <summary>
/// Keeps every screenshot as a PNG for <see cref="MaxAge"/> and lists the newest <see cref="MaxItems"/>.
/// Files are written and previews are read in the background. Use from the UI thread only;
/// <see cref="Changed"/> is raised there.
/// </summary>
public sealed class RecentCapturesService : IRecentCapturesService
{
    internal const int MaxItems = 50;
    internal const string NameFormat = "yyyy-MM-dd_HH-mm-ss-fff";
    internal static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);
    private static readonly Size ThumbnailLimit = new(152, 104);

    private readonly string _folder;
    private readonly List<RecentCapture> _items = new();
    private bool _loaded;

    public RecentCapturesService(string folder)
    {
        _folder = folder;
        // Runs at every start, so old screenshots also go away after the feature is switched off.
        _ = Task.Run(() => OutputService.CleanupOldFiles(folder, MaxAge, DateTime.UtcNow));
    }

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public IReadOnlyList<RecentCapture> Items
    {
        get
        {
            EnsureLoaded();
            return _items;
        }
    }

    /// <inheritdoc />
    public RecentCapture Add(Bitmap image, CaptureInfo info)
    {
        ArgumentNullException.ThrowIfNull(image);
        EnsureLoaded();
        Directory.CreateDirectory(_folder);
        var name = info.Timestamp.ToString(NameFormat, CultureInfo.InvariantCulture);
        var path = OutputService.MakeUniquePath(_folder, name, ".png", p => File.Exists(p) || _items.Any(i => i.Path == p));
        var item = new RecentCapture(path, info, image.Size) { Thumbnail = MakeThumbnail(image) };
        _items.Insert(0, item);
        TrimList();

        // The editor owns (and may dispose) the image, so the background writer gets its own copy.
        var copy = new Bitmap(image);
        copy.SetResolution(image.HorizontalResolution, image.VerticalResolution);
        var post = Poster();
        _ = Task.Run(() =>
        {
            try
            {
                using (copy)
                {
                    var tmp = path + ".tmp";
                    copy.Save(tmp, ImageFormat.Png);
                    File.Move(tmp, path);
                }
                post(() =>
                {
                    if (!item.Deleted) { item.IsStored = true; return; }
                    try { File.Delete(path); }
                    catch (Exception ex) { Log.Warn($"Deleting '{path}' failed.", ex); }
                });
            }
            catch (Exception ex)
            {
                Log.Error($"Keeping the screenshot in '{path}' failed.", ex);
            }
        });
        _ = Task.Run(() => OutputService.CleanupOldFiles(_folder, MaxAge, DateTime.UtcNow));

        Changed?.Invoke(this, EventArgs.Empty);
        return item;
    }

    /// <inheritdoc />
    public void Remove(RecentCapture item)
    {
        if (!_items.Remove(item)) return;
        Changed?.Invoke(this, EventArgs.Empty);
        item.Thumbnail?.Dispose();
        item.Thumbnail = null;
    }

    /// <inheritdoc />
    public void Delete(RecentCapture item)
    {
        File.Delete(item.Path); // no error when it is already gone
        item.Deleted = true;
        item.IsStored = false;
        Remove(item);
    }

    /// <inheritdoc />
    public int CountAll()
    {
        EnsureLoaded();
        return _items.Select(i => i.Path).Union(StoredFiles(), StringComparer.OrdinalIgnoreCase).Count();
    }

    /// <inheritdoc />
    public int DeleteAll()
    {
        EnsureLoaded();
        int failed = 0;
        foreach (var item in _items.ToArray())
        {
            try { Delete(item); }
            catch (Exception ex) { failed++; Log.Warn($"Deleting '{item.Path}' failed.", ex); }
        }
        foreach (var path in StoredFiles().Where(p => !_items.Exists(i => i.Path == p)))
        {
            try { File.Delete(path); }
            catch (Exception ex) { failed++; Log.Warn($"Deleting '{path}' failed.", ex); }
        }
        return failed;
    }

    private string[] StoredFiles() => Directory.Exists(_folder) ? Directory.GetFiles(_folder, "*.png") : Array.Empty<string>();

    private void TrimList()
    {
        while (_items.Count > MaxItems)
        {
            var old = _items[^1];
            _items.RemoveAt(_items.Count - 1);
            old.Thumbnail?.Dispose();
            old.Thumbnail = null;
        }
    }

    /// <summary>Lists the files of earlier sessions once; their previews follow from the background.</summary>
    private void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!Directory.Exists(_folder)) return;
            foreach (var (path, time) in Directory.EnumerateFiles(_folder, "*.png")
                         .Select(p => (Path: p, Time: TimeOf(p)))
                         .Where(f => DateTime.Now - f.Time <= MaxAge)
                         .OrderByDescending(f => f.Time).ThenByDescending(f => f.Path, StringComparer.OrdinalIgnoreCase)
                         .Take(MaxItems))
                _items.Add(new RecentCapture(path, new CaptureInfo(CaptureMode.Region, Rectangle.Empty, time), Size.Empty) { IsStored = true });
        }
        catch (Exception ex)
        {
            Log.Warn($"Listing the kept screenshots in '{_folder}' failed.", ex);
        }
        if (_items.Count == 0) return;

        var pending = _items.ToArray();
        var post = Poster();
        _ = Task.Run(() =>
        {
            foreach (var item in pending)
            {
                try
                {
                    Bitmap thumb;
                    Size size;
                    using (var full = Ui.LoadBitmapNoLock(item.Path))
                    {
                        size = full.Size;
                        thumb = MakeThumbnail(full);
                    }
                    post(() =>
                    {
                        if (!_items.Contains(item)) { thumb.Dispose(); return; }
                        item.Thumbnail = thumb;
                        item.Size = size;
                        item.Info = item.Info with { Bounds = new Rectangle(Point.Empty, size) };
                        Changed?.Invoke(this, EventArgs.Empty);
                    });
                }
                catch (Exception ex)
                {
                    Log.Warn($"Reading the kept screenshot '{item.Path}' failed.", ex);
                    post(() => Remove(item));
                }
            }
        });
    }

    /// <summary>When the screenshot was taken: from the file name, else from the file itself.</summary>
    internal static DateTime TimeOf(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        if (name.Length >= NameFormat.Length &&
            DateTime.TryParseExact(name[..NameFormat.Length], NameFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
            return t;
        return File.GetLastWriteTime(path);
    }

    /// <summary>Scales down (never up) to the preview size, keeping the proportions.</summary>
    internal static Bitmap MakeThumbnail(Image image)
    {
        double scale = Math.Min(1.0, Math.Min((double)ThumbnailLimit.Width / image.Width, (double)ThumbnailLimit.Height / image.Height));
        var size = new Size(Math.Max(1, (int)Math.Round(image.Width * scale)), Math.Max(1, (int)Math.Round(image.Height * scale)));
        var thumb = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(thumb);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(image, new Rectangle(Point.Empty, size), 0, 0, image.Width, image.Height, GraphicsUnit.Pixel);
        return thumb;
    }

    /// <summary>Runs an action on the calling (UI) thread later; without a message loop it runs in place.</summary>
    private static Action<Action> Poster()
    {
        var context = SynchronizationContext.Current;
        return context is null ? action => action() : action => context.Post(_ => action(), null);
    }
}
