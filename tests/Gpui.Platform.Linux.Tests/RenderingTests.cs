using System.Runtime.Versioning;
using Gpui.Platform.Linux.X11;

namespace Gpui.Platform.Linux.Tests;

/// <summary>Frames reach the X server intact, read back from the window with XGetImage.</summary>
[SupportedOSPlatform("linux")]
public sealed class RenderingTests(XvfbFixture fixture) : IClassFixture<XvfbFixture>
{
    private XvfbServer Server => fixture.Server;

    public static TheoryData<bool> ShmModes => [false, true];

    [Theory]
    [MemberData(nameof(ShmModes))]
    public void PresentsPixelsWithEitherPresentPath(bool disableShm)
    {
        using X11TestApp app = X11TestApp.Start(Server, new X11PlatformOptions { ScaleFactor = 1, DisableShm = disableShm });
        var window = app.OpenWindow(() => new ProbeView());
        Assert.Equal(disableShm ? X11PresentMode.PutImage : X11PresentMode.SharedMemory, app.Invoke(a => window.X11(a).PresentMode));
        using var x = new XClient(Server.Display!);
        nuint xw = window.XWindow;
        Assert.Equal(ProbeView.Background, x.Rgb(xw, 5, 5));
        Assert.Equal(ProbeView.ButtonColor, x.Rgb(xw, 70, 45));
        Assert.Equal(ProbeView.SquareColor, x.Rgb(xw, 330, 230));
        Assert.Equal(ProbeView.Background, x.Rgb(xw, 399, 299));

        // Later frames replace earlier ones (shared memory is reused safely across frames).
        x.MoveTo(70, 45);
        X11TestApp.Poll(() => x.Rgb(xw, 70, 45) == ProbeView.HoverColor, "the hover frame was presented");
        x.MoveTo(250, 250);
        X11TestApp.Poll(() => x.Rgb(xw, 70, 45) == ProbeView.ButtonColor, "the next frame was presented");
    }

    [Theory]
    [MemberData(nameof(ShmModes))]
    public void ExposedContentIsRepaintedWithoutANewFrame(bool disableShm)
    {
        using X11TestApp app = X11TestApp.Start(Server, new X11PlatformOptions { ScaleFactor = 1, DisableShm = disableShm });
        using (var away = new XClient(Server.Display!))
        {
            // Keep the pointer clear of both windows so hover changes don't draw frames.
            away.MoveTo(1000, 750);
        }
        var window = app.OpenWindow(() => new ProbeView(), new WindowOptions
        {
            WindowBounds = WindowBounds.Windowed(new Bounds<Pixels>(new Point<Pixels>(0, 0), new Size<Pixels>(400, 300))),
        });
        using var x = new XClient(Server.Display!);
        nuint xw = window.XWindow;
        app.WaitUntil(a => !window.Window(a).IsDirty, "the window is idle");
        int frames = window.FrameCount;
        nuint cover = x.CreateWindow(0, 0, 400, 300, 0xABCDEF);
        X11TestApp.Poll(() => x.Rgb(x.Root, 70, 45) == 0xABCDEF, "the cover window is shown");
        x.Destroy(cover);
        X11TestApp.Poll(() => x.Rgb(x.Root, 70, 45) == ProbeView.ButtonColor && x.Rgb(xw, 330, 230) == ProbeView.SquareColor,
            "the uncovered window was repainted");
        Assert.Equal(frames, window.FrameCount);
    }

    [Fact]
    public void ScaleFactorTwoRendersAtDevicePixels()
    {
        using X11TestApp app = X11TestApp.Start(Server, new X11PlatformOptions { ScaleFactor = 2 });
        var window = app.OpenWindow(() => new ProbeView(), new WindowOptions
        {
            WindowBounds = WindowBounds.Windowed(new Bounds<Pixels>(new Point<Pixels>(0, 0), new Size<Pixels>(400, 300))),
        });
        using var x = new XClient(Server.Display!);
        nuint xw = window.XWindow;
        Assert.Equal((800, 600), (x.Attributes(xw).Width, x.Attributes(xw).Height));
        Assert.Equal(2f, app.Invoke(a => window.Window(a).ScaleFactor));
        // The button covers logical (20..120, 20..70), device (40..240, 40..140).
        Assert.Equal(ProbeView.ButtonColor, x.Rgb(xw, 45, 45));
        Assert.Equal(ProbeView.ButtonColor, x.Rgb(xw, 235, 135));
        Assert.Equal(ProbeView.Background, x.Rgb(xw, 245, 145));
        // Input is converted back to logical pixels.
        window.HoverButton(x, 200, 100);
        x.Click();
        app.WaitUntil(a => window.Handle.RootView(a).Read(a).Clicks.Count == 1, "the click hit the button");
        Assert.Equal(new Point<Pixels>(100, 50), window.Read(v => v.Clicks[0].Position));
    }

    [Fact]
    public void TransparentWindowsUseAnArgbVisual()
    {
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new TransparentView(), new WindowOptions
        {
            WindowBackground = WindowBackgroundAppearance.Transparent,
            WindowBounds = WindowBounds.Windowed(new Bounds<Pixels>(new Point<Pixels>(0, 0), new Size<Pixels>(200, 200))),
        });
        using var x = new XClient(Server.Display!);
        nuint xw = window.XWindow;
        if (!app.Invoke(a => window.X11(a).IsTransparent))
        {
            Assert.Skip("The X server has no 32-bit TrueColor visual.");
        }
        Assert.Equal(32, x.Attributes(xw).Depth);
        Assert.Equal(0x00000000u, x.Pixel(xw, 150, 150));
        Assert.Equal(0xFFFF0000u, x.Pixel(xw, 25, 25));
    }

    public sealed class TransparentView : IRender<TransparentView>
    {
        public IIntoElement Render(Window window, Context<TransparentView> cx) =>
            Div().SizeFull().Child(Div().Size(Px(50)).Bg(Rgb(0xFF0000)));
    }
}
