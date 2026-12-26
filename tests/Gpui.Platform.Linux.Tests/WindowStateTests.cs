using System.Runtime.Versioning;
using System.Text;
using Gpui.Platform.Linux.X11;

namespace Gpui.Platform.Linux.Tests;

/// <summary>EWMH window state, negotiated with a (minimal) window manager over the real protocol.</summary>
[SupportedOSPlatform("linux")]
public sealed class WindowStateTests(XvfbFixture fixture) : IClassFixture<XvfbFixture>
{
    private XvfbServer Server => fixture.Server;

    private static WindowOptions At(float x, float y, float width, float height, WindowBoundsKind kind = WindowBoundsKind.Windowed) => new()
    {
        WindowBounds = new WindowBounds(kind, new Bounds<Pixels>(new Point<Pixels>(x, y), new Size<Pixels>(width, height))),
    };

    [Fact]
    public void ZoomMaximizesAndRestores()
    {
        Server.RequireDisplay();
        using var wm = new MiniWindowManager(Server);
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new FillView(0x335577), At(50, 60, 300, 200));
        Assert.Equal(WindowBounds.Windowed(new Bounds<Pixels>(new Point<Pixels>(50, 60), new Size<Pixels>(300, 200))), app.Invoke(a => window.X11(a).WindowBounds));

        app.Invoke(a => window.Window(a).Zoom());
        app.WaitUntil(a => window.X11(a).WindowBounds.Kind == WindowBoundsKind.Maximized, "the window reports maximized");
        app.WaitUntil(a => window.Window(a).ViewportSize == new Size<Pixels>(1024, 768), "the window relaid out at screen size");
        Assert.Contains(wm.Messages, m => m.Type == "_NET_WM_STATE" && m.Data[0] == 2);
        // The restore bounds are the windowed bounds.
        Assert.Equal(new Bounds<Pixels>(new Point<Pixels>(50, 60), new Size<Pixels>(300, 200)), app.Invoke(a => window.X11(a).WindowBounds.Bounds));
        using var x = new XClient(Server.Display!);
        X11TestApp.Poll(() => x.Rgb(window.XWindow, 1000, 700) == 0x335577, "the maximized window painted its new area");

        app.Invoke(a => window.Window(a).Zoom());
        app.WaitUntil(a => window.X11(a).WindowBounds == WindowBounds.Windowed(new Bounds<Pixels>(new Point<Pixels>(50, 60), new Size<Pixels>(300, 200))),
            "the window is restored");
    }

    [Fact]
    public void ToggleFullscreen()
    {
        Server.RequireDisplay();
        using var wm = new MiniWindowManager(Server);
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new FillView(0x335577), At(10, 10, 200, 150));
        app.Invoke(a => window.Window(a).ToggleFullscreen());
        app.WaitUntil(a => window.X11(a).WindowBounds.Kind == WindowBoundsKind.Fullscreen && window.X11(a).Bounds.Size == new Size<Pixels>(1024, 768),
            "the window is fullscreen");
        app.Invoke(a => window.Window(a).ToggleFullscreen());
        app.WaitUntil(a => window.X11(a).WindowBounds.Kind == WindowBoundsKind.Windowed && window.X11(a).Bounds.Size == new Size<Pixels>(200, 150),
            "the window left fullscreen");
    }

    [Fact]
    public void InitiallyMaximizedWindowsAskTheWmBeforeMapping()
    {
        Server.RequireDisplay();
        using var wm = new MiniWindowManager(Server);
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new FillView(0x335577), At(10, 10, 200, 150, WindowBoundsKind.Maximized));
        app.WaitUntil(a => window.X11(a).WindowBounds.Kind == WindowBoundsKind.Maximized && window.X11(a).Bounds.Size == new Size<Pixels>(1024, 768),
            "the window was mapped maximized");
    }

    [Fact]
    public void MinimizeIconifiesThroughTheWm()
    {
        Server.RequireDisplay();
        using var wm = new MiniWindowManager(Server);
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new FillView(0x335577), At(10, 10, 200, 150));
        app.Invoke(a => window.Window(a).Minimize());
        app.WaitUntil(a => !window.X11(a).IsMapped, "the window was unmapped");
        Assert.True(wm.Iconified[window.XWindow]);
    }

    [Fact]
    public void MinimizingAndCoveringHideTheWindow()
    {
        // Rust's X11 visibility: mapped, not _NET_WM_STATE_HIDDEN and not fully obscured (no compositor here).
        Server.RequireDisplay();
        using var wm = new MiniWindowManager(Server);
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new FillView(0x335577), At(10, 10, 200, 150));
        var seen = new System.Collections.Concurrent.ConcurrentQueue<WindowVisibility>();
        app.Invoke(a => window.Window(a).ObserveWindowVisibility((v, _, _) => seen.Enqueue(v)).Detach());
        app.WaitUntil(a => window.Window(a).IsVisible, "the mapped window is visible");

        using var x = new XClient(Server.Display!);
        nuint cover = x.CreateWindow(0, 0, 400, 400, 0x000000);
        app.WaitUntil(a => !window.Window(a).IsVisible, "a window on top hides it");
        x.Destroy(cover);
        app.WaitUntil(a => window.Window(a).IsVisible, "uncovering shows it again");

        app.Invoke(a => window.Window(a).Minimize());
        app.WaitUntil(a => window.Window(a).Visibility == WindowVisibility.Hidden, "minimizing hides it");
        Assert.Equal([WindowVisibility.Hidden, WindowVisibility.Visible, WindowVisibility.Hidden], seen);
    }

    [Fact]
    public void ActivateAsksTheWmToFocus()
    {
        Server.RequireDisplay();
        using var wm = new MiniWindowManager(Server);
        using X11TestApp app = X11TestApp.Start(Server);
        var first = app.OpenWindow(() => new FillView(0x335577), At(10, 10, 200, 150));
        var second = app.OpenWindow(() => new FillView(0x775533), At(300, 10, 200, 150));
        app.Invoke(a => first.Window(a).Activate());
        app.WaitUntil(a => first.X11(a).IsActive, "the first window became active");
        Assert.Contains(wm.Messages, m => m.Type == "_NET_ACTIVE_WINDOW" && m.Window == first.XWindow);
        app.Invoke(a => second.Window(a).Activate());
        app.WaitUntil(a => second.X11(a).IsActive && !first.X11(a).IsActive, "focus moved to the second window");
    }
}

