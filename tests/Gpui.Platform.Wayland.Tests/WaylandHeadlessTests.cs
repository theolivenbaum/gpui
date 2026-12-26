using System.Runtime.Versioning;
using static Gpui.Platform.Wayland.Tests.WaylandTestSupport;

namespace Gpui.Platform.Wayland.Tests;

/// <summary>Connection, windows, configure, frame pacing and presentation against Weston's headless backend.</summary>
[SupportedOSPlatform("linux")]
public sealed class WaylandHeadlessTests(HeadlessWeston weston) : IClassFixture<HeadlessWeston>
{
    [Fact]
    public void ConnectsAndBindsGlobals()
    {
        using WaylandPlatform platform = Connect(weston);
        Assert.NotEqual(0, platform.Compositor);
        Assert.NotEqual(0, platform.Shm);
        Assert.NotEqual(0, platform.WmBase);
        Assert.NotEqual(0, platform.Viewporter);
        Assert.NotEqual(0, platform.DataDeviceManager);
        // The headless backend has no input devices.
        Assert.Equal(0, platform.Seat);

        IPlatformDisplay display = Assert.Single(platform.Displays);
        Assert.Equal(1f, display.ScaleFactor);
        Assert.Equal(new Size<Pixels>(WestonFixture.OutputWidth, WestonFixture.OutputHeight), display.Bounds.Size);
        Assert.Same(display, platform.PrimaryDisplay);
    }

    [Fact]
    public void ConnectingToAMissingSocketThrows()
    {
        weston.SkipIfUnavailable();
        Assert.Throws<InvalidOperationException>(() => new WaylandPlatform(TestTextSystem, weston.SocketPath + "-missing"));
    }

    [Fact]
    public async Task AppWindowIsConfiguredAndPresentsRenderedPixels()
    {
        using WaylandPlatform platform = Connect(weston);
        var app = new App(platform);
        ProbeView? view = null;
        RunUntil(platform,
            () => platform.Windows.FirstOrDefault()?.CommittedFrames > 0,
            () => app.Updating(() => app.OpenWindow(
                new WindowOptions { Titlebar = new TitlebarOptions("probe"), WindowBounds = WindowBounds.Windowed(new(default, new Size<Pixels>(300, 200))) },
                (_, a) => a.New(() => view = new ProbeView()))));

        WaylandWindow window = Assert.Single(platform.Windows);
        Assert.True(window.Configured);
        // The kiosk shell configures toplevels to the output size, overriding the requested 300×200.
        var outputSize = new Size<Pixels>(WestonFixture.OutputWidth, WestonFixture.OutputHeight);
        Assert.Equal(outputSize, window.ContentSize);
        Assert.Equal(outputSize, Assert.Single(app.Windows).ViewportSize);
        Assert.NotNull(view);
        Assert.True(view.Renders > 0);

        // The pixels we handed the compositor.
        ShmBuffer buffer = window.LastCommittedBuffer!;
        Assert.Equal((WestonFixture.OutputWidth, WestonFixture.OutputHeight), (buffer.Width, buffer.Height));
        // Weston 13 has no xdg-decoration, so the window draws its own decorations and keeps alpha (as Rust).
        Assert.Equal(ShmFormat.Argb8888, buffer.Format);
        Assert.Equal(0xFF0000u, buffer.Pixels[(5 * buffer.Width) + 5] & 0xFFFFFF);
        Assert.Equal(0x0000FFu, buffer.Pixels[(20 * buffer.Width) + 20] & 0xFFFFFF);
        Assert.Equal(0xFF0000u, buffer.Pixels[(40 * buffer.Width) + 40] & 0xFFFFFF);

        // And what the compositor actually shows, through Weston's screenshooter.
        if (WestonFixture.FindOnPath("weston-screenshooter") is null || WestonFixture.FindOnPath("convert") is null)
        {
            return;
        }
        string shotDir = Directory.CreateTempSubdirectory("gpui-wl-shot-").FullName;
        try
        {
            var (exit, _) = await weston.RunToolAsync("sh", ["-c", "cd \"$0\" && exec weston-screenshooter", shotDir]);
            Assert.Equal(0, exit);
            string png = Assert.Single(Directory.GetFiles(shotDir, "*.png"));
            Assert.Equal(0xFF0000u, await PngPixelAsync(weston, png, 5, 5));
            Assert.Equal(0x0000FFu, await PngPixelAsync(weston, png, 20, 20));
            Assert.Equal(0xFF0000u, await PngPixelAsync(weston, png, 600, 400));
        }
        finally
        {
            Directory.Delete(shotDir, recursive: true);
        }
    }

