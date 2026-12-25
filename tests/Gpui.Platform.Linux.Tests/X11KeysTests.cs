using System.Runtime.Versioning;
using Gpui.Platform.Linux.X11;

namespace Gpui.Platform.Linux.Tests;

/// <summary>X11 keysyms → keystrokes (<see cref="X11Keys"/>); needs no X server.</summary>
[SupportedOSPlatform("linux")]
public sealed class X11KeysTests
{
    // X keycode of the US semicolon key (evdev 39 + 8), "ö" on a German layout.
    private const uint SemicolonKeycode = 47;
    private const nuint Odiaeresis = 0xF6;

    // Port of Rust's control_shortcuts_report_non_ascii_characters_unless_alt_is_held (53ff7df), for X11.
    [Theory]
    [InlineData(Modifiers.Control, "ö")]
    [InlineData(Modifiers.Alt, "ö")]
    [InlineData(Modifiers.Control | Modifiers.Alt, null)]
    public void ControlShortcutsReportNonAsciiCharactersUnlessAltIsHeld(Modifiers modifiers, string? keyChar)
    {
        Keystroke keystroke = X11Keys.Keystroke(Odiaeresis, "ö", SemicolonKeycode, modifiers);
        Assert.Equal(";", keystroke.Key);
        Assert.Equal(modifiers, keystroke.Modifiers);
        Assert.Equal(keyChar, keystroke.KeyChar);
    }
}
