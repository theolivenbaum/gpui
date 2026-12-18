using System.Runtime.CompilerServices;
using static Gpui.Text.OpenType.BigEndian;

namespace Gpui.Text.OpenType.Layout;

/// <summary>
/// A tiny Bloom-like glyph set (as HarfBuzz's <c>hb_set_digest_t</c>): three 64-bit masks over
/// different bit ranges of the glyph id. <see cref="MayHave"/> has no false negatives, so lookups
/// whose digest misses a glyph (or the whole buffer) can be skipped without reading their tables.
/// </summary>
internal struct GlyphDigest
{
    private ulong _a, _b, _c;

    public static GlyphDigest All => new() { _a = ulong.MaxValue, _b = ulong.MaxValue, _c = ulong.MaxValue };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Add(ushort glyph)
    {
        _a |= 1UL << (glyph & 63);
        _b |= 1UL << (glyph >> 4 & 63);
        _c |= 1UL << (glyph >> 9 & 63);
    }

    public void AddRange(ushort first, ushort last)
    {
        AddRange(ref _a, first, last, 0);
        AddRange(ref _b, first, last, 4);
        AddRange(ref _c, first, last, 9);
    }

    private static void AddRange(ref ulong mask, int first, int last, int shift)
    {
        int a = first >> shift, b = last >> shift;
        if (b - a >= 63)
        {
            mask = ulong.MaxValue;
            return;
        }
        for (int v = a; v <= b; v++)
        {
            mask |= 1UL << (v & 63);
        }
    }

    public void Union(in GlyphDigest other)
    {
        _a |= other._a;
        _b |= other._b;
        _c |= other._c;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool MayHave(ushort glyph) =>
        (_a >> (glyph & 63) & 1) != 0 && (_b >> (glyph >> 4 & 63) & 1) != 0 && (_c >> (glyph >> 9 & 63) & 1) != 0;

    public readonly bool MayIntersect(in GlyphDigest other) =>
        (_a & other._a) != 0 && (_b & other._b) != 0 && (_c & other._c) != 0;

    /// <summary>Adds every glyph of a Coverage table.</summary>
    public void AddCoverage(ReadOnlySpan<byte> f, int offset)
    {
        int format = U16(f, offset);
        int count = U16(f, offset + 2);
        if (format == 1)
        {
            for (int i = 0; i < count; i++)
            {
                Add(U16(f, offset + 4 + i * 2));
            }
        }
        else if (format == 2)
        {
            for (int i = 0; i < count; i++)
            {
                int rec = offset + 4 + i * 6;
                AddRange(U16(f, rec), U16(f, rec + 2));
            }
        }
        else
        {
            this = All;
        }
    }
}
