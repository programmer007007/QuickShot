using System.Drawing;
using System.Windows.Forms;
using QuickShot.Core;
using QuickShot.Editor;
using QuickShot.Services;
using QuickShot.UI;

namespace QuickShot.Tests;

/// <summary>Kept screenshots, the preview strip and the one-window rule. Windows run on their own STA thread.</summary>
public class RecentCapturesTests
{
    private static readonly DateTime Start = DateTime.Now.AddMinutes(-10);

    private static Bitmap Shot(Color color, int w = 320, int h = 200)
    {
        var bmp = new Bitmap(w, h);
        using var g = Graphics.FromImage(bmp);
        g.Clear(color);
        return bmp;
    }

    private static CaptureInfo Info(int n) => new(CaptureMode.Region, new Rectangle(200, 200, 320, 200), Start.AddSeconds(n), $"Window {n}");

    private static void WaitFor(Func<bool> done)
    {
        for (int i = 0; i < 500 && !done(); i++) { Application.DoEvents(); Thread.Sleep(10); }
        Assert.True(done(), "timed out");
    }

    private static void Sta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { error = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }

    private static void WithServices(Action<AppServices, string> action) => Sta(() =>
    {
        using var dir = new TestDir();
        using var services = new AppServices(dir.File("data"), dir.File("captures"));
        services.Settings.Current.ShowNotifications = false;
        action(services, dir.Path);
        foreach (var form in Application.OpenForms.Cast<Form>().ToList()) form.Dispose();
    });

    private static RecentCapture Capture(AppServices s, int n, Color color, int w = 320, int h = 200)
    {
        var img = Shot(color, w, h);
        var kept = s.Recent.Add(img, Info(n));
        s.Editor.OpenCapture(img, Info(n), kept, "Image copied to the clipboard");
        return kept;
    }

    private static EditorForm[] Editors() => Application.OpenForms.OfType<EditorForm>().ToArray();

    private static void Annotate(EditorForm f) => f.CurrentDocument.History.Execute(
        new CropCommand(f.CurrentDocument, new Rectangle(0, 0, 100, 80)));

    [Fact]
    public void Add_WritesALosslessFile_AndListsNewestFirst_AlsoAfterARestart() => WithServices((s, dir) =>
    {
        using var a = Shot(Color.FromArgb(12, 34, 56));
        using var b = Shot(Color.Blue);
        var first = s.Recent.Add(a, Info(1));
        var second = s.Recent.Add(b, Info(2));
        Assert.Equal(new[] { second, first }, s.Recent.Items);
        WaitFor(() => first.IsStored && second.IsStored);
        using (var read = Ui.LoadBitmapNoLock(first.Path)) Assert.Equal(Color.FromArgb(12, 34, 56).ToArgb(), read.GetPixel(5, 5).ToArgb());

        var again = new RecentCapturesService(System.IO.Path.Combine(dir, "captures"));
        Assert.Equal(new[] { second.Path, first.Path }, again.Items.Select(i => i.Path));
        WaitFor(() => again.Items.All(i => i.Thumbnail is not null));
        Assert.Equal(new Size(320, 200), again.Items[0].Size);
    });

