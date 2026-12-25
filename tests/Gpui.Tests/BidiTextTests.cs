using Gpui.Text;
using HarfBuzz.Collection;

namespace Gpui.Tests;

/// <summary>Right-to-left and mixed-direction lines: caret positions, hit testing and shaping.</summary>
public class BidiTextTests
{
    private const string NotoDir = "/usr/share/fonts/truetype/noto";

    // "ab" left to right, then "cd" right to left: visually a b d c, 10 px each.
    private static LineLayout MixedLayout() => new()
    {
        FontSize = new Pixels(10),
        Width = new Pixels(40),
        Length = 4,
        Runs =
        [
            new ShapedRun(new FontId(0), [Glyph(0, 0), Glyph(10, 1)]),
            new ShapedRun(new FontId(0), [Glyph(20, 3), Glyph(30, 2)], TextDirection.RightToLeft),
        ],
    };

    private static ShapedGlyph Glyph(float x, int index) => new(new GlyphId(1), new Point<Pixels>(new Pixels(x), Pixels.Zero), index, false);

    [Fact]
    public void XForIndexUsesTheLeadingEdgeOfEachDirection()
    {
        LineLayout layout = MixedLayout();
        Assert.True(layout.HasRightToLeft);
        Assert.Equal(0f, layout.XForIndex(0).Value);
        Assert.Equal(10f, layout.XForIndex(1).Value);
        // 'c' is the first right-to-left character: the caret before it is at its right edge.
        Assert.Equal(40f, layout.XForIndex(2).Value);
        Assert.Equal(30f, layout.XForIndex(3).Value);
        // The end of the text is after 'd', at its left edge.
        Assert.Equal(20f, layout.XForIndex(4).Value);
    }

    [Fact]
    public void ClosestIndexForXFlipsHalvesInRightToLeftRuns()
    {
        LineLayout layout = MixedLayout();
        Assert.Equal(0, layout.ClosestIndexForX(new Pixels(-5)));
        Assert.Equal(0, layout.ClosestIndexForX(new Pixels(2)));
        Assert.Equal(1, layout.ClosestIndexForX(new Pixels(8)));
        Assert.Equal(2, layout.ClosestIndexForX(new Pixels(38)));
        Assert.Equal(3, layout.ClosestIndexForX(new Pixels(32)));
        Assert.Equal(3, layout.ClosestIndexForX(new Pixels(28)));
        Assert.Equal(4, layout.ClosestIndexForX(new Pixels(22)));
        Assert.Equal(2, layout.ClosestIndexForX(new Pixels(100)));
    }

    [Fact]
    public void LigatureClustersInterpolate()
    {
        // One glyph for "fi" (cluster 0..2) in a left-to-right line.
        var layout = new LineLayout
        {
            Width = new Pixels(20),
            Length = 2,
            Runs = [new ShapedRun(new FontId(0), [Glyph(0, 0)]), new ShapedRun(new FontId(0), [], TextDirection.RightToLeft)],
        };
        Assert.Equal(10f, layout.XForIndex(1).Value);
        Assert.Equal(20f, layout.XForIndex(2).Value);
    }

    [Fact]
    public void LeftToRightLinesKeepTheirBehavior()
    {
        var layout = new LineLayout
        {
            Width = new Pixels(30),
            Length = 3,
            Runs = [new ShapedRun(new FontId(0), [Glyph(0, 0), Glyph(10, 1), Glyph(20, 2)])],
        };
        Assert.False(layout.HasRightToLeft);
        Assert.Equal(10f, layout.XForIndex(1).Value);
        Assert.Equal(30f, layout.XForIndex(3).Value);
        Assert.Equal(1, layout.ClosestIndexForX(new Pixels(12)));
        Assert.Equal(3, layout.ClosestIndexForX(new Pixels(29)));
    }

    private static OpenTypeTextSystem? SystemWith(params string[] files)
    {
        var fonts = new FontCollection();
        fonts.AddFile(Path.Combine(AppContext.BaseDirectory, "Fonts", "IBMPlexSans-Regular.ttf"));
        foreach (string file in files)
        {
            string path = Path.Combine(NotoDir, file);
            if (!File.Exists(path))
            {
                return null;
            }
            fonts.AddFile(path);
        }
        return new OpenTypeTextSystem(fonts);
    }

    private static ShapedGlyph[] AllGlyphs(LineLayout layout) => [.. layout.Runs.SelectMany(r => r.Glyphs)];

