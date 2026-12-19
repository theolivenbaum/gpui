using System.Buffers;

namespace Gpui.Svg.Filters;

/// <summary>Premultiplied RGBA8 pixels placed at <see cref="Rect"/>; pixels outside it are transparent black.</summary>
internal sealed class PixelImage : IDisposable
{
    public IntRect Rect { get; }

    public byte[] Data { get; }

    public int Stride => Rect.Width * 4;

    public PixelImage(IntRect rect)
    {
        Rect = rect.IsEmpty ? default : rect;
        int length = Rect.Width * Rect.Height * 4;
        Data = length == 0 ? [] : ArrayPool<byte>.Shared.Rent(length);
        Array.Clear(Data, 0, length);
    }

    public int Index(int x, int y) => ((y - Rect.Y0) * Stride) + ((x - Rect.X0) * 4);

    /// <summary>The pixel at (x, y) as RGBA bytes, or transparent black outside.</summary>
    public (byte R, byte G, byte B, byte A) Get(int x, int y)
    {
        if (!Rect.Contains(x, y))
        {
            return default;
        }
        int i = Index(x, y);
        return (Data[i], Data[i + 1], Data[i + 2], Data[i + 3]);
    }

    public void Set(int x, int y, byte r, byte g, byte b, byte a)
    {
        int i = Index(x, y);
        Data[i] = r;
        Data[i + 1] = g;
        Data[i + 2] = b;
        Data[i + 3] = a;
    }

    public void Dispose()
    {
        if (Data.Length > 0)
        {
            ArrayPool<byte>.Shared.Return(Data);
        }
    }
}

/// <summary>
/// Scalar ports of the filtra_kernels 0.1.1 kernels. Each produces the same bytes as the SIMD
/// original: integer kernels use the same 16-bit arithmetic, float kernels the same operation
/// order with fused multiply-adds where the original has <c>mul_add</c>.
/// </summary>
internal static class FilterKernels
{
    // SIMD max/min semantics (maxps/minps): the second operand wins when either is NaN.
    internal static float Max(float a, float b) => a > b ? a : b;

    internal static float Min(float a, float b) => a < b ? a : b;

    internal static float Fma(float a, float b, float c) => MathF.FusedMultiplyAdd(a, b, c);

    internal static int Div255(int x)
    {
        x += 128;
        return (x + (x >> 8)) >> 8;
    }

    /// <summary>fearless_simd's round: half away from zero via a truncation.</summary>
    internal static float RoundSimd(float a) => MathF.Truncate(a + MathF.CopySign(0.49999997f, a));

    /// <summary><c>_mm256_cvttps_epi32</c>: truncation, 0x80000000 when out of range.</summary>
    internal static int CvtTrunc(float v) => float.IsNaN(v) || v >= 2147483648f || v < -2147483648f ? int.MinValue : (int)v;

    internal static byte Pack(float v) => (byte)CvtTrunc(v + 0.5f);

    internal static (float R, float G, float B, float A) Unpremultiply(float r, float g, float b, float a)
    {
        float scale = 1f / Max(a, 1);
        return (r * scale, g * scale, b * scale, a * (1f / 255));
    }

    internal static (float R, float G, float B, float A) Premultiply(float r, float g, float b, float a)
    {
        float alpha = Min(Max(a, 0), 1) * 255;
        return (Min(Max(r, 0), 1) * alpha, Min(Max(g, 0), 1) * alpha, Min(Max(b, 0), 1) * alpha, alpha);
    }

    private static void PackInto(PixelImage dst, int x, int y, (float R, float G, float B, float A) c) =>
        dst.Set(x, y, Pack(c.R), Pack(c.G), Pack(c.B), Pack(c.A));

    public static void Flood(PixelImage dst, byte r, byte g, byte b, byte a)
    {
        IntRect rect = dst.Rect;
        for (int y = rect.Y0; y < rect.Y1; y++)
        {
            for (int x = rect.X0; x < rect.X1; x++)
            {
                dst.Set(x, y, r, g, b, a);
            }
        }
    }

    public static void Alpha(PixelImage src, PixelImage dst)
    {
        IntRect rect = dst.Rect;
        for (int y = rect.Y0; y < rect.Y1; y++)
        {
            for (int x = rect.X0; x < rect.X1; x++)
            {
                dst.Set(x, y, 0, 0, 0, src.Get(x, y).A);
            }
        }
    }