    private sealed class GlyphsView : IRender<GlyphsView>
    {
        public IIntoElement Render(Window window, Context<GlyphsView> cx) =>
            Div().SizeFull().Bg(Rgb(0xffffff)).TextColor(Rgb(0x000000)).TextSize(Px(24)).Pt(Px(40)).Child("WWWW mmmm");
    }

    [Fact]
    public void TextIsDrawnWithSubpixelAntialiasing()
    {
        // As Rust's Wayland windows with dual-source blending: the software renderer supports subpixel text, the text
        // system's default is subpixel until the portal says otherwise, and the output's layout picks RGB or BGR.
        using WaylandPlatform platform = Connect(weston);
        var app = new App(platform);
        RunUntil(platform,
            () => platform.Windows.FirstOrDefault()?.CommittedFrames > 0,
            () => app.Updating(() => app.OpenWindow(new WindowOptions(), (_, a) => a.New(() => new GlyphsView()))));
        WaylandWindow window = Assert.Single(platform.Windows);
        Assert.True(window.IsSubpixelRenderingSupported);
        // Weston's headless output reports no BGR panel.
        Assert.False(window.SubpixelLayoutIsBgr);
        Scene scene = Assert.Single(app.Windows).RenderedScene;
        Assert.True(scene.SubpixelSprites.Count > 5, $"{scene.SubpixelSprites.Count} subpixel glyphs");
        Assert.Equal(0, scene.MonochromeSprites.Count);
        ShmBuffer buffer = window.LastCommittedBuffer!;
        int fringes = 0;
        for (int y = 40; y < 80; y++)
        {
            for (int x = 0; x < 200; x++)
            {
                uint pixel = buffer.Pixels[(y * buffer.Width) + x];
                fringes += ((pixel >> 16) & 0xFF) != (pixel & 0xFF) ? 1 : 0;
            }
        }
        Assert.True(fringes > 20, $"only {fringes} pixels with color fringes");
    }

    private sealed class SquareView : IRender<SquareView>
    {
        public uint Color = 0x0000ff;

        public IIntoElement Render(Window window, Context<SquareView> cx) =>
            Div().SizeFull().Bg(Rgb(0xff0000)).Child(Div().Absolute().Left(Px(10)).Top(Px(10)).Size(Px(20)).Bg(Rgb(Color)));
    }

