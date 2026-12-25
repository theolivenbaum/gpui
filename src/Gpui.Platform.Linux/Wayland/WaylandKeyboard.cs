using System.Runtime.Versioning;
using System.Text;

namespace Gpui.Platform.Linux.Wayland;

/// <summary>
/// An xkbcommon keymap and state: turns Wayland key codes into GPUI keystrokes, like Rust's
/// <c>keystroke_from_xkb</c> (<c>gpui_platform_linux/src/linux/platform.rs</c>).
/// </summary>
/// <remarks>
/// Dead keys and Compose sequences go through an <c>xkb_compose</c> state built from the locale's
/// Compose table (Rust's <c>get_xkb_compose_state</c>).
/// </remarks>
[SupportedOSPlatform("linux")]
internal sealed unsafe class WaylandKeyboard : IDisposable
{
    /// <summary>Wayland sends evdev codes; xkb keycodes are offset by 8.</summary>
    public const uint MinKeycode = 8;

    private readonly nint _context;
    private nint _keymap;
    private nint _state;
    private nint _composeTable;
    private nint _compose;

    public WaylandKeyboard()
    {
        _context = Xkb.xkb_context_new(0);
        if (_context == 0)
        {
            throw new InvalidOperationException("xkb_context_new failed.");
        }
    }

    public bool HasKeymap => _state != 0;

    /// <summary>True when a Compose table was found for the locale.</summary>
    public bool HasCompose => _compose != 0;

    /// <summary>The effective layout's index (wl_keyboard.modifiers' group).</summary>
    public uint LayoutIndex => _state == 0 ? 0 : Xkb.xkb_state_serialize_layout(_state, Xkb.StateLayoutEffective);

    /// <summary>The effective layout's name from the keymap, e.g. "English (US)"; "unknown" without a keymap.</summary>
    public string LayoutName
    {
        get
        {
            if (_keymap == 0)
            {
                return KeyboardLayout.Unknown.Name;
            }
            uint index = LayoutIndex;
            return index < Xkb.xkb_keymap_num_layouts(_keymap) && Proxy.String(Xkb.xkb_keymap_layout_get_name(_keymap, index)) is { Length: > 0 } name
                ? name
                : KeyboardLayout.Unknown.Name;
        }
    }

    public Modifiers Modifiers { get; private set; }

    /// <summary>Compiles the keymap text the compositor sent (format xkb_v1).</summary>
    public bool LoadKeymap(ReadOnlySpan<byte> text)
    {
        int length = text.IndexOf((byte)0);
        if (length < 0)
        {
            length = text.Length;
        }
        nint keymap;
        fixed (byte* p = text)
        {
            // SAFETY: p points at length readable bytes for the duration of the call; xkb copies what it needs.
            keymap = Xkb.xkb_keymap_new_from_buffer(_context, p, (nuint)length, Xkb.KeymapFormatTextV1, 0);
        }
        return Replace(keymap);
    }

    /// <summary>Builds a keymap from RMLVO names (e.g. layout "us"), for tests and fallbacks.</summary>
    public bool LoadKeymapFromNames(string layout, string? variant = null)
    {
        byte[] layoutBytes = Encoding.UTF8.GetBytes(layout + "\0");
        byte[] variantBytes = Encoding.UTF8.GetBytes((variant ?? "") + "\0");
        fixed (byte* l = layoutBytes)
        fixed (byte* v = variantBytes)
        {
            var names = new Xkb.XkbRuleNames { Layout = l, Variant = v };
            // SAFETY: names and the strings it points at live on the stack/pinned for the call.
            return Replace(Xkb.xkb_keymap_new_from_names(_context, &names, 0));
        }
    }

    private bool Replace(nint keymap)
    {
        if (keymap == 0)
        {
            return false;
        }
        nint state = Xkb.xkb_state_new(keymap);
        if (state == 0)
        {
            Xkb.xkb_keymap_unref(keymap);
            return false;
        }
        ReleaseKeymap();
        _keymap = keymap;
        _state = state;
        Modifiers = Modifiers.None;
        EnsureCompose();
        return true;
    }