    public static void Offset(PixelImage src, PixelImage dst, long dx, long dy)
    {
        IntRect rect = dst.Rect;
        for (int y = rect.Y0; y < rect.Y1; y++)
        {
            long sy = y - dy;
            for (int x = rect.X0; x < rect.X1; x++)
            {
                long sx = x - dx;
                var p = sx is >= int.MinValue and <= int.MaxValue && sy is >= int.MinValue and <= int.MaxValue ? src.Get((int)sx, (int)sy) : default;
                dst.Set(x, y, p.R, p.G, p.B, p.A);
            }
        }
    }

    private static byte[]? s_toLinear, s_toSrgb;

    // One exact result for every combination of alpha and premultiplied color value.
    private static byte[] ConversionTable(bool toLinear)
    {
        ref byte[]? cache = ref toLinear ? ref s_toLinear : ref s_toSrgb;
        if (cache is { } table)
        {
            return table;
        }
        table = new byte[256 * 256];
        for (int alpha = 1; alpha < 256; alpha++)
        {
            float a = alpha;
            for (int color = 0; color < 256; color++)
            {
                if (color >= alpha)
                {
                    table[(alpha * 256) + color] = (byte)alpha;
                    continue;
                }
                float c = color / a;
                float converted = toLinear ? FilterPlan.SrgbToLinear(c) : LinearToSrgb(c);
                table[(alpha * 256) + color] = SatU8((converted * a) + 0.5f);
            }
        }
        cache = table;
        return table;
    }

    private static byte SatU8(float v) => float.IsNaN(v) || v <= 0 ? (byte)0 : v >= 255 ? (byte)255 : (byte)v;

    private static float LinearToSrgb(float c) => c <= 0.0031308f ? c * 12.92f : (1.055f * MathF.Pow(c, 1 / 2.4f)) - 0.055f;

    public static void Convert(PixelImage src, PixelImage dst, ColorSpace from, ColorSpace to)
    {
        byte[]? table = from != to ? ConversionTable(to == ColorSpace.LinearRgb) : null;
        IntRect rect = dst.Rect;
        for (int y = rect.Y0; y < rect.Y1; y++)
        {
            for (int x = rect.X0; x < rect.X1; x++)
            {
                var p = src.Get(x, y);
                if (table is null)
                {
                    dst.Set(x, y, p.R, p.G, p.B, p.A);
                }
                else
                {
                    int row = p.A * 256;
                    dst.Set(x, y, table[row + p.R], table[row + p.G], table[row + p.B], p.A);
                }
            }
        }
    }

    public static void Tile(PixelImage src, PixelImage dst, IntRect cell)
    {
        IntRect rect = dst.Rect;
        if (cell.IsEmpty)
        {
            Flood(dst, 0, 0, 0, 0);
            return;
        }
        static int Wrap(int x, int start, int len) => (int)(start + (((long)x - start) % len + len) % len);
        for (int y = rect.Y0; y < rect.Y1; y++)
        {
            int sy = Wrap(y, cell.Y0, cell.Height);
            for (int x = rect.X0; x < rect.X1; x++)
            {
                var p = src.Get(Wrap(x, cell.X0, cell.Width), sy);
                dst.Set(x, y, p.R, p.G, p.B, p.A);
            }
        }
    }

    public static void Merge(PixelImage[] inputs, PixelImage dst)
    {
        IntRect rect = dst.Rect;
        for (int y = rect.Y0; y < rect.Y1; y++)
        {
            for (int x = rect.X0; x < rect.X1; x++)
            {
                int r = 0, g = 0, b = 0, a = 0;
                bool any = false;
                foreach (PixelImage input in inputs)
                {
                    if (!input.Rect.Contains(x, y))
                    {
                        continue;
                    }
                    var p = input.Get(x, y);
                    if (!any)
                    {
                        (r, g, b, a) = (p.R, p.G, p.B, p.A);
                        any = true;
                        continue;
                    }
                    int k = 255 - p.A;
                    r = p.R + Div255(r * k);
                    g = p.G + Div255(g * k);
                    b = p.B + Div255(b * k);
                    a = p.A + Div255(a * k);
                }
                dst.Set(x, y, (byte)r, (byte)g, (byte)b, (byte)a);
            }
        }
    }

