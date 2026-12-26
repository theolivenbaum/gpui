namespace Gpui.Tests;

/// <summary>
/// Core API added for the view_example and testing.rs ports: <see cref="IView"/>, <c>Context.OnFocus/OnBlur</c>,
/// <see cref="FocusHandle.DispatchAction"/>, <c>BackgroundSpawn</c>, <c>Entity.ReadWith</c>, and the test
/// support (<see cref="VisualTestContext"/>, shared dispatchers, <see cref="GpuiTest"/>).
/// </summary>
public class ViewAndTestSupportTests
{
    private sealed record Ping : IAction;

    private sealed class Text
    {
        public string Value = "";
    }

    /// <summary>An identity-keyed view, like the example's <c>Input</c>: keeps a counter in <c>UseState</c>.</summary>
    private sealed class KeyedView(Entity<Text> text, List<string> log) : IView
    {
        public EntityId? EntityId => text.EntityId;

        public IIntoElement Render(Window window, App cx)
        {
            Entity<Text> state = window.UseState<Text>(cx, (_, _) => new Text { Value = "state of " + text.Read(cx).Value });
            log.Add(state.Read(cx).Value + " sees " + text.Read(cx).Value);
            return Div().H(Px(10)).Child(text.Read(cx).Value);
        }
    }

    private sealed class Stateless(List<string> log) : IView
    {
        public EntityId? EntityId => null;

        public IIntoElement Render(Window window, App cx)
        {
            Entity<Text> state = window.UseState<Text>(cx, (_, _) => new Text { Value = "stateless" });
            log.Add(state.Read(cx).Value);
            return Div().H(Px(10));
        }
    }

    private sealed class Host : IRender<Host>
    {
        public required Entity<Text> A { get; init; }
        public required Entity<Text> B { get; init; }
        public List<string> Log { get; } = [];
        public int Renders;

        public IIntoElement Render(Window window, Context<Host> cx)
        {
            Renders++;
            return Div().Child(new KeyedView(A, Log)).Child(new KeyedView(B, Log)).Child(new Stateless(Log));
        }
    }

    private static (TestAppContext Cx, TestWindowHandle<Host> Window, Host Host) OpenHost()
    {
        var cx = new TestAppContext(0);
        Entity<Text> a = cx.New(() => new Text { Value = "a" });
        Entity<Text> b = cx.New(() => new Text { Value = "b" });
        TestWindowHandle<Host> window = cx.OpenWindow((_, app) => app.New(() => new Host { A = a, B = b }));
        return (cx, window, window.RootView.Read(cx));
    }

    [Fact]
    public void KeyedViewsGetTheirOwnElementIdSpace()
    {
        (_, _, Host host) = OpenHost();
        // Both views call UseState from the same line, but each is keyed by its own entity.
        Assert.Equal(["state of a sees a", "state of b sees b", "stateless"], host.Log);
    }

    [Fact]
    public void KeyedViewStateSurvivesFramesAndNotifyingItsEntityRedraws()
    {
        (TestAppContext cx, TestWindowHandle<Host> window, Host host) = OpenHost();
        host.Log.Clear();
        int drawsBefore = window.PlatformWindow.DrawCount;
        host.A.Update(cx, (t, tcx) =>
        {
            t.Value = "A";
            tcx.Notify();
        });
        cx.RunFrame();
        Assert.True(window.PlatformWindow.DrawCount > drawsBefore, "notifying the view's entity redraws its window");
        Assert.Contains("state of a sees A", host.Log);
        Assert.Contains("state of b sees b", host.Log);
    }

    [Fact]
    public void ViewElementIdIsItsEntity()
    {
        (TestAppContext cx, _, Host host) = OpenHost();
        // A keyed view's id is its entity; a stateless one has none of its own (it is scoped by its type name).
        ElementId? keyed = ((IIntoElement)new KeyedView(host.A, [])).IntoElement().Id;
        Assert.Equal(new ElementId(ElementIdKind.View, null, host.A.EntityId.Value), keyed);
        Assert.Null(((IIntoElement)new Stateless([])).IntoElement().Id);
        Assert.NotNull(cx);
    }

    /// <summary>Like the example's editor: observes the data entity its view is keyed on and notifies itself.</summary>
    private sealed class Mirror
    {
        public int Observed;
        public string Seen = "";
    }

    private sealed class MirrorView(Entity<Text> data) : IView
    {
        public EntityId? EntityId => data.EntityId;

        public IIntoElement Render(Window window, App cx)
        {
            Entity<Mirror> mirror = window.UseState<Mirror>(cx, (_, mcx) =>
            {
                mcx.Observe(data, (m, d, ocx) =>
                {
                    if (++m.Observed > 100)
                    {
                        throw new InvalidOperationException("notify cycle between the keyed state and the view's entity");
                    }
                    m.Seen = d.Read(ocx).Value;
                    ocx.Notify();
                }).Detach();
                return new Mirror();
            });
            return Div().H(Px(10)).Child(mirror.Read(cx).Seen);
        }
    }

