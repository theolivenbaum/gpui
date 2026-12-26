namespace Gpui.Text;

/// <summary>
/// Port-only: the line break opportunities Chromium takes for CSS <c>word-break: normal; line-break: auto</c>
/// (Blink's <c>LazyLineBreakIterator::NextBreakablePosition</c> with <c>BreakSpaceType::kAfterSpaceRun</c>), used by
/// <see cref="LineBreakRules.Css"/>. Blink answers most pairs of characters from a fast table and asks ICU's UAX #14
/// iterator only for the rest:
/// <list type="bullet">
/// <item>never before a space, tab or line feed; always after a run of them;</item>
/// <item>between two characters in <c>'!'</c>..U+00FF, the table Blink generates (<c>LineBreakData</c>): ICU's pairs,
/// with printable ASCII replaced by the old WebKit/IE table (break after <c>-</c> and <c>?</c>, before <c>( [ { &lt;</c>
/// after most characters, nowhere else: not after <c>/</c>, not before <c>!</c>);</item>
/// <item>after <c>-</c> before an ASCII digit only when an ASCII letter or digit precedes the hyphen (<c>5-|10</c>, not <c> -10</c>);</item>
/// <item>not around U+2019 next to a character of that range (an apostrophe);</item>
/// <item>not between U+200B and U+3000 (seen in Chromium, not in Blink's iterator);</item>
/// <item>elsewhere where ICU's UAX #14 iterator breaks (<see cref="UnicodeBreaks"/>: Unicode 17 rules, CJ as ID).</item>
/// </list>
/// Checked against Chromium over the corpus in <c>tests/Gpui.Tests/Data/Chromium</c> (<c>scripts/chromium-line-breaks.js</c>).
/// </summary>
internal static partial class CssLineBreaks
{
    private const char FastMin = '!';
    private const char FastMax = '\u00FF';
    private const int FastCount = FastMax - FastMin + 1;
    private const char RightSingleQuotationMark = '\u2019';
    private const char NextLine = '\u0085';

    private static bool[]? s_fastTable;

    /// <summary>Blink's <c>kFastLineBreakTable</c>: whether a break is allowed between two characters of the fast range.</summary>
    private static bool[] FastTable => s_fastTable ??= BuildFastTable();

    private static bool[] BuildFastTable()
    {
        var table = new bool[FastCount * FastCount];
        // FillFromIcu: each pair alone.
        Span<char> pair = stackalloc char[2];
        Span<byte> breaks = stackalloc byte[3];
        for (char a = FastMin; a <= FastMax; a++)
        {
            for (char b = FastMin; b <= FastMax; b++)
            {
                pair[0] = a;
                pair[1] = b;
                UnicodeBreaks(pair, breaks, cjAsIdeographic: true);
                table[((a - FastMin) * FastCount) + (b - FastMin)] = breaks[1] != NoBreak;
            }
        }

        // FillAscii: printable ASCII (and DEL) pairs, in Blink's order.
        void Set(char a0, char a1, char b0, char b1, bool value)
        {
            for (int a = a0; a <= a1; a++)
            {
                for (int b = b0; b <= b1; b++)
                {
                    table[((a - FastMin) * FastCount) + (b - FastMin)] = value;
                }
            }
        }
        const char first = '!', last = '\u007F';
        Set(first, last, first, last, false);
        Set(first, last, '(', '(', true);
        Set(first, last, '<', '<', true);
        Set(first, last, '[', '[', true);
        Set(first, last, '{', '{', true);
        Set('-', '-', first, last, true);
        Set('?', '?', first, last, true);
        Set('-', '-', '$', '$', false);
        Set(first, last, '!', '!', false);
        Set('?', '?', '"', '"', false);
        Set('?', '?', '\'', '\'', false);
        Set(first, last, ')', ')', false);
        Set(first, last, ',', ',', false);
        Set(first, last, '.', '.', false);
        Set(first, last, '/', '/', false);
        Set('-', '-', '0', '9', false);
        Set(first, last, ':', ':', false);
        Set(first, last, ';', ';', false);
        Set(first, last, '?', '?', false);
        Set(first, last, ']', ']', false);
        Set(first, last, '}', '}', false);
        Set('$', '$', first, last, false);
        Set('\'', '\'', first, last, false);
        Set('(', '(', first, last, false);
        Set('/', '/', first, last, false);
        Set('0', '9', first, last, false);
        Set('<', '<', first, last, false);
        Set('@', '@', first, last, false);
        Set('A', 'Z', first, last, false);
        Set('[', '[', first, last, false);
        Set('^', '`', first, last, false);
        Set('a', 'z', first, last, false);
        Set('{', '{', first, last, false);
        Set(last, last, first, last, false);
        return table;
    }