/// <summary>Window properties other clients (WMs, pagers) read, without a window manager running.</summary>
[SupportedOSPlatform("linux")]
public sealed class WindowPropertyTests(XvfbFixture fixture) : IClassFixture<XvfbFixture>
{
    private XvfbServer Server => fixture.Server;

    private static WindowOptions Options(Func<WindowOptions, WindowOptions> configure) =>
        configure(new WindowOptions { WindowBounds = WindowBounds.Windowed(new Bounds<Pixels>(new Point<Pixels>(20, 20), new Size<Pixels>(320, 240))) });

    [Fact]
    public void AnchoredPopupsAreNotSupportedOnX11()
    {
        // Rust's X11 backend rejects them so callers fall back to in-window popovers.
        using X11TestApp app = X11TestApp.Start(Server);
        var parent = app.OpenWindow(() => new FillView(0x101010), Options(o => o));
        string? failure = app.Invoke(a =>
        {
            try
            {
                a.OpenWindow(new WindowOptions
                {
                    Kind = WindowKind.AnchoredPopup,
                    Popup = new Gpui.Popup.PopupOptions(parent.Id, new Bounds<Pixels>(default, new Size<Pixels>(10, 10))),
                }, (_, cx) => cx.New(() => new FillView(0x202020)));
                return null;
            }
            catch (Gpui.Popup.PopupNotSupportedException e)
            {
                return e.Message;
            }
        });
        Assert.Equal("popups are not supported on this platform", failure);
        Assert.Equal(1, app.Invoke(a => a.Windows.Count));
    }

    [Fact]
    public void TitleAppIdPidAndType()
    {
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new FillView(0x101010), Options(o => o with
        {
            Titlebar = new TitlebarOptions("Grüße ✓"),
            AppId = "dev.gpui.tests",
        }));
        using var x = new XClient(Server.Display!);
        nuint xw = window.XWindow;
        Assert.Equal("Grüße ✓", x.StringProperty(xw, "_NET_WM_NAME"));
        Assert.Equal("Grüße ?", Encoding.Latin1.GetString(x.Property(xw, "WM_NAME", out _, out _)!));
        Assert.Equal("dev.gpui.tests\0dev.gpui.tests\0", x.StringProperty(xw, "WM_CLASS"));
        Assert.Equal((nuint)Environment.ProcessId, x.AtomProperty(xw, "_NET_WM_PID").Single());
        Assert.Equal("_NET_WM_WINDOW_TYPE_NORMAL", x.AtomName(x.AtomProperty(xw, "_NET_WM_WINDOW_TYPE").Single()));
        Assert.Equal(5u, (uint)x.AtomProperty(xw, "XdndAware").Single());
        Assert.Contains(x.Atom("WM_DELETE_WINDOW"), x.AtomProperty(xw, "WM_PROTOCOLS"));

