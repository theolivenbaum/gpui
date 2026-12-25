namespace Gpui.Platform.Linux;

/// <summary>The US keyboard layout's characters, for keys whose layout types no ASCII character.</summary>
internal static class UsKeyboardLayout
{
    /// <summary>
    /// The character the US layout gives the key with X/xkb keycode <paramref name="keycode"/> (evdev code + 8), so
    /// shortcuts like ctrl-c and ctrl-&lt; still work on non-Latin layouts (Rust's <c>guess_ascii</c>). Digits and
    /// named keys aren't listed: non-Latin layouts keep those.
    /// </summary>
    public static char? GuessAscii(uint keycode, bool shift) => (keycode, shift) switch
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
