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
}
