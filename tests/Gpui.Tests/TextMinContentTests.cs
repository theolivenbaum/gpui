using Gpui.Text;
using HarfBuzz.Collection;

namespace Gpui.Tests;

/// <summary>
/// The automatic minimum size of flex items holding text (reported by Tesserae: toolbar groups). Taffy gives an
/// overflow-visible flex item its min-content size, as CSS does, in the port as in Rust; what differs from CSS is the
/// text's min-content width: Rust GPUI's text measure doesn't wrap intrinsic probes, so it is the max-content width.
/// Bounds below are from Rust GPUI 9b5c8f9 + Taffy 0.16.1 (a scratch crate on the reference, CosmicText, IBM Plex Sans
/// 14px) and from Chromium (Playwright), for a 120px row of three block children.
/// </summary>
public sealed class TextMinContentTests
{
    private static readonly Lazy<OpenTypeTextSystem> s_fonts = new(() =>
    {
        var system = new OpenTypeTextSystem(new FontCollection());
        system.AddFonts([(ReadOnlyMemory<byte>)File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fonts", "IBMPlexSans-Regular.ttf"))]);
        return system;
    });

    private static (float X, float W)[] Row(string[] labels, Func<Div, Div> child, TextMinContent? minContent = null)
    {
        var cx = new TestAppContext(0, s_fonts.Value);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() =>
        {
            Div row = Div().Flex().FlexRow().W(Px(120)).H(Px(30)).FontFamily("IBM Plex Sans").TextSize(Px(14));
            if (minContent is { } m)
            {
                row = row.TextMinContent(m);
            }
            for (int i = 0; i < labels.Length; i++)
            {
                row = row.Child(child(Div().Bg(Rgb((uint)(0x100000 + i))).Child(labels[i])));
            }
            return Div().SizeFull().Child(row);
        })), new Size<Pixels>(400, 100));
        return [.. window.Scene.Quads.AsSpan().ToArray()
            .Where(q => q.Background.SolidColor.A > 0)
            .Select(q => (q.Bounds.Origin.X.Value, q.Bounds.Size.Width.Value))];
    }

    private static readonly string[] Words = ["Bookmarks", "Annotations", "Zoom"];
    private static readonly string[] Phrases = ["Zoom in", "Zoom out", "Fit page"];

    [Fact]
    public void UnbreakableWordsKeepTheirWidthAndOverflowAsInRustAndChromium()
    {
        // Rust: x 0 / 71.5 / 148, widths 71.5 / 76.5 / 36 (quads snap to pixels here). Chromium: 71.1 / 76.1 / 36.0.
        Assert.Equal([(0f, 72f), (72f, 77f), (149f, 36f)], Row(Words, d => d));
        Assert.Equal([(0f, 72f), (72f, 77f), (149f, 36f)], Row(Words, d => d, TextMinContent.Css));
        Assert.Equal([(0f, 72f), (72f, 77f), (149f, 36f)], Row(Words, d => d.WhitespaceNowrap(), TextMinContent.Css));
    }

    [Fact]
    public void WrappableTextIsNoNarrowerThanUnwrappedByDefaultAsInRust()
    {
        // Rust: widths 51 / 60 / 50.5, overflowing the row; Chromium shrinks them to 37.8 / 44.8 / 37.4 and wraps.
        Assert.Equal([(0f, 51f), (51f, 60f), (111f, 51f)], Row(Phrases, d => d));
    }

    [Fact]
    public void CssMinContentLetsWrappableTextShrinkAsInChromium()
    {
        // Chromium: x 0 / 37.84 / 82.59, widths 37.84 / 44.75 / 37.41.
        (float X, float W)[] row = Row(Phrases, d => d, TextMinContent.Css);
        Assert.Equal(3, row.Length);
        float[] chromium = [37.84f, 44.75f, 37.41f];
        for (int i = 0; i < 3; i++)
        {
            Assert.InRange(row[i].W, chromium[i] - 1, chromium[i] + 1);
        }
        Assert.Equal(120f, row[2].X + row[2].W, 0.5f);
    }

    [Fact]
    public void CssMinContentIsTheWidestUnbreakableSegment()
    {
        // A flex item in a zero-width row shrinks to its automatic minimum size, its min-content width.
        var cx = new TestAppContext(0, s_fonts.Value);
        float Width(string text, TextMinContent minContent, OverflowWrap wrap)
        {
            var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() =>
                Div().SizeFull().Child(Div().Flex().W(Px(0)).Child(Div().Bg(Rgb(0x123456))
                    .FontFamily("IBM Plex Sans").TextSize(Px(14)).TextMinContent(minContent).OverflowWrap(wrap).Child(text))))),
                new Size<Pixels>(400, 100));
            return window.Scene.Quads.AsSpan().ToArray().Single().Bounds.Size.Width.Value;
        }
        float zoom = Width("Zoom", TextMinContent.Unwrapped, OverflowWrap.Anywhere);
        Assert.Equal(zoom, Width("Zoom in", TextMinContent.Css, OverflowWrap.Anywhere));
        Assert.Equal(zoom, Width("Zoom in", TextMinContent.Css, OverflowWrap.Normal));
        Assert.Equal(zoom, Width("in Zoom", TextMinContent.Css, OverflowWrap.Anywhere));
        Assert.True(Width("Zoom in", TextMinContent.Unwrapped, OverflowWrap.Anywhere) > zoom);
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TextInNestedBaselineRowsKeepsItsFinalWidth(bool definiteHostHeight)
    {
        // Reported by Tesserae: baseline alignment lays the nested rows out once more at their min-content width, and
        // Taffy 0.16.1 left the text wrapped at that width ("Ask" / "anything...") inside its 800px-wide box when
        // the outer row had a definite height. Port deviation: the text's layout comes from its final layout.
        var cx = new TestAppContext(0, s_fonts.Value);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() =>
        {
            Div row = Div().Flex().ItemsBaseline()
                .Child(Div().WFull().TextMinContent(TextMinContent.Css).FontFamily("IBM Plex Sans").TextSize(Px(14)).Child("Ask anything..."))
                .Child(Div().W(Px(1)).H(Px(10)));
            Div host = Div().Flex().ItemsBaseline().Child(Div().Flex().FlexCol().WFull().Child(row)).Child(Div().W(Px(1)).H(Px(10)));
            if (definiteHostHeight)
            {
                host = host.H(Px(150));
            }
            return Div().Flex().FlexCol().W(Px(800)).Child(host);
        })), new Size<Pixels>(800, 600));

        float[] glyphTops = [.. window.Scene.MonochromeSprites.AsSpan().ToArray().Select(s => s.Bounds.Origin.Y.Value).Distinct()];
        Assert.NotEmpty(glyphTops);
        Assert.True(glyphTops.Max() - glyphTops.Min() < 10, $"glyph rows at {string.Join(", ", glyphTops)}");
    }
}
