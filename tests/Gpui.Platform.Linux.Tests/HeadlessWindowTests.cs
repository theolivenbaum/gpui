using Gpui.Platform;

namespace Gpui.Platform.Linux.Tests;

/// <summary>Window lifecycle on the headless platform, with the real main-thread dispatcher.</summary>
public sealed class HeadlessWindowTests
{
    [Fact]
    public async Task ShouldCloseKeepsTheWindowOpenUntilTheAppClosesIt()
    {
        HeadlessPlatform? platform = null;
        int asked = 0;
        bool closedAtFirst = true, openAfterRefusal = false;
        HeadlessWindow? headless = null;
        // The headless platform's main thread is the one that runs it.
        Task app = Task.Factory.StartNew(() =>
        {
            platform = new HeadlessPlatform(new Gpui.Text.OpenTypeTextSystem());
            Application.Create(platform).Run(cx =>
            {
                _ = cx.OpenWindow(new WindowOptions(), (_, a) => a.New(() => new FillView(0x112233)));
                Window window = cx.Windows.Single();
                headless = platform.Windows.Single();
                window.OnWindowShouldClose((_, _) =>
                {
                    asked++;
                    return false;
                });
                _ = cx.Spawn(async acx =>
                {
                    closedAtFirst = headless.SimulateCloseRequest();
                    await acx.BackgroundExecutor.Timer(TimeSpan.FromMilliseconds(20));
                    openAfterRefusal = acx.Update(a => a.Windows.Count == 1) && platform.Windows.Count == 1 && !headless.IsClosed;
                    // The app closes it itself, e.g. after an async confirmation; closing the last window quits.
                    acx.Update(_ => window.Close());
                });
            });
        }, TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        await app.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

        Assert.False(closedAtFirst);
        Assert.True(openAfterRefusal);
        Assert.Equal(1, asked);
        Assert.True(headless!.IsClosed);
        Assert.Empty(platform!.Windows);
    }

    /// <summary>
    /// Upstream 9003a59 (headless_windows_draw_and_resize): a real headless app redraws on notify, runs nested
    /// next-frame callbacks, applies resizes to the viewport, shapes text with the real text system and runs its quit
    /// handlers when it quits.
    /// </summary>
    [Fact]
    public async Task HeadlessWindowsDrawResizeShapeTextAndQuit()
    {
        int rendersAfterNotify = 0, nestedFrames = 0;
        Size<Pixels> viewport = default;
        bool textIsProportional = false, quitRan = false;
        Task app = Task.Factory.StartNew(() =>
        {
            var platform = new HeadlessPlatform(new Gpui.Text.OpenTypeTextSystem());
            Application.Create(platform).Run(cx =>
            {
                cx.OnQuit(_ => quitRan = true);
                WindowHandle<FillView> handle = cx.OpenWindow(new WindowOptions(), (_, a) => a.New(() => new FillView(0x112233))).Result;
                Window window = cx.Windows.Single();
                int before = handle.RootView(cx).Read(cx).Renders;
                handle.RootView(cx).Update(cx, (_, vcx) => vcx.Notify());
                window.OnNextFrame((w, a) =>
                {
                    rendersAfterNotify = handle.RootView(a).Read(a).Renders - before;
                    nestedFrames++;
                    w.OnNextFrame((w2, a2) =>
                    {
                        nestedFrames++;
                        w2.Resize(new Size<Pixels>(320, 240));
                        _ = a2.Spawn(async acx =>
                        {
                            await acx.BackgroundExecutor.Timer(TimeSpan.FromMilliseconds(50));
                            acx.Update(a3 =>
                            {
                                viewport = window.ViewportSize;
                                Font font = Font.Create("DejaVu Sans");
                                var ts = a3.TextSystem;
                                Pixels Width(string text) => ts.ShapeLine(text, Px(16), [new TextRun(text.Length, font, default, null, null, null)]).Width;
                                textIsProportional = Width("iiii") < Width("WWWW");
                                a3.Quit();
                            });
                        });
                    });
                    w.Refresh();
                });
            });
        }, TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        await app.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

        Assert.True(rendersAfterNotify >= 1);
        Assert.Equal(2, nestedFrames);
        Assert.Equal(new Size<Pixels>(320, 240), viewport);
        Assert.True(textIsProportional);
        Assert.True(quitRan);
    }

    /// <summary>
    /// Screenshots (<c>--screenshot</c> in the examples and samples) wait for a presented frame. OpenWindow presents the
    /// first frame before returning, so an idle window presents no other: waiting on <c>Presented</c> hung forever.
    /// </summary>
    [Fact]
    public async Task WhenPresentedRunsForTheFrameOpenWindowAlreadyPresented()
    {
        int framesAtOpen = -1, calls = 0;
        uint pixel = 0;
        Task app = Task.Factory.StartNew(() =>
        {
            var platform = new HeadlessPlatform(new Gpui.Text.OpenTypeTextSystem());
            Application.Create(platform).Run(cx =>
            {
                _ = cx.OpenWindow(new WindowOptions(), (_, a) => a.New(() => new FillView(0x112233)));
                HeadlessWindow headless = platform.Windows.Single();
                framesAtOpen = headless.FramesPresented;
                headless.WhenPresented(w =>
                {
                    calls++;
                    pixel = w.Framebuffer.GetPixel(2, 2);
                });
                cx.Quit();
            });
        }, TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        await app.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

        Assert.Equal(1, framesAtOpen);
        Assert.Equal(1, calls);
        Assert.Equal(0xFF112233u, pixel);
    }
}
