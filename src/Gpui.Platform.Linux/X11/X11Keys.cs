using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gpui.Platform.Linux.X11;

/// <summary>Keysym → GPUI key names, following the Rust backend's <c>keystroke_from_xkb</c>.</summary>
[SupportedOSPlatform("linux")]
internal static class X11Keys
{
    public static bool IsModifierKey(nuint keysym) => keysym is (>= 0xFFE1 and <= 0xFFEE) or (>= 0xFE01 and <= 0xFE13) or 0xFF7E or 0xFF7F;

    /// <summary>The modifier a modifier key controls, for <see cref="ModifiersChangedEvent"/>.</summary>
    public static Modifiers ModifierOf(nuint keysym) => keysym switch
    {
        0xFFE1 or 0xFFE2 => Modifiers.Shift,
        0xFFE3 or 0xFFE4 => Modifiers.Control,
        0xFFE7 or 0xFFE8 or 0xFFE9 or 0xFFEA => Modifiers.Alt,
        0xFFEB or 0xFFEC or 0xFFED or 0xFFEE => Modifiers.Platform,
        _ => Modifiers.None,
    };

    public static Modifiers FromState(uint state)
    {
        Modifiers m = Modifiers.None;
        if ((state & Xlib.ShiftMask) != 0) m |= Modifiers.Shift;
        if ((state & Xlib.ControlMask) != 0) m |= Modifiers.Control;
        if ((state & Xlib.Mod1Mask) != 0) m |= Modifiers.Alt;
        if ((state & Xlib.Mod4Mask) != 0) m |= Modifiers.Platform;
        return m;
    }

    /// <summary>
    /// Builds a keystroke from the keysym the key produced (with the event's modifiers applied) and
    /// the text it typed. Shift is kept only where it changes the key's case, by GPUI convention.
    /// </summary>
    public static Keystroke Keystroke(nuint keysym, string text, uint keycode, Modifiers modifiers)
    {
        string key = KeyName(keysym, text, keycode, modifiers.Has(Modifiers.Shift));
        if (modifiers.Has(Modifiers.Shift) && key.Length == 1 && char.ToLowerInvariant(key[0]) == char.ToUpperInvariant(key[0]))
        {
            modifiers &= ~Modifiers.Shift;
        }
        // Control characters (and DEL) don't type anything. AltGr is a separate modifier here, so ctrl-alt is always a
        // shortcut and types nothing.
        bool typesText = !modifiers.Has(Modifiers.Control | Modifiers.Alt);
        string? keyChar = typesText && text.Length > 0 && char.ConvertToUtf32(text, 0) is >= 32 and not 127 ? text : null;
        return new Keystroke(modifiers, key, keyChar);
    }

    private static string KeyName(nuint keysym, string text, uint keycode, bool shift)
    {
        switch (keysym)
        {
            case 0xFF0D: return "enter";
            case 0xFF55 or 0xFF9A: return "pageup";
            case 0xFF56 or 0xFF9B: return "pagedown";
            case 0xFE20 or 0xFF09: return "tab";
            case 0x1008FF26: return "back";
            case 0x1008FF27: return "forward";
            case 0x1008FF58: return "cut";
            case 0x1008FF57: return "copy";
            case 0x1008FF6D: return "paste";
            case 0x1008FF68: return "new";
            case 0x1008FF6B: return "open";
            case 0x1008FF77: return "save";
            case 0x0020: return "space";
            case 0xFF08: return "backspace";
            case 0xFFFF: return "delete";
            case 0xFF1B: return "escape";
            case 0xFF51: return "left";
            case 0xFF53: return "right";
            case 0xFF52: return "up";
            case 0xFF54: return "down";
            case 0xFF50: return "home";
            case 0xFF57: return "end";
            case 0xFF63: return "insert";
            case > 0x20 and < 0x7F:
                // ASCII keysyms are their character: letters lowercase, punctuation as is.
                return char.ToLowerInvariant((char)keysym).ToString();
            default:
                break;
        }
        string name = (KeysymName(keysym) ?? "").ToLowerInvariant();
        if (keysym is >= 0xFF80 and <= 0xFFBD)
        {
            return name.Replace("kp_", "", StringComparison.Ordinal);
        }
        if (text.Length == 1 && text[0] < 0x80)
        {
            char c = text[0];
            if (c > 0x20 && c < 0x7F)
            {
                return char.ToLowerInvariant(c).ToString();
            }
            if (c <= 0x1F && !(name.Length > 0 && char.IsAsciiDigit(name[0])))
            {
                // ctrl-a types 0x01: name it "a".
                return char.ToLowerInvariant((char)(c + 0x40)).ToString();
            }
            return name;
        }
        if (GuessAscii(keycode, shift) is { } guess)
        {
            return guess.ToString();
        }
        return name.Length > 0 ? name : text;
    }

    private static unsafe string? KeysymName(nuint keysym)
    {
        // SAFETY: XKeysymToString returns a static string owned by Xlib, or null.
        nint name = Xlib.XKeysymToString(keysym);
        return name == 0 ? null : Marshal.PtrToStringUTF8(name);
    }

    /// <summary>US-layout names by evdev keycode, so shortcuts work on non-Latin layouts.</summary>
    private static char? GuessAscii(uint keycode, bool shift) => (keycode, shift) switch
    {
        (24, _) => 'q', (25, _) => 'w', (26, _) => 'e', (27, _) => 'r', (28, _) => 't', (29, _) => 'y', (30, _) => 'u',
        (31, _) => 'i', (32, _) => 'o', (33, _) => 'p', (34, false) => '[', (34, true) => '{', (35, false) => ']', (35, true) => '}',
        (38, _) => 'a', (39, _) => 's', (40, _) => 'd', (41, _) => 'f', (42, _) => 'g', (43, _) => 'h', (44, _) => 'j',
        (45, _) => 'k', (46, _) => 'l', (47, false) => ';', (47, true) => ':', (48, false) => '\'', (48, true) => '"',
        (49, false) => '`', (49, true) => '~', (51, false) => '\\', (51, true) => '|', (52, _) => 'z', (53, _) => 'x',
        (54, _) => 'c', (55, _) => 'v', (56, _) => 'b', (57, _) => 'n', (58, _) => 'm', (59, false) => ',', (59, true) => '<',
        (60, false) => '.', (60, true) => '>', (61, false) => '/', (61, true) => '?',
        _ => null,
    };
}
