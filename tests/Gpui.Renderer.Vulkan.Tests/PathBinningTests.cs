using System.Numerics;
using static Gpui.Renderer.Vulkan.Tests.RenderComparison;

namespace Gpui.Renderer.Vulkan.Tests;

/// <summary>Paths are binned into row bands so each pixel sums only the edges crossing its row.</summary>
public sealed class PathBinningTests(VulkanFixture fixture, ITestOutputHelper output)
{
    private readonly RenderComparison _compare = new(fixture, output);

    /// <summary>A closed polygon of <paramref name="n"/> points on a wobbly circle.</summary>
    private static Vector2[] Wobble(int n, float cx, float cy, float r, float wobble)
    {
        var points = new Vector2[n];
        for (int i = 0; i < n; i++)
        {
            float a = i * 2 * MathF.PI / n;
            float rr = r + (wobble * MathF.Sin(a * 17));
            points[i] = new(cx + (rr * MathF.Cos(a)), cy + (rr * MathF.Sin(a)));
        }
        return points;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void EveryBandHoldsExactlyTheEdgesCrossingItsRows(int bandHeight)
    {
        Vector2[] vertices = [.. Wobble(300, 100, 80, 60, 9), new(10, 10), new(40, 10), new(40, 30.5f)];
        int[] contours = [300, 303];
        var binning = new PathBinning();
        (int row0, int rows) = PathBinning.Rows(Rect(0, 0, 200, 160), Mask(200, 150), 140);
        Assert.Equal((0, 140), (row0, rows));
        int bands = (rows + bandHeight - 1) / bandHeight;
        int first = binning.Bin(vertices, contours, row0, bands, bandHeight);
        Assert.Equal(0, first);
        Assert.Equal(bands, binning.Bands.Count);

        int start = 0;
        var all = new List<Vector4>();
        foreach (int end in contours)
        {
            for (int i = start; i < end; i++)
            {
                Vector2 a = vertices[i], b = vertices[i + 1 < end ? i + 1 : start];
                all.Add(new(a.X, a.Y, b.X, b.Y));
            }
            start = end;
        }
        int binned = 0;
        for (int band = 0; band < bands; band++)
        {
            float top = row0 + (band * bandHeight), bottom = top + bandHeight;
            Vector4[] expected = [.. all.Where(e => e.Y != e.W && MathF.Max(e.Y, e.W) > top && MathF.Min(e.Y, e.W) < bottom)];
            GpuPathBand entry = binning.Bands[band];
            Vector4[] actual = binning.Edges.AsSpan((int)entry.FirstEdge, (int)entry.EdgeCount).ToArray();
            Assert.Equal(expected, actual);
            binned += actual.Length;
        }
        Assert.Equal(binning.Edges.Count, binned);
        // A band holds a small share of the 303 edges.
        Assert.True(binned < all.Count * bands / 8, $"{binned} binned edges for {all.Count} edges in {bands} bands");
        Assert.True(binned >= all.Count - 1, "every non-horizontal edge is in some band");
    }

    [Fact]
    public void RowsFollowTheClippedQuadWithAMargin()
    {
        Assert.Equal((9, 16), PathBinning.Rows(Rect(0, 10.5f, 50, 13), Mask(100, 100), 100));
        Assert.Equal((0, 0), PathBinning.Rows(Rect(0, 10, 50, 10), Mask(100, 5, 0, 30), 100));
        // Offscreen rows below the viewport are not binned.
        Assert.Equal((0, 100), PathBinning.Rows(Rect(0, -50, 50, 500), Mask(1000, 1000, 0, -500), 100));
    }

    [Fact]
    public void BandsGrowTallerOnlyWhenRowBandsWouldCopyTooManyEdges()
    {
        // Small paths (icons, charts) get a band per row.
        Vector2[] ring = Wobble(64, 50, 50, 40, 3);
        Assert.Equal(1, PathBinning.ChooseBandHeight(ring, [ring.Length], 0, 100));
        // 4,000 zigzag edges spanning 1,000 rows each would copy 4M edges into row bands.
        var zigzag = new Vector2[4000];
        for (int i = 0; i < zigzag.Length; i++)
        {
            zigzag[i] = new(i * 0.25f, i % 2 == 0 ? 0 : 1000);
        }
        int height = PathBinning.ChooseBandHeight(zigzag, [zigzag.Length], 0, 1000);
        Assert.True(height > 1 && height <= PathBinning.MaxBandHeight, $"band height {height}");
        Assert.True(4000 * (1000.0 / height) <= Math.Max(PathBinning.MinEdgeCopyBudget, 4000 * PathBinning.EdgeCopiesPerEdge) || height == PathBinning.MaxBandHeight);
        var binning = new PathBinning();
        (_, int bands, int chosen) = binning.Bin(zigzag, [zigzag.Length], 0, 1000);
        Assert.Equal(height, chosen);
        Assert.Equal((1000 + height - 1) / height, bands);
    }

    [Fact]
    public void LargePathsWithManyEdgesMatchSoftware() => _compare.AssertMatches(nameof(LargePathsWithManyEdgesMatchSoftware), 320, 240, (s, _) =>
    {
        foreach ((Vector2[] points, FillRule rule, uint color) in new[]
        {
            (Wobble(2000, 160, 120, 140, 12), FillRule.NonZero, 0x3355ffccu),
            (Wobble(997, 60, 200, 90, 30), FillRule.EvenOdd, 0xdd220099u),
        })
        {
            using var path = new PathBuilder { FillRule = rule };
            path.MoveTo(new(new(points[0].X), new(points[0].Y)));
            for (int i = 1; i < points.Length; i++)
            {
                path.LineTo(new(new(points[i].X), new(points[i].Y)));
            }
            path.Close();
            s.InsertPath(path.Vertices.AsReadOnlySpan(), path.ContourEnds.AsReadOnlySpan(), Rgba(color), rule, Mask(320, 240));
        }
    });
}
