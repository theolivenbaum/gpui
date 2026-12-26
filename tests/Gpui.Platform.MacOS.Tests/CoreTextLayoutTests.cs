using Gpui.Platform.MacOS.CoreText;
using Gpui.Text;
using HarfBuzz.Collection;

namespace Gpui.Platform.MacOS.Tests;

/// <summary>
/// The CoreText text system's pure logic, on every OS: font matching, the <c>CTRun</c> mapping, ligature-breaking
/// sizes, raster bounds and face serialization. Where runs would come from a real <c>CTLine</c>, they are recorded from
/// HarfBuzz.Net's shaping of the same text in Core Text's form (runs in logical order, y up, string indices), so the
/// mapping must give back HarfBuzz.Net's layout.
/// </summary>
public sealed class CoreTextLayoutTests
{
    private static string FontPath(string name) => Path.Combine(AppContext.BaseDirectory, "Fonts", name);

    [Fact]
    public void CoreTextWeightsMapToCssWeightsAsFontKitDoes()
    {
        Assert.Equal(100f, CoreTextLayout.CssWeight(-1.0));
        Assert.Equal(100f, CoreTextLayout.CssWeight(-0.7));
        Assert.Equal(400f, CoreTextLayout.CssWeight(0.0));
        Assert.Equal(600f, CoreTextLayout.CssWeight(0.3), 0.01f);
        Assert.Equal(700f, CoreTextLayout.CssWeight(0.4), 0.01f);
        Assert.Equal(900f, CoreTextLayout.CssWeight(0.8));
        Assert.Equal(900f, CoreTextLayout.CssWeight(1.0));
        Assert.Equal(650f, CoreTextLayout.CssWeight(0.35), 0.01f);
        Assert.Equal(1f, CoreTextLayout.CssStretch(0.0), 0.001f);
        Assert.Equal(0.5f, CoreTextLayout.CssStretch(-1.0), 0.001f);
        Assert.Equal(2f, CoreTextLayout.CssStretch(1.0), 0.001f);
    }

    private static FaceProperties Face(float weight, FontStyle style = FontStyle.Normal) => new(weight, style);

    [Fact]
    public void MatchingPrefersTheStyleThenTheCssWeightOrder()
    {
        FaceProperties[] family = [Face(300), Face(400), Face(500), Face(700), Face(400, FontStyle.Italic), Face(700, FontStyle.Italic)];
        Assert.Equal(1, CoreTextLayout.FindBestMatch(family, Face(400)));
        Assert.Equal(3, CoreTextLayout.FindBestMatch(family, Face(700)));
        // 450: heavier up to 500 first.
        Assert.Equal(2, CoreTextLayout.FindBestMatch(family, Face(450)));
        // 600: heavier first, then lighter.
        Assert.Equal(3, CoreTextLayout.FindBestMatch(family, Face(600)));
        // 350: lighter first.
        Assert.Equal(0, CoreTextLayout.FindBestMatch(family, Face(350)));
        // 900: the heaviest below it.
        Assert.Equal(3, CoreTextLayout.FindBestMatch(family, Face(900)));
        Assert.Equal(4, CoreTextLayout.FindBestMatch(family, Face(400, FontStyle.Italic)));
        Assert.Equal(5, CoreTextLayout.FindBestMatch(family, Face(800, FontStyle.Italic)));
        // Oblique falls back to italic before normal.
        Assert.Equal(4, CoreTextLayout.FindBestMatch(family, Face(400, FontStyle.Oblique)));
        // Italic falls back to normal when the family has none.
        Assert.Equal(1, CoreTextLayout.FindBestMatch([Face(700), Face(400)], Face(400, FontStyle.Italic)));
        // 500 with no 500: 400 (lighter) before 700 (heavier than 500).
        Assert.Equal(0, CoreTextLayout.FindBestMatch([Face(400), Face(700)], Face(500)));
        Assert.Equal(-1, CoreTextLayout.FindBestMatch([], Face(400)));
    }

