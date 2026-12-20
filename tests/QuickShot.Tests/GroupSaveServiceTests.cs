using System.Drawing;
using QuickShot.Core;
using QuickShot.Services;

namespace QuickShot.Tests;

public class GroupSaveServiceTests
{
    private static readonly CaptureInfo Info = new(
        CaptureMode.Region, new Rectangle(0, 0, 4, 4), new DateTime(2026, 12, 21, 10, 0, 0), null, null);

    private static (GroupSaveService Group, JsonSettingsService Settings, HistoryService History) Make(TestDir dir)
    {
        var settings = new JsonSettingsService(dir.File("settings.json"));
        settings.Current.SaveFolder = dir.File("default");
        settings.Current.FileNamePattern = "shot";
        settings.Current.OpenFolderAfterSave = false;
        var history = new HistoryService(dir.File("history.json"), settings);
        var output = new OutputService(settings, history);
        return (new GroupSaveService(output, settings), settings, history);
    }

    [Fact]
    public void Inactive_ByDefault_AndSaveThrows()
    {
        using var dir = new TestDir();
        var (group, _, _) = Make(dir);
        using var bmp = new Bitmap(4, 4);
        Assert.False(group.IsActive);
        Assert.Null(group.Folder);
        Assert.Throws<InvalidOperationException>(() => group.Save(bmp, Info));
    }

    [Fact]
    public void Save_WritesEveryShotIntoTheGroupFolder_AndCounts()
    {
        using var dir = new TestDir();
        var (group, settings, history) = Make(dir);
        var folder = dir.File("project shots");
        int changes = 0;
        group.Changed += (_, _) => changes++;
        using var bmp = new Bitmap(4, 4);

        group.Start(folder);
        var a = group.Save(bmp, Info);
        var b = group.Save(bmp, Info);

        Assert.True(group.IsActive);
        Assert.Equal(Path.Combine(folder, "shot.png"), a);
        Assert.Equal(Path.Combine(folder, "shot (2).png"), b);
        Assert.True(File.Exists(a) && File.Exists(b));
        Assert.False(Directory.Exists(dir.File("default")));
        Assert.Equal(2, group.SavedCount);
        Assert.Equal(2, history.Entries.Count);
        Assert.Equal(3, changes);
        Assert.Equal(Path.GetFullPath(folder), settings.Current.LastGroupFolder);
        Assert.Equal(Path.GetFullPath(folder), new JsonSettingsService(dir.File("settings.json")).Current.LastGroupFolder);
    }

    [Fact]
    public void Stop_EndsTheGroup_AndResetsTheCount()
    {
        using var dir = new TestDir();
        var (group, _, _) = Make(dir);
        using var bmp = new Bitmap(4, 4);
        group.Start(dir.File("g"));
        group.Save(bmp, Info);

        group.Stop();

        Assert.False(group.IsActive);
        Assert.Equal(0, group.SavedCount);
        Assert.Throws<InvalidOperationException>(() => group.Save(bmp, Info));
    }

    [Fact]
    public void Start_CreatesAMissingFolder()
    {
        using var dir = new TestDir();
        var (group, _, _) = Make(dir);
        var folder = dir.File(Path.Combine("new", "nested"));
        group.Start(folder);
        Assert.True(Directory.Exists(folder));
    }

    [Theory]
    [InlineData(@"D:\Work\Shots", "Shots")]
    [InlineData(@"D:\Work\Shots\", "Shots")]
    [InlineData(@"D:\", @"D:\")]
    public void DisplayName_UsesTheLastFolderName(string folder, string expected) =>
        Assert.Equal(expected, GroupSaveService.DisplayName(folder));
}
