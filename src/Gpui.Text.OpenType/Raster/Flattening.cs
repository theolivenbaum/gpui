using System.Runtime.CompilerServices;

namespace Gpui.Text.OpenType.Raster;

/// <summary>Receives straight line segments in device space.</summary>
public interface ILineSink
{
    void AddLine(float x0, float y0, float x1, float y1);
}

/// <summary>
/// An outline sink that applies an affine transform and flattens quadratic and cubic curves into
/// line segments within <see cref="Tolerance"/> device pixels, forwarding them to <see cref="Lines"/>.
/// </summary>
public struct FlatteningSink<TLines> : IGlyphOutlineSink
    where TLines : ILineSink
{
    /// <summary>Maximum distance between a curve and its flattened chords, in device pixels.</summary>
    public const float Tolerance = 0.01f;
    private const int MaxSegments = 128;

    public TLines Lines;
    private readonly OutlineTransform _t;
    private float _x, _y, _startX, _startY;
    private bool _open;

    public FlatteningSink(TLines lines, in OutlineTransform transform)
    {
        Lines = lines;
        _t = transform;
    }

    public void MoveTo(float x, float y)
    {
        Close();
        var p = _t.Apply(x, y);
        _x = _startX = p.X;
        _y = _startY = p.Y;
        _open = true;
    }

    public void LineTo(float x, float y)
    {
        var p = _t.Apply(x, y);
        Line(p.X, p.Y);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Line(float x, float y)
    {
        Lines.AddLine(_x, _y, x, y);
        _x = x;
        _y = y;
    }

    public void QuadraticTo(float cx, float cy, float x, float y)
    {
        var c = _t.Apply(cx, cy);
        var p = _t.Apply(x, y);
        float x0 = _x, y0 = _y;
        float ddx = x0 - 2 * c.X + p.X;
        float ddy = y0 - 2 * c.Y + p.Y;
        float dd = MathF.Sqrt(ddx * ddx + ddy * ddy);
        int n = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(dd / (4 * Tolerance))), 1, MaxSegments);
        float step = 1f / n;
        for (int i = 1; i < n; i++)
        {
            float t = i * step;
            float mt = 1 - t;
            float a = mt * mt, b = 2 * mt * t, d = t * t;
            Line(a * x0 + b * c.X + d * p.X, a * y0 + b * c.Y + d * p.Y);
        }
        Line(p.X, p.Y);
    }

    public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y)
    {
        var c1 = _t.Apply(c1x, c1y);
        var c2 = _t.Apply(c2x, c2y);
        var p = _t.Apply(x, y);
        float x0 = _x, y0 = _y;
        float ax = x0 - 2 * c1.X + c2.X, ay = y0 - 2 * c1.Y + c2.Y;
        float bx = c1.X - 2 * c2.X + p.X, by = c1.Y - 2 * c2.Y + p.Y;
        float dd = MathF.Sqrt(MathF.Max(ax * ax + ay * ay, bx * bx + by * by));
        int n = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(0.75f * dd / Tolerance)), 1, MaxSegments);
        float step = 1f / n;
        for (int i = 1; i < n; i++)
        {
            float t = i * step;
            float mt = 1 - t;
            float a = mt * mt * mt, b = 3 * mt * mt * t, c = 3 * mt * t * t, d = t * t * t;
            Line(a * x0 + b * c1.X + c * c2.X + d * p.X, a * y0 + b * c1.Y + c * c2.Y + d * p.Y);
        }
        Line(p.X, p.Y);
    }

    public void Close()
    {
        if (!_open)
        {
            return;
        }
        if (_x != _startX || _y != _startY)
        {
            Line(_startX, _startY);
        }
        _open = false;
    }
}

/// <summary>Tracks the bounding box of flattened lines.</summary>
public struct LineBounds : ILineSink
{
    public float XMin, YMin, XMax, YMax;
    public bool Any;

    public void AddLine(float x0, float y0, float x1, float y1)
    {
        if (!Any)
        {
            XMin = XMax = x0;
            YMin = YMax = y0;
            Any = true;
        }
        XMin = MathF.Min(XMin, MathF.Min(x0, x1));
        XMax = MathF.Max(XMax, MathF.Max(x0, x1));
        YMin = MathF.Min(YMin, MathF.Min(y0, y1));
        YMax = MathF.Max(YMax, MathF.Max(y0, y1));
    }
}
