using System.Numerics;

namespace Gpui.Samples.Paint;

/// <summary>The edge of a brush.</summary>
public enum BrushTip : byte
{
    /// <summary>Solid with an antialiased edge.</summary>
    Hard,
    /// <summary>Solid in the middle, fading out toward the edge.</summary>
    Soft,
    /// <summary>Aliased: whole pixels only, as a pencil.</summary>
    Pixel,
}

/// <summary>
/// Rasterizes strokes and shapes into a <see cref="Document"/>'s edit session: each call raises the session's coverage
/// mask under the shape and recomputes those pixels. Coordinates are canvas pixels with (0, 0) at the top-left corner
/// of the first pixel, so pixel (x, y) has its center at (x + 0.5, y + 0.5).
/// </summary>
public static class Raster
{
    /// <summary>Where a soft brush starts to fade, as a fraction of its radius.</summary>
    private const float SoftCore = 0.3f;

    /// <summary>A stroke segment from <paramref name="a"/> to <paramref name="b"/> with round caps (a dot when they're equal).</summary>
    /// <returns>The pixels changed.</returns>
    public static PixelRect Segment(Document doc, Vector2 a, Vector2 b, float width, BrushTip tip)
    {
        if (tip == BrushTip.Pixel && width <= 1.5f)
        {
            return PixelLine(doc, a, b);
        }
        float radius = MathF.Max(width, 0.5f) / 2;
        PixelRect rect = PixelRect.Covering(MathF.Min(a.X, b.X), MathF.Min(a.Y, b.Y), MathF.Max(a.X, b.X), MathF.Max(a.Y, b.Y), radius + 1)
            .Intersect(doc.Bounds);
        if (rect.IsEmpty)
        {
            return rect;
        }
        Vector2 ab = b - a;
        float lengthSquared = ab.LengthSquared();
        float inverseLength = lengthSquared > 1e-6f ? 1 / lengthSquared : 0;
        float thin = MathF.Min(1, width); // hairlines fade instead of thinning below a pixel
        for (int y = rect.Y; y < rect.Bottom; y++)
        {
            Span<byte> mask = doc.MaskRow(y, rect.X, rect.Width);
            float py = y + 0.5f;
            for (int i = 0; i < mask.Length; i++)
            {
                Vector2 p = new(rect.X + i + 0.5f, py);
                float t = Math.Clamp(Vector2.Dot(p - a, ab) * inverseLength, 0, 1);
                float d = Vector2.Distance(p, a + (ab * t));
                float coverage = tip switch
                {
                    BrushTip.Hard => Math.Clamp(radius + 0.5f - d, 0, 1) * thin,
                    BrushTip.Soft => 1 - SmoothStep(radius * SoftCore, radius, d),
                    BrushTip.Pixel => d <= radius ? 1 : 0,
                };
                byte value = ToByte(coverage);
                if (value > mask[i])
                {
                    mask[i] = value;
                }
            }
        }
        doc.ApplyCoverage(rect);
        return rect;
    }

    /// <summary>A one-pixel aliased line through the pixels holding <paramref name="a"/> and <paramref name="b"/> (Bresenham).</summary>
    private static PixelRect PixelLine(Document doc, Vector2 a, Vector2 b)
    {
        int x0 = (int)MathF.Floor(a.X), y0 = (int)MathF.Floor(a.Y);
        int x1 = (int)MathF.Floor(b.X), y1 = (int)MathF.Floor(b.Y);
        PixelRect rect = PixelRect.FromPoints(x0, y0, x1, y1);
        int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
        int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
        int error = dx + dy;
        PixelRect bounds = doc.Bounds;
        while (true)
        {
            if (bounds.Contains(x0, y0))
            {
                doc.Cover(x0, y0, 255);
            }
            if (x0 == x1 && y0 == y1)
            {
                break;
            }
            int e2 = 2 * error;
            if (e2 >= dy)
            {
                error += dy;
                x0 += sx;
            }
            if (e2 <= dx)
            {
                error += dx;
                y0 += sy;
            }
        }
        rect = rect.Intersect(bounds);
        doc.ApplyCoverage(rect);
        return rect;
    }

