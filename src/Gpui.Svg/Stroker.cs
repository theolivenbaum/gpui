using System.Numerics;

namespace Gpui.Svg;

public enum StrokeLineCap : byte
{
    Butt,
    Round,
    Square,
}

public enum StrokeLineJoin : byte
{
    Miter,
    /// <summary>A miter that, past the miter limit, is cut off at the limit instead of beveled (SVG 2's <c>miter-clip</c>).</summary>
    MiterClip,
    Round,
    Bevel,
}

/// <summary>Stroke geometry parameters, in user units.</summary>
public readonly record struct StrokeStyle(float Width, StrokeLineCap Cap, StrokeLineJoin Join, float MiterLimit, float[]? Dashes, float DashOffset);

/// <summary>
/// Turns polylines into the outline of their stroke as a union of convex pieces: a quad per
/// segment, a wedge per join and a shape per cap. Every piece is wound the same way, so filling
/// them together with the non-zero rule yields the union, which is the stroke.
/// </summary>
internal static class Stroker
{
    public static List<List<Vector2>> Stroke(List<Polyline> lines, in StrokeStyle style, float tolerance)
    {
        var pieces = new List<List<Vector2>>();
        float hw = style.Width / 2;
        if (!(hw > 0) || !float.IsFinite(hw))
        {
            return pieces;
        }
        List<Polyline> source = style.Dashes is { Length: > 0 } dashes ? Dash(lines, dashes, style.DashOffset) : lines;
        int arcSegments = Math.Clamp((int)MathF.Ceiling(MathF.PI / MathF.Acos(Math.Clamp(1 - (tolerance / hw), -1f, 1f))), 8, 256);
        foreach (Polyline line in source)
        {
            StrokeOne(line, style, hw, arcSegments, pieces);
        }
        return pieces;
    }

    private static void StrokeOne(Polyline line, in StrokeStyle style, float hw, int arcSegments, List<List<Vector2>> pieces)
    {
        // Drop repeated points.
        var pts = new List<Vector2>(line.Points.Count);
        foreach (Vector2 p in line.Points)
        {
            if (pts.Count == 0 || Vector2.DistanceSquared(pts[^1], p) > 1e-10f)
            {
                pts.Add(p);
            }
        }
        bool closed = line.Closed;
        if (closed && pts.Count > 1 && Vector2.DistanceSquared(pts[0], pts[^1]) <= 1e-10f)
        {
            pts.RemoveAt(pts.Count - 1);
        }
        if (pts.Count == 1)
        {
            // A zero-length subpath draws a dot with round or square caps.
            Vector2 c = pts[0];
            switch (style.Cap)
            {
                case StrokeLineCap.Round:
                    AddPiece(pieces, Arc(c, 0, 2 * MathF.PI, hw, arcSegments, includeCenter: false));
                    break;
                case StrokeLineCap.Square:
                    AddPiece(pieces, [c + new Vector2(-hw, -hw), c + new Vector2(hw, -hw), c + new Vector2(hw, hw), c + new Vector2(-hw, hw)]);
                    break;
                case StrokeLineCap.Butt:
                    break;
            }
            return;
        }
        if (pts.Count < 2)
        {
            return;
        }
        // A union of convex pieces: a quad per segment, a wedge per outer join, a cap per end.
        int m = pts.Count;
        int segments = closed ? m : m - 1;
        for (int i = 0; i < segments; i++)
        {
            Vector2 a = pts[i], b = pts[(i + 1) % m];
            Vector2 n = Normal(b - a) * hw;
            AddPiece(pieces, [a + n, b + n, b - n, a - n]);
        }
        int firstJoin = closed ? 0 : 1;
        int lastJoin = closed ? m - 1 : m - 2;
        for (int i = firstJoin; i <= lastJoin; i++)
        {
            Vector2 prev = pts[(i - 1 + m) % m], p = pts[i], next = pts[(i + 1) % m];
            if (JoinWedge(p, p - prev, next - p, style, hw, arcSegments) is { } wedge)
            {
                AddPiece(pieces, wedge);
            }
        }
        if (!closed)
        {
            if (CapShape(pts[^1], pts[^1] - pts[^2], style.Cap, hw, arcSegments) is { } end)
            {
                AddPiece(pieces, end);
            }
            if (CapShape(pts[0], pts[0] - pts[1], style.Cap, hw, arcSegments) is { } start)
            {
                AddPiece(pieces, start);
            }
        }
    }

