using System.Numerics;
using System.Runtime.InteropServices;
using Gpui.Util.Pooling;

namespace Gpui.Renderer.Vulkan;

/// <summary>One row band of a path: a run of <c>path_edges</c> (matches <c>uvec2</c> in common.glsl).</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct GpuPathBand(uint FirstEdge, uint EdgeCount)
{
    public const int Size = 8;
}

/// <summary>
/// Bins a path's edges into horizontal bands of pixel rows (one row each unless that copies too many edges), so the path
/// fragment shader sums only the edges that cross its row instead of every edge of the path.
/// Coverage of a pixel depends only on edges crossing its row (signed-area accumulation is
/// per row), so the result equals summing all edges.
/// </summary>
internal sealed class PathBinning
{
    /// <summary>
    /// The most edge copies a path may bin into before its bands grow taller (beyond
    /// <see cref="EdgeCopiesPerEdge"/> per edge): a band per row is fastest to shade, but copies
    /// every edge into each row it spans.
    /// </summary>
    public const int MinEdgeCopyBudget = 1 << 16;

    /// <summary>Edge copies allowed per edge before bands grow taller.</summary>
    public const int EdgeCopiesPerEdge = 8;

    /// <summary>The tallest band, in pixel rows.</summary>
    public const int MaxBandHeight = 64;

    private readonly PooledList<uint> _cursor = new();

    /// <summary>Edges of every binned path, band after band (x0, y0, x1, y1).</summary>
    public PooledList<Vector4> Edges { get; } = new();

    /// <summary>Bands of every binned path.</summary>
    public PooledList<GpuPathBand> Bands { get; } = new();

    public void Clear()
    {
        Edges.Clear();
        Bands.Clear();
    }

    /// <summary>
    /// The first pixel row and the number of rows the path's quad rasterizes (its bounds ∩
    /// content mask ∩ viewport, as <c>pixel_rect</c>), with a row of margin on each side so float
    /// rounding in the shader cannot land a pixel outside the bands.
    /// </summary>
    public static (int Row0, int RowCount) Rows(in Bounds<ScaledPixels> bounds, in ContentMask<ScaledPixels> mask, float viewportHeight)
    {
        float lo = MathF.Max(bounds.Origin.Y.Value, mask.Bounds.Origin.Y.Value);
        float hi = MathF.Min(bounds.Origin.Y.Value + bounds.Size.Height.Value, mask.Bounds.Origin.Y.Value + mask.Bounds.Size.Height.Value);
        if (!(hi > lo))
        {
            return (0, 0);
        }
        int row0 = Math.Max(0, (int)MathF.Floor(lo) - 1);
        int row1 = (int)Math.Min(MathF.Ceiling(hi) + 1, MathF.Ceiling(viewportHeight));
        return row1 <= row0 ? (0, 0) : (row0, row1 - row0);
    }

    /// <summary>
    /// The band height for a path: one row per band unless copying each edge into every row it
    /// spans would exceed the budget, then the smallest power of two that fits.
    /// </summary>
    public static int ChooseBandHeight(ReadOnlySpan<Vector2> vertices, ReadOnlySpan<int> contours, int row0, int rowCount)
    {
        float row1 = row0 + rowCount;
        double spans = 0;
        int edges = 0;
        int start = 0;
        foreach (int end in contours)
        {
            for (int i = start; i < end; i++)
            {
                Vector2 a = vertices[i], b = vertices[i + 1 < end ? i + 1 : start];
                float lo = MathF.Max(MathF.Min(a.Y, b.Y), row0), hi = MathF.Min(MathF.Max(a.Y, b.Y), row1);
                if (hi > lo)
                {
                    spans += hi - lo;
                    edges++;
                }
            }
            start = end;
        }
        double budget = Math.Max(MinEdgeCopyBudget, (double)EdgeCopiesPerEdge * edges);
        int height = 1;
        // Copies ≈ an edge per band it starts in, plus one per band boundary it crosses.
        while (height < MaxBandHeight && edges + (spans / height) > budget)
        {
            height *= 2;
        }
        return height;
    }

