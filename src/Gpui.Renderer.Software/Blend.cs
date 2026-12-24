using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Gpui.Renderer.Software;

/// <summary>A straight-alpha color in [0, 1] floats, as the shaders compute.</summary>
internal readonly record struct ColorF(float R, float G, float B, float A)
{
    public static ColorF From(Hsla color)
    {
        Rgba rgba = color.ToRgba();
        return new(rgba.R, rgba.G, rgba.B, rgba.A);
    }

    public static ColorF Lerp(ColorF a, ColorF b, float t) =>
        new(a.R + ((b.R - a.R) * t), a.G + ((b.G - a.G) * t), a.B + ((b.B - a.B) * t), a.A + ((b.A - a.A) * t));

    /// <summary>Interpolates premultiplied (CSS gradients, border side seams) and returns straight alpha.</summary>
    public static ColorF LerpPremultiplied(ColorF a, ColorF b, float t)
    {
        float aa = a.A * (1f - t), ba = b.A * t;
        float alpha = aa + ba;
        if (alpha <= 0f)
        {
            return default;
        }
        float inv = 1f / alpha;
        return new(((a.R * aa) + (b.R * ba)) * inv, ((a.G * aa) + (b.G * ba)) * inv, ((a.B * aa) + (b.B * ba)) * inv, alpha);
    }

    /// <summary>Premultiplied BGRA with the alpha scaled by <paramref name="coverage"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint ToPremultiplied(float coverage)
    {
        float a = Math.Clamp(A * coverage, 0f, 1f);
        uint ai = (uint)((a * 255f) + 0.5f);
        uint r = (uint)((Math.Clamp(R, 0f, 1f) * a * 255f) + 0.5f);
        uint g = (uint)((Math.Clamp(G, 0f, 1f) * a * 255f) + 0.5f);
        uint b = (uint)((Math.Clamp(B, 0f, 1f) * a * 255f) + 0.5f);
        return (ai << 24) | (r << 16) | (g << 8) | b;
    }
}

/// <summary>Source-over compositing of premultiplied BGRA pixels.</summary>
internal static class Blend
{
    /// <summary>dst = src + dst × (1 − src.a), all premultiplied.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Over(uint src, uint dst)
    {
        uint sa = src >> 24;
        if (sa == 255)
        {
            return src;
        }
        if (sa == 0)
        {
            return dst;
        }
        uint inv = 255 - sa;
        // Two channels at a time in 16-bit lanes.
        uint rb = ((dst & 0x00FF00FF) * inv) + 0x00800080;
        rb = ((rb + ((rb >> 8) & 0x00FF00FF)) >> 8) & 0x00FF00FF;
        uint ag = (((dst >> 8) & 0x00FF00FF) * inv) + 0x00800080;
        ag = (ag + ((ag >> 8) & 0x00FF00FF)) & 0xFF00FF00;
        return src + rb + ag;
    }

    /// <summary>Composites a constant premultiplied color over a row, using SIMD when available.</summary>
    public static void OverRow(Span<uint> row, uint src)
    {
        uint sa = src >> 24;
        if (sa == 0)
        {
            return;
        }
        if (sa == 255)
        {
            row.Fill(src);
            return;
        }
        int i = 0;
        if (Vector128.IsHardwareAccelerated && row.Length >= 4)
        {
            // Widen bytes to 16-bit, multiply by (255 - sa), divide by 255 with rounding, add src.
            Vector128<byte> srcVec = Vector128.Create(src).AsByte();
            Vector128<ushort> inv = Vector128.Create((ushort)(255 - sa));
            Vector128<ushort> half = Vector128.Create((ushort)128);
            ref uint start = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(row);
            for (; i <= row.Length - 4; i += 4)
            {
                Vector128<byte> dst = Vector128.LoadUnsafe(ref Unsafe.Add(ref start, i)).AsByte();
                (Vector128<ushort> lo, Vector128<ushort> hi) = Vector128.Widen(dst);
                lo = (lo * inv) + half;
                hi = (hi * inv) + half;
                lo = (lo + (lo >> 8)) >> 8;
                hi = (hi + (hi >> 8)) >> 8;
                Vector128<byte> scaled = Vector128.Narrow(lo, hi);
                (scaled + srcVec).AsUInt32().StoreUnsafe(ref Unsafe.Add(ref start, i));
            }
        }
        for (; i < row.Length; i++)
        {
            row[i] = Over(src, row[i]);
        }
    }

