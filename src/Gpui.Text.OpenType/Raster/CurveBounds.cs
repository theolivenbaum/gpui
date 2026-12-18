using System.Numerics;

namespace Gpui.Text.OpenType.Raster;

/// <summary>
/// Exact device-space bounds of an outline: endpoints plus the axis extrema of each quadratic
/// and cubic segment, solved analytically. Much cheaper than flattening just to measure.
/// </summary>
internal struct CurveBounds(OutlineTransform transform) : IGlyphOutlineSink
{
    private readonly OutlineTransform _t = transform;
    private Vector2 _current;
    public Vector2 Min = new(float.MaxValue);
    public Vector2 Max = new(float.MinValue);
    public bool Any;

    private void Include(Vector2 p)
    {
        Min = Vector2.Min(Min, p);
        Max = Vector2.Max(Max, p);
        Any = true;
    }

    public void MoveTo(float x, float y)
    {
        _current = _t.Apply(x, y);
        Include(_current);
    }

    public void LineTo(float x, float y)
    {
        _current = _t.Apply(x, y);
        Include(_current);
    }

    public void QuadraticTo(float cx, float cy, float x, float y)
    {
        Vector2 p0 = _current, p1 = _t.Apply(cx, cy), p2 = _t.Apply(x, y);
        Include(p2);
        // B'(t) = 0 at t = (p0 - p1) / (p0 - 2 p1 + p2), per axis.
        Vector2 denominator = p0 - (2 * p1) + p2;
        QuadExtremum(p0.X, p1.X, denominator.X, p0, p1, p2);
        QuadExtremum(p0.Y, p1.Y, denominator.Y, p0, p1, p2);
        _current = p2;
    }

    private void QuadExtremum(float a, float b, float denominator, Vector2 p0, Vector2 p1, Vector2 p2)
    {
        if (denominator == 0)
        {
            return;
        }
        float t = (a - b) / denominator;
        if (t > 0 && t < 1)
        {
            float mt = 1 - t;
            Include((mt * mt * p0) + (2 * mt * t * p1) + (t * t * p2));
        }
    }

    public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y)
    {
        Vector2 p0 = _current, p1 = _t.Apply(c1x, c1y), p2 = _t.Apply(c2x, c2y), p3 = _t.Apply(x, y);
        Include(p3);
        CubicExtrema(p0.X, p1.X, p2.X, p3.X, p0, p1, p2, p3);
        CubicExtrema(p0.Y, p1.Y, p2.Y, p3.Y, p0, p1, p2, p3);
        _current = p3;
    }

    private void CubicExtrema(float a, float b, float c, float d, Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3)
    {
        // B'(t)/3 = (b-a)(1-t)^2 + 2(c-b)(1-t)t + (d-c)t^2 = A t^2 + B t + C.
        float qa = (-a) + (3 * b) - (3 * c) + d;
        float qb = 2 * (a - (2 * b) + c);
        float qc = b - a;
        if (MathF.Abs(qa) < 1e-12f)
        {
            if (qb != 0)
            {
                IncludeCubicAt(-qc / qb, p0, p1, p2, p3);
            }
            return;
        }
        float discriminant = (qb * qb) - (4 * qa * qc);
        if (discriminant < 0)
        {
            return;
        }
        float root = MathF.Sqrt(discriminant);
        IncludeCubicAt((-qb + root) / (2 * qa), p0, p1, p2, p3);
        IncludeCubicAt((-qb - root) / (2 * qa), p0, p1, p2, p3);
    }

    private void IncludeCubicAt(float t, Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3)
    {
        if (t <= 0 || t >= 1)
        {
            return;
        }
        float mt = 1 - t;
        Include((mt * mt * mt * p0) + (3 * mt * mt * t * p1) + (3 * mt * t * t * p2) + (t * t * t * p3));
    }

    public void Close()
    {
    }
}