    /// <summary>
    /// A rectangle filling <paramref name="rect"/>, or its outline <paramref name="width"/> pixels wide drawn inside it.
    /// Pixel-aligned edges stay crisp; fractional widths antialias.
    /// </summary>
    public static PixelRect Rectangle(Document doc, PixelRect rect, float width, bool filled)
    {
        PixelRect clipped = rect.Intersect(doc.Bounds);
        if (clipped.IsEmpty)
        {
            return clipped;
        }
        float w = MathF.Max(width, 1);
        float l = rect.X, t = rect.Y, r = rect.Right, b = rect.Bottom;
        bool hollow = !filled && (r - l) > 2 * w && (b - t) > 2 * w;
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            Span<byte> mask = doc.MaskRow(y, clipped.X, clipped.Width);
            float coverY = Overlap(y, t, b);
            float innerY = hollow ? Overlap(y, t + w, b - w) : 0;
            for (int i = 0; i < mask.Length; i++)
            {
                int x = clipped.X + i;
                float coverage = Overlap(x, l, r) * coverY;
                if (hollow)
                {
                    coverage -= Overlap(x, l + w, r - w) * innerY;
                }
                byte value = ToByte(coverage);
                if (value > mask[i])
                {
                    mask[i] = value;
                }
            }
        }
        doc.ApplyCoverage(clipped);
        return clipped;
    }

    /// <summary>An ellipse inscribed in <paramref name="rect"/>, filled, or outlined <paramref name="width"/> pixels wide inside it.</summary>
    public static PixelRect Ellipse(Document doc, PixelRect rect, float width, bool filled)
    {
        PixelRect clipped = rect.Intersect(doc.Bounds);
        if (clipped.IsEmpty)
        {
            return clipped;
        }
        float w = MathF.Max(width, 1);
        float rx = rect.Width / 2f, ry = rect.Height / 2f;
        float cx = rect.X + rx, cy = rect.Y + ry;
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            Span<byte> mask = doc.MaskRow(y, clipped.X, clipped.Width);
            float qy = (y + 0.5f - cy) / ry;
            for (int i = 0; i < mask.Length; i++)
            {
                float qx = (clipped.X + i + 0.5f - cx) / rx;
                float f = MathF.Sqrt((qx * qx) + (qy * qy));
                // Distance to the edge, from the implicit function's value over its gradient's length.
                float gradient = MathF.Sqrt((qx * qx / (rx * rx)) + (qy * qy / (ry * ry)));
                float d = f > 1e-4f && gradient > 1e-6f ? (f * f - f) / gradient : -MathF.Min(rx, ry);
                float coverage = Math.Clamp(0.5f - d, 0, 1);
                if (!filled)
                {
                    coverage -= Math.Clamp(0.5f - (d + w), 0, 1);
                }
                byte value = ToByte(coverage);
                if (value > mask[i])
                {
                    mask[i] = value;
                }
            }
        }
        doc.ApplyCoverage(clipped);
        return clipped;
    }

    /// <summary>
    /// Covers the region of pixels connected to (<paramref name="x"/>, <paramref name="y"/>) whose color differs from it
    /// by at most <paramref name="tolerance"/> (0–255) in every premultiplied channel, as the session saw the canvas.
    /// </summary>
    public static PixelRect FloodFill(Document doc, int x, int y, int tolerance)
    {
        if (!doc.Bounds.Contains(x, y))
        {
            return PixelRect.Empty;
        }
        Bitmap source = doc.SessionBase;
        int width = source.Width, height = source.Height;
        uint target = source[x, y];
        uint[] pixels = source.Pixels;
        int minX = x, maxX = x, minY = y, maxY = y;
        Stack<(int X, int Y)> seeds = new();
        seeds.Push((x, y));
        while (seeds.Count > 0)
        {
            (int sx, int sy) = seeds.Pop();
            Span<byte> mask = doc.MaskRow(sy, 0, width);
            if (mask[sx] != 0 || !Matches(pixels[(sy * width) + sx], target, tolerance))
            {
                continue;
            }
            int left = sx, right = sx;
            while (left > 0 && mask[left - 1] == 0 && Matches(pixels[(sy * width) + left - 1], target, tolerance))
            {
                left--;
            }
            while (right < width - 1 && mask[right + 1] == 0 && Matches(pixels[(sy * width) + right + 1], target, tolerance))
            {
                right++;
            }
            mask[left..(right + 1)].Fill(255);
            minX = Math.Min(minX, left);
            maxX = Math.Max(maxX, right);
            minY = Math.Min(minY, sy);
            maxY = Math.Max(maxY, sy);
            foreach (int ny in (ReadOnlySpan<int>)[sy - 1, sy + 1])
            {
                if (ny < 0 || ny >= height)
                {
                    continue;
                }
                Span<byte> next = doc.MaskRow(ny, 0, width);
                bool inRun = false;
                for (int nx = left; nx <= right; nx++)
                {
                    bool open = next[nx] == 0 && Matches(pixels[(ny * width) + nx], target, tolerance);
                    if (open && !inRun)
                    {
                        seeds.Push((nx, ny));
                    }
                    inRun = open;
                }
            }
        }
        PixelRect rect = PixelRect.FromPoints(minX, minY, maxX, maxY);
        doc.ApplyCoverage(rect);
        return rect;
    }

    /// <summary>Raises coverage from an alpha mask (<paramref name="maskWidth"/> wide) placed at (<paramref name="x"/>, <paramref name="y"/>).</summary>
    public static PixelRect AlphaMask(Document doc, int x, int y, int maskWidth, int maskHeight, ReadOnlySpan<byte> alpha)
    {
        PixelRect clipped = new PixelRect(x, y, maskWidth, maskHeight).Intersect(doc.Bounds);
        for (int row = clipped.Y; row < clipped.Bottom; row++)
        {
            Span<byte> mask = doc.MaskRow(row, clipped.X, clipped.Width);
            ReadOnlySpan<byte> source = alpha.Slice(((row - y) * maskWidth) + (clipped.X - x), clipped.Width);
            for (int i = 0; i < mask.Length; i++)
            {
                if (source[i] > mask[i])
                {
                    mask[i] = source[i];
                }
            }
        }
        doc.ApplyCoverage(clipped);
        return clipped;
    }

    private static bool Matches(uint pixel, uint target, int tolerance)
    {
        if (pixel == target)
        {
            return true;
        }
        if (tolerance == 0)
        {
            return false;
        }
        for (int shift = 0; shift < 32; shift += 8)
        {
            int difference = (int)((pixel >> shift) & 0xFF) - (int)((target >> shift) & 0xFF);
            if (Math.Abs(difference) > tolerance)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>How much of pixel <paramref name="i"/> (the span i..i+1) lies within <paramref name="from"/>..<paramref name="to"/>.</summary>
    private static float Overlap(int i, float from, float to) => Math.Clamp(MathF.Min(i + 1, to) - MathF.Max(i, from), 0, 1);

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / MathF.Max(edge1 - edge0, 1e-4f), 0, 1);
        return t * t * (3 - (2 * t));
    }

    private static byte ToByte(float coverage) => (byte)Math.Clamp((int)((coverage * 255) + 0.5f), 0, 255);
}
