using Gpui.Text;

namespace Gpui.Tests;

/// <summary>
/// Where wrapped text breaks. Rust GPUI wraps at UAX #14 line break opportunities (<c>wrap_plan</c> over ICU's line
/// segmenter), not only at white space, and breaks a word wider than the line between clusters (CSS
/// <c>overflow-wrap: anywhere</c>). Port-only <see cref="OverflowWrap.Normal"/> lets such a word overflow, as CSS's default.
/// </summary>
public sealed class LineBreakingTests
{
    // Every UTF-16 unit is a 10 px cluster.
    private static LineLayout Monospace(string text) => new()
    {
        FontSize = new Pixels(10),
        Width = new Pixels(text.Length * 10),
        Ascent = new Pixels(8),
        Descent = new Pixels(2),
        Length = text.Length,
        Runs = [new ShapedRun(new FontId(0), [.. Enumerable.Range(0, text.Length).Select(i => new ShapedGlyph(new GlyphId(1), new Point<Pixels>(new Pixels(i * 10), Pixels.Zero), i, false))])],
    };

    private static int[] Wraps(string text, string fittingPrefix, OverflowWrap overflowWrap = OverflowWrap.Anywhere) =>
        TextSystem.ComputeWraps(text, Monospace(text), new Pixels(fittingPrefix.Length * 10), overflowWrap);

    // Rust's `test_wrap_line_break_opportunities`, plus hyphens: the first row is the longest prefix ending at a
    // break opportunity that fits.
    [Theory]
    [InlineData("aaa required!", "aaa required", 4)]
    [InlineData("aaa foo/bar", "aaa foo/", 8)]
    [InlineData("aaa (hello)", "aaa (hello", 4)]
    [InlineData("aaa a\u00a0b", "aaa a\u00a0", 4)]
    [InlineData("aaa \u4f60\u597d\uff01", "aaa \u4f60\u597d", 5)]
    [InlineData("aaa foo-bar", "aaa foo-b", 8)]
    [InlineData("aaa foo\u2010bar", "aaa foo\u2010b", 8)]
    [InlineData("aaa foo\u00adbar", "aaa foo\u00adb", 8)]
    [InlineData("aaa --tss-label", "aaa --tss-l", 10)]
    // UAX #14 LB25: no break between a hyphen and a digit.
    [InlineData("aaa 5-10", "aaa 5-1", 4)]
    public void WrapsAtLineBreakOpportunities(string text, string fittingPrefix, int expected) =>
        Assert.Equal([expected], Wraps(text, fittingPrefix));

    [Fact]
    public void IdeographsBreakBetweenCharacters() =>
        Assert.Equal([3, 6], Wraps("\u4e00\u4e8c\u4e09\u56db\u4e94\u516d\u4e03", "\u4e00\u4e8c\u4e09"));

    [Fact]
    public void TrailingSpacesHang() =>
        Assert.Equal([6], Wraps("aaaa  bb", "aaaa"));

    [Fact]
    public void AnywhereBreaksAWordWiderThanTheLine()
    {
        Assert.Equal([4], Wraps("abcdef", "abcd"));
        Assert.Equal([3, 7, 10], Wraps("aa abcdef gh", "abcd"));
    }

    [Fact]
    public void NormalLetsAWordWiderThanTheLineOverflow()
    {
        Assert.Empty(Wraps("abcdef", "abcd", OverflowWrap.Normal));
        Assert.Equal([3, 10], Wraps("aa abcdef gh", "abcd", OverflowWrap.Normal));
        // Break opportunities inside the long word are still taken.
        Assert.Equal([3, 8], Wraps("aa abcd-efgh", "abcd", OverflowWrap.Normal));
        Assert.Equal([3], Wraps("\u4e00\u4e8c\u4e09\u56db", "\u4e00\u4e8c\u4e09", OverflowWrap.Normal));
    }

    [Fact]
    public void TextElementsWrapWithTheirOverflowWrap()
    {
        int Rows(OverflowWrap wrap)
        {
            var cx = new TestAppContext(0);
            var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() =>
                Div().W(Px(30)).TextSize(Px(10)).OverflowWrap(wrap).Child("Supercalifragilistic"))));
            return window.Scene.MonochromeSprites.AsSpan().ToArray().Select(s => s.Bounds.Origin.Y.Value).Distinct().Count();
        }
        Assert.True(Rows(OverflowWrap.Anywhere) > 1);
        Assert.Equal(1, Rows(OverflowWrap.Normal));
    }
}
