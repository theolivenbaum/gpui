using Gpui.Renderer.Software;

namespace Gpui.Tests;

/// <summary>Port-only: CSS-like paint transforms of divs (<see cref="ElementTransform"/>, <see cref="Window.PushPaintTransform"/>).</summary>
public sealed class PaintTransformTests
{
    private static readonly Hsla Red = Rgb(0xff0000), Blue = Rgb(0x0000ff);

    private static Framebuffer Render(Func<IIntoElement> render, int size = 100)
    {
        var snapshots = new SnapshotRenderer();
        return snapshots.Render((_, _) => render(), new Size<Pixels>(size, size));
    }

    [Fact]
    public void UntransformedDivsPaintUntransformedQuads()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() => Div().Size(Px(20)).Bg(Red))));
        Quad quad = Assert.Single(window.Scene.Quads.AsSpan().ToArray());
        Assert.True(quad.Transform.IsIdentity);
    }

    [Fact]
    public void ScalingIsBakedIntoAxisAlignedGeometry()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() =>
            Div().P(Px(20)).Child(Div().Size(Px(20)).Bg(Red).Border2().BorderColor(Blue).RoundedMd().Scale(2)))));
        Quad[] quads = window.Scene.Quads.AsSpan().ToArray();
        Quad background = quads.Single(q => q.Background.SolidColor == Red);
        // 20 px about its center (30, 30) doubled: 40 px from (10, 10).
        Assert.Equal(new Bounds<ScaledPixels>(new(new(10), new(10)), new(new(40), new(40))), background.Bounds);
        Assert.True(background.Transform.IsIdentity);
        Quad border = quads.Single(q => q.BorderColor == Blue);
        Assert.Equal(4f, border.BorderWidths.Top.Value);
        Assert.Equal(12f, border.CornerRadii.TopLeft.Value); // rounded-md is 6 px
    }

    [Fact]
    public void RotationKeepsLayoutAndHitboxes()
    {
        int clicks = 0;
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() =>
            Div().Flex().Child(Div().WithId("rotated").W(Px(40)).H(Px(20)).Bg(Red).Rotate(new Radians(MathF.PI / 2)).OnClick((_, _, _) => clicks++))
                .Child(Div().Size(Px(10)).Bg(Blue)))));
        Quad[] quads = window.Scene.Quads.AsSpan().ToArray();
        Quad rotated = quads.Single(q => q.Background.SolidColor == Red);
        Assert.Equal(MathF.PI / 2, rotated.Transform.Angle, 4);
        // The sibling stays where layout put it.
        Assert.Equal(40f, quads.Single(q => q.Background.SolidColor == Blue).Bounds.Origin.X.Value);
        // Mouse events hit the untransformed bounds.
        window.SimulateClick(new Point<Pixels>(35, 5));
        Assert.Equal(1, clicks);
    }

    // A 60×20 bar rotated a quarter turn about its center (50, 50) covers x 40..60, y 20..80.
    [Fact]
    public void RotatedQuadsRenderInTheirRotatedPlace()
    {
        Framebuffer fb = Render(() => Div().Size(Px(100)).Flex().ItemsCenter().JustifyCenter()
            .Child(Div().W(Px(60)).H(Px(20)).Bg(Red).Rotate(new Radians(MathF.PI / 2))));
        Assert.Equal(0xFFFF0000u, fb.GetPixel(50, 25));
        Assert.Equal(0xFFFF0000u, fb.GetPixel(50, 75));
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(25, 50));
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(75, 50));
    }

    // A 40 px square turned 45° about (50, 50): its corners reach 50 ± 28.3 along the axes.
    [Fact]
    public void RotatedSquaresBecomeDiamondsWithAntialiasedEdges()
    {
        Framebuffer fb = Render(() => Div().Size(Px(100)).Flex().ItemsCenter().JustifyCenter()
            .Child(Div().Size(Px(40)).Bg(Red).Rotate(new Radians(MathF.PI / 4))));
        Assert.Equal(0xFFFF0000u, fb.GetPixel(50, 24));
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(32, 32)); // the unrotated corner
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(50, 20));
        int partial = 0;
        for (int x = 0; x < 100; x++)
        {
            uint p = fb.GetPixel(x, 40);
            if (((p >> 8) & 0xff) is > 10 and < 245)
            {
                partial++;
            }
        }
        Assert.True(partial >= 2, "the diamond's edges are antialiased");
    }

    [Fact]
    public void ChildrenAndTextRotateWithTheirParent()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() =>
            Div().Size(Px(60)).Rotate(new Radians(0.3f)).Child(Div().Size(Px(10)).Bg(Blue)).Child("ab"))));
        Quad child = window.Scene.Quads.AsSpan().ToArray().Single(q => q.Background.SolidColor == Blue);
        Assert.Equal(0.3f, child.Transform.Angle, 4);
        MonochromeSprite glyph = window.Scene.MonochromeSprites.AsSpan()[0];
        Assert.False(glyph.Transformation.IsUnit);
        Assert.Equal(MathF.Cos(0.3f), glyph.Transformation.M00, 4);
    }

    [Fact]
    public void ScaledTextIsRasterizedAtItsScale()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() =>
            Div().TextSize(Px(10)).Child(Div().Child("a")).Child(Div().Scale(3).TransformOrigin(0, 0).Child("a")))));
        MonochromeSprite[] glyphs = window.Scene.MonochromeSprites.AsSpan().ToArray();
        Assert.Equal(2, glyphs.Length);
        // The test font's glyph box is 0.5 em wide: 5 px plain, 15 px rasterized for the scaled one.
        Assert.Equal(5f, glyphs[0].Bounds.Size.Width.Value);
        Assert.Equal(15f, glyphs[1].Bounds.Size.Width.Value);
        Assert.Equal(1f / 3 * 3, glyphs[1].Transformation.M00, 4); // scale 3 · 1/3
    }

    [Fact]
    public void PathsTakeTheFullTransform()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() =>
            Div().Size(Px(40)).Scale(2).TransformOrigin(0, 0).Child(Canvas((bounds, w, _) =>
            {
                using var path = new PathBuilder();
                path.MoveTo(new Point<Pixels>(0, 0)).LineTo(new Point<Pixels>(10, 0)).LineTo(new Point<Pixels>(10, 10)).Close();
                w.PaintPath(path, Red);
            }).SizeFull()))));
        PaintedPath path = Assert.Single(window.Scene.Paths.AsSpan().ToArray());
        Assert.Equal(20f, path.Bounds.Size.Width.Value);
    }

    [Fact]
    public void ElementTransformComposesAboutItsOrigin()
    {
        var bounds = new Bounds<Pixels>(new Point<Pixels>(10, 10), new Size<Pixels>(20, 20));
        TransformationMatrix m = (ElementTransform.Identity with { Rotation = new Radians(MathF.PI / 2) }).ToMatrix(bounds);
        (float x, float y) = m.Apply(10, 10); // top-left corner → top-right, about the center (20, 20)
        Assert.Equal(30f, x, 3);
        Assert.Equal(10f, y, 3);
        Assert.True(ElementTransform.Identity.ToMatrix(bounds).IsUnit);
        Assert.True(new ElementTransform().IsIdentity);
    }
}