    /// <summary>The wedge filling the outer side of a turn at <paramref name="p"/>, or null for none.</summary>
    private static List<Vector2>? JoinWedge(Vector2 p, Vector2 d0, Vector2 d1, in StrokeStyle style, float hw, int arcSegments)
    {
        d0 = Vector2.Normalize(d0);
        d1 = Vector2.Normalize(d1);
        float cross = (d0.X * d1.Y) - (d0.Y * d1.X);
        float dot = Vector2.Dot(d0, d1);
        if (MathF.Abs(cross) < 1e-6f && dot > 0)
        {
            return null;
        }
        // The outer side is opposite the turn.
        float side = cross > 0 ? -1 : 1;
        Vector2 n0 = new Vector2(-d0.Y, d0.X) * (hw * side);
        Vector2 n1 = new Vector2(-d1.Y, d1.X) * (hw * side);
        var wedge = new List<Vector2> { p, p + n0 };
        switch (style.Join)
        {
            case StrokeLineJoin.Round:
            {
                float a0 = MathF.Atan2(n0.Y, n0.X);
                float a1 = MathF.Atan2(n1.Y, n1.X);
                float sweep = a1 - a0;
                while (sweep > MathF.PI)
                {
                    sweep -= 2 * MathF.PI;
                }
                while (sweep < -MathF.PI)
                {
                    sweep += 2 * MathF.PI;
                }
                int n = Math.Max(1, (int)MathF.Ceiling(arcSegments * MathF.Abs(sweep) / (2 * MathF.PI)));
                for (int i = 1; i < n; i++)
                {
                    (float s, float c) = MathF.SinCos(a0 + (sweep * i / n));
                    wedge.Add(p + new Vector2(c * hw, s * hw));
                }
                break;
            }
            case StrokeLineJoin.Miter:
            {
                // miterLength / strokeWidth = 1 / sin(θ/2), θ the angle between the segments.
                float sinHalf = MathF.Sqrt(MathF.Max(0, (1 + dot) / 2));
                if (sinHalf > 1e-6f && 1 / sinHalf <= style.MiterLimit)
                {
                    wedge.Add(p + (Vector2.Normalize(n0 + n1) * (hw / sinHalf)));
                }
                break;
            }
            case StrokeLineJoin.MiterClip:
            {
                float sinHalf = MathF.Sqrt(MathF.Max(0, (1 + dot) / 2));
                if (sinHalf > 1e-6f && 1 / sinHalf <= style.MiterLimit)
                {
                    wedge.Add(p + (Vector2.Normalize(n0 + n1) * (hw / sinHalf)));
                    break;
                }
                // tiny-skia's miter_clip_joiner: cut the miter by the line perpendicular to its
                // bisector at miterLimit × half width from the corner.
                Vector2 bisector = n0 + n1;
                Vector2 m = bisector.LengthSquared() > 1e-12f * hw * hw ? Vector2.Normalize(bisector) : d0;
                float limit = style.MiterLimit * hw;
                float along0 = Vector2.Dot(d0, m), along1 = -Vector2.Dot(d1, m);
                if (along0 > 1e-6f && along1 > 1e-6f)
                {
                    wedge.Add(p + n0 + (d0 * ((limit - Vector2.Dot(n0, m)) / along0)));
                    wedge.Add(p + n1 - (d1 * ((limit - Vector2.Dot(n1, m)) / along1)));
                }
                break;
            }
            case StrokeLineJoin.Bevel:
                break;
        }
        wedge.Add(p + n1);
        return wedge;
    }