    /// <summary>Loads the Compose table for $LC_ALL / $LC_CTYPE / $LANG, falling back to "C".</summary>
    private void EnsureCompose()
    {
        if (_compose != 0)
        {
            Xkb.xkb_compose_state_reset(_compose);
            return;
        }
        string?[] candidates =
        [
            Environment.GetEnvironmentVariable("LC_ALL"),
            Environment.GetEnvironmentVariable("LC_CTYPE"),
            Environment.GetEnvironmentVariable("LANG"),
            "C",
        ];
        foreach (string? locale in candidates)
        {
            if (string.IsNullOrEmpty(locale))
            {
                continue;
            }
            byte[] bytes = Encoding.UTF8.GetBytes(locale + "\0");
            fixed (byte* p = bytes)
            {
                // SAFETY: p is NUL-terminated and alive for the call; xkb copies what it needs.
                _composeTable = Xkb.xkb_compose_table_new_from_locale(_context, p, 0);
            }
            if (_composeTable != 0)
            {
                _compose = Xkb.xkb_compose_state_new(_composeTable, 0);
                return;
            }
        }
    }

    /// <summary>Feeds a pressed key's keysym into the Compose state (Rust's <c>compose.feed</c> + <c>status</c>).</summary>
    public ComposeStatus FeedCompose(uint sym)
    {
        if (_compose == 0)
        {
            return ComposeStatus.Nothing;
        }
        Xkb.xkb_compose_state_feed(_compose, sym);
        return (ComposeStatus)Xkb.xkb_compose_state_get_status(_compose);
    }

    public void ResetCompose()
    {
        if (_compose != 0)
        {
            Xkb.xkb_compose_state_reset(_compose);
        }
    }

    /// <summary>The composed (or partial) text, or null when there is none.</summary>
    public string? ComposeUtf8()
    {
        if (_compose == 0)
        {
            return null;
        }
        Span<byte> buffer = stackalloc byte[64];
        fixed (byte* p = buffer)
        {
            // SAFETY: xkb writes at most buffer.Length bytes including the NUL terminator.
            int length = Xkb.xkb_compose_state_get_utf8(_compose, p, (nuint)buffer.Length);
            return length <= 0 ? null : Encoding.UTF8.GetString(p, Math.Min(length, buffer.Length - 1));
        }
    }

    /// <summary>The composed keysym, or 0 when the result isn't a single keysym.</summary>
    public uint ComposeKeySym() => _compose == 0 ? 0 : Xkb.xkb_compose_state_get_one_sym(_compose);

    /// <summary>The character a dead key shows while composing (Rust's <c>keystroke_underlying_dead_key</c>).</summary>
    public static string? UnderlyingDeadKey(uint sym) => sym switch
    {
        0xfe50 => "`",
        0xfe51 => "´",
        0xfe52 => "^",
        0xfe53 => "~",
        0xfe54 => "¯",
        0xfe55 => "˘",
        0xfe56 => "˙",
        0xfe57 => "¨",
        0xfe58 => "˚",
        0xfe59 => "˝",
        0xfe5a => "ˇ",
        0xfe5b => "¸",
        0xfe5c => "˛",
        0xfe5d => "\u0345",
        0xfe5e => "\u3099",
        0xfe5f => "\u309a",
        0xfe60 => "\u0323\u0323",
        0xfe61 => "\u0321",
        0xfe62 => "\u031b",
        0xfe63 => "\u0336\u0336",
        0xfe64 => "\u0313\u0313",
        0xfe65 => "ʽ",
        0xfe66 => "\u030f",
        0xfe67 => "˳",
        0xfe68 => "\u0331",
        0xfe69 => "ꞈ",
        0xfe6a => "\u0330",
        0xfe6b => "\u032e",
        0xfe6c => "\u0324",
        0xfe6d => "\u032f",
        0xfe6e => "\u0326",
        0xfe8a => "ə",
        0xfe8b => "Ə",
        _ => null,
    };

    /// <summary>Applies <c>wl_keyboard.modifiers</c>; returns the effective GPUI modifiers.</summary>
    public Modifiers UpdateMask(uint depressed, uint latched, uint locked, uint group)
    {
        if (_state == 0)
        {
            return Modifiers;
        }
        Xkb.xkb_state_update_mask(_state, depressed, latched, locked, 0, 0, group);
        Modifiers = ReadModifiers();
        Capslock = new Capslock(ModActive("Lock"u8));
        return Modifiers;
    }

    /// <summary>Whether Caps Lock is effective (Rust's <c>capslock_from_xkb</c>: <c>XKB_MOD_NAME_CAPS</c>, effective mods).</summary>
    public Capslock Capslock { get; private set; }

