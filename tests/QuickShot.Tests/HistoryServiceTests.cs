using QuickShot.Core;
using QuickShot.Services;

namespace QuickShot.Tests;

public class HistoryServiceTests
{
    private static (JsonSettingsService settings, HistoryService history) Create(TestDir dir, int limit = 10)
    {
        var settings = new JsonSettingsService(dir.File("settings.json"));
        settings.Current.HistoryLimit = limit;
        return (settings, new HistoryService(dir.File("history.json"), settings));
    }

    private static HistoryEntry Entry(int i) => new()
    {
        Timestamp = new DateTime(2024, 1, 1).AddMinutes(i),
        FilePath = $@"C:\shots\{i}.png",
        Width = i,
        Height = i,
    };

    [Fact]
    public void Add_IsNewestFirst_AndRaisesChanged()
    {
        using var dir = new TestDir();
        var (_, history) = Create(dir);
        var changed = 0;
        history.Changed += (_, _) => changed++;

        history.Add(Entry(1));
        history.Add(Entry(2));
        history.Add(Entry(3));

        Assert.Equal([3, 2, 1], history.Entries.Select(e => e.Width));
        Assert.Equal(3, changed);
    }

    [Fact]
    public void Add_TrimsToLimit()
    {
        using var dir = new TestDir();
        var (_, history) = Create(dir, limit: 10);
        for (var i = 1; i <= 15; i++) history.Add(Entry(i));

        Assert.Equal(10, history.Entries.Count);
        Assert.Equal(15, history.Entries[0].Width);
        Assert.Equal(6, history.Entries[^1].Width);
    }

    [Fact]
    public void Persists_AndReloads_InOrder()
    {
        using var dir = new TestDir();
        var (settings, history) = Create(dir);
        history.Add(Entry(1));
        history.Add(new HistoryEntry { Timestamp = DateTime.Now, Url = "https://example.com/x.png", Mode = CaptureMode.Region });

        var reloaded = new HistoryService(dir.File("history.json"), settings);
        Assert.Equal(2, reloaded.Entries.Count);
        Assert.Equal("https://example.com/x.png", reloaded.Entries[0].Url);
        Assert.Equal(@"C:\shots\1.png", reloaded.Entries[1].FilePath);
    }

    [Fact]
    public void Reload_AppliesLowerLimit()
    {
        using var dir = new TestDir();
        var (settings, history) = Create(dir, limit: 50);
        for (var i = 1; i <= 30; i++) history.Add(Entry(i));
        settings.Current.HistoryLimit = 10;

        var reloaded = new HistoryService(dir.File("history.json"), settings);
        Assert.Equal(10, reloaded.Entries.Count);
        Assert.Equal(30, reloaded.Entries[0].Width);
    }

    [Fact]
    public void Remove_And_Clear()
    {
        using var dir = new TestDir();
        var (settings, history) = Create(dir);
        var a = Entry(1);
        var b = Entry(2);
        history.Add(a);
        history.Add(b);

        history.Remove(a);
        Assert.Same(b, Assert.Single(history.Entries));
        history.Remove(a); // no-op

        history.Clear();
        Assert.Empty(history.Entries);
        Assert.Empty(new HistoryService(dir.File("history.json"), settings).Entries);
    }

    [Fact]
    public void Entries_IsASnapshot()
    {
        using var dir = new TestDir();
        var (_, history) = Create(dir);
        history.Add(Entry(1));
        var snapshot = history.Entries;
        history.Add(Entry(2));
        Assert.Single(snapshot);
    }

    [Fact]
    public void CorruptFile_StartsEmpty()
    {
        using var dir = new TestDir();
        File.WriteAllText(dir.File("history.json"), "[{ broken");
        var (_, history) = Create(dir);
        Assert.Empty(history.Entries);
        history.Add(Entry(1)); // and keeps working
        Assert.Single(history.Entries);
    }

    [Fact]
    public async Task ConcurrentAdds_AreThreadSafe()
    {
        using var dir = new TestDir();
        var (_, history) = Create(dir, limit: 5000);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(t => Task.Run(() =>
        {
            for (var i = 0; i < 25; i++) history.Add(Entry(t * 100 + i));
        })));
        Assert.Equal(200, history.Entries.Count);
    }
}