    [Fact]
    public void MatchingPrefersTheNearestStretch()
    {
        FaceProperties[] family = [new(400, FontStyle.Normal, 0.75f), new(400, FontStyle.Normal, 1f), new(400, FontStyle.Normal, 1.25f)];
        Assert.Equal(1, CoreTextLayout.FindBestMatch(family, new FaceProperties(400, FontStyle.Normal)));
        // Narrower ones first for a condensed request, wider ones first for an expanded one.
        Assert.Equal(0, CoreTextLayout.FindBestMatch(family[..1].Concat(family[2..]).ToArray(), new FaceProperties(400, FontStyle.Normal, 0.875f)));
        Assert.Equal(2, CoreTextLayout.FindBestMatch(family, new FaceProperties(400, FontStyle.Normal, 1.5f)));
    }

    [Fact]
    public void EveryOtherRunThatDrawsTextIsNudged()
    {
        FontRun[] runs = [new(2, new FontId(0)), new(0, new FontId(1)), new(1, new FontId(2)), new(2, new FontId(3))];
        bool[] nudged = new bool[runs.Length];
        CoreTextLayout.LigatureBreakingRuns("abcde", runs, nudged);
        // The first run keeps its exact size; the empty run doesn't toggle.
        Assert.Equal([false, true, true, false], nudged);

        // A byte order mark alone at the start of the line doesn't take the exact size from the text after it.
        FontRun[] bom = [new(1, new FontId(0)), new(3, new FontId(1))];
        nudged = new bool[2];
        CoreTextLayout.LigatureBreakingRuns("\uFEFFabc", bom, nudged);
        Assert.Equal([false, false], nudged);
    }

    [Fact]
    public void RasterBoundsFlipRoundOutwardAndPad()
    {
        // A glyph from (1.2, -2.5) to (7.6, 9.1) points, y up, at 2x.
        var rect = new CGRect(1.2, -2.5, 6.4, 11.6);
        Bounds<DevicePixels> bounds = CoreTextLayout.RasterBounds(rect, 2f, 0);
        // x: floor(2.4) - 1 = 1 to ceil(15.2) + 1 = 17; y: floor(-18.2) - 1 = -20 to ceil(5) + 1 = 6.
        Assert.Equal(1, bounds.Origin.X.Value);
        Assert.Equal(-20, bounds.Origin.Y.Value);
        Assert.Equal(16, bounds.Size.Width.Value);
        Assert.Equal(26, bounds.Size.Height.Value);
        // A subpixel variant gets the extra column Rust adds to the bitmap.
        Assert.Equal(17, CoreTextLayout.RasterBounds(rect, 2f, 1).Size.Width.Value);
    }

    [Fact]
    public void PremultipliedRgbaBecomesBgra()
    {
        byte[] pixels = [1, 2, 3, 4, 5, 6, 7, 8];
        CoreTextLayout.RgbaToBgra(pixels);
        Assert.Equal([3, 2, 1, 4, 7, 6, 5, 8], pixels);
    }

    [Fact]
    public void FacesSerializeToAStandaloneSfnt()
    {
        byte[] font = File.ReadAllBytes(FontPath("IBMPlexSans-Regular.ttf"));
        uint[] tags = FontFaceInfo.TableTags(font);
        // Core Text lists the tags in any order, DSIG included.
        uint dsig = FontFaceInfo.Tag("DSIG");
        uint[] listed = [.. tags.Reverse(), dsig];
        byte[] serialized = CoreTextLayout.SerializeFace(listed, tag => tag == dsig ? [1, 2, 3] : FontFaceInfo.ReadTable(font, 0, tag))!;
        Assert.NotNull(serialized);
        uint[] written = FontFaceInfo.TableTags(serialized);
        Assert.Equal(tags.Where(t => t != dsig).Order(), written);
        foreach (uint tag in written)
        {
            byte[] original = FontFaceInfo.ReadTable(font, 0, tag)!, copy = FontFaceInfo.ReadTable(serialized, 0, tag)!;
            if (tag == FontFaceInfo.Tag("head"))
            {
                // Only the checksum adjustment (bytes 8-11) differs.
                Assert.Equal(original[..8], copy[..8]);
                Assert.Equal(original[12..], copy[12..]);
            }
            else
            {
                Assert.Equal(original, copy);
            }
        }
        // The whole file sums to the magic number, and every table to its recorded checksum.
        Assert.Equal(0xB1B0AFBAu, CoreTextLayout.Checksum(serialized));
        Assert.Equal(0x00010000u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(serialized));
        // HarfBuzz.Net opens the result.
        var system = new OpenTypeTextSystem(new FontCollection());
        system.AddFonts([serialized]);
        Assert.Contains("IBM Plex Sans", system.AllFontNames());
    }

