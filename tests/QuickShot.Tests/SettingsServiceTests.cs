using System.Drawing;
using QuickShot.Core;
using QuickShot.Services;

namespace QuickShot.Tests;

public class SettingsServiceTests
{
    [Fact]
    public void MissingFile_GivesDefaults_WithoutCreatingFile()
    {
        using var dir = new TestDir();
        var svc = new JsonSettingsService(dir.File("settings.json"));
        Assert.Equal(new AppSettings().FileNamePattern, svc.Current.FileNamePattern);
        Assert.Equal(90, svc.Current.JpegQuality);
        Assert.Null(svc.Current.LastRegion);
        Assert.False(File.Exists(dir.File("settings.json")));
    }

    [Fact]
    public void CaptureOptions_AreOnForAnOlderSettingsFile_AndStayOffWhenSwitchedOff()
    {
        using var dir = new TestDir();
        var path = dir.File("settings.json");
        File.WriteAllText(path, "{ \"CopyToClipboardAfterCapture\": false, \"JpegQuality\": 80 }");
        var svc = new JsonSettingsService(path);
        Assert.Equal(80, svc.Current.JpegQuality);
        Assert.Equal(CaptureClipboard.Image, svc.Current.ClipboardAfterCapture);
        Assert.True(svc.Current.KeepRecentCaptures && svc.Current.ShowRecentStrip && svc.Current.SingleEditorWindow);

        svc.Current.ClipboardAfterCapture = CaptureClipboard.Off;
        svc.Current.KeepRecentCaptures = svc.Current.ShowRecentStrip = svc.Current.SingleEditorWindow = false;
        svc.Save();
        var again = new JsonSettingsService(path).Current;
        Assert.Equal(CaptureClipboard.Off, again.ClipboardAfterCapture);
        Assert.False(again.KeepRecentCaptures || again.ShowRecentStrip || again.SingleEditorWindow);
    }

    [Fact]
    public void SaveAndLoad_RoundTrips_AndRaisesChanged()
    {
        using var dir = new TestDir();
        var path = dir.File("sub\\settings.json");
        var svc = new JsonSettingsService(path);
        var changed = 0;
        svc.Changed += (_, _) => changed++;

        svc.Current.ImageFormat = ImageFormatKind.Jpeg;
        svc.Current.UploadProvider = UploadProviderKind.ZeroXZero;
        svc.Current.AfterCapture = AfterCaptureBehavior.UploadAndCopyLink;
        svc.Current.JpegQuality = 77;
        svc.Current.LitterboxExpiry = "72h";
        svc.Current.HotkeyRegion = "Ctrl+Alt+R";
        svc.Current.LastRegion = new Rectangle(-1920, 5, 640, 480);
        svc.Current.EditorColorArgb = unchecked((int)0xFF112233);
        svc.Save();

        Assert.Equal(1, changed);
        Assert.False(File.Exists(path + ".tmp"));
        var json = File.ReadAllText(path);
        Assert.Contains("\"Jpeg\"", json);              // enums as strings
        Assert.Contains("\"ZeroXZero\"", json);
        Assert.Contains("\"x\": -1920", json);           // rectangle as {x,y,w,h}
        Assert.Contains("\"w\": 640", json);
        Assert.Contains(Environment.NewLine + "  ", json); // indented

        var loaded = new JsonSettingsService(path).Current;
        Assert.Equal(ImageFormatKind.Jpeg, loaded.ImageFormat);
        Assert.Equal(UploadProviderKind.ZeroXZero, loaded.UploadProvider);
        Assert.Equal(AfterCaptureBehavior.UploadAndCopyLink, loaded.AfterCapture);
        Assert.Equal(77, loaded.JpegQuality);
        Assert.Equal("72h", loaded.LitterboxExpiry);
        Assert.Equal("Ctrl+Alt+R", loaded.HotkeyRegion);
        Assert.Equal(new Rectangle(-1920, 5, 640, 480), loaded.LastRegion);
        Assert.Equal(unchecked((int)0xFF112233), loaded.EditorColorArgb);

        // Second save goes through File.Replace on an existing file.
        svc.Current.JpegQuality = 50;
        svc.Save();
        Assert.Equal(50, new JsonSettingsService(path).Current.JpegQuality);
        Assert.Equal(2, changed);
    }

    [Fact]
    public void CorruptFile_IsRenamedAside_AndDefaultsUsed()
    {
        using var dir = new TestDir();
        var path = dir.File("settings.json");
        File.WriteAllText(path, "{ this is not json");

        var svc = new JsonSettingsService(path);

        Assert.Equal(new AppSettings().HotkeyRegion, svc.Current.HotkeyRegion);
        Assert.False(File.Exists(path));
        var backups = Directory.GetFiles(dir.Path, "settings.corrupt-*.json");
        Assert.Single(backups);
        Assert.Equal("{ this is not json", File.ReadAllText(backups[0]));
    }

    [Fact]
    public void UnknownAndMissingProperties_AreTolerated()
    {
        using var dir = new TestDir();
        var path = dir.File("settings.json");
        File.WriteAllText(path, """
            {
              // comment
              "SomethingFromTheFuture": { "a": [1, 2] },
              "jpegQuality": 42,
              "LastRegion": null,
            }
            """);
        var s = new JsonSettingsService(path).Current;
        Assert.Equal(42, s.JpegQuality);
        Assert.Equal(new AppSettings().SaveFolder, s.SaveFolder);
        Assert.Null(s.LastRegion);
    }

    [Fact]
    public void OutOfRangeValues_AreClamped()
    {
        using var dir = new TestDir();
        var path = dir.File("settings.json");
        File.WriteAllText(path, """
            {
              "JpegQuality": 500,
              "CaptureDelaySeconds": -3,
              "EditorStrokeWidth": 99,
              "HistoryLimit": 2,
              "LitterboxExpiry": "1w",
              "SaveFolder": "   ",
              "HotkeyRegion": null
            }
            """);
        var s = new JsonSettingsService(path).Current;
        Assert.Equal(100, s.JpegQuality);
        Assert.Equal(0, s.CaptureDelaySeconds);
        Assert.Equal(20, s.EditorStrokeWidth);
        Assert.Equal(10, s.HistoryLimit);
        Assert.Equal("24h", s.LitterboxExpiry);
        Assert.Equal(new AppSettings().SaveFolder, s.SaveFolder);
        Assert.Equal(string.Empty, s.HotkeyRegion);
    }

    [Fact]
    public void Normalize_ClampsUpperAndLowerBounds()
    {
        var s = new AppSettings { JpegQuality = 0, CaptureDelaySeconds = 61, EditorStrokeWidth = 0, HistoryLimit = 9999, LitterboxExpiry = "12H" };
        JsonSettingsService.Normalize(s);
        Assert.Equal(1, s.JpegQuality);
        Assert.Equal(60, s.CaptureDelaySeconds);
        Assert.Equal(1, s.EditorStrokeWidth);
        Assert.Equal(5000, s.HistoryLimit);
        Assert.Equal("12h", s.LitterboxExpiry);
    }

    [Fact]
    public void Save_ClampsBeforeWriting()
    {
        using var dir = new TestDir();
        var svc = new JsonSettingsService(dir.File("settings.json"));
        svc.Current.JpegQuality = 1000;
        svc.Save();
        Assert.Equal(100, svc.Current.JpegQuality);
        Assert.Equal(100, new JsonSettingsService(dir.File("settings.json")).Current.JpegQuality);
    }
}