    private static bool IsBreakableSpace(char c) => c is ' ' or '\t' or '\n';

    private const char ZeroWidthSpace = '\u200B';
    private const char IdeographicSpace = '\u3000';

    private static bool IsAsciiDigit(char c) => c is >= '0' and <= '9';

    private static bool IsAsciiAlphanumeric(char c) => c is (>= '0' and <= '9') or (>= 'a' and <= 'z') or (>= 'A' and <= 'Z');

    private enum Fast : byte
    {
        NoBreak,
        CanBreak,
        Unknown,
    }

    /// <summary>Blink's <c>ShouldBreakFast</c>.</summary>
    private static Fast ShouldBreakFast(char lastLast, char last, char ch)
    {
        if (last < FastMin || ch < FastMin)
        {
            return Fast.NoBreak;
        }
        if (last == '-')
        {
            if (ch <= '\u007F')
            {
                if (IsAsciiDigit(ch))
                {
                    return IsAsciiAlphanumeric(lastLast) ? Fast.CanBreak : Fast.NoBreak;
                }
            }
            else
            {
                return Fast.Unknown;
            }
        }
        if (last <= FastMax && ch <= FastMax)
        {
            return FastTable[((last - FastMin) * FastCount) + (ch - FastMin)] ? Fast.CanBreak : Fast.NoBreak;
        }
        // An apostrophe: UAX #14 LB19/LB19a keep U+2019 with its neighbours unless they are East Asian.
        if (ch == RightSingleQuotationMark)
        {
            if (last <= FastMax && last != NextLine)
            {
                return Fast.NoBreak;
            }
        }
        else if (last == RightSingleQuotationMark && ch <= FastMax)
        {
            return Fast.NoBreak;
        }
        return Fast.Unknown;
    }

    /// <summary>
    /// Chromium's break opportunities in <paramref name="text"/>: <paramref name="result"/>[i] (length text + 1) is
    /// <see cref="AllowedBreak"/> or <see cref="MandatoryBreak"/> where a line may or must break before UTF-16 index i
    /// (always mandatory at the end).
    /// </summary>
    internal static void Compute(ReadOnlySpan<char> text, Span<byte> result)
    {
        UnicodeBreaks(text, result, cjAsIdeographic: true);
        for (int i = 1; i < text.Length; i++)
        {
            if (result[i] == MandatoryBreak)
            {
                continue;
            }
            char ch = text[i];
            char last = text[i - 1];
            if (char.IsLowSurrogate(ch) && char.IsHighSurrogate(last))
            {
                continue;
            }
            byte verdict;
            if (IsBreakableSpace(ch))
            {
                verdict = NoBreak;
            }
            else if (IsBreakableSpace(last))
            {
                verdict = AllowedBreak;
            }
            else if (last == ZeroWidthSpace && ch == IdeographicSpace)
            {
                // Observed (not in the iterator): Chromium's line breaker keeps an ideographic space with the zero width
                // space before it (UAX #14 LB8 breaks there).
                verdict = NoBreak;
            }
            else
            {
                verdict = ShouldBreakFast(i >= 2 ? text[i - 2] : '\0', last, ch) switch
                {
                    Fast.CanBreak => AllowedBreak,
                    Fast.NoBreak => NoBreak,
                    Fast.Unknown => result[i],
                };
            }
            result[i] = verdict;
        }
    }
}
