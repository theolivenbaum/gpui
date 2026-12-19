using System.Runtime.Versioning;
using Gpui.Platform.Linux.X11;

namespace Gpui.Platform.Linux.Tests;

[SupportedOSPlatform("linux")]
public sealed class PointerTests(XvfbFixture fixture) : IClassFixture<XvfbFixture>
{
    private XvfbServer Server => fixture.Server;

    public static TheoryData<bool> PointerApis => [false, true];

    private static X11PlatformOptions Options(bool disableXInput2) => new() { ScaleFactor = 1, DisableXInput2 = disableXInput2 };

    [Theory]
    [MemberData(nameof(PointerApis))]
    public void ClickInsideButtonInvokesHandler(bool disableXInput2)
    {
        using X11TestApp app = X11TestApp.Start(Server, Options(disableXInput2));
        Assert.Equal(!disableXInput2, app.Invoke(_ => app.Platform.UsesXInput2));
        var window = app.OpenWindow(() => new ProbeView());
        using var x = new XClient(Server.Display!);

        window.HoverButton(x, 50, 40);
        x.Click();
        app.WaitUntil(a => window.Handle.RootView(a).Read(a).Clicks.Count == 1, "the click reached the handler");
        ClickEvent click = window.Read(v => v.Clicks[0]);
        Assert.Equal(new Point<Pixels>(50, 40), click.Position);
        Assert.Equal(1, click.ClickCount);

        // A click outside the button does nothing.
        x.MoveTo(250, 150);
        x.Click();
        window.HoverButton(x, 50, 40);
        x.Click();
        app.WaitUntil(a => window.Handle.RootView(a).Read(a).Clicks.Count >= 2, "the second click arrived");
        Assert.Equal(2, window.Read(v => v.Clicks.Count));
    }