    public static void Composite(PixelImage src, PixelImage backdrop, PixelImage dst, CompositePrimitive op)
    {
        IntRect rect = dst.Rect;
        float k1 = op.K1 / 255f, k2 = op.K2, k3 = op.K3, k4 = op.K4 * 255f;
        float Formula(float i1, float i2) => Fma(k1 * i1, i2, Fma(k2, i1, Fma(k3, i2, k4)));
        for (int y = rect.Y0; y < rect.Y1; y++)
        {
            for (int x = rect.X0; x < rect.X1; x++)
            {
                var s = src.Get(x, y);
                var b = backdrop.Get(x, y);
                switch (op.Operator)
                {
                    case CompositeOperator.Lighter:
                        dst.Set(x, y, (byte)Math.Min(255, s.R + b.R), (byte)Math.Min(255, s.G + b.G), (byte)Math.Min(255, s.B + b.B), (byte)Math.Min(255, s.A + b.A));
                        break;
                    case CompositeOperator.Arithmetic:
                    {
                        float alpha = Min(Max(Formula(s.A, b.A), 0), 255);
                        float C(float i1, float i2) => Min(Max(Formula(i1, i2), 0), alpha);
                        dst.Set(x, y, Pack(C(s.R, b.R)), Pack(C(s.G, b.G)), Pack(C(s.B, b.B)), Pack(alpha));
                        break;
                    }
                    case CompositeOperator.Over or CompositeOperator.In or CompositeOperator.Out or CompositeOperator.Atop or CompositeOperator.Xor:
                    {
                        int sa = s.A, ba = b.A;
                        int P(int cs, int cb) => op.Operator switch
                        {
                            CompositeOperator.In => Div255(cs * ba),
                            CompositeOperator.Out => Div255(cs * (255 - ba)),
                            CompositeOperator.Atop => Div255((cs * ba) + (cb * (255 - sa))),
                            CompositeOperator.Xor => Div255((cs * (255 - ba)) + (cb * (255 - sa))),
                            CompositeOperator.Over or CompositeOperator.Lighter or CompositeOperator.Arithmetic => cs + Div255(cb * (255 - sa)),
                        };
                        dst.Set(x, y, Clamp8(P(s.R, b.R)), Clamp8(P(s.G, b.G)), Clamp8(P(s.B, b.B)), Clamp8(P(s.A, b.A)));
                        break;
                    }
                }
            }
        }
    }

    private static byte Clamp8(int v) => (byte)Math.Clamp(v, 0, 255);

    public static void ColorMatrix(PixelImage src, PixelImage dst, float[] m)
    {
        IntRect rect = dst.Rect;
        float T(int channel, float r, float g, float b, float a)
        {
            int o = channel * 5;
            return Fma(m[o], r, Fma(m[o + 1], g, Fma(m[o + 2], b, Fma(m[o + 3], a, m[o + 4]))));
        }
        for (int y = rect.Y0; y < rect.Y1; y++)
        {
            for (int x = rect.X0; x < rect.X1; x++)
            {
                var p = src.Get(x, y);
                (float r, float g, float b, float a) = Unpremultiply(p.R, p.G, p.B, p.A);
                PackInto(dst, x, y, Premultiply(T(0, r, g, b, a), T(1, r, g, b, a), T(2, r, g, b, a), T(3, r, g, b, a)));
            }
        }
    }

    public static void ComponentTransfer(PixelImage src, PixelImage dst, float[][] functions)
    {
        IntRect rect = dst.Rect;
        static float Remap(float value, float alpha, float[] regions)
        {
            float count = regions.Length / 2;
            // A quotient of whole numbers is exact on a region boundary.
            float position = value * count / alpha;
            float region = MathF.Floor(Min(position, count - 1));
            int index = CvtTrunc(region);
            float start = regions[2 * index], end = regions[(2 * index) + 1];
            if (regions.Length == 2)
            {
                (start, end) = (regions[0], regions[1]);
            }
            return Fma(position - region, end - start, start);
        }
        for (int y = rect.Y0; y < rect.Y1; y++)
        {
            for (int x = rect.X0; x < rect.X1; x++)
            {
                var p = src.Get(x, y);
                float divisor = Max(p.A, 1);
                PackInto(dst, x, y, Premultiply(Remap(p.R, divisor, functions[0]), Remap(p.G, divisor, functions[1]), Remap(p.B, divisor, functions[2]),
                    Remap(p.A, 255, functions[3])));
            }
        }
    }