    [Fact]
    public async Task OnlyTheChangedRegionIsDamaged()
    {
        using WaylandPlatform platform = Connect(weston);
        var app = new App(platform);
        SquareView? view = null;
        RunUntil(platform,
            () => platform.Windows.FirstOrDefault()?.CommittedFrames > 0,
            () => app.Updating(() => app.OpenWindow(new WindowOptions(), (_, a) => a.New(() => view = new SquareView()))));
        WaylandWindow window = Assert.Single(platform.Windows);
        // The first frame damages everything.
        Assert.Equal((0, 0, WestonFixture.OutputWidth, WestonFixture.OutputHeight), window.LastDamage);
        int frames = window.CommittedFrames;
        app.Updating(() =>
        {
            view!.Color = 0x00ff00;
            app.Windows.Single().Refresh();
        });
        RunUntil(platform, () => window.CommittedFrames > frames);
        Assert.Equal((10, 10, 20, 20), window.LastDamage);

        // An identical frame commits no new buffer.
        frames = window.CommittedFrames;
        int skipped = window.SkippedFrames;
        app.Updating(() => app.Windows.Single().Refresh());
        RunUntil(platform, () => window.SkippedFrames > skipped);
        Assert.Equal(frames, window.CommittedFrames);

        // The compositor repainted the damaged square from the new buffer and kept the rest.
        if (WestonFixture.FindOnPath("weston-screenshooter") is null || WestonFixture.FindOnPath("convert") is null)
        {
            return;
        }
        string shotDir = Directory.CreateTempSubdirectory("gpui-wl-shot-").FullName;
        try
        {
            var (exit, _) = await weston.RunToolAsync("sh", ["-c", "cd \"$0\" && exec weston-screenshooter", shotDir]);
            Assert.Equal(0, exit);
            string png = Assert.Single(Directory.GetFiles(shotDir, "*.png"));
            Assert.Equal(0x00FF00u, await PngPixelAsync(weston, png, 20, 20));
            Assert.Equal(0xFF0000u, await PngPixelAsync(weston, png, 5, 5));
        }
        finally
        {
            Directory.Delete(shotDir, recursive: true);
        }
    }

    [Fact]
    public void ChangedRegionIsTheBoundingBoxOfDifferences()
    {
        uint[] a = new uint[8 * 4];
        uint[] b = (uint[])a.Clone();
        Assert.Null(WaylandWindow.ChangedRegion(a, b, 8, 4));
        b[(1 * 8) + 2] = 1;
        b[(2 * 8) + 6] = 1;
        Assert.Equal((2, 1, 5, 2), WaylandWindow.ChangedRegion(a, b, 8, 4));
        b[(3 * 8) + 7] = 1;
        Assert.Equal((2, 1, 6, 3), WaylandWindow.ChangedRegion(a, b, 8, 4));
    }

    [Fact]
    public void FramesWaitForTheCompositorsFrameCallback()
    {
        using WaylandPlatform platform = Connect(weston);
        WaylandWindow window = OpenRawWindow(platform);
        int requests = 0;
        var scene = new Scene();
        scene.Finish();
        window.Callbacks.RequestFrame = _ =>
        {
            requests++;
            window.Draw(scene);
        };
        window.RequestFrame();
        bool checkedPacing = false;
        RunUntil(platform, () =>
        {
            if (window.CommittedFrames == 1 && !checkedPacing)
            {
                // Same loop pass as the commit: the compositor can't have answered yet.
                checkedPacing = true;
                Assert.True(window.FrameCallbackPending);
                window.RequestFrame();
                window.PresentIfRequested();
                Assert.Equal(1, requests);
                Assert.Equal(1, window.CommittedFrames);
            }
            // The second (identical) frame commits no new buffer but is still paced by a frame callback.
            return window.CommittedFrames + window.SkippedFrames >= 2;
        });
        Assert.Equal(2, requests);
        // The first buffer is busy (or was just released): double buffering keeps at most a few.
        Assert.InRange(window.BufferCount, 1, 2);
    }

    [Fact]
    public void BufferIsNotDrawnBeforeTheFirstConfigure()
    {
        using WaylandPlatform platform = Connect(weston);
        WaylandWindow window = OpenRawWindow(platform);
        var scene = new Scene();
        scene.Finish();
        // Attaching before the first configure is a protocol error; Draw must ignore it.
        window.Draw(scene);
        Assert.Equal(0, window.CommittedFrames);
        window.Callbacks.RequestFrame = _ => window.Draw(scene);
        window.RequestFrame();
        RunUntil(platform, () => window.CommittedFrames > 0);
        Assert.True(window.Configured);
    }

    [Fact]
    public void TransparentWindowsUseArgbBuffers()
    {
        using WaylandPlatform platform = Connect(weston);
        WaylandWindow window = OpenRawWindow(platform, options: new WindowOptions { WindowBackground = WindowBackgroundAppearance.Transparent });
        var scene = new Scene();
        scene.Finish();
        window.Callbacks.RequestFrame = _ => window.Draw(scene);
        window.RequestFrame();
        RunUntil(platform, () => window.CommittedFrames > 0);
        ShmBuffer buffer = window.LastCommittedBuffer!;
        Assert.Equal(ShmFormat.Argb8888, buffer.Format);
        Assert.Equal(0u, buffer.Pixels[0]);
    }

