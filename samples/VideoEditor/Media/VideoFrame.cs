using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Gpui.Samples.VideoEditor.Media;

/// <summary>
/// A frame of premultiplied BGRA pixels (one <see cref="uint"/> <c>0xAARRGGBB</c> each, bytes B, G, R, A in memory),
/// the layout <see cref="RenderImage.FromBgra"/>, ffmpeg's <c>bgra</c> pixel format and the software renderer share.
/// The byte array is exactly <c>Width * Height * 4</c> long so it can back a <see cref="RenderImage"/>.
/// </summary>
public sealed class VideoFrame
{
    public VideoFrame(int width, int height)
        : this(width, height, GC.AllocateUninitializedArray<byte>(Math.Max(1, width) * Math.Max(1, height) * 4))
    {
    }

    /// <summary>A frame over existing pixels, e.g. a <see cref="RenderImage"/>'s, to composite into it in place.</summary>
    public VideoFrame(int width, int height, byte[] bytes)
    {
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        if (bytes.Length < Width * Height * 4)
        {
            throw new ArgumentException("The pixel buffer is smaller than the frame.", nameof(bytes));
        }
        Bytes = bytes;
    }

    public int Width { get; }
    public int Height { get; }
    public byte[] Bytes { get; }

    /// <summary>The source time this frame shows (for decoded frames).</summary>
    public double Time { get; set; }

    public Span<uint> Pixels => MemoryMarshal.Cast<byte, uint>(Bytes.AsSpan());

    public Span<uint> Row(int y) => Pixels.Slice(y * Width, Width);

    public void Clear(uint argb) => Pixels.Fill(argb);
}

/// <summary>A coverage mask (one byte per pixel), e.g. a rasterized line of text.</summary>
public sealed class AlphaMask(int width, int height, byte[] coverage, int baseline)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public byte[] Coverage { get; } = coverage;
    /// <summary>Distance from the mask's top to the text baseline.</summary>
    public int Baseline { get; } = baseline;
}

/// <summary>A rectangle in frame pixels (fractional, for smooth placement).</summary>
public readonly record struct RectF(float X, float Y, float Width, float Height)
{
    public float Right => X + Width;
    public float Bottom => Y + Height;
}

/// <summary>Pixel operations on <see cref="VideoFrame"/>s: fills, gradients, scaled and masked compositing.</summary>
public static class Raster
{
    public static uint Argb(uint rgb, float alpha = 1)
    {
        uint a = (uint)Math.Clamp(alpha * 255f + 0.5f, 0, 255);
        uint r = ((rgb >> 16) & 0xFF) * a / 255, g = ((rgb >> 8) & 0xFF) * a / 255, b = (rgb & 0xFF) * a / 255;
        return (a << 24) | (r << 16) | (g << 8) | b;
    }

    public static uint Opaque(float r, float g, float b) =>
        0xFF000000u | ((uint)Math.Clamp(r * 255f + 0.5f, 0, 255) << 16) | ((uint)Math.Clamp(g * 255f + 0.5f, 0, 255) << 8) | (uint)Math.Clamp(b * 255f + 0.5f, 0, 255);

