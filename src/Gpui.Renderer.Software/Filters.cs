using System.Buffers;
using System.Numerics;

namespace Gpui.Renderer.Software;

/// <summary>How a blur reads pixels past the image's edges.</summary>
internal enum FilterEdge : byte
{
    /// <summary>Transparent (CSS <c>filter</c>: the layer holds all of its content).</summary>
    Transparent,
    /// <summary>Mirrored at the edge (CSS <c>backdrop-filter</c>, as Chromium does).</summary>
    Mirror,
}

/// <summary>
/// Port-only: CSS filter functions over a compact image of premultiplied BGRA pixels, in order: Gaussian blurs (two
/// separable passes of <see cref="ElementFilter.GaussianWeights"/>, each rounded to 8 bits), color matrices over
/// unpremultiplied values (clamped after each, consecutive ones in one pass) and drop shadows. The Vulkan renderer's
/// filter shaders do the same arithmetic.
/// </summary>
internal static class Filters
{
    public static void Apply(uint[] image, int width, int height, ElementFilter filter, float scale, FilterEdge edge)
    {
        ReadOnlySpan<FilterFunction> functions = filter.Functions;
        for (int i = 0; i < functions.Length;)
        {
            FilterFunction f = functions[i];
            switch (f.Kind)
            {
                case FilterFunctionKind.Blur:
                    Blur(image, width, height, f.Amount * scale, edge);
                    i++;
                    break;
                case FilterFunctionKind.DropShadow:
                    DropShadow(image, width, height, f, scale);
                    i++;
                    break;
                case FilterFunctionKind.Brightness:
                case FilterFunctionKind.Contrast:
                case FilterFunctionKind.Grayscale:
                case FilterFunctionKind.Saturate:
                case FilterFunctionKind.Sepia:
                case FilterFunctionKind.HueRotate:
                case FilterFunctionKind.Invert:
                case FilterFunctionKind.Opacity:
                {
                    int end = i + 1;
                    while (end < functions.Length && functions[end].IsColorMatrix)
                    {
                        end++;
                    }
                    ColorMatrices(image.AsSpan(0, width * height), filter, i, end);
                    i = end;
                    break;
                }
            }
        }
    }

