using System.Buffers;
using static Gpui.Text.OpenType.BigEndian;

namespace Gpui.Text.OpenType.Tables;

/// <summary>Decodes TrueType (<c>glyf</c>/<c>loca</c>) outlines, including composite glyphs.</summary>
internal static class GlyfTable
{
    private const int MaxComponentDepth = 16;
    private const int StackPoints = 256;

    private const byte OnCurve = 0x01;
    private const byte XShort = 0x02;
    private const byte YShort = 0x04;
    private const byte Repeat = 0x08;
    private const byte XSameOrPositive = 0x10;
    private const byte YSameOrPositive = 0x20;

    private const ushort ArgsAreWords = 0x0001;
    private const ushort ArgsAreXYValues = 0x0002;
    private const ushort HaveScale = 0x0008;
    private const ushort MoreComponents = 0x0020;
    private const ushort HaveXYScale = 0x0040;
    private const ushort HaveTwoByTwo = 0x0080;
    private const ushort ScaledComponentOffset = 0x0800;
    private const ushort UnscaledComponentOffset = 0x1000;

    /// <summary>Returns the raw <c>glyf</c> record of <paramref name="glyph"/> (empty for blank glyphs).</summary>
    public static ReadOnlySpan<byte> GetGlyphData(ReadOnlySpan<byte> glyf, ReadOnlySpan<byte> loca, bool longLoca, int numGlyphs, ushort glyph)
    {
        if (glyph >= numGlyphs)
        {
            return default;
        }
        uint start, end;
        if (longLoca)
        {
            if ((glyph + 2) * 4 > loca.Length)
            {
                return default;
            }
            start = U32(loca, glyph * 4);
            end = U32(loca, glyph * 4 + 4);
        }
        else
        {
            if ((glyph + 2) * 2 > loca.Length)
            {
                return default;
            }
            start = U16(loca, glyph * 2) * 2u;
            end = U16(loca, glyph * 2 + 2) * 2u;
        }
        if (end <= start || end > (uint)glyf.Length)
        {
            return default;
        }
        return glyf.Slice((int)start, (int)(end - start));
    }

    public static bool TryGetBounds(ReadOnlySpan<byte> data, out GlyphBounds bounds)
    {
        if (data.Length < 10)
        {
            bounds = default;
            return false;
        }
        bounds = new GlyphBounds(I16(data, 2), I16(data, 4), I16(data, 6), I16(data, 8));
        return true;
    }

    public static bool IsComposite(ReadOnlySpan<byte> data) => data.Length >= 10 && I16(data, 0) < 0;

    /// <summary>Decodes the outline of <paramref name="glyph"/> into <paramref name="sink"/>.</summary>
    public static bool Decode<TSink>(
        ReadOnlySpan<byte> glyf, ReadOnlySpan<byte> loca, bool longLoca, int numGlyphs,
        ushort glyph, ref TSink sink, in OutlineTransform transform, int depth)
        where TSink : IGlyphOutlineSink
    {
        var data = GetGlyphData(glyf, loca, longLoca, numGlyphs, glyph);
        if (data.Length < 10)
        {
            return data.IsEmpty && glyph < numGlyphs; // Blank glyphs (spaces) are valid and empty.
        }
        short contours = I16(data, 0);
        if (contours >= 0)
        {
            DecodeSimple(data, contours, ref sink, transform);
            return true;
        }
        if (depth >= MaxComponentDepth)
        {
            throw new FontFormatException("Composite glyph nesting is too deep.");
        }
        int p = 10;
        ushort flags;
        do
        {
            flags = U16(data, p);
            ushort component = U16(data, p + 2);
            p += 4;
            float dx, dy;
            if ((flags & ArgsAreWords) != 0)
            {
                dx = (flags & ArgsAreXYValues) != 0 ? I16(data, p) : 0;
                dy = (flags & ArgsAreXYValues) != 0 ? I16(data, p + 2) : 0;
                p += 4;
            }
            else
            {
                dx = (flags & ArgsAreXYValues) != 0 ? I8(data, p) : 0;
                dy = (flags & ArgsAreXYValues) != 0 ? I8(data, p + 1) : 0;
                p += 2;
            }
            float a = 1, b = 0, c = 0, d = 1;
            if ((flags & HaveScale) != 0)
            {
                a = d = F2Dot14(data, p);
                p += 2;
            }
            else if ((flags & HaveXYScale) != 0)
            {
                a = F2Dot14(data, p);
                d = F2Dot14(data, p + 2);
                p += 4;
            }
            else if ((flags & HaveTwoByTwo) != 0)
            {
                a = F2Dot14(data, p);
                b = F2Dot14(data, p + 2);
                c = F2Dot14(data, p + 4);
                d = F2Dot14(data, p + 6);
                p += 8;
            }
            if ((flags & ScaledComponentOffset) != 0 && (flags & UnscaledComponentOffset) == 0)
            {
                (dx, dy) = (a * dx + c * dy, b * dx + d * dy);
            }
            var local = new OutlineTransform(a, b, c, d, dx, dy);
            var combined = transform.Compose(local);
            Decode(glyf, loca, longLoca, numGlyphs, component, ref sink, combined, depth + 1);
        }
        while ((flags & MoreComponents) != 0);
        return true;
    }

