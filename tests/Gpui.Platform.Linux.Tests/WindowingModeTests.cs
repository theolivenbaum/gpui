using System.Runtime.Versioning;
using Gpui.Platform.Linux.X11;

namespace Gpui.Platform.Linux.Tests;

/// <summary>
/// <see cref="LinuxPlatform"/> switching between headless and X11 at run time (Rust's <c>request_windowing</c>), with
/// a real app on its own main thread: the script runs as foreground work and the platform's loops run underneath.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class WindowingModeTests(XvfbFixture xvfb) : IClassFixture<XvfbFixture>
{
    private sealed class Blank : IRender<Blank>
    {
        public IIntoElement Render(Window window, Context<Blank> cx) => Elements.Div().SizeFull().Bg(ColorFunctions.Rgb(0x336699));
    }

    /// <summary>Runs <paramref name="script"/> in an app on <paramref name="platform"/>, then quits; rethrows what it threw.</summary>
    private static async Task RunApp(Func<LinuxPlatform> platform, Func<AsyncApp, LinuxPlatform, Task> script, WindowingRequest? initial = null)
    {
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task app = Task.Factory.StartNew(() =>
        {
            using LinuxPlatform linux = platform();
            linux.SetInitialWindowing(initial ?? new WindowingRequest.Headless());
            Application.Create(linux).Run(cx =>
            {
                cx.QuitMode = QuitMode.Explicit;
                _ = cx.Spawn(async acx =>
                {
                    try
                    {
                        await script(acx, linux);
                        finished.TrySetResult();
                    }
                    catch (Exception e)
                    {
                        finished.TrySetException(e);
                    }
                    acx.Update(a => a.Quit());
                });
            });
        }, TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        await Task.WhenAll(app, finished.Task).WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
    }

    private LinuxPlatform Platform(WindowingModes modes = WindowingModes.All) => new(new Gpui.Text.OpenTypeTextSystem(), modes);

    private static Window Open(App app)
    {
        WindowId id = default;
        _ = app.OpenWindow(new WindowOptions(), (window, cx) =>
        {
            id = window.Id;
            return cx.New(() => new Blank());
        });
        return app.GetWindow(id)!;
    }

    [Theory]
    [InlineData(null, WindowingModes.All)]
    [InlineData("bogus", WindowingModes.All)]
    [InlineData("wayland", WindowingModes.Wayland)]
    [InlineData("x11", WindowingModes.X11)]
    public void GpuiPlatformLimitsTheModes(string? forced, WindowingModes expected) => Assert.Equal(expected, Application.LinuxWindowingModes(forced));

    // Rust's `application()` on Linux is a LinuxPlatform with every mode: apps created the usual way can switch.
    [Fact]
    public async Task ApplicationCreateCanSwitchModes()
    {
        Assert.SkipWhen(Environment.GetEnvironmentVariable("GPUI_PLATFORM") is not null || Environment.GetEnvironmentVariable("GPUI_HEADLESS") is not null,
            "GPUI_PLATFORM/GPUI_HEADLESS is set");
        string display = xvfb.Server.RequireDisplay();
        await RunApp(() => Assert.IsType<LinuxPlatform>(Application.CreatePlatform()), async (cx, platform) =>
        {
            Assert.Equal(WindowingModes.All, platform.AllowedModes);
            Assert.IsType<HeadlessPlatform>(platform.Connection);
            await cx.Update(a => a.RequestWindowing(new WindowingRequest.Windowed(new GraphicalEnvironment { X11Display = display })));
            Assert.IsType<X11Platform>(platform.Connection);
            await cx.Update(a => a.RequestWindowing(new WindowingRequest.Headless()));
            Assert.IsType<HeadlessPlatform>(platform.Connection);
        });
        Assert.IsType<HeadlessPlatform>(Application.CreatePlatform(PlatformKind.Headless));
    }

    // The port keeps falling back to X11 when the Wayland compositor can't be reached (Rust panics).
    [Fact]
    public async Task AnUnreachableCompositorFallsBackToX11()
    {
        string display = xvfb.Server.RequireDisplay();
        var environment = new GraphicalEnvironment { WaylandDisplay = "/nonexistent/wayland-gpui-test", X11Display = display };
        await RunApp(() => Platform(), (cx, platform) =>
        {
            Assert.IsType<X11Platform>(platform.Connection);
            Assert.Equal("X11", cx.Update(a => a.CompositorName));
            return Task.CompletedTask;
        }, new WindowingRequest.Windowed(environment));
    }

    [Fact]
    public async Task SwitchesBetweenHeadlessAndX11()
    {
        string display = xvfb.Server.RequireDisplay();
        await RunApp(() => Platform(), async (cx, platform) =>
        {
            Assert.Equal("headless", cx.Update(a => a.CompositorName));
            Assert.Null(cx.Update(a => a.GraphicalEnvironment));
            Assert.IsType<HeadlessPlatform>(platform.Connection);

            await cx.Update(a => a.RequestWindowing(new WindowingRequest.Windowed(new GraphicalEnvironment { X11Display = display, ActivationToken = "spent" })));
            Assert.Equal("X11", cx.Update(a => a.CompositorName));
            Assert.Equal(new GraphicalEnvironment { X11Display = display }, cx.Update(a => a.GraphicalEnvironment));
            X11Platform x11 = Assert.IsType<X11Platform>(platform.Connection);
            Window window = cx.Update(Open);
            Assert.IsType<X11Window>(window.PlatformWindow);
            await cx.Timer(TimeSpan.FromMilliseconds(200));

            // Windows belong to the display server that opened them.
            await Assert.ThrowsAsync<InvalidOperationException>(() => cx.Update(a => a.RequestWindowing(new WindowingRequest.Headless())));
            cx.Update(_ => window.Close());
            await cx.Timer(TimeSpan.FromMilliseconds(50));
            await cx.Update(a => a.RequestWindowing(new WindowingRequest.Headless()));
            Assert.Equal("headless", cx.Update(a => a.CompositorName));
            Assert.Null(cx.Update(a => a.GraphicalEnvironment));
            Assert.True(x11.IsDisposed);

            // And back: a fresh X11 connection.
            await cx.Update(a => a.RequestWindowing(new WindowingRequest.Windowed(new GraphicalEnvironment { X11Display = display })));
            Assert.NotSame(x11, platform.Connection);
            Assert.Equal("X11", cx.Update(a => a.CompositorName));
        });
    }

    [Fact]
    public async Task RefusedSwitchesLeaveTheModeAsItWas()
    {
        string display = xvfb.Server.RequireDisplay();
        await RunApp(() => Platform(), async (cx, platform) =>
        {
            async Task<string> Refusal(WindowingRequest request)
            {
                InvalidOperationException e = await Assert.ThrowsAsync<InvalidOperationException>(() => cx.Update(a => a.RequestWindowing(request)));
                return e.Message;
            }
            Assert.Equal("already headless", await Refusal(new WindowingRequest.Headless()));
            Assert.Equal("the environment names no display server that All allows", await Refusal(new WindowingRequest.Windowed(new GraphicalEnvironment())));
            Assert.StartsWith("Could not open the X display ':987'", await Refusal(new WindowingRequest.Windowed(new GraphicalEnvironment { X11Display = ":987" })));
            // Still headless, and the loop still runs.
            Assert.Equal("headless", cx.Update(a => a.CompositorName));
            await cx.Timer(TimeSpan.FromMilliseconds(30));

            await cx.Update(a => a.RequestWindowing(new WindowingRequest.Windowed(new GraphicalEnvironment { X11Display = display })));
            Assert.Equal($"already windowed (X11); switch to headless mode first",
                await Refusal(new WindowingRequest.Windowed(new GraphicalEnvironment { X11Display = display })));
            Assert.IsType<X11Platform>(platform.Connection);
        });
    }

    [Fact]
    public async Task AllowedModesLimitTheSwitches()
    {
        string display = xvfb.Server.RequireDisplay();
        // Started windowed on X11, which can't go headless.
        await RunApp(() => Platform(WindowingModes.X11), async (cx, _) =>
        {
            Assert.Equal("X11", cx.Update(a => a.CompositorName));
            InvalidOperationException e = await Assert.ThrowsAsync<InvalidOperationException>(() => cx.Update(a => a.RequestWindowing(new WindowingRequest.Headless())));
            Assert.Equal("X11 does not allow headless mode", e.Message);
        }, new WindowingRequest.Windowed(new GraphicalEnvironment { X11Display = display }));

        // Wayland only: an X11 display isn't one it may use.
        await RunApp(() => Platform(WindowingModes.Wayland | WindowingModes.Headless), async (cx, _) =>
        {
            InvalidOperationException e = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                cx.Update(a => a.RequestWindowing(new WindowingRequest.Windowed(new GraphicalEnvironment { X11Display = display }))));
            Assert.Equal("the environment names no display server that Wayland, Headless allows", e.Message);
        });
    }

    [Fact]
    public void BackendSelectionPrefersWaylandThenX11()
    {
        var both = new GraphicalEnvironment { WaylandDisplay = "wayland-0", X11Display = ":0" };
        Assert.Equal(LinuxBackend.Wayland, LinuxPlatform.SelectBackend(WindowingModes.All, both));
        Assert.Equal(LinuxBackend.X11, LinuxPlatform.SelectBackend(WindowingModes.X11 | WindowingModes.Headless, both));
        Assert.Null(LinuxPlatform.SelectBackend(WindowingModes.Headless, both));
        Assert.Null(LinuxPlatform.SelectBackend(WindowingModes.All, new GraphicalEnvironment { WaylandDisplay = "", X11Display = "" }));
        Assert.Equal("/run/user/7/wayland-1", LinuxPlatform.WaylandSocket(new GraphicalEnvironment { WaylandDisplay = "wayland-1", XdgRuntimeDir = "/run/user/7" }));
        Assert.Equal("/abs/sock", LinuxPlatform.WaylandSocket(new GraphicalEnvironment { WaylandDisplay = "/abs/sock", XdgRuntimeDir = "/run/user/7" }));
    }
}