    [Fact]
    public void OldFiles_AreDeleted_AtTheNextStart()
    {
        using var dir = new TestDir();
        var old = dir.File("2020-01-01_10-00-00-000.png");
        File.WriteAllText(old, "x");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-8));
        var fresh = dir.File("fresh.png");
        File.WriteAllText(fresh, "x");
        _ = new RecentCapturesService(dir.Path);
        for (int i = 0; i < 300 && File.Exists(old); i++) Thread.Sleep(10);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(fresh));
    }

    [Fact]
    public void NewCapture_GoesToTheOpenWindow_AndEditsSurviveSwitching() => WithServices((s, _) =>
    {
        var first = Capture(s, 1, Color.Red);
        var form = Assert.Single(Editors());
        Annotate(form);
        var second = Capture(s, 2, Color.Green, 500, 300);
        var third = Capture(s, 3, Color.Blue);
        Assert.Same(form, Assert.Single(Editors()));
        Assert.Same(third, form.CurrentKept);
        WaitFor(() => second.IsStored && third.IsStored);

        form.OpenKept(first);
        Assert.Equal(new Size(100, 80), form.CurrentDocument.Size); // the crop is still there
        Assert.True(form.CurrentDocument.History.CanUndo);
        form.OpenKept(second);                                      // read back from disk
        Assert.Equal(new Size(500, 300), form.CurrentDocument.Size);
        Assert.Equal(Color.Green.ToArgb(), form.CurrentDocument.Base.GetPixel(3, 3).ToArgb());
    });

    [Fact]
    public void SwitchedOff_EveryCaptureGetsItsOwnWindow() => WithServices((s, _) =>
    {
        s.Settings.Current.SingleEditorWindow = false;
        Capture(s, 1, Color.Red);
        Capture(s, 2, Color.Green);
        Assert.Equal(2, Editors().Length);
    });

    [Fact]
    public void WithoutPreviews_UnsavedAnnotationsAreNeverReplaced() => WithServices((s, _) =>
    {
        s.Settings.Current.ShowRecentStrip = false;
        Capture(s, 1, Color.Red);
        Capture(s, 2, Color.Green);
        Annotate(Assert.Single(Editors())); // reused while untouched
        Capture(s, 3, Color.Blue);
        Assert.Equal(2, Editors().Length);
    });

    [Fact]
    public void AnOpenedImageFile_IsNotReplacedByACapture() => WithServices((s, _) =>
    {
        s.Editor.Open(Shot(Color.Gray), Info(1));
        Capture(s, 2, Color.Green);
        Assert.Equal(2, Editors().Length);
    });

    [Fact]
    public void AMissingFile_IsTakenOffTheList_AndTheOpenScreenshotStays() => WithServices((s, _) =>
    {
        var first = Capture(s, 1, Color.Red);
        WaitFor(() => first.IsStored);
        var second = Capture(s, 2, Color.Green);
        WaitFor(() => second.IsStored);
        File.Delete(first.Path);
        var form = Assert.Single(Editors());
        form.OpenKept(first);
        Assert.Same(second, form.CurrentKept);
        Assert.Equal(new[] { second }, s.Recent.Items);
    });

    [Fact]
    public void DeletingTheOpenOne_ShowsItsNeighbour_AndTheLastOneClosesTheWindow() => WithServices((s, _) =>
    {
        var a = Capture(s, 1, Color.Red);
        var b = Capture(s, 2, Color.Green);
        var c = Capture(s, 3, Color.Blue);
        WaitFor(() => a.IsStored && b.IsStored && c.IsStored);
        var form = Assert.Single(Editors());
        form.OpenKept(b);
        Annotate(form);
        form.DeleteKept(b);
        Assert.Same(a, form.CurrentKept);
        Assert.False(File.Exists(b.Path));
        Assert.Equal(new[] { c, a }, s.Recent.Items);
        form.DeleteKept(c); // not the open one: nothing else changes
        Assert.Same(a, form.CurrentKept);
        form.DeleteKept(a);
        WaitFor(() => Editors().Length == 0);
        Assert.False(File.Exists(a.Path) || File.Exists(c.Path));
    });

    [Fact]
    public void DeletedWhileStillBeingWritten_LeavesNoFile() => WithServices((s, dir) =>
    {
        using var img = Shot(Color.Red, 3000, 2000);
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        var item = s.Recent.Add(img, Info(1));
        s.Recent.Delete(item);
        var folder = System.IO.Path.Combine(dir, "captures");
        Thread.Sleep(1500);
        WaitFor(() => Directory.GetFiles(folder).Length == 0);
    });

    [Fact]
    public void AFileInUse_IsNotTakenOffTheList() => WithServices((s, _) =>
    {
        var a = Capture(s, 1, Color.Red);
        WaitFor(() => a.IsStored);
        using (new FileStream(a.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.ThrowsAny<IOException>(() => s.Recent.Delete(a));
            Assert.Equal(1, s.Recent.DeleteAll());
        }
        Assert.Equal(new[] { a }, s.Recent.Items);
    });

    [Fact]
    public void ClearAll_DeletesEveryKeptFile_ButNotSavedCopies() => WithServices((s, dir) =>
    {
        var a = Capture(s, 1, Color.Red);
        var b = Capture(s, 2, Color.Green);
        WaitFor(() => a.IsStored && b.IsStored);
        var folder = System.IO.Path.Combine(dir, "captures");
        File.Copy(a.Path, System.IO.Path.Combine(folder, "not-in-the-list.png")); // as with number 51
        var copy = System.IO.Path.Combine(dir, "saved.png");
        File.Copy(a.Path, copy);
        Assert.Equal(3, s.Recent.CountAll());
        Editors()[0].ClearAll();
        WaitFor(() => Editors().Length == 0);
        Assert.Empty(Directory.GetFiles(folder));
        Assert.Empty(s.Recent.Items);
        Assert.True(File.Exists(copy));
    });

    [Fact]
    public void SaveAll_WritesEveryScreenshot_WithItsAnnotations() => WithServices((s, dir) =>
    {
        s.Settings.Current.ImageFormat = ImageFormatKind.Png;
        var a = Capture(s, 1, Color.Red);
        Annotate(Editors()[0]); // cropped to 100 x 80
        var b = Capture(s, 2, Color.Green, 500, 300);
        var c = Capture(s, 3, Color.Blue);
        WaitFor(() => a.IsStored && b.IsStored && c.IsStored);
        var folder = System.IO.Path.Combine(dir, "all");
        var form = Editors()[0];
        var task = form.SaveAllAsync(folder);
        WaitFor(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
        var sizes = Directory.GetFiles(folder).OrderBy(f => f).Select(f => { using var i = Ui.LoadBitmapNoLock(f); return i.Size; });
        Assert.Equal(new[] { new Size(100, 80), new Size(500, 300), new Size(320, 200) }, sizes);
        Assert.Equal(3, s.Recent.Items.Count); // still listed; Clear all is a step of its own
        form.Close();                          // nothing unsaved any more, so it does not ask
        Assert.Empty(Editors());
    });

    /// <summary>Writes pictures of the windows to QS_SHOTS, for a look by eye.</summary>
    [Fact]
    public void Pictures()
    {
        var target = Environment.GetEnvironmentVariable("QS_SHOTS");
        if (string.IsNullOrEmpty(target)) return;
        Directory.CreateDirectory(target);
        WithServices((s, _) =>
        {
            var colors = new[] { Color.SteelBlue, Color.White, Color.DarkSlateGray, Color.Khaki, Color.IndianRed, Color.SeaGreen, Color.Plum, Color.White, Color.Orange, Color.LightGray };
            for (int i = 0; i < colors.Length; i++)
            {
                Capture(s, i, colors[i], i % 3 == 0 ? 1130 : 500, i % 2 == 0 ? 637 : 900);
                if (i == 7) Annotate(Editors()[0]);
            }
            var form = Editors()[0];
            Snap(form, System.IO.Path.Combine(target, "editor.png"));
            form.Dispose();
            using var settings = new SettingsForm(s);
            settings.Show();
            Snap(settings, System.IO.Path.Combine(target, "settings.png"));
        });
    }

    private static void Snap(Form form, string path)
    {
        for (int i = 0; i < 30; i++) { Application.DoEvents(); Thread.Sleep(10); }
        using var bmp = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.Size));
        bmp.Save(path);
    }
}