        app.Invoke(a => window.Window(a).SetTitle("renamed"));
        X11TestApp.Poll(() => x.StringProperty(xw, "_NET_WM_NAME") == "renamed", "the title changed");

        app.Invoke(a => window.Window(a).SetAppId("dev.gpui.other"));
        X11TestApp.Poll(() => x.StringProperty(xw, "WM_CLASS") == "dev.gpui.other\0dev.gpui.other\0", "set_app_id rewrote WM_CLASS");
    }

    [Fact]
    public void MinimumSizeAndFixedSizeHints()
    {
        using X11TestApp app = X11TestApp.Start(Server);
        var resizable = app.OpenWindow(() => new FillView(0x101010), Options(o => o with { WindowMinSize = new Size<Pixels>(150, 100) }));
        var fixedSize = app.OpenWindow(() => new FillView(0x101010), Options(o => o with { IsResizable = false }));
        using var x = new XClient(Server.Display!);
        var hints = x.NormalHints(resizable.XWindow);
        Assert.Equal((150, 100), (hints.MinWidth, hints.MinHeight));
        Assert.NotEqual(0, hints.Flags & Xlib.PMinSize);
        Assert.Equal(0, hints.Flags & Xlib.PMaxSize);
        var fixedHints = x.NormalHints(fixedSize.XWindow);
        Assert.Equal((320, 240, 320, 240), (fixedHints.MinWidth, fixedHints.MinHeight, fixedHints.MaxWidth, fixedHints.MaxHeight));
    }

    [Fact]
    public void MinimumSizeHintsAreInDevicePixels()
    {
        using X11TestApp app = X11TestApp.Start(Server, new X11PlatformOptions { ScaleFactor = 2 });
        var window = app.OpenWindow(() => new FillView(0x101010), Options(o => o with { WindowMinSize = new Size<Pixels>(150, 100) }));
        using var x = new XClient(Server.Display!);
        var hints = x.NormalHints(window.XWindow);
        Assert.Equal((300, 200), (hints.MinWidth, hints.MinHeight));
    }

    [Fact]
    public void PopUpsAreOverrideRedirectNotifications()
    {
        using X11TestApp app = X11TestApp.Start(Server);
        var popup = app.OpenWindow(() => new FillView(0x101010), Options(o => o with { Kind = WindowKind.PopUp }));
        using var x = new XClient(Server.Display!);
        Assert.True(x.Attributes(popup.XWindow).OverrideRedirect);
        Assert.Equal("_NET_WM_WINDOW_TYPE_NOTIFICATION", x.AtomName(x.AtomProperty(popup.XWindow, "_NET_WM_WINDOW_TYPE").Single()));
    }

    [Fact]
    public void DialogsAreModalTransientsThatBlockTheirParent()
    {
        using X11TestApp app = X11TestApp.Start(Server);
        var parent = app.OpenWindow(() => new ProbeView());
        app.WaitUntil(a => parent.X11(a).IsActive, "the parent has focus");
        var dialog = app.OpenWindow(() => new FillView(0x404040), new WindowOptions
        {
            Kind = WindowKind.Dialog,
            WindowBounds = WindowBounds.Windowed(new Bounds<Pixels>(new Point<Pixels>(500, 400), new Size<Pixels>(200, 100))),
        });
        using var x = new XClient(Server.Display!);
        Assert.Equal("_NET_WM_WINDOW_TYPE_DIALOG", x.AtomName(x.AtomProperty(dialog.XWindow, "_NET_WM_WINDOW_TYPE").Single()));
        Assert.Contains(x.Atom("_NET_WM_STATE_MODAL"), x.AtomProperty(dialog.XWindow, "_NET_WM_STATE"));
        Assert.Equal(parent.XWindow, x.TransientFor(dialog.XWindow));
        Assert.True(app.Invoke(a => parent.X11(a).IsBlocked));

        // Clicks on the blocked parent are ignored.
        x.MoveTo(50, 40);
        x.Click();
        x.MoveTo(550, 450);
        x.Click();
        x.Sync();
        app.Invoke(a => window_Close(a, dialog.Id));
        app.WaitUntil(a => !parent.X11(a).IsBlocked, "closing the dialog unblocked the parent");
        parent.HoverButton(x, 50, 40);
        x.Click();
        app.WaitUntil(a => parent.Handle.RootView(a).Read(a).Clicks.Count == 1, "the parent receives clicks again");
    }

    private static void window_Close(App app, WindowId id) => app.GetWindow(id)!.Close();

    [Fact]
    public void ZoomBeforeMappingEditsTheStateProperty()
    {
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new FillView(0x101010), Options(o => o with { Show = false }));
        app.Invoke(a => window.Window(a).Zoom());
        using var x = new XClient(Server.Display!);
        nuint[] state = x.AtomProperty(window.XWindow, "_NET_WM_STATE");
        Assert.Contains(x.Atom("_NET_WM_STATE_MAXIMIZED_VERT"), state);
        Assert.Contains(x.Atom("_NET_WM_STATE_MAXIMIZED_HORZ"), state);
        Assert.Equal(WindowBoundsKind.Maximized, app.Invoke(a => window.X11(a).WindowBounds.Kind));
    }

    [Fact]
    public void ResizeFromTheAppAndFromOutside()
    {
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new FillView(0x2244AA), Options(o => o));
        using var x = new XClient(Server.Display!);
        nuint xw = window.XWindow;

        app.Invoke(a => window.Window(a).Resize(new Size<Pixels>(500, 350)));
        X11TestApp.Poll(() => x.Attributes(xw) is { Width: 500, Height: 350 }, "the X window was resized");
        app.WaitUntil(a => window.Window(a).ViewportSize == new Size<Pixels>(500, 350), "GPUI saw the new size");
        X11TestApp.Poll(() => x.Rgb(xw, 490, 340) == 0x2244AA, "the new area was painted");

        // A resize by someone else (a WM, the user) relayouts too.
        x.MoveResize(xw, 100, 50, 260, 180);
        app.WaitUntil(a => window.X11(a).Bounds == new Bounds<Pixels>(new Point<Pixels>(100, 50), new Size<Pixels>(260, 180)), "the bounds followed");
        int renders = window.Read(v => v.Renders);
        app.WaitUntil(a => window.Handle.RootView(a).Read(a).Renders > renders || window.Window(a).ViewportSize == new Size<Pixels>(260, 180), "the view relaid out");
        X11TestApp.Poll(() => x.Rgb(xw, 250, 170) == 0x2244AA && x.Rgb(xw, 15, 15) == 0xFFFF00, "the resized window repainted");
    }

    [Fact]
    public void WmDeleteWindowClosesTheWindowAndQuits()
    {
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new FillView(0x101010), Options(o => o));
        using var x = new XClient(Server.Display!);
        nuint xw = window.XWindow;
        x.SendClientMessage(xw, xw, "WM_PROTOCOLS", 0, (nint)x.Atom("WM_DELETE_WINDOW"), 0);
        Assert.True(app.WaitForExit(X11TestApp.DefaultTimeout), "closing the last window quits the app");
    }

    [Fact]
    public void ShouldCloseKeepsTheWindowOpenUntilTheAppClosesIt()
    {
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new FillView(0x101010), Options(o => o));
        int asked = 0;
        app.Invoke(a => window.Window(a).OnWindowShouldClose((_, _) =>
        {
            asked++;
            return false;
        }));
        using var x = new XClient(Server.Display!);
        nuint xw = window.XWindow;
        x.SendClientMessage(xw, xw, "WM_PROTOCOLS", 0, (nint)x.Atom("WM_DELETE_WINDOW"), 0);
        app.WaitUntil(_ => asked == 1, "the app was asked");
        // Still open: the app's window, the X window and its frames.
        int frame = window.FrameCount;
        app.Invoke(a => window.Window(a).Refresh());
        window.WaitForFrameAfter(frame);
        Assert.Single(app.Invoke(a => a.Windows.ToArray()));
        Assert.True(x.Attributes(xw).Viewable);

        // Later (after an async confirmation, say) the app closes it itself, without asking again.
        app.Invoke(a => window.Window(a).Close());
        Assert.True(app.WaitForExit(X11TestApp.DefaultTimeout), "closing the last window quits the app");
        Assert.Equal(1, asked);
    }
}