    [Fact]
    public void ResizeFromGpuiChangesTheNextBuffer()
    {
        using WaylandPlatform platform = Connect(weston);
        WaylandWindow window = OpenRawWindow(platform);
        var scene = new Scene();
        scene.Finish();
        var resizes = new List<Size<Pixels>>();
        window.Callbacks.Resize = (size, _) => resizes.Add(size);
        window.Callbacks.RequestFrame = _ => window.Draw(scene);
        window.RequestFrame();
        RunUntil(platform, () => window.CommittedFrames > 0);
        // Kiosk shell: the first configure is the output size.
        Assert.Equal(new Size<Pixels>(WestonFixture.OutputWidth, WestonFixture.OutputHeight), resizes[^1]);
    }

    [Fact]
    public void CloseRequestRunsShouldCloseThenClose()
    {
        using WaylandPlatform platform = Connect(weston);
        WaylandWindow window = OpenRawWindow(platform);
        var calls = new List<string>();
        window.Callbacks.ShouldClose = () =>
        {
            calls.Add("should");
            return true;
        };
        window.Callbacks.Close = () => calls.Add("close");
        window.OnToplevelClose();
        // Listeners only queue work; GPUI hears about it after dispatch.
        Assert.Empty(calls);
        platform.ProcessPendingEvents();
        Assert.Equal(["should", "close"], calls);
    }

    [Fact]
    public void ShouldCloseKeepsTheWindowOpenUntilTheAppClosesIt()
    {
        using WaylandPlatform platform = Connect(weston);
        var app = new App(platform) { QuitMode = QuitMode.Explicit };
        int asked = 0;
        RunUntil(platform,
            () => platform.Windows.FirstOrDefault()?.CommittedFrames > 0,
            () => app.Updating(() => app.OpenWindow(new WindowOptions(), (w, a) =>
            {
                w.OnWindowShouldClose((_, _) =>
                {
                    asked++;
                    return false;
                });
                return a.New(() => new ProbeView());
            })));
        WaylandWindow window = Assert.Single(platform.Windows);
        Window gpuiWindow = Assert.Single(app.Windows);

        // The compositor's close (xdg_toplevel.close) asks the app, which refuses.
        window.OnToplevelClose();
        platform.ProcessPendingEvents();
        Assert.Equal(1, asked);
        Assert.Single(platform.Windows);
        Assert.Single(app.Windows);
        Assert.False(window.IsDisposed);
        platform.PumpOnce(0);
        Assert.Single(platform.Windows);

        // The app closes it later itself (after an async confirmation), without being asked again.
        app.Updating(gpuiWindow.Close);
        RunUntil(platform, () => platform.Windows.Count == 0 && app.Windows.Count == 0);
        Assert.Equal(1, asked);
        // The connection stays healthy after the destroy.
        platform.PumpOnce(0);
    }

    [Fact]
    public void WindowDisposeDestroysItsObjects()
    {
        using WaylandPlatform platform = Connect(weston);
        WaylandWindow window = OpenRawWindow(platform);
        var scene = new Scene();
        scene.Finish();
        window.Callbacks.RequestFrame = _ => window.Draw(scene);
        window.RequestFrame();
        RunUntil(platform, () => window.CommittedFrames > 0);
        window.Dispose();
        Assert.Empty(platform.Windows);
        // The connection stays healthy: a roundtrip after the destroys raises no protocol error.
        platform.PumpOnce(0);
        WaylandWindow second = OpenRawWindow(platform);
        second.Callbacks.RequestFrame = _ => second.Draw(scene);
        second.RequestFrame();
        RunUntil(platform, () => second.CommittedFrames > 0);
    }
}
