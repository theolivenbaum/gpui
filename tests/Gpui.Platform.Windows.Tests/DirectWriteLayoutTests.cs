using Gpui.Platform.Windows.DirectWrite;
using Gpui.Text;
using HarfBuzz.Collection;

namespace Gpui.Platform.Windows.Tests;

/// <summary>
/// The DirectWrite text system's pure logic, on every OS: cluster maps, the glyph runs <c>IDWriteTextLayout::Draw</c>
/// reports turned into a <see cref="LineLayout"/>, features, line separators and color glyph blending. Where the
/// DirectWrite runs would come from a real layout, they are recorded from HarfBuzz.Net's shaping of the same text in
/// DirectWrite's form (glyphs in logical order, a right-to-left run's origin at its right edge, a cluster map), so the
/// mapping must give back HarfBuzz.Net's layout exactly.
/// </summary>
public sealed class DirectWriteLayoutTests
{
    private static int[] Starts(ushort[] clusterMap, int glyphs)
    {
        int[] starts = new int[glyphs];
        DirectWriteLayout.GlyphClusterStarts(clusterMap, starts);
        return starts;
    }

    [Fact]
    public void ClusterMapsGiveEachGlyphItsClusterStart()
    {
        Assert.Equal([0], Starts([0], 1));
        Assert.Equal([0, 1, 2], Starts([0, 1, 2], 3));
        // 👨‍👩‍👧‍👦👩‍💻: eleven units in four glyphs, then five in one.
        Assert.Equal([0, 0, 0, 0, 11], Starts([0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 4, 4, 4, 4, 4], 5));
        // 👩‍💻
        Assert.Equal([0], Starts([0, 0, 0, 0, 0], 1));
    }

    [Fact]
    public void ClusterMapsHandleRightToLeftClusters()
    {
        Assert.Equal([4, 3, 2, 1, 0], Starts([4, 3, 2, 1, 0], 5));
        Assert.Equal([2, 2, 0], Starts([2, 2, 0], 3));
    }

    [Fact]
    public void UnicodeRangesAreSortedAndMerged()
    {
        DWriteUnicodeRange[] ranges = [new(0x80, 0xFF), new(0x20, 0x7E), new(0x7F, 0x7F), new(0x100, 0x120), new(0x200, 0x210), new(0x205, 0x208)];
        int count = DirectWriteLayout.MergeUnicodeRanges(ranges);
        Assert.Equal([(0x20u, 0x120u), (0x200u, 0x210u)], ranges[..count].Select(r => (r.First, r.Last)));
        Assert.Equal(0, DirectWriteLayout.MergeUnicodeRanges([]));
        DWriteUnicodeRange[] top = [new(0, uint.MaxValue), new(5, 6)];
        Assert.Equal(1, DirectWriteLayout.MergeUnicodeRanges(top));
    }

    [Fact]
    public void FeatureTagsAreLittleEndianAndDefaultsFollowTheRequestedFeatures()
    {
        Assert.Equal(0x6167696Cu, DirectWriteLayout.FeatureTag("liga")); // 'l' 'i' 'g' 'a', first in the low byte
        (uint Tag, uint Value)[] features = DirectWriteLayout.Features(new FontFeatures([("calt", 0), ("ss01", 1)]));
        Assert.Equal((DirectWriteLayout.FeatureTag("calt"), 0u), features[0]);
        Assert.Equal((DirectWriteLayout.FeatureTag("ss01"), 1u), features[1]);
        // The defaults the request doesn't mention follow, turned on; calt isn't repeated.
        Assert.Equal(["liga", "clig", "kern", "curs", "abvm", "blwm"], features[2..].Select(f => TagName(f.Tag)));
        Assert.All(features[2..], f => Assert.Equal(1u, f.Value));
        Assert.Equal(DirectWriteLayout.DefaultFeatures.Length, DirectWriteLayout.Features(FontFeatures.Default).Length);
        Assert.Throws<ArgumentException>(() => DirectWriteLayout.FeatureTag("lig"));
    }

    private static string TagName(uint tag) => new([(char)(tag & 0xFF), (char)((tag >> 8) & 0xFF), (char)((tag >> 16) & 0xFF), (char)(tag >> 24)]);

