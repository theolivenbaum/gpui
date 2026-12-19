// Bus calls are bounded by their own timeouts; the test token adds nothing.
#pragma warning disable xUnit1051
using System.Diagnostics;
using System.Runtime.Versioning;
using Gpui.Platform.Linux.Accessibility;
using Gpui.Platform.Linux.Wayland;

namespace Gpui.Platform.Linux.Tests;

/// <summary>
/// The AT-SPI bridge from a Wayland window (headless Weston), against the real at-spi2-core stack: the tree, an action, and
/// window coordinates, which Wayland doesn't tell clients (extents are reported from the window's origin, 0,0).
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class WaylandAccessibilityTests(AtSpiFixture fixture) : IClassFixture<AtSpiFixture>
{
    private sealed class ButtonView : IRender<ButtonView>
    {
        public int Clicks;

        public IIntoElement Render(Window window, Context<ButtonView> cx)
        {
            Entity<ButtonView> self = cx.Entity;
            return Div().WithId("root").SizeFull().P4().Bg(Rgb(0xffffff))
                .Child(Div().WithId("go").Role(Role.Button).AriaLabel($"Go {Clicks}").W(Px(60)).H(Px(24))
                    .OnClick((_, _, app) => self.Update(app, (v, c) =>
                    {
                        v.Clicks++;
                        c.Notify();
                    })));
        }
    }

    [Fact]
    public async Task AWaylandWindowsTreeIsReadAndDriven()
    {
        Assert.SkipWhen(Environment.GetEnvironmentVariable("PATH")?.Split(':').All(d => !File.Exists(Path.Combine(d, "weston"))) ?? true, "weston is not installed");
        (string session, string accessibilityBus) = fixture.Bus.Require();
        await fixture.Bus.SetEnabledAsync(true);
        string runtime = Directory.CreateTempSubdirectory("gpui-wl-a11y-").FullName;
        File.SetUnixFileMode(runtime, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var psi = new ProcessStartInfo("weston", ["--backend=headless-backend.so", "--renderer=pixman", "--socket=wl-a11y", "--idle-time=0",
            "--shell=kiosk-shell.so", "--no-config", $"--log={Path.Combine(runtime, "weston.log")}"])
        { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.Environment["XDG_RUNTIME_DIR"] = runtime;
        psi.Environment.Remove("WAYLAND_DISPLAY");
        psi.Environment.Remove("DISPLAY");
        using Process weston = Process.Start(psi)!;
        weston.OutputDataReceived += (_, _) => { };
        weston.ErrorDataReceived += (_, _) => { };
        weston.BeginOutputReadLine();
        weston.BeginErrorReadLine();
        string socket = Path.Combine(runtime, "wl-a11y");
        try
        {
            X11TestApp.Poll(() => File.Exists(socket), "Weston's socket appeared");
            var view = new ButtonView();
            var started = new TaskCompletionSource<(WaylandPlatform Platform, App App)>(TaskCreationOptions.RunContinuationsAsynchronously);
            WaylandPlatform? platform = null;
            Task loop = Task.Factory.StartNew(() =>
            {
                // Connecting can race Weston's startup right after the socket appears: retry briefly.
                for (int attempt = 0; platform is null; attempt++)
                {
                    try
                    {
                        platform = new WaylandPlatform(new Gpui.Text.OpenTypeTextSystem(), socket);
                    }
                    catch (InvalidOperationException) when (attempt < 50)
                    {
                        Thread.Sleep(100);
                    }
                }
                platform.Accessibility = new AtSpiBridge(session);
                Application.Create(platform).WithQuitMode(QuitMode.Explicit).Run(cx =>
                {
                    _ = cx.OpenWindow(new WindowOptions { Titlebar = new TitlebarOptions("GPUI Wayland A11y") }, (_, app) => app.New(() => view));
                    started.TrySetResult((platform, cx));
                });
            }, TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            (WaylandPlatform wayland, App app) = await started.Task.WaitAsync(X11TestApp.DefaultTimeout);
            try
            {
                AtSpiBridge bridge = wayland.Accessibility;
                await bridge.Activated.WaitAsync(X11TestApp.DefaultTimeout);
                await using AtSpiClient client = await AtSpiClient.ConnectAsync(accessibilityBus);
                AtSpiRef application = await client.WaitForApplicationAsync(bridge.BusName);
                AtSpiRef frame = Assert.Single(await client.ChildrenAsync(application));
                Assert.Equal("GPUI Wayland A11y", await client.NameAsync(frame));
                AtSpiRef button = await WaitForNameAsync(client, frame, "Go 0");
                // Wayland hides where windows are: screen coordinates are window coordinates.
                Assert.Equal(await client.ExtentsAsync(button, 1), await client.ExtentsAsync(button, 0));
                Assert.Equal((16, 16, 60, 24), await client.ExtentsAsync(button, 1));
                Assert.True(await client.DoActionAsync(button, "click"));
                await WaitForNameAsync(client, frame, "Go 1");
                Assert.Equal(1, view.Clicks);
            }
            finally
            {
                wayland.Dispatcher.DispatchOnMainThread(new Gpui.Scheduler.Runnable(_ => app.Quit(), null), Gpui.Scheduler.Priority.High);
                await loop.WaitAsync(X11TestApp.DefaultTimeout);
            }
        }
        finally
        {
            weston.Kill(entireProcessTree: true);
            weston.WaitForExit(5000);
            Directory.Delete(runtime, recursive: true);
        }
    }

    private static async Task<AtSpiRef> WaitForNameAsync(AtSpiClient client, AtSpiRef root, string name)
    {
        DateTime deadline = DateTime.UtcNow + X11TestApp.DefaultTimeout;
        while (await client.FindByNameAsync(root, name) is not { } found)
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"No accessible named '{name}' appeared.");
            }
            await Task.Delay(10);
        }
        return await client.FindByNameAsync(root, name) ?? throw new InvalidOperationException();
    }
}