    /// <summary>
    /// Appends the bands for one path's closed contours covering <paramref name="rowCount"/> pixel
    /// rows from <paramref name="row0"/>; returns its first band, band count and band height.
    /// Horizontal edges cover nothing and are dropped.
    /// </summary>
    public (int FirstBand, int BandCount, int BandHeight) Bin(ReadOnlySpan<Vector2> vertices, ReadOnlySpan<int> contours, int row0, int rowCount)
    {
        int height = rowCount == 0 ? 1 : ChooseBandHeight(vertices, contours, row0, rowCount);
        int bandCount = (rowCount + height - 1) / height;
        return (Bin(vertices, contours, row0, bandCount, height), bandCount, height);
    }

    /// <summary>Appends <paramref name="bandCount"/> bands of <paramref name="bandHeight"/> rows; returns the first band's index.</summary>
    public int Bin(ReadOnlySpan<Vector2> vertices, ReadOnlySpan<int> contours, int row0, int bandCount, int bandHeight)
    {
        int firstBand = Bands.Count;
        if (bandCount == 0)
        {
            return firstBand;
        }
        _cursor.Clear();
        _cursor.EnsureCapacity(bandCount);
        for (int i = 0; i < bandCount; i++)
        {
            _cursor.Add(0);
        }
        Span<uint> counts = _cursor.AsSpan();

        // Pass 1: count each band's edges.
        int start = 0;
        foreach (int end in contours)
        {
            for (int i = start; i < end; i++)
            {
                if (BandRange(vertices[i], vertices[i + 1 < end ? i + 1 : start], row0, bandCount, bandHeight, out int b0, out int b1))
                {
                    for (int b = b0; b < b1; b++)
                    {
                        counts[b]++;
                    }
                }
            }
            start = end;
        }

        // Prefix sum into the band table; the counts become write cursors.
        uint edgeBase = (uint)Edges.Count;
        uint total = 0;
        for (int b = 0; b < bandCount; b++)
        {
            uint count = counts[b];
            Bands.Add(new GpuPathBand(edgeBase + total, count));
            counts[b] = edgeBase + total;
            total += count;
        }
        Edges.EnsureCapacity(Edges.Count + (int)total);
        for (uint i = 0; i < total; i++)
        {
            Edges.Add(default);
        }
        Span<Vector4> edges = Edges.AsSpan();

        // Pass 2: copy each edge into every band it crosses, in contour order.
        start = 0;
        foreach (int end in contours)
        {
            for (int i = start; i < end; i++)
            {
                Vector2 a = vertices[i];
                Vector2 c = vertices[i + 1 < end ? i + 1 : start];
                if (BandRange(a, c, row0, bandCount, bandHeight, out int b0, out int b1))
                {
                    var edge = new Vector4(a.X, a.Y, c.X, c.Y);
                    for (int b = b0; b < b1; b++)
                    {
                        edges[(int)counts[b]++] = edge;
                    }
                }
            }
            start = end;
        }
        return firstBand;
    }

    /// <summary>The bands [b0, b1) whose rows the edge a→b crosses.</summary>
    private static bool BandRange(Vector2 a, Vector2 b, int row0, int bandCount, int bandHeight, out int b0, out int b1)
    {
        if (a.Y == b.Y || float.IsNaN(a.Y) || float.IsNaN(b.Y))
        {
            b0 = b1 = 0;
            return false;
        }
        float lo = MathF.Min(a.Y, b.Y) - row0;
        float hi = MathF.Max(a.Y, b.Y) - row0;
        // Band k spans rows [k·H, (k+1)·H) relative to row0; it is crossed when hi > k·H and lo < (k+1)·H.
        b0 = (int)Math.Clamp(MathF.Floor(lo / bandHeight), 0, bandCount);
        b1 = (int)Math.Clamp(MathF.Ceiling(hi / bandHeight), 0, bandCount);
        return b1 > b0;
    }
}
