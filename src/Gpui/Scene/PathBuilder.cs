using System.Numerics;
using Gpui.Util.Pooling;

namespace Gpui;

/// <summary>
/// Builds a filled vector path in logical pixels. Curves are flattened into line segments with a
/// tolerance of a quarter pixel, so renderers only rasterize polygons.
/// </summary>
public sealed partial class PathBuilder : IDisposable
{
    private const float Tolerance = 0.25f;
    private Vector2 _current;
    private Vector2 _start;
    private bool _open;

    public PooledList<Vector2> Vertices { get; } = new();

    public PooledList<int> ContourEnds { get; } = new();

    public FillRule FillRule { get; set; } = FillRule.NonZero;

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

    public PathBuilder QuadTo(Point<Pixels> control, Point<Pixels> to)
    {
        EnsureOpen();
        Vector2 p0 = _current, p1 = ToVector(control), p2 = ToVector(to);
        float dd = (p0 - (2 * p1) + p2).Length();
        int steps = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(dd / (8 * Tolerance))), 1, 256);
        for (int i = 1; i <= steps; i++)
        {
            float t = (float)i / steps;
            float mt = 1 - t;
            Vertices.Add((mt * mt * p0) + (2 * mt * t * p1) + (t * t * p2));
        }
        _current = p2;
        return this;
    }

    public PathBuilder CubicTo(Point<Pixels> control1, Point<Pixels> control2, Point<Pixels> to)
    {
        EnsureOpen();
        Vector2 p0 = _current, p1 = ToVector(control1), p2 = ToVector(control2), p3 = ToVector(to);
        float dd = MathF.Max((p0 - (2 * p1) + p2).Length(), (p1 - (2 * p2) + p3).Length());
        int steps = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(3 * dd / (4 * Tolerance))), 1, 256);
        for (int i = 1; i <= steps; i++)
        {
            float t = (float)i / steps;
            float mt = 1 - t;
            Vertices.Add((mt * mt * mt * p0) + (3 * mt * mt * t * p1) + (3 * mt * t * t * p2) + (t * t * t * p3));
        }
        _current = p3;
        return this;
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
