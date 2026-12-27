using System.Globalization;

namespace Gpui;

/// <summary>
/// Helpers the native text systems (DirectWrite, CoreText) share: the paragraph direction they lay a line out in, and the
/// characters on which DirectWrite and CoreText start a new line even without wrapping.
/// </summary>
public static class NativeTextSupport
{
    /// <summary>
    /// A paragraph's base direction, that of its first strong character (UAX #9 rules P2 and P3): right to left for
    /// Hebrew, Arabic and the other right-to-left scripts, left to right for other letters, and left to right when no
    /// character is strong. Text in isolates (U+2066–U+2069) is skipped, as P2 says.
    /// </summary>
    public static TextDirection ParagraphDirection(ReadOnlySpan<char> text)
    {
        int isolates = 0;
        for (int i = 0; i < text.Length;)
        {
            int cp = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]) ? char.ConvertToUtf32(text[i], text[i + 1]) : text[i];
            i += cp > 0xFFFF ? 2 : 1;
            switch (cp)
            {
                case 0x2066 or 0x2067 or 0x2068:
                    isolates++;
                    continue;
                case 0x2069:
                    isolates = Math.Max(0, isolates - 1);
                    continue;
                case '\u2029' or '\n' or '\r':
                    // A paragraph separator ends the paragraph.
                    return TextDirection.LeftToRight;
            }
            if (isolates > 0)
            {
                continue;
            }
            if (IsStrongRightToLeft(cp))
            {
                return TextDirection.RightToLeft;
            }
            if (IsStrongLeftToRight(cp))
            {
                return TextDirection.LeftToRight;
            }
        }
        return TextDirection.LeftToRight;
    }

    /// <summary>Bidi class R or AL: the right-to-left scripts' blocks, and the right-to-left marks.</summary>
    internal static bool IsStrongRightToLeft(int cp) => cp switch
    {
        0x200F or 0x061C => true, // RLM, ALM
        0x05BE or 0x05C0 or 0x05C3 or 0x05C6 => true, // Hebrew punctuation that is R
        >= 0x05D0 and <= 0x05FF => true, // Hebrew letters
        >= 0x0600 and <= 0x07BF => IsLetterOrDigitLike(cp) && !IsArabicNumber(cp), // Arabic, Syriac, Thaana
        >= 0x07C0 and <= 0x085F => IsLetterOrDigitLike(cp), // NKo, Samaritan, Mandaic
        >= 0x0860 and <= 0x08FF => IsLetterOrDigitLike(cp), // Syriac supplement, Arabic extended
        >= 0xFB1D and <= 0xFB4F => IsLetterOrDigitLike(cp), // Hebrew presentation forms
        >= 0xFB50 and <= 0xFDFF => IsLetterOrDigitLike(cp), // Arabic presentation forms A
        >= 0xFE70 and <= 0xFEFF => IsLetterOrDigitLike(cp) && cp != 0xFEFF, // Arabic presentation forms B
        >= 0x10800 and <= 0x10FFF => IsLetterOrDigitLike(cp), // Cypriot to Old Uyghur, Hanifi Rohingya, ...
        >= 0x1E800 and <= 0x1EFFF => IsLetterOrDigitLike(cp), // Mende Kikakui, Adlam, Arabic mathematical
        _ => false,
    };

    /// <summary>Bidi class L, approximated as every other letter (and the left-to-right mark).</summary>
    internal static bool IsStrongLeftToRight(int cp)
    {
        if (cp == 0x200E)
        {
            return true;
        }
        UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(cp);
        return category is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter
            or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter or UnicodeCategory.SpacingCombiningMark
            or UnicodeCategory.LetterNumber;
    }

    private static bool IsLetterOrDigitLike(int cp) => CharUnicodeInfo.GetUnicodeCategory(cp) is UnicodeCategory.UppercaseLetter
        or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter
        or UnicodeCategory.OtherNumber || cp is 0x061B or 0x061F;

    // Arabic-Indic digits and separators are AN, which is weak.
    private static bool IsArabicNumber(int cp) => cp is (>= 0x0660 and <= 0x066C) or (>= 0x06F0 and <= 0x06F9) or 0x0600 or 0x0601 or 0x0602
        or 0x0603 or 0x0604 or 0x0605 or 0x06DD or 0x08E2;

    /// <summary>
    /// Characters DirectWrite and CoreText end a line at even without wrapping (Rust's <c>is_line_separator</c>); line
    /// feeds never reach a text system, as GPUI splits text into lines at them.
    /// </summary>
    public static bool IsLineSeparator(char c) => c is '\r' or '\u000B' or '\u000C' or '\u0085' or '\u2028' or '\u2029';

    /// <summary>
    /// The families Rust's <c>TextSystem</c> tries, in order, when a font isn't found (its <c>fallback_font_stack</c>):
    /// the fonts of each desktop, so text still shows where the system UI font itself is missing.
    /// </summary>
    public static IReadOnlyList<string> FallbackFontStack { get; } =
        ["Lilex", "IBM Plex Sans", "Helvetica", "Segoe UI", "Ubuntu", "Adwaita Sans", "Cantarell", "Noto Sans", "DejaVu Sans", "Arial"];

    /// <summary>
    /// The face for <paramref name="font"/> (the native text systems' <c>FontId</c>, which never fails while any fallback
    /// is installed): the font itself, else its <see cref="Font.Fallbacks"/>, the system UI family, then Rust's
    /// <see cref="FallbackFontStack"/>, each with the request's weight, style and features. <paramref name="find"/> is the
    /// text system's lookup of one family, without fallbacks.
    /// </summary>
    public static FontId ResolveFont(Font font, string systemUiFamily, Func<Font, FontId?> find)
    {
        if (find(font) is { } id)
        {
            return id;
        }
        if (font.Fallbacks is { } fallbacks)
        {
            foreach (string family in fallbacks)
            {
                if (find(font with { Family = family, Fallbacks = null }) is { } fallback)
                {
                    return fallback;
                }
            }
        }
        if (find(font with { Family = systemUiFamily, Fallbacks = null }) is { } systemUi)
        {
            return systemUi;
        }
        foreach (string family in FallbackFontStack)
        {
            if (find(font with { Family = family, Fallbacks = null }) is { } fallback)
            {
                return fallback;
            }
        }
        throw new InvalidOperationException($"No font matches '{font.Family}', and none of the system's fallback fonts were found.");
    }

    /// <summary>A font request's identity: family, weight, style, features and fallbacks, compared by value.</summary>
    public static string FontKey(Font font)
    {
        var key = new System.Text.StringBuilder(font.Family.Length + 32);
        key.Append(font.Family).Append('\0').Append(BitConverter.SingleToInt32Bits(font.Weight.Value)).Append('\0').Append((int)font.Style);
        foreach ((string tag, uint value) in font.Features.Settings)
        {
            key.Append('\0').Append(tag).Append('=').Append(value);
        }
        if (font.Fallbacks is { } fallbacks)
        {
            key.Append("\0|");
            foreach (string family in fallbacks)
            {
                key.Append('\0').Append(family);
            }
        }
        return key.ToString();
    }
}