    public static void DisplacementMap(PixelImage src, PixelImage map, PixelImage dst, float scaleX, float scaleY, ColorChannel channelX, ColorChannel channelY)
    {
        // An infinite scale would make a channel of one half displace by NaN.
        scaleX = Math.Clamp(scaleX, -float.MaxValue, float.MaxValue);
        scaleY = Math.Clamp(scaleY, -float.MaxValue, float.MaxValue);
        IntRect rect = dst.Rect;
        Span<float> channels = stackalloc float[4];
        for (int y = rect.Y0; y < rect.Y1; y++)
        {
            for (int x = rect.X0; x < rect.X1; x++)
            {
                var m = map.Get(x, y);
                (channels[0], channels[1], channels[2], channels[3]) = Unpremultiply(m.R, m.G, m.B, m.A);
                // Rounding half away from zero treats both directions alike.
                int sx = CvtTrunc(RoundSimd(scaleX * (channels[(int)channelX] - 0.5f)) + x);
                int sy = CvtTrunc(RoundSimd(scaleY * (channels[(int)channelY] - 0.5f)) + y);
                var p = src.Get(sx, sy);
                dst.Set(x, y, p.R, p.G, p.B, p.A);
            }
        }
    }

    public static void Morphology(PixelImage src, PixelImage dst, bool dilate, int rx, int ry)
    {
        IntRect rect = dst.Rect;
        if (rect.IsEmpty)
        {
            return;
        }
        // Separable minimum/maximum over the window; pixels outside the source are transparent.
        long cx0 = (long)rect.X0 - rx, cx1 = (long)rect.X1 + rx;
        cx0 = Math.Max(cx0, src.Rect.X0);
        cx1 = Math.Max(Math.Min(cx1, src.Rect.X1), cx0);
        var columns = new PixelImage(new IntRect((int)cx0, rect.Y0, (int)cx1, rect.Y1));
        try
        {
            byte init = dilate ? (byte)0 : (byte)255;
            Span<byte> acc = stackalloc byte[4];
            for (int y = rect.Y0; y < rect.Y1; y++)
            {
                for (int x = (int)cx0; x < (int)cx1; x++)
                {
                    acc.Fill(init);
                    for (long sy = (long)y - ry; sy <= (long)y + ry; sy++)
                    {
                        var p = sy is >= int.MinValue and <= int.MaxValue ? src.Get(x, (int)sy) : default;
                        Accumulate(acc, p, dilate);
                    }
                    columns.Set(x, y, acc[0], acc[1], acc[2], acc[3]);
                }
            }
            for (int y = rect.Y0; y < rect.Y1; y++)
            {
                for (int x = rect.X0; x < rect.X1; x++)
                {
                    acc.Fill(init);
                    for (long sx = (long)x - rx; sx <= (long)x + rx; sx++)
                    {
                        var p = sx is >= int.MinValue and <= int.MaxValue ? columns.Get((int)sx, y) : default;
                        Accumulate(acc, p, dilate);
                    }
                    dst.Set(x, y, acc[0], acc[1], acc[2], acc[3]);
                }
            }
        }
        finally
        {
            columns.Dispose();
        }
    }

    private static void Accumulate(Span<byte> acc, (byte R, byte G, byte B, byte A) p, bool dilate)
    {
        if (dilate)
        {
            acc[0] = Math.Max(acc[0], p.R);
            acc[1] = Math.Max(acc[1], p.G);
            acc[2] = Math.Max(acc[2], p.B);
            acc[3] = Math.Max(acc[3], p.A);
        }
        else
        {
            acc[0] = Math.Min(acc[0], p.R);
            acc[1] = Math.Min(acc[1], p.G);
            acc[2] = Math.Min(acc[2], p.B);
            acc[3] = Math.Min(acc[3], p.A);
        }
    }

