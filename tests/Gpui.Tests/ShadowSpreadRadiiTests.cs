using Gpui.Renderer.Software;

namespace Gpui.Tests;

/// <summary>
/// Port-only: <see cref="BoxShadowCorners.Spread"/> grows an outer shadow's corner radii by its spread, as CSS
/// (Backgrounds 3 §7.1.1), so a ring around a circle stays circular. Rust GPUI keeps the box's radii.
/// </summary>
public sealed class ShadowSpreadRadiiTests
{
    // A 20 px circle at (25, 25) with a 10 px spread and no blur: CSS draws a 40 px circle.
    private static Framebuffer Render(BoxShadowCorners corners, float scale = 1) =>
        new SnapshotRenderer().Render((_, _) => Div().P(Px(25)).Child(
                Div().Size(Px(20)).RoundedFull().Bg(Rgb(0xffffff))
                    .Shadow(new BoxShadow(Rgb(0x000000), default, Px(0), Px(10), Corners: corners))),
            new Size<Pixels>(70, 70), new SnapshotOptions(scale));

    private static int Red(uint pixel) => (int)((pixel >> 16) & 0xff);

    [Fact]
    public void DefaultSpreadKeepsTheBoxRadii()
    {
        Framebuffer image = Render(BoxShadowCorners.BoxRadii);
        // The 40 px shape keeps the 10 px radius: its corner at (19, 19) (inside the circle's bounding box,
        // outside a 20 px radius circle) is shadowed.
        Assert.True(Red(image.GetPixel(19, 19)) < 50, $"{Red(image.GetPixel(19, 19))}");
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(1.5f)]
    public void CssSpreadGrowsTheRadii(float scale)
    {
        Framebuffer image = Render(BoxShadowCorners.Spread, scale);
        int at(float v) => (int)(v * scale);
        // Outside the 20 px radius circle around (35, 35): white.
        Assert.True(Red(image.GetPixel(at(19), at(19))) > 240, $"{Red(image.GetPixel(at(19), at(19)))}");
        // Inside it, beyond the box: shadowed on every side, also on the diagonal.
        Assert.True(Red(image.GetPixel(at(22), at(22))) < 50, $"{Red(image.GetPixel(at(22), at(22)))}");
        Assert.True(Red(image.GetPixel(at(35), at(17))) < 50);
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
