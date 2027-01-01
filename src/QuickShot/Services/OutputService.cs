using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using QuickShot.Core;

namespace QuickShot.Services;

/// <summary>File naming, image encoding, saving and clipboard output.</summary>
public sealed partial class OutputService : IOutputService
{
    /// <summary>Maximum length of a generated file name (without extension).</summary>
    internal const int MaxNameLength = 150;

    /// <summary>Fallback file name when the pattern expands to nothing usable.</summary>
    internal const string FallbackName = "QuickShot";

    /// <summary>Filter string of the Save As dialog; indices 1..3 map to PNG, JPEG, BMP.</summary>
    internal const string SaveAsFilter = "PNG image|*.png|JPEG image|*.jpg;*.jpeg|Bitmap|*.bmp";

    private static readonly TimeSpan TempMaxAge = TimeSpan.FromDays(7);
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private readonly ISettingsService _settings;
    private readonly IHistoryService _history;
    private readonly object _counterGate = new();
    private int _tempCleanupDone;

    /// <summary>Creates the service.</summary>
    public OutputService(ISettingsService settings, IHistoryService history)
    {
        _settings = settings;
        _history = history;
    }

    /// <inheritdoc />
    public string FileExtension => ExtensionFor(_settings.Current.ImageFormat);

    /// <summary>
    /// Expands settings.FileNamePattern for <paramref name="info"/> and sanitizes it. Returns a name without extension.
    /// When the pattern uses {counter}, settings.Counter is incremented and saved.
    /// </summary>
    public string BuildFileName(CaptureInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        var s = _settings.Current;
        string expanded;
        if (UsesCounter(s.FileNamePattern))
        {
            lock (_counterGate)
            {
                expanded = ExpandPattern(s.FileNamePattern, info, s.Counter);
                s.Counter = s.Counter >= int.MaxValue - 1 ? 1 : s.Counter + 1;
                try { _settings.Save(); }
                catch (Exception ex) { Log.Warn("Could not save the file-name counter.", ex); }
            }
        }
        else
        {
            expanded = ExpandPattern(s.FileNamePattern, info, s.Counter);
        }
        return SanitizeFileName(expanded);
    }

    /// <summary>Encodes in the configured format (JPEG uses settings.JpegQuality).</summary>
    public byte[] Encode(Image image) => Encode(image, _settings.Current.ImageFormat, _settings.Current.JpegQuality);

    /// <inheritdoc />
    public string SaveToDefaultFolder(Image image, CaptureInfo info)
    {
        var path = SaveToFolder(image, info, _settings.Current.SaveFolder);
        if (_settings.Current.OpenFolderAfterSave) RevealInExplorer(path);
        return path;
    }

