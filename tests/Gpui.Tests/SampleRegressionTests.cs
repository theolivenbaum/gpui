namespace Gpui.Tests;

/// <summary>Framework issues the sample apps reported, each checked against Rust GPUI.</summary>
public class SampleRegressionTests
{
    // ---- 1. A click survives a mouse-down listener that stops propagation and re-renders ----------

    private sealed class PressAndClickView : IRender<PressAndClickView>
    {
        public int Presses;
        public int Clicks;
        public bool WithId = true;

        public IIntoElement Render(Window window, Context<PressAndClickView> cx)
        {
            Div row = Div().Size(Px(100)).Bg(Presses % 2 == 0 ? Rgb(0x112233) : Rgb(0x332211));
            if (WithId)
            {
                row = row.WithId("row");
            }
            WeakEntity<PressAndClickView> weak = cx.WeakEntity;
            return Div().Size(Px(200)).Child(row
                .OnMouseDown(MouseButton.Left, (_, w, app) =>
                {
                    w.StopPropagation();
                    weak.Update(app, (v, c) => { v.Presses++; c.Notify(); });
                })
                .OnClick((_, _, app) => weak.Update(app, (v, c) => { v.Clicks++; c.Notify(); })));
        }
    }

    [Fact]
    public void ClickFiresWhenTheElementsOwnMouseDownStopsPropagationAndRerenders()
    {
        // Rust: the click's own mouse-down listener is registered after the element's on_mouse_down listeners
        // and bubble runs in reverse order, so it records the pending press before stop_propagation runs, and
        // a clickable element doesn't stop propagation itself (both listeners run).
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new PressAndClickView()));
        window.SimulateClick(new Point<Pixels>(50, 50));
        Assert.Equal(1, window.RootView.ReadWith(cx, (v, _) => v.Presses));
        Assert.Equal(1, window.RootView.ReadWith(cx, (v, _) => v.Clicks));
    }

    [Fact]
    public void AClickOnADivWithoutAnIdIsLostWhenAFrameIsDrawnMidPress()
    {
        // Rust only offers on_click on stateful (identified) elements; the port also allows it without an id,
        // where the press can't outlive a frame: documented, intended.
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new PressAndClickView { WithId = false }));
        window.SimulateClick(new Point<Pixels>(50, 50));
        Assert.Equal(1, window.RootView.ReadWith(cx, (v, _) => v.Presses));
        Assert.Equal(0, window.RootView.ReadWith(cx, (v, _) => v.Clicks));
    }

    private sealed class NestedClickView : IRender<NestedClickView>
    {
        public readonly List<string> Log = [];
        public bool InnerStops;

        public IIntoElement Render(Window window, Context<NestedClickView> cx)
        {
            WeakEntity<NestedClickView> weak = cx.WeakEntity;
            return Div().WithId("outer").Size(Px(200))
                .OnMouseDown(MouseButton.Left, (_, _, app) => weak.Update(app, (v, _) => v.Log.Add("outer down")))
                .OnClick((_, _, app) => weak.Update(app, (v, _) => v.Log.Add("outer click")))
                .Child(Div().WithId("inner").Size(Px(100))
                    .OnClick((_, w, app) =>
                    {
                        weak.Update(app, (v, _) => v.Log.Add("inner click"));
                        if (weak.Upgrade() is { } e && e.Read(app).InnerStops)
                        {
                            w.StopPropagation();
                        }
                    }));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NestedClicksBubbleInnermostFirstLikeGpui(bool innerStops)
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new NestedClickView { InnerStops = innerStops }));
        window.SimulateClick(new Point<Pixels>(50, 50));
        List<string> log = window.RootView.ReadWith(cx, (v, _) => v.Log);
        Assert.Equal(innerStops ? ["outer down", "inner click"] : ["outer down", "inner click", "outer click"], log);
    }

    // ---- 2. Keeping background work pending while input is dispatched -------------------------------

    private sealed class CopyView : IRender<CopyView>
    {
        public int ChunksDone;
        public bool Finished;
        public CancellationTokenSource? Running;

        public void Start(Context<CopyView> cx, bool yieldOnTimer)
        {
            CancellationTokenSource cts = Running = new CancellationTokenSource();
            CancellationToken token = cts.Token;
            Gpui.Scheduler.BackgroundExecutor background = cx.BackgroundExecutor;
            _ = cx.Spawn(async (weak, acx) =>
            {
                int done = await background.Spawn(async () =>
                {
                    int chunks = 0;
                    for (; chunks < 100 && !token.IsCancellationRequested; chunks++)
                    {
                        // Each chunk ends at a suspension point: a virtual timer only elapses when the test
                        // advances the clock, Task.Yield is runnable again at once.
                        if (yieldOnTimer)
                        {
                            await background.Timer(TimeSpan.FromMilliseconds(1));
                        }
                        else
                        {
                            await Task.Yield();
                        }
                    }
                    return chunks;
                });
                acx.Update(weak, (v, c) => { v.ChunksDone = done; v.Finished = true; v.Running = null; c.Notify(); });
            });
        }

        public IIntoElement Render(Window window, Context<CopyView> cx)
        {
            WeakEntity<CopyView> weak = cx.WeakEntity;
            return Div().Size(Px(200)).Child(Div().WithId("stop").Size(Px(50))
                .OnClick((_, _, app) => weak.Update(app, (v, _) => v.Running?.Cancel())));
        }
    }

    [Fact]
    public void SimulatedInputRunsRunnableBackgroundWorkToCompletionLikeGpui()
    {
        // Rust's VisualTestContext::simulate_event ends with background_executor.run_until_parked(), which runs
        // every runnable task, background ones included: work that never parks finishes before the click.
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new CopyView()));
        window.RootView.Update(cx.App, (v, c) => v.Start(c, yieldOnTimer: false));
        window.SimulateClick(new Point<Pixels>(10, 10));
        Assert.True(window.RootView.ReadWith(cx, (v, _) => v.Finished));
        Assert.Equal(100, window.RootView.ReadWith(cx, (v, _) => v.ChunksDone));
    }

    [Fact]
    public void BackgroundWorkWaitingOnTheVirtualClockStaysPendingAcrossSimulatedInput()
    {
        // The deterministic way to click "Stop" mid-copy (as in Rust tests): the work parks on a timer between
        // chunks, the test advances the clock to let some chunks run, then clicks.
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new CopyView()));
        window.RootView.Update(cx.App, (v, c) => v.Start(c, yieldOnTimer: true));
        for (int i = 0; i < 10; i++)
        {
            cx.AdvanceClock(TimeSpan.FromMilliseconds(1));
        }
        window.SimulateClick(new Point<Pixels>(10, 10));
        Assert.False(window.RootView.ReadWith(cx, (v, _) => v.Finished));
        cx.AdvanceClock(TimeSpan.FromMilliseconds(1));
        window.Visual.RunUntilParkedWithFrame();
        Assert.True(window.RootView.ReadWith(cx, (v, _) => v.Finished));
        int chunks = window.RootView.ReadWith(cx, (v, _) => v.ChunksDone);
        Assert.InRange(chunks, 10, 12);
    }

    [Fact]
    public void PlatformWindowSimulateInputDispatchesWithoutRunningQueuedTasks()
    {
        // Rust's TestWindow::simulate_input (cx.test_window(handle).simulate_input) dispatches only; queued tasks
        // wait for the next run_until_parked. Here: work queued but not started is stopped before it runs.
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new CopyView()));
        window.RootView.Update(cx.App, (v, c) => v.Start(c, yieldOnTimer: false));
        window.PlatformWindow.SimulateInput(new MouseDownEvent(MouseButton.Left, new Point<Pixels>(10, 10), Modifiers.None));
        window.PlatformWindow.SimulateInput(new MouseUpEvent(MouseButton.Left, new Point<Pixels>(10, 10), Modifiers.None));
        Assert.False(window.RootView.ReadWith(cx, (v, _) => v.Finished));
        window.Visual.RunUntilParkedWithFrame();
        Assert.True(window.RootView.ReadWith(cx, (v, _) => v.Finished));
        Assert.Equal(0, window.RootView.ReadWith(cx, (v, _) => v.ChunksDone));
    }

    // ---- 3. An absolute element sized only by its left and right insets ------------------------------

    private sealed class InsetView : IRender<InsetView>
    {
        public Func<Div, Div> Overlay = d => d;

        public IIntoElement Render(Window window, Context<InsetView> cx) =>
            Div().Size(Px(300)).Child(
                Div().Relative().Ml(Px(20)).Mt(Px(10)).W(Px(200)).H(Px(100)).FlexCol()
                    .Child(Div().H(Px(30)).Bg(Rgb(0x00ff00)))
                    .Child(Overlay(Div().Absolute().Bg(Rgb(0xff0000)))));
    }

    [Theory]
    [InlineData("left-right-top-h")]
    [InlineData("inset0")]
    [InlineData("left-right-top-bottom")]
    public void AnAbsoluteElementStretchedByLeftAndRightInsetsHasTheirWidth(string variant)
    {
        // Taffy: with no width, an absolute box's width is the containing block's minus left and right.
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new InsetView
        {
            Overlay = variant switch
            {
                "left-right-top-h" => d => d.Left(Px(0)).Right(Px(0)).Top(Px(0)).H(Px(4)),
                "inset0" => d => d.Inset0(),
                _ => d => d.Left(Px(0)).Right(Px(0)).Top(Px(0)).Bottom(Px(0)),
            },
        }));
        Quad red = Assert.Single(window.Scene.Quads.AsSpan().ToArray(), q => q.Background.SolidColor == (Hsla)Rgb(0xff0000));
        Assert.Equal((20f, 10f, 200f, variant == "left-right-top-h" ? 4f : 100f),
            (red.Bounds.Origin.X.Value, red.Bounds.Origin.Y.Value, red.Bounds.Size.Width.Value, red.Bounds.Size.Height.Value));
    }

    private sealed class NestedInsetView : IRender<NestedInsetView>
    {
        public IIntoElement Render(Window window, Context<NestedInsetView> cx) =>
            // VideoEditor's timeline: a flex row whose lanes column (relative, flex-1, overflow hidden) holds an
            // absolute layer inset 0 with a track-sized highlight stretched by left/right.
            Div().Size(Px(300)).Flex().FlexRow()
                .Child(Div().W(Px(40)).FlexShrink0())
                .Child(Div().WithId("lanes").Relative().Flex().FlexCol().Flex1().OverflowHidden()
                    .Child(Div().H(Px(20)).WFull())
                    .Child(Div().H(Px(50)).WFull())
                    .Child(Div().Absolute().Inset(Px(0))
                        .Child(Div().Absolute().Left(Px(0)).Right(Px(0)).Top(Px(20)).H(Px(50)).Bg(Rgb(0xff0000)).Border1().BorderColor(Rgb(0x0000ff)))));
    }

    [Fact]
    public void AnInsetHighlightInsideAnAbsoluteInsetLayerHasTheLayersWidth()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new NestedInsetView()));
        Quad red = Assert.Single(window.Scene.Quads.AsSpan().ToArray(), q => q.Background.SolidColor == (Hsla)Rgb(0xff0000));
        Assert.Equal((40f, 20f, 260f, 50f),
            (red.Bounds.Origin.X.Value, red.Bounds.Origin.Y.Value, red.Bounds.Size.Width.Value, red.Bounds.Size.Height.Value));
    }

    // ---- 4. ContainsFocused through deferred, virtualized and prepaint-built children ---------------

    private sealed class PrepaintBuilt(Func<Window, App, IIntoElement> build) : Element
    {
        private Element? _content;

        protected override LayoutId RequestLayout(GlobalElementId? id, Window window, App cx)
        {
            Style style = Style.Default;
            style.Size = new SizeOf<Length>(Relative(1), Relative(1));
            return window.RequestLayout(style, []);
        }

        protected override void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
        {
            Element content = build(window, cx).IntoElement();
            content.LayoutAsRoot(new SizeOf<AvailableSpace>(AvailableSpace.Definite(bounds.Size.Width), AvailableSpace.Definite(bounds.Size.Height)), window, cx);
            content.PrepaintAt(bounds.Origin, window, cx);
            _content = content;
        }

        protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx) => _content?.PaintInternal(window, cx);
    }

    private sealed class FocusWithinView(App app, string container) : IRender<FocusWithinView>
    {
        public readonly FocusHandle List = app.FocusHandle();
        public readonly FocusHandle Field = app.FocusHandle();
        public bool ShowField = true;
        public readonly List<bool> SeenInRender = [];
        public readonly List<bool> SeenInPrepaint = [];

        public IIntoElement Render(Window window, Context<FocusWithinView> cx)
        {
            SeenInRender.Add(List.ContainsFocused(window));
            Div Field() => Div().WithId("field").TrackFocus(this.Field).Size(Px(20));
            IIntoElement child = !ShowField ? Div() : container switch
            {
                "direct" => Field(),
                "deferred" => Deferred(Field()),
                "uniform" => UniformList("rows", 3, (range, _, _) =>
                    Enumerable.Range(range.Start.Value, range.End.Value - range.Start.Value)
                        .Select(i => (IIntoElement)(i == 1 ? Field() : Div().H(Px(20))))).H(Px(100)),
                _ => new PrepaintBuilt((w, _) =>
                {
                    SeenInPrepaint.Add(List.ContainsFocused(w));
                    return Div().Child(Field());
                }),
            };
            return Div().WithId("list").TrackFocus(List).Size(Px(200)).Child(child);
        }
    }

    [Theory]
    [InlineData("direct")]
    [InlineData("deferred")]
    [InlineData("uniform")]
    [InlineData("prepaint")]
    public void ContainsFocusedSeesAFocusedDescendantInAnyContainer(string container)
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new FocusWithinView(app, container)));
        FocusWithinView view = window.RootView.Read(cx.App);
        window.Visual.Update((w, _) => view.Field.Focus(w));
        window.Visual.RunUntilParkedWithFrame();
        Assert.True(window.Visual.Update((w, _) => view.List.ContainsFocused(w)));
        Assert.True(view.SeenInRender[^1]);
        if (container == "prepaint")
        {
            Assert.True(view.SeenInPrepaint[^1]);
        }
    }

    [Theory]
    [InlineData("direct")]
    [InlineData("deferred")]
    [InlineData("uniform")]
    [InlineData("prepaint")]
    public void ADescendantShownAndFocusedInOneUpdateIsSeenAfterFocusInLikeGpui(string container)
    {
        // DatabaseExplorer's cell editor appears and takes focus in one update. GPUI answers contains_focused from
        // the most recently rendered frame, where the editor isn't yet, so that frame's render sees false in every
        // container (intended); the focus-in event dispatched after that frame is where a view re-renders.
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new FocusWithinView(app, container) { ShowField = false }));
        FocusWithinView view = window.RootView.Read(cx.App);
        int focusIns = 0;
        Subscription sub = window.Visual.Update((w, app) => w.OnFocusIn(view.List, (_, a) =>
        {
            focusIns++;
            window.RootView.Update(a, (_, c) => c.Notify());
        }));
        window.Visual.Update((w, app) => window.RootView.Update(app, (v, c) =>
        {
            v.ShowField = true;
            v.Field.Focus(w);
            c.Notify();
        }));
        // One frame renders the field and dispatches the focus-in; the focus-in's notify is drawn by a follow-up frame.
        window.Visual.RunUntilParkedWithFrame();
        window.Visual.RunUntilParkedWithFrame();
        Assert.Equal(1, focusIns);
        Assert.True(window.Visual.Update((w, _) => view.List.ContainsFocused(w)));
        Assert.Equal([false, false, true], view.SeenInRender);
        if (container == "prepaint")
        {
            Assert.Equal([false, true], view.SeenInPrepaint);
        }
        sub.Dispose();
    }

    // ---- 5. Hiding the native titlebar (and macOS's traffic lights) for client-drawn caption buttons -------

    private sealed class Empty : IRender<Empty>
    {
        public IIntoElement Render(Window window, Context<Empty> cx) => Div();
    }

    [Fact]
    public void SetNativeTitlebarVisibilityReachesThePlatformWindow()
    {
        // Rust's Window::set_native_titlebar_visibility (macOS hides the titlebar container, traffic lights
        // included; other platforms ignore it). Rust's macOS backend doesn't act on WindowDecorations::Client.
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new Empty()));
        Assert.True(window.PlatformWindow.NativeTitlebarVisible);
        window.Visual.Update((w, _) => w.SetNativeTitlebarVisibility(false));
        Assert.False(window.PlatformWindow.NativeTitlebarVisible);
        window.Visual.Update((w, _) => w.SetNativeTitlebarVisibility(true));
        Assert.True(window.PlatformWindow.NativeTitlebarVisible);
    }

    [Fact]
    public void TrafficLightPositionComesFromTheTitlebarOptionsAndSetTrafficLightPosition()
    {
        // Rust's TitlebarOptions::traffic_light_position seeds the macOS window's position, and
        // Window::set_traffic_light_position moves the buttons later (other platforms ignore both).
        var cx = new TestAppContext(0);
        var options = new WindowOptions { Titlebar = new TitlebarOptions("t", AppearsTransparent: true, TrafficLightPosition: new Point<Pixels>(14, 13)) };
        WindowHandle<Empty> handle = cx.RunUntil(cx.App.OpenWindow(options, (_, app) => app.New(() => new Empty())));
        var platformWindow = (TestWindow)cx.App.GetWindow(handle.Id)!.PlatformWindow;
        Assert.Equal(new Point<Pixels>(14, 13), platformWindow.TrafficLightPosition);
        cx.App.GetWindow(handle.Id)!.SetTrafficLightPosition(new Point<Pixels>(20, 9));
        Assert.Equal(new Point<Pixels>(20, 9), platformWindow.TrafficLightPosition);
    }

    // ---- 6. PathBuilder's default fill rule ---------------------------------------------------------

    [Fact]
    public void PathBuilderFillsEvenOddByDefaultLikeGpui()
    {
        // Rust: PathBuilder::default() and PathBuilder::fill() use FillOptions::default(), whose rule is EvenOdd;
        // strokes are outlined and filled non-zero whatever the rule.
        using var fill = PathBuilder.Fill();
        using var constructed = new PathBuilder();
        Assert.Equal(FillRule.EvenOdd, fill.FillRule);
        Assert.Equal(FillRule.EvenOdd, constructed.FillRule);
        Assert.Equal(FillRule.EvenOdd, new FillOptions().FillRule);
    }
}
