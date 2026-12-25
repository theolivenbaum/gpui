namespace Gpui.Tests;

/// <summary>
/// The test harness itself: observation streams, window lookup, the app lifecycle and frame delivery (ports of the
/// tests in Rust's <c>app/test_context.rs</c>, <c>app/test_app_context_tests.rs</c> and <c>tests/test_context_ownership.rs</c>).
/// </summary>
public class TestContextTests
{
    private sealed class StreamEmitter : IEventEmitter<uint>;

    // ---- Observation streams (upstream acc8063, #888) ---------------------------------------------------------------

    [Fact]
    public void EntityStreamsUnsubscribeOnDispose() => GpuiTest.Run(cx =>
    {
        Entity<StreamEmitter> entity = cx.New(() => new StreamEmitter());
        cx.Notifications(entity).Dispose();
        cx.Events<StreamEmitter, uint>(entity).Dispose();
        Assert.Equal((0, 0, 0), cx.App.ListenerCounts(entity.EntityId));
    });

    [Fact]
    public void EntityStreamsUnsubscribeWhenConditionIsCancelled() => GpuiTest.Run(cx =>
    {
        Entity<StreamEmitter> entity = cx.New(() => new StreamEmitter());
        using var cancel = new CancellationTokenSource();
        Task condition = cx.Condition(entity, (_, _) => false, cancel.Token);
        cx.RunUntilParked();
        Assert.False(condition.IsCompleted);
        Assert.Equal((1, 0, 1), cx.App.ListenerCounts(entity.EntityId));
        cancel.Cancel();
        cx.RunUntilParked();
        Assert.True(condition.IsCanceled);
        Assert.Equal((0, 0, 0), cx.App.ListenerCounts(entity.EntityId));
    });

    [Fact]
    public void ConditionCompletesWhenThePredicateHolds() => GpuiTest.Run(cx =>
    {
        Entity<Counter> entity = cx.New(() => new Counter());
        Task condition = cx.Condition(entity, (counter, _) => counter.Value == 2);
        cx.RunUntilParked();
        entity.Update(cx, (counter, ecx) =>
        {
            counter.Value = 2;
            ecx.Notify();
        });
        cx.RunUntilParked();
        Assert.Null(condition.Exception);
        Assert.True(condition.IsCompletedSuccessfully);
        Assert.Equal((0, 0, 0), cx.App.ListenerCounts(entity.EntityId));
    });

    [Fact]
    public void EntityStreamsDoNotAccessTheEmitter() => GpuiTest.Run(cx =>
    {
        Entity<StreamEmitter> entity = cx.New(() => new StreamEmitter());
        using Observation<uint> events = cx.Events<StreamEmitter, uint>(entity);
        entity.Update(cx, (_, ecx) => ecx.Emit(1u));
        Assert.True(events.TryRead(out uint first));
        Assert.Equal(1u, first);
        Assert.False(events.TryRead(out _));
    });

    [Fact]
    public void EntityStreamsDrainOnRelease() => GpuiTest.Run(cx =>
    {
        (Observation<ValueTuple> notifications, Observation<uint> events) = SubscribeAndEmit(cx, quit: false);
        cx.App.CollectReleasedEntities();

        Assert.False(events.IsTerminated);
        Assert.True(notifications.TryRead(out _));
        Assert.False(notifications.TryRead(out _));
        Assert.True(notifications.IsTerminated);
        Assert.True(events.TryRead(out uint a));
        Assert.True(events.TryRead(out uint b));
        Assert.Equal((1u, 2u), (a, b));
        Assert.True(events.IsTerminated);
        Assert.False(events.WaitToReadAsync().Result);
    });

    [Fact]
    public void EntityStreamsDrainWhenTheAppQuits()
    {
        var cx = new TestAppContext(0);
        (Observation<ValueTuple> notifications, Observation<uint> events) = SubscribeAndEmit(cx, quit: true);
        Assert.True(notifications.TryRead(out _));
        Assert.True(notifications.IsTerminated);
        Assert.True(events.TryRead(out uint a));
        Assert.Equal(1u, a);
        Assert.True(events.IsTerminated);
    }

