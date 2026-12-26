using System.Diagnostics;
using System.Runtime.Versioning;
using Gpui.Platform.Linux.X11;

namespace Gpui.Platform.Linux.Tests;

/// <summary>An Xvfb server running Openbox, a real reparenting EWMH window manager (skipped when it isn't installed).</summary>
[SupportedOSPlatform("linux")]
public sealed class OpenboxFixture : IDisposable
{
    private readonly Lazy<(XvfbServer Server, Process? Openbox, string? Unavailable)> _state = new(Start);

    private static (XvfbServer, Process?, string?) Start()
    {
        XvfbServer server = XvfbServer.Start();
        if (server.Display is null)
        {
            return (server, null, server.UnavailableReason);
        }
        if (XvfbServer.FindOnPath("openbox") is null)
        {
            return (server, null, "openbox is not installed (apt install openbox).");
        }
        ProcessStartInfo info = server.Tool("openbox", "--sm-disable");
        info.RedirectStandardInput = false;
        Process openbox = Process.Start(info)!;
        openbox.OutputDataReceived += (_, _) => { };
        openbox.ErrorDataReceived += (_, _) => { };
        openbox.BeginOutputReadLine();
        openbox.BeginErrorReadLine();
        using var x = new XClient(server.Display);
        X11TestApp.Poll(() => x.AtomProperty(x.Root, "_NET_SUPPORTING_WM_CHECK").Length > 0, "openbox manages the screen", TimeSpan.FromSeconds(20));
        // Openbox sets _NET_SUPPORTING_WM_CHECK before it has finished starting up, and a window mapped in
        // that gap is never managed (the first test's window then never presented a frame). Map probe
        // windows until Openbox frames one: from then on it is in its event loop.
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (true)
        {
            nuint probe = x.CreateWindow(0, 0, 50, 50, 0x000000);
            bool managed = false;
            try
            {
                X11TestApp.Poll(() => x.CardinalProperty(probe, "_NET_FRAME_EXTENTS").Length > 0, "openbox frames a probe window", TimeSpan.FromMilliseconds(500));
                managed = true;
            }
            catch (TimeoutException) when (DateTime.UtcNow < deadline)
            {
            }
            x.Destroy(probe);
            x.Sync();
            if (managed)
            {
                break;
            }
        }
        return (server, openbox, null);
    }

    public XvfbServer Server
    {
        get
        {
            Assert.SkipWhen(_state.Value.Unavailable is not null, _state.Value.Unavailable ?? "");
            return _state.Value.Server;
        }
    }

    /// <summary>For failure messages: whether the Openbox process is still running.</summary>
    public string OpenboxState => _state.Value.Openbox is { } openbox ? (openbox.HasExited ? $"exited with {openbox.ExitCode}" : "running") : "not started";

    public void Dispose()
    {
        if (!_state.IsValueCreated)
        {
            return;
        }
        if (_state.Value.Openbox is { HasExited: false } openbox)
        {
            openbox.Kill();
            openbox.WaitForExit(5000);
        }
        _state.Value.Openbox?.Dispose();
        _state.Value.Server.Dispose();
    }
}

/// <summary>Interactive move/resize, resize sync and urgency against Openbox.</summary>
[SupportedOSPlatform("linux")]
public sealed class OpenboxTests(OpenboxFixture fixture) : IClassFixture<OpenboxFixture>
{
    private static WindowOptions At(float x, float y, float width, float height) => new()
    {
        WindowBounds = WindowBounds.Windowed(new Bounds<Pixels>(new Point<Pixels>(x, y), new Size<Pixels>(width, height))),
    };

    /// <summary>
    /// Moves the pointer toward (<paramref name="x"/>, <paramref name="y"/>) until the WM has taken
    /// the drag (<paramref name="started"/>), wiggling by a pixel so each step is a new motion event,
    /// then lands exactly on the target.
    /// </summary>
    private static void Drag(XClient client, int x, int y, Func<bool> started)
    {
        int step = 0;
        X11TestApp.Poll(() =>
        {
            client.MoveTo(x - (++step % 2), y);
            return started();
        }, "the window manager took the drag");
        client.MoveTo(x, y);
    }

