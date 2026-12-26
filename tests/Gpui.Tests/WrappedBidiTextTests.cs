using Gpui.Text;
using HarfBuzz.Collection;

namespace Gpui.Tests;

/// <summary>
/// Wrapping of mixed-direction lines: wraps are chosen in logical order and every visual row is
/// re-ordered on its own (UAX #9 L1–L2), so a row holds a contiguous logical range of the text.
/// </summary>
public class WrappedBidiTextTests
{
    // "ab אבג דהו" (left-to-right paragraph): a b ␠ then the right-to-left run ו ה ד ␠ ג ב א, 10 px each.
    private const string Mixed = "ab \u05D0\u05D1\u05D2 \u05D3\u05D4\u05D5";

    private static ShapedGlyph Glyph(float x, int index) => new(new GlyphId(1), new Point<Pixels>(new Pixels(x), Pixels.Zero), index, false);

    private static LineLayout MixedLayout() => new()
    {
        FontSize = new Pixels(10),
        Width = new Pixels(100),
        Ascent = new Pixels(8),
        Descent = new Pixels(2),
        Length = Mixed.Length,
        Runs =
        [
            new ShapedRun(new FontId(0), [Glyph(0, 0), Glyph(10, 1), Glyph(20, 2)]),
            new ShapedRun(new FontId(0), [Glyph(30, 9), Glyph(40, 8), Glyph(50, 7), Glyph(60, 6), Glyph(70, 5), Glyph(80, 4), Glyph(90, 3)],
                TextDirection.RightToLeft),
        ],
    };

    private static int[] Indices(LineLayout layout) => [.. layout.Runs.SelectMany(r => r.Glyphs).Select(g => g.Index)];

    private static float[] Xs(LineLayout layout) => [.. layout.Runs.SelectMany(r => r.Glyphs).Select(g => g.Position.X.Value)];

    [Fact]
    public void WrapsAreChosenInLogicalOrder()
    {
        // At 45 px the rows are "ab ", "אבג " and "דהו". Wrapping at visual x would break after
        // a b ␠ ו, inside the last word, which is not even adjacent to "ab " in logical order.
        Assert.Equal([3, 7], TextSystem.ComputeWraps(Mixed, MixedLayout(), new Pixels(45)));
        Assert.Equal([7], TextSystem.ComputeWraps(Mixed, MixedLayout(), new Pixels(60)));
    }

    [Fact]
    public void LeftToRightWrapsAreUnchanged()
    {
        const string text = "aa bb cc";
        var layout = new LineLayout
        {
            Width = new Pixels(80),
            Length = text.Length,
            Runs = [new ShapedRun(new FontId(0), [.. Enumerable.Range(0, text.Length).Select(i => Glyph(i * 10, i))])],
        };
        Assert.Equal([3, 6], TextSystem.ComputeWraps(text, layout, new Pixels(45)));
        Assert.Equal([6], TextSystem.ComputeWraps(text, layout, new Pixels(50)));
        // A word longer than the width breaks at the last cluster that fits.
        Assert.Equal([4], TextSystem.ComputeWraps("abcdef", new LineLayout
        {
            Width = new Pixels(60),
            Length = 6,
            Runs = [new ShapedRun(new FontId(0), [.. Enumerable.Range(0, 6).Select(i => Glyph(i * 10, i))])],
        }, new Pixels(45)));
    }

    [Fact]
    public void EachRowIsReorderedOnItsOwn()
    {
        var line = new WrappedLine(Mixed, MixedLayout(), [7], []);
        Assert.Equal(2, line.Rows.Length);

        LineLayout first = line.Rows[0];
        // a b ␠ ג ב א, then the trailing space at the paragraph level (rule L1) on the right.
        Assert.Equal([0, 1, 2, 5, 4, 3, 6], Indices(first));
        Assert.Equal([0f, 10, 20, 30, 40, 50, 60], Xs(first));
        Assert.Equal(0, first.Start);
        Assert.Equal(7, first.Length);
        Assert.Equal(70f, first.Width.Value);

        LineLayout second = line.Rows[1];
        Assert.Equal([9, 8, 7], Indices(second));
        Assert.Equal([0f, 10, 20], Xs(second));
        Assert.Equal(7, second.Start);
        Assert.Equal(30f, second.Width.Value);

        Assert.Equal(70f, line.Width.Value);
    }

