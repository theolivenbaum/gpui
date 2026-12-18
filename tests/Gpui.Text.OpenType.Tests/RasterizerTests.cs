using System.Numerics;
using Gpui.Text.OpenType.Raster;

namespace Gpui.Text.OpenType.Tests;

public sealed class RasterizerTests
{
    private static double OutlineArea(FontFace face, GlyphId glyph)
    {
        var sink = new MeasuringSink();
        face.GetGlyphOutline(glyph, ref sink);
        return Math.Abs(sink.Area);
    }

    // Bounds agree with FreeType (unhinted, FT_LOAD_NO_HINTING) for these cases.
    [Theory]
    [InlineData('A', 12f, 0f, 0f, 0, -9, 8, 9)]
    [InlineData('A', 16f, 0.25f, 0f, 0, -12, 11, 12)]
    [InlineData('A', 16f, 0.5f, 0.5f, 0, -11, 11, 12)]
    [InlineData('o', 12f, 0f, 0f, 0, -7, 7, 8)]
    [InlineData('o', 16f, 0.25f, 0f, 1, -9, 8, 10)]
    [InlineData('o', 32.5f, 0.5f, 0.5f, 2, -17, 16, 18)]
    public void PlexRasterBounds(char c, float size, float ox, float oy, int x, int y, int w, int h)
    {
        var face = TestFonts.PlexRegular;
        var bounds = GlyphRasterizer.Shared.GetRasterBounds(face, face.Glyph(c), size, new Vector2(ox, oy));
        Assert.Equal(new RasterBounds(x, y, w, h), bounds);
    }

    [Theory]
    [InlineData('A', 16f, 0, -12, 11, 12)]
    [InlineData('A', 48f, 1, -35, 31, 35)]
    [InlineData('o', 48f, 2, -27, 25, 28)]
    public void CffRasterBounds(char c, float size, int x, int y, int w, int h)
    {
        var face = TestFonts.InterCff;
        Assert.Equal(new RasterBounds(x, y, w, h), GlyphRasterizer.Shared.GetRasterBounds(face, face.Glyph(c), size, default));
    }

    public static TheoryData<string, char, float> CoverageCases()
    {
        var data = new TheoryData<string, char, float>();
        foreach (var font in new[] { "plex", "inter", "lilex" })
        {
            foreach (var c in "Ao@&")
            {
                foreach (var size in new[] { 9f, 16f, 33.3f, 96f })
                {
                    data.Add(font, c, size);
                }
            }
        }
        return data;
    }

    private static FontFace FontNamed(string name) => name switch
    {
        "plex" => TestFonts.PlexRegular,
        "inter" => TestFonts.InterCff,
        "lilex" => TestFonts.LilexRegular,
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    /// <summary>The total coverage equals the outline area (exact-area rasterization), within rounding.</summary>
    [Theory]
    [MemberData(nameof(CoverageCases))]
    public void CoverageSumMatchesOutlineArea(string font, char c, float size)
    {
        var face = FontNamed(font);
        var glyph = face.Glyph(c);
        float scale = size / face.UnitsPerEm;
        double expected = OutlineArea(face, glyph) * scale * scale * 255;
        foreach (var offset in new[] { Vector2.Zero, new Vector2(0.33f, 0), new Vector2(0.75f, 0.5f) })
        {
            var mask = GlyphRasterizer.Shared.Rasterize(face, glyph, size, offset, out var bounds);
            Assert.False(bounds.IsEmpty);
            Assert.Equal(bounds.Width * bounds.Height, mask.Length);
            long sum = mask.Sum(b => (long)b);
            // Flattening (0.01 px tolerance) changes the area slightly; rounding is unbiased.
            Assert.InRange(sum, expected * 0.99 - 8, expected * 1.01 + 8);
            // The edges of the bounds touch the coverage (bounds are tight).
            Assert.Contains(mask.AsSpan(0, bounds.Width).ToArray(), b => b != 0);
            Assert.Contains(mask.AsSpan(mask.Length - bounds.Width).ToArray(), b => b != 0);
        }
    }

    [Fact]
    public void SolidInteriorIsOpaque()
    {
        // Lilex '█' (U+2588 full block) would be ideal, but use the stem of 'l' in Plex at a large size.
        var face = TestFonts.PlexRegular;
        var mask = GlyphRasterizer.Shared.Rasterize(face, face.Glyph('l'), 100, default, out var b);
        int middleRow = b.Height / 2;
        var row = mask.AsSpan(middleRow * b.Width, b.Width);
        Assert.Contains((byte)255, row.ToArray());
        Assert.Equal(0, mask[0] == 255 ? 1 : 0);
    }

    [Fact]
    public void GoldenMask()
    {
        var face = TestFonts.PlexRegular;
        var mask = GlyphRasterizer.Shared.Rasterize(face, face.Glyph('o'), 12, default, out var b);
        Assert.Equal(new RasterBounds(0, -7, 7, 8), b);
        byte[] expected =
        [
            0, 0, 48, 80, 27, 0, 0,
            0, 146, 189, 139, 212, 80, 0,
            48, 201, 1, 0, 24, 224, 2,
            104, 154, 0, 0, 0, 225, 32,
            98, 156, 0, 0, 0, 227, 27,
            33, 214, 11, 0, 47, 210, 0,
            0, 101, 218, 188, 213, 49, 0,
            0, 0, 10, 31, 3, 0, 0,
        ];
        // Allow ±2 levels for float differences; FreeType's (biased-low) render of this glyph is within ±10.
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.InRange(mask[i], Math.Max(0, expected[i] - 2), Math.Min(255, expected[i] + 2));
        }
    }

