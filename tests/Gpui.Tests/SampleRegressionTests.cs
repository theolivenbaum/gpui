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
        window.Visual.RunUntilParked();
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
        window.Visual.RunUntilParked();
        Assert.True(window.RootView.ReadWith(cx, (v, _) => v.Finished));
        Assert.Equal(0, window.RootView.ReadWith(cx, (v, _) => v.ChunksDone));
    }
}