    [Fact]
    public void RowsOfRightToLeftParagraphsReorderNestedRuns()
    {
        // "אב cd הו" in a right-to-left paragraph: "cd" is at level 2. Visually ו ה ␠ c d ␠ ב א.
        const string text = "\u05D0\u05D1 cd \u05D4\u05D5";
        var layout = new LineLayout
        {
            Width = new Pixels(80),
            Length = text.Length,
            ParagraphDirection = TextDirection.RightToLeft,
            Runs =
            [
                new ShapedRun(new FontId(0), [Glyph(0, 7), Glyph(10, 6), Glyph(20, 5)], TextDirection.RightToLeft, 1),
                new ShapedRun(new FontId(0), [Glyph(30, 3), Glyph(40, 4)], TextDirection.LeftToRight, 2),
                new ShapedRun(new FontId(0), [Glyph(50, 2), Glyph(60, 1), Glyph(70, 0)], TextDirection.RightToLeft, 1),
            ],
        };
        var line = new WrappedLine(text, layout, [6], []);
        // The first row is "אב cd ": its trailing space goes to the left end (paragraph level 1).
        Assert.Equal([5, 3, 4, 2, 1, 0], Indices(line.Rows[0]));
        Assert.Equal([0f, 10, 20, 30, 40, 50], Xs(line.Rows[0]));
        Assert.Equal([7, 6], Indices(line.Rows[1]));
        Assert.Equal(TextDirection.LeftToRight, line.Rows[0].Runs[1].Direction);
        Assert.Equal(2, line.Rows[0].Runs[1].BidiLevel);
    }

    [Fact]
    public void CaretPositionsFollowTheRows()
    {
        var line = new WrappedLine(Mixed, MixedLayout(), [7], []);
        Pixels lineHeight = new(20);
        // Bet (index 4) sits at 40..50 in the first row; the caret before it is its right edge.
        Assert.Equal(new Point<Pixels>(50, 0), line.PositionForIndex(4, lineHeight));
        Assert.Equal(new Point<Pixels>(20, 20), line.PositionForIndex(8, lineHeight));
        // At the wrap: the end of the first row, or the start (right edge) of dalet in the second.
        Assert.Equal(new Point<Pixels>(70, 0), line.PositionForIndex(7, lineHeight, WrapAffinity.Upstream));
        Assert.Equal(new Point<Pixels>(30, 20), line.PositionForIndex(7, lineHeight, WrapAffinity.Downstream));
        Assert.Equal(new Point<Pixels>(0, 20), line.PositionForIndex(Mixed.Length, lineHeight));
        Assert.Null(line.PositionForIndex(Mixed.Length + 1, lineHeight));
    }

    [Fact]
    public void HitTestingFollowsTheRows()
    {
        var line = new WrappedLine(Mixed, MixedLayout(), [7], []);
        Pixels lineHeight = new(20);
        Assert.Equal(4, line.ClosestIndexForPosition(new Point<Pixels>(48, 5), lineHeight));
        // 50 is the boundary between bet and alef (logical index 4); alef's right edge is index 3.
        Assert.Equal(4, line.ClosestIndexForPosition(new Point<Pixels>(52, 5), lineHeight));
        Assert.Equal(3, line.ClosestIndexForPosition(new Point<Pixels>(58, 5), lineHeight));
        // Left of the right-to-left second row is the logical end of the text.
        Assert.Equal(9, line.ClosestIndexForPosition(new Point<Pixels>(12, 25), lineHeight));
        Assert.Equal(Mixed.Length, line.ClosestIndexForPosition(new Point<Pixels>(-5, 25), lineHeight));
        Assert.Equal(7, line.ClosestIndexForPosition(new Point<Pixels>(29, 25), lineHeight));
        // Above and below the line clamp to its ends.
        Assert.Equal(0, line.ClosestIndexForPosition(new Point<Pixels>(30, -5), lineHeight));
        Assert.Equal(Mixed.Length, line.ClosestIndexForPosition(new Point<Pixels>(30, 100), lineHeight));
        // Right alignment moves the rows.
        Assert.Equal(9, line.ClosestIndexForPosition(new Point<Pixels>(82, 25), lineHeight, TextAlign.Right, new Pixels(100)));
    }

