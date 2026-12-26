namespace Gpui.Tests;

/// <summary>The content mask a clipping div gives its children (GPUI's <c>Style::overflow_mask</c>).</summary>
public class OverflowMaskTests
{
    private sealed class Clip(Func<Div, Div> configure) : IRender<Clip>
    {
        public IIntoElement Render(Window window, Context<Clip> cx) =>
            Div().Size(Px(200)).Child(
                configure(Div().Absolute().Left(Px(10)).Top(Px(20)).Size(Px(40)))
                    .Child(Div().Absolute().Left(Px(-12)).W(Px(64)).H(Px(16)).Bg(Rgb(0x0000ff))));
    }

    private static Bounds<ScaledPixels> BarMask(Func<Div, Div> configure)
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new Clip(configure)));
        foreach (Quad quad in window.Scene.Quads.AsSpan())
        {
            if (quad.Background.SolidColor == (Hsla)Rgb(0x0000ff))
            {
                return quad.ContentMask.Bounds;
            }
        }
        throw new InvalidOperationException("no bar");
    }

    private static Bounds<ScaledPixels> Rect(float x, float y, float w, float h) => new(new(new(x), new(y)), new(new(w), new(h)));

    [Fact]
    public void AVisibleBorderIsNotPartOfTheClip()
    {
        // Children are clipped to the box inside a visible border, so the border never draws over them.
        Assert.Equal(Rect(12, 21, 36, 38), BarMask(div => div.OverflowHidden().BorderL2().BorderT1().BorderR2().BorderB1().BorderColor(Rgb(0x888888))));
    }

    [Fact]
    public void AnInvisibleBorderIsPartOfTheClip()
    {
        Assert.Equal(Rect(10, 20, 40, 40), BarMask(div => div.OverflowHidden().Border2()));
    }

    [Fact]
    public void OneHiddenAxisClipsTheOtherToItsBorder()
    {
        // GPUI's overflow_mask: with only y hidden the mask is the border box vertically and the padding
        // box horizontally (and the other way around with only x hidden).
        Func<Div, Div> bordered = div => div.Border2().BorderColor(Rgb(0x888888));
        Assert.Equal(Rect(12, 20, 36, 40), BarMask(div => bordered(div).OverflowYHidden()));
        Assert.Equal(Rect(10, 22, 40, 36), BarMask(div => bordered(div).OverflowXHidden()));
    }
}
