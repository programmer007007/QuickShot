using System.Drawing;
using System.Drawing.Imaging;
using QuickShot.Core;
using QuickShot.Services;

namespace QuickShot.Tests;

public class OutputServiceTests
{
    private static readonly CaptureInfo Info = new(
        CaptureMode.Window, new Rectangle(10, 20, 800, 600), new DateTime(2024, 3, 5, 7, 8, 9, 42),
        "My: Doc*?", "notepad");

    [Theory]
    [InlineData(@"D:\last", @"D:\save", true, true, @"D:\last")]
    [InlineData(@"D:\last", @"D:\save", false, true, @"D:\save")]
    [InlineData("", @"D:\save", false, true, @"D:\save")]
    [InlineData(null, @"D:\save", false, false, null)]
    public void SaveAsStartFolder_PrefersLastExistingFolder(
        string? last, string save, bool lastExists, bool saveExists, string? expected)
    {
        bool Exists(string p) => p == last ? lastExists : p == save && saveExists;
        Assert.Equal(expected, OutputService.SaveAsStartFolder(last, save, Exists));
    }

    [Fact]
    public void ExpandPattern_ReplacesAllTokens()
    {
        var s = OutputService.ExpandPattern(
            "{yyyy}-{MM}-{dd}_{HH}-{mm}-{ss}.{fff}_{mode}_{window}_{process}_{w}x{h}_{counter}", Info, 7);
        Assert.Equal("2024-03-05_07-08-09.042_Window_My: Doc*?_notepad_800x600_007", s);
    }

    [Fact]
    public void ExpandPattern_LeavesUnknownTokens_AndHandlesMissingWindow()
    {
        var info = Info with { WindowTitle = null, ProcessName = null };
        Assert.Equal("a{nope}b__", OutputService.ExpandPattern("a{nope}b_{window}_{process}", info, 1));
    }

    [Fact]
    public void ExpandPattern_CounterPadsToThree_ButNotTruncates()
    {
        Assert.Equal("1234", OutputService.ExpandPattern("{counter}", Info, 1234));
        Assert.Equal("001", OutputService.ExpandPattern("{counter}", Info, 1));
    }

    [Theory]
    [InlineData("My: Doc*?", "My_ Doc__")]
    [InlineData("a/b\\c|d<e>f\"g", "a_b_c_d_e_f_g")]
    [InlineData("  spaced   out  ", "spaced out")]
    [InlineData("trailing dots...", "trailing dots")]
    [InlineData("", "QuickShot")]
    [InlineData("   ", "QuickShot")]
    [InlineData("???", "QuickShot")]
    [InlineData("CON", "_CON")]
    [InlineData("nul.txt", "_nul.txt")]
    public void SanitizeFileName_Works(string input, string expected)
    {
        Assert.Equal(expected, OutputService.SanitizeFileName(input));
    }

    [Fact]
    public void SanitizeFileName_TrimsLongNames()
    {
        var result = OutputService.SanitizeFileName(new string('x', 400));
        Assert.Equal(OutputService.MaxNameLength, result.Length);
    }