    /// <summary>Feeds a key press or release into the state directly (tests; compositors send masks instead).</summary>
    public Modifiers UpdateKey(uint evdevKey, bool pressed)
    {
        if (_state != 0)
        {
            Xkb.xkb_state_update_key(_state, evdevKey + MinKeycode, pressed ? Xkb.KeyDown : Xkb.KeyUp);
            Modifiers = ReadModifiers();
            Capslock = new Capslock(ModActive("Lock"u8));
        }
        return Modifiers;
    }

    private Modifiers ReadModifiers()
    {
        Modifiers m = Modifiers.None;
        if (ModActive("Shift"u8)) m |= Modifiers.Shift;
        if (ModActive("Control"u8)) m |= Modifiers.Control;
        if (ModActive("Mod1"u8)) m |= Modifiers.Alt;
        if (ModActive("Mod4"u8)) m |= Modifiers.Platform;
        return m;
    }

    private bool ModActive(ReadOnlySpan<byte> name)
    {
        Span<byte> z = stackalloc byte[16];
        name.CopyTo(z);
        z[name.Length] = 0;
        fixed (byte* p = z)
        {
            // SAFETY: p is NUL-terminated stack memory alive for the call.
            return Xkb.xkb_state_mod_name_is_active(_state, p, Xkb.StateModsEffective) > 0;
        }
    }

    public uint KeySym(uint evdevKey) => _state == 0 ? 0 : Xkb.xkb_state_key_get_one_sym(_state, evdevKey + MinKeycode);

    public bool KeyRepeats(uint evdevKey) => _keymap != 0 && Xkb.xkb_keymap_key_repeats(_keymap, evdevKey + MinKeycode) != 0;

    /// <summary>True for Shift, Control, Alt, Super, Caps Lock and the other modifier keysyms.</summary>
    public static bool IsModifierKeySym(uint sym) =>
        sym is (>= 0xffe1 and <= 0xffee) or (>= 0xfe01 and <= 0xfe13) or 0xff7e or 0xff7f;

    /// <summary>Port of <c>keystroke_from_xkb</c>.</summary>
    public Keystroke ToKeystroke(uint evdevKey)
    {
        uint keycode = evdevKey + MinKeycode;
        Modifiers modifiers = Modifiers;
        uint utf32 = Xkb.xkb_state_key_get_utf32(_state, keycode);
        string utf8 = KeyUtf8(keycode);
        uint sym = Xkb.xkb_state_key_get_one_sym(_state, keycode);

        string key = sym switch
        {
            0xff0d => "enter",
            0xff55 or 0xff9a => "pageup",
            0xff56 or 0xff9b => "pagedown",
            0xfe20 or 0xff09 => "tab",
            0x1008ff26 => "back",
            0x1008ff27 => "forward",
            0x1008ff58 => "cut",
            0x1008ff57 => "copy",
            0x1008ff6d => "paste",
            0x1008ff68 => "new",
            0x1008ff6b => "open",
            0x1008ff77 => "save",
            0x0020 => "space",
            0xff08 => "backspace",
            0xffff => "delete",
            0xff1b => "escape",
            0xff51 => "left",
            0xff53 => "right",
            0xff52 => "up",
            0xff54 => "down",
            0xff50 => "home",
            0xff57 => "end",
            0xff63 => "insert",
            // ASCII punctuation keysyms are their own code points.
            (>= 0x21 and <= 0x2f) or (>= 0x3a and <= 0x40) or (>= 0x5b and <= 0x60) or (>= 0x7b and <= 0x7e) => ((char)sym).ToString(),
            _ => FallbackKey(sym, keycode, utf8, utf32, modifiers.Has(Modifiers.Shift)),
        };

        // Shift is only kept for letters by convention (not for digits and symbols), but is kept
        // for named keys like tab and enter.
        if (modifiers.Has(Modifiers.Shift) && key.Length == 1 && char.ToLowerInvariant(key[0]) == char.ToUpperInvariant(key[0]))
        {
            modifiers &= ~Modifiers.Shift;
        }

        // Control characters (and DEL) don't type anything. AltGr is a separate modifier here, so ctrl-alt is always a
        // shortcut and types nothing.
        bool typesText = !modifiers.Has(Modifiers.Control | Modifiers.Alt);
        string? keyChar = typesText && utf32 >= 32 && utf32 != 127 && utf8.Length > 0 ? utf8 : null;
        return new Keystroke(modifiers, key, keyChar);
    }

