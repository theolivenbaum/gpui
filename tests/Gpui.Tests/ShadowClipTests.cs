using Gpui.Renderer.Software;

namespace Gpui.Tests;

/// <summary>Port-only: <see cref="BoxShadowClip.OutsideBorderBox"/> keeps outer shadows outside their box, as CSS.</summary>
public sealed class ShadowClipTests
{
    private static Framebuffer Render(BoxShadowClip clip, float blur, float scale = 1, float radius = 0) =>
        new SnapshotRenderer().Render((_, _) => Div().P(Px(10)).Child(
                Div().Size(Px(40)).Rounded(Px(radius)).Bg(Rgba(0x0000ff40))
                    .Shadow(new BoxShadow(Rgb(0x000000), new Point<Pixels>(6, 6), Px(blur), Px(0), Clip: clip))),
            new Size<Pixels>(70, 70), new SnapshotOptions(scale));

    private static int Red(uint pixel) => (int)((pixel >> 16) & 0xff);

    [Theory]
    [InlineData(0f)]
    [InlineData(4f)]
    public void DefaultShadowsShowThroughATranslucentBox(float blur)
    {
        Framebuffer image = Render(BoxShadowClip.None, blur);
        // Inside the box, where the shadow overlaps it: darker than the box over white.
        Assert.True(Red(image.GetPixel(40, 40)) < 120, $"{Red(image.GetPixel(40, 40))}");
    }

    [Theory]
    [InlineData(0f, 1f)]
    [InlineData(4f, 1f)]
    [InlineData(4f, 1.5f)]
    public void ClippedShadowsStayOutsideTheBox(float blur, float scale)
    {
        Framebuffer image = Render(BoxShadowClip.OutsideBorderBox, blur, scale);
        Framebuffer plain = new SnapshotRenderer().Render((_, _) => Div().P(Px(10)).Child(Div().Size(Px(40)).Bg(Rgba(0x0000ff40))),
            new Size<Pixels>(70, 70), new SnapshotOptions(scale));
        int at(float v) => (int)(v * scale);
        // Inside the box: exactly the box over white.
        Assert.Equal(plain.GetPixel(at(40), at(40)), image.GetPixel(at(40), at(40)));
        Assert.Equal(plain.GetPixel(at(15), at(15)), image.GetPixel(at(15), at(15)));
        // Outside it the shadow is unchanged.
        Framebuffer unclipped = Render(BoxShadowClip.None, blur, scale);
        Assert.Equal(unclipped.GetPixel(at(53), at(53)), image.GetPixel(at(53), at(53)));
        Assert.True(Red(image.GetPixel(at(53), at(53))) < 200);
    }

    [Fact]
    public void RoundedBoxesCutOutTheirRoundedShape()
    {
        Framebuffer image = Render(BoxShadowClip.OutsideBorderBox, 0, radius: 20);
        // The box's rounded corner at bottom right leaves the shadow visible just outside the arc, inside the bounds.
        Assert.True(Red(image.GetPixel(48, 48)) < 50, $"{Red(image.GetPixel(48, 48))}");
        Assert.True(Red(image.GetPixel(30, 30)) > 150);
    }
}