    public static (float R, float G, float B) ToFloat(uint rgb) =>
        (((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f);

    /// <summary>Source-over: premultiplied <paramref name="src"/> scaled by <paramref name="coverage"/> (0..256) onto <paramref name="dst"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Over(uint dst, uint src, uint coverage)
    {
        if (coverage == 0)
        {
            return dst;
        }
        if (coverage == 256 && src >= 0xFF000000)
        {
            return src;
        }
        // Scale the premultiplied source by coverage, two channels at a time.
        uint rb = (((src & 0x00FF00FF) * coverage) >> 8) & 0x00FF00FF;
        uint ag = (((src >> 8) & 0x00FF00FF) * coverage) & 0xFF00FF00;
        uint s = rb | ag;
        uint inv = 256 - (s >> 24);
        uint drb = (((dst & 0x00FF00FF) * inv) >> 8) & 0x00FF00FF;
        uint dag = (((dst >> 8) & 0x00FF00FF) * inv) & 0xFF00FF00;
        return s + (drb | dag);
    }

    /// <summary>Fills <paramref name="frame"/> with a linear gradient from <paramref name="a"/> to <paramref name="b"/> at <paramref name="angleDegrees"/> (CSS convention: 90° runs left to right).</summary>
    public static void LinearGradient(VideoFrame frame, uint a, uint b, double angleDegrees)
    {
        double radians = angleDegrees * Math.PI / 180;
        float dx = (float)Math.Sin(radians), dy = (float)-Math.Cos(radians);
        float w = frame.Width, h = frame.Height;
        float half = (MathF.Abs(w * dx) + MathF.Abs(h * dy)) / 2;
        (float ar, float ag, float ab) = ToFloat(a);
        (float br, float bg, float bb) = ToFloat(b);
        Span<uint> pixels = frame.Pixels;
        // The gradient is linear along (dx, dy): step it per pixel instead of recomputing the projection.
        for (int y = 0; y < frame.Height; y++)
        {
            float t0 = ((((0.5f - (w / 2)) * dx) + ((y + 0.5f - (h / 2)) * dy)) / (2 * half)) + 0.5f;
            float step = dx / (2 * half);
            Span<uint> row = pixels.Slice(y * frame.Width, frame.Width);
            for (int x = 0; x < row.Length; x++)
            {
                float t = Math.Clamp(t0 + (x * step), 0, 1);
                row[x] = Opaque(ar + ((br - ar) * t), ag + ((bg - ag) * t), ab + ((bb - ab) * t));
            }
        }
    }

    /// <summary>Coverage (0..256) of a rounded rectangle at pixel center (<paramref name="px"/>, <paramref name="py"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint RoundedCoverage(float px, float py, in RectF rect, float radius)
    {
        // Not Math.Clamp: with radius = half the size, rounding can make min exceed max by an ulp.
        float cx = MathF.Max(rect.X + radius, MathF.Min(px, rect.Right - radius));
        float cy = MathF.Max(rect.Y + radius, MathF.Min(py, rect.Bottom - radius));
        float ddx = px - cx, ddy = py - cy;
        float distance = MathF.Sqrt((ddx * ddx) + (ddy * ddy)) - radius;
        // Distance to the straight edges, for the antialiased border.
        float edge = MathF.Max(MathF.Max(rect.X - px, px - rect.Right), MathF.Max(rect.Y - py, py - rect.Bottom));
        float d = radius > 0 ? MathF.Max(distance, edge) : edge;
        return (uint)Math.Clamp((0.5f - d) * 256f, 0, 256);
    }

    /// <summary>
    /// Draws <paramref name="src"/> scaled into <paramref name="dest"/> (bilinear), clipped to rounded corners of
    /// <paramref name="radius"/>, at <paramref name="opacity"/>.
    /// </summary>
    public static void Composite(VideoFrame dst, VideoFrame src, RectF dest, float opacity, float radius)
    {
        if (dest.Width <= 0 || dest.Height <= 0 || opacity <= 0)
        {
            return;
        }
        radius = Math.Min(radius, Math.Min(dest.Width, dest.Height) / 2);
        int x0 = Math.Max(0, (int)MathF.Floor(dest.X)), x1 = Math.Min(dst.Width, (int)MathF.Ceiling(dest.Right));
        int y0 = Math.Max(0, (int)MathF.Floor(dest.Y)), y1 = Math.Min(dst.Height, (int)MathF.Ceiling(dest.Bottom));
        float sx = src.Width / dest.Width, sy = src.Height / dest.Height;
        uint alpha = (uint)Math.Clamp(opacity * 256f, 0, 256);
        bool unscaled = MathF.Abs(sx - 1) < 1e-3f && MathF.Abs(sy - 1) < 1e-3f
            && MathF.Abs(dest.X - MathF.Round(dest.X)) < 1e-3f && MathF.Abs(dest.Y - MathF.Round(dest.Y)) < 1e-3f;
        Span<uint> dstPixels = dst.Pixels;
        ReadOnlySpan<uint> srcPixels = src.Pixels;
        int ox = (int)MathF.Round(dest.X), oy = (int)MathF.Round(dest.Y);
        for (int y = y0; y < y1; y++)
        {
            float py = y + 0.5f;
            Span<uint> row = dstPixels.Slice(y * dst.Width, dst.Width);
            // Rows away from the corners are fully covered between the straight edges.
            bool inner = py - dest.Y >= radius + 1 && dest.Bottom - py >= radius + 1;
            float fy = ((py - dest.Y) * sy) - 0.5f;
            int syi = Math.Clamp((int)MathF.Floor(fy), 0, src.Height - 1);
            int syj = Math.Min(syi + 1, src.Height - 1);
            uint wy = (uint)Math.Clamp((fy - syi) * 256f, 0, 256);
            ReadOnlySpan<uint> r0 = srcPixels.Slice(syi * src.Width, src.Width);
            ReadOnlySpan<uint> r1 = srcPixels.Slice(syj * src.Width, src.Width);
            for (int x = x0; x < x1; x++)
            {
                float px = x + 0.5f;
                uint coverage = inner && px - dest.X >= 1 && dest.Right - px >= 1 ? 256u : RoundedCoverage(px, py, dest, radius);
                if (coverage == 0)
                {
                    continue;
                }
                uint color;
                if (unscaled)
                {
                    int sxi = Math.Clamp(x - ox, 0, src.Width - 1);
                    int syu = Math.Clamp(y - oy, 0, src.Height - 1);
                    color = srcPixels[(syu * src.Width) + sxi];
                }
                else
                {
                    float fx = ((px - dest.X) * sx) - 0.5f;
                    int sxi = Math.Clamp((int)MathF.Floor(fx), 0, src.Width - 1);
                    int sxj = Math.Min(sxi + 1, src.Width - 1);
                    uint wx = (uint)Math.Clamp((fx - sxi) * 256f, 0, 256);
                    color = Lerp(Lerp(r0[sxi], r0[sxj], wx), Lerp(r1[sxi], r1[sxj], wx), wy);
                }
                row[x] = Over(row[x], color, (coverage * alpha) >> 8);
            }
        }
    }

    /// <summary>
    /// Fills a rounded rectangle with premultiplied <paramref name="argb"/>, skipping <paramref name="exclude"/> (an area
    /// something opaque will cover anyway). Coverage is only computed near the edges and corners.
    /// </summary>
    public static void FillRounded(VideoFrame dst, RectF rect, float radius, uint argb, RectF? exclude = null)
    {
        radius = Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2);
        int x0 = Math.Max(0, (int)MathF.Floor(rect.X)), x1 = Math.Min(dst.Width, (int)MathF.Ceiling(rect.Right));
        int y0 = Math.Max(0, (int)MathF.Floor(rect.Y)), y1 = Math.Min(dst.Height, (int)MathF.Ceiling(rect.Bottom));
        Span<uint> pixels = dst.Pixels;
        for (int y = y0; y < y1; y++)
        {
            Span<uint> row = pixels.Slice(y * dst.Width, dst.Width);
            float py = y + 0.5f;
            // Columns [fullLeft, fullRight) are fully covered on this row.
            int fullLeft = x1, fullRight = x1;
            if (py - rect.Y >= 1 && rect.Bottom - py >= 1)
            {
                bool band = py - rect.Y >= radius + 1 && rect.Bottom - py >= radius + 1;
                float inset = band ? 1 : radius + 1;
                fullLeft = Math.Clamp((int)MathF.Ceiling(rect.X + inset), x0, x1);
                fullRight = Math.Clamp((int)MathF.Floor(rect.Right - inset), fullLeft, x1);
            }
            int skipLeft = fullRight, skipRight = fullRight;
            if (exclude is { } ex && py >= ex.Y && py < ex.Bottom)
            {
                skipLeft = Math.Clamp((int)MathF.Ceiling(ex.X), fullLeft, fullRight);
                skipRight = Math.Clamp((int)MathF.Floor(ex.Right), skipLeft, fullRight);
            }
            for (int x = x0; x < fullLeft; x++)
            {
                row[x] = Over(row[x], argb, RoundedCoverage(x + 0.5f, py, rect, radius));
            }
            for (int x = fullLeft; x < skipLeft; x++)
            {
                row[x] = Over(row[x], argb, 256);
            }
            for (int x = skipRight; x < fullRight; x++)
            {
                row[x] = Over(row[x], argb, 256);
            }
            for (int x = fullRight; x < x1; x++)
            {
                row[x] = Over(row[x], argb, RoundedCoverage(x + 0.5f, py, rect, radius));
            }
        }
    }

    /// <summary>A soft drop shadow under a rounded rectangle: stacked, expanding translucent rounded rectangles around it.</summary>
    public static void Shadow(VideoFrame dst, RectF rect, float radius, float blur, float alpha)
    {
        const int Steps = 6;
        // The layer covers its own rect: only the ring around it needs shadow.
        var inner = new RectF(rect.X + radius, rect.Y + radius, rect.Width - (2 * radius), rect.Height - (2 * radius));
        RectF? exclude = inner.Width > 0 && inner.Height > 0 ? inner : null;
        for (int i = Steps; i >= 1; i--)
        {
            float grow = blur * i / Steps;
            var r = new RectF(rect.X - grow, rect.Y - grow + (blur * 0.35f), rect.Width + (2 * grow), rect.Height + (2 * grow));
            FillRounded(dst, r, radius + grow, Argb(0x000000, alpha / Steps), exclude);
        }
    }

    /// <summary>Draws <paramref name="mask"/> with its top-left at (<paramref name="x"/>, <paramref name="y"/>) in premultiplied <paramref name="argb"/>.</summary>
    public static void DrawMask(VideoFrame dst, AlphaMask mask, int x, int y, uint argb)
    {
        int x0 = Math.Max(0, x), x1 = Math.Min(dst.Width, x + mask.Width);
        int y0 = Math.Max(0, y), y1 = Math.Min(dst.Height, y + mask.Height);
        Span<uint> pixels = dst.Pixels;
        for (int row = y0; row < y1; row++)
        {
            Span<uint> line = pixels.Slice(row * dst.Width, dst.Width);
            ReadOnlySpan<byte> coverage = mask.Coverage.AsSpan((row - y) * mask.Width, mask.Width);
            for (int col = x0; col < x1; col++)
            {
                byte c = coverage[col - x];
                if (c != 0)
                {
                    line[col] = Over(line[col], argb, (uint)c + (uint)(c >> 7));
                }
            }
        }
    }

    /// <summary>Linear interpolation of two premultiplied pixels by <paramref name="t"/> (0..256).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Lerp(uint a, uint b, uint t)
    {
        if (a == b || t == 0)
        {
            return a;
        }
        uint inv = 256 - t;
        uint rb = ((((a & 0x00FF00FF) * inv) + ((b & 0x00FF00FF) * t)) >> 8) & 0x00FF00FF;
        uint ag = ((((a >> 8) & 0x00FF00FF) * inv) + (((b >> 8) & 0x00FF00FF) * t)) & 0xFF00FF00;
        return rb | ag;
    }
}
