using System.Numerics;
using Gpui.Util.Pooling;

namespace Gpui;

/// <summary>
/// Builds a filled vector path in logical pixels. Curves are flattened into line segments within
/// <see cref="Tolerance"/> of the curve, so renderers only rasterize polygons. The original keeps
/// curves as quadratics and covers them exactly; a coarser polygon (the chords lie inside the curve)
/// shrinks circles and shifts stroked curves by a visible fraction of a pixel.
/// </summary>
public sealed partial class PathBuilder : IDisposable
{
    /// <summary>The maximum distance, in logical pixels, between a curve and its flattened chords.</summary>
    internal const float Tolerance = 0.02f;
    private Vector2 _current;
    private Vector2 _start;
    private bool _open;

    public PooledList<Vector2> Vertices { get; } = new();

    public PooledList<int> ContourEnds { get; } = new();

    /// <summary>How a fill treats overlapping contours: even-odd by default, as Rust's <c>FillOptions::default()</c>.</summary>
    public FillRule FillRule { get; set; } = FillRule.EvenOdd;

    public PathBuilder MoveTo(Point<Pixels> point)
    {
        EndContour(closed: false);
        _current = _start = ToVector(point);
        Vertices.Add(_current);
        _open = true;
        return this;
    }

    public PathBuilder LineTo(Point<Pixels> point)
    {
        EnsureOpen();
        _current = ToVector(point);
        Vertices.Add(_current);
        return this;
    }

    public PathBuilder QuadTo(Point<Pixels> control, Point<Pixels> to) => QuadTo(ToVector(control), ToVector(to));

    private PathBuilder QuadTo(Vector2 control, Vector2 to)
    {
        EnsureOpen();
        Vector2 p0 = _current, p1 = control, p2 = to;
        float dd = (p0 - (2 * p1) + p2).Length();
        int steps = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(dd / (4 * Tolerance))), 1, 1024);
        for (int i = 1; i <= steps; i++)
        {
            float t = (float)i / steps;
            float mt = 1 - t;
            Vertices.Add(i == steps ? p2 : (mt * mt * p0) + (2 * mt * t * p1) + (t * t * p2));
        }
        _current = p2;
        return this;
    }

    /// <summary>
    /// A cubic Bézier to <paramref name="to"/>. A filled path approximates it with quadratics within a
    /// quarter pixel first, as the original does (lyon's <c>for_each_quadratic_bezier</c>, in
    /// <c>Outline::cubic_to</c>); a stroke follows the cubic itself, as tiny-skia's stroker does. Set
    /// the stroke style before adding cubics.
    /// </summary>
    public PathBuilder CubicTo(Point<Pixels> control1, Point<Pixels> control2, Point<Pixels> to)
    {
        EnsureOpen();
        Vector2 p0 = _current, p1 = ToVector(control1), p2 = ToVector(control2), p3 = ToVector(to);
        if (!IsStroke)
        {
            ForEachQuadratic(p0, p1, p2, p3, QuadraticTolerance, this);
            return this;
        }
        float dd = MathF.Max((p0 - (2 * p1) + p2).Length(), (p1 - (2 * p2) + p3).Length());
        int steps = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(3 * dd / (4 * Tolerance))), 1, 1024);
        for (int i = 1; i <= steps; i++)
        {
            float t = (float)i / steps;
            float mt = 1 - t;
            Vertices.Add(i == steps ? p3 : (mt * mt * mt * p0) + (3 * mt * mt * t * p1) + (3 * mt * t * t * p2) + (t * t * t * p3));
        }
        _current = p3;
        return this;
    }

    /// <summary>The original's error bound for approximating a filled cubic with quadratics (<c>Outline::cubic_to</c>).</summary>
    internal const float QuadraticTolerance = 0.25f;

    /// <summary>
    /// lyon's <c>CubicBezierSegment::for_each_quadratic_bezier_with_t</c>: equal parameter ranges, each
    /// approximated by the quadratic whose control point averages the two tangent-preserving ones.
    /// </summary>
    internal static void ForEachQuadratic(Vector2 from, Vector2 ctrl1, Vector2 ctrl2, Vector2 to, float tolerance, PathBuilder target)
    {
        int n = NumQuadratics(from, ctrl1, ctrl2, to, tolerance);
        if (n == 1)
        {
            Vector2 c1 = ((ctrl1 * 3) - from) * 0.5f;
            Vector2 c2 = ((ctrl2 * 3) - to) * 0.5f;
            target.QuadTo((c1 + c2) * 0.5f, to);
            return;
        }
        Vector2 a = to - from + ((ctrl1 - ctrl2) * 3);
        Vector2 b = (from - (ctrl1 * 2) + ctrl2) * 3;
        Vector2 c = (ctrl1 - from) * 3;
        float h = 1f / n;
        float quarterH = h * 0.25f;
        Vector2 p0 = from, d0 = c;
        for (int i = 1; i < n; i++)
        {
            float t1 = h * i;
            Vector2 p1 = from + ((c + ((b + (a * t1)) * t1)) * t1);
            Vector2 d1 = c + (((b * 2) + (a * (3 * t1))) * t1);
            target.QuadTo(Vector2.Lerp(p0, p1, 0.5f) + ((d0 - d1) * quarterH), p1);
            p0 = p1;
            d0 = d1;
        }
        Vector2 dEnd = (to - ctrl2) * 3;
        target.QuadTo(Vector2.Lerp(p0, to, 0.5f) + ((d0 - dEnd) * quarterH), to);
    }

    /// <summary>lyon's <c>CubicBezierSegment::num_quadratics</c>.</summary>
    internal static int NumQuadratics(Vector2 from, Vector2 ctrl1, Vector2 ctrl2, Vector2 to, float tolerance)
    {
        float x = from.X - (3 * ctrl1.X) + (3 * ctrl2.X) - to.X;
        float y = from.Y - (3 * ctrl1.Y) + (3 * ctrl2.Y) - to.Y;
        float err = ((x * x) + (y * y)) / (432f * tolerance * tolerance);
        for (int i = 1; i <= 16; i++)
        {
            if (err <= MathF.Pow(i, 6))
            {
                return i;
            }
        }
        return Math.Max(1, (int)MathF.Ceiling(MathF.Pow(err, 1f / 6)));
    }

    /// <summary>Closes the current contour.</summary>
    public PathBuilder Close()
    {
        EndContour(closed: true);
        return this;
    }

    private void EndContour(bool closed)
    {
        if (_open)
        {
            ContourEnds.Add(Vertices.Count);
            _contourClosed.Add(closed);
            _current = _start;
            _open = false;
        }
    }

    private void EnsureOpen()
    {
        if (!_open)
        {
            MoveTo(new Point<Pixels>(_current.X, _current.Y));
        }
    }

    private static Vector2 ToVector(Point<Pixels> p) => new(p.X.Value, p.Y.Value);

    public void Dispose()
    {
        Vertices.Dispose();
        ContourEnds.Dispose();
    }
}