    [Fact]
    public void FacesWithoutHeadDoNotSerialize()
    {
        Assert.Null(CoreTextLayout.SerializeFace([FontFaceInfo.Tag("cmap")], _ => [0, 0, 0, 0]));
        Assert.Null(CoreTextLayout.SerializeFace([FontFaceInfo.Tag("head")], _ => null));
        Assert.Equal(FontFaceInfo.Tag("OTTO"), System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(
            CoreTextLayout.SerializeFace([FontFaceInfo.Tag("head"), FontFaceInfo.Tag("CFF ")], _ => new byte[54])));
    }

    // ---- Runs recorded from HarfBuzz.Net's layouts ----

    private static readonly Lazy<(OpenTypeTextSystem System, FontId Font)> s_harfBuzz = new(() =>
    {
        var system = new OpenTypeTextSystem(new FontCollection());
        system.AddFonts([.. new[] { "IBMPlexSans-Regular.ttf", "NotoSansHebrew-Regular.ttf", "NotoSansArabic-Regular.ttf" }
            .Select(name => (ReadOnlyMemory<byte>)File.ReadAllBytes(FontPath(name)))]);
        FontId font = system.FontId(Font.Create("IBM Plex Sans") with { Fallbacks = ["Noto Sans Hebrew", "Noto Sans Arabic"] });
        return (system, font);
    });

    /// <summary>One <c>CTRun</c>: its font, direction, glyphs, positions (y up) and string indices.</summary>
    private sealed record RecordedRun(FontId Font, bool RightToLeft, ushort[] Glyphs, CGPoint[] Positions, nint[] Indices);

    /// <summary>
    /// Records HarfBuzz.Net's layout as Core Text's runs, in logical order. A right-to-left run's glyphs are in visual
    /// order (Core Text's storage order) unless <paramref name="logicalGlyphs"/>.
    /// </summary>
    private static List<RecordedRun> Record(LineLayout layout, bool logicalGlyphs = false) =>
    [
        .. layout.Runs.Select(run =>
        {
            IEnumerable<ShapedGlyph> glyphs = logicalGlyphs && run.Direction == TextDirection.RightToLeft ? run.Glyphs.Reverse() : run.Glyphs;
            return new RecordedRun(run.FontId, run.Direction == TextDirection.RightToLeft,
                [.. glyphs.Select(g => (ushort)g.Id.Value)],
                [.. glyphs.Select(g => new CGPoint(g.Position.X.Value, -g.Position.Y.Value))],
                [.. glyphs.Select(g => (nint)g.Index)]);
        }).OrderBy(run => run.Indices.Min()),
    ];

    private static ShapedRun[] Collect(IEnumerable<RecordedRun> runs, TextDirection paragraph)
    {
        var collector = new CoreTextRunCollector();
        foreach (RecordedRun run in runs)
        {
            collector.AddRun(run.Font, run.RightToLeft, run.Glyphs, run.Positions, run.Indices, FontFaceInfo.Empty);
        }
        return collector.Finish(paragraph);
    }

