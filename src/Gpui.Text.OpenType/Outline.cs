using System.Numerics;
using System.Runtime.CompilerServices;

namespace Gpui.Text.OpenType;

/// <summary>
/// Receives a glyph outline. Coordinates are in font units with y pointing up unless the
/// producer documents otherwise. Each contour starts with <see cref="MoveTo"/> and ends with
/// <see cref="Close"/>. Implement it on a struct and pass it by <c>ref</c> to avoid boxing.
/// </summary>
public interface IGlyphOutlineSink
{
    void MoveTo(float x, float y);

    void LineTo(float x, float y);

    void QuadraticTo(float cx, float cy, float x, float y);

    void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y);

    void Close();
}

/// <summary>An affine transform <c>x' = A·x + C·y + E</c>, <c>y' = B·x + D·y + F</c>.</summary>
public readonly record struct OutlineTransform(float A, float B, float C, float D, float E, float F)
{
    public static OutlineTransform Identity => new(1, 0, 0, 1, 0, 0);

    public bool IsIdentity => A == 1 && B == 0 && C == 0 && D == 1 && E == 0 && F == 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector2 Apply(float x, float y) => new(A * x + C * y + E, B * x + D * y + F);

    /// <summary>Returns the transform that applies <paramref name="inner"/> first and then this one.</summary>
    public OutlineTransform Compose(in OutlineTransform inner) => new(
        A * inner.A + C * inner.B,
        B * inner.A + D * inner.B,
        A * inner.C + C * inner.D,
        B * inner.C + D * inner.D,
        A * inner.E + C * inner.F + E,
        B * inner.E + D * inner.F + F);
}

/// <summary>Computes the control-point bounding box of an outline.</summary>
public struct BoundsSink : IGlyphOutlineSink
{
    private float _xMin, _yMin, _xMax, _yMax;
    private bool _any;

    public readonly bool IsEmpty => !_any;

    public readonly GlyphBounds Bounds => _any ? new GlyphBounds(_xMin, _yMin, _xMax, _yMax) : default;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Add(float x, float y)
    {
        if (!_any)
        {
            _xMin = _xMax = x;
            _yMin = _yMax = y;
            _any = true;
            return;
        }
        _xMin = MathF.Min(_xMin, x);
        _yMin = MathF.Min(_yMin, y);
        _xMax = MathF.Max(_xMax, x);
        _yMax = MathF.Max(_yMax, y);
    }

    public void MoveTo(float x, float y) => Add(x, y);

    public void LineTo(float x, float y) => Add(x, y);

    public void QuadraticTo(float cx, float cy, float x, float y)
    {
        Add(cx, cy);
        Add(x, y);
    }

    public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y)
    {
        Add(c1x, c1y);
        Add(c2x, c2y);
        Add(x, y);
    }

    public readonly void Close() { }
}
