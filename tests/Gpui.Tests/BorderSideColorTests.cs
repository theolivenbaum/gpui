using Gpui.Renderer.Software;

namespace Gpui.Tests;

/// <summary>Port-only: per-side border colors (CSS <c>border-top-color</c> etc.).</summary>
public sealed class BorderSideColorTests
{
    private static readonly Hsla Top = Rgb(0xff0000), Right = Rgb(0x00ff00), Bottom = Rgb(0x0000ff), Left = Rgb(0x000000);

    private static Bounds<ScaledPixels> Rect(float x, float y, float w, float h) => new(new(new(x), new(y)), new(new(w), new(h)));

    private static Framebuffer Render(Quad quad, int width = 64, int height = 64)
    {
        var scene = new Scene();
        scene.Insert(quad);
        scene.Finish();
        var target = new Framebuffer();
        target.Resize(width, height);
        new SoftwareRenderer { ClearColor = 0xFFFFFFFF }.Draw(scene, target);
        return target;
    }

    private static Quad Bordered(float radius) => new()
    {
        Bounds = Rect(8, 8, 48, 40),
        ContentMask = new(Rect(0, 0, 64, 64)),
        Background = Rgb(0xffffff),
        BorderColor = Rgb(0x808080),
        BorderColors = new Edges<Hsla>(Top, Right, Bottom, Left),
        BorderWidths = new Edges<ScaledPixels>(new(4), new(8), new(4), new(8)),
        CornerRadii = Corners<ScaledPixels>.All(new(radius)),
    };

    [Fact]
    public void DivsWithoutSideColorsPaintOneBorderColor()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() => Div().Size(Px(20)).Border2().BorderColor(Top))));
        Quad quad = Assert.Single(window.Scene.Quads.AsSpan().ToArray());
        Assert.Null(quad.BorderColors);
        Assert.Equal(Top, quad.BorderColor);
    }

    [Fact]
    public void SideColorsFallBackToTheBorderColor()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() =>
            Div().Size(Px(20)).Border2().BorderColor(Top).BorderLeftColor(Left).BorderBottomColor(Bottom))));
        Quad quad = Assert.Single(window.Scene.Quads.AsSpan().ToArray());
        Assert.Equal(new Edges<Hsla>(Top, Top, Bottom, Left), quad.BorderColors);
    }

    [Fact]
    public void ASideColorAloneMakesTheBorderVisible()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() => Div().Size(Px(20)).BorderB1().BorderBottomColor(Bottom))));
        Quad quad = Assert.Single(window.Scene.Quads.AsSpan().ToArray());
        Assert.Equal(Bottom, quad.BorderColors!.Value.Bottom);
        Assert.True(quad.BorderColors!.Value.Top.IsTransparent);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(10f)]
    public void EachSidePaintsItsOwnColor(float radius)
    {
        Framebuffer fb = Render(Bordered(radius));
        Assert.Equal(0xFFFF0000u, fb.GetPixel(32, 9));  // top
        Assert.Equal(0xFF00FF00u, fb.GetPixel(52, 28)); // right
        Assert.Equal(0xFF0000FFu, fb.GetPixel(32, 46)); // bottom
        Assert.Equal(0xFF000000u, fb.GetPixel(10, 28)); // left
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(32, 28)); // inside
    }

    // Square corners split on the diagonal from the outer corner (8, 8) to the inner one (16, 12): in the top-left
    // corner box, a point above that line is top-colored, one below is left-colored.
    [Fact]
    public void SquareCornersSplitOnTheOuterToInnerDiagonal()
    {
        Framebuffer fb = Render(Bordered(0));
        Assert.Equal(0xFFFF0000u, fb.GetPixel(14, 8));  // (6.5, 0.5) from the outer corner: above the line
        Assert.Equal(0xFF000000u, fb.GetPixel(9, 11));  // (1.5, 3.5): below it
        Assert.Equal(0xFFFF0000u, fb.GetPixel(53, 8));  // top-right corner box, near the top
        Assert.Equal(0xFF00FF00u, fb.GetPixel(55, 11)); // ... near the right
    }
}