    private static void DecodeSimple<TSink>(ReadOnlySpan<byte> data, int contours, ref TSink sink, in OutlineTransform t)
        where TSink : IGlyphOutlineSink
    {
        if (contours == 0)
        {
            return;
        }
        int endPts = 10;
        int numPoints = U16(data, endPts + (contours - 1) * 2) + 1;
        int instrLen = U16(data, endPts + contours * 2);
        int p = endPts + contours * 2 + 2 + instrLen;

        byte[]? rentedFlags = null;
        int[]? rentedCoords = null;
        Span<byte> flags = numPoints <= StackPoints
            ? stackalloc byte[StackPoints]
            : (rentedFlags = ArrayPool<byte>.Shared.Rent(numPoints));
        Span<int> coords = numPoints <= StackPoints
            ? stackalloc int[StackPoints * 2]
            : (rentedCoords = ArrayPool<int>.Shared.Rent(numPoints * 2));
        try
        {
            flags = flags[..numPoints];
            var xs = coords[..numPoints];
            var ys = coords.Slice(numPoints, numPoints);

            // Flags, with run-length repeats.
            for (int i = 0; i < numPoints;)
            {
                byte f = data[p++];
                flags[i++] = f;
                if ((f & Repeat) != 0)
                {
                    int n = data[p++];
                    for (; n > 0 && i < numPoints; n--)
                    {
                        flags[i++] = f;
                    }
                }
            }
            int v = 0;
            for (int i = 0; i < numPoints; i++)
            {
                byte f = flags[i];
                if ((f & XShort) != 0)
                {
                    int dx = data[p++];
                    v += (f & XSameOrPositive) != 0 ? dx : -dx;
                }
                else if ((f & XSameOrPositive) == 0)
                {
                    v += I16(data, p);
                    p += 2;
                }
                xs[i] = v;
            }
            v = 0;
            for (int i = 0; i < numPoints; i++)
            {
                byte f = flags[i];
                if ((f & YShort) != 0)
                {
                    int dy = data[p++];
                    v += (f & YSameOrPositive) != 0 ? dy : -dy;
                }
                else if ((f & YSameOrPositive) == 0)
                {
                    v += I16(data, p);
                    p += 2;
                }
                ys[i] = v;
            }

            int start = 0;
            for (int c = 0; c < contours; c++)
            {
                int end = U16(data, endPts + c * 2);
                if (end >= numPoints || end < start)
                {
                    throw new FontFormatException("Bad contour end point.");
                }
                EmitContour(flags, xs, ys, start, end, ref sink, t);
                start = end + 1;
            }
        }
        finally
        {
            if (rentedFlags is not null)
            {
                ArrayPool<byte>.Shared.Return(rentedFlags);
            }
            if (rentedCoords is not null)
            {
                ArrayPool<int>.Shared.Return(rentedCoords);
            }
        }
    }

    private static void EmitContour<TSink>(
        ReadOnlySpan<byte> flags, ReadOnlySpan<int> xs, ReadOnlySpan<int> ys, int s, int e,
        ref TSink sink, in OutlineTransform t)
        where TSink : IGlyphOutlineSink
    {
        float startX, startY;
        int first, last;
        if ((flags[s] & OnCurve) != 0)
        {
            startX = xs[s];
            startY = ys[s];
            first = s + 1;
            last = e;
        }
        else if ((flags[e] & OnCurve) != 0)
        {
            startX = xs[e];
            startY = ys[e];
            first = s;
            last = e - 1;
        }
        else
        {
            startX = (xs[s] + xs[e]) * 0.5f;
            startY = (ys[s] + ys[e]) * 0.5f;
            first = s;
            last = e;
        }

        var sp = t.Apply(startX, startY);
        sink.MoveTo(sp.X, sp.Y);
        float lastX = startX, lastY = startY;
        bool pending = false;
        float cx = 0, cy = 0;
        for (int i = first; i <= last; i++)
        {
            float x = xs[i], y = ys[i];
            if ((flags[i] & OnCurve) != 0)
            {
                if (pending)
                {
                    Quad(ref sink, t, cx, cy, x, y);
                    pending = false;
                }
                else
                {
                    var q = t.Apply(x, y);
                    sink.LineTo(q.X, q.Y);
                }
                lastX = x;
                lastY = y;
            }
            else
            {
                if (pending)
                {
                    float mx = (cx + x) * 0.5f, my = (cy + y) * 0.5f;
                    Quad(ref sink, t, cx, cy, mx, my);
                    lastX = mx;
                    lastY = my;
                }
                cx = x;
                cy = y;
                pending = true;
            }
        }
        if (pending)
        {
            Quad(ref sink, t, cx, cy, startX, startY);
        }
        else if (lastX != startX || lastY != startY)
        {
            sink.LineTo(sp.X, sp.Y);
        }
        sink.Close();
    }

    private static void Quad<TSink>(ref TSink sink, in OutlineTransform t, float cx, float cy, float x, float y)
        where TSink : IGlyphOutlineSink
    {
        var c = t.Apply(cx, cy);
        var p = t.Apply(x, y);
        sink.QuadraticTo(c.X, c.Y, p.X, p.Y);
    }
}