    public static void Blend(PixelImage src, PixelImage backdrop, PixelImage dst, FilterBlendMode mode, bool composite)
    {
        IntRect rect = dst.Rect;
        bool isFloat = mode is FilterBlendMode.ColorDodge or FilterBlendMode.ColorBurn or FilterBlendMode.SoftLight or FilterBlendMode.Hue
            or FilterBlendMode.Saturation or FilterBlendMode.Color or FilterBlendMode.Luminosity;
        int backdropMask = composite ? -1 : 0;
        for (int y = rect.Y0; y < rect.Y1; y++)
        {
            for (int x = rect.X0; x < rect.X1; x++)
            {
                var s = src.Get(x, y);
                var b = backdrop.Get(x, y);
                if (isFloat)
                {
                    BlendFloat(dst, x, y, mode, composite, s, b);
                    continue;
                }
                int sa = s.A, ba = b.A;
                int Blended(int cs, int cb, int mixed) => Div255(((cs * (255 - ba)) + mixed + ((cb * (255 - sa)) & backdropMask)) & 0xFFFF);
                int C(int cs, int cb) => Blended(cs, cb, IntegerMixed(mode, cs, sa, cb, ba));
                dst.Set(x, y, Clamp8(C(s.R, b.R)), Clamp8(C(s.G, b.G)), Clamp8(C(s.B, b.B)), Clamp8(Blended(sa, ba, sa * ba)));
            }
        }
    }

    private static int IntegerMixed(FilterBlendMode mode, int cs, int sa, int cb, int ba)
    {
        int r = mode switch
        {
            FilterBlendMode.Multiply => cs * cb,
            FilterBlendMode.Screen => (cs * ba) + (cb * sa) - (cs * cb),
            FilterBlendMode.Overlay => MixedHardLight(cb, ba, cs, sa),
            FilterBlendMode.Darken => Math.Min(cs * ba, cb * sa),
            FilterBlendMode.Lighten => Math.Max(cs * ba, cb * sa),
            FilterBlendMode.HardLight => MixedHardLight(cs, sa, cb, ba),
            FilterBlendMode.Difference => Math.Abs((cs * ba) - (cb * sa)),
            FilterBlendMode.Exclusion => (cs * ba) + (cb * sa) - ((cs * cb) << 1),
            FilterBlendMode.Normal or FilterBlendMode.ColorDodge or FilterBlendMode.ColorBurn or FilterBlendMode.SoftLight or FilterBlendMode.Hue
                or FilterBlendMode.Saturation or FilterBlendMode.Color or FilterBlendMode.Luminosity => cs * ba,
        };
        return r & 0xFFFF;
    }

    /// <summary>αs·αb·HardLight(Cb, Cs) in units of 255², in 16-bit arithmetic.</summary>
    private static int MixedHardLight(int cs, int sa, int cb, int ba)
    {
        int multiply = ((cs * cb) << 1) & 0xFFFF;
        int screen = ((sa * ba) - ((((ba - cb) & 0xFFFF) * ((sa - cs) & 0xFFFF)) << 1)) & 0xFFFF;
        return (cs << 1) <= sa ? multiply : screen;
    }

    private static void BlendFloat(PixelImage dst, int x, int y, FilterBlendMode mode, bool composite, (byte R, byte G, byte B, byte A) sp, (byte R, byte G, byte B, byte A) bp)
    {
        float[] s = [sp.R, sp.G, sp.B, sp.A];
        float[] b = [bp.R, bp.G, bp.B, bp.A];
        float[] mixed = FloatMixed(mode, s, b);
        float both = s[3] * b[3];
        float source = 255f - b[3];
        float backdrop = (255f - s[3]) * (composite ? 1f : 0f);
        float Channel(int i) => Fma(s[i], source, Fma(b[i], backdrop, Min(Max(mixed[i], 0), both))) * (1f / 255);
        dst.Set(x, y, Pack(Channel(0)), Pack(Channel(1)), Pack(Channel(2)), Pack(Fma(b[3] * backdrop, 1f / 255, s[3])));
    }

