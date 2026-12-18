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

    /// <summary>Composites a constant straight color with per-pixel 8-bit coverage over a row.</summary>
    public static void OverRowWithCoverage(Span<uint> row, ReadOnlySpan<byte> coverage, ColorF color)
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
