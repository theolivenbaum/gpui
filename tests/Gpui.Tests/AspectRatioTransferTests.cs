namespace Gpui.Tests;

/// <summary>
/// Port-only: <see cref="AspectRatioTransfer.AnySize"/> transfers a flex or grid container's content-based width
/// through its aspect ratio, as CSS does. Rust GPUI (Taffy) only transfers definite sizes.
/// </summary>
public sealed class AspectRatioTransferTests
{
    private static readonly Hsla Button = Rgb(0x336699);

    private static Bounds<ScaledPixels> ButtonBounds(AspectRatioTransfer transfer, float scale = 1)
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() =>
            Div().Flex().ItemsStart().Child(
                // An icon-only button: a 30 × 10 icon and 4 px of padding, aspect-ratio 1.
                Div().Flex().P(Px(4)).AspectRatio(1).AspectRatioTransfer(transfer).Bg(Button).Child(Div().W(Px(30)).H(Px(10)))))));
        if (scale != 1)
        {
            window.PlatformWindow.ScaleFactor = scale;
            window.Refresh();
        }
        return window.Scene.Quads.AsSpan().ToArray().Single(q => q.Background.SolidColor == Button).Bounds;
    }

    [Fact]
    public void DefaultKeepsTheContentHeight() =>
        Assert.Equal(new Size<ScaledPixels>(new(38), new(18)), ButtonBounds(AspectRatioTransfer.DefiniteSizes).Size);

    [Theory]
    [InlineData(1f)]
    [InlineData(1.5f)]
    public void AnySizeMakesTheButtonSquare(float scale)
    {
        Size<ScaledPixels> size = ButtonBounds(AspectRatioTransfer.AnySize, scale).Size;
        Assert.Equal(38 * scale, size.Width.Value);
        Assert.Equal(size.Width, size.Height);
    }
}
