namespace Gpui.Tests;

/// <summary>
/// Port-only: CSS <c>calc(p% + length)</c> lengths (<see cref="DefiniteLengthKind.Calc"/>) for sizes, insets, margins
/// and padding, and percentage translations (<see cref="ElementTransform.TranslationFractionX"/>). Rust GPUI has
/// neither (its Taffy build leaves out the <c>calc</c> feature).
/// </summary>
public sealed class CalcLengthTests
{
    private static readonly Hsla Red = Rgb(0xff0000), Blue = Rgb(0x0000ff);

    private static Bounds<ScaledPixels> BoundsOf(Func<Div> render, Hsla color, float scale = 1)
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() => render())));
        if (scale != 1)
        {
            window.PlatformWindow.ScaleFactor = scale;
            window.Refresh();
        }
        Quad[] quads = window.Scene.Quads.AsSpan().ToArray();
        return quads.SingleOrDefault(q => q.Background.SolidColor == color).Bounds is { IsEmpty: false } b ? b
            : throw new Xunit.Sdk.XunitException(string.Join("; ", quads.Select(q => $"{q.Background.SolidColor} {q.Bounds}")));
    }

    [Fact]
    public void CalcWidthSubtractsPixelsFromThePercentage()
    {
        Bounds<ScaledPixels> bounds = BoundsOf(() => Div().W(Px(200)).Child(Div().W(Length.Calc(1f, Px(-12))).H(Px(10)).Bg(Red)), Red);
        Assert.Equal(188f, bounds.Size.Width.Value);
    }

    [Fact]
    public void CalcInsetsPlaceAbsoluteChildren()
    {
        // left: calc(50% - 10px); top: calc(100% - 30px) in a 200 × 100 relative box.
        Bounds<ScaledPixels> bounds = BoundsOf(() => Div().Relative().W(Px(200)).H(Px(100)).Child(
            Div().Absolute().Left(Length.Calc(0.5f, Px(-10))).Top(Length.Calc(1f, Px(-30))).Size(Px(20)).Bg(Red)), Red);
        Assert.Equal(new Point<ScaledPixels>(new(90), new(70)), bounds.Origin);
    }

    [Fact]
    public void CalcMarginsAndPaddingResolveAgainstTheWidth()
    {
        // margin-left: calc(10% + 5px) and padding-left: calc(25% - 10px) of a 200 px wide parent (a definite-width
        // box: Taffy sizes an auto-width box with percentage padding from its content without the padding).
        Bounds<ScaledPixels> child = BoundsOf(() => Div().Flex().W(Px(200)).Child(
            Div().Flex().W(Px(100)).Ml(Length.Calc(0.1f, Px(5))).Pl(DefiniteLength.Calc(0.25f, Px(-10))).Child(Div().Size(Px(10)).Bg(Red))), Red);
        Assert.Equal(25f + 40f, child.Origin.X.Value);
    }

    [Fact]
    public void CalcOfAnIndefiniteBasisIsAuto()
    {
        // The parent's height comes from its content, so calc(100% - 10px) can't resolve: the child is auto (content height).
        Bounds<ScaledPixels> bounds = BoundsOf(() => Div().Flex().FlexCol().W(Px(100)).Child(
            Div().H(Length.Calc(1f, Px(-10))).Bg(Red).Child(Div().Size(Px(20)))), Red);
        Assert.Equal(20f, bounds.Size.Height.Value);
    }

    [Fact]
    public void CalcOffsetsSnapToDevicePixels()
    {
        // At 1.5x: 200 px is 300 device px, -12.5 px rounds to -19 device px (like any authored length).
        Bounds<ScaledPixels> bounds = BoundsOf(() => Div().W(Px(200)).Child(Div().W(Length.Calc(1f, Px(-12.5f))).H(Px(10)).Bg(Red)), Red, 1.5f);
        Assert.Equal(300f - 19f, bounds.Size.Width.Value);
    }

    [Fact]
    public void CalcLengthsResolveToPixels()
    {
        Assert.Equal(88f, DefiniteLength.Calc(1f, Px(-12)).ToPixels(Px(100), Px(16)).Value);
        Assert.Equal(58f, DefiniteLength.Calc(0.5f, Rems(0.5f)).ToPixels(Px(100), Px(16)).Value);
        Assert.Equal("calc(100% + -12px)", DefiniteLength.Calc(1f, Px(-12)).ToString());
        Assert.True(DefiniteLength.Calc(0, Px(0)).IsZero);
    }

    [Fact]
    public void PercentTranslationMovesByTheElementsOwnSize()
    {
        // translate(-50%, 25%) of a 40 × 20 box at (30, 30), plus 2 px: (30 - 20 + 2, 30 + 5).
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() =>
            Div().P(Px(30)).Child(Div().W(Px(40)).H(Px(20)).Bg(Red).TranslatePercent(-0.5f, 0.25f).Translate(new Point<Pixels>(2, 0))))));
        Quad quad = window.Scene.Quads.AsSpan().ToArray().Single(q => q.Background.SolidColor == Red);
        Assert.Equal(new Point<ScaledPixels>(new(12), new(35)), quad.Transform.TransformBounds(quad.Bounds).Origin);
    }

    [Fact]
    public void PercentTranslationIsNotIdentity()
    {
        Assert.False((ElementTransform.Identity with { TranslationFractionX = 0.1f }).IsIdentity);
        var matrix = (ElementTransform.Identity with { TranslationFractionY = -1f }).ToMatrix(new Bounds<Pixels>(new(10, 10), new(40, 20)));
        Assert.Equal((10f, -10f), matrix.Apply(10, 10));
    }
}
