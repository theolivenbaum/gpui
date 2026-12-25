using System.Runtime.Versioning;

namespace Gpui.Platform.Wayland.Tests;

/// <summary>xkbcommon keymaps → GPUI keystrokes (port of Rust's <c>keystroke_from_xkb</c>). Needs no compositor.</summary>
[SupportedOSPlatform("linux")]
public sealed class WaylandKeyboardTests : IDisposable
{
    // evdev key codes (linux/input-event-codes.h).
    private const uint Key1 = 2, KeyMinus = 12, KeyBackspace = 14, KeyTab = 15, KeyQ = 16, KeyA = 30, KeyC = 46,
        KeyComma = 51, KeySlash = 53, KeyLeftShift = 42, KeyLeftCtrl = 29, KeyLeftAlt = 56, KeyLeftMeta = 125,
        KeyF1 = 59, KeyF12 = 88, KeyKp1 = 79, KeyKpEnter = 96, KeyLeft = 105, KeyPageUp = 104, KeyDelete = 111, KeyEsc = 1,
        KeySpace = 57, KeyEnter = 28, KeySemicolon = 39, KeyDot = 52;

    private readonly WaylandKeyboard _keyboard = new();

    private WaylandKeyboard Us(string layout = "us")
    {
        if (!_keyboard.LoadKeymapFromNames(layout))
        {
            Assert.Skip("xkeyboard-config data is not installed.");
        }
        return _keyboard;
    }

    private Keystroke With(uint modifierKey, uint key)
    {
        _keyboard.UpdateKey(modifierKey, pressed: true);
        Keystroke keystroke = _keyboard.ToKeystroke(key);
        _keyboard.UpdateKey(modifierKey, pressed: false);
        return keystroke;
    }

    [Fact]
    public void LettersDigitsAndPunctuation()
    {
        WaylandKeyboard kb = Us();
        Assert.Equal(new Keystroke(Modifiers.None, "a", "a"), kb.ToKeystroke(KeyA));
        Assert.Equal(new Keystroke(Modifiers.None, "1", "1"), kb.ToKeystroke(Key1));
        Assert.Equal(new Keystroke(Modifiers.None, "-", "-"), kb.ToKeystroke(KeyMinus));
        Assert.Equal(new Keystroke(Modifiers.None, ",", ","), kb.ToKeystroke(KeyComma));
        Assert.Equal(new Keystroke(Modifiers.None, "space", " "), kb.ToKeystroke(KeySpace));
    }

    [Fact]
    public void ShiftIsKeptForLettersButFoldedIntoSymbols()
    {
        Us();
        Assert.Equal(new Keystroke(Modifiers.Shift, "a", "A"), With(KeyLeftShift, KeyA));
        Assert.Equal(new Keystroke(Modifiers.None, "!", "!"), With(KeyLeftShift, Key1));
        Assert.Equal(new Keystroke(Modifiers.None, "?", "?"), With(KeyLeftShift, KeySlash));
        Assert.Equal(new Keystroke(Modifiers.Shift, "tab", null), With(KeyLeftShift, KeyTab));
    }

    [Fact]
    public void ControlMapsControlCharactersBackToLetters()
    {
        Us();
        Assert.Equal(new Keystroke(Modifiers.Control, "c", null), With(KeyLeftCtrl, KeyC));
        Assert.Equal(new Keystroke(Modifiers.Alt, "a", "a"), With(KeyLeftAlt, KeyA));
        Assert.Equal(Modifiers.Platform, With(KeyLeftMeta, KeyA).Modifiers);
    }

    [Fact]
    public void NamedKeys()
    {
        WaylandKeyboard kb = Us();
        Assert.Equal("enter", kb.ToKeystroke(KeyEnter).Key);
        Assert.Equal("backspace", kb.ToKeystroke(KeyBackspace).Key);
        Assert.Null(kb.ToKeystroke(KeyBackspace).KeyChar);
        Assert.Equal("escape", kb.ToKeystroke(KeyEsc).Key);
        Assert.Equal("delete", kb.ToKeystroke(KeyDelete).Key);
        Assert.Equal("left", kb.ToKeystroke(KeyLeft).Key);
        Assert.Equal("pageup", kb.ToKeystroke(KeyPageUp).Key);
        Assert.Equal("f1", kb.ToKeystroke(KeyF1).Key);
        Assert.Equal("f12", kb.ToKeystroke(KeyF12).Key);
        Assert.Equal("enter", kb.ToKeystroke(KeyKpEnter).Key);
        // Keypad keys drop the kp_ prefix; without Num Lock KP_1 is KP_End.
        Assert.Equal("end", kb.ToKeystroke(KeyKp1).Key);
    }

