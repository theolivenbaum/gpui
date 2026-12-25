using System.Text;
using Gpui.Util.Pooling;

namespace Gpui.Text;

internal static partial class CssLineBreaks
{
    /// <summary>No break before this UTF-16 index.</summary>
    internal const byte NoBreak = 0;

    /// <summary>A break opportunity before this UTF-16 index.</summary>
    internal const byte AllowedBreak = 1;

    /// <summary>A mandatory break before this UTF-16 index (after a hard line break, and at the end of the text).</summary>
    internal const byte MandatoryBreak = 2;

    private const int DottedCircle = 0x25CC;

    [Flags]
    private enum UnitFlags : byte
    {
        None = 0,
        EastAsian = 1,
        InitialQuote = 2,
        FinalQuote = 4,
        UnassignedPictographic = 8,
        DottedCircle = 16,
    }

    /// <summary>The line break class of a code point after LB1 (CJ is still CJ).</summary>
    internal static Lb ClassOf(int codePoint) => (Lb)ClassRunValues[LastAtOrBefore(ClassRunStarts, codePoint)];

    /// <summary>The index of the last entry of sorted <paramref name="starts"/> at or before <paramref name="value"/>.</summary>
    private static int LastAtOrBefore(ReadOnlySpan<int> starts, int value)
    {
        int lo = 0, hi = starts.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            if (starts[mid] <= value)
            {
                lo = mid;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return lo;
    }

    /// <summary>Whether <paramref name="value"/> lies in a set given by sorted boundaries (in from even entries to odd ones).</summary>
    private static bool InBoundaries(ReadOnlySpan<int> boundaries, int value)
    {
        if (boundaries.Length == 0 || value < boundaries[0])
        {
            return false;
        }
        return (LastAtOrBefore(boundaries, value) & 1) == 0;
    }

    private static UnitFlags FlagsOf(int codePoint, Lb cls)
    {
        UnitFlags flags = UnitFlags.None;
        if (InBoundaries(EastAsianBoundaries, codePoint))
        {
            flags |= UnitFlags.EastAsian;
        }
        if (cls == Lb.QU)
        {
            if (InitialQuotes.BinarySearch(codePoint) >= 0)
            {
                flags |= UnitFlags.InitialQuote;
            }
            if (FinalQuotes.BinarySearch(codePoint) >= 0)
            {
                flags |= UnitFlags.FinalQuote;
            }
        }
        if (InBoundaries(UnassignedPictographicBoundaries, codePoint))
        {
            flags |= UnitFlags.UnassignedPictographic;
        }
        if (codePoint == DottedCircle)
        {
            flags |= UnitFlags.DottedCircle;
        }
        return flags;
    }

    /// <summary>
    /// UAX #14 (Unicode 17.0.0) line breaks, as ICU 78's <c>line_normal</c> rules (Chromium's default) find them: the
    /// default algorithm with CJ resolved to ID when <paramref name="cjAsIdeographic"/> (else NS, as the Unicode tests
    /// expect), and LB25 as ICU's number expression <c>(PR|PO)? (OP|HY)? IS? NU (NU|SY|IS)* (CL|CP)? (PR|PO)?</c>, within
    /// which nothing breaks. Complex-context (SA) letters are letters (ICU looks words up in dictionaries).
    /// <paramref name="result"/>[i] (length text + 1) tells whether a line may or must break before UTF-16 index i.
    /// </summary>
    internal static void UnicodeBreaks(ReadOnlySpan<char> text, Span<byte> result, bool cjAsIdeographic)
    {
        result[..(text.Length + 1)].Clear();
        if (text.IsEmpty)
        {
            return;
        }
        result[text.Length] = MandatoryBreak;
        // Code points.
        using var classesOwner = new SpanOwner<Lb>(text.Length);
        using var flagsOwner = new SpanOwner<UnitFlags>(text.Length);
        using var startsOwner = new SpanOwner<int>(text.Length + 1);
        using var attachedOwner = new SpanOwner<bool>(text.Length);
        Span<Lb> cls = classesOwner.Span;
        Span<UnitFlags> flags = flagsOwner.Span;
        Span<int> starts = startsOwner.Span;
        Span<bool> attached = attachedOwner.Span;
        int n = 0;
        for (int i = 0; i < text.Length;)
        {
            Rune.DecodeFromUtf16(text[i..], out Rune rune, out int consumed);
            Lb c = ClassOf(rune.Value);
            if (c == Lb.CJ)
            {
                c = cjAsIdeographic ? Lb.ID : Lb.NS;
            }
            cls[n] = c;
            flags[n] = FlagsOf(rune.Value, c);
            starts[n] = i;
            n++;
            i += consumed;
        }
        starts[n] = text.Length;

        // LB9/LB10: marks attach to a preceding base (units below skip them, so they take its class); others become AL.
        for (int k = 0; k < n; k++)
        {
            if (cls[k] is not (Lb.CM or Lb.ZWJ))
            {
                attached[k] = false;
                continue;
            }
            int b = k - 1;
            while (b >= 0 && attached[b])
            {
                b--;
            }
            attached[k] = b >= 0 && cls[b] is not (Lb.BK or Lb.CR or Lb.LF or Lb.NL or Lb.SP or Lb.ZW);
            if (!attached[k])
            {
                cls[k] = Lb.AL;
                flags[k] = UnitFlags.None;
            }
        }
        // LB8a looks at the ZWJ itself, attached or not.
        using var zwjOwner = new SpanOwner<bool>(n);
        Span<bool> zwj = zwjOwner.Span;
        for (int k = 0; k < n; k++)
        {
            zwj[k] = text[starts[k]] == '\u200D';
        }

        // Units: code points that are not attached marks.
        using var unitsOwner = new SpanOwner<int>(n);
        Span<int> units = unitsOwner.Span;
        int u = 0;
        for (int k = 0; k < n; k++)
        {
            if (!attached[k])
            {
                units[u++] = k;
            }
        }
        units = units[..u];

        // LB25: no break inside numbers.
        using var numberOwner = new SpanOwner<bool>(u + 1);
        Span<bool> inNumber = numberOwner.Span;
        inNumber.Clear();
        MarkNumbers(units, cls, inNumber);

        int riRun = 0;
        for (int j = 1; j < u; j++)
        {
            int a = units[j - 1], b = units[j];
            riRun = cls[a] == Lb.RI ? riRun + 1 : 0;
            // b - 1 is the last code point before the position: a, or a mark attached to it.
            result[starts[b]] = Decide(j, units, cls, flags, inNumber, riRun, zwj[b - 1]);
        }
        // Positions inside units (before attached marks) and inside surrogate pairs stay NoBreak.
    }

    private static bool IsNumberPart(Lb c) => c is Lb.NU or Lb.SY or Lb.IS;

    /// <summary>Marks unit boundaries inside ICU's number expression: <c>inNumber[j]</c> = no break before unit j.</summary>
    private static void MarkNumbers(ReadOnlySpan<int> units, ReadOnlySpan<Lb> cls, Span<bool> inNumber)
    {
        int u = units.Length;
        int j = 0;
        while (j < u)
        {
            if (cls[units[j]] != Lb.NU)
            {
                j++;
                continue;
            }
            int start = j;
            int end = j + 1;
            while (end < u && IsNumberPart(cls[units[end]]))
            {
                end++;
            }
            // Prefix: IS? then (OP|HY)? then (PR|PO)?.
            int p = start;
            if (p > 0 && cls[units[p - 1]] == Lb.IS)
            {
                p--;
            }
            if (p > 0 && cls[units[p - 1]] is Lb.OP or Lb.HY)
            {
                p--;
            }
            if (p > 0 && cls[units[p - 1]] is Lb.PR or Lb.PO)
            {
                p--;
            }
            // Suffix: (CL|CP)? then (PR|PO)?.
            int e = end;
            if (e < u && cls[units[e]] is Lb.CL or Lb.CP)
            {
                e++;
            }
            if (e < u && cls[units[e]] is Lb.PR or Lb.PO)
            {
                e++;
            }
            for (int k = p + 1; k < e; k++)
            {
                inNumber[k] = true;
            }
            j = end;
        }
    }

    /// <summary>The class of unit <paramref name="index"/>, or 255 outside the text (sot, eot).</summary>
    private static Lb ClassAt(ReadOnlySpan<int> units, ReadOnlySpan<Lb> cls, int index) =>
        index >= 0 && index < units.Length ? cls[units[index]] : (Lb)255;

    /// <summary>The verdict for the position before unit <paramref name="j"/> (UAX #14 LB4-LB31 in order).</summary>
    private static byte Decide(int j, ReadOnlySpan<int> units, ReadOnlySpan<Lb> cls, ReadOnlySpan<UnitFlags> flags,
        ReadOnlySpan<bool> inNumber, int riRun, bool afterZwj)
    {
        int a = units[j - 1], b = units[j];
        Lb ca = cls[a], cb = cls[b];
        UnitFlags fa = flags[a], fb = flags[b];
        // The last unit at or before j - 1 that is not a space, or -1.
        int lastNonSpace = j - 1;
        while (lastNonSpace >= 0 && cls[units[lastNonSpace]] == Lb.SP)
        {
            lastNonSpace--;
        }
        Lb beforeSpaces = lastNonSpace >= 0 ? cls[units[lastNonSpace]] : (Lb)255;

        // LB4, LB5.
        if (ca == Lb.BK || ca == Lb.LF || ca == Lb.NL)
        {
            return MandatoryBreak;
        }
        if (ca == Lb.CR)
        {
            return cb == Lb.LF ? NoBreak : MandatoryBreak;
        }
        // LB6, LB7.
        if (cb is Lb.BK or Lb.CR or Lb.LF or Lb.NL or Lb.SP or Lb.ZW)
        {
            return NoBreak;
        }
        // LB8.
        if (beforeSpaces == Lb.ZW)
        {
            return AllowedBreak;
        }
        // LB8a.
        if (afterZwj)
        {
            return NoBreak;
        }
        // LB11, LB12, LB12a.
        if (cb == Lb.WJ || ca == Lb.WJ || ca == Lb.GL)
        {
            return NoBreak;
        }
        if (cb == Lb.GL && ca is not (Lb.SP or Lb.BA or Lb.HY or Lb.HH))
        {
            return NoBreak;
        }
        // LB13.
        if (cb is Lb.CL or Lb.CP or Lb.EX or Lb.SY)
        {
            return NoBreak;
        }
        // LB14.
        if (beforeSpaces == Lb.OP)
        {
            return NoBreak;
        }
        // LB15a.
        if (lastNonSpace >= 0 && (flags[units[lastNonSpace]] & UnitFlags.InitialQuote) != 0)
        {
            Lb before = ClassAt(units, cls, lastNonSpace - 1);
            if (lastNonSpace == 0 || before is Lb.BK or Lb.CR or Lb.LF or Lb.NL or Lb.OP or Lb.QU or Lb.GL or Lb.SP or Lb.ZW)
            {
                return NoBreak;
            }
        }
        // LB15b.
        if ((fb & UnitFlags.FinalQuote) != 0)
        {
            Lb next = ClassAt(units, cls, j + 1);
            if (j + 1 >= units.Length || next is Lb.SP or Lb.GL or Lb.WJ or Lb.CL or Lb.QU or Lb.CP or Lb.EX or Lb.IS or Lb.SY
                or Lb.BK or Lb.CR or Lb.LF or Lb.NL or Lb.ZW)
            {
                return NoBreak;
            }
        }
        // LB15c, LB15d.
        if (cb == Lb.IS)
        {
            return ca == Lb.SP && ClassAt(units, cls, j + 1) == Lb.NU ? AllowedBreak : NoBreak;
        }
        // LB16, LB17.
        if (cb == Lb.NS && beforeSpaces is Lb.CL or Lb.CP)
        {
            return NoBreak;
        }
        if (cb == Lb.B2 && beforeSpaces == Lb.B2)
        {
            return NoBreak;
        }
        // LB18.
        if (ca == Lb.SP)
        {
            return AllowedBreak;
        }
        // LB19, LB19a.
        if (cb == Lb.QU)
        {
            if ((fb & UnitFlags.InitialQuote) == 0)
            {
                return NoBreak;
            }
            bool nextEastAsian = j + 1 < units.Length && (flags[units[j + 1]] & UnitFlags.EastAsian) != 0;
            if ((fa & UnitFlags.EastAsian) == 0 || !nextEastAsian)
            {
                return NoBreak;
            }
        }
        if (ca == Lb.QU)
        {
            if ((fa & UnitFlags.FinalQuote) == 0)
            {
                return NoBreak;
            }
            bool previousEastAsian = j >= 2 && (flags[units[j - 2]] & UnitFlags.EastAsian) != 0;
            if ((fb & UnitFlags.EastAsian) == 0 || !previousEastAsian)
            {
                return NoBreak;
            }
        }
        // LB20.
        if (cb == Lb.CB || ca == Lb.CB)
        {
            return AllowedBreak;
        }
        // LB20a.
        if (ca is Lb.HY or Lb.HH && cb is Lb.AL or Lb.HL)
        {
            Lb before = ClassAt(units, cls, j - 2);
            if (j < 2 || before is Lb.BK or Lb.CR or Lb.LF or Lb.NL or Lb.SP or Lb.ZW or Lb.CB or Lb.GL)
            {
                return NoBreak;
            }
        }
        // LB21, LB21a, LB21b, LB22.
        if (cb is Lb.BA or Lb.HH or Lb.HY or Lb.NS || ca == Lb.BB)
        {
            return NoBreak;
        }
        if (ca is Lb.HY or Lb.HH && cb != Lb.HL && ClassAt(units, cls, j - 2) == Lb.HL)
        {
            return NoBreak;
        }
        if (ca == Lb.SY && cb == Lb.HL)
        {
            return NoBreak;
        }
        if (cb == Lb.IN)
        {
            return NoBreak;
        }
        // LB23, LB23a, LB24.
        if ((ca is Lb.AL or Lb.HL && cb == Lb.NU) || (ca == Lb.NU && cb is Lb.AL or Lb.HL))
        {
            return NoBreak;
        }
        if ((ca == Lb.PR && cb is Lb.ID or Lb.EB or Lb.EM) || (ca is Lb.ID or Lb.EB or Lb.EM && cb == Lb.PO))
        {
            return NoBreak;
        }
        if ((ca is Lb.PR or Lb.PO && cb is Lb.AL or Lb.HL) || (ca is Lb.AL or Lb.HL && cb is Lb.PR or Lb.PO))
        {
            return NoBreak;
        }
        // LB25 (ICU's number expression).
        if (inNumber[j])
        {
            return NoBreak;
        }
        // LB26, LB27.
        if ((ca == Lb.JL && cb is Lb.JL or Lb.JV or Lb.H2 or Lb.H3)
            || (ca is Lb.JV or Lb.H2 && cb is Lb.JV or Lb.JT)
            || (ca is Lb.JT or Lb.H3 && cb == Lb.JT))
        {
            return NoBreak;
        }
        if ((ca is Lb.JL or Lb.JV or Lb.JT or Lb.H2 or Lb.H3 && cb == Lb.PO) || (ca == Lb.PR && cb is Lb.JL or Lb.JV or Lb.JT or Lb.H2 or Lb.H3))
        {
            return NoBreak;
        }
        // LB28.
        if (ca is Lb.AL or Lb.HL && cb is Lb.AL or Lb.HL)
        {
            return NoBreak;
        }
        // LB28a.
        bool aksaraA = ca is Lb.AK or Lb.AS || (fa & UnitFlags.DottedCircle) != 0;
        bool aksaraB = cb is Lb.AK or Lb.AS || (fb & UnitFlags.DottedCircle) != 0;
        if (ca == Lb.AP && aksaraB)
        {
            return NoBreak;
        }
        if (aksaraA && cb is Lb.VF or Lb.VI)
        {
            return NoBreak;
        }
        if (ca == Lb.VI && (cb == Lb.AK || (fb & UnitFlags.DottedCircle) != 0) && j >= 2)
        {
            int p = units[j - 2];
            if (cls[p] is Lb.AK or Lb.AS || (flags[p] & UnitFlags.DottedCircle) != 0)
            {
                return NoBreak;
            }
        }
        if (aksaraA && aksaraB && ClassAt(units, cls, j + 1) == Lb.VF)
        {
            return NoBreak;
        }
        // LB29.
        if (ca == Lb.IS && cb is Lb.AL or Lb.HL)
        {
            return NoBreak;
        }
        // LB30.
        if (ca is Lb.AL or Lb.HL or Lb.NU && cb == Lb.OP && (fb & UnitFlags.EastAsian) == 0)
        {
            return NoBreak;
        }
        if (ca == Lb.CP && (fa & UnitFlags.EastAsian) == 0 && cb is Lb.AL or Lb.HL or Lb.NU)
        {
            return NoBreak;
        }
        // LB30a.
        if (ca == Lb.RI && cb == Lb.RI && (riRun & 1) == 1)
        {
            return NoBreak;
        }
        // LB30b.
        if (cb == Lb.EM && (ca == Lb.EB || (fa & UnitFlags.UnassignedPictographic) != 0))
        {
            return NoBreak;
        }
        // LB31.
        return AllowedBreak;
    }
}