    /// <summary>Applies the color matrices of functions [first, end) to every pixel.</summary>
    public static void ColorMatrices(Span<uint> pixels, ElementFilter filter, int first, int end)
    {
        Span<float> m = stackalloc float[20 * 8];
        int count = Math.Min(end - first, 8);
        for (int k = 0; k < count; k++)
        {
            filter.ColorMatrix(first + k).CopyTo(m.Slice(k * 20, 20));
        }
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = ColorMatrixPixel(pixels[i], m, count);
        }
        if (end - first > 8)
        {
            ColorMatrices(pixels, filter, first + 8, end);
        }
    }

    /// <summary>One premultiplied pixel through <paramref name="count"/> matrices (color_matrix.frag computes the same).</summary>
    public static uint ColorMatrixPixel(uint p, ReadOnlySpan<float> m, int count)
    {
        float a = (p >> 24) / 255f;
        float r = 0, g = 0, b = 0;
        if (a > 0)
        {
            r = ((p >> 16) & 0xFF) / 255f / a;
            g = ((p >> 8) & 0xFF) / 255f / a;
            b = (p & 0xFF) / 255f / a;
        }
        for (int k = 0; k < count; k++)
        {
            ReadOnlySpan<float> x = m.Slice(k * 20, 20);
            float nr = (x[0] * r) + (x[1] * g) + (x[2] * b) + (x[3] * a) + x[4];
            float ng = (x[5] * r) + (x[6] * g) + (x[7] * b) + (x[8] * a) + x[9];
            float nb = (x[10] * r) + (x[11] * g) + (x[12] * b) + (x[13] * a) + x[14];
            float na = (x[15] * r) + (x[16] * g) + (x[17] * b) + (x[18] * a) + x[19];
            r = Math.Clamp(nr, 0f, 1f);
            g = Math.Clamp(ng, 0f, 1f);
            b = Math.Clamp(nb, 0f, 1f);
            a = Math.Clamp(na, 0f, 1f);
        }
        uint ai = (uint)((a * 255f) + 0.5f);
        uint ri = (uint)((r * a * 255f) + 0.5f), gi = (uint)((g * a * 255f) + 0.5f), bi = (uint)((b * a * 255f) + 0.5f);
        return (ai << 24) | (Math.Min(ri, ai) << 16) | (Math.Min(gi, ai) << 8) | Math.Min(bi, ai);
    }

    /// <summary>The source index of tap <paramref name="i"/> of an axis of <paramref name="n"/> pixels, or -1 for transparent.</summary>
    public static int EdgeIndex(int i, int n, FilterEdge edge)
    {
        if ((uint)i < (uint)n)
        {
            return i;
        }
        if (edge == FilterEdge.Transparent)
        {
            return -1;
        }
        // Mirrored (the edge pixel repeated once), with period 2n.
        int period = 2 * n;
        int k = ((i % period) + period) % period;
        return k < n ? k : period - 1 - k;
    }

    /// <summary>A separable Gaussian blur of standard deviation <paramref name="sigma"/> device pixels.</summary>
    public static void Blur(uint[] image, int width, int height, float sigma, FilterEdge edge)
    {
        int radius = ElementFilter.BlurExtent(sigma);
        if (radius == 0 || width == 0 || height == 0)
        {
            return;
        }
        float[] weights = ArrayPool<float>.Shared.Rent((2 * radius) + 1);
        uint[] temp = ArrayPool<uint>.Shared.Rent(width * height);
        Vector4[] line = ArrayPool<Vector4>.Shared.Rent(Math.Max(width, height));
        try
        {
            ElementFilter.GaussianWeights(sigma, weights);
            // Horizontal: image → temp.
            for (int y = 0; y < height; y++)
            {
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    line[x] = Unpack(image[row + x]);
                }
                for (int x = 0; x < width; x++)
                {
                    Vector4 acc = Vector4.Zero;
                    for (int k = -radius; k <= radius; k++)
                    {
                        int s = EdgeIndex(x + k, width, edge);
                        if (s >= 0)
                        {
                            acc += line[s] * weights[k + radius];
                        }
                    }
                    temp[row + x] = Pack(acc);
                }
            }
            // Vertical: temp → image.
            for (int x = 0; x < width; x++)
            {
                for (int y = 0; y < height; y++)
                {
                    line[y] = Unpack(temp[(y * width) + x]);
                }
                for (int y = 0; y < height; y++)
                {
                    Vector4 acc = Vector4.Zero;
                    for (int k = -radius; k <= radius; k++)
                    {
                        int s = EdgeIndex(y + k, height, edge);
                        if (s >= 0)
                        {
                            acc += line[s] * weights[k + radius];
                        }
                    }
                    image[(y * width) + x] = Pack(acc);
                }
            }
        }
        finally
        {
            ArrayPool<float>.Shared.Return(weights);
            ArrayPool<uint>.Shared.Return(temp);
            ArrayPool<Vector4>.Shared.Return(line);
        }
    }

    /// <summary>A pixel's channels as floats (B, G, R, A in X, Y, Z, W).</summary>
    private static Vector4 Unpack(uint p) => new(p & 0xFF, (p >> 8) & 0xFF, (p >> 16) & 0xFF, p >> 24);

    /// <summary>Rounds accumulated channels back to a premultiplied pixel (colors no larger than alpha).</summary>
    private static uint Pack(Vector4 acc)
    {
        uint a = (uint)Math.Clamp((int)(acc.W + 0.5f), 0, 255);
        uint b = Math.Min((uint)Math.Clamp((int)(acc.X + 0.5f), 0, 255), a);
        uint g = Math.Min((uint)Math.Clamp((int)(acc.Y + 0.5f), 0, 255), a);
        uint r = Math.Min((uint)Math.Clamp((int)(acc.Z + 0.5f), 0, 255), a);
        return (a << 24) | (r << 16) | (g << 8) | b;
    }

    /// <summary>The image over its blurred, offset, colored alpha.</summary>
    public static void DropShadow(uint[] image, int width, int height, in FilterFunction shadow, float scale)
    {
        uint[] layer = ArrayPool<uint>.Shared.Rent(width * height);
        try
        {
            (int dx, int dy) = shadow.DeviceShadowOffset(scale);
            Rgba color = shadow.Color.ToRgba();
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int sx = x - dx, sy = y - dy;
                    uint alpha = (uint)sx < (uint)width && (uint)sy < (uint)height ? image[(sy * width) + sx] >> 24 : 0;
                    layer[(y * width) + x] = ShadowPixel(alpha, color);
                }
            }
            Blur(layer, width, height, shadow.Amount * scale, FilterEdge.Transparent);
            for (int i = 0; i < width * height; i++)
            {
                image[i] = Blend.Over(image[i], layer[i]);
            }
        }
        finally
        {
            ArrayPool<uint>.Shared.Return(layer);
        }
    }

    /// <summary>Multiplies premultiplied pixels by a mask's alpha, rounding to nearest (filter_mask.frag computes the same).</summary>
    public static void MaskRow(Span<uint> pixels, ReadOnlySpan<uint> mask)
    {
        for (int i = 0; i < pixels.Length; i++)
        {
            uint m = mask[i] >> 24;
            if (m == 255)
            {
                continue;
            }
            uint p = pixels[i];
            uint a = (((p >> 24) * m) + 127) / 255, r = ((((p >> 16) & 0xFF) * m) + 127) / 255;
            uint g = ((((p >> 8) & 0xFF) * m) + 127) / 255, b = (((p & 0xFF) * m) + 127) / 255;
            pixels[i] = (a << 24) | (r << 16) | (g << 8) | b;
        }
    }

    /// <summary>The shadow color at coverage <paramref name="alpha"/>, premultiplied (shadow_prep.frag computes the same).</summary>
    public static uint ShadowPixel(uint alpha, Rgba color)
    {
        float k = alpha / 255f * color.A;
        uint a = (uint)((k * 255f) + 0.5f);
        uint r = Math.Min((uint)((color.R * k * 255f) + 0.5f), a), g = Math.Min((uint)((color.G * k * 255f) + 0.5f), a), b = Math.Min((uint)((color.B * k * 255f) + 0.5f), a);
        return (a << 24) | (r << 16) | (g << 8) | b;
    }
}
