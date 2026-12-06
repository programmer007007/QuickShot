using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using QuickShot.Core;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace QuickShot.Editor;

/// <summary>Text recognition with the built-in Windows OCR engine (Windows.Media.Ocr, user profile languages).</summary>
public sealed class OcrService : IOcrService
{
    private bool? _available;

    public OcrService() { }

    /// <inheritdoc />
    public bool IsAvailable
    {
        get
        {
            if (_available is { } a) return a;
            try { _available = OcrEngine.TryCreateFromUserProfileLanguages() is not null; }
            catch (Exception ex) { Log.Warn("Windows OCR is not available", ex); _available = false; }
            return _available.Value;
        }
    }

    /// <inheritdoc />
    public async Task<string> RecognizeAsync(Bitmap image, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        var engine = OcrEngine.TryCreateFromUserProfileLanguages()
                     ?? throw new InvalidOperationException("No Windows OCR language is installed for the user profile languages.");
        int maxDim = (int)OcrEngine.MaxImageDimension;

        // First pass at native size (downscaled only if above the engine limit).
        var first = await RecognizeScaledAsync(engine, image, FitScale(image.Size, 1f, maxDim), ct);
        string text1 = JoinLines(first);

        // Small text (< ~40 px line height) is recognised much better at 2×.
        double lineHeight = MedianWordHeight(first, out bool any);
        float upScale = FitScale(image.Size, 2f, maxDim);
        if ((!any || lineHeight < 40) && upScale > 1.2f)
        {
            ct.ThrowIfCancellationRequested();
            var second = await RecognizeScaledAsync(engine, image, upScale, ct);
            string text2 = JoinLines(second);
            if (CountLetters(text2) >= CountLetters(text1)) return text2;
        }
        return text1;
    }

    /// <summary>Largest scale ≤ <paramref name="desired"/> keeping both sides within the engine limit.</summary>
    private static float FitScale(Size size, float desired, int maxDim)
    {
        float limit = Math.Min((float)maxDim / Math.Max(1, size.Width), (float)maxDim / Math.Max(1, size.Height));
        return Math.Min(desired, limit);
    }

    private static async Task<OcrResult> RecognizeScaledAsync(OcrEngine engine, Bitmap image, float scale, CancellationToken ct)
    {
        Bitmap? scaled = null;
        try
        {
            var src = image;
            if (Math.Abs(scale - 1f) > 0.001f)
            {
                int w = Math.Max(1, (int)(image.Width * scale)), h = Math.Max(1, (int)(image.Height * scale));
                scaled = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                using var g = Graphics.FromImage(scaled);
                g.InterpolationMode = scale > 1f ? InterpolationMode.HighQualityBicubic : InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.White);
                g.DrawImage(image, new Rectangle(0, 0, w, h));
                src = scaled;
            }
            using var softwareBitmap = await ToSoftwareBitmapAsync(src, ct);
            return await engine.RecognizeAsync(softwareBitmap).AsTask(ct);
        }
        finally
        {
            scaled?.Dispose();
        }
    }

    /// <summary>Bitmap → PNG → InMemoryRandomAccessStream → BitmapDecoder → SoftwareBitmap (Bgra8, premultiplied).</summary>
    private static async Task<SoftwareBitmap> ToSoftwareBitmapAsync(Bitmap bmp, CancellationToken ct)
    {
        byte[] png;
        using (var ms = new MemoryStream())
        {
            bmp.Save(ms, ImageFormat.Png);
            png = ms.ToArray();
        }
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        using (var writer = new Windows.Storage.Streams.DataWriter(stream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(png);
            await writer.StoreAsync().AsTask(ct);
            await writer.FlushAsync().AsTask(ct);
            writer.DetachStream();
        }
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(ct);
        return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied).AsTask(ct);
    }

    private static string JoinLines(OcrResult result) =>
        string.Join(Environment.NewLine, result.Lines.Select(l => l.Text)).Trim();

    private static double MedianWordHeight(OcrResult result, out bool any)
    {
        var heights = result.Lines.SelectMany(l => l.Words).Select(w => w.BoundingRect.Height).OrderBy(h => h).ToList();
        any = heights.Count > 0;
        return any ? heights[heights.Count / 2] : 0;
    }

    private static int CountLetters(string s) => s.Count(char.IsLetterOrDigit);
}