    [Fact]
    public void LinesSplitAfterEachLineSeparator()
    {
        var segments = new List<(int, int)>();
        DirectWriteLayout.SplitAtLineSeparators("ab\rcd\u2028", segments);
        Assert.Equal([(0, 3), (3, 3)], segments);
        DirectWriteLayout.SplitAtLineSeparators("abc", segments);
        Assert.Equal([(0, 3)], segments);
        DirectWriteLayout.SplitAtLineSeparators("", segments);
        Assert.Equal([(0, 0)], segments);
        DirectWriteLayout.SplitAtLineSeparators("a\r", segments);
        Assert.Equal([(0, 2)], segments);
    }

    [Fact]
    public void FontRunsAreClippedToASegment()
    {
        FontRun[] runs = [new(2, new FontId(1)), new(3, new FontId(2)), new(1, new FontId(3), new Pixels(1))];
        var result = new List<FontRun>();
        DirectWriteLayout.SliceRuns(runs, 1, 3, result);
        Assert.Equal([new FontRun(1, new FontId(1)), new FontRun(2, new FontId(2))], result);
        DirectWriteLayout.SliceRuns(runs, 5, 1, result);
        Assert.Equal([new FontRun(1, new FontId(3), new Pixels(1))], result);
    }

    [Fact]
    public void SegmentsAreAppendedAfterTheLineSoFar()
    {
        static LineLayout Segment(float width, params ShapedGlyph[] glyphs) =>
            new() { Width = new Pixels(width), Runs = [new ShapedRun(new FontId(7), glyphs)], Length = glyphs.Length };
        var runs = new List<ShapedRun>();
        float width = 0;
        DirectWriteLayout.AppendSegment(runs, ref width, Segment(10, Glyph(1, 0, 0), Glyph(2, 5, 1)), 0);
        DirectWriteLayout.AppendSegment(runs, ref width, Segment(4, Glyph(3, 0, 0)), 2);
        Assert.Equal(14f, width);
        ShapedRun run = Assert.Single(runs);
        Assert.Equal([0f, 5f, 10f], run.Glyphs.Select(g => g.Position.X.Value));
        Assert.Equal([0, 1, 2], run.Glyphs.Select(g => g.Index));
    }

    private static ShapedGlyph Glyph(uint id, float x, int index) => new(new GlyphId(id), new Point<Pixels>(new Pixels(x), Pixels.Zero), index, false);

    [Fact]
    public void RightToLeftRunsExtendLeftFromTheirOrigin()
    {
        var collector = new DirectWriteRunCollector();
        // Three glyphs in logical order at bidi level 1, origin (the right edge) at 30: they're drawn at 20, 10 and 0.
        collector.AddGlyphRun(new FontId(1), 30, 1, [7, 8, 9], [10, 10, 10], [default, new(1, 2), default], [0, 1, 2], 4, FontFaceInfo.Empty);
        ShapedRun run = Assert.Single(collector.Finish());
        Assert.Equal(TextDirection.RightToLeft, run.Direction);
        Assert.Equal(1, run.BidiLevel);
        // Visual order, with indices decreasing to the right.
        Assert.Equal([9u, 8u, 7u], run.Glyphs.Select(g => g.Id.Value));
        Assert.Equal([0f, 9f, 20f], run.Glyphs.Select(g => g.Position.X.Value));
        Assert.Equal([0f, -2f, 0f], run.Glyphs.Select(g => g.Position.Y.Value));
        Assert.Equal([6, 5, 4], run.Glyphs.Select(g => g.Index));
        Assert.Equal(30f, collector.Width);
    }

    [Fact]
    public void RunsDeliveredRightmostFirstAreReordered()
    {
        var collector = new DirectWriteRunCollector();
        collector.AddGlyphRun(new FontId(1), 20, 0, [3], [10], [], [0], 2, FontFaceInfo.Empty);
        collector.AddGlyphRun(new FontId(2), 0, 0, [1, 2], [10, 10], [], [0, 1], 0, FontFaceInfo.Empty);
        ShapedRun[] runs = collector.Finish();
        Assert.Equal([2u, 1u], runs.Select(r => r.FontId.Value));
        Assert.Equal(30f, collector.Width);
        collector.Reset();
        Assert.Empty(collector.Finish());
        Assert.Equal(0f, collector.Width);
    }