    private sealed class MirrorHost(Entity<Text> data) : IRender<MirrorHost>
    {
        public IIntoElement Render(Window window, Context<MirrorHost> cx) => Div().Child(new MirrorView(data));
    }

    /// <summary>
    /// GPUI's <c>use_state</c> notifies the view being rendered when the state notifies. For a view keyed on a data
    /// entity (the example's string-backed <c>Input</c>) that notified the data entity itself, so state observing that
    /// entity looped forever (upstream GPUI hangs the same way). The port invalidates the view instead.
    /// </summary>
    [Fact]
    public void KeyedStateNotifyingDoesNotNotifyTheViewsDataEntity()
    {
        var cx = new TestAppContext(0);
        Entity<Text> data = cx.New(() => new Text { Value = "a" });
        TestWindowHandle<MirrorHost> window = cx.OpenWindow((_, app) => app.New(() => new MirrorHost(data)));
        data.Update(cx, (t, tcx) =>
        {
            t.Value = "b";
            tcx.Notify();
        });
        window.DrawIfDirty();
        Assert.Contains(window.Scene.MonochromeSprites.AsReadOnlySpan().ToArray(), _ => true);
        int drawsBefore = window.PlatformWindow.DrawCount;
        data.Update(cx, (t, tcx) =>
        {
            t.Value = "c";
            tcx.Notify();
        });
        cx.RunFrame();
        Assert.True(window.PlatformWindow.DrawCount > drawsBefore, "the keyed view re-renders when its state notifies");
    }

    private sealed class Focusable : IRender<Focusable>
    {
        public required FocusHandle Handle { get; init; }
        public List<string> Log { get; } = [];
        public Subscription? Focus;
        public Subscription? Blur;
        public int Pings;

        public IIntoElement Render(Window window, Context<Focusable> cx) =>
            Div().TrackFocus(Handle).Size(Px(20))
                .OnAction<Ping>((_, _, app) => cx.Entity.Update(app, (v, _) => v.Pings++));
    }

    [Fact]
    public void ContextOnFocusAndOnBlurCallTheEntity()
    {
        var cx = new TestAppContext(0);
        (Entity<Focusable> view, VisualTestContext vcx) = cx.AddWindowView<Focusable>((window, fcx) =>
        {
            var handle = fcx.FocusHandle();
            var v = new Focusable { Handle = handle };
            v.Focus = fcx.OnFocus(handle, window, (me, _, _) => me.Log.Add("focus"));
            v.Blur = fcx.OnBlur(handle, window, (me, _, _) => me.Log.Add("blur"));
            return v;
        });
        FocusHandle handle = view.Read(vcx).Handle;
        vcx.Update((window, _) => window.Focus(handle));
        vcx.RunFrame();
        Assert.Equal(["focus"], view.Read(vcx).Log);
        vcx.Update((window, _) => window.Blur());
        vcx.RunFrame();
        Assert.Equal(["focus", "blur"], view.Read(vcx).Log);

        view.Read(vcx).Focus!.Dispose();
        vcx.Update((window, _) => window.Focus(handle));
        vcx.RunFrame();
        Assert.Equal(["focus", "blur"], view.Read(vcx).Log);
    }

    [Fact]
    public void FocusHandleDispatchActionReachesItsElementWithoutFocus()
    {
        var cx = new TestAppContext(0);
        (Entity<Focusable> view, VisualTestContext vcx) = cx.AddWindowView<Focusable>((_, fcx) => new Focusable { Handle = fcx.FocusHandle() });
        FocusHandle handle = view.ReadWith(vcx, (v, _) => v.Handle);
        Assert.False(vcx.Update((window, _) => handle.IsFocused(window)));
        vcx.Update((window, app) => handle.DispatchAction(new Ping(), window, app));
        vcx.RunFrame();
        Assert.Equal(1, view.ReadWith(vcx, (v, _) => v.Pings));

        // A handle that wasn't rendered dispatches nothing.
        var unrendered = new FocusHandle();
        vcx.Update((window, app) => unrendered.DispatchAction(new Ping(), window, app));
        vcx.RunFrame();
        Assert.Equal(1, view.ReadWith(vcx, (v, _) => v.Pings));
    }

    [Fact]
    public void UpdateInRunsWithTheContextsWindow()
    {
        var cx = new TestAppContext(0);
        (Entity<Focusable> view, VisualTestContext vcx) = cx.AddWindowView<Focusable>((_, fcx) => new Focusable { Handle = fcx.FocusHandle() });
        WindowId seen = view.UpdateIn(vcx, (_, window, _) => window.Id);
        Assert.Equal(vcx.WindowId, seen);
        Assert.Equal(new Size<Pixels>(1920, 1080), vcx.Window.ViewportSize);
    }

