using Gpui.Renderer.Software;

namespace Gpui.Tests;

/// <summary>
/// A shadow's spread changes its corner radii as CSS does (Backgrounds 3 §7.1.1), so a ring around a circle stays
/// circular and square corners stay square: upstream d259dfb (#928), which made the port-only opt-in
/// <c>BoxShadowCorners.Spread</c> the default (and only) behavior.
/// </summary>
public sealed class ShadowSpreadRadiiTests
{
    // Port of window.rs `test_shadow_spread_keeps_the_shape_of_corners`: the element's radius, how far the spread
    // moves the edge outward, and the radius CSS gives the shadow (drop and inset alike).
    [Theory]
    [InlineData(12f, 0f, 12f, 1f)]
    [InlineData(12f, 8f, 20f, 1f)]
    [InlineData(12f, -8f, 4f, 1f)]
    [InlineData(12f, -16f, 0f, 1f)]
    [InlineData(4f, 8f, 11f, 1f)]
    [InlineData(0f, 8f, 0f, 1f)]
    [InlineData(0f, -8f, 0f, 1f)]
    [InlineData(12f, 8f, 20f, 2f)]
    [InlineData(4f, 8f, 11f, 2f)]
    [InlineData(0f, 8f, 0f, 2f)]
    public void ShadowSpreadKeepsTheShapeOfCorners(float radius, float outward, float expected, float scale)
    {
        var cx = new TestAppContext(0);
        var bounds = new Bounds<Pixels>(new Point<Pixels>(Px(30), Px(40)), new Size<Pixels>(Px(80), Px(80)));
        var radii = new Corners<Pixels>(Px(radius), Px(radius), Px(radius), Px(radius));
        var shadow = new BoxShadow(Red(), default, Px(0), Px(0));
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() => Div().Size(Px(200)).Child(Canvas((_, w, _) =>
        {
            w.PaintDropShadows(bounds, radii, [shadow with { SpreadRadius = Px(outward) }]);
            w.PaintInsetShadows(bounds, radii, [shadow with { SpreadRadius = Px(-outward), Inset = true }]);
        })))));
        window.PlatformWindow.ScaleFactor = scale;
        window.Refresh();
        Shadow[] shadows = window.Scene.Shadows.AsSpan().ToArray();
        Assert.Equal(2, shadows.Length);
        var corners = new ScaledPixels(expected * scale);
        Assert.All(shadows, s => Assert.Equal(new Corners<ScaledPixels>(corners, corners, corners, corners), s.ShapeCornerRadii));
    }

    // A 20 px circle at (25, 25) with a 10 px spread and no blur: CSS draws a 40 px circle.
    private static Framebuffer Render(float scale = 1) =>
        new SnapshotRenderer().Render((_, _) => Div().P(Px(25)).Child(
                Div().Size(Px(20)).RoundedFull().Bg(Rgb(0xffffff))
                    .Shadow(new BoxShadow(Rgb(0x000000), default, Px(0), Px(10)))),
            new Size<Pixels>(70, 70), new SnapshotOptions(scale));

    private static int RedOf(uint pixel) => (int)((pixel >> 16) & 0xff);

    [Theory]
    [InlineData(1f)]
    [InlineData(1.5f)]
    public void SpreadGrowsTheRadiiOfARing(float scale)
    {
        Framebuffer image = Render(scale);
        int at(float v) => (int)(v * scale);
        // Outside the 20 px radius circle around (35, 35): white.
        Assert.True(RedOf(image.GetPixel(at(19), at(19))) > 240, $"{RedOf(image.GetPixel(at(19), at(19)))}");
        // Inside it, beyond the box: shadowed on every side, also on the diagonal.
        Assert.True(RedOf(image.GetPixel(at(22), at(22))) < 50, $"{RedOf(image.GetPixel(at(22), at(22)))}");
        Assert.True(RedOf(image.GetPixel(at(35), at(17))) < 50);
    }

    [Theory]
    // radius >= spread: r + s.
    [InlineData(20f, 10f, 30f)]
    // radius < spread: r + s * (1 + (r / s - 1)^3).
    [InlineData(5f, 10f, 13.75f)]
    // Square corners stay square.
    [InlineData(0f, 10f, 0f)]
    // A negative spread shrinks the radius, never below zero.
    [InlineData(4f, -6f, 0f)]
    [InlineData(10f, -6f, 4f)]
    public void SpreadRadiusFollowsTheCssFormula(float radius, float spread, float expected) =>
        Assert.Equal(expected, BoxShadow.SpreadCornerRadius(Px(radius), Px(spread)).Value, 3);
}
