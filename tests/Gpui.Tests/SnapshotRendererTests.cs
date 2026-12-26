using Gpui.Renderer.Software;

namespace Gpui.Tests;

/// <summary>Port-only: the public off-screen rendering helper.</summary>
public sealed class SnapshotRendererTests
{
    [Fact]
    public void RendersAViewAtItsSizeAndScale()
    {
        var snapshots = new SnapshotRenderer();
        Framebuffer image = snapshots.Render((_, _) => Div().Size(Px(20)).Bg(Rgb(0xff0000)), new Size<Pixels>(40, 30));
        Assert.Equal((40, 30), (image.Width, image.Height));
        Assert.Equal(0xFFFF0000u, image.GetPixel(10, 10));
        Assert.Equal(0xFFFFFFFFu, image.GetPixel(30, 10));

        Framebuffer scaled = snapshots.Render((_, _) => Div().Size(Px(20)).Bg(Rgb(0xff0000)), new Size<Pixels>(40, 30), new SnapshotOptions(ScaleFactor: 1.5f));
        Assert.Equal((60, 45), (scaled.Width, scaled.Height));
        Assert.Equal(0xFFFF0000u, scaled.GetPixel(29, 29));
        Assert.Equal(0xFFFFFFFFu, scaled.GetPixel(31, 31));
    }

    [Fact]
    public void GlobalsInstalledWithUpdateReachTheViews()
    {
        var snapshots = new SnapshotRenderer { ClearColor = 0xFF000000 };
        snapshots.Update(app => app.SetGlobal(new Accent(Rgb(0x00ff00))));
        Framebuffer image = snapshots.Render((_, app) => Div().Size(Px(10)).Bg(app.Global<Accent>().Color), new Size<Pixels>(20, 20));
        Assert.Equal(0xFF00FF00u, image.GetPixel(5, 5));
        Assert.Equal(0xFF000000u, image.GetPixel(15, 15));
    }

    private sealed record Accent(Hsla Color) : IGlobal;
}