    [Fact]
    public void DecorationSpansFollowVisualRuns()
    {
        // Color "ab " red and the Hebrew words blue: in visual order the spans are contiguous per run.
        LineLayout layout = MixedLayout();
        DecorationRun[] decorations =
        [
            new(3, Hsla.Red, null, null, null),
            new(Mixed.Length - 3, Hsla.Blue, null, null, null),
        ];
        var spans = new List<(int Decoration, float X0, float X1)>();
        TextPainter.ForEachDecorationSpan(layout, decorations, 0, layout.Length, (d, x0, x1) => spans.Add((d, x0.Value, x1.Value)));
        Assert.Equal([(0, 0f, 30f), (1, 30f, 100f)], spans);

        // The second row of the wrapped line only has the second word.
        var line = new WrappedLine(Mixed, layout, [7], decorations);
        spans.Clear();
        LineLayout row = line.Rows[1];
        TextPainter.ForEachDecorationSpan(row, decorations, row.Start, row.Length, (d, x0, x1) => spans.Add((d, x0.Value, x1.Value)));
        Assert.Equal([(1, 0f, 30f)], spans);

        // A decoration covering only "ג" (index 5) in the first row maps to its glyph.
        DecorationRun[] middle = [new(5, Hsla.Red, null, null, null), new(1, Hsla.Blue, null, null, null), new(4, Hsla.Red, null, null, null)];
        spans.Clear();
        TextPainter.ForEachDecorationSpan(line.Rows[0], middle, 0, 7, (d, x0, x1) => spans.Add((d, x0.Value, x1.Value)));
        Assert.Equal([(0, 0f, 30f), (1, 30f, 40f), (0, 40f, 60f), (2, 60f, 70f)], spans);
    }

    [Fact]
    public void GlyphColorsUseTheGlyphsDecorationInRightToLeftRuns()
    {
        DecorationRun[] decorations = [new(5, Hsla.Red, null, null, null), new(5, Hsla.Blue, null, null, null)];
        var cursor = new TextPainter.DecorationCursor(decorations);
        Assert.Equal(1, cursor.IndexFor(9));
        Assert.Equal(0, cursor.IndexFor(4));
        Assert.Equal(1, cursor.IndexFor(5));
        Assert.Equal(0, cursor.IndexFor(0));
    }

    private static OpenTypeTextSystem? SystemWith(params string[] files)
    {
        var fonts = new FontCollection();
        fonts.AddFile(Path.Combine(AppContext.BaseDirectory, "Fonts", "IBMPlexSans-Regular.ttf"));
        foreach (string file in files)
        {
            string path = Path.Combine("/usr/share/fonts/truetype/noto", file);
            if (!File.Exists(path))
            {
                return null;
            }
            fonts.AddFile(path);
        }
        return new OpenTypeTextSystem(fonts);
    }

    [Fact]
    public void WrappedHebrewRowsHoldContiguousLogicalRanges()
    {
        OpenTypeTextSystem? platform = SystemWith("NotoSansHebrew-Regular.ttf");
        if (platform is null)
        {
            Assert.Skip("Noto Sans Hebrew is not installed (apt-get install fonts-noto-core).");
        }
        var text = new TextSystem(platform);
        const string paragraph = "abc \u05E9\u05DC\u05D5\u05DD \u05E2\u05D5\u05DC\u05DD \u05D2\u05D3\u05D5\u05DC def";
        var font = Font.Create("IBM Plex Sans");
        WrappedLine line = text.ShapeText(paragraph, new Pixels(20), [new TextRun(paragraph.Length, font, Hsla.Black, null, null, null)], new Pixels(90))[0];
        Assert.True(line.WrapCount >= 2, $"{line.WrapCount} wraps");
        int start = 0;
        foreach (LineLayout row in line.Rows)
        {
            Assert.Equal(start, row.Start);
            int[] indices = Indices(row);
            Assert.All(indices, i => Assert.InRange(i, row.Start, row.Length - 1));
            float[] xs = Xs(row);
            Assert.Equal(0f, xs[0], 2);
            for (int i = 1; i < xs.Length; i++)
            {
                Assert.True(xs[i] >= xs[i - 1]);
            }
            // Rows fit (trailing whitespace may hang).
            Assert.True(row.Width.Value <= 100, $"row {row.Start}..{row.Length} is {row.Width} wide");
            start = row.Length;
        }
        Assert.Equal(paragraph.Length, start);
    }

    [Fact]
    public void ArabicJoiningSurvivesAFontRunBoundaryInsideAWord()
    {
        OpenTypeTextSystem? text = SystemWith("NotoSansArabic-Regular.ttf");
        if (text is null)
        {
            Assert.Skip("Noto Sans Arabic is not installed (apt-get install fonts-noto-core).");
        }
        FontId arabic = text.FontId(Font.Create("Noto Sans Arabic"));
        const string word = "\u0633\u0644\u0627\u0645";
        LineLayout whole = text.LayoutLine(word, new Pixels(20), [new FontRun(word.Length, arabic)]);
        // Split after seen (the lam-alef ligature cannot form across runs, so keep it in one run):
        // seen must still take its initial form, which needs the post-context.
        LineLayout split = text.LayoutLine(word, new Pixels(20), [new FontRun(1, arabic), new FontRun(3, arabic)]);
        Assert.Equal(whole.Runs.SelectMany(r => r.Glyphs).Select(g => g.Id), split.Runs.SelectMany(r => r.Glyphs).Select(g => g.Id));
    }
}