    private static float[] FloatMixed(FilterBlendMode mode, float[] s, float[] b)
    {
        switch (mode)
        {
            case FilterBlendMode.ColorDodge:
                return [Dodge(s[0], s[3], b[0], b[3]), Dodge(s[1], s[3], b[1], b[3]), Dodge(s[2], s[3], b[2], b[3])];
            case FilterBlendMode.ColorBurn:
                return [Burn(s[0], s[3], b[0], b[3]), Burn(s[1], s[3], b[1], b[3]), Burn(s[2], s[3], b[2], b[3])];
            case FilterBlendMode.SoftLight:
            {
                float both = s[3] * b[3];
                var su = Unpremultiply(s[0], s[1], s[2], s[3]);
                var bu = Unpremultiply(b[0], b[1], b[2], b[3]);
                return [Soft(su.R, bu.R) * both, Soft(su.G, bu.G) * both, Soft(su.B, bu.B) * both];
            }
            case FilterBlendMode.Hue or FilterBlendMode.Saturation or FilterBlendMode.Color or FilterBlendMode.Luminosity:
            {
                float[] ss = [s[0] * b[3], s[1] * b[3], s[2] * b[3]];
                float[] bs = [b[0] * s[3], b[1] * s[3], b[2] * s[3]];
                float bound = s[3] * b[3];
                return mode switch
                {
                    FilterBlendMode.Hue => SetLum(SetSat(ss, Sat(bs)), Lum(bs), bound),
                    FilterBlendMode.Saturation => SetLum(SetSat(bs, Sat(ss)), Lum(bs), bound),
                    FilterBlendMode.Color => SetLum(ss, Lum(bs), bound),
                    _ => SetLum(bs, Lum(ss), bound),
                };
            }
            default:
                throw new InvalidOperationException();
        }
    }

    private static float Dodge(float cs, float sa, float cb, float ba)
    {
        float both = sa * ba;
        float mixed = cs >= sa ? both : Min(cb * sa * sa / (sa - cs), both);
        return cb <= 0 ? 0 : mixed;
    }

    private static float Burn(float cs, float sa, float cb, float ba)
    {
        float both = sa * ba;
        if (cb >= ba)
        {
            return both;
        }
        return cs <= 0 ? 0 : both - Min((ba - cb) * sa * sa / cs, both);
    }

    private static float Soft(float s, float b)
    {
        float d = b <= 0.25f ? Fma(Fma(b, 16, -12), b, 4) * b : MathF.Sqrt(b);
        float darken = b - ((1f - (2f * s)) * b * (1f - b));
        float lighten = Fma((2f * s) - 1f, d - b, b);
        return s <= 0.5f ? darken : lighten;
    }

    private static float Lum(float[] c) => Fma(c[0], 0.3f, Fma(c[1], 0.59f, c[2] * 0.11f));

    private static float Sat(float[] c) => Max(Max(c[0], c[1]), c[2]) - Min(Min(c[0], c[1]), c[2]);

    private static float[] SetLum(float[] color, float l, float bound)
    {
        float d = l - Lum(color);
        float r = color[0] + d, g = color[1] + d, b = color[2] + d;
        float n = Min(Min(r, g), b), x = Max(Max(r, g), b);
        float scale = (n < 0 ? l / (l - n) : 1f) * (x > bound ? (bound - l) / (x - l) : 1f);
        return [Fma(r - l, scale, l), Fma(g - l, scale, l), Fma(b - l, scale, l)];
    }

    private static float[] SetSat(float[] color, float s)
    {
        float n = Min(Min(color[0], color[1]), color[2]), x = Max(Max(color[0], color[1]), color[2]);
        if (!(x > n))
        {
            return [0, 0, 0];
        }
        float scale = s / (x - n);
        return [(color[0] - n) * scale, (color[1] - n) * scale, (color[2] - n) * scale];
    }