    [Fact]
    public void StartWindowMoveLetsTheWmDragTheWindow()
    {
        XvfbServer server = fixture.Server;
        using X11TestApp app = X11TestApp.Start(server);
        var window = app.OpenWindow(() => new FillView(0x335577), At(100, 100, 300, 200));
        app.WaitUntil(a => window.X11(a).IsActive, "openbox focused the window");
        using var x = new XClient(server.Display!);
        (int X, int Y) start = x.RootPosition(window.XWindow);
        x.MoveTo(start.X + 50, start.Y + 50);
        x.Button(1, press: true);
        // Apps start moves from their mouse-down handler; Openbox replays the press to us only after its
        // own click-to-focus grab, so wait until the app has it.
        app.WaitUntil(a => window.X11(a).PressedButton == MouseButton.Left, "the press reached the window");
        app.Invoke(a => window.Window(a).StartWindowMove());
        Drag(x, start.X + 170, start.Y + 120, () => x.RootPosition(window.XWindow) != start);
        X11TestApp.Poll(() => x.RootPosition(window.XWindow) == (start.X + 120, start.Y + 70), "the window followed the pointer");
        x.Button(1, press: false);
        X11TestApp.Poll(() => x.RootPosition(window.XWindow) == (start.X + 120, start.Y + 70), "the window followed the pointer");
        app.WaitUntil(a => window.X11(a).Bounds.Origin == new Point<Pixels>(start.X + 120, start.Y + 70), "the app saw the move");
    }

    [Fact]
    public void InteractiveResizeIsSynchronizedWithTheCounter()
    {
        XvfbServer server = fixture.Server;
        using X11TestApp app = X11TestApp.Start(server);
        Assert.SkipUnless(app.Invoke(_ => app.Platform.HasSync), "The X server lacks the SYNC extension.");
        var window = app.OpenWindow(() => new FillView(0x335577), At(100, 100, 300, 200));
        app.WaitUntil(a => window.X11(a).IsActive, "openbox focused the window");
        using var x = new XClient(server.Display!);
        nuint counter = x.CardinalProperty(window.XWindow, "_NET_WM_SYNC_REQUEST_COUNTER").Single();
        (int X, int Y) start = x.RootPosition(window.XWindow);
        x.MoveTo(start.X + 295, start.Y + 195);
        x.Button(1, press: true);
        app.WaitUntil(a => window.X11(a).PressedButton == MouseButton.Left, "the press reached the window");
        app.Invoke(a => window.Window(a).StartWindowResize(ResizeEdge.BottomRight));
        Drag(x, start.X + 395, start.Y + 245, () => x.Attributes(window.XWindow).Width != 300);
        // Openbox holds back each resize until the counter catches up with its sync request.
        app.WaitUntil(a => window.X11(a).Bounds.Size == new Size<Pixels>(400, 250), "the window was resized to follow the pointer");
        x.Button(1, press: false);
        Assert.True(x.SyncCounter(counter) > 0, "Openbox sent _NET_WM_SYNC_REQUEST and the app answered");
    }

    [Fact]
    public void SetBoundsPlacesTheClientAreaNotTheFrame()
    {
        XvfbServer server = fixture.Server;
        using X11TestApp app = X11TestApp.Start(server);
        var window = app.OpenWindow(() => new FillView(0x335577), At(100, 100, 300, 200));
        using var x = new XClient(server.Display!);
        X11TestApp.Poll(() => x.CardinalProperty(window.XWindow, "_NET_FRAME_EXTENTS").Any(v => v != 0), "openbox decorates the window", TimeSpan.FromSeconds(30));
        app.Invoke(a => window.Window(a).SetBounds(new Bounds<Pixels>(new Point<Pixels>(200, 150), new Size<Pixels>(320, 240))));
        // _NET_MOVERESIZE_WINDOW with static gravity: (200, 150) is where the client area goes.
        X11TestApp.Poll(() => x.RootPosition(window.XWindow) == (200, 150) && x.Attributes(window.XWindow).Width == 320, "openbox moved the client area");
        app.WaitUntil(a => window.X11(a).Bounds == new Bounds<Pixels>(new Point<Pixels>(200, 150), new Size<Pixels>(320, 240)), "the app saw its new bounds");
    }