    [Fact]
    public void BackgroundSpawnRunsOnTheBackgroundExecutor()
    {
        var cx = new TestAppContext(0);
        bool ran = false;
        Task task = cx.Update(app => app.BackgroundSpawn(() =>
        {
            ran = true;
            return Task.CompletedTask;
        }));
        Assert.False(ran);
        cx.RunUntil(task);
        Assert.True(ran);
        Assert.Equal(42, cx.RunUntil(cx.BackgroundSpawn(() => Task.FromResult(42))));
    }

    [Fact]
    public void AppsSharingADispatcherRunEachOthersTasks()
    {
        var a = new TestAppContext(0);
        TestAppContext b = a.NewApp();
        Assert.Same(a.Scheduler, b.Scheduler);
        Assert.NotSame(a.App, b.App);
        bool ran = false;
        _ = b.BackgroundSpawn(() =>
        {
            ran = true;
            return Task.CompletedTask;
        });
        a.RunUntilParked();
        Assert.True(ran);
    }

    [Fact]
    public void SeedsFollowTheRustRules()
    {
        Assert.Equal([0UL], GpuiTest.Seeds(1, [], null));
        Assert.Equal([0UL, 1, 2], GpuiTest.Seeds(3, [], null));
        Assert.Equal([7UL, 9], GpuiTest.Seeds(1, [7, 9], null));
        Assert.Equal([0UL, 1, 7], GpuiTest.Seeds(2, [7], null));
        Assert.Equal([5UL, 6], GpuiTest.Seeds(2, [7], 5));
        Assert.Equal([5UL], GpuiTest.Seeds(1, [7], 5));
    }

    [Fact]
    public void RunTestRunsEverySeedOnAFreshDispatcher()
    {
        var seen = new List<(ulong Seed, ulong DispatcherSeed)>();
        GpuiTest.RunTest(3, [], 0, (dispatcher, seed) => seen.Add((seed, dispatcher.Seed)));
        if (Environment.GetEnvironmentVariable("SEED") is null && Environment.GetEnvironmentVariable("ITERATIONS") is null)
        {
            Assert.Equal([(0UL, 0UL), (1, 1), (2, 2)], seen);
        }
    }

    [Fact]
    public void RunTestRetriesAndReportsTheFailingSeed()
    {
        int attempts = 0;
        GpuiTest.RunTest(1, [], 2, (_, _) =>
        {
            if (++attempts < 3)
            {
                throw new InvalidOperationException("flaky");
            }
        });
        Assert.Equal(3, attempts);

        bool failed = false;
        var error = Assert.Throws<InvalidOperationException>(() =>
            GpuiTest.RunTest(1, [11], 0, (_, _) => throw new InvalidOperationException("always"), () => failed = true));
        Assert.True(failed);
        Assert.Equal("always", error.Message);
        if (Environment.GetEnvironmentVariable("SEED") is null)
        {
            Assert.Equal(11UL, error.Data["SEED"]);
        }
    }

    [Fact]
    public void AsyncBodiesAwaitOnTheTestDispatcherAndTeardownQuits()
    {
        TestAppContext? captured = null;
        int ranOn = 0;
        GpuiTest.Run(async cx =>
        {
            captured = cx;
            await cx.ForegroundExecutor.Timer(TimeSpan.FromSeconds(5));
            await cx.BackgroundSpawn(() => Task.CompletedTask);
            ranOn = Environment.CurrentManagedThreadId;
            Assert.Equal(TimeSpan.FromSeconds(5), cx.Scheduler.Now);
        });
        Assert.Equal(Environment.CurrentManagedThreadId, ranOn);
        Assert.True(captured!.App.IsQuitting);
        Assert.True(captured.Platform.QuitRequested);
        Assert.Equal(nameof(AsyncBodiesAwaitOnTheTestDispatcherAndTeardownQuits), captured.TestFunctionName);
        Assert.False(captured.Scheduler.ParkingAllowed);
    }

    [Fact]
    public void ContextsOfOneTestShareTheDispatcherAndRandomIsSeeded()
    {
        var firsts = new List<int>();
        GpuiTest.Run((TestAppContext a, TestAppContext b, Random rng) =>
        {
            Assert.Same(a.Scheduler, b.Scheduler);
            Assert.NotSame(a.App, b.App);
            firsts.Add(rng.Next());
        }, iterations: 2);
        int expectedRuns = Environment.GetEnvironmentVariable("ITERATIONS") is { } it ? int.Parse(it, System.Globalization.CultureInfo.InvariantCulture) : 2;
        Assert.Equal(expectedRuns, firsts.Count);
        (IReadOnlyList<ulong> seeds, _) = GpuiTest.CalculateSeeds(2, []);
        Assert.Equal(GpuiTest.SeededRandom(seeds[0]).Next(), firsts[0]);
        if (firsts.Count == 2)
        {
            Assert.NotEqual(firsts[0], firsts[1]);
        }
    }
}
