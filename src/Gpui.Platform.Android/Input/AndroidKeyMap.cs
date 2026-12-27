namespace Gpui.Platform.Android.Input;

/// <summary>Android <c>KeyEvent</c> key codes the backend names (the values of <c>KeyEvent.KEYCODE_*</c>).</summary>
public static class AndroidKeyCode
{
    public const int Home = 3;
    public const int Back = 4;
    public const int Digit0 = 7;
    public const int Digit9 = 16;
    public const int Star = 17;
    public const int Pound = 18;
    public const int DpadUp = 19;
    public const int DpadDown = 20;
    public const int DpadLeft = 21;
    public const int DpadRight = 22;
    public const int DpadCenter = 23;
    public const int VolumeUp = 24;
    public const int VolumeDown = 25;
    public const int Power = 26;
    public const int A = 29;
    public const int Z = 54;
    public const int Comma = 55;
    public const int Period = 56;
    public const int AltLeft = 57;
    public const int AltRight = 58;
    public const int ShiftLeft = 59;
    public const int ShiftRight = 60;
    public const int Tab = 61;
    public const int Space = 62;
    public const int Enter = 66;
    public const int Del = 67;
    public const int Grave = 68;
    public const int Minus = 69;
    public const int EqualsKey = 70;
    public const int LeftBracket = 71;
    public const int RightBracket = 72;
    public const int Backslash = 73;
    public const int Semicolon = 74;
    public const int Apostrophe = 75;
    public const int Slash = 76;
    public const int At = 77;
    public const int Plus = 81;
    public const int Menu = 82;
    public const int PageUp = 92;
    public const int PageDown = 93;
    public const int Escape = 111;
    public const int ForwardDel = 112;
    public const int CtrlLeft = 113;
    public const int CtrlRight = 114;
    public const int CapsLock = 115;
    public const int MetaLeft = 117;
    public const int MetaRight = 118;
    public const int Function = 119;
    public const int MoveHome = 122;
    public const int MoveEnd = 123;
    public const int Insert = 124;
    public const int F1 = 131;
    public const int F12 = 142;
    public const int Numpad0 = 144;
    public const int Numpad9 = 153;
    public const int NumpadDivide = 154;
    public const int NumpadMultiply = 155;
    public const int NumpadSubtract = 156;
    public const int NumpadAdd = 157;
    public const int NumpadDot = 158;
    public const int NumpadComma = 159;
    public const int NumpadEnter = 160;
    public const int NumpadEquals = 161;
    public const int VolumeMute = 164;
    public const int AppSwitch = 187;
}

/// <summary>Android <c>KeyEvent.META_*</c> state flags.</summary>
[Flags]
public enum AndroidMetaState
{
    None = 0,
    Shift = 0x1,
    Alt = 0x2,
    Function = 0x8,
    Ctrl = 0x1000,
    Meta = 0x10000,
    CapsLock = 0x100000,
}

/// <summary>What a hardware key means to GPUI.</summary>
public enum AndroidKeyKind : byte
{
    /// <summary>The system's key (back, home, volume, power): GPUI doesn't consume it.</summary>
    System,
    /// <summary>A modifier key: GPUI sees a <see cref="ModifiersChangedEvent"/>.</summary>
    Modifier,
    /// <summary>A key GPUI sees as a keystroke.</summary>
    Key,
}

/// <summary>Maps Android key events to GPUI keystrokes, with the key names the other backends use.</summary>
public static class AndroidKeyMap
{
    /// <summary>Bit set in <c>KeyEvent.getUnicodeChar</c>'s result for a dead key (<c>KeyCharacterMap.COMBINING_ACCENT</c>).</summary>
    public const int CombiningAccent = unchecked((int)0x80000000);

    public static Modifiers Modifiers(AndroidMetaState meta)
    {
        Modifiers modifiers = Gpui.Modifiers.None;
        if ((meta & AndroidMetaState.Ctrl) != 0) modifiers |= Gpui.Modifiers.Control;
        if ((meta & AndroidMetaState.Alt) != 0) modifiers |= Gpui.Modifiers.Alt;
        if ((meta & AndroidMetaState.Shift) != 0) modifiers |= Gpui.Modifiers.Shift;
        if ((meta & AndroidMetaState.Meta) != 0) modifiers |= Gpui.Modifiers.Platform;
        if ((meta & AndroidMetaState.Function) != 0) modifiers |= Gpui.Modifiers.Function;
        return modifiers;
    }

