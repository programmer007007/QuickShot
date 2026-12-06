using QuickShot.Core;
using QuickShot.Services;

namespace QuickShot.Tests;

public class MiscServiceTests
{
    [Fact]
    public void AutoStart_CommandFormat_AndMatching()
    {
        const string exe = @"C:\Program Files\QuickShot\QuickShot.exe";
        var cmd = RegistryAutoStartService.BuildCommand(exe);
        Assert.Equal("\"C:\\Program Files\\QuickShot\\QuickShot.exe\" --minimized", cmd);
        Assert.True(RegistryAutoStartService.PointsTo(cmd, exe));
        Assert.True(RegistryAutoStartService.PointsTo(cmd.ToUpperInvariant(), exe));
        Assert.True(RegistryAutoStartService.PointsTo(@"C:\Program Files\QuickShot\QuickShot.exe --minimized", exe));
        Assert.False(RegistryAutoStartService.PointsTo("\"C:\\Old\\QuickShot.exe\" --minimized", exe));
        Assert.False(RegistryAutoStartService.PointsTo(null, exe));
        Assert.False(RegistryAutoStartService.PointsTo("", exe));
    }

    [Fact]
    public void ShutterWav_IsValidPcm()
    {
        var wav = NotificationService.CreateShutterWav();
        Assert.Equal("RIFF"u8.ToArray(), wav[..4]);
        Assert.Equal("WAVE"u8.ToArray(), wav[8..12]);
        Assert.Equal(1, BitConverter.ToInt16(wav, 20));      // PCM
        Assert.Equal(1, BitConverter.ToInt16(wav, 22));      // mono
        Assert.Equal(44100, BitConverter.ToInt32(wav, 24));
        Assert.Equal(16, BitConverter.ToInt16(wav, 34));
        var dataLen = BitConverter.ToInt32(wav, 40);
        Assert.Equal(wav.Length - 44, dataLen);
        var ms = dataLen / 2 * 1000.0 / 44100;
        Assert.InRange(ms, 100, 140);
        // Not silent, and the tail has decayed.
        Assert.Contains(Enumerable.Range(0, 500).Select(i => Math.Abs((int)BitConverter.ToInt16(wav, 44 + i * 2))), v => v > 3000);
        Assert.True(Math.Abs((int)BitConverter.ToInt16(wav, wav.Length - 2)) < 200);
    }

    [Theory]
    [InlineData(NotificationKind.Info, ToolTipIcon.Info)]
    [InlineData(NotificationKind.Success, ToolTipIcon.Info)]
    [InlineData(NotificationKind.Warning, ToolTipIcon.Warning)]
    [InlineData(NotificationKind.Error, ToolTipIcon.Error)]
    public void NotificationIcons(NotificationKind kind, ToolTipIcon icon)
    {
        Assert.Equal(icon, NotificationService.MapIcon(kind));
    }

    [Fact]
    public void Show_BeforeAttach_DoesNotThrow()
    {
        using var dir = new TestDir();
        var n = new NotificationService(new JsonSettingsService(dir.File("settings.json")));
        n.Show("t", "m", NotificationKind.Warning, () => { });
    }
}

public class GlobalHotkeyServiceTests
{
    [Fact]
    public void Register_EmptyBinding_ReturnsFalse_AndObscureComboRoundTrips()
    {
        using var svc = new GlobalHotkeyService();
        Assert.False(svc.Register("empty", HotkeyBinding.None, () => { }));

        // An unlikely combination so the test does not collide with real shortcuts.
        var binding = HotkeyBinding.Parse("Ctrl+Alt+Shift+Win+F24")!;
        if (svc.Register("test", binding, () => { }))
        {
            Assert.True(svc.Register("test", binding, () => { })); // re-register same id replaces it
            svc.Unregister("test");
            Assert.True(svc.Register("test2", binding, () => { })); // free again after unregister
        }
        svc.UnregisterAll();
    }

    [Fact]
    public void Dispose_IsIdempotent_AndRegisterAfterDisposeThrows()
    {
        var svc = new GlobalHotkeyService();
        svc.Dispose();
        svc.Dispose();
        Assert.Throws<ObjectDisposedException>(() => svc.Register("x", HotkeyBinding.Parse("F24")!, () => { }));
    }
}