    // Port of Rust's raised_marks_are_positioned_above_the_baseline (9b5c8f9): IBM Plex Sans moves the accent up over a
    // capital letter; positions grow downwards, so its y is negative.
    [Fact]
    public void RaisedMarksArePositionedAboveTheBaseline()
    {
        OpenTypeTextSystem text = SystemWith()!;
        FontId plex = text.FontId(Font.Create("IBM Plex Sans"));
        const string line = "X\u0301";
        ShapedGlyph[] glyphs = AllGlyphs(text.LayoutLine(line, new Pixels(20), [new FontRun(line.Length, plex)]));
        Assert.Equal(2, glyphs.Length);
        Assert.Equal(0f, glyphs[0].Position.Y.Value);
        Assert.True(glyphs[1].Position.Y.Value < 0, $"accent at y {glyphs[1].Position.Y.Value}");
    }

    [Fact]
    public void HebrewInLatinIsLaidOutRightToLeftWithFallback()
    {
        OpenTypeTextSystem? text = SystemWith("NotoSansHebrew-Regular.ttf");
        if (text is null)
        {
            Assert.Skip("Noto Sans Hebrew is not installed (apt-get install fonts-noto-core).");
        }
        FontId plex = text.FontId(Font.Create("IBM Plex Sans"));
        const string line = "abc שלום";
        LineLayout layout = text.LayoutLine(line, new Pixels(20), [new FontRun(line.Length, plex)]);
        ShapedGlyph[] glyphs = AllGlyphs(layout);
        Assert.Equal(8, glyphs.Length);
        // Visual order: a b c space, then the Hebrew word reversed.
        Assert.Equal([0, 1, 2, 3, 7, 6, 5, 4], glyphs.Select(g => g.Index));
        Assert.Contains(layout.Runs, r => r.Direction == TextDirection.RightToLeft && r.FontId != plex);
        // Positions still increase left to right.
        for (int i = 1; i < glyphs.Length; i++)
        {
            Assert.True(glyphs[i].Position.X > glyphs[i - 1].Position.X);
        }
        // The caret before shin (index 4) is at the right end; after the last letter it is left of the word.
        Assert.Equal(layout.Width.Value, layout.XForIndex(4).Value, 2);
        Assert.Equal(glyphs[4].Position.X.Value, layout.XForIndex(8).Value, 2);
        Assert.Equal(4, layout.ClosestIndexForX(layout.Width - new Pixels(0.5f)));
        Assert.Equal(0, layout.ClosestIndexForX(Pixels.Zero));
    }

    [Fact]
    public void ArabicJoinsAndRunsRightToLeft()
    {
        OpenTypeTextSystem? text = SystemWith("NotoSansArabic-Regular.ttf");
        if (text is null)
        {
            Assert.Skip("Noto Sans Arabic is not installed (apt-get install fonts-noto-core).");
        }
        FontId arabic = text.FontId(Font.Create("Noto Sans Arabic"));
        const string word = "سلام";
        LineLayout layout = text.LayoutLine(word, new Pixels(20), [new FontRun(word.Length, arabic)]);
        ShapedGlyph[] glyphs = AllGlyphs(layout);
        Assert.All(layout.Runs, r => Assert.Equal(TextDirection.RightToLeft, r.Direction));
        Assert.Equal(0, glyphs[^1].Index);
        // Seen (index 0) is joined: its glyph is an initial form, not the nominal isolated glyph.
        GlyphId? isolated = text.GlyphForChar(arabic, 'س');
        Assert.NotEqual(isolated, glyphs[^1].Id);
        // An RTL-paragraph line: the caret before the first letter is at the right edge.
        Assert.Equal(layout.Width.Value, layout.XForIndex(0).Value, 2);
    }

    [Fact]
    public void DevanagariReordersThePreBaseMatra()
    {
        OpenTypeTextSystem? text = SystemWith("NotoSansDevanagari-Regular.ttf");
        if (text is null)
        {
            Assert.Skip("Noto Sans Devanagari is not installed (apt-get install fonts-noto-core).");
        }
        FontId deva = text.FontId(Font.Create("Noto Sans Devanagari"));
        const string syllable = "कि";
        LineLayout layout = text.LayoutLine(syllable, new Pixels(20), [new FontRun(syllable.Length, deva)]);
        ShapedGlyph[] glyphs = AllGlyphs(layout);
        Assert.Equal(2, glyphs.Length);
        // The i-matra is drawn before (left of) the consonant it follows in memory.
        Assert.Equal(text.GlyphForChar(deva, 'क'), glyphs[1].Id);
        Assert.All(glyphs, g => Assert.Equal(0, g.Index));
    }
}
