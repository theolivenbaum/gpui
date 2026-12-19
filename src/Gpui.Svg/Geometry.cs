using System.Numerics;

namespace Gpui.Svg;

/// <summary>Thrown when SVG data can't be parsed.</summary>
public sealed class SvgFormatException : FormatException
{
    public SvgFormatException(string message) : base(message)
    {
    }

    public SvgFormatException(string message, Exception inner) : base(message, inner)
    {
    }

    public SvgFormatException()
    {
    }
}

/// <summary>An SVG affine transform: <c>x' = A·x + C·y + E</c>, <c>y' = B·x + D·y + F</c>.</summary>
public readonly record struct SvgTransform(float A, float B, float C, float D, float E, float F)
{
    public static SvgTransform Identity => new(1, 0, 0, 1, 0, 0);

    public static SvgTransform Translate(float x, float y) => new(1, 0, 0, 1, x, y);

    public static SvgTransform Scale(float x, float y) => new(x, 0, 0, y, 0, 0);

    public static SvgTransform Rotate(float degrees)
    {
        (float sin, float cos) = MathF.SinCos(degrees * MathF.PI / 180f);
        return new(cos, sin, -sin, cos, 0, 0);
    }

    public static SvgTransform SkewX(float degrees) => new(1, 0, MathF.Tan(degrees * MathF.PI / 180f), 1, 0, 0);

    public static SvgTransform SkewY(float degrees) => new(1, MathF.Tan(degrees * MathF.PI / 180f), 0, 1, 0, 0);

    /// <summary>Returns <c>this × other</c>: <paramref name="other"/> applies first.</summary>
    public SvgTransform Then(SvgTransform other) => new(
        (A * other.A) + (C * other.B),
        (B * other.A) + (D * other.B),
        (A * other.C) + (C * other.D),
        (B * other.C) + (D * other.D),
        (A * other.E) + (C * other.F) + E,
        (B * other.E) + (D * other.F) + F);

    public Vector2 Apply(Vector2 p) => new((A * p.X) + (C * p.Y) + E, (B * p.X) + (D * p.Y) + F);

    public float Determinant => (A * D) - (B * C);

    /// <summary>The geometric mean scale, used to pick flattening tolerances and stroke widths.</summary>
    public float MeanScale => MathF.Sqrt(MathF.Abs(Determinant));

    public bool IsInvertible => MathF.Abs(Determinant) > 1e-12f && float.IsFinite(Determinant);

    public SvgTransform Invert()
    {
        if (!IsInvertible)
        {
            return Identity;
        }
        float inv = 1f / Determinant;
        return new(D * inv, -B * inv, -C * inv, A * inv, ((C * F) - (D * E)) * inv, ((B * E) - (A * F)) * inv);
    }
}

public enum PathVerb : byte
{
    MoveTo,
    LineTo,
    QuadTo,
    CubicTo,
    Close,
}

/// <summary>A path in absolute coordinates: verbs plus points (1 for move/line, 2 quad, 3 cubic, 0 close).</summary>
public sealed class SvgPath
{
    internal readonly List<PathVerb> Verbs = [];
    internal readonly List<Vector2> Points = [];

    public bool IsEmpty => Verbs.Count == 0;

    public int VerbCount => Verbs.Count;

    public void MoveTo(Vector2 p)
    {
        Verbs.Add(PathVerb.MoveTo);
        Points.Add(p);
    }

    public void LineTo(Vector2 p)
    {
        Verbs.Add(PathVerb.LineTo);
        Points.Add(p);
    }

    public void QuadTo(Vector2 c, Vector2 p)
    {
        Verbs.Add(PathVerb.QuadTo);
        Points.Add(c);
        Points.Add(p);
    }

    public void CubicTo(Vector2 c1, Vector2 c2, Vector2 p)
    {
        Verbs.Add(PathVerb.CubicTo);
        Points.Add(c1);
        Points.Add(c2);
        Points.Add(p);
    }

    public void Close() => Verbs.Add(PathVerb.Close);

    /// <summary>The path flattened into polylines (in path units) with the given tolerance.</summary>
    public List<Polyline> Flatten(SvgTransform transform, float tolerance)
    {
        var result = new List<Polyline>();
        Polyline? current = null;
        int pi = 0;
        Vector2 pen = default, start = default;
        foreach (PathVerb verb in Verbs)
        {
            switch (verb)
            {
                case PathVerb.MoveTo:
                    pen = start = transform.Apply(Points[pi++]);
                    current = new Polyline();
                    current.Points.Add(pen);
                    result.Add(current);
                    break;
                case PathVerb.LineTo:
                {
                    Vector2 p = transform.Apply(Points[pi++]);
                    current = Ensure(current, pen, result);
                    current.Points.Add(p);
                    pen = p;
                    break;
                }
                case PathVerb.QuadTo:
                {
                    Vector2 c = transform.Apply(Points[pi++]);
                    Vector2 p = transform.Apply(Points[pi++]);
                    current = Ensure(current, pen, result);
                    FlattenCubic(pen, pen + (2f / 3f * (c - pen)), p + (2f / 3f * (c - p)), p, tolerance, current.Points);
                    pen = p;
                    break;
                }
                case PathVerb.CubicTo:
                {
                    Vector2 c1 = transform.Apply(Points[pi++]);
                    Vector2 c2 = transform.Apply(Points[pi++]);
                    Vector2 p = transform.Apply(Points[pi++]);
                    current = Ensure(current, pen, result);
                    FlattenCubic(pen, c1, c2, p, tolerance, current.Points);
                    pen = p;
                    break;
                }
                case PathVerb.Close:
                    if (current is not null)
                    {
                        current.Closed = true;
                        current = null;
                    }
                    pen = start;
                    break;
            }
        }
        return result;
    }

    private static Polyline Ensure(Polyline? current, Vector2 pen, List<Polyline> result)
    {
        if (current is not null)
        {
            return current;
        }
        // Drawing after a close starts a new subpath at the previous start point.
        var polyline = new Polyline();
        polyline.Points.Add(pen);
        result.Add(polyline);
        return polyline;
    }

    private static void FlattenCubic(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float tolerance, List<Vector2> output)
    {
        // Segment count from the second-difference bound (Wang's formula).
        Vector2 d1 = p0 - (2 * p1) + p2;
        Vector2 d2 = p1 - (2 * p2) + p3;
        float dd = MathF.Max(d1.Length(), d2.Length());
        int n = float.IsFinite(dd) ? (int)MathF.Ceiling(MathF.Sqrt(0.75f * dd / MathF.Max(tolerance, 1e-4f))) : 1;
        n = Math.Clamp(n, 1, 256);
        for (int i = 1; i < n; i++)
        {
            float t = (float)i / n;
            float mt = 1 - t;
            output.Add((mt * mt * mt * p0) + (3 * mt * mt * t * p1) + (3 * mt * t * t * p2) + (t * t * t * p3));
        }
        output.Add(p3);
    }

    /// <summary>Exact bounds (curve extrema, not control points) in path units.</summary>
    public (Vector2 Min, Vector2 Max)? Bounds()
    {
        if (Points.Count == 0)
        {
            return null;
        }
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        foreach (Polyline line in Flatten(SvgTransform.Identity, 0.01f))
        {
            foreach (Vector2 p in line.Points)
            {
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }
        }
        return (min, max);
    }
}

/// <summary>A flattened subpath.</summary>
public sealed class Polyline
{
    public List<Vector2> Points { get; } = [];

    public bool Closed { get; set; }
}