    [Fact]
    public void NonLatinLayoutsGuessAsciiForShortcuts()
    {
        Us("ru");
        Keystroke q = _keyboard.ToKeystroke(KeyQ);
        Assert.Equal("q", q.Key);
        Assert.Equal("й", q.KeyChar);
    }

    // Port of Rust's control_shortcuts_report_non_ascii_characters_unless_alt_is_held (53ff7df).
    [Fact]
    public void ControlShortcutsReportNonAsciiCharactersUnlessAltIsHeld()
    {
        Us("de");
        foreach ((uint[] held, Modifiers modifiers, string? keyChar) in new (uint[], Modifiers, string?)[]
        {
            ([KeyLeftCtrl], Modifiers.Control, "ö"),
            ([KeyLeftAlt], Modifiers.Alt, "ö"),
            ([KeyLeftCtrl, KeyLeftAlt], Modifiers.Control | Modifiers.Alt, null),
        })
        {
            foreach (uint key in held)
            {
                _keyboard.UpdateKey(key, pressed: true);
            }
            Keystroke keystroke = _keyboard.ToKeystroke(KeySemicolon);
            foreach (uint key in held)
            {
                _keyboard.UpdateKey(key, pressed: false);
            }
            Assert.Equal(";", keystroke.Key);
            Assert.Equal(modifiers, keystroke.Modifiers);
            Assert.Equal(keyChar, keystroke.KeyChar);
        }
    }

    // Port of Rust's non_latin_layout_maps_shifted_comma_and_period_to_angle_brackets (19c545e).
    [Fact]
    public void NonLatinLayoutMapsShiftedCommaAndPeriodToAngleBrackets()
    {
        Us("ru");
        Assert.Equal(new Keystroke(Modifiers.None, "<", "Б"), With(KeyLeftShift, KeyComma));
        Assert.Equal(new Keystroke(Modifiers.None, ">", "Ю"), With(KeyLeftShift, KeyDot));
    }

    // Port of Rust's guess_ascii_matches_the_us_layout (19c545e).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GuessAsciiMatchesTheUsLayout(bool shift)
    {
        WaylandKeyboard kb = Us();
        if (shift)
        {
            kb.UpdateKey(KeyLeftShift, pressed: true);
        }
        int checkedKeys = 0;
        for (uint keycode = WaylandKeyboard.MinKeycode; keycode <= 255; keycode++)
        {
            if (Gpui.Platform.Linux.UsKeyboardLayout.GuessAscii(keycode, shift) is { } guess)
            {
                Assert.True(guess.ToString() == kb.ToKeystroke(keycode - WaylandKeyboard.MinKeycode).Key, $"keycode {keycode}, shift {shift}");
                checkedKeys++;
            }
        }
        Assert.Equal(35, checkedKeys);
    }

    [Fact]
    public void ModifierKeysAreModifiers()
    {
        WaylandKeyboard kb = Us();
        Assert.True(WaylandKeyboard.IsModifierKeySym(kb.KeySym(KeyLeftShift)));
        Assert.True(WaylandKeyboard.IsModifierKeySym(kb.KeySym(KeyLeftCtrl)));
        Assert.False(WaylandKeyboard.IsModifierKeySym(kb.KeySym(KeyA)));
        Assert.True(kb.KeyRepeats(KeyA));
        Assert.False(kb.KeyRepeats(KeyLeftShift));
    }

    [Fact]
    public void LoadsTheKeymapTextACompositorSends()
    {
        // Compositors send the keymap as NUL-terminated xkb_v1 text through an fd.
        const string keymap = """
            xkb_keymap {
                xkb_keycodes { include "evdev" };
                xkb_types { include "complete" };
                xkb_compat { include "complete" };
                xkb_symbols { include "pc+us" };
            };
            """;
        byte[] text = System.Text.Encoding.UTF8.GetBytes(keymap + "\0trailing garbage");
        if (!_keyboard.LoadKeymap(text))
        {
            Assert.Skip("xkeyboard-config data is not installed.");
        }
        Assert.Equal("a", _keyboard.ToKeystroke(KeyA).Key);
    }

    public void Dispose() => _keyboard.Dispose();
}
