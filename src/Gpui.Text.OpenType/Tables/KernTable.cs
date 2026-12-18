using static Gpui.Text.OpenType.BigEndian;

namespace Gpui.Text.OpenType.Tables;

/// <summary>
/// The legacy <c>kern</c> table: horizontal format 0 subtables of the Microsoft (version 0) and
/// Apple (version 1) layouts. Pairs are found by binary search; nothing is copied.
/// </summary>
internal readonly struct KernTable
{
    // Up to four format 0 subtables are kept; fonts virtually never have more.
    private readonly int _s0, _s1, _s2, _s3;
    private readonly int _count;

    private KernTable(ReadOnlySpan<int> subtables)
    {
        _count = subtables.Length;
        _s0 = subtables.Length > 0 ? subtables[0] : 0;
        _s1 = subtables.Length > 1 ? subtables[1] : 0;
        _s2 = subtables.Length > 2 ? subtables[2] : 0;
        _s3 = subtables.Length > 3 ? subtables[3] : 0;
    }

    public bool IsEmpty => _count == 0;

    /// <summary>Finds format 0 horizontal subtables. Offsets are relative to the font data.</summary>
    public static KernTable Parse(ReadOnlySpan<byte> font, int offset, int length)
    {
        if (length < 4)
        {
            return default;
        }
        var t = font.Slice(offset, length);
        Span<int> found = stackalloc int[4];
        int n = 0;
        if (U16(t, 0) == 0)
        {
            int count = U16(t, 2);
            int p = 4;
            for (int i = 0; i < count && p + 6 <= t.Length && n < 4; i++)
            {
                int len = U16(t, p + 2);
                ushort coverage = U16(t, p + 4);
                // Format 0, horizontal, not minimum values, not cross-stream.
                if (coverage >> 8 == 0 && (coverage & 0x07) == 0x01)
                {
                    found[n++] = offset + p + 6;
                }
                if (len < 6)
                {
                    break;
                }
                p += len;
            }
        }
        else if (U32(t, 0) == 0x00010000 && t.Length >= 8)
        {
            long count = U32(t, 4);
            int p = 8;
            for (long i = 0; i < count && p + 8 <= t.Length && n < 4; i++)
            {
                int len = (int)U32(t, p);
                ushort coverage = U16(t, p + 4);
                // Format 0, horizontal (no vertical/cross-stream/variation bits).
                if ((coverage & 0xFF) == 0 && (coverage & 0xE000) == 0)
                {
                    found[n++] = offset + p + 8;
                }
                if (len < 8)
                {
                    break;
                }
                p += len;
            }
        }
        return new KernTable(found[..n]);
    }

    /// <summary>Returns the summed kerning for the pair in font units.</summary>
    public int Get(ReadOnlySpan<byte> font, ushort left, ushort right)
    {
        int total = 0;
        for (int i = 0; i < _count; i++)
        {
            int sub = i switch { 0 => _s0, 1 => _s1, 2 => _s2, _ => _s3 };
            total += Lookup(font, sub, (uint)left << 16 | right);
        }
        return total;
    }

    private static int Lookup(ReadOnlySpan<byte> font, int sub, uint key)
    {
        int pairs = U16(font, sub);
        int lo = 0, hi = Math.Min(pairs, (font.Length - sub - 8) / 6) - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            int rec = sub + 8 + mid * 6;
            uint k = U32(font, rec);
            if (k < key)
            {
                lo = mid + 1;
            }
            else if (k > key)
            {
                hi = mid - 1;
            }
            else
            {
                return I16(font, rec + 4);
            }
        }
        return 0;
    }
}