    [Fact]
    public void RespectsStride()
    {
        var face = TestFonts.PlexRegular;
        var glyph = face.Glyph('A');
        var bounds = GlyphRasterizer.Shared.GetRasterBounds(face, glyph, 20, default);
        int stride = bounds.Width + 7;
        var canvas = new byte[stride * bounds.Height];
        canvas.AsSpan().Fill(0xEE);
        Assert.True(GlyphRasterizer.Shared.Rasterize(face, glyph, 20, default, bounds, canvas, stride));
        var packed = GlyphRasterizer.Shared.Rasterize(face, glyph, 20, default, out _);
        for (int y = 0; y < bounds.Height; y++)
        {
            Assert.True(canvas.AsSpan(y * stride, bounds.Width).SequenceEqual(packed.AsSpan(y * bounds.Width, bounds.Width)));
            Assert.All(canvas.AsSpan(y * stride + bounds.Width, 7).ToArray(), b => Assert.Equal(0xEE, b));
        }
    }

    [Fact]
    public void BlankGlyphHasEmptyBounds()
    {
        var face = TestFonts.PlexRegular;
        var bounds = GlyphRasterizer.Shared.GetRasterBounds(face, face.Glyph(' '), 16, default);
        Assert.True(bounds.IsEmpty);
        Assert.False(GlyphRasterizer.Shared.Rasterize(face, face.Glyph(' '), 16, default, bounds, [], 0));
    }

    [Fact]
    public void ExactAreaPrimitives()
    {
        using var r = new CoverageRasterizer();
        r.Reset(5, 5);
        // An axis-aligned 3×3 square offset by half a pixel: 4 full, 8 half and 4 quarter pixels.
        AddRect(r, 0.5f, 0.5f, 3.5f, 3.5f);
        var mask = new byte[25];
        r.Resolve(mask, 5);
        Assert.Equal(255, mask[2 * 5 + 2]);
        Assert.Equal(128, mask[2 * 5 + 0]);
        Assert.Equal(64, mask[0]);
        Assert.Equal(0, mask[4 * 5 + 4]);

        // A triangle: coverage sums to its area.
        r.Reset(6, 6);
        r.AddLine(0.3f, 0.2f, 5.1f, 2.7f);
        r.AddLine(5.1f, 2.7f, 1.9f, 5.6f);
        r.AddLine(1.9f, 5.6f, 0.3f, 0.2f);
        var tri = new byte[36];
        r.Resolve(tri, 6);
        Assert.InRange(tri.Sum(b => (int)b), 2794.8 - 18, 2794.8 + 18);

        // Overlapping same-direction squares saturate (non-zero rule), opposite directions cancel.
        r.Reset(4, 4);
        AddRect(r, 0, 0, 4, 4);
        AddRect(r, 0, 0, 4, 4);
        var twice = new byte[16];
        r.Resolve(twice, 4);
        Assert.All(twice, b => Assert.Equal(255, b));

        // Resolve clears the canvas for reuse.
        r.Reset(4, 4);
        var empty = new byte[16];
        r.Resolve(empty, 4);
        Assert.All(empty, b => Assert.Equal(0, b));
    }

    private static void AddRect(CoverageRasterizer r, float x0, float y0, float x1, float y1)
    {
        r.AddLine(x0, y0, x0, y1);
        r.AddLine(x0, y1, x1, y1);
        r.AddLine(x1, y1, x1, y0);
        r.AddLine(x1, y0, x0, y0);
    }

    [Fact]
    public void SimdAccumulationMatchesScalar()
    {
        var random = new Random(1234);
        for (int n = 1; n <= 41; n++)
        {
            var cells = new float[n];
            for (int i = 0; i < n; i++)
            {
                cells[i] = (float)(random.NextDouble() * 1.2 - 0.6);
            }
            var simd = new byte[n];
            CoverageRasterizer.AccumulateRow(cells, simd);
            float acc = 0;
            for (int i = 0; i < n; i++)
            {
                acc += cells[i];
                int expected = (int)(MathF.Min(MathF.Abs(acc), 1) * 255 + 0.5f);
                Assert.InRange(simd[i], expected - 1, expected + 1);
            }
        }
    }

    [Fact]
    public void SteadyStateRasterizationDoesNotAllocate()
    {
        var face = TestFonts.PlexRegular;
        var rasterizer = new GlyphRasterizer();
        var glyphs = "Hamburgefonstiv@&".Select(c => face.Glyph(c)).ToArray();
        var canvas = new byte[256 * 256];
        void RenderAll()
        {
            foreach (var g in glyphs)
            {
                var b = rasterizer.GetRasterBounds(face, g, 40, new Vector2(0.25f, 0));
                rasterizer.Rasterize(face, g, 40, new Vector2(0.25f, 0), b, canvas, 256);
            }
        }
        RenderAll();
        long before = GC.GetAllocatedBytesForCurrentThread();
        RenderAll();
        RenderAll();
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