    public static AndroidKeyKind Classify(int keyCode) => keyCode switch
    {
        AndroidKeyCode.Home or AndroidKeyCode.Back or AndroidKeyCode.VolumeUp or AndroidKeyCode.VolumeDown or AndroidKeyCode.VolumeMute
            or AndroidKeyCode.Power or AndroidKeyCode.Menu or AndroidKeyCode.AppSwitch => AndroidKeyKind.System,
        AndroidKeyCode.ShiftLeft or AndroidKeyCode.ShiftRight or AndroidKeyCode.CtrlLeft or AndroidKeyCode.CtrlRight
            or AndroidKeyCode.AltLeft or AndroidKeyCode.AltRight or AndroidKeyCode.MetaLeft or AndroidKeyCode.MetaRight
            or AndroidKeyCode.Function or AndroidKeyCode.CapsLock => AndroidKeyKind.Modifier,
        _ => AndroidKeyKind.Key,
    };

    /// <summary>
    /// The keystroke for a key press. <paramref name="unicodeChar"/> is <c>KeyEvent.getUnicodeChar(metaState)</c> (the
    /// character the key types with its modifiers), <paramref name="baseChar"/> is <c>getUnicodeChar(0)</c> (without
    /// them), which names printable keys as the other backends do: shift-1 is key <c>1</c> typing <c>!</c>. Returns null
    /// for keys GPUI has no name for.
    /// </summary>
    public static Keystroke? Keystroke(int keyCode, AndroidMetaState meta, int unicodeChar, int baseChar)
    {
        Modifiers modifiers = Modifiers(meta);
        if (NamedKey(keyCode) is { } named)
        {
            // As on X11, only space types text: enter and tab are control characters, which GPUI doesn't type.
            string? typed = keyCode == AndroidKeyCode.Space ? " " : null;
            return new Keystroke(modifiers, named, TypesText(modifiers) ? typed : null);
        }
        if ((baseChar & CombiningAccent) != 0 || baseChar <= 0x20 || baseChar > 0x10FFFF)
        {
            return null;
        }
        string key = char.ConvertFromUtf32(baseChar).ToLowerInvariant();
        string? keyChar = null;
        if ((unicodeChar & CombiningAccent) == 0 && unicodeChar > 0x1F && unicodeChar <= 0x10FFFF && TypesText(modifiers))
        {
            keyChar = char.ConvertFromUtf32(unicodeChar);
        }
        return new Keystroke(modifiers, key, keyChar);
    }

    // Control and the platform key make shortcuts; alt and shift choose characters.
    private static bool TypesText(Modifiers modifiers) => (modifiers & (Gpui.Modifiers.Control | Gpui.Modifiers.Platform)) == 0;

    /// <summary>The GPUI name of a non-printing key, or null.</summary>
    public static string? NamedKey(int keyCode) => keyCode switch
    {
        AndroidKeyCode.Enter or AndroidKeyCode.NumpadEnter or AndroidKeyCode.DpadCenter => "enter",
        AndroidKeyCode.Del => "backspace",
        AndroidKeyCode.ForwardDel => "delete",
        AndroidKeyCode.Tab => "tab",
        AndroidKeyCode.Space => "space",
        AndroidKeyCode.Escape => "escape",
        AndroidKeyCode.DpadLeft => "left",
        AndroidKeyCode.DpadRight => "right",
        AndroidKeyCode.DpadUp => "up",
        AndroidKeyCode.DpadDown => "down",
        AndroidKeyCode.MoveHome => "home",
        AndroidKeyCode.MoveEnd => "end",
        AndroidKeyCode.PageUp => "pageup",
        AndroidKeyCode.PageDown => "pagedown",
        AndroidKeyCode.Insert => "insert",
        >= AndroidKeyCode.F1 and <= AndroidKeyCode.F12 => $"f{keyCode - AndroidKeyCode.F1 + 1}",
        _ => null,
    };
}
