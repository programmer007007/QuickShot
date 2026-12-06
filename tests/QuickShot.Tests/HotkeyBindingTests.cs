using QuickShot.Core;

namespace QuickShot.Tests;

public class HotkeyBindingTests
{
    [Theory]
    [InlineData("Ctrl+PrintScreen")]
    [InlineData("Alt+Shift+PrintScreen")]
    [InlineData("Ctrl+Alt+Shift+S")]
    [InlineData("Ctrl+Alt+Shift+Win+F12")]
    [InlineData("Win+5")]
    [InlineData("Shift+A")]
    [InlineData("F1")]
    public void Parse_ToString_RoundTrips(string text)
    {
        var parsed = HotkeyBinding.Parse(text);
        Assert.NotNull(parsed);
        Assert.Equal(text, parsed!.ToString());
        Assert.Equal(parsed, HotkeyBinding.Parse(parsed.ToString()));
    }

    [Theory]
    [InlineData("control + shift + prtsc", "Ctrl+Shift+PrintScreen")]
    [InlineData("ALT+snapshot", "Alt+PrintScreen")]
    [InlineData("shift+ctrl+a", "Ctrl+Shift+A")]
    [InlineData("windows+print", "Win+PrintScreen")]
    public void Parse_NormalizesAliasesAndOrder(string text, string expected)
    {
        Assert.Equal(expected, HotkeyBinding.Parse(text)!.ToString());
    }

    [Fact]
    public void Parse_Digit_MapsToTopRowKey()
    {
        var b = HotkeyBinding.Parse("Ctrl+7")!;
        Assert.Equal(Keys.D7, b.Key);
        Assert.True(b.Ctrl);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Parse_Empty_ReturnsNone(string? text)
    {
        var b = HotkeyBinding.Parse(text);
        Assert.Same(HotkeyBinding.None, b);
        Assert.True(b!.IsEmpty);
        Assert.Equal(string.Empty, b.ToString());
    }

    [Theory]
    [InlineData("Ctrl")]
    [InlineData("Ctrl+Shift")]
    [InlineData("Ctrl+A+B")]
    [InlineData("Ctrl+NotAKey")]
    [InlineData("Ctrl+LWin")]
    [InlineData("PrintScreen+A")]
    public void Parse_Invalid_ReturnsNull(string text)
    {
        Assert.Null(HotkeyBinding.Parse(text));
    }

    [Fact]
    public void Win32Modifiers_MapsFlags()
    {
        Assert.Equal(0x1u | 0x2u | 0x4u | 0x8u, HotkeyBinding.Parse("Ctrl+Alt+Shift+Win+X")!.Win32Modifiers);
        Assert.Equal(0x2u, HotkeyBinding.Parse("Ctrl+X")!.Win32Modifiers);
    }

    [Fact]
    public void FromKeyData_IgnoresLoneModifier()
    {
        Assert.True(HotkeyBinding.FromKeyData(Keys.Control | Keys.ControlKey).IsEmpty);
        Assert.Equal("Ctrl+Shift+S", HotkeyBinding.FromKeyData(Keys.Control | Keys.Shift | Keys.S).ToString());
    }
}