    /// <summary>
    /// Composites a constant straight color with per-pixel 8-bit coverage over a row. The SIMD
    /// path evaluates <see cref="ColorF.ToPremultiplied"/> and <see cref="Over"/> with the same
    /// float and integer operations, four pixels at a time, so it is bit-identical to the scalar one.
    /// </summary>
    public static void OverRowWithCoverage(Span<uint> row, ReadOnlySpan<byte> coverage, ColorF color)
    {
        int i = 0;
        if (Vector128.IsHardwareAccelerated && row.Length >= 4)
        {
            i = OverRowWithCoverageSimd(row, coverage, color);
        }
        OverRowWithCoverageScalar(row[i..], coverage[i..], color);
    }

    internal static void OverRowWithCoverageScalar(Span<uint> row, ReadOnlySpan<byte> coverage, ColorF color)
    {
        uint full = color.ToPremultiplied(1f);
        for (int i = 0; i < row.Length; i++)
        {
            byte c = coverage[i];
            if (c == 0)
            {
                continue;
            }
            row[i] = c == 255 ? Over(full, row[i]) : Over(color.ToPremultiplied(c / 255f), row[i]);
        }
    }

    /// <summary>Blends whole groups of four pixels; returns how many pixels it did.</summary>
    private static int OverRowWithCoverageSimd(Span<uint> row, ReadOnlySpan<byte> coverage, ColorF color)
    {
        Vector128<float> alpha = Vector128.Create(color.A);
        Vector128<float> r = Vector128.Create(Math.Clamp(color.R, 0f, 1f));
        Vector128<float> g = Vector128.Create(Math.Clamp(color.G, 0f, 1f));
        Vector128<float> b = Vector128.Create(Math.Clamp(color.B, 0f, 1f));
        Vector128<float> zero = Vector128<float>.Zero, one = Vector128<float>.One;
        Vector128<float> k255 = Vector128.Create(255f), half = Vector128.Create(0.5f);
        Vector128<uint> lowMask = Vector128.Create(0x00FF00FFu), highMask = Vector128.Create(0xFF00FF00u);
        Vector128<uint> round = Vector128.Create(0x00800080u), c255 = Vector128.Create(255u);
        ref uint dstRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(row);
        ref byte covRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(coverage);
        int i = 0;
        for (; i <= row.Length - 4; i += 4)
        {
            uint packed = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref covRef, i));
            if (packed == 0)
            {
                continue;
            }
            Vector128<uint> c = Vector128.Create(packed & 0xFF, (packed >> 8) & 0xFF, (packed >> 16) & 0xFF, packed >> 24);
            // ColorF.ToPremultiplied(c / 255f), lane-wise.
            Vector128<float> a = Vector128.Min(Vector128.Max(alpha * (Vector128.ConvertToSingle(c.AsInt32()) / k255), zero), one);
            Vector128<uint> ai = Vector128.ConvertToUInt32((a * k255) + half);
            Vector128<uint> ri = Vector128.ConvertToUInt32((r * a * k255) + half);
            Vector128<uint> gi = Vector128.ConvertToUInt32((g * a * k255) + half);
            Vector128<uint> bi = Vector128.ConvertToUInt32((b * a * k255) + half);
            Vector128<uint> src = (ai << 24) | (ri << 16) | (gi << 8) | bi;
            // Over(src, dst), lane-wise: alpha 255 and 0 need no branch (inv 0 keeps src, src 0 keeps dst).
            Vector128<uint> dst = Vector128.LoadUnsafe(ref Unsafe.Add(ref dstRef, i));
            Vector128<uint> inv = c255 - (src >> 24);
            Vector128<uint> rb = ((dst & lowMask) * inv) + round;
            rb = ((rb + ((rb >> 8) & lowMask)) >> 8) & lowMask;
            Vector128<uint> ag = (((dst >> 8) & lowMask) * inv) + round;
            ag = (ag + ((ag >> 8) & lowMask)) & highMask;
            Vector128<uint> blended = src + rb + ag;
            // Pixels with zero coverage are left untouched, as the scalar loop skips them.
            Vector128.ConditionalSelect(Vector128.Equals(c, Vector128<uint>.Zero), dst, blended).StoreUnsafe(ref Unsafe.Add(ref dstRef, i));
        }
        return i;
    }

    /// <summary>Converts accumulated signed area to 8-bit coverage with SIMD.</summary>
    public static void AccumulationToCoverage(ReadOnlySpan<float> accumulation, Span<byte> coverage, bool evenOdd)
    {
        float acc = 0;
        for (int i = 0; i < accumulation.Length; i++)
        {
            acc += accumulation[i];
            float a = MathF.Abs(acc);
            if (evenOdd)
            {
                a %= 2f;
                if (a > 1f)
                {
                    a = 2f - a;
                }
            }
            coverage[i] = (byte)(Math.Min(a, 1f) * 255f + 0.5f);
        }
    }
}