    // Keeps the entity out of the caller's frame so the GC can release it.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static (Observation<ValueTuple>, Observation<uint>) SubscribeAndEmit(TestAppContext cx, bool quit)
    {
        Entity<StreamEmitter> entity = cx.New(() => new StreamEmitter());
        Observation<ValueTuple> notifications = cx.Notifications(entity);
        Observation<uint> events = cx.Events<StreamEmitter, uint>(entity);
        entity.Update(cx, (_, ecx) =>
        {
            ecx.Notify();
            ecx.Emit(1u);
            if (!quit)
            {
                ecx.Emit(2u);
            }
        });
        if (quit)
        {
            cx.Quit();
            cx.RunUntilParked();
        }
        return (notifications, events);
    }

    // ---- Window lookup (upstream a923622, #893) ----------------------------------------------------------------------

    [Fact]
    public void WindowLookupWorksDuringAnUpdate() => GpuiTest.Run(cx =>
    {
        WindowHandle<EmptyView> window = cx.AddWindow<EmptyView>((_, _) => new EmptyView());
        VisualTestContext visual = VisualTestContext.FromWindow(window, cx);
        TestWindow? found = cx.App.UpdateWindow(window.Id, (_, _) => visual.PlatformWindow);
        Assert.Same(cx.Platform.Window(window), found);
    });

