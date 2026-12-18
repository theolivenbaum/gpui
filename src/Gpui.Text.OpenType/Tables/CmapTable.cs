using static Gpui.Text.OpenType.BigEndian;

namespace Gpui.Text.OpenType.Tables;

/// <summary>
/// A selected <c>cmap</c> subtable. Supports formats 0, 4, 6, 12 and 13. Lookups do not allocate.
/// </summary>
internal readonly struct CmapTable
{
    private readonly int _offset; // Offset of the subtable within the font data.
    private readonly int _length;
    private readonly ushort _format;
    private readonly bool _symbol;

    private CmapTable(int offset, int length, ushort format, bool symbol)
    {
        _offset = offset;
        _length = length;
        _format = format;
        _symbol = symbol;
    }

    public bool IsEmpty => _format == 0 && _length == 0;

    public ushort Format => _format;

    /// <summary>Picks the best Unicode subtable of the <c>cmap</c> table at <paramref name="tableOffset"/>.</summary>
    public static CmapTable Select(ReadOnlySpan<byte> font, int tableOffset, int tableLength)
    {
        if (tableLength < 4)
        {
            return default;
        }
        var t = font.Slice(tableOffset, tableLength);
        int count = U16(t, 2);
        int bestScore = -1;
        CmapTable best = default;
        for (int i = 0; i < count; i++)
        {
            int rec = 4 + i * 8;
            if (rec + 8 > t.Length)
            {
                break;
            }
            ushort platform = U16(t, rec);
            ushort encoding = U16(t, rec + 2);
            int sub = (int)U32(t, rec + 4);
            if (sub < 0 || sub + 4 > t.Length)
            {
                continue;
            }
            ushort format = U16(t, sub);
            if (format is not (0 or 4 or 6 or 12 or 13))
            {
                continue;
            }
            bool full = format is 12 or 13;
            int score = (platform, encoding) switch
            {
                (3, 10) => full ? 100 : 0,
                (0, 4) or (0, 6) => full ? 95 : 0,
                (3, 1) => 80,
                (0, 3) => 78,
                (0, 0) or (0, 1) or (0, 2) => 75,
                (3, 0) => 40,
                (1, 0) => 10,
                _ => -1,
            };
            if (score < 0 || score <= bestScore)
            {
                continue;
            }
            int length = format switch
            {
                12 or 13 => (int)Math.Min(U32(t, sub + 4), (uint)(t.Length - sub)),
                _ => Math.Min(U16(t, sub + 2), t.Length - sub),
            };
            // Some fonts store a truncated 16-bit length for big format 4 tables; trust the table end instead.
            if (format == 4)
            {
                length = t.Length - sub;
            }
            bestScore = score;
            best = new CmapTable(tableOffset + sub, length, format, platform == 3 && encoding == 0);
        }
        return best;
    }

    /// <summary>Maps a Unicode scalar value to a glyph index; 0 when unmapped.</summary>
    public ushort Map(ReadOnlySpan<byte> font, int codepoint)
    {
        if (_length == 0 || codepoint < 0)
        {
            return 0;
        }
        try
        {
            var t = font.Slice(_offset, _length);
            ushort g = MapCore(t, codepoint);
            if (g == 0 && _symbol && codepoint < 0x100)
            {
                // Symbol fonts map their characters into the private use area U+F000..U+F0FF.
                g = MapCore(t, 0xF000 + codepoint);
            }
            return g;
        }
        catch (ArgumentOutOfRangeException)
        {
            return 0; // Malformed subtable.
        }
    }

    private ushort MapCore(ReadOnlySpan<byte> t, int c)
    {
        switch (_format)
        {
            case 0:
                return c < 256 && 6 + c < t.Length ? U8(t, 6 + c) : (ushort)0;
            case 4:
                return MapFormat4(t, c);
            case 6:
            {
                int first = U16(t, 6);
                int count = U16(t, 8);
                int i = c - first;
                return (uint)i < (uint)count ? U16(t, 10 + 2 * i) : (ushort)0;
            }
            case 12:
            case 13:
                return MapFormat12(t, c, _format == 13);
            default:
                return 0;
        }
    }

    private static ushort MapFormat4(ReadOnlySpan<byte> t, int c)
    {
        if (c > 0xFFFF)
        {
            return 0;
        }
        int segCount = U16(t, 6) / 2;
        const int endCodes = 14;
        int startCodes = endCodes + segCount * 2 + 2;
        int idDeltas = startCodes + segCount * 2;
        int idRangeOffsets = idDeltas + segCount * 2;
        int lo = 0, hi = segCount - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            int end = U16(t, endCodes + mid * 2);
            if (end < c)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        if (lo >= segCount)
        {
            return 0;
        }
        int seg = lo;
        int start = U16(t, startCodes + seg * 2);
        if (c < start)
        {
            return 0;
        }
        int delta = I16(t, idDeltas + seg * 2);
        int rangeOffsetPos = idRangeOffsets + seg * 2;
        int rangeOffset = U16(t, rangeOffsetPos);
        if (rangeOffset == 0)
        {
            return (ushort)(c + delta);
        }
        int glyphPos = rangeOffsetPos + rangeOffset + 2 * (c - start);
        if (glyphPos + 2 > t.Length)
        {
            return 0;
        }
        int g = U16(t, glyphPos);
        return g == 0 ? (ushort)0 : (ushort)(g + delta);
    }

    private static ushort MapFormat12(ReadOnlySpan<byte> t, int c, bool manyToOne)
    {
        long groups = U32(t, 12);
        groups = Math.Min(groups, (t.Length - 16) / 12);
        int lo = 0, hi = (int)groups - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            int rec = 16 + mid * 12;
            uint start = U32(t, rec);
            uint end = U32(t, rec + 4);
            if ((uint)c < start)
            {
                hi = mid - 1;
            }
            else if ((uint)c > end)
            {
                lo = mid + 1;
            }
            else
            {
                uint glyph = U32(t, rec + 8);
                uint g = manyToOne ? glyph : glyph + ((uint)c - start);
                return g > ushort.MaxValue ? (ushort)0 : (ushort)g;
            }
        }
        return 0;
    }
}
