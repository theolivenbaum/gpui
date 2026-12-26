using System.Runtime.Versioning;
using Gpui.Platform;

namespace Gpui.Platform.Wayland.Tests;

/// <summary><see cref="LinuxPlatform"/> switching from headless to a Weston compositor and back.</summary>
[SupportedOSPlatform("linux")]
public sealed class WaylandWindowingModeTests(HeadlessWeston weston) : IClassFixture<HeadlessWeston>
{
    private sealed class Blank : IRender<Blank>
    {
        public IIntoElement Render(Window window, Context<Blank> cx) => Elements.Div().SizeFull().Bg(ColorFunctions.Rgb(0x336699));
    }

    [Fact]
    public async Task SwitchesBetweenHeadlessAndWayland()
    {
        weston.SkipIfUnavailable();
        weston.PrepareForTest();
        string runtimeDir = Path.GetDirectoryName(weston.SocketPath)!, socket = Path.GetFileName(weston.SocketPath);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task app = Task.Factory.StartNew(() =>
        {
            using var linux = new LinuxPlatform(WaylandTestSupport.TestTextSystem);
            linux.SetInitialWindowing(new WindowingRequest.Headless());
            Application.Create(linux).WithQuitMode(QuitMode.Explicit).Run(cx => _ = cx.Spawn(async acx =>
            {
                try
                {
                    // A socket name relative to the environment's runtime directory, as `open` passes it.
                    var environment = new GraphicalEnvironment { WaylandDisplay = socket, XdgRuntimeDir = runtimeDir };
                    // The environment's activation token (from `open`) goes to the new connection's first window, as in Rust.
                    await acx.Update(a => a.RequestWindowing(new WindowingRequest.Windowed(environment with { ActivationToken = "open-token" })));
                    Assert.Equal("Wayland", acx.Update(a => a.CompositorName));
                    Assert.Equal(environment, acx.Update(a => a.GraphicalEnvironment));
                    WaylandPlatform wayland = Assert.IsType<WaylandPlatform>(linux.Connection);
                    Assert.Equal("open-token", wayland.StartupActivationToken);
                    WindowId id = default;
                    acx.Update(a =>
                    {
                        _ = a.OpenWindow(new WindowOptions(), (w, c) =>
                        {
                            id = w.Id;
                            return c.New(() => new Blank());
                        });
                    });
                    WaylandWindow window = Assert.IsType<WaylandWindow>(acx.Update(a => a.GetWindow(id)!.PlatformWindow));
                    while (window.CommittedFrames == 0)
                    {
                        await acx.Timer(TimeSpan.FromMilliseconds(20));
                    }
                    acx.Update(a => a.GetWindow(id)!.Close());
                    await acx.Timer(TimeSpan.FromMilliseconds(20));
                    await acx.Update(a => a.RequestWindowing(new WindowingRequest.Headless()));
                    Assert.Equal("headless", acx.Update(a => a.CompositorName));
                    Assert.IsType<HeadlessPlatform>(linux.Connection);
                    finished.TrySetResult();
                }
                catch (Exception e)
                {
                    finished.TrySetException(e);
                }
                acx.Update(a => a.Quit());
            }));
        }, TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        await Task.WhenAll(app, finished.Task).WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
    }
}
