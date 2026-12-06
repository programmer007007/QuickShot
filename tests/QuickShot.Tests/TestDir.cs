namespace QuickShot.Tests;

/// <summary>A unique scratch directory (on E: when available) deleted on dispose.</summary>
internal sealed class TestDir : IDisposable
{
    public TestDir()
    {
        var root = Directory.Exists(@"E:\tmp") ? @"E:\tmp\QuickShotTests" : System.IO.Path.Combine(System.IO.Path.GetTempPath(), "QuickShotTests");
        Path = System.IO.Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch { /* best effort */ }
    }
}