    [Fact]
    public void QuickSecondClickCountsAsDoubleClick()
    {
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new ProbeView());
        using var x = new XClient(Server.Display!);
        window.HoverButton(x, 60, 45);
        x.Click();
        x.Click();
        app.WaitUntil(a => window.Handle.RootView(a).Read(a).Clicks.Count == 2, "both clicks arrived");
        Assert.Equal([1, 2], window.Read(v => v.Clicks.Select(c => c.ClickCount).ToArray()));
    }

    [Theory]
    [MemberData(nameof(PointerApis))]
    public void HoverRepaintsButtonAndChangesCursor(bool disableXInput2)
    {
        using X11TestApp app = X11TestApp.Start(Server, Options(disableXInput2));
        var window = app.OpenWindow(() => new ProbeView());
        using var x = new XClient(Server.Display!);
        nuint xw = window.XWindow;

        x.MoveTo(250, 150);
        app.WaitUntil(a => window.X11(a).IsHovered, "the pointer is over the window");
        (ulong arrow, bool arrowVisible) = x.CurrentCursor();
        Assert.True(arrowVisible);
        Assert.Equal(ProbeView.ButtonColor, x.Rgb(xw, 30, 30));

        x.MoveTo(50, 40);
        XClientPoll(() => x.Rgb(xw, 30, 30) == ProbeView.HoverColor, "the button repainted with its hover color");
        app.WaitUntil(a => window.X11(a).CursorStyle == CursorStyle.PointingHand, "the cursor style became a pointing hand");
        XClientPoll(() => x.CurrentCursor().Serial != arrow, "the server shows a different cursor");

        x.MoveTo(250, 150);
        XClientPoll(() => x.Rgb(xw, 30, 30) == ProbeView.ButtonColor, "the hover color went away");
        XClientPoll(() => x.CurrentCursor().Serial == arrow, "the arrow cursor came back");
    }

    [Fact]
    public void RightClickAndDragReportButtons()
    {
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new ProbeView());
        using var x = new XClient(Server.Display!);
        x.MoveTo(200, 100);
        x.Click(3);
        app.WaitUntil(a => window.Handle.RootView(a).Read(a).RightDowns.Count == 1, "the right button reached the handler");

        x.Button(1, true);
        x.MoveTo(220, 120);
        app.WaitUntil(a => window.Handle.RootView(a).Read(a).Moves.Any(m => m.Position == new Point<Pixels>(220, 120)), "the drag motion arrived");
        MouseMoveEvent drag = window.Read(v => v.Moves.Last(m => m.Position == new Point<Pixels>(220, 120)));
        Assert.True(drag.Dragging);
        x.Button(1, false);
        x.MoveTo(230, 130);
        app.WaitUntil(a => window.Handle.RootView(a).Read(a).Moves.Any(m => m.Position == new Point<Pixels>(230, 130)), "the plain motion arrived");
        Assert.Null(window.Read(v => v.Moves.Last().PressedButton));
    }

    [Theory]
    [MemberData(nameof(PointerApis))]
    public void WheelScrollsAnOverflowContainer(bool disableXInput2)
    {
        using X11TestApp app = X11TestApp.Start(Server, Options(disableXInput2));
        var window = app.OpenWindow(() => new ScrollListView());
        using var x = new XClient(Server.Display!);
        nuint xw = window.XWindow;
        Assert.Equal(ScrollListView.RowColor(0), x.Rgb(xw, 50, 5));

        x.MoveTo(50, 50);
        x.Click(5); // wheel down: 3 lines
        XClientPoll(() => x.Rgb(xw, 50, 5) != ScrollListView.RowColor(0), "the list scrolled");
        uint afterDown = x.Rgb(xw, 50, 5);
        Assert.Contains(afterDown, Enumerable.Range(1, 9).Select(ScrollListView.RowColor));

        x.Click(4); // wheel up
        XClientPoll(() => x.Rgb(xw, 50, 5) == ScrollListView.RowColor(0), "the list scrolled back to the top");
    }

    [Fact]
    public void ScrollEventsCarryLineDeltasAndShiftScrollsHorizontally()
    {
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new ProbeView());
        using var x = new XClient(Server.Display!);
        x.MoveTo(200, 150);
        x.Click(5);
        app.WaitUntil(a => window.Handle.RootView(a).Read(a).Scrolls.Count == 1, "the scroll arrived");
        ScrollWheelEvent down = window.Read(v => v.Scrolls[0]);
        Assert.Equal(new ScrollDelta(ScrollDeltaKind.Lines, 0, -3), down.Delta);

        x.Key(XClient.ShiftL, true);
        x.Click(4);
        x.Key(XClient.ShiftL, false);
        app.WaitUntil(a => window.Handle.RootView(a).Read(a).Scrolls.Count == 2, "the shifted scroll arrived");
        Assert.Equal(new ScrollDelta(ScrollDeltaKind.Lines, 3, 0), window.Read(v => v.Scrolls[1].Delta));
    }

    [Theory]
    [MemberData(nameof(PointerApis))]
    public void LeavingTheWindowSendsMouseExitAndClearsHover(bool disableXInput2)
    {
        using X11TestApp app = X11TestApp.Start(Server, Options(disableXInput2));
        var window = app.OpenWindow(() => new ProbeView());
        var exits = new List<MouseExitEvent>();
        app.Invoke(a =>
        {
            PlatformWindowCallbacks callbacks = window.X11(a).Callbacks;
            Func<PlatformInput, DispatchEventResult> inner = callbacks.Input!;
            callbacks.Input = input =>
            {
                if (input is MouseExitEvent exit)
                {
                    exits.Add(exit);
                }
                return inner(input);
            };
        });
        using var x = new XClient(Server.Display!);
        x.MoveTo(100, 100);
        app.WaitUntil(a => window.X11(a).IsHovered, "the pointer entered");
        x.MoveTo(700, 600);
        app.WaitUntil(a => !window.X11(a).IsHovered && exits.Count > 0, "the pointer left");
    }

    [Fact]
    public void CursorStyleNoneHidesThePointer()
    {
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new FillView(0x336699));
        using var x = new XClient(Server.Display!);
        x.MoveTo(100, 100);
        app.WaitUntil(a => window.X11(a).IsHovered, "the pointer entered");
        Assert.True(x.CurrentCursor().Visible);
        app.Invoke(a => window.X11(a).SetCursorStyle(CursorStyle.None));
        XClientPoll(() => !x.CurrentCursor().Visible, "the cursor became invisible");
        app.Invoke(a => window.X11(a).SetCursorStyle(CursorStyle.Arrow));
        XClientPoll(() => x.CurrentCursor().Visible, "the cursor came back");
    }

    [Fact]
    public void HideCursorUntilMouseMovesRestoresOnMotion()
    {
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new FillView(0x336699));
        using var x = new XClient(Server.Display!);
        x.MoveTo(100, 100);
        app.WaitUntil(a => window.X11(a).IsHovered, "the pointer entered");
        app.Invoke(_ => app.Platform.HideCursorUntilMouseMoves());
        Assert.False(app.Invoke(_ => app.Platform.IsCursorVisible));
        XClientPoll(() => !x.CurrentCursor().Visible, "the cursor was hidden");
        x.MoveTo(110, 110);
        app.WaitUntil(_ => app.Platform.IsCursorVisible, "the platform restored the cursor");
        XClientPoll(() => x.CurrentCursor().Visible, "the cursor is visible again");
    }

    [Theory]
    [MemberData(nameof(PointerApis))]
    public void InputRegionLetsClicksOutsideItThrough(bool disableXInput2)
    {
        using X11TestApp app = X11TestApp.Start(Server, Options(disableXInput2));
        Assert.SkipUnless(app.Invoke(_ => app.Platform.HasShape), "The X server lacks the SHAPE extension.");
        var window = app.OpenWindow(() => new ProbeView());
        using var x = new XClient(Server.Display!);
        app.Invoke(a => window.Window(a).SetInputRegion([new Bounds<Pixels>(new Point<Pixels>(0, 0), new Size<Pixels>(100, 300))]));
        XClientPoll(() => x.InputShape(window.XWindow) is [(0, 0, 100, 300)], "the input shape is the region");
        // Outside the region the press goes to the root window; inside it reaches the view.
        x.MoveTo(200, 100);
        x.Click(3);
        x.MoveTo(50, 250);
        x.Click(3);
        app.WaitUntil(a => window.Handle.RootView(a).Read(a).RightDowns.Count >= 1, "the press inside the region arrived");
        Assert.Equal([new Point<Pixels>(50, 250)], window.Read(v => v.RightDowns.Select(d => d.Position).ToArray()));

        // No region: the whole window takes input again.
        app.Invoke(a => window.Window(a).SetInputRegion(null));
        XClientPoll(() => x.InputShape(window.XWindow) is [(0, 0, 400, 300)], "the input shape is the whole window");
        x.MoveTo(200, 100);
        x.Click(3);
        app.WaitUntil(a => window.Handle.RootView(a).Read(a).RightDowns.Count == 2, "the press reached the whole window");

        // An empty region takes no input at all.
        app.Invoke(a => window.Window(a).SetInputRegion([]));
        XClientPoll(() => x.InputShape(window.XWindow).Length == 0, "the input shape is empty");
    }

    [Fact]
    public void SystemBellDoesNotDisturbTheWindow()
    {
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new FillView(0x112233));
        app.Invoke(a => window.Window(a).PlaySystemBell());
        // XBell has no observable effect under Xvfb; the connection stays healthy.
        int frames = window.FrameCount;
        app.Invoke(a => window.Window(a).Refresh());
        window.WaitForFrameAfter(frames);
    }

    private sealed class PinchView : IRender<PinchView>
    {
        public readonly List<PinchEvent> Pinches = [];

        public IIntoElement Render(Window window, Context<PinchView> cx) =>
            Div().SizeFull().Bg(Rgb(0x223344)).OnPinch((e, _, _) => Pinches.Add(e));
    }

    [Fact]
    public unsafe void PinchGesturesBecomePinchEventsWithScaleDeltas()
    {
        using X11TestApp app = X11TestApp.Start(Server);
        Assert.SkipUnless(app.Invoke(_ => app.Platform.UsesXInput2), "No XInput 2.");
        var window = app.OpenWindow(() => new PinchView());
        // Xvfb speaks XI 2.4, so the window asks for gestures (a touchpad would send them).
        Assert.True(app.Invoke(_ => app.Platform.XInput2!.SupportsGestures));
        nuint xwindow = window.XWindow;
        Assert.True(app.Invoke(_ => app.Platform.XInput2!.SelectsPinchGestures(xwindow)));

        // XTest can't synthesize gestures: feed the decoded events as the cookie would carry them, from
        // the event loop (outside an app update, like real input).
        void Send(int type, double scale, int mods = 0) => app.Platform.Dispatcher.DispatchOnMainThread(new Gpui.Scheduler.Runnable(_ =>
        {
            var evt = new XIGesturePinchEvent { EvType = type, EventWindow = xwindow, EventX = 120, EventY = 80, Scale = scale, ModsEffective = mods };
            app.Platform.XInput2!.HandlePinch(type, &evt);
        }, null), Gpui.Scheduler.Priority.High);
        Send(XInput2.XI_GesturePinchBegin, 1);
        Send(XInput2.XI_GesturePinchUpdate, 1.25);
        Send(XInput2.XI_GesturePinchUpdate, 1.5, mods: 4);
        Send(XInput2.XI_GesturePinchEnd, 1.5);
        app.WaitUntil(a => window.Handle.RootView(a).Read(a).Pinches.Count == 4, "the four pinch steps arrived");
        PinchEvent[] pinches = window.Read(v => v.Pinches.ToArray());
        Assert.Equal([TouchPhase.Started, TouchPhase.Moved, TouchPhase.Moved, TouchPhase.Ended], pinches.Select(p => p.Phase));
        Assert.Equal([0f, 0.25f, 0.25f, 0f], pinches.Select(p => p.Delta));
        Assert.Equal(new Point<Pixels>(120, 80), pinches[1].Position);
        Assert.Equal(Modifiers.Control, pinches[2].Modifiers);
    }

    private static void XClientPoll(Func<bool> condition, string description) => X11TestApp.Poll(condition, description);
}