    public static void ConvolveMatrix(PixelImage src, PixelImage dst, Convolution convolution)
    {
        IntRect rect = dst.Rect;
        if (rect.IsEmpty)
        {
            return;
        }
        int columns = convolution.Columns, rows = convolution.Rows;
        int width = rect.Width, height = rect.Height;
        int extended = width + columns - 1;
        int targetX = convolution.TargetX;
        bool preserveAlpha = convolution.PreserveAlpha;
        int channels = preserveAlpha ? 3 : 4;
        float bias = convolution.Bias;
        // The planes of every extended input row: index = (row * 4 + channel) * extended + column.
        var cache = new Dictionary<int, float[]>();
        float[] Plane(int? inputRow)
        {
            int key = inputRow ?? -1;
            if (cache.TryGetValue(key, out float[]? plane))
            {
                return plane;
            }
            plane = new float[4 * extended];
            cache[key] = plane;
            if (inputRow is not { } row)
            {
                return plane;
            }
            int y = rect.Y0 + row;
            for (int i = 0; i < width; i++)
            {
                var p = src.Get(rect.X0 + i, y);
                (float r, float g, float b, float a) = preserveAlpha
                    ? Unpremultiply(p.R, p.G, p.B, p.A)
                    : (p.R * (1f / 255), p.G * (1f / 255), p.B * (1f / 255), p.A * (1f / 255));
                plane[targetX + i] = r;
                plane[extended + targetX + i] = g;
                plane[(2 * extended) + targetX + i] = b;
                plane[(3 * extended) + targetX + i] = a;
            }
            for (int column = 0; column < extended; column++)
            {
                if (column >= targetX && column < targetX + width)
                {
                    continue;
                }
                if (Extend(column - targetX, width, convolution.EdgeMode) is not { } ex)
                {
                    continue;
                }
                for (int channel = 0; channel < 4; channel++)
                {
                    plane[(channel * extended) + column] = plane[(channel * extended) + targetX + ex];
                }
            }
            return plane;
        }
        var planes = new float[rows][];
        Span<float> sums = stackalloc float[4];
        for (int y = 0; y < height; y++)
        {
            for (int i = 0; i < rows; i++)
            {
                planes[i] = Plane(Extend(y + i - convolution.TargetY, height, convolution.EdgeMode));
            }
            float[] center = planes[convolution.TargetY];
            for (int x = 0; x < width; x++)
            {
                sums.Clear();
                for (int row = 0; row < rows; row++)
                {
                    float[] plane = planes[row];
                    for (int j = 0; j < columns; j++)
                    {
                        float weight = convolution.Weights[(row * columns) + j];
                        if (weight == 0)
                        {
                            continue;
                        }
                        for (int channel = 0; channel < channels; channel++)
                        {
                            sums[channel] = Fma(plane[(channel * extended) + x + j], weight, sums[channel]);
                        }
                    }
                }
                (float R, float G, float B, float A) pixel;
                if (preserveAlpha)
                {
                    float alpha = center[(3 * extended) + targetX + x];
                    pixel = Premultiply(sums[0] + bias, sums[1] + bias, sums[2] + bias, alpha);
                }
                else
                {
                    float alpha = Min(Max(sums[3] + bias, 0), 1);
                    float colorBias = bias * alpha;
                    float Color(float sum) => Min(Max(sum + colorBias, 0), alpha) * 255;
                    pixel = (Color(sums[0]), Color(sums[1]), Color(sums[2]), alpha * 255);
                }
                PackInto(dst, rect.X0 + x, rect.Y0 + y, pixel);
            }
        }
    }

    private static int? Extend(long index, int len, EdgeMode mode)
    {
        if (index >= 0 && index < len)
        {
            return (int)index;
        }
        long Rem(long a, long m) => ((a % m) + m) % m;
        return mode switch
        {
            EdgeMode.Duplicate => (int)Math.Clamp(index, 0, len - 1),
            EdgeMode.Wrap => (int)Rem(index, len),
            EdgeMode.Mirror => Rem(index, 2L * len) is var reflected && reflected < len ? (int)reflected : (int)((2L * len) - 1 - Rem(index, 2L * len)),
            EdgeMode.None => null,
        };
    }

    // ---- pow: the series approximations of the original, which are within 2e-5 of powf ------

    private const float Ln2 = 0.693147180559945309417232121458176568f;

    private static float Log2(float x)
    {
        int bits = BitConverter.SingleToInt32Bits(x);
        int k = (bits - 0x3f3504f3) >> 23;
        float m = BitConverter.Int32BitsToSingle(bits - (k << 23));
        float t = (m - 1) / (m + 1);
        float t2 = t * t;
        static float C(float n) => 2f / (n * Ln2);
        float series = Fma(t2, C(9), C(7));
        series = Fma(t2, series, C(5));
        series = Fma(t2, series, C(3));
        series = Fma(t2, series, C(1));
        float log = Fma(t, series, k);
        return x > 0 ? log : float.NegativeInfinity;
    }

    private static float Exp2(float x)
    {
        x = Min(Max(x, -126), 126);
        float n = RoundSimd(x);
        float f = (x - n) * Ln2;
        float series = 1;
        for (int k = 7; k >= 1; k--)
        {
            series = Fma(f * (1f / k), series, 1);
        }
        float scale = BitConverter.Int32BitsToSingle((CvtTrunc(n) + 127) << 23);
        return series * scale;
    }

    internal static float Pow(float b, float exponent) => exponent == 0 ? 1 : Exp2(Log2(b) * exponent);
}