    private static string FallbackKey(uint sym, uint keycode, string utf8, uint utf32, bool shift)
    {
        string name = KeySymName(sym).ToLowerInvariant();
        // xkb_keysym_is_keypad: KP_Space .. KP_Equal.
        if (sym is >= 0xff80 and <= 0xffbd)
        {
            return name.Replace("kp_", "", StringComparison.Ordinal);
        }
        if (utf8.Length == 1 && utf8[0] < 0x80)
        {
            char c = utf8[0];
            if (c is > ' ' and < (char)0x7f)
            {
                return utf8.ToLowerInvariant();
            }
            // ctrl-a arrives as U+0001; map it back to "a", but leave ctrl-digit control codes alone.
            if (utf32 <= 0x1f && !(name.Length > 0 && char.IsAsciiDigit(name[0])))
            {
                return char.ToLowerInvariant((char)(utf32 + 0x40)).ToString();
            }
            return name;
        }
        return GuessAscii(keycode, shift) is char guessed ? guessed.ToString() : name;
    }

    private string KeyUtf8(uint keycode)
    {
        Span<byte> buffer = stackalloc byte[64];
        fixed (byte* p = buffer)
        {
            // SAFETY: xkb writes at most buffer.Length bytes including the NUL terminator.
            int length = Xkb.xkb_state_key_get_utf8(_state, keycode, p, (nuint)buffer.Length);
            return length <= 0 ? "" : Encoding.UTF8.GetString(p, Math.Min(length, buffer.Length - 1));
        }
    }

    public static string KeySymName(uint sym)
    {
        Span<byte> buffer = stackalloc byte[64];
        fixed (byte* p = buffer)
        {
            // SAFETY: xkb writes at most buffer.Length bytes including the NUL terminator.
            int length = Xkb.xkb_keysym_get_name(sym, p, (nuint)buffer.Length);
            return length <= 0 ? "" : Encoding.UTF8.GetString(p, Math.Min(length, buffer.Length - 1));
        }
    }

    /// <summary>US-QWERTY letters for non-Latin layouts, so shortcuts like ctrl-c still work (Rust's <c>guess_ascii</c>).</summary>
    private static char? GuessAscii(uint keycode, bool shift) => (keycode, shift) switch
    {
        (24, _) => 'q', (25, _) => 'w', (26, _) => 'e', (27, _) => 'r', (28, _) => 't', (29, _) => 'y',
        (30, _) => 'u', (31, _) => 'i', (32, _) => 'o', (33, _) => 'p',
        (34, false) => '[', (34, true) => '{', (35, false) => ']', (35, true) => '}',
        (38, _) => 'a', (39, _) => 's', (40, _) => 'd', (41, _) => 'f', (42, _) => 'g', (43, _) => 'h',
        (44, _) => 'j', (45, _) => 'k', (46, _) => 'l',
        (47, false) => ';', (47, true) => ':', (48, false) => '\'', (48, true) => '"',
        (49, false) => '`', (49, true) => '~', (51, false) => '\\', (51, true) => '|',
        (52, _) => 'z', (53, _) => 'x', (54, _) => 'c', (55, _) => 'v', (56, _) => 'b', (57, _) => 'n', (58, _) => 'm',
        (59, false) => ',', (59, true) => '>', (60, false) => '.', (60, true) => '<', (61, false) => '/', (61, true) => '?',
        _ => null,
    };

    private void ReleaseKeymap()
    {
        if (_state != 0)
        {
            Xkb.xkb_state_unref(_state);
            _state = 0;
        }
        if (_keymap != 0)
        {
            Xkb.xkb_keymap_unref(_keymap);
            _keymap = 0;
        }
    }

    public void Dispose()
    {
        ReleaseKeymap();
        if (_compose != 0)
        {
            Xkb.xkb_compose_state_unref(_compose);
            _compose = 0;
        }
        if (_composeTable != 0)
        {
            Xkb.xkb_compose_table_unref(_composeTable);
            _composeTable = 0;
        }
        Xkb.xkb_context_unref(_context);
    }
}

/// <summary><c>enum xkb_compose_status</c>.</summary>
internal enum ComposeStatus
{
    Nothing = Xkb.ComposeNothing,
    Composing = Xkb.ComposeComposing,
    Composed = Xkb.ComposeComposed,
    Cancelled = Xkb.ComposeCancelled,
}
