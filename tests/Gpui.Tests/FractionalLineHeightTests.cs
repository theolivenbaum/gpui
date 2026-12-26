namespace Gpui.Tests;

/// <summary>
/// Port-only: <see cref="LineHeightRounding.Fractional"/> keeps CSS-like fractional line heights
/// (13 px × 1.4 = 18.2 px) instead of GPUI's rounded/pixel-snapped ones.
/// </summary>
public sealed class FractionalLineHeightTests
{
    private static readonly Hsla Marker = Rgb(0x123456);

    private static Quad MarkerQuad(Scene scene) =>
        scene.Quads.AsSpan().ToArray().Single(q => q.Background.SolidColor == Marker);

    private static Div Lines(LineHeightRounding? rounding)
    {
        Div column = Div().Flex().FlexCol().TextSize(Px(13)).LineHeight(DefiniteLength.Fraction(1.4f));
        if (rounding is { } r)
        {
            column = column.LineHeightRounding(r);
        }
        return column
            .Child(Div().Child("a")).Child(Div().Child("b")).Child(Div().Child("c")).Child(Div().Child("d"))
            .Child(Div().H(Px(10)).W(Px(10)).Bg(Marker));
    }

    [Fact]
    public void DefaultLineHeightsAreSnappedLikeGpui()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() => Lines(null))));
        Assert.Equal(72f, MarkerQuad(window.Scene).Bounds.Origin.Y.Value); // 4 × 18
    }

    [Fact]
    public void FractionalLineHeightsAccumulateLikeCss()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() => Lines(LineHeightRounding.Fractional))));
        Assert.Equal(73f, MarkerQuad(window.Scene).Bounds.Origin.Y.Value); // 4 × 18.2 = 72.8, snapped
    }

    [Fact]
    public void LineHeightInPixelsHonorsTheRounding()
    {
        var style = new TextStyle { FontSize = Px(13), LineHeight = DefiniteLength.Fraction(1.4f) };
        Assert.Equal(18f, style.LineHeightInPixels(Px(16)).Value);
        Assert.Equal(18.2f, (style with { LineHeightRounding = LineHeightRounding.Fractional }).LineHeightInPixels(Px(16)).Value, 3);
    }
}