    [Fact]
    public void ColorGlyphsAreMarkedByTheFacesInfo()
    {
        byte[] font = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fonts", "IBMPlexSans-Regular.ttf"));
        FontFaceInfo info = FontFaceInfo.FromFontData(font, 0, new ColorGlyphSupport(ColrSupport.Layers, ColorBitmapSupport.NotDrawn));
        var collector = new DirectWriteRunCollector();
        collector.AddGlyphRun(new FontId(1), 0, 0, [5], [10], [], [0], 0, info);
        Assert.False(Assert.Single(Assert.Single(collector.Finish()).Glyphs).IsEmoji);
    }

    // ---- Runs recorded from HarfBuzz.Net's layouts ----

    private static readonly Lazy<(OpenTypeTextSystem System, FontId Font)> s_harfBuzz = new(() =>
    {
        var system = new OpenTypeTextSystem(new FontCollection());
        system.AddFonts([.. new[] { "IBMPlexSans-Regular.ttf", "NotoSansHebrew-Regular.ttf", "NotoSansArabic-Regular.ttf" }
            .Select(name => (ReadOnlyMemory<byte>)File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fonts", name)))]);
        FontId font = system.FontId(Font.Create("IBM Plex Sans") with { Fallbacks = ["Noto Sans Hebrew", "Noto Sans Arabic"] });
        return (system, font);
    });

    /// <summary>One <c>DrawGlyphRun</c> call: the run in DirectWrite's form.</summary>
    private sealed record RecordedRun(FontId Font, float OriginX, uint Level, ushort[] Glyphs, float[] Advances, DWriteGlyphOffset[] Offsets, ushort[] ClusterMap, int TextPosition);

    /// <summary>
    /// Records HarfBuzz.Net's layout as the glyph runs DirectWrite would draw, in logical order: each run's glyphs in
    /// logical order with their advances, a right-to-left run's origin at its right edge, and its cluster map.
    /// </summary>
    private static List<RecordedRun> Record(LineLayout layout)
    {
        var recorded = new List<RecordedRun>();
        for (int r = 0; r < layout.Runs.Length; r++)
        {
            ShapedRun run = layout.Runs[r];
            ShapedGlyph[] visual = run.Glyphs;
            float runEnd = r + 1 < layout.Runs.Length ? layout.Runs[r + 1].Glyphs[0].Position.X.Value : layout.Width.Value;
            float[] advances = new float[visual.Length];
            for (int i = 0; i < visual.Length; i++)
            {
                advances[i] = (i + 1 < visual.Length ? visual[i + 1].Position.X.Value : runEnd) - visual[i].Position.X.Value;
            }
            bool rtl = run.Direction == TextDirection.RightToLeft;
            int[] logical = [.. Enumerable.Range(0, visual.Length)];
            if (rtl)
            {
                Array.Reverse(logical);
            }
            int start = visual.Min(g => g.Index);
            int last = visual.Max(g => g.Index);
            int end = layout.Runs.SelectMany(x => x.Glyphs).Select(g => g.Index).Where(i => i > last).DefaultIfEmpty(layout.Length).Min();
            ushort[] clusterMap = new ushort[end - start];
            for (int t = start; t < end; t++)
            {
                int cluster = visual.Where(g => g.Index <= t).Max(g => g.Index);
                clusterMap[t - start] = (ushort)Array.FindIndex(logical, v => visual[v].Index == cluster);
            }
            float origin = rtl ? visual[^1].Position.X.Value + advances[^1] : visual[0].Position.X.Value;
            recorded.Add(new RecordedRun(run.FontId, origin, run.BidiLevel,
                [.. logical.Select(v => (ushort)visual[v].Id.Value)],
                [.. logical.Select(v => advances[v])],
                [.. logical.Select(v => new DWriteGlyphOffset(0, -visual[v].Position.Y.Value))],
                clusterMap, start));
        }
        return [.. recorded.OrderBy(run => run.TextPosition)];
    }

    private static ShapedRun[] Collect(IEnumerable<RecordedRun> runs, DirectWriteRunCollector collector)
    {
        collector.Reset();
        foreach (RecordedRun run in runs)
        {
            collector.AddGlyphRun(run.Font, run.OriginX, run.Level, run.Glyphs, run.Advances, run.Offsets, run.ClusterMap, run.TextPosition, FontFaceInfo.Empty);
        }
        return collector.Finish();
    }

    public static TheoryData<string> Lines => ["abc", "שלום", "ab שלום cd", "سمك abc", "aאבb", "שלום abc", "a שלום b סוף"];

    [Theory]
    [MemberData(nameof(Lines))]
    public void RecordedRunsGiveBackHarfBuzzNetsLayout(string text)
    {
        (OpenTypeTextSystem system, FontId font) = s_harfBuzz.Value;
        LineLayout expected = system.LayoutLine(text, new Pixels(16), [new FontRun(text.Length, font)]);
        List<RecordedRun> recorded = Record(expected);
        var collector = new DirectWriteRunCollector();
        // Logical order, and reversed: a style boundary can make DirectWrite deliver runs rightmost first.
        foreach (IEnumerable<RecordedRun> order in new[] { recorded, Enumerable.Reverse(recorded) })
        {
            ShapedRun[] actual = Collect(order, collector);
            Assert.Equal(expected.Runs.Length, actual.Length);
            for (int r = 0; r < actual.Length; r++)
            {
                ShapedRun e = expected.Runs[r], a = actual[r];
                Assert.Equal(e.FontId, a.FontId);
                Assert.Equal(e.Direction, a.Direction);
                Assert.Equal(e.BidiLevel, a.BidiLevel);
                Assert.Equal(e.Glyphs.Select(g => g.Id), a.Glyphs.Select(g => g.Id));
                Assert.Equal(e.Glyphs.Select(g => g.Index), a.Glyphs.Select(g => g.Index));
                for (int g = 0; g < a.Glyphs.Length; g++)
                {
                    Assert.Equal(e.Glyphs[g].Position.X.Value, a.Glyphs[g].Position.X.Value, 0.001f);
                    Assert.Equal(e.Glyphs[g].Position.Y.Value, a.Glyphs[g].Position.Y.Value, 0.001f);
                }
            }
            Assert.Equal(expected.Width.Value, collector.Width, 0.001f);
        }
    }

    /// <summary>Rust's <c>rtl_runs_are_laid_out_in_visual_order</c>: logical character positions in left-to-right visual order.</summary>
    [Theory]
    [InlineData("abc", new[] { 0, 1, 2 })]
    [InlineData("שלום", new[] { 3, 2, 1, 0 })]
    [InlineData("ab שלום cd", new[] { 0, 1, 2, 6, 5, 4, 3, 7, 8, 9 })]
    [InlineData("سمك abc", new[] { 4, 5, 6, 3, 2, 1, 0 })]
    [InlineData("aאבb", new[] { 0, 2, 1, 3 })]
    public void RightToLeftRunsAreLaidOutInVisualOrder(string text, int[] visualOrder)
    {
        (OpenTypeTextSystem system, FontId font) = s_harfBuzz.Value;
        LineLayout layout = system.LayoutLine(text, new Pixels(16), [new FontRun(text.Length, font)]);
        ShapedRun[] runs = Collect(Enumerable.Reverse(Record(layout)), new DirectWriteRunCollector());
        ShapedGlyph[] glyphs = [.. runs.SelectMany(r => r.Glyphs)];
        float[] xs = [.. glyphs.Select(g => g.Position.X.Value)];
        Assert.Equal(xs.Order(), xs);
        int[] order = [.. glyphs.Select(g => g.Index)];
        int[] deduplicated = [.. order.Where((index, i) => i == 0 || order[i - 1] != index)];
        Assert.Equal(visualOrder, deduplicated);
    }

    // ---- Rasterization helpers ----

    [Fact]
    public void ClearTypeTexturesBecomeBgrxTiles()
    {
        byte[] bytes = new byte[8];
        bytes[0] = 10;
        bytes[1] = 20;
        bytes[2] = 30;
        bytes[3] = 40;
        bytes[4] = 50;
        bytes[5] = 60;
        DirectWriteLayout.ExpandClearType(bytes, 2);
        Assert.Equal([30, 20, 10, 0, 60, 50, 40, 0], bytes);
    }

    [Fact]
    public void GammaRatiosFollowDirectWritesTable()
    {
        Assert.Equal((0f, 0f, 0f, 0f), DirectWriteLayout.GammaCorrectionRatios(1.0f));
        // Out-of-range gammas clamp to the table's ends.
        Assert.Equal(DirectWriteLayout.GammaCorrectionRatios(1.0f), DirectWriteLayout.GammaCorrectionRatios(0.5f));
        Assert.Equal(DirectWriteLayout.GammaCorrectionRatios(2.2f), DirectWriteLayout.GammaCorrectionRatios(3f));
        (float r0, float r1, float r2, float r3) = DirectWriteLayout.GammaCorrectionRatios(1.8f);
        const float Norm13 = (float)(0x10000 / (255.0 * 255.0) * 4.0), Norm24 = (float)(0x100 / 255.0 * 4.0);
        Assert.Equal(0.1469f / 4 * Norm13, r0, 1e-6f);
        Assert.Equal(-0.8911f / 4 * Norm24, r1, 1e-6f);
        Assert.Equal(1.4644f / 4 * Norm13, r2, 1e-6f);
        Assert.Equal(-0.3234f / 4 * Norm24, r3, 1e-6f);
    }

    [Fact]
    public void ColorLayersCompositeIntoPremultipliedBgra()
    {
        var bitmap = new ColorGlyphBitmap(2, 1);
        // Gamma 1 and no contrast leave coverage as is: an opaque red layer over the left pixel, then a half-covering
        // blue one over both.
        var linear = new DirectWriteRenderingParams(1f, 0f);
        bitmap.Composite((1, 0, 0, 1), 0, 0, 1, 1, [255], linear);
        bitmap.Composite((0, 0, 1, 1), 0, 0, 2, 1, [0, 128], linear);
        byte[] bgra = bitmap.ToPremultipliedBgra();
        Assert.Equal([0, 0, 255, 255], bgra[..4]);
        Assert.Equal([128, 0, 0, 128], bgra[4..]);
        // Layers outside the bitmap are clipped.
        bitmap.Composite((0, 1, 0, 1), -1, 0, 1, 1, [255], linear);
        Assert.Equal(bgra, bitmap.ToPremultipliedBgra());
    }

    [Fact]
    public void ContrastHelpersMatchTheShaders()
    {
        Assert.Equal(1f, ColorGlyphBitmap.EnhanceContrast(1f, 0.5f), 1e-6f);
        Assert.Equal(0.6f, ColorGlyphBitmap.EnhanceContrast(0.5f, 0.5f), 1e-6f);
        // Contrast fades out for colors brighter than 0.5 and is gone at 0.75.
        Assert.Equal(1f, ColorGlyphBitmap.LightOnDarkContrast(1f, 0.25f), 1e-6f);
        Assert.Equal(0f, ColorGlyphBitmap.LightOnDarkContrast(1f, 0.8f), 1e-6f);
        Assert.Equal(0.3f, ColorGlyphBitmap.ColorBrightness(1, 0, 0), 1e-6f);
        Assert.Equal(0.25f, ColorGlyphBitmap.ApplyAlphaCorrection(0.25f, 0.5f, 0, 0, 0, 0), 1e-6f);
    }

    [Fact]
    public void LigatureBreakingSizeIsTheNextFloatUp()
    {
        float size = DirectWriteLayout.LigatureBreakingSize(16f);
        Assert.True(size > 16f);
        Assert.Equal(16f, MathF.BitDecrement(size));
    }

    [Fact]
    public void GlyphlessLayoutsKeepTheTextsLengthAndDirection()
    {
        LineLayout layout = DirectWriteLayout.Glyphless("שלום", new Pixels(14));
        Assert.Empty(layout.Runs);
        Assert.Equal(4, layout.Length);
        Assert.Equal(TextDirection.RightToLeft, layout.ParagraphDirection);
        Assert.Equal(0f, layout.XForIndex(2).Value);
    }
}
