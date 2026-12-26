using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Gpui.Samples.Paint;

/// <summary>
/// Premultiplied BGRA pixel arithmetic. A pixel is a <see cref="uint"/> holding <c>0xAARRGGBB</c>, which is B, G, R, A in
/// memory on little-endian machines: the layout GPUI's images use. Row operations run four pixels at a time with
/// <see cref="Vector128{T}"/> where the hardware accelerates it, with a scalar fallback.
/// </summary>
public static class PixelOps
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Pack(uint b, uint g, uint r, uint a) => b | (g << 8) | (r << 16) | (a << 24);

    /// <summary><c>round(x / 255)</c> for <c>x</c> in 0..65025.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Div255(uint x)
    {
        x += 128;
        return (x + (x >> 8)) >> 8;
    }

    /// <summary><c>round(c · a / 255)</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Mul255(uint c, uint a) => Div255(c * a);

    /// <summary>Scales every channel of a premultiplied pixel by <paramref name="amount"/>/255.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Scale(uint pixel, uint amount) => amount switch
    {
        0 => 0,
        255 => pixel,
        _ => Pack(Mul255(pixel & 0xFF, amount), Mul255((pixel >> 8) & 0xFF, amount), Mul255((pixel >> 16) & 0xFF, amount), Mul255(pixel >> 24, amount)),
    };

    /// <summary>Premultiplied <paramref name="src"/> over <paramref name="dst"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Over(uint src, uint dst)
    {
        uint inv = 255 - (src >> 24);
        if (inv == 0)
        {
            return src;
        }
        if (inv == 255)
        {
            return dst;
        }
        return Pack(
            (src & 0xFF) + Mul255(dst & 0xFF, inv),
            ((src >> 8) & 0xFF) + Mul255((dst >> 8) & 0xFF, inv),
            ((src >> 16) & 0xFF) + Mul255((dst >> 16) & 0xFF, inv),
            (src >> 24) + Mul255(dst >> 24, inv));
    }

    /// <summary>
    /// <c>dst = color·mask over before</c>, per pixel: paints <paramref name="color"/> (premultiplied) at each pixel's
    /// coverage in <paramref name="mask"/> over the pixel as it was before the stroke.
    /// </summary>
    public static void PaintRow(ReadOnlySpan<uint> before, ReadOnlySpan<byte> mask, Span<uint> dst, uint color)
    {
        int n = dst.Length;
        if (before.Length < n || mask.Length < n)
        {
            throw new ArgumentException("Row spans differ in length.");
        }
        int i = 0;
        if (Vector128.IsHardwareAccelerated && n >= 4)
        {
            Vector128<byte> colorBytes = Vector128.Create(color).AsByte();
            Vector128<ushort> colorWide = Vector128.WidenLower(colorBytes);
            Vector128<byte> spread = Vector128.Create((byte)0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3);
            Vector128<ushort> alphaLanes = Vector128.Create((ushort)3, 3, 3, 3, 7, 7, 7, 7);
            Vector128<ushort> max = Vector128.Create((ushort)255);
            ref uint beforeRef = ref MemoryMarshal.GetReference(before);
            ref byte maskRef = ref MemoryMarshal.GetReference(mask);
            ref uint dstRef = ref MemoryMarshal.GetReference(dst);
            for (; i <= n - 4; i += 4)
            {
                uint maskWord = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref maskRef, i));
                Vector128<byte> under = Vector128.LoadUnsafe(ref Unsafe.As<uint, byte>(ref Unsafe.Add(ref beforeRef, i)));
                if (maskWord == 0)
                {
                    under.StoreUnsafe(ref Unsafe.As<uint, byte>(ref Unsafe.Add(ref dstRef, i)));
                    continue;
                }
                Vector128<byte> coverage = Vector128.Shuffle(Vector128.CreateScalar(maskWord).AsByte(), spread);
                Vector128<ushort> srcLo = Div255(colorWide * Vector128.WidenLower(coverage));
                Vector128<ushort> srcHi = Div255(colorWide * Vector128.WidenUpper(coverage));
                Vector128<ushort> invLo = max - Vector128.Shuffle(srcLo, alphaLanes);
                Vector128<ushort> invHi = max - Vector128.Shuffle(srcHi, alphaLanes);
                Vector128<ushort> outLo = srcLo + Div255(Vector128.WidenLower(under) * invLo);
                Vector128<ushort> outHi = srcHi + Div255(Vector128.WidenUpper(under) * invHi);
                Vector128.Narrow(outLo, outHi).StoreUnsafe(ref Unsafe.As<uint, byte>(ref Unsafe.Add(ref dstRef, i)));
            }
        }
        for (; i < n; i++)
        {
            dst[i] = mask[i] == 0 ? before[i] : Over(Scale(color, mask[i]), before[i]);
        }
    }

    /// <summary><c>dst = before · (1 − mask)</c>: erases to transparency at each pixel's coverage.</summary>
    public static void EraseRow(ReadOnlySpan<uint> before, ReadOnlySpan<byte> mask, Span<uint> dst)
    {
        int n = dst.Length;
        if (before.Length < n || mask.Length < n)
        {
            throw new ArgumentException("Row spans differ in length.");
        }
        int i = 0;
        if (Vector128.IsHardwareAccelerated && n >= 4)
        {
            Vector128<byte> spread = Vector128.Create((byte)0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3);
            Vector128<ushort> max = Vector128.Create((ushort)255);
            ref uint beforeRef = ref MemoryMarshal.GetReference(before);
            ref byte maskRef = ref MemoryMarshal.GetReference(mask);
            ref uint dstRef = ref MemoryMarshal.GetReference(dst);
            for (; i <= n - 4; i += 4)
            {
                uint maskWord = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref maskRef, i));
                Vector128<byte> under = Vector128.LoadUnsafe(ref Unsafe.As<uint, byte>(ref Unsafe.Add(ref beforeRef, i)));
                Vector128<byte> coverage = Vector128.Shuffle(Vector128.CreateScalar(maskWord).AsByte(), spread);
                Vector128<ushort> keepLo = max - Vector128.WidenLower(coverage);
                Vector128<ushort> keepHi = max - Vector128.WidenUpper(coverage);
                Vector128.Narrow(Div255(Vector128.WidenLower(under) * keepLo), Div255(Vector128.WidenUpper(under) * keepHi))
                    .StoreUnsafe(ref Unsafe.As<uint, byte>(ref Unsafe.Add(ref dstRef, i)));
            }
        }
        for (; i < n; i++)
        {
            dst[i] = Scale(before[i], 255u - mask[i]);
        }
    }

    /// <summary><c>dst = src over dst</c> for premultiplied rows.</summary>
    public static void OverRow(ReadOnlySpan<uint> src, Span<uint> dst)
    {
        int n = dst.Length;
        if (src.Length < n)
        {
            throw new ArgumentException("Row spans differ in length.");
        }
        int i = 0;
        if (Vector128.IsHardwareAccelerated && n >= 4)
        {
            Vector128<ushort> alphaLanes = Vector128.Create((ushort)3, 3, 3, 3, 7, 7, 7, 7);
            Vector128<ushort> max = Vector128.Create((ushort)255);
            ref uint srcRef = ref MemoryMarshal.GetReference(src);
            ref uint dstRef = ref MemoryMarshal.GetReference(dst);
            for (; i <= n - 4; i += 4)
            {
                Vector128<byte> top = Vector128.LoadUnsafe(ref Unsafe.As<uint, byte>(ref Unsafe.Add(ref srcRef, i)));
                Vector128<byte> under = Vector128.LoadUnsafe(ref Unsafe.As<uint, byte>(ref Unsafe.Add(ref dstRef, i)));
                Vector128<ushort> topLo = Vector128.WidenLower(top);
                Vector128<ushort> topHi = Vector128.WidenUpper(top);
                Vector128<ushort> outLo = topLo + Div255(Vector128.WidenLower(under) * (max - Vector128.Shuffle(topLo, alphaLanes)));
                Vector128<ushort> outHi = topHi + Div255(Vector128.WidenUpper(under) * (max - Vector128.Shuffle(topHi, alphaLanes)));
                Vector128.Narrow(outLo, outHi).StoreUnsafe(ref Unsafe.As<uint, byte>(ref Unsafe.Add(ref dstRef, i)));
            }
        }
        for (; i < n; i++)
        {
            dst[i] = Over(src[i], dst[i]);
        }
    }

    /// <summary>Premultiplied <paramref name="src"/> over an opaque pixel: an opaque result.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint OverOpaque(uint src, uint opaqueDst)
    {
        uint inv = 255 - (src >> 24);
        if (inv == 0)
        {
            return src;
        }
        return Pack(
            (src & 0xFF) + Mul255(opaqueDst & 0xFF, inv),
            ((src >> 8) & 0xFF) + Mul255((opaqueDst >> 8) & 0xFF, inv),
            ((src >> 16) & 0xFF) + Mul255((opaqueDst >> 16) & 0xFF, inv),
            255);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<ushort> Div255(Vector128<ushort> x)
    {
        x += Vector128.Create((ushort)128);
        return (x + Vector128.ShiftRightLogical(x, 8)) >>> 8;
    }
}