    /// <inheritdoc />
    public string SaveToFolder(Image image, CaptureInfo info, string folder)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        Directory.CreateDirectory(folder);
        var path = MakeUniquePath(folder, BuildFileName(info), FileExtension, File.Exists);
        var bytes = Encode(image);
        WriteNew(path, bytes);
        Log.Info($"Saved {image.Width}x{image.Height} capture to '{path}'.");
        AddHistory(path, image, info);
        return path;
    }

    /// <inheritdoc />
    public string? SaveAs(Image image, CaptureInfo info, IWin32Window? owner)
    {
        ArgumentNullException.ThrowIfNull(image);
        var s = _settings.Current;
        using var dlg = new SaveFileDialog
        {
            Title = "Save screenshot as",
            Filter = SaveAsFilter,
            FilterIndex = FilterIndexFor(s.ImageFormat),
            DefaultExt = FileExtension.TrimStart('.'),
            AddExtension = true,
            OverwritePrompt = true,
            FileName = BuildFileName(info) + FileExtension,
        };
        try
        {
            dlg.InitialDirectory = SaveAsStartFolder(s.LastSaveAsFolder, s.SaveFolder, Directory.Exists) ?? string.Empty;
        }
        catch (Exception)
        {
            // An invalid folder path simply leaves the dialog's default directory.
        }

        if (dlg.ShowDialog(owner) != DialogResult.OK || string.IsNullOrWhiteSpace(dlg.FileName)) return null;

        var path = dlg.FileName;
        var format = FormatFromExtension(Path.GetExtension(path));
        if (format is null)
        {
            format = FormatFromFilterIndex(dlg.FilterIndex);
            path += ExtensionFor(format.Value);
        }

        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllBytes(path, Encode(image, format.Value, s.JpegQuality));
        Log.Info($"Saved capture as '{path}' ({format}).");
        RememberSaveAsFolder(path);
        AddHistory(path, image, info);
        return path;
    }

    /// <inheritdoc />
    public string? GetSaveAsFolder()
    {
        var s = _settings.Current;
        try { return SaveAsStartFolder(s.LastSaveAsFolder, s.SaveFolder, Directory.Exists); }
        catch (Exception) { return null; }
    }

    /// <inheritdoc />
    public void RememberSaveAsFolder(string savedFilePath)
    {
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(savedFilePath));
            if (string.IsNullOrEmpty(dir)) return;
            var s = _settings.Current;
            if (string.Equals(s.LastSaveAsFolder, dir, StringComparison.OrdinalIgnoreCase)) return;
            s.LastSaveAsFolder = dir;
            _settings.Save();
        }
        catch (Exception ex)
        {
            Log.Warn("Could not remember the Save As folder.", ex);
        }
    }

    /// <inheritdoc />
    public string SaveToTemp(Image image, CaptureInfo info)
    {
        ArgumentNullException.ThrowIfNull(image);
        var dir = AppPaths.TempDir;
        if (Interlocked.Exchange(ref _tempCleanupDone, 1) == 0) CleanupOldFiles(dir, TempMaxAge, DateTime.UtcNow);

        var path = MakeUniquePath(dir, BuildFileName(info), FileExtension, File.Exists);
        WriteNew(path, Encode(image));
        Log.Info($"Saved temp copy to '{path}'.");
        AddHistory(path, image, info);
        return path;
    }

    /// <inheritdoc />
    public string CopyTempFileToClipboard(Image image, CaptureInfo info, string? replace = null)
    {
        var path = TryReplaceTemp(image, replace) ? replace! : SaveToTemp(image, info);
        var data = new DataObject();
        data.SetText(path, TextDataFormat.UnicodeText);
        data.SetFileDropList(new StringCollection { path });
        Clipboard.SetDataObject(data, true, 5, 100);
        return path;
    }

    /// <summary>Writes over an earlier temp file. False when it is gone, in use or of another format.</summary>
    private bool TryReplaceTemp(Image image, string? path)
    {
        if (path is null || !File.Exists(path)
            || !string.Equals(Path.GetExtension(path), FileExtension, StringComparison.OrdinalIgnoreCase)) return false;
        var bytes = Encode(image);
        try
        {
            File.WriteAllBytes(path, bytes);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Could not replace '{path}', writing a new temp file.", ex);
            return false;
        }
    }

    /// <inheritdoc />
    public void CopyImageToClipboard(Image image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            CopyCore(image);
            return;
        }

        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { CopyCore(image); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        thread.Join();
        if (error is not null) throw new InvalidOperationException("Could not copy the image to the clipboard.", error);
    }

    // -------------------------------------------------------------------------------------------
    // Pure helpers (unit-tested)
    // -------------------------------------------------------------------------------------------

    /// <summary>File extension (with dot) for a format.</summary>
    internal static string ExtensionFor(ImageFormatKind format) => format switch
    {
        ImageFormatKind.Jpeg => ".jpg",
        ImageFormatKind.Bmp => ".bmp",
        _ => ".png",
    };

    /// <summary>Format for a file extension, or null if it is not a supported image extension.</summary>
    internal static ImageFormatKind? FormatFromExtension(string? extension) =>
        extension?.TrimStart('.').ToLowerInvariant() switch
        {
            "png" => ImageFormatKind.Png,
            "jpg" or "jpeg" or "jpe" or "jfif" => ImageFormatKind.Jpeg,
            "bmp" or "dib" => ImageFormatKind.Bmp,
            _ => null,
        };

    /// <summary>1-based Save As filter index for a format.</summary>
    internal static int FilterIndexFor(ImageFormatKind format) => format switch
    {
        ImageFormatKind.Jpeg => 2,
        ImageFormatKind.Bmp => 3,
        _ => 1,
    };

    /// <summary>Format for a 1-based Save As filter index.</summary>
    internal static ImageFormatKind FormatFromFilterIndex(int index) => index switch
    {
        2 => ImageFormatKind.Jpeg,
        3 => ImageFormatKind.Bmp,
        _ => ImageFormatKind.Png,
    };

    /// <summary>
    /// Folder a Save As dialog should open in: the last Save As folder if it still exists, otherwise the
    /// default save folder if it exists, otherwise null (the dialog's own default).
    /// </summary>
    internal static string? SaveAsStartFolder(string? lastSaveAsFolder, string? saveFolder, Func<string, bool> exists)
    {
        if (!string.IsNullOrWhiteSpace(lastSaveAsFolder) && exists(lastSaveAsFolder)) return lastSaveAsFolder;
        if (!string.IsNullOrWhiteSpace(saveFolder) && exists(saveFolder)) return saveFolder;
        return null;
    }

    /// <summary>True if the pattern contains the {counter} token.</summary>
    internal static bool UsesCounter(string? pattern) =>
        pattern?.Contains("{counter}", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// Replaces the tokens {yyyy} {MM} {dd} {HH} {mm} {ss} {fff} {mode} {window} {process} {w} {h} {counter}.
    /// Date tokens are case-sensitive ({MM} month vs {mm} minute); unknown tokens are left as typed.
    /// </summary>
    internal static string ExpandPattern(string? pattern, CaptureInfo info, int counter)
    {
        if (string.IsNullOrEmpty(pattern)) return string.Empty;
        var t = info.Timestamp;
        var inv = CultureInfo.InvariantCulture;
        return TokenRegex().Replace(pattern, m =>
        {
            var token = m.Groups[1].Value;
            return token switch
            {
                "yyyy" => t.ToString("yyyy", inv),
                "MM" => t.ToString("MM", inv),
                "dd" => t.ToString("dd", inv),
                "HH" => t.ToString("HH", inv),
                "mm" => t.ToString("mm", inv),
                "ss" => t.ToString("ss", inv),
                "fff" => t.ToString("fff", inv),
                _ => token.ToLowerInvariant() switch
                {
                    "mode" => info.Mode.ToString(),
                    "window" => info.WindowTitle ?? string.Empty,
                    "process" => info.ProcessName ?? string.Empty,
                    "w" => info.Bounds.Width.ToString(inv),
                    "h" => info.Bounds.Height.ToString(inv),
                    "counter" => counter.ToString("D3", inv),
                    _ => m.Value,
                },
            };
        });
    }

    /// <summary>
    /// Replaces invalid file-name characters with '_', collapses whitespace, trims trailing dots/spaces,
    /// avoids reserved device names, limits the length to <see cref="MaxNameLength"/> and falls back to
    /// <see cref="FallbackName"/> when nothing usable remains.
    /// </summary>
    internal static string SanitizeFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return FallbackName;
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
            sb.Append(Array.IndexOf(invalid, c) >= 0 || char.IsControl(c) ? '_' : c);

        var result = WhitespaceRegex().Replace(sb.ToString(), " ").Trim();
        if (result.Length > MaxNameLength)
        {
            result = result[..MaxNameLength];
            if (char.IsHighSurrogate(result[^1])) result = result[..^1];
        }
        result = result.TrimEnd('.', ' ').TrimStart(' ');
        if (result.Trim('_', '.', ' ', '-').Length == 0) return FallbackName;

        var stem = result.Split('.')[0];
        if (ReservedNames.Contains(stem)) result = "_" + result;
        return result;
    }

    /// <summary>Returns <c>dir\name.ext</c>, or <c>dir\name (2).ext</c>, <c>(3)</c>… if it already exists.</summary>
    internal static string MakeUniquePath(string directory, string name, string extension, Func<string, bool> exists)
    {
        var candidate = Path.Combine(directory, name + extension);
        for (var i = 2; exists(candidate); i++)
        {
            if (i > 100_000) throw new IOException($"Could not find a free file name for '{name}' in '{directory}'.");
            candidate = Path.Combine(directory, $"{name} ({i}){extension}");
        }
        return candidate;
    }

    /// <summary>Encodes <paramref name="image"/> as PNG, JPEG (flattened onto white) or BMP.</summary>
    internal static byte[] Encode(Image image, ImageFormatKind format, int jpegQuality)
    {
        ArgumentNullException.ThrowIfNull(image);
        using var ms = new MemoryStream();
        switch (format)
        {
            case ImageFormatKind.Jpeg:
            {
                var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
                using var parameters = new EncoderParameters(1);
                parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality,
                    (long)Math.Clamp(jpegQuality, 1, 100));
                if (Image.IsAlphaPixelFormat(image.PixelFormat))
                {
                    using var flat = FlattenOntoWhite(image);
                    flat.Save(ms, codec, parameters);
                }
                else
                {
                    image.Save(ms, codec, parameters);
                }
                break;
            }
            case ImageFormatKind.Bmp:
                image.Save(ms, ImageFormat.Bmp);
                break;
            default:
                image.Save(ms, ImageFormat.Png);
                break;
        }
        return ms.ToArray();
    }

    /// <summary>Deletes files in <paramref name="directory"/> last written before <paramref name="nowUtc"/> − maxAge.</summary>
    internal static int CleanupOldFiles(string directory, TimeSpan maxAge, DateTime nowUtc)
    {
        var deleted = 0;
        try
        {
            if (!Directory.Exists(directory)) return 0;
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                try
                {
                    if (nowUtc - File.GetLastWriteTimeUtc(file) <= maxAge) continue;
                    File.Delete(file);
                    deleted++;
                }
                catch (Exception)
                {
                    // In use or locked: try again next run.
                }
            }
            if (deleted > 0) Log.Info($"Deleted {deleted} old temp file(s) from '{directory}'.");
        }
        catch (Exception ex)
        {
            Log.Warn($"Temp cleanup in '{directory}' failed.", ex);
        }
        return deleted;
    }

    // -------------------------------------------------------------------------------------------

    private static Bitmap FlattenOntoWhite(Image image)
    {
        var flat = new Bitmap(image.Width, image.Height, PixelFormat.Format24bppRgb);
        flat.SetResolution(image.HorizontalResolution, image.VerticalResolution);
        using var g = Graphics.FromImage(flat);
        g.Clear(Color.White);
        g.CompositingMode = CompositingMode.SourceOver;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(image, new Rectangle(0, 0, image.Width, image.Height));
        return flat;
    }

    private static void WriteNew(string path, byte[] bytes)
    {
        // CreateNew guards against a race with another writer choosing the same unique name.
        using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        fs.Write(bytes);
    }

    private void AddHistory(string path, Image image, CaptureInfo info)
    {
        _history.Add(new HistoryEntry
        {
            Timestamp = DateTime.Now,
            FilePath = path,
            Width = image.Width,
            Height = image.Height,
            Mode = info.Mode,
            WindowTitle = info.WindowTitle,
        });
    }

    private static void RevealInExplorer(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn("Could not open Explorer.", ex);
        }
    }

    private static void CopyCore(Image image)
    {
        using var png = new MemoryStream(Encode(image, ImageFormatKind.Png, 100));
        using var bitmap = new Bitmap(image);
        var data = new DataObject();
        data.SetData(DataFormats.Bitmap, true, bitmap);
        data.SetData("PNG", false, png);

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(data, copy: true);
                return;
            }
            catch (ExternalException ex) when (attempt < 5)
            {
                Log.Warn($"Clipboard busy (attempt {attempt}/5): {ex.Message}");
                Thread.Sleep(100);
            }
        }
    }

    [GeneratedRegex(@"\{([A-Za-z]+)\}")]
    private static partial Regex TokenRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