    /// <summary>The cap shape at the end <paramref name="p"/> of a segment heading <paramref name="outward"/>.</summary>
    private static List<Vector2>? CapShape(Vector2 p, Vector2 outward, StrokeLineCap cap, float hw, int arcSegments)
    {
        Vector2 d = Vector2.Normalize(outward);
        Vector2 n = new Vector2(-d.Y, d.X) * hw;
        switch (cap)
        {
            case StrokeLineCap.Square:
                return [p + n, p + n + (d * hw), p - n + (d * hw), p - n];
            case StrokeLineCap.Round:
            {
                // Sweep from n through d to -n.
                var shape = new List<Vector2> { p + n };
                float a0 = MathF.Atan2(n.Y, n.X);
                int segments = Math.Max(4, arcSegments / 2);
                for (int i = 1; i < segments; i++)
                {
                    (float s, float c) = MathF.SinCos(a0 - (MathF.PI * i / segments));
                    shape.Add(p + new Vector2(c * hw, s * hw));
                }
                shape.Add(p - n);
                return shape;
            }
            case StrokeLineCap.Butt:
                return null;
        }
        return null;
    }

    private static Vector2 Normal(Vector2 d)
    {
        float length = d.Length();
        return length == 0 ? default : new Vector2(-d.Y, d.X) / length;
    }

    private static List<Vector2> Arc(Vector2 c, float start, float sweep, float r, int segments, bool includeCenter)
    {
        var points = new List<Vector2>(segments + 2);
        if (includeCenter)
        {
            points.Add(c);
        }
        for (int i = 0; i <= segments; i++)
        {
            (float s, float co) = MathF.SinCos(start + (sweep * i / segments));
            points.Add(c + new Vector2(co * r, s * r));
        }
        return points;
    }

    private static void AddPiece(List<List<Vector2>> pieces, List<Vector2> polygon)
    {
        float area = 0;
        for (int i = 0; i < polygon.Count; i++)
        {
            Vector2 a = polygon[i], b = polygon[(i + 1) % polygon.Count];
            area += (a.X * b.Y) - (b.X * a.Y);
        }
        if (MathF.Abs(area) < 1e-12f)
        {
            return;
        }
        if (area < 0)
        {
            polygon.Reverse();
        }
        pieces.Add(polygon);
    }

    /// <summary>Splits polylines into dashes; odd-length arrays repeat, as the spec says.</summary>
    internal static List<Polyline> Dash(List<Polyline> lines, float[] pattern, float offset)
    {
        float[] dashes = pattern.Length % 2 == 1 ? [.. pattern, .. pattern] : pattern;
        float total = 0;
        foreach (float d in dashes)
        {
            if (d < 0 || !float.IsFinite(d))
            {
                return lines;
            }
            total += d;
        }
        if (total <= 0)
        {
            return lines;
        }
        var result = new List<Polyline>();
        foreach (Polyline line in lines)
        {
            var pts = new List<Vector2>(line.Points);
            if (line.Closed && pts.Count > 1)
            {
                pts.Add(pts[0]);
            }
            // Position in the pattern at the start of the line.
            float phase = ((offset % total) + total) % total;
            int index = 0;
            while (phase >= dashes[index])
            {
                phase -= dashes[index];
                index = (index + 1) % dashes.Length;
            }
            float remaining = dashes[index] - phase;
            bool on = index % 2 == 0;
            Polyline? current = null;
            if (on && pts.Count > 0)
            {
                current = new Polyline();
                current.Points.Add(pts[0]);
            }
            int guard = 0;
            for (int i = 1; i < pts.Count; i++)
            {
                Vector2 a = pts[i - 1], b = pts[i];
                float length = Vector2.Distance(a, b);
                float t = 0;
                while (length - t > remaining && guard++ < 1_000_000)
                {
                    t += remaining;
                    Vector2 split = Vector2.Lerp(a, b, t / length);
                    if (on)
                    {
                        current!.Points.Add(split);
                        result.Add(current);
                        current = null;
                    }
                    else
                    {
                        current = new Polyline();
                        current.Points.Add(split);
                    }
                    on = !on;
                    index = (index + 1) % dashes.Length;
                    remaining = dashes[index];
                }
                remaining -= length - t;
                if (on)
                {
                    current!.Points.Add(b);
                }
            }
            if (current is not null && current.Points.Count > 1)
            {
                result.Add(current);
            }
        }
        return result;
    }
}