    [Fact]
    public void UrgencyMakesOpenboxDemandAttention()
    {
        XvfbServer server = fixture.Server;
        using X11TestApp app = X11TestApp.Start(server);
        var first = app.OpenWindow(() => new FillView(0x335577), At(10, 10, 200, 150));
        var second = app.OpenWindow(() => new FillView(0x775533), At(300, 10, 200, 150));
        app.Invoke(a => second.Window(a).Activate());
        app.WaitUntil(a => second.X11(a).IsActive, "the second window is active");
        using var x = new XClient(server.Display!);
        app.Invoke(a => first.Window(a).RequestAttention());
        nuint demands = x.Atom("_NET_WM_STATE_DEMANDS_ATTENTION");
        X11TestApp.Poll(() => x.AtomProperty(first.XWindow, "_NET_WM_STATE").Contains(demands), "openbox marks the window as demanding attention");
        app.Invoke(a => first.Window(a).Activate());
        X11TestApp.Poll(() => !x.AtomProperty(first.XWindow, "_NET_WM_STATE").Contains(demands), "focusing the window ends it");
    }

    [Fact]
    public void ClientDecorationsFallBackToServerOnOpenbox()
    {
        // Openbox doesn't support _GTK_FRAME_EXTENTS, so it draws the frame.
        XvfbServer server = fixture.Server;
        using X11TestApp app = X11TestApp.Start(server);
        var window = app.OpenWindow(() => new FillView(0x335577), At(10, 10, 200, 150) with { WindowDecorations = WindowDecorations.Client });
        Assert.Equal(Decorations.Server, app.Invoke(a => window.Window(a).WindowDecorations));
        using var x = new XClient(server.Display!);
        try
        {
            X11TestApp.Poll(() => x.CardinalProperty(window.XWindow, "_NET_FRAME_EXTENTS").Any(v => v != 0), "openbox decorates the window", TimeSpan.FromSeconds(30));
        }
        catch (TimeoutException e)
        {
            // This has timed out a few times in full-suite runs and never alone; say what state Openbox left.
            string extents = string.Join(",", x.CardinalProperty(window.XWindow, "_NET_FRAME_EXTENTS"));
            string motif = string.Join(",", x.CardinalProperty(window.XWindow, "_MOTIF_WM_HINTS"));
            bool managed = x.AtomProperty(x.Root, "_NET_CLIENT_LIST").Contains(window.XWindow);
            string state = string.Join(",", x.AtomProperty(window.XWindow, "_NET_WM_STATE").Select(a => x.AtomName(a)));
            throw new TimeoutException(
                $"{e.Message} Openbox {fixture.OpenboxState}; managed: {managed}; viewable: {x.Attributes(window.XWindow).Viewable}; " +
                $"_NET_FRAME_EXTENTS [{extents}]; _MOTIF_WM_HINTS [{motif}]; _NET_WM_STATE [{state}]", e);
        }
    }

    [Fact]
    public void WindowStackListsTheAppsWindowsFrontToBack()
    {
        // Rust's X11 window_stack: _NET_CLIENT_LIST_STACKING, reversed.
        XvfbServer server = fixture.Server;
        using X11TestApp app = X11TestApp.Start(server);
        var first = app.OpenWindow(() => new FillView(0x335577), At(10, 10, 200, 150));
        var second = app.OpenWindow(() => new FillView(0x775533), At(300, 10, 200, 150));
        app.Invoke(a => second.Window(a).Activate());
        app.WaitUntil(a => a.WindowStack is [var top, _] && top == second.Id, "the second window is on top");
        app.Invoke(a => first.Window(a).Activate());
        app.WaitUntil(a => a.WindowStack is [var top, var below] && top == first.Id && below == second.Id, "raising the first window reorders the stack");
    }
}
