using Brightstar.Core.Configuration;
using Xunit;

namespace Brightstar.Tests;

public sealed class HotkeyGestureTests
{
    [Fact]
    public void ParsesDefaultCommandHotkey()
    {
        Assert.True(HotkeyGesture.TryParse("Ctrl+Shift+Space", out var gesture));
        Assert.Equal(HotkeyModifiers.Control | HotkeyModifiers.Shift, gesture.Modifiers);
        Assert.Equal(0x20, gesture.VirtualKey);
        Assert.Equal("Ctrl+Shift+Space", gesture.ToString());
    }

    [Fact]
    public void ParsesDefaultPushToTalkHotkey_CaseInsensitiveAndTrimmed()
    {
        Assert.True(HotkeyGesture.TryParse("  alt + SPACE ", out var gesture));
        Assert.Equal(HotkeyModifiers.Alt, gesture.Modifiers);
        Assert.Equal(0x20, gesture.VirtualKey);
        Assert.Equal("Alt+Space", gesture.ToString());
    }

    [Fact]
    public void NormalizesModifierOrder()
    {
        Assert.True(HotkeyGesture.TryParse("win + alt + shift + control + s", out var gesture));
        Assert.Equal("Ctrl+Shift+Alt+Win+S", gesture.ToString());
        Assert.Equal('S', (char)gesture.VirtualKey);
    }

    [Theory]
    [InlineData("Ctrl+F1", 0x70)]
    [InlineData("Shift+F12", 0x7B)]
    [InlineData("Alt+F24", 0x87)]
    [InlineData("Ctrl+0", 0x30)]
    [InlineData("Ctrl+9", 0x39)]
    [InlineData("Ctrl+Enter", 0x0D)]
    [InlineData("Ctrl+Tab", 0x09)]
    [InlineData("Ctrl+PageUp", 0x21)]
    [InlineData("Ctrl+PageDown", 0x22)]
    [InlineData("Alt+Left", 0x25)]
    public void ParsesSupportedKeyNames(string text, int expectedVirtualKey)
    {
        Assert.True(HotkeyGesture.TryParse(text, out var gesture));
        Assert.Equal(expectedVirtualKey, gesture.VirtualKey);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Space")]
    [InlineData("A")]
    [InlineData("Ctrl")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+Shift")]
    [InlineData("Ctrl+A+B")]
    [InlineData("Ctrl+Ctrl+A")]
    [InlineData("Foo+A")]
    [InlineData("Ctrl+F25")]
    [InlineData("Ctrl+ä")]
    public void RejectsInvalidOrUnsafeGestures(string? text)
    {
        Assert.False(HotkeyGesture.TryParse(text, out _));
    }

    [Fact]
    public void TryParse_AllowBareKeys_AcceptsOnlyFunctionKeys()
    {
        Assert.True(HotkeyGesture.TryParse("F5", out var gesture, allowBareKeys: true));
        Assert.Equal(HotkeyModifiers.None, gesture.Modifiers);
        Assert.Equal(0x74, gesture.VirtualKey);
        Assert.Equal("F5", gesture.ToString());

        Assert.False(HotkeyGesture.TryParse("Space", out _, allowBareKeys: true));
        Assert.False(HotkeyGesture.TryParse("A", out _, allowBareKeys: true));
        Assert.False(HotkeyGesture.TryParse("F5", out _));
    }

    [Fact]
    public void Matches_RequiresExactModifiersAndKey()
    {
        Assert.True(HotkeyGesture.TryParse("Alt+Space", out var gesture));

        Assert.True(gesture.Matches(HotkeyModifiers.Alt, 0x20));
        Assert.False(gesture.Matches(HotkeyModifiers.Alt | HotkeyModifiers.Control, 0x20));
        Assert.False(gesture.Matches(HotkeyModifiers.None, 0x20));
        Assert.False(gesture.Matches(HotkeyModifiers.Alt, 0x41));
    }

    [Fact]
    public void Win32Modifiers_UseRegisterHotKeyFlags()
    {
        Assert.True(HotkeyGesture.TryParse("Ctrl+Shift+Alt+Win+Space", out var gesture));
        Assert.Equal(
            HotkeyGesture.ModControl | HotkeyGesture.ModShift | HotkeyGesture.ModAlt | HotkeyGesture.ModWin,
            gesture.Win32Modifiers);

        Assert.True(HotkeyGesture.TryParse("Alt+Space", out var ptt));
        Assert.Equal(HotkeyGesture.ModAlt, ptt.Win32Modifiers);
    }
}