    private static void AssertSameRuns(ShapedRun[] expected, ShapedRun[] actual)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int r = 0; r < actual.Length; r++)
        {
            ShapedRun e = expected[r], a = actual[r];
            Assert.Equal(e.FontId, a.FontId);
            Assert.Equal(e.Direction, a.Direction);
            Assert.Equal(e.BidiLevel, a.BidiLevel);
            Assert.Equal(e.Glyphs.Select(g => (g.Id, g.Index, g.Position.X.Value, g.Position.Y.Value)), a.Glyphs.Select(g => (g.Id, g.Index, g.Position.X.Value, g.Position.Y.Value)));
        }
    }

    public static TheoryData<string> Lines => ["abc", "שלום", "ab שלום cd", "سمك abc", "aאבb", "שלום abc", "a שלום b סוף"];

    [Theory]
    [MemberData(nameof(Lines))]
    public void RecordedRunsGiveBackHarfBuzzNetsLayout(string text)
    {
        (OpenTypeTextSystem system, FontId font) = s_harfBuzz.Value;
        LineLayout expected = system.LayoutLine(text, new Pixels(16), [new FontRun(text.Length, font)]);
        AssertSameRuns(expected.Runs, Collect(Record(expected), expected.ParagraphDirection));
        // Runs given in any order come out in visual order.
        AssertSameRuns(expected.Runs, Collect(Enumerable.Reverse(Record(expected)), expected.ParagraphDirection));
    }

    [Theory]
    [InlineData("שלום")]
    [InlineData("ab שלום cd")]
    public void RightToLeftGlyphsInLogicalOrderAreSortedVisually(string text)
    {
        (OpenTypeTextSystem system, FontId font) = s_harfBuzz.Value;
        LineLayout expected = system.LayoutLine(text, new Pixels(16), [new FontRun(text.Length, font)]);
        AssertSameRuns(expected.Runs, Collect(Record(expected, logicalGlyphs: true), expected.ParagraphDirection));
    }

    [Fact]
    public void AdjacentRunsOfOneFontAndDirectionMergeAndInvalidGlyphsAreDropped()
    {
        var collector = new CoreTextRunCollector();
        var font = new FontId(3);
        collector.AddRun(font, false, [CoreTextRunCollector.InvalidGlyph, 10, 11], [new(0, 0), new(0, 0), new(5, 1)], [0, 1, 2], FontFaceInfo.Empty);
        collector.AddRun(font, false, [12], [new(9, 0)], [3], FontFaceInfo.Empty);
        collector.AddRun(new FontId(4), false, [13], [new(14, 0)], [4], FontFaceInfo.Empty);
        // A run of only invalid glyphs adds nothing.
        collector.AddRun(font, false, [CoreTextRunCollector.InvalidGlyph], [new(20, 0)], [5], FontFaceInfo.Empty);
        ShapedRun[] runs = collector.Finish(TextDirection.LeftToRight);
        Assert.Equal(2, runs.Length);
        Assert.Equal([10u, 11u, 12u], runs[0].Glyphs.Select(g => g.Id.Value));
        // y grows downwards.
        Assert.Equal(-1f, runs[0].Glyphs[1].Position.Y.Value);
        Assert.Equal([1, 2, 3], runs[0].Glyphs.Select(g => g.Index));
        Assert.Equal(new FontId(4), runs[1].FontId);
    }

    [Fact]
    public void ColorGlyphsAreMarkedByTheFacesInfo()
    {
        byte[] data = File.ReadAllBytes(FontPath("GpuiTestColor.ttf"));
        var system = new OpenTypeTextSystem(new FontCollection());
        system.AddFonts([data]);
        GlyphId a = system.GlyphForChar(system.FontId(Font.Create("GpuiTestColor")), 'A')!.Value;
        FontFaceInfo info = FontFaceInfo.FromFontData(data, 0, new ColorGlyphSupport(ColrSupport.LayersAndPaintGraphs, ColorBitmapSupport.Drawn));
        var collector = new CoreTextRunCollector();
        collector.AddRun(new FontId(1), false, [(ushort)a.Value], [new(0, 0)], [0], info);
        Assert.True(Assert.Single(Assert.Single(collector.Finish(TextDirection.LeftToRight)).Glyphs).IsEmoji);
    }
}
