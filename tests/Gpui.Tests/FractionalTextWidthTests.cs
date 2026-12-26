using Gpui.Text;
using HarfBuzz.Collection;

namespace Gpui.Tests;

/// <summary>
/// Port-only: <see cref="TextWidthRounding.Fractional"/> keeps text widths and glyph origins fractional, so rows of text
/// boxes don't drift against a browser (GPUI rounds each measured width up and paints at the snapped origin).
/// </summary>
public sealed class FractionalTextWidthTests
{
    private static readonly Hsla Marker = Rgb(0x123456);

    // Ten one-letter boxes in a row: test glyphs are 6 px wide, plus 0.4 px letter-spacing = 6.4 px each.
    private static Div Words(TextWidthRounding? rounding)
    {
        Div row = Div().Flex().FlexRow().TextSize(Px(10)).LetterSpacing(Px(0.4f));
        if (rounding is { } r)
        {
            row = row.TextWidthRounding(r);
        }
        for (int i = 0; i < 10; i++)
        {
            row.Child(Div().Child("a"));
        }
        return row.Child(Div().W(Px(5)).H(Px(5)).Bg(Marker));
    }

    private static (float MarkerX, float[] GlyphX) Render(TextWidthRounding? rounding)
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() => Words(rounding))));
        float marker = window.Scene.Quads.AsSpan().ToArray().Single(q => q.Background.SolidColor == Marker).Bounds.Origin.X.Value;
        return (marker, [.. window.Scene.MonochromeSprites.AsSpan().ToArray().Select(s => s.Bounds.Origin.X.Value).Order()]);
    }

    [Fact]
    public void DefaultWidthsRoundUpPerBox()
    {
        (float marker, float[] glyphs) = Render(null);
        Assert.Equal(70f, marker); // 10 × ceil(6.4)
        Assert.Equal(glyphs[0] + 14, glyphs[2]);
    }

    [Fact]
    public void FractionalWidthsAccumulateLikeCss()
    {
        (float marker, float[] glyphs) = Render(TextWidthRounding.Fractional);
        Assert.Equal(64f, marker); // 10 × 6.4
        // The third box starts at 12.8: painted there (quarter-pixel variant 12.75), not at its snapped bounds (13).
        Assert.Equal(glyphs[0] + 12, glyphs[2]);
        Assert.Equal(glyphs[0] + 32, glyphs[5]); // 32.0
    }

    /// <summary>
    /// A box stretched to its content-sized column gets its inner width back by subtracting its padding and borders
    /// from the column's width, a float a few ulps under the text width it measured (55.342 → 55.341995). With fractional
    /// widths that used to wrap the last word (Tesserae's "List view" toggles); snapped widths are whole device pixels.
    /// </summary>
    [Theory]
    [InlineData("List view", 12.75f, 8f)]
    [InlineData("List view", 14.25f, 4f)]
    [InlineData("Add filter", 11.5f, 31f)]
    public void TextLaidOutAtItsMeasuredWidthDoesNotWrap(string label, float size, float padding)
    {
        var fonts = new FontCollection();
        fonts.AddFile(Path.Combine(AppContext.BaseDirectory, "Fonts", "IBMPlexSans-Regular.ttf"));
        var cx = new TestAppContext(0, new OpenTypeTextSystem(fonts));
        float Height(WhiteSpace whiteSpace)
        {
            var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() =>
            {
                Div box = Div().Px(Px(padding)).Border1().BorderColor(Marker).TextSize(Px(size)).FractionalTextWidth().Child(label);
                box.Style.TextMut.WhiteSpace = whiteSpace;
                return Div().Flex().FlexCol().ItemsStart().Child(Div().Flex().FlexCol().Child(box));
            })), new Size<Pixels>(800, 200));
            return window.Scene.Quads.AsSpan().ToArray().Single(q => q.BorderColor == Marker).Bounds.Size.Height.Value;
        }
        Assert.Equal(Height(WhiteSpace.Nowrap), Height(WhiteSpace.Normal));
    }

    [Fact]
    public void FractionalRowsFitWithinALayoutUnit()
    {
        // Ten 10 px clusters with a break opportunity after the fifth, laid out a few ulps narrower than measured.
        string text = "aaaa bbbbb";
        var layout = new LineLayout
        {
            FontSize = new Pixels(10),
            Width = new Pixels(100.1f),
            Ascent = new Pixels(8),
            Descent = new Pixels(2),
            Length = text.Length,
            Runs = [new ShapedRun(new FontId(0), [.. Enumerable.Range(0, text.Length).Select(i => new ShapedGlyph(new GlyphId(1), new Point<Pixels>(new Pixels(i * 10.01f), Pixels.Zero), i, false))])],
        };
        var narrower = new Pixels(MathF.BitDecrement(MathF.BitDecrement(100.1f)));
        // GPUI (snapped widths, Rust's behavior): any overflow wraps.
        Assert.Equal([5], TextSystem.ComputeWraps(text, layout, narrower));
        Assert.Empty(TextSystem.ComputeWraps(text, layout, narrower, widthRounding: TextWidthRounding.Fractional));
        // A real overflow (a 64th of a pixel or more) still wraps.
        Assert.Equal([5], TextSystem.ComputeWraps(text, layout, new Pixels(100.1f - (1f / 64)), widthRounding: TextWidthRounding.Fractional));
    }
}