    [Fact]
    public void MakeUniquePath_AppendsCounter()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\d\shot.png", @"C:\d\shot (2).png",
        };
        Assert.Equal(@"C:\d\other.png", OutputService.MakeUniquePath(@"C:\d", "other", ".png", existing.Contains));
        Assert.Equal(@"C:\d\shot (3).png", OutputService.MakeUniquePath(@"C:\d", "shot", ".png", existing.Contains));
    }

    [Theory]
    [InlineData(ImageFormatKind.Png, ".png", 1)]
    [InlineData(ImageFormatKind.Jpeg, ".jpg", 2)]
    [InlineData(ImageFormatKind.Bmp, ".bmp", 3)]
    public void FormatMappings_AreConsistent(ImageFormatKind kind, string ext, int filterIndex)
    {
        Assert.Equal(ext, OutputService.ExtensionFor(kind));
        Assert.Equal(kind, OutputService.FormatFromExtension(ext));
        Assert.Equal(filterIndex, OutputService.FilterIndexFor(kind));
        Assert.Equal(kind, OutputService.FormatFromFilterIndex(filterIndex));
    }

    [Fact]
    public void FormatFromExtension_HandlesJpegAliasesAndUnknown()
    {
        Assert.Equal(ImageFormatKind.Jpeg, OutputService.FormatFromExtension(".JPEG"));
        Assert.Null(OutputService.FormatFromExtension(".gif"));
        Assert.Null(OutputService.FormatFromExtension(""));
    }

    [Fact]
    public void Encode_Png_HasPngSignature()
    {
        using var bmp = MakeImage(PixelFormat.Format32bppArgb, Color.FromArgb(128, 255, 0, 0));
        var bytes = OutputService.Encode(bmp, ImageFormatKind.Png, 90);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, bytes[..8]);
    }

    [Theory]
    [InlineData(PixelFormat.Format32bppArgb)]
    [InlineData(PixelFormat.Format24bppRgb)]
    public void Encode_Jpeg_HasJpegMarkers_AndFlattensAlphaOntoWhite(PixelFormat pf)
    {
        using var bmp = MakeImage(pf, Color.FromArgb(0, 0, 0, 0)); // fully transparent (or black for 24bpp)
        var bytes = OutputService.Encode(bmp, ImageFormatKind.Jpeg, 95);
        Assert.Equal(new byte[] { 0xFF, 0xD8, 0xFF }, bytes[..3]);
        Assert.Equal(new byte[] { 0xFF, 0xD9 }, bytes[^2..]);

        using var decoded = new Bitmap(new MemoryStream(bytes));
        var px = decoded.GetPixel(4, 4);
        if (pf == PixelFormat.Format32bppArgb) Assert.True(px.R > 240 && px.G > 240 && px.B > 240, $"Expected white, got {px}");
        else Assert.True(px.R < 15 && px.G < 15 && px.B < 15, $"Expected black, got {px}");
    }

    [Fact]
    public void Encode_Jpeg_QualityAffectsSize()
    {
        using var bmp = new Bitmap(64, 64);
        var rng = new Random(1);
        for (var y = 0; y < 64; y++)
        for (var x = 0; x < 64; x++)
            bmp.SetPixel(x, y, Color.FromArgb(rng.Next(256), rng.Next(256), rng.Next(256)));
        Assert.True(OutputService.Encode(bmp, ImageFormatKind.Jpeg, 10).Length
                    < OutputService.Encode(bmp, ImageFormatKind.Jpeg, 100).Length);
    }

    [Fact]
    public void Encode_Bmp_HasBmSignature()
    {
        using var bmp = MakeImage(PixelFormat.Format24bppRgb, Color.Blue);
        var bytes = OutputService.Encode(bmp, ImageFormatKind.Bmp, 90);
        Assert.Equal((byte)'B', bytes[0]);
        Assert.Equal((byte)'M', bytes[1]);
    }

    [Fact]
    public void BuildFileName_UsesAndIncrementsCounter()
    {
        using var dir = new TestDir();
        var settings = new JsonSettingsService(dir.File("settings.json"));
        settings.Current.FileNamePattern = "shot_{counter}_{window}";
        settings.Current.Counter = 5;
        var history = new HistoryService(dir.File("history.json"), settings);
        var output = new OutputService(settings, history);

        Assert.Equal("shot_005_My_ Doc__", output.BuildFileName(Info));
        Assert.Equal("shot_006_My_ Doc__", output.BuildFileName(Info));
        Assert.Equal(7, new JsonSettingsService(dir.File("settings.json")).Current.Counter); // persisted
    }

    [Fact]
    public void BuildFileName_WithoutCounter_DoesNotSave()
    {
        using var dir = new TestDir();
        var settings = new JsonSettingsService(dir.File("settings.json"));
        var output = new OutputService(settings, new HistoryService(dir.File("history.json"), settings));
        Assert.Equal("QuickShot_2024-03-05_07-08-09", output.BuildFileName(Info));
        Assert.False(File.Exists(dir.File("settings.json")));
        Assert.Equal(1, settings.Current.Counter);
    }

    [Fact]
    public void SaveToDefaultFolder_WritesUniqueFiles_AndAddsHistory()
    {
        using var dir = new TestDir();
        var settings = new JsonSettingsService(dir.File("settings.json"));
        settings.Current.SaveFolder = dir.File("out");
        settings.Current.FileNamePattern = "fixed";
        settings.Current.ImageFormat = ImageFormatKind.Jpeg;
        settings.Current.OpenFolderAfterSave = false;
        var history = new HistoryService(dir.File("history.json"), settings);
        var output = new OutputService(settings, history);
        using var bmp = MakeImage(PixelFormat.Format32bppArgb, Color.Green);

        var first = output.SaveToDefaultFolder(bmp, Info);
        var second = output.SaveToDefaultFolder(bmp, Info);

        Assert.Equal(Path.Combine(dir.File("out"), "fixed.jpg"), first);
        Assert.Equal(Path.Combine(dir.File("out"), "fixed (2).jpg"), second);
        Assert.Equal(0xFF, File.ReadAllBytes(first)[0]);
        Assert.Equal(2, history.Entries.Count);
        Assert.Equal(second, history.Entries[0].FilePath);
        Assert.Equal(8, history.Entries[0].Width);
    }

    [Fact]
    public void CleanupOldFiles_DeletesOnlyOldFiles()
    {
        using var dir = new TestDir();
        var oldFile = dir.File("old.png");
        var newFile = dir.File("new.png");
        File.WriteAllText(oldFile, "x");
        File.WriteAllText(newFile, "x");
        File.SetLastWriteTimeUtc(oldFile, DateTime.UtcNow.AddDays(-8));

        Assert.Equal(1, OutputService.CleanupOldFiles(dir.Path, TimeSpan.FromDays(7), DateTime.UtcNow));
        Assert.False(File.Exists(oldFile));
        Assert.True(File.Exists(newFile));
    }

    private static Bitmap MakeImage(PixelFormat pf, Color color)
    {
        var bmp = new Bitmap(8, 8, pf);
        using (var g = Graphics.FromImage(bmp))
        {
            g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
            using var brush = new SolidBrush(color);
            g.FillRectangle(brush, 0, 0, 8, 8);
        }
        return bmp;
    }
}
