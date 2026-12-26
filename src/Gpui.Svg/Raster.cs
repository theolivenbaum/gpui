using System.Buffers;
using System.Numerics;

namespace Gpui.Svg;

public enum SvgFillRule : byte
{
    NonZero,
    EvenOdd,
}

/// <summary>
/// A scanline rasterizer with exact horizontal coverage and <see cref="SubScanlines"/> samples
/// per pixel row. Every sub-scanline resolves the real winding number of its spans, so fill rules
/// (and the union of overlapping stroke pieces) are exact, unlike signed-area accumulation, which
/// double-counts where overlapping edges share a pixel. Buffers are pooled; not thread-safe.
/// </summary>
internal sealed class Rasterizer : IDisposable
{
    private const int SubScanlines = 16;

    private struct Edge
    {
        public float X0, Y0, Y1, DxDy;
        public int Dir;
    }

    private Edge[] _edges = new Edge[64];
    private int _edgeCount;
    private int _width, _height;
    private float[] _row = [];
    private float[] _fill = [];
    private (float X, int Dir)[] _crossings = new (float, int)[64];
    private int[] _active = new int[64];

    public void Reset(int width, int height)
    {
        _width = width;
        _height = height;
        _edgeCount = 0;
        if (_row.Length < width + 2)
        {
            Return();
            _row = ArrayPool<float>.Shared.Rent(width + 2);
            _fill = ArrayPool<float>.Shared.Rent(width + 2);
        }
        Array.Clear(_row, 0, width + 2);
        Array.Clear(_fill, 0, width + 2);
    }

    public void AddPolygon(List<Vector2> points, SvgTransform transform)
    {
        if (points.Count < 2)
        {
            return;
        }
        Vector2 first = transform.Apply(points[0]);
        Vector2 previous = first;
        for (int i = 1; i < points.Count; i++)
        {
            Vector2 p = transform.Apply(points[i]);
            AddLine(previous, p);
            previous = p;
        }
        AddLine(previous, first);
    }

    public void AddLine(Vector2 a, Vector2 b)
    {
        if (a.Y == b.Y || !float.IsFinite(a.X + a.Y + b.X + b.Y))
        {
            return;
        }
        int dir = 1;
        if (a.Y > b.Y)
        {
            (a, b) = (b, a);
            dir = -1;
        }
        if (b.Y <= 0 || a.Y >= _height)
        {
            return;
        }
        if (_edgeCount == _edges.Length)
        {
            Array.Resize(ref _edges, _edges.Length * 2);
        }
        _edges[_edgeCount++] = new Edge { X0 = a.X, Y0 = a.Y, Y1 = b.Y, DxDy = (b.X - a.X) / (b.Y - a.Y), Dir = dir };
    }

    /// <summary>
    /// Writes coverage (0..1) under <paramref name="rule"/> into <paramref name="coverage"/>
    /// (width × height) for the returned row range and clears the edges. Rows outside the range
    /// are untouched; callers treat them as empty.
    /// </summary>
    public (int MinY, int MaxY) Resolve(SvgFillRule rule, Span<float> coverage)
    {
        int count = _edgeCount;
        _edgeCount = 0;
        if (count == 0)
        {
            return (0, -1);
        }
        Span<Edge> edges = _edges.AsSpan(0, count);
        edges.Sort(static (a, b) => a.Y0.CompareTo(b.Y0));
        float minYf = edges[0].Y0, maxYf = float.MinValue;
        foreach (ref Edge e in edges)
        {
            maxYf = MathF.Max(maxYf, e.Y1);
        }
        int minY = Math.Max(0, (int)MathF.Floor(minYf));
        int maxY = Math.Min(_height - 1, (int)MathF.Ceiling(maxYf) - 1);
        if (maxY < minY)
        {
            return (0, -1);
        }
        int next = 0;
        int activeCount = 0;
        const float Weight = 1f / SubScanlines;
        int w = _width;
        for (int y = minY; y <= maxY; y++)
        {
            // Retire finished edges, admit new ones.
            int keep = 0;
            for (int i = 0; i < activeCount; i++)
            {
                if (edges[_active[i]].Y1 > y)
                {
                    _active[keep++] = _active[i];
                }
            }
            activeCount = keep;
            while (next < count && edges[next].Y0 < y + 1)
            {
                if (edges[next].Y1 > y)
                {
                    if (activeCount == _active.Length)
                    {
                        Array.Resize(ref _active, _active.Length * 2);
                    }
                    _active[activeCount++] = next;
                }
                next++;
            }
            if (activeCount > _crossings.Length)
            {
                Array.Resize(ref _crossings, Math.Max(activeCount, _crossings.Length * 2));
            }
            for (int s = 0; s < SubScanlines; s++)
            {
                float sy = y + ((s + 0.5f) * Weight);
                int n = 0;
                for (int i = 0; i < activeCount; i++)
                {
                    ref Edge e = ref edges[_active[i]];
                    if (e.Y0 <= sy && sy < e.Y1)
                    {
                        _crossings[n++] = (e.X0 + ((sy - e.Y0) * e.DxDy), e.Dir);
                    }
                }
                if (n < 2)
                {
                    continue;
                }
                // Insertion sort: crossing lists are short and nearly sorted.
                for (int i = 1; i < n; i++)
                {
                    var c = _crossings[i];
                    int j = i - 1;
                    while (j >= 0 && _crossings[j].X > c.X)
                    {
                        _crossings[j + 1] = _crossings[j];
                        j--;
                    }
                    _crossings[j + 1] = c;
                }
                int winding = 0;
                float spanStart = 0;
                for (int i = 0; i < n; i++)
                {
                    bool wasInside = rule == SvgFillRule.NonZero ? winding != 0 : (winding & 1) != 0;
                    winding += _crossings[i].Dir;
                    bool isInside = rule == SvgFillRule.NonZero ? winding != 0 : (winding & 1) != 0;
                    if (!wasInside && isInside)
                    {
                        spanStart = _crossings[i].X;
                    }
                    else if (wasInside && !isInside)
                    {
                        AddSpan(spanStart, _crossings[i].X, Weight);
                    }
                }
            }
            // Resolve the row: partial contributions plus the running full-pixel fill.
            Span<float> output = coverage.Slice(y * w, w);
            float run = 0;
            for (int x = 0; x < w; x++)
            {
                run += _fill[x];
                output[x] = MathF.Min(_row[x] + run, 1);
            }
            Array.Clear(_row, 0, w + 2);
            Array.Clear(_fill, 0, w + 2);
        }
        return (minY, maxY);
    }

    private void AddSpan(float x0, float x1, float weight)
    {
        x0 = Math.Clamp(x0, 0, _width);
        x1 = Math.Clamp(x1, 0, _width);
        if (x1 <= x0)
        {
            return;
        }
        int i0 = (int)x0;
        int i1 = (int)x1;
        if (i0 == i1)
        {
            _row[i0] += (x1 - x0) * weight;
            return;
        }
        _row[i0] += (i0 + 1 - x0) * weight;
        // Whole pixels i0+1 .. i1-1 via a difference array.
        _fill[i0 + 1] += weight;
        _fill[i1] -= weight;
        _row[i1] += (x1 - i1) * weight;
    }

    private void Return()
    {
        if (_row.Length > 0)
        {
            ArrayPool<float>.Shared.Return(_row);
            ArrayPool<float>.Shared.Return(_fill);
            _row = [];
            _fill = [];
        }
    }

    public void Dispose() => Return();
}
