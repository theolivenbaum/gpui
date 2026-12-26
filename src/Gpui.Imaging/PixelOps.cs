using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Gpui.Imaging;

/// <summary>SIMD pixel conversions shared by the decoders. All outputs are premultiplied BGRA8.</summary>
public static class PixelOps
{
    /// <summary>Rounds <c>x / 255</c> exactly for <c>x</c> in 0..65025.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte Div255(int x)
    {
        x += 128;
        return (byte)((x + (x >> 8)) >> 8);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint PackPremultiplied(byte r, byte g, byte b, byte a)
    {
        if (a == 255)
        {
            return 0xFF000000u | ((uint)r << 16) | ((uint)g << 8) | b;
        }
        return ((uint)a << 24) | ((uint)Div255(r * a) << 16) | ((uint)Div255(g * a) << 8) | Div255(b * a);
    }

    /// <summary>Premultiplies straight-alpha BGRA (or RGBA: the channel order doesn't matter) in place.</summary>
    public static void PremultiplyInPlace(Span<byte> pixels)
    {
        int i = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            var alphaIndex = Vector128.Create((byte)3, 3, 3, 0x80, 7, 7, 7, 0x80, 11, 11, 11, 0x80, 15, 15, 15, 0x80);
            var alphaLane = Vector128.Create(0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, (byte)255);
            var bias = Vector128.Create((ushort)128);
            ref byte p = ref MemoryMarshal.GetReference(pixels);
            for (; i <= pixels.Length - 16; i += 16)
            {
                var v = Vector128.LoadUnsafe(ref p, (nuint)i);
                // Opaque runs are common: skip them.
                if (Vector128.EqualsAll(v | ~alphaLane, Vector128<byte>.AllBitsSet))
                {
                    continue;
                }
                var a = Vector128.Shuffle(v, alphaIndex) | alphaLane;
                (Vector128<ushort> vl, Vector128<ushort> vh) = Vector128.Widen(v);
                (Vector128<ushort> al, Vector128<ushort> ah) = Vector128.Widen(a);
                var ml = (vl * al) + bias;
                var mh = (vh * ah) + bias;
                ml = Vector128.ShiftRightLogical(ml + Vector128.ShiftRightLogical(ml, 8), 8);
                mh = Vector128.ShiftRightLogical(mh + Vector128.ShiftRightLogical(mh, 8), 8);
                Vector128.Narrow(ml, mh).StoreUnsafe(ref p, (nuint)i);
            }
        }
        for (; i <= pixels.Length - 4; i += 4)
        {
            byte a = pixels[i + 3];
            if (a != 255)
            {
                pixels[i] = Div255(pixels[i] * a);
                pixels[i + 1] = Div255(pixels[i + 1] * a);
                pixels[i + 2] = Div255(pixels[i + 2] * a);
            }
        }
    }

    /// <summary>Swaps R and B of 4-byte pixels in place (RGBA ↔ BGRA).</summary>
    public static void SwapRedBlueInPlace(Span<byte> pixels)
    {
        int i = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            var index = Vector128.Create((byte)2, 1, 0, 3, 6, 5, 4, 7, 10, 9, 8, 11, 14, 13, 12, 15);
            ref byte p = ref MemoryMarshal.GetReference(pixels);
            for (; i <= pixels.Length - 16; i += 16)
            {
                Vector128.Shuffle(Vector128.LoadUnsafe(ref p, (nuint)i), index).StoreUnsafe(ref p, (nuint)i);
            }
        }
        for (; i <= pixels.Length - 4; i += 4)
        {
            (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
        }
    }

    /// <summary>Converts straight RGBA8 to premultiplied BGRA8.</summary>
    public static void RgbaToBgraPremultiplied(ReadOnlySpan<byte> rgba, Span<byte> bgra)
    {
        rgba.CopyTo(bgra);
        SwapRedBlueInPlace(bgra[..rgba.Length]);
        PremultiplyInPlace(bgra[..rgba.Length]);
    }

    /// <summary>Converts RGB8 to opaque BGRA8. <paramref name="bgra"/> holds <c>rgb.Length / 3</c> pixels.</summary>
    public static void RgbToBgra(ReadOnlySpan<byte> rgb, Span<byte> bgra)
    {
        int pixels = rgb.Length / 3;
        int i = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            // 4 pixels per step: 12 source bytes into 16. The load reads 16 bytes, so stop early.
            var index = Vector128.Create((byte)2, 1, 0, 0x80, 5, 4, 3, 0x80, 8, 7, 6, 0x80, 11, 10, 9, 0x80);
            var alpha = Vector128.Create(0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, (byte)255);
            ref byte s = ref MemoryMarshal.GetReference(rgb);
            ref byte d = ref MemoryMarshal.GetReference(bgra);
            for (; i + 6 <= pixels; i += 4)
            {
                var v = Vector128.LoadUnsafe(ref s, (nuint)(i * 3));
                (Vector128.Shuffle(v, index) | alpha).StoreUnsafe(ref d, (nuint)(i * 4));
            }
        }
        for (; i < pixels; i++)
        {
            bgra[(i * 4) + 0] = rgb[(i * 3) + 2];
            bgra[(i * 4) + 1] = rgb[(i * 3) + 1];
            bgra[(i * 4) + 2] = rgb[(i * 3) + 0];
            bgra[(i * 4) + 3] = 255;
        }
    }

    /// <summary>Converts 8-bit gray to opaque BGRA8.</summary>
    public static void GrayToBgra(ReadOnlySpan<byte> gray, Span<byte> bgra)
    {
        Span<uint> dst = MemoryMarshal.Cast<byte, uint>(bgra);
        for (int i = 0; i < gray.Length; i++)
        {
            dst[i] = 0xFF000000u | (gray[i] * 0x010101u);
        }
    }

    /// <summary>Applies an EXIF orientation (1–8) to BGRA pixels, returning the new size and buffer.</summary>
    public static byte[] ApplyOrientation(byte[] pixels, ref int width, ref int height, int orientation)
    {
        if (orientation is < 2 or > 8)
        {
            return pixels;
        }
        int w = width, h = height;
        bool transpose = orientation >= 5;
        int nw = transpose ? h : w;
        int nh = transpose ? w : h;
        var result = new byte[pixels.Length];
        ReadOnlySpan<uint> src = MemoryMarshal.Cast<byte, uint>(pixels);
        Span<uint> dst = MemoryMarshal.Cast<byte, uint>(result);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                // Destination of source pixel (x, y) per the EXIF definitions.
                (int dx, int dy) = orientation switch
                {
                    2 => (w - 1 - x, y),
                    3 => (w - 1 - x, h - 1 - y),
                    4 => (x, h - 1 - y),
                    5 => (y, x),
                    6 => (h - 1 - y, x),
                    7 => (h - 1 - y, w - 1 - x),
                    _ => (y, w - 1 - x), // 8
                };
                dst[(dy * nw) + dx] = src[(y * w) + x];
            }
        }
        width = nw;
        height = nh;
        return result;
    }
}