    [Fact]
    public void ClosedWindowDiagnosticIdentifiesTheWindow() => GpuiTest.Run(cx =>
    {
        VisualTestContext visual = cx.AddEmptyWindow();
        visual.Update((window, _) => window.Close());
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => visual.PlatformWindow);
        Assert.StartsWith("simulated test window not found: WindowId(", error.Message);
    });

    [Fact]
    public void ClosingAWindowReleasesItsRegistration() => GpuiTest.Run(cx =>
    {
        cx.App.QuitMode = QuitMode.Explicit;
        WindowHandle<EmptyView> window = cx.AddWindow<EmptyView>((_, _) => new EmptyView());
        TestWindow inspection = cx.Platform.Window(window)!;
        cx.App.UpdateWindow(window.Id, (w, _) =>
        {
            w.Close();
            return 0;
        });
        Assert.Null(cx.Platform.Window(window));
        Assert.DoesNotContain(inspection, cx.Platform.OpenWindows);
        Assert.True(inspection.IsClosed);
    });

    [Fact]
    public void ResizeFromThePlatformReachesTheWindow() => GpuiTest.Run(cx =>
    {
        VisualTestContext visual = cx.AddEmptyWindow();
        visual.PlatformWindow.SimulateResize(new Size<Pixels>(640, 480));
        Assert.Equal(new Size<Pixels>(640, 480), visual.Update((window, _) => window.ViewportSize));
    });

    // ---- App launch and scoped access (upstream eda90bc, #920) ------------------------------------------------------

    [Fact]
    public void DisplayChangeFlushesEffects() => GpuiTest.Run(cx =>
    {
        bool flushed = false;
        using Subscription subscription = cx.App.ObserveDisplays((_, app) => app.Defer(_ => flushed = true));
        cx.Platform.Displays = [new TestDisplay(), new TestDisplay { Id = new DisplayId(2) }];
        cx.Platform.SimulateDisplaysChanged();
        Assert.True(flushed);
    });

    [Fact]
    public void AsyncSubscribeFlushesEffects() => GpuiTest.Run(cx =>
    {
        Entity<StreamEmitter> source = cx.New(() => new StreamEmitter());
        using Subscription subscription = cx.App.AsyncApp.Update(app => app.Subscribe<StreamEmitter, uint>(source, (_, _, _) => { }));
        Assert.Equal(0, cx.App.PendingEffectCount);
    });

    [Fact]
    public void ApplicationLaunchFlushesTheLaunchCallbacksEffects()
    {
        var platform = new TestPlatform(new Scheduler.TestDispatcher(0));
        bool launched = false;
        ApplicationHandle handle = ApplicationHandle.Launch(platform, app => app.AccessibilityForceDisabled = true, app =>
        {
            Assert.True(app.AccessibilityForceDisabled);
            app.Defer(_ => launched = true);
        });
        Assert.True(launched);
        Assert.True(handle.Read(app => app.AccessibilityForceDisabled));
    }

    [Fact]
    public void EmbeddedUpdatesFlushAtTheOutermostScope()
    {
        ApplicationHandle handle = ApplicationHandle.Launch(new TestPlatform(new Scheduler.TestDispatcher(0)), null, _ => { });
        ApplicationHandle other = handle;
        bool flushed = false;
        handle.Update(app =>
        {
            ((IAppContext)app).UpdateApp(inner =>
            {
                inner.Defer(_ => flushed = true);
                return 0;
            });
            Assert.False(flushed);
            AppAccessException error = Assert.Throws<AppAccessException>(() =>
                other.OpenWindow<EmptyView>(new WindowOptions(), (_, _) => throw new InvalidOperationException("nested window creation should not run the builder")));
            Assert.Equal(AppAccessError.Borrowed, error.Error);
        });
        Assert.True(flushed);
        bool built = false;
        handle.OpenWindow(new WindowOptions(), (_, app) =>
        {
            built = true;
            return app.New(() => new EmptyView());
        });
        Assert.True(built);
    }

    private sealed class Setting : IGlobal
    {
        public int Value { get; init; }
    }

    [Fact]
    public void AppAccessReportsQuittingAndRelease()
    {
        ApplicationHandle handle = ApplicationHandle.Launch(new TestPlatform(new Scheduler.TestDispatcher(0)), null, app => app.SetGlobal(new Setting { Value = 7 }));
        AsyncApp async = handle.Read(app => app.AsyncApp);
        Assert.Equal(7, async.TryReadGlobal<Setting, int>((setting, _) => setting.Value));
        AppAccessError? duringQuit = null;
        handle.Update(app => app.OnQuit(_ => duringQuit = handle.TryUpdate(_ => 0, out int _, out AppAccessError error) ? null : error));
        handle.Update(app => app.Quit());
        Assert.Equal(AppAccessError.Quitting, duringQuit);
        Assert.False(async.TryUpdate(_ => 0, out int _, out AppAccessError afterQuit));
        Assert.Equal(AppAccessError.Released, afterQuit);
        Assert.Equal(0, async.TryReadGlobal<Setting, int>((setting, _) => setting.Value));
    }

    [Fact]
    public void WindowHandleReadsTheRootWithoutUpdating() => GpuiTest.Run(cx =>
    {
        WindowHandle<CounterView> window = cx.AddWindow<CounterView>((_, _) => new CounterView());
        window.Update(cx, (view, _, vcx) =>
        {
            view.Value = 3;
            vcx.Notify();
        });
        Assert.Equal(3, window.ReadWith(cx, (view, _) => view.Value));
        Assert.Equal(3, window.Entity(cx).Read(cx).Value);
    });

    private sealed class CounterView : IRender<CounterView>
    {
        public int Value;

        public IIntoElement Render(Window window, Context<CounterView> cx) => Div();
    }

    // ---- Embedded test lifecycle (upstream e1e207f, #921) ------------------------------------------------------------

    [Fact]
    public void QuitIsAPlatformRequest() => GpuiTest.Run(cx =>
    {
        for (int pass = 0; pass < 2; pass++)
        {
            bool viaPlatform = pass == 1;
            TestAppContext other = cx.NewApp();
            bool completed = false;
            other.App.OnQuit(_ => completed = true);
            if (viaPlatform)
            {
                other.Platform.Quit();
            }
            else
            {
                other.Quit();
            }
            Assert.False(completed);
            other.RunUntilParked();
            Assert.True(completed);
            Assert.True(other.App.IsQuitting);
        }
    });

    [Fact]
    public void TestContextSharesTheApplicationTextSystem() => GpuiTest.Run(cx =>
        Assert.Same(cx.TextSystem, cx.ApplicationHandle.Read(app => app.TextSystem)));

    [Fact]
    public void TestAppsQuitOnlyWhenAsked() => GpuiTest.Run(cx =>
    {
        VisualTestContext visual = cx.AddEmptyWindow();
        visual.Update((window, _) => window.Close());
        cx.RunUntilParked();
        Assert.Empty(cx.App.Windows);
        Assert.False(cx.App.IsQuitting);
        Assert.False(cx.Platform.QuitRequested);
    });

    // ---- Test sessions on the scheduler (upstream 6aa42c9, #922) -----------------------------------------------------

    [Fact]
    public void EachAppGetsItsOwnSessionOnTheSharedScheduler() => GpuiTest.Run(cx =>
    {
        TestAppContext peer = cx.NewApp();
        TestAppContext joined = TestAppContext.Builder().WithScheduler(cx.Scheduler).Build();
        Assert.Same(cx.Scheduler, peer.Scheduler);
        Assert.Same(cx.Scheduler, joined.Scheduler);
        Assert.Equal(3, new[] { cx.ForegroundExecutor.Session, peer.ForegroundExecutor.Session, joined.ForegroundExecutor.Session }.Distinct().Count());
        Assert.Equal(cx.TestFunctionName, peer.TestFunctionName);
        Assert.IsType<TestTextSystem>(peer.Platform.TextSystem);
    });

    [Fact]
    public void BuilderSeedsAndTextSystems()
    {
        TestAppContext seeded = TestAppContext.Builder().WithScheduler(new Scheduler.TestDispatcher(1)).WithSeed(42).Build();
        Assert.Equal(42UL, seeded.Scheduler.Seed);
        var textSystem = new TestTextSystem();
        TestAppContext custom = seeded.NewAppBuilder().WithTextSystem(textSystem).Build();
        Assert.Same(seeded.Scheduler, custom.Scheduler);
        Assert.Same(textSystem, custom.Platform.TextSystem);
        var assets = new FileSystemAssetSource("/nonexistent");
        Assert.Same(assets, TestAppContext.Builder().WithAssets(assets).Build().AssetSource());
    }

    // ---- One test context for standalone and headless tests (upstream 4abea03, #925) -------------------------------

    [Fact]
    public void SimulateInputTypesLiteralCharacters() => GpuiTest.Run(cx =>
    {
        VisualTestContext visual = cx.AddEmptyWindow();
        var keys = new List<Keystroke>();
        using Subscription observer = cx.App.ObserveKeystrokes((e, _, _) => keys.Add(e.Keystroke));
        visual.SimulateInput("A -é");
        Assert.Equal(["A", " ", "-", "é"], keys.Select(k => k.Key));
        Assert.All(keys, k => Assert.Equal(k.Key, k.KeyChar));
        Assert.All(keys, k => Assert.Equal(Modifiers.None, k.Modifiers));
    });

    [Fact]
    public void KeystrokeHelpersDrainTasksAfterTheSequence() => GpuiTest.Run(cx =>
    {
        VisualTestContext visual = cx.AddEmptyWindow();
        var log = new List<string>();
        using Subscription observer = cx.App.ObserveKeystrokes((e, window, app) =>
        {
            log.Add("key " + e.Keystroke.Key);
            _ = app.ForegroundExecutor.Spawn(() =>
            {
                log.Add("task " + e.Keystroke.Key);
                return Task.CompletedTask;
            });
        });
        visual.SimulateKeystrokes("a b");
        Assert.Equal(["key a", "key b", "task a", "task b"], log);
    });

    [Fact]
    public void RendererFactoryBacksScreenshots() => GpuiTest.Run(cx =>
    {
        int renderers = 0;
        TestAppContext app = cx.NewAppBuilder().WithRendererFactory(() =>
        {
            renderers++;
            return new TestWindowRenderer(new TestAtlas(), (_, size) => new BgraImage(size, new byte[size.Width.Value * size.Height.Value * 4]));
        }).Build();
        WindowHandle<CounterView> window = app.OpenHeadlessWindow(new Size<Pixels>(40, 30), (_, a) => a.New(() => new CounterView()));
        Assert.Equal(1, renderers);
        BgraImage image = app.CaptureScreenshot(window.Id);
        Assert.Equal(new Size<DevicePixels>(40, 30), image.Size);
        Assert.Throws<NotSupportedException>(() => cx.CaptureScreenshot(cx.AddWindow<CounterView>((_, _) => new CounterView()).Id));
    });

    [Fact]
    public void OpenWindowUsesTheRequestedSize() => GpuiTest.Run(cx =>
    {
        WindowHandle<CounterView> window = cx.OpenWindow<CounterView>(new Size<Pixels>(320, 200), (_, _) => new CounterView());
        var visual = VisualTestContext.FromWindow(window, cx);
        Assert.Equal(new Size<Pixels>(320, 200), visual.Update((w, _) => w.ViewportSize));
        visual.SimulateResize(new Size<Pixels>(100, 50));
        Assert.Equal(new Size<Pixels>(100, 50), visual.Update((w, _) => w.ViewportSize));
        Assert.True(visual.SimulateClose());
        Assert.NotNull(cx.Platform.Window(window));
    });

    // ---- Simulated display ticks are separate from task draining (upstream 31cacde, #926) -------------------------

    [Fact]
    public void UpdatesScheduleFramesAndRunFrameDeliversThem() => GpuiTest.Run(cx =>
    {
        WindowHandle<CounterView> window = cx.AddWindow<CounterView>((_, _) => new CounterView());
        TestWindow platform = cx.Platform.ExpectWindow(window.Id);
        Assert.Equal(1, platform.DrawCount); // opening draws the root
        Assert.False(cx.RunFrame());

        window.Update(cx, (_, _, vcx) => vcx.Notify());
        Assert.Equal(1, platform.DrawCount);
        Assert.True(platform.FrameScheduled);
        Assert.True(cx.RunFrame());
        Assert.Equal(2, platform.DrawCount);
        Assert.False(platform.FrameScheduled);
        Assert.False(cx.RunFrame());
    });

    [Fact]
    public void RunFrameDoesNotDrainTasksButRunUntilParkedWithFrameDoes() => GpuiTest.Run(cx =>
    {
        WindowHandle<CounterView> window = cx.AddWindow<CounterView>((_, _) => new CounterView());
        TestWindow platform = cx.Platform.ExpectWindow(window.Id);
        bool ran = false;
        _ = cx.ForegroundExecutor.Spawn(() =>
        {
            ran = true;
            window.Update(cx, (_, _, vcx) => vcx.Notify());
            return Task.CompletedTask;
        });
        Assert.False(cx.RunFrame());
        Assert.False(ran);
        cx.RunUntilParkedWithFrame();
        Assert.True(ran);
        Assert.Equal(2, platform.DrawCount);
    });

    [Fact]
    public void SimulatedInputDeliversThePendingFrameFirst() => GpuiTest.Run(cx =>
    {
        WindowHandle<CounterView> window = cx.AddWindow<CounterView>((_, _) => new CounterView());
        var visual = VisualTestContext.FromWindow(window, cx);
        window.Update(cx, (_, _, vcx) => vcx.Notify());
        visual.SimulateMouseMove(new Point<Pixels>(5, 5));
        Assert.Equal(2, visual.PlatformWindow.DrawCount);
    });

    [Fact]
    public void AfterEveryUpdateIsAnOptInPortExtension() => GpuiTest.Run(cx =>
    {
        Assert.Equal(TestFrameDelivery.Scheduled, cx.FrameDelivery);
        cx.FrameDelivery = TestFrameDelivery.AfterEveryUpdate;
        WindowHandle<CounterView> window = cx.AddWindow<CounterView>((_, _) => new CounterView());
        window.Update(cx, (_, _, vcx) => vcx.Notify());
        Assert.Equal(2, cx.Platform.ExpectWindow(window.Id).DrawCount);
    });

    // ---- Lifecycle coverage (upstream 204a8c3, #931) -----------------------------------------------------------------

    private static readonly ulong[] s_shutdownSeeds = [0, 3085];

    [Fact]
    public void TestTeardownRunsShutdownForEverySeed()
    {
        int shutdowns = 0;
        GpuiTest.Run(cx => cx.App.OnQuit(_ => shutdowns++), seeds: s_shutdownSeeds);
        Assert.Equal(2, shutdowns);
    }

    [Fact]
    public void AsyncContextInsertsEntitiesAfterItsWindowCloses() => GpuiTest.Run(async cx =>
    {
        VisualTestContext visual = cx.AddEmptyWindow();
        AsyncApp async = cx.App.AsyncApp;
        visual.Update((window, _) => window.Close());
        cx.RunUntilParked();
        Entity<Counter> counter = async.New<Counter>(_ => new Counter { Value = 5 });
        int observed = 0;
        using Subscription subscription = async.Update(app => app.Observe(counter, (_, _) => observed++));
        async.Update(counter, (_, ccx) => ccx.Notify());
        await Task.Yield();
        Assert.Equal(5, async.Update(app => counter.Read(app).Value));
        Assert.Equal(1, observed);
    });

    // ---- Shared visual context ownership and sibling shutdown (upstream 3a887c8, #938) --------------------------------

    [Fact]
    public void VisualContextsShareTheAppWithoutTheirParentContext() => GpuiTest.Run(cx =>
    {
        (Entity<EmptyView> root, VisualTestContext first, VisualTestContext second) = OpenTwoWindows(cx.NewApp());
        WindowHandle<EmptyView> window = new(first.WindowId);
        // Root reads work during an update of either window: the port's lookups don't take the window out of the app.
        first.Update((_, app) => Assert.Equal(root, window.RootView(app)));
        second.Update((_, app) => Assert.Equal(root, window.RootView(app)));
        Assert.Same(first.App, second.App);
    });

    // The parent TestAppContext isn't kept by the caller: the visual contexts own the app.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static (Entity<EmptyView>, VisualTestContext, VisualTestContext) OpenTwoWindows(TestAppContext app)
    {
        (Entity<EmptyView> root, VisualTestContext first) = app.AddWindowView<EmptyView>((_, _) => new EmptyView());
        return (root, first, app.AddEmptyWindow());
    }

    [Fact]
    public void DroppingASiblingContextDoesNotRequestQuit() => GpuiTest.Run(cx =>
    {
        ApplicationHandle handle = SiblingHandle(cx, out Func<bool> quit);
        cx.RunUntilParked();
        Assert.False(quit());
        handle.Update(app => app.Quit());
        cx.RunUntilParked();
        Assert.True(quit());
    });

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static ApplicationHandle SiblingHandle(TestAppContext cx, out Func<bool> quit)
    {
        TestAppContext sibling = cx.NewApp();
        bool quitRan = false;
        sibling.App.OnQuit(_ => quitRan = true);
        quit = () => quitRan;
        return sibling.ApplicationHandle;
    }

    // ---- TestWindow matches the native window cases (upstream f5fe999, #957) ----------------------------------------

    [Fact]
    public void AppRequestedResizeNotifiesFromTheForegroundExecutor() => GpuiTest.Run(cx =>
    {
        VisualTestContext visual = cx.AddEmptyWindow();
        int boundsChanges = 0;
        using Subscription subscription = visual.Update((window, _) => window.ObserveWindowBounds((_, _) => boundsChanges++));
        visual.Update((window, _) =>
        {
            window.Resize(new Size<Pixels>(300, 200));
            Assert.Equal(0, boundsChanges);
        });
        Assert.Equal(new Size<Pixels>(300, 200), visual.PlatformWindow.Bounds.Size);
        cx.RunUntilParked();
        Assert.Equal(1, boundsChanges);
        Assert.Equal(new Size<Pixels>(300, 200), visual.Update((window, _) => window.ViewportSize));

        visual.Update((window, _) => window.SetBounds(new Bounds<Pixels>(new Point<Pixels>(40, 50), new Size<Pixels>(300, 200))));
        cx.RunUntilParked();
        Assert.Equal(2, boundsChanges);
    });

    // ---- Simulated window hover and key releases (upstream 0eaaee3, #961) ----------------------------------------

    [Fact]
    public void TheFirstMouseMoveHoversTheWindowAndAnExitLeavesIt() => GpuiTest.Run(cx =>
    {
        VisualTestContext visual = cx.AddEmptyWindow();
        int hoverChanges = 0;
        visual.PlatformWindow.Callbacks.HoverStatusChange += _ => hoverChanges++;
        visual.SimulateClick(new Point<Pixels>(5, 5));
        visual.SimulateScroll(new Point<Pixels>(5, 5), new Point<Pixels>(0, 10));
        Assert.False(visual.Window.IsHovered);
        visual.SimulateMouseMove(new Point<Pixels>(5, 5));
        visual.SimulateMouseMove(new Point<Pixels>(6, 6));
        Assert.True(visual.Window.IsHovered);
        visual.SimulateEvent(new MouseExitEvent(new Point<Pixels>(-1, -1), null, Modifiers.None));
        Assert.False(visual.Window.IsHovered);
        Assert.Equal(2, hoverChanges);
    });

    [Fact]
    public void KeystrokesPressAndReleaseEachKey() => GpuiTest.Run(cx =>
    {
        VisualTestContext visual = cx.AddEmptyWindow();
        var events = new List<string>();
        visual.PlatformWindow.Callbacks.Input += input =>
        {
            events.Add(input switch
            {
                KeyDownEvent down => "down " + down.Keystroke.Key,
                KeyUpEvent up => "up " + up.Keystroke.Key,
                _ => input.GetType().Name,
            });
            return new DispatchEventResult(true, false);
        };
        visual.SimulateKeystrokes("enter space");
        Assert.Equal(["down enter", "up enter", "down space", "up space"], events);
    });

    // ---- TestPlatform tracks input, placement and credentials (upstream 4292f0c, #963) -----------------------------

    [Fact]
    public void TestWindowRemembersPointerModifiersAndCapslock() => GpuiTest.Run(cx =>
    {
        VisualTestContext visual = cx.AddEmptyWindow();
        visual.SimulateMouseMove(new Point<Pixels>(30, 40), null, Modifiers.Shift);
        visual.SimulateResize(new Size<Pixels>(500, 400));
        Assert.Equal(new Point<Pixels>(30, 40), visual.PlatformWindow.MousePosition);
        Assert.Equal(Modifiers.Shift, visual.PlatformWindow.Modifiers);
        visual.SimulateCapslockChange(true);
        Assert.True(visual.PlatformWindow.Capslock.On);
        Assert.Equal(new Point<Pixels>(30, 40), visual.PlatformWindow.MousePosition);
    });

    [Fact]
    public void TestWindowTracksMaximizedAndFullscreenState() => GpuiTest.Run(cx =>
    {
        var bounds = new Bounds<Pixels>(default, new Size<Pixels>(400, 300));
        WindowHandle<EmptyView> window = cx.ApplicationHandle.OpenWindow(new WindowOptions { WindowBounds = WindowBounds.Maximized(bounds) }, (_, app) => app.New(() => new EmptyView()));
        TestWindow platform = cx.Platform.ExpectWindow(window.Id);
        Assert.Equal(WindowBoundsKind.Maximized, platform.WindowBounds.Kind);
        platform.SetBounds(new Bounds<Pixels>(default, new Size<Pixels>(10, 10)), null);
        Assert.Equal(bounds, platform.Bounds); // ignored while maximized
        cx.App.UpdateWindow(window.Id, (w, _) =>
        {
            w.Zoom();
            w.Minimize();
            w.ToggleFullscreen();
            return 0;
        });
        Assert.False(platform.IsMaximized);
        Assert.Equal(WindowBoundsKind.Fullscreen, platform.WindowBounds.Kind);
        Assert.Equal(1, platform.MinimizeCount);
    });

    [Fact]
    public void TestPlatformKeepsCredentialsPerKey() => GpuiTest.Run(async cx =>
    {
        await cx.Platform.WriteCredentials("https://a", "ann", [1, 2]);
        Credentials? read = await cx.Platform.ReadCredentials("https://a");
        Assert.Equal("ann", read?.Username);
        Assert.Equal([1, 2], read?.Password);
        Assert.Null(await cx.Platform.ReadCredentials("https://b"));
        await cx.Platform.DeleteCredentials("https://a");
        Assert.Null(await cx.Platform.ReadCredentials("https://a"));
    });

    // ---- The test context drives the scheduler (upstream 2769a90, #995) ----------------------------------------

    [Fact]
    public void TickRunsOneTaskAndAdvanceClockFiresTimers() => GpuiTest.Run(cx =>
    {
        var log = new List<int>();
        _ = cx.ForegroundExecutor.Spawn(async () =>
        {
            log.Add(1);
            await cx.ForegroundExecutor.Timer(TimeSpan.FromSeconds(1));
            log.Add(2);
        });
        Assert.True(cx.Tick());
        Assert.Equal([1], log);
        Assert.False(cx.Tick());
        cx.AdvanceClock(TimeSpan.FromSeconds(1));
        Assert.Equal([1, 2], log);
    });

    private sealed class Counter
    {
        public int Value;
    }
}
