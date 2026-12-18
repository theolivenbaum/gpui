using System.Runtime.CompilerServices;
using static Gpui.Text.OpenType.BigEndian;

namespace Gpui.Text.OpenType.Layout;

/// <summary>Coverage and class definition tables. All offsets are absolute within the font data.</summary>
internal static class LayoutCommon
{
    /// <summary>Returns the coverage index of <paramref name="glyph"/>, or -1.</summary>
    public static int Coverage(ReadOnlySpan<byte> f, int offset, ushort glyph)
    {
        int format = U16(f, offset);
        int count = U16(f, offset + 2);
        int lo = 0, hi = count - 1;
        if (format == 1)
        {
            int baseAt = offset + 4;
            while (lo <= hi)
            {
                int mid = (lo + hi) >>> 1;
                ushort g = U16(f, baseAt + mid * 2);
                if (g < glyph)
                {
                    lo = mid + 1;
                }
                else if (g > glyph)
                {
                    hi = mid - 1;
                }
                else
                {
                    return mid;
                }
            }
            return -1;
        }
        if (format == 2)
        {
            int baseAt = offset + 4;
            while (lo <= hi)
            {
                int mid = (lo + hi) >>> 1;
                int rec = baseAt + mid * 6;
                ushort start = U16(f, rec);
                ushort end = U16(f, rec + 2);
                if (glyph < start)
                {
                    hi = mid - 1;
                }
                else if (glyph > end)
                {
                    lo = mid + 1;
                }
                else
                {
                    return U16(f, rec + 4) + (glyph - start);
                }
            }
        }
        return -1;
    }

    /// <summary>Returns the class of <paramref name="glyph"/> (0 when unlisted or when <paramref name="offset"/> is 0).</summary>
    public static int ClassDef(ReadOnlySpan<byte> f, int offset, ushort glyph)
    {
        if (offset == 0)
        {
            return 0;
        }
        int format = U16(f, offset);
        if (format == 1)
        {
            int start = U16(f, offset + 2);
            int count = U16(f, offset + 4);
            int i = glyph - start;
            return (uint)i < (uint)count ? U16(f, offset + 6 + i * 2) : 0;
        }
        if (format == 2)
        {
            int count = U16(f, offset + 2);
            int lo = 0, hi = count - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >>> 1;
                int rec = offset + 4 + mid * 6;
                ushort start = U16(f, rec);
                ushort end = U16(f, rec + 2);
                if (glyph < start)
                {
                    hi = mid - 1;
                }
                else if (glyph > end)
                {
                    lo = mid + 1;
                }
                else
                {
                    return U16(f, rec + 4);
                }
            }
        }
        return 0;
    }

    /// <summary>Resolves a 16-bit offset stored at <paramref name="at"/> relative to <paramref name="baseOffset"/>; 0 when null.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Offset16(ReadOnlySpan<byte> f, int baseOffset, int at)
    {
        int o = U16(f, at);
        return o == 0 ? 0 : baseOffset + o;
    }

    /// <summary>Size in bytes of a GPOS ValueRecord with <paramref name="format"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ValueRecordSize(int format) => System.Numerics.BitOperations.PopCount((uint)(format & 0xFF)) * 2;
}
