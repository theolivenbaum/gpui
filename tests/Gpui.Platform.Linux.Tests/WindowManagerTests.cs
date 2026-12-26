using System.Runtime.Versioning;
using Gpui.Platform.Linux.X11;

namespace Gpui.Platform.Linux.Tests;

/// <summary>
/// The window-manager side of client-side decorations and friends, checked against the messages and
/// properties a WM sees (the in-test WM records every client message it receives).
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class WindowManagerTests(XvfbFixture fixture) : IClassFixture<XvfbFixture>
{
    private XvfbServer Server => fixture.Server;

    private static WindowOptions At(float x, float y, float width, float height) => new()
    {
        WindowBounds = WindowBounds.Windowed(new Bounds<Pixels>(new Point<Pixels>(x, y), new Size<Pixels>(width, height))),
    };

    private static (string Type, nuint Window, nint[] Data) LastMessage(MiniWindowManager wm, string type)
    {
        (string Type, nuint Window, nint[] Data) found = default;
        X11TestApp.Poll(() => (found = wm.Messages.LastOrDefault(m => m.Type == type)).Type is not null, $"the WM received {type}");
        return found;
    }

    [Fact]
    public void StartWindowMoveAndResizeHandThePointerToTheWm()
    {
        Server.RequireDisplay();
        using var wm = new MiniWindowManager(Server);
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new FillView(0x335577), At(50, 60, 300, 200));
        using var x = new XClient(Server.Display!);
        x.MoveTo(120, 90);
        app.Invoke(a => window.Window(a).StartWindowMove());
        var move = LastMessage(wm, "_NET_WM_MOVERESIZE");
        Assert.Equal(window.XWindow, move.Window);
        // x_root, y_root, direction (8 = move), button 1, source 1 (application).
        Assert.Equal([120, 90, 8, 1, 1], move.Data);

        x.MoveTo(349, 259);
        wm.Messages.Clear();
        app.Invoke(a => window.Window(a).StartWindowResize(ResizeEdge.BottomRight));
        Assert.Equal([349, 259, 4, 1, 1], LastMessage(wm, "_NET_WM_MOVERESIZE").Data);
        wm.Messages.Clear();
        app.Invoke(a => window.Window(a).StartWindowResize(ResizeEdge.Left));
        Assert.Equal(7, LastMessage(wm, "_NET_WM_MOVERESIZE").Data[2]);
    }

    [Fact]
    public void MoveResizeDirectionsFollowEwmh()
    {
        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7],
            new[] { ResizeEdge.TopLeft, ResizeEdge.Top, ResizeEdge.TopRight, ResizeEdge.Right, ResizeEdge.BottomRight, ResizeEdge.Bottom, ResizeEdge.BottomLeft, ResizeEdge.Left }
                .Select(e => (int)X11Window.MoveResizeDirection(e)));
    }

    [Fact]
    public void FixedSizeWindowsDontStartResizes()
    {
        Server.RequireDisplay();
        using var wm = new MiniWindowManager(Server);
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new FillView(0x335577), At(50, 60, 300, 200) with { IsResizable = false });
        app.Invoke(a => window.Window(a).StartWindowResize(ResizeEdge.Bottom));
        app.Invoke(a => window.Window(a).StartWindowMove());
        LastMessage(wm, "_NET_WM_MOVERESIZE");
        Assert.Single(wm.Messages, m => m.Type == "_NET_WM_MOVERESIZE");
    }

    [Fact]
    public void ShowWindowMenuSendsRootCoordinates()
    {
        Server.RequireDisplay();
        using var wm = new MiniWindowManager(Server, supportsFrameExtents: true);
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new FillView(0x335577), At(50, 60, 300, 200));
        app.Invoke(a => window.Window(a).ShowWindowMenu(new Point<Pixels>(10, 20)));
        var menu = LastMessage(wm, "_GTK_SHOW_WINDOW_MENU");
        Assert.Equal(window.XWindow, menu.Window);
        Assert.Equal([1, 60, 80, 0, 0], menu.Data);
    }

    [Fact]
    public void ClientDecorationsFallBackToServerWithoutFrameExtentsSupport()
    {
        Server.RequireDisplay();
        using var wm = new MiniWindowManager(Server);
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new FillView(0x335577), At(10, 10, 200, 150) with { WindowDecorations = WindowDecorations.Client });
        using var x = new XClient(Server.Display!);
        Assert.Equal(Decorations.Server, app.Invoke(a => window.Window(a).WindowDecorations));
        Assert.Equal([2, 0, 1, 0, 0], x.CardinalProperty(window.XWindow, "_MOTIF_WM_HINTS").Select(v => (int)v));
    }

    [Fact]
    public void ClientDecorationsTilingAndFrameExtents()
    {
        Server.RequireDisplay();
        using var wm = new MiniWindowManager(Server, supportsFrameExtents: true);
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new FillView(0x335577), At(10, 10, 200, 150));
        using var x = new XClient(Server.Display!);
        nuint xw = window.XWindow;
        // Server-side by default, as Rust's core requests for every Linux window.
        Assert.Equal([2, 0, 1, 0, 0], x.CardinalProperty(xw, "_MOTIF_WM_HINTS").Select(v => (int)v));
        int appearanceChanges = 0;
        app.Invoke(a =>
        {
            Action? previous = window.X11(a).Callbacks.AppearanceChanged;
            window.X11(a).Callbacks.AppearanceChanged = () =>
            {
                appearanceChanges++;
                previous?.Invoke();
            };
            window.Window(a).RequestDecorations(WindowDecorations.Client);
        });
        Assert.Equal([2, 0, 0, 0, 0], x.CardinalProperty(xw, "_MOTIF_WM_HINTS").Select(v => (int)v));
        Assert.Equal(1, appearanceChanges);
        Assert.Equal(Decorations.Client(default), app.Invoke(a => window.Window(a).WindowDecorations));

        app.Invoke(a => window.Window(a).SetClientInset(10));
        Assert.Equal([10, 10, 10, 10], x.CardinalProperty(xw, "_GTK_FRAME_EXTENTS").Select(v => (int)v));

        // Maximized: every edge is tiled, and the inset goes away on the next frame's SetClientInset.
        app.Invoke(a => window.Window(a).Zoom());
        app.WaitUntil(a => window.Window(a).IsMaximized, "the window is maximized");
        Assert.Equal(Decorations.Client(Tiling.Tiled), app.Invoke(a => window.Window(a).WindowDecorations));
        app.Invoke(a => window.Window(a).SetClientInset(10));
        Assert.Equal([0, 0, 0, 0], x.CardinalProperty(xw, "_GTK_FRAME_EXTENTS").Select(v => (int)v));
        app.Invoke(a => window.Window(a).Zoom());
        app.WaitUntil(a => !window.Window(a).IsMaximized, "the window is restored");

        // GTK edge constraints (Mutter's tiling) win over the maximized state: top and left tiled.
        wm.SetEdgeConstraints(xw, (1 << 0) | (1 << 6) | (1 << 3));
        app.WaitUntil(a => window.Window(a).WindowDecorations == Decorations.Client(new Tiling(Top: true, Left: true, Right: false, Bottom: false)),
            "the edge constraints apply");
        app.Invoke(a => window.Window(a).SetClientInset(5));
        // Left, right, top, bottom.
        Assert.Equal([0, 5, 0, 5], x.CardinalProperty(xw, "_GTK_FRAME_EXTENTS").Select(v => (int)v));

        app.Invoke(a => window.Window(a).ToggleFullscreen());
        app.WaitUntil(a => window.Window(a).WindowDecorations == Decorations.Client(Tiling.Tiled), "fullscreen tiles every edge");

        app.Invoke(a => window.Window(a).RequestDecorations(WindowDecorations.Server));
        Assert.Equal(Decorations.Server, app.Invoke(a => window.Window(a).WindowDecorations));
        Assert.Equal(2, appearanceChanges);
    }

    [Fact]
    public void SyncRequestCounterIsSetAfterTheConfigure()
    {
        Server.RequireDisplay();
        using var wm = new MiniWindowManager(Server);
        using X11TestApp app = X11TestApp.Start(Server);
        Assert.SkipUnless(app.Invoke(_ => app.Platform.HasSync), "The X server lacks the SYNC extension.");
        var window = app.OpenWindow(() => new FillView(0x335577), At(10, 10, 200, 150));
        using var x = new XClient(Server.Display!);
        nuint xw = window.XWindow;
        Assert.Contains(x.Atom("_NET_WM_SYNC_REQUEST"), x.AtomProperty(xw, "WM_PROTOCOLS"));
        nuint counter = x.CardinalProperty(xw, "_NET_WM_SYNC_REQUEST_COUNTER").Single();
        Assert.Equal(0, x.SyncCounter(counter));

        long value = (5L << 32) | 42;
        wm.RequestSyncAndResize(xw, value, 260, 180);
        app.WaitUntil(a => window.X11(a).Bounds.Size == new Size<Pixels>(260, 180), "the window was resized");
        X11TestApp.Poll(() => x.SyncCounter(counter) == value, "the counter reached the requested value");
    }

    [Fact]
    public void IconIsPublishedAsUnpremultipliedArgb()
    {
        Server.RequireDisplay();
        // Two pixels: opaque red, and half-transparent white (premultiplied to 0x80 per channel).
        byte[] bgra = [0, 0, 255, 255, 128, 128, 128, 128];
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new FillView(0x335577), At(10, 10, 200, 150) with { Icon = RenderImage.FromBgra(2, 1, bgra) });
        using var x = new XClient(Server.Display!);
        // Xlib returns format-32 items as sign-extended longs.
        Assert.Equal([2, 1, 0xFFFF0000, 0x80FFFFFF], x.CardinalProperty(window.XWindow, "_NET_WM_ICON").Select(v => (ulong)v & 0xFFFFFFFF));
        Assert.Equal([1, 1, 0], X11Window.IconProperty(1, 1, [0, 0, 0, 0]).Select(v => (ulong)v));
    }

    [Fact]
    public void RequestAttentionSetsTheUrgencyHintUntilFocused()
    {
        Server.RequireDisplay();
        using var wm = new MiniWindowManager(Server);
        using X11TestApp app = X11TestApp.Start(Server);
        var first = app.OpenWindow(() => new FillView(0x335577), At(10, 10, 200, 150));
        var second = app.OpenWindow(() => new FillView(0x775533), At(300, 10, 200, 150));
        app.Invoke(a => second.Window(a).Activate());
        app.WaitUntil(a => second.X11(a).IsActive, "the second window is active");
        using var x = new XClient(Server.Display!);

        // The active window doesn't need attention.
        app.Invoke(a => second.Window(a).RequestAttention());
        Assert.Equal(0, (x.WmHintsFlags(second.XWindow) ?? 0) & XWMHints.XUrgencyHint);

        app.Invoke(a => first.Window(a).RequestAttention());
        Assert.NotEqual(0, (x.WmHintsFlags(first.XWindow) ?? 0) & XWMHints.XUrgencyHint);

        app.Invoke(a => first.Window(a).Activate());
        app.WaitUntil(a => first.X11(a).IsActive, "the first window is active");
        X11TestApp.Poll(() => ((x.WmHintsFlags(first.XWindow) ?? 0) & XWMHints.XUrgencyHint) == 0, "focus cleared the urgency hint");
    }

    [Fact]
    public void KeyboardLayoutNameComesFromXkb()
    {
        using X11TestApp app = X11TestApp.Start(Server);
        KeyboardLayout layout = app.Invoke(_ => app.Platform.KeyboardLayout);
        Assert.NotEqual(KeyboardLayout.Unknown, layout);
        Assert.Equal(layout.Name, layout.Id);
        if (XvfbServer.FindOnPath("setxkbmap") is null)
        {
            return;
        }
        Server.RunTool("setxkbmap", "-layout", "de");
        try
        {
            app.WaitUntil(_ => app.Platform.KeyboardLayout.Name.Contains("German", StringComparison.Ordinal), "the layout name follows setxkbmap");
            // Two layouts: the active group picks the name.
            Server.RunTool("setxkbmap", "-layout", "us,de");
            using var x = new XClient(Server.Display!);
            // The lock can race with the server applying the new keymap: keep asserting it.
            app.WaitUntil(_ =>
            {
                x.LockKeyboardGroup(1);
                return app.Platform.KeyboardLayout.Name.Contains("German", StringComparison.Ordinal);
            }, "the second group is German");
            app.WaitUntil(_ =>
            {
                x.LockKeyboardGroup(0);
                return app.Platform.KeyboardLayout == layout;
            }, "the first group is the original layout");
        }
        finally
        {
            Server.RunTool("setxkbmap", "-layout", "us");
        }
        app.WaitUntil(_ => app.Platform.KeyboardLayout == layout, "the layout switched back");
    }

    [Fact]
    public void SetBoundsMovesAndResizesWithoutAWindowManager()
    {
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new FillView(0x335577), At(10, 20, 200, 100));
        app.Invoke(a => window.Window(a).SetBounds(new Bounds<Pixels>(new Point<Pixels>(120, 80), new Size<Pixels>(320, 240))));
        app.WaitUntil(a => window.X11(a).Bounds == new Bounds<Pixels>(new Point<Pixels>(120, 80), new Size<Pixels>(320, 240)), "the window took the new bounds");
    }

    [Fact]
    public void SetBoundsUsesNetMoveResizeWindowWhenTheWmSupportsIt()
    {
        using var wm = new MiniWindowManager(Server, supportsMoveResizeWindow: true);
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new FillView(0x335577), At(10, 20, 200, 100));
        app.Invoke(a => window.Window(a).SetBounds(new Bounds<Pixels>(new Point<Pixels>(120, 80), new Size<Pixels>(320, 240))));
        var message = LastMessage(wm, "_NET_MOVERESIZE_WINDOW");
        Assert.Equal(window.XWindow, message.Window);
        // Static gravity (10), x/y/width/height present, from an application (EWMH flags).
        Assert.Equal([10 | (1 << 8) | (1 << 9) | (1 << 10) | (1 << 11) | (1 << 12), 120, 80, 320, 240], message.Data);
    }

    [Fact]
    public void KeyboardLayoutChangesNotifyTheApp()
    {
        if (XvfbServer.FindOnPath("setxkbmap") is null)
        {
            Assert.Skip("setxkbmap is not installed.");
        }
        using X11TestApp app = X11TestApp.Start(Server);
        var seen = new List<string>();
        app.Invoke(a => a.OnKeyboardLayoutChange(cx => seen.Add(cx.KeyboardLayout.Name)).Detach());
        Server.RunTool("setxkbmap", "-layout", "us,de");
        try
        {
            using var x = new XClient(Server.Display!);
            app.WaitUntil(_ =>
            {
                x.LockKeyboardGroup(1);
                return seen.Count > 0 && seen[^1].Contains("German", StringComparison.Ordinal);
            }, "switching to the second group reported German");
            int count = app.Invoke(_ => seen.Count);
            // Modifier-only state changes don't count as layout changes.
            x.Tap(XClient.ShiftL);
            app.Invoke(_ => app.Platform.KeyboardLayoutChanges);
            Assert.Equal(count, app.Invoke(_ => seen.Count));
            app.WaitUntil(_ =>
            {
                x.LockKeyboardGroup(0);
                return !seen[^1].Contains("German", StringComparison.Ordinal);
            }, "switching back reported the first layout");
        }
        finally
        {
            Server.RunTool("setxkbmap", "-layout", "us");
        }
    }

    [Fact]
    public void DisplaysReportARefreshInterval()
    {
        // Xvfb's modes have no pixel clock, which falls back to 16 ms as in Rust.
        using X11TestApp app = X11TestApp.Start(Server);
        var display = (X11Display)app.Invoke(_ => app.Platform.PrimaryDisplay)!;
        Assert.Equal(X11Platform.DefaultRefreshInterval, display.RefreshInterval);
        var window = app.OpenWindow(() => new FillView(0x335577), At(10, 10, 200, 150));
        Assert.Equal(X11Platform.DefaultRefreshInterval, app.Invoke(a => window.X11(a).RefreshInterval));
    }

    [Fact]
    public void ModeRefreshIntervals()
    {
        // Integer math as in Rust: 1360x802 total at 81.8 MHz is 74.996 Hz; 148.5 MHz 2200x1125 is 60 Hz.
        Assert.Equal(13_334, (int)X11Platform.ModeRefreshInterval(81_800_000, 1360, 802).TotalMicroseconds);
        Assert.Equal(16_666, (int)X11Platform.ModeRefreshInterval(148_500_000, 2200, 1125).TotalMicroseconds);
        Assert.Equal(6_944, (int)X11Platform.ModeRefreshInterval(356_400_000UL, 2200, 1125).TotalMicroseconds);
        Assert.Equal(X11Platform.DefaultRefreshInterval, X11Platform.ModeRefreshInterval(0, 2200, 1125));
        Assert.Equal(X11Platform.DefaultRefreshInterval, X11Platform.ModeRefreshInterval(148_500_000, 0, 1125));
    }
}
