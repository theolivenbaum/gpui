using Gpui.Scheduler;

namespace Gpui.Testing;

/// <summary>
/// Drives an <see cref="App"/> on a <see cref="TestPlatform"/> for tests, like Rust's
/// <c>TestAppContext</c>: deterministic scheduling (seed from <c>SEED</c>), virtual time,
/// synchronous redraws and simulated input. It is an app context, so entity APIs take it directly
/// (<c>counter.Update(cx, ...)</c>, <c>counter.ReadWith(cx, ...)</c>, <c>cx.New(...)</c>); every update
/// flushes effects (and draws dirty windows) when it returns.
/// </summary>
/// <remarks>
/// Several contexts can share one <see cref="TestDispatcher"/> (<see cref="NewApp"/>, or
/// <see cref="GpuiTest"/> with several context parameters) to test distributed code: running any of them
/// until parked runs every app's tasks, interleaved by the dispatcher's seed.
/// </remarks>
public sealed class TestAppContext : AppContextBase
{

    public TestAppContext(ulong? seed = null, IPlatformTextSystem? textSystem = null)
        : this(seed is { } s ? new TestDispatcher(s) : TestDispatcher.FromEnvironment(), textSystem)
    {
    }

    /// <summary>Builds an app on <paramref name="dispatcher"/>, which other apps may share (Rust's <c>TestAppContext::build</c>).</summary>
    /// <remarks>
    /// The app is launched through the embedded lifecycle (<see cref="ApplicationHandle.Launch"/>, Rust's
    /// <c>run_embedded</c>) with <see cref="QuitMode.Explicit"/>, as Rust's test apps are: closing the last window
    /// doesn't quit it.
    /// </remarks>
    public TestAppContext(TestDispatcher dispatcher, IPlatformTextSystem? textSystem = null, string? testFunctionName = null)
    {
        Scheduler = dispatcher;
        Platform = new TestPlatform(dispatcher, textSystem);
        ApplicationHandle = ApplicationHandle.Launch(Platform, app => app.QuitMode = QuitMode.Explicit, static _ => { });
        App = ApplicationHandle.Core;
        // The platform hands a quit request to the app on the foreground executor (Rust's TestPlatform quit callback).
        Platform.QuitRequestHandler = () => App.ForegroundExecutorCore.Spawn(() =>
        {
            if (!App.IsQuitting)
            {
                App.Updating(App.Quit);
            }
            return Task.CompletedTask;
        });
        TestFunctionName = testFunctionName;
    }

    /// <summary>The embedded application this context drives (Rust's <c>application_handle</c>).</summary>
    public ApplicationHandle ApplicationHandle { get; }

    internal override App Core => App;

    /// <summary>Configures a standalone app; the seed defaults to <c>SEED</c> or zero (Rust's <c>builder</c>).</summary>
    public static TestAppBuilder Builder() => new(null, null);

    /// <summary>A standalone app for tests with one client (Rust's <c>single</c>): seed from <c>SEED</c>, default zero.</summary>
    public static TestAppContext Single() => Builder().Build();

    /// <summary>The app <see cref="GpuiTest"/> gives a test body (Rust's hidden <c>for_test</c>).</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static TestAppContext ForTest(TestDispatcher scheduler, string name) => new(scheduler, null, name);

    /// <summary>Configures another app on this scheduler, with the default text system and assets (Rust's <c>new_app_builder</c>).</summary>
    public TestAppBuilder NewAppBuilder() => new(Scheduler, TestFunctionName);

    /// <summary>
    /// The deterministic scheduler shared by this app and its peers (Rust's <c>scheduler</c>): pass it to dependencies so
    /// they share the clock and task queue, or to <see cref="TestAppBuilder.WithScheduler"/> for another app.
    /// </summary>
    public TestDispatcher Scheduler { get; }

    /// <inheritdoc cref="Scheduler"/>
    [Obsolete("Renamed upstream (gpui 6aa42c9): use cx.Scheduler.")]
    public TestDispatcher Dispatcher => Scheduler;

    public new TestPlatform Platform { get; }

    public App App { get; }

    /// <summary>The name of the running test, when run through <see cref="GpuiTest"/>.</summary>
    public string? TestFunctionName { get; }

    /// <summary>The background executor (Rust's <c>executor()</c>), e.g. for <c>cx.Executor.AllowParking()</c>.</summary>
    public BackgroundExecutor Executor => BackgroundExecutor;

    /// <summary>Runs blocking work through the background executor (Rust's <c>TestAppContext::spawn_blocking</c>).</summary>
    public Task<T> SpawnBlocking<T>(Func<T> work, CancellationToken cancellation = default) =>
        Executor.SpawnBlocking(work, cancellation);

    /// <summary>
    /// Another app in a fresh foreground session on the same scheduler, so their tasks interleave (Rust's
    /// <c>new_app</c>). Like Rust's, it starts with the default text system and assets; use
    /// <see cref="NewAppBuilder"/> to configure it.
    /// </summary>
    public TestAppContext NewApp() => NewAppBuilder().Build();

    public void Update(Action<App> update) => App.Updating(() => update(App));

    public TResult Update<TResult>(Func<App, TResult> update) => App.Updating(() => update(App));

    /// <summary>Reads app state without starting an update (Rust's <c>read</c>).</summary>
    public TResult Read<TResult>(Func<App, TResult> read) => read(App);

    /// <summary>Reads an entity (Rust's <c>read_entity</c>).</summary>
    public TResult ReadEntity<T, TResult>(Entity<T> entity, Func<T, App, TResult> read) where T : class =>
        entity.ReadWith(this, read);

    /// <summary>Reads an entity, e.g. to assert on it (Rust's <c>read_entity</c> returning <c>()</c>).</summary>
    public void ReadEntity<T>(Entity<T> entity, Action<T, App> read) where T : class => read(entity.Read(this), App);

    /// <summary>
    /// A stream with an item each time <paramref name="entity"/> calls <c>cx.Notify()</c> (Rust's <c>notifications</c>).
    /// It drains and ends when the entity is released or the app quits. Disposing it unsubscribes.
    /// </summary>
    public Observation<ValueTuple> Notifications<T>(Entity<T> entity) where T : class
    {
        var observation = new Observation<ValueTuple>();
        WatchLifetime(entity.EntityId, observation);
        observation.Own(App.ObserveCore(entity.EntityId, _ =>
        {
            observation.Push(default);
            return true;
        }));
        return observation;
    }

    /// <summary>
    /// A stream of the <typeparamref name="TEvent"/>s <paramref name="entity"/> emits (Rust's <c>events</c>). It drains
    /// and ends when the entity is released or the app quits. Disposing it unsubscribes. Subscribing doesn't access the
    /// emitter.
    /// </summary>
    public Observation<TEvent> Events<T, TEvent>(Entity<T> entity) where T : class, IEventEmitter<TEvent>
    {
        var observation = new Observation<TEvent>();
        WatchLifetime(entity.EntityId, observation);
        observation.Own(App.SubscribeCore(entity.EntityId, typeof(TEvent), (evt, _) =>
        {
            observation.Push((TEvent)evt);
            return true;
        }));
        return observation;
    }

    private void WatchLifetime<TItem>(EntityId entity, Observation<TItem> observation)
    {
        observation.Own(App.ObserveReleaseCore(entity, (_, _) => observation.Complete()));
        App.OnQuit(_ => observation.Complete());
    }

    /// <summary>
    /// Waits until <paramref name="predicate"/> holds for <paramref name="entity"/>, checking it now and after each
    /// notification (Rust's <c>condition</c>). Fails if the entity is released, or after 3 s of virtual time.
    /// Cancelling the wait removes its observer.
    /// </summary>
    public Task Condition<T>(Entity<T> entity, Func<T, Context<T>, bool> predicate, CancellationToken cancellation = default)
        where T : class =>
        // Polled on the foreground executor, like the Rust future, so its awaits resume there in dispatcher order.
        ForegroundExecutor.Spawn(async () =>
        {
            using Observation<ValueTuple> notifications = Notifications(entity);
            Task timeout = Executor.Timer(TimeSpan.FromSeconds(3)).AsTask();
            while (!entity.Update(this, predicate))
            {
                Task<bool> next = notifications.WaitToReadAsync(cancellation);
                if (await Task.WhenAny(next, timeout) == timeout)
                {
                    throw new TimeoutException("condition timed out");
                }
                if (!await next)
                {
                    throw new InvalidOperationException("entity dropped");
                }
                while (notifications.TryRead(out _))
                {
                }
            }
        });

    /// <summary>Drains ready tasks, without delivering display ticks or advancing time (Rust's <c>run_until_parked</c>).</summary>
    public void RunUntilParked() => Scheduler.RunUntilParked();

    /// <summary>
    /// Delivers one display tick to each window of this app with a scheduled frame (Rust's <c>run_frame</c>). Returns
    /// whether any tick was delivered. It doesn't run queued tasks or advance time; follow-up frames wait for another
    /// tick. For one window use <see cref="TestWindow.SimulateScheduledFrame"/>.
    /// </summary>
    public bool RunFrame() => Platform.DispatchPendingFrames();

    /// <summary>Drains ready tasks, delivers one display tick, then drains the tasks it started (Rust's <c>run_until_parked_with_frame</c>).</summary>
    public void RunUntilParkedWithFrame()
    {
        RunUntilParked();
        if (RunFrame())
        {
            RunUntilParked();
        }
    }

    /// <summary>
    /// When simulated windows draw (port-only setting). <see cref="TestFrameDelivery.Scheduled"/>, the default as in
    /// Rust, draws only when a display tick is delivered (<see cref="RunFrame"/>, input helpers, opening a window).
    /// </summary>
    public TestFrameDelivery FrameDelivery
    {
        get => App.DrawDirtyWindowsOnFlush ? TestFrameDelivery.AfterEveryUpdate : TestFrameDelivery.Scheduled;
        set => App.DrawDirtyWindowsOnFlush = value switch
        {
            TestFrameDelivery.Scheduled => false,
            TestFrameDelivery.AfterEveryUpdate => true,
        };
    }

    /// <summary>Advances virtual time, running tasks as their timers expire (Rust's <c>advance_clock</c>).</summary>
    public void AdvanceClock(TimeSpan duration) => Scheduler.AdvanceClock(duration);

    /// <summary>Runs one task; returns whether there was work to do (Rust's <c>tick</c>).</summary>
    public bool Tick() => Scheduler.Tick();

    public T RunUntil<T>(Task<T> task) => Scheduler.RunUntil(task);

    public void RunUntil(Task task) => Scheduler.RunUntil(task);

    /// <summary>Registers cleanup to run when the app quits.</summary>
    [Obsolete("TestAppContext.OnQuit was removed upstream (gpui e1e207f): register app shutdown work with cx.App.OnQuit, and release test resources with using/finally.")]
    public void OnQuit(Action callback) => App.OnQuit(_ => callback());

    /// <summary>
    /// Requests shutdown through the platform, as a user quitting would (Rust's <c>quit</c>): the app runs its quit
    /// handlers on the foreground executor, so call <see cref="RunUntilParked"/> outside an update to process the request.
    /// <see cref="GpuiTest"/> does both at teardown.
    /// </summary>
    public void Quit() => Platform.Quit();

    /// <summary>Opens a window and draws its first frame.</summary>
    public TestWindowHandle<TView> OpenWindow<TView>(Func<Window, App, Entity<TView>> build, Size<Pixels>? size = null)
        where TView : class, IRender<TView>
    {
        var options = new WindowOptions
        {
            WindowBounds = WindowBounds.Windowed(new Bounds<Pixels>(default, size ?? new Size<Pixels>(800, 600))),
        };
        WindowHandle<TView> handle = RunUntil(App.OpenWindow(options, build));
        Window window = App.GetWindow(handle.Id)!;
        if (window.IsDirty)
        {
            window.Draw();
        }
        return new TestWindowHandle<TView>(this, handle, window, (TestWindow)window.PlatformWindow);
    }

    /// <summary>
    /// Opens a window as large as the test display with a root view built by <paramref name="build"/>
    /// (Rust's <c>add_window</c>).
    /// </summary>
    public WindowHandle<TView> AddWindow<TView>(Func<Window, Context<TView>, TView> build) where TView : class, IRender<TView>
    {
        var options = new WindowOptions { WindowBounds = WindowBounds.Windowed(Platform.Displays[0].Bounds) };
        return RunUntil(App.OpenWindow(options, (window, app) => app.New<TView>(vcx => build(window, vcx))));
    }

    /// <summary>
    /// Opens a window as large as the test display and returns its root view and a
    /// <see cref="VisualTestContext"/> for it (Rust's <c>add_window_view</c>).
    /// </summary>
    public (Entity<TView> View, VisualTestContext Cx) AddWindowView<TView>(Func<Window, Context<TView>, TView> build)
        where TView : class, IRender<TView>
    {
        WindowHandle<TView> handle = AddWindow(build);
        Entity<TView> view = handle.RootView(App);
        // As in Rust since 31cacde, this neither drains tasks nor delivers a frame: opening drew the root.
        return (view, VisualTestContext.FromWindow(handle, this));
    }

    /// <summary>Opens a window that renders nothing and returns a <see cref="VisualTestContext"/> for it (Rust's <c>add_empty_window</c>).</summary>
    public VisualTestContext AddEmptyWindow() => AddWindowView<EmptyView>((_, _) => new EmptyView()).Cx;

    /// <summary>
    /// Types a whitespace-separated sequence of keystrokes into <paramref name="window"/>, then runs until parked
    /// (Rust's <c>TestAppContext::simulate_keystrokes</c>).
    /// </summary>
    public void SimulateKeystrokes(WindowId window, string keystrokes)
    {
        foreach (string source in keystrokes.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            DispatchKeystroke(window, Keystroke.Parse(source));
        }
        RunUntilParked();
    }

    /// <summary>Types literal <paramref name="text"/> into <paramref name="window"/>, then runs until parked (Rust's <c>simulate_input</c>).</summary>
    public void SimulateInput(WindowId window, string text)
    {
        foreach (Keystroke keystroke in TestInput.Text(text))
        {
            DispatchKeystroke(window, keystroke);
        }
        RunUntilParked();
    }

    /// <summary>
    /// Presses and releases a key without running queued tasks (Rust's <c>dispatch_keystroke</c>). The press may close
    /// the window, leaving nothing to receive the release. To hold a key, send a <see cref="KeyDownEvent"/> with
    /// <see cref="VisualTestContext.SimulateEvent"/>.
    /// </summary>
    public void DispatchKeystroke(WindowId window, Keystroke keystroke)
    {
        // Key dispatch resolves the focused handler from the last frame, so a dirty window is redrawn first (Rust's
        // dispatch_key_event calls draw_if_dirty).
        if (App.GetWindow(window) is { } target)
        {
            App.Updating(() => DrawIfDirty(target));
        }
        Platform.ExpectWindow(window).SimulateInput(new KeyDownEvent(keystroke));
        Platform.Window(window)?.SimulateInput(new KeyUpEvent(keystroke));
    }

    /// <summary>
    /// Opens a window of <paramref name="windowSize"/> whose root view <paramref name="build"/> creates (Rust's
    /// <c>open_window</c>); unlike <see cref="AddWindow{TView}"/> the size is the caller's, for layout-sensitive tests.
    /// </summary>
    public WindowHandle<TView> OpenWindow<TView>(Size<Pixels> windowSize, Func<Window, Context<TView>, TView> build)
        where TView : class, IRender<TView> =>
        ApplicationHandle.OpenWindow(TestWindowOptions(new Bounds<Pixels>(default, windowSize)), (window, app) => app.New<TView>(vcx => build(window, vcx)));

    /// <summary>Opens a hidden, unfocused window of <paramref name="windowSize"/> (Rust's <c>open_headless_window</c>).</summary>
    public WindowHandle<TView> OpenHeadlessWindow<TView>(Size<Pixels> windowSize, Func<Window, App, Entity<TView>> buildRoot)
        where TView : class, IRender<TView> =>
        ApplicationHandle.OpenWindow(TestWindowOptions(new Bounds<Pixels>(default, windowSize)) with { Focus = false, Show = false }, buildRoot);

    /// <summary>
    /// Delivers the window's pending frame and captures the rendered scene with the renderer from
    /// <see cref="TestAppBuilder.WithRendererFactory"/> (Rust's <c>capture_screenshot</c>). It doesn't run queued tasks
    /// or advance the clock.
    /// </summary>
    public BgraImage CaptureScreenshot(WindowId window)
    {
        Platform.Window(window)?.SimulateScheduledFrame();
        return App.UpdateWindow(window, (w, _) => w.RenderToImage());
    }

    private static WindowOptions TestWindowOptions(Bounds<Pixels> bounds) => new() { WindowBounds = WindowBounds.Windowed(bounds) };

    /// <summary>Dispatches <paramref name="action"/> to the focused element of a window and runs until parked (Rust's <c>dispatch_action</c>).</summary>
    /// <remarks>A dirty window is redrawn first, without a display tick, so the focused handler is current.</remarks>
    public void DispatchAction(WindowId window, IAction action)
    {
        App.UpdateWindow(window, (w, _) =>
        {
            DrawIfDirty(w);
            w.DispatchAction(action);
            return 0;
        });
        RunUntilParked();
    }

    internal static void DrawIfDirty(Window window)
    {
        if (window.IsDirty)
        {
            window.Draw();
        }
    }
}

/// <summary>A view that renders nothing (GPUI's <c>EmptyView</c>).</summary>
public sealed class EmptyView : IRender<EmptyView>
{
    public IIntoElement Render(Window window, Context<EmptyView> cx) => new Empty();
}

/// <summary>
/// The test counterpart of a <see cref="Window"/> plus its <see cref="App"/> (Rust's <c>VisualTestContext</c>):
/// updates run in the window and draw it, and input is simulated through its <see cref="TestWindow"/>.
/// It is an app context, so entity APIs take it directly.
/// </summary>
public sealed class VisualTestContext : AppContextBase, IWindowContext
{
    private VisualTestContext(TestAppContext cx, WindowId window)
    {
        Cx = cx;
        WindowId = window;
    }

    /// <summary>A context for <paramref name="window"/> of <paramref name="cx"/> (Rust's <c>from_window</c>).</summary>
    public static VisualTestContext FromWindow(WindowId window, TestAppContext cx) => new(cx, window);

    /// <inheritdoc cref="FromWindow(WindowId, TestAppContext)"/>
    public static VisualTestContext FromWindow<TView>(WindowHandle<TView> window, TestAppContext cx) where TView : class =>
        new(cx, window.Id);

    internal override App Core => Cx.App;

    /// <summary>The test app this window belongs to.</summary>
    public TestAppContext Cx { get; }

    public App App => Cx.App;

    public WindowId WindowId { get; }

    public Window Window => App.GetWindow(WindowId) ?? throw new InvalidOperationException($"Window {WindowId.Value} is closed.");

    /// <summary>
    /// This window's simulated platform window, looked up through the <see cref="TestPlatform"/> without touching the app
    /// (Rust's <c>platform_window</c>). Throws once the window closed.
    /// </summary>
    public TestWindow PlatformWindow => Cx.Platform.ExpectWindow(WindowId);

    /// <summary>Runs <paramref name="update"/> with the window and app, then flushes effects and draws (Rust's <c>update</c>).</summary>
    public void Update(Action<Window, App> update) => App.UpdateWindow(WindowId, (w, a) =>
    {
        update(w, a);
        return 0;
    });

    /// <inheritdoc cref="Update(Action{Window, App})"/>
    public TResult Update<TResult>(Func<Window, App, TResult> update) => App.UpdateWindow(WindowId, update);

    TResult IWindowContext.UpdateContextWindow<TResult>(Func<Window, App, TResult> update) => Update(update);

    /// <summary>Reads an entity (Rust's <c>read_entity</c>).</summary>
    public TResult ReadEntity<T, TResult>(Entity<T> entity, Func<T, App, TResult> read) where T : class =>
        entity.ReadWith(this, read);

    /// <summary>Reads an entity, e.g. to assert on it (Rust's <c>read_entity</c> returning <c>()</c>).</summary>
    public void ReadEntity<T>(Entity<T> entity, Action<T, App> read) where T : class => read(entity.Read(this), App);

    /// <summary>Drains ready tasks of every app on the scheduler, without a display tick (Rust's <c>run_until_parked</c>).</summary>
    public void RunUntilParked() => Cx.RunUntilParked();

    /// <inheritdoc cref="TestAppContext.RunFrame"/>
    public bool RunFrame() => Cx.RunFrame();

    /// <inheritdoc cref="TestAppContext.RunUntilParkedWithFrame"/>
    public void RunUntilParkedWithFrame() => Cx.RunUntilParkedWithFrame();

    /// <summary>Draws if anything invalidated the window, without a display tick (port helper).</summary>
    public void DrawIfDirty()
    {
        if (App.GetWindow(WindowId) is { IsDirty: true } window)
        {
            window.Draw();
        }
    }

    /// <summary>Dispatches <paramref name="action"/> to the focused element and runs until parked (Rust's <c>dispatch_action</c>).</summary>
    public void DispatchAction(IAction action) => Cx.DispatchAction(WindowId, action);

    /// <summary>Sends an input event through the platform window, then runs until parked (Rust's <c>simulate_event</c>).</summary>
    /// <remarks>
    /// As in GPUI, running until parked runs every runnable task, background tasks included, so work that never
    /// waits finishes before this returns. To act while background work is in progress (click "Stop" mid-copy),
    /// make the work wait between steps on something the test controls, as GPUI tests do: an executor
    /// <c>Timer</c> (virtual time, elapses only on <see cref="TestAppContext.AdvanceClock"/>) or a
    /// <see cref="TaskCompletionSource"/>. <see cref="TestWindow.SimulateInput"/> (Rust's
    /// <c>TestWindow::simulate_input</c>) dispatches without running queued tasks; call
    /// <see cref="RunUntilParked"/> afterwards.
    /// </remarks>
    public void SimulateEvent(PlatformInput input)
    {
        // An earlier event may have closed the window (a key down that closes it is followed by its key up): then
        // nothing receives this one.
        // A pending frame is delivered first so hit testing uses the latest layout (the frame callback may close it).
        Cx.Platform.Window(WindowId)?.SimulateScheduledFrame();
        Cx.Platform.Window(WindowId)?.SimulateInput(input);
        RunUntilParked();
    }

    public void SimulateMouseMove(Point<Pixels> position, MouseButton? pressedButton = null, Modifiers modifiers = Modifiers.None) =>
        SimulateEvent(new MouseMoveEvent(position, pressedButton, modifiers));

    public void SimulateMouseDown(Point<Pixels> position, MouseButton button = MouseButton.Left, Modifiers modifiers = Modifiers.None) =>
        SimulateEvent(new MouseDownEvent(button, position, modifiers));

    public void SimulateMouseUp(Point<Pixels> position, MouseButton button = MouseButton.Left, Modifiers modifiers = Modifiers.None) =>
        SimulateEvent(new MouseUpEvent(button, position, modifiers));

    /// <summary>
    /// A primary click at <paramref name="position"/>: a press and a release, without moving the mouse there first (Rust's
    /// <c>simulate_click</c>), so it doesn't hover the window either. Use <see cref="SimulateMouseMove"/> first to hover.
    /// </summary>
    public void SimulateClick(Point<Pixels> position, Modifiers modifiers = Modifiers.None)
    {
        SimulateMouseDown(position, MouseButton.Left, modifiers);
        SimulateMouseUp(position, MouseButton.Left, modifiers);
    }

    /// <summary>
    /// Types a whitespace-separated sequence of keystrokes such as <c>"secondary-k left"</c>, pressing and releasing each,
    /// then runs until parked (Rust's <c>simulate_keystrokes</c>): ready tasks run after the sequence, not between keys.
    /// </summary>
    public void SimulateKeystrokes(string keystrokes) => Cx.SimulateKeystrokes(WindowId, keystrokes);

    /// <summary>
    /// Types literal <paramref name="text"/>, one key press and release per character carrying that character, then runs
    /// until parked (Rust's <c>simulate_input</c>).
    /// </summary>
    public void SimulateInput(string text) => Cx.SimulateInput(WindowId, text);

    /// <summary>Sends a modifiers change (Rust's <c>simulate_modifiers_change</c>).</summary>
    public void SimulateModifiersChange(Modifiers modifiers) => SimulateEvent(new ModifiersChangedEvent(modifiers, new Capslock(false)));

    /// <summary>Sends a capslock change (Rust's <c>simulate_capslock_change</c>).</summary>
    public void SimulateCapslockChange(bool on) => SimulateEvent(new ModifiersChangedEvent(Modifiers.None, new Capslock(on)));

    /// <summary>Simulates the user resizing the window (Rust's <c>simulate_resize</c>).</summary>
    public void SimulateResize(Size<Pixels> size) => PlatformWindow.SimulateResize(size);

    /// <summary>Simulates the window moving to a display with another scale factor, keeping its logical size (Rust's <c>simulate_scale_factor_change</c>).</summary>
    public void SimulateScaleFactorChange(float scaleFactor)
    {
        TestWindow window = PlatformWindow;
        window.ScaleFactor = scaleFactor;
        window.SimulateResize(window.Bounds.Size);
    }

    /// <summary>Simulates the platform showing or hiding the window (Rust's <c>simulate_visibility_change</c>).</summary>
    public void SimulateVisibilityChange(WindowVisibility visibility) => PlatformWindow.SimulateVisibilityChange(visibility);

    /// <summary>Asks the window's close handler whether the window may close (Rust's <c>simulate_close</c>).</summary>
    public bool SimulateClose() => PlatformWindow.SimulateShouldClose();

    /// <summary>The window's title, as set by <c>Window.SetWindowTitle</c> (Rust's <c>window_title</c>).</summary>
    public string? WindowTitle => PlatformWindow.Title;

    public void SimulateScroll(Point<Pixels> position, Point<Pixels> delta) =>
        SimulateEvent(new ScrollWheelEvent(position, ScrollDelta.FromPixels(delta), Modifiers.None));
}

/// <summary>A test window plus helpers to simulate input against it.</summary>
public sealed class TestWindowHandle<TView>(TestAppContext cx, WindowHandle<TView> handle, Window window, TestWindow platformWindow)
    where TView : class
{
    public WindowHandle<TView> Handle { get; } = handle;

    public Window Window { get; } = window;

    public TestWindow PlatformWindow { get; } = platformWindow;

    /// <summary>A <see cref="VisualTestContext"/> for this window.</summary>
    public VisualTestContext Visual { get; } = VisualTestContext.FromWindow(handle, cx);

    public Entity<TView> RootView => Handle.RootView(cx.App);

    public Scene Scene => Window.RenderedScene;

    /// <summary>Draws if anything invalidated the window.</summary>
    public void DrawIfDirty() => Visual.DrawIfDirty();

    /// <summary>Invalidates the window and draws the next frame, like a platform frame callback.</summary>
    public void Refresh()
    {
        Window.Refresh();
        Visual.RunUntilParkedWithFrame();
    }

    // Unlike VisualTestContext (Rust's semantics: input runs until parked without a tick), this port-only handle
    // presents what the input changed: each helper ends with a display tick, so Scene shows the result.

    public void SimulateInput(PlatformInput input) => Present(() => Visual.SimulateEvent(input));

    public void SimulateMouseMove(Point<Pixels> position) => Present(() => Visual.SimulateMouseMove(position));

    /// <summary>Moves the mouse to <paramref name="position"/> (hovering the window) and clicks there, then presents (port helper).</summary>
    public void SimulateClick(Point<Pixels> position, Modifiers modifiers = Modifiers.None) => Present(() =>
    {
        Visual.SimulateMouseMove(position, null, modifiers);
        Visual.SimulateClick(position, modifiers);
    });

    public void SimulateKeystrokes(string keystrokes) => Present(() => Visual.SimulateKeystrokes(keystrokes));

    /// <summary>
    /// Types literal <paramref name="text"/>, one keystroke per character (Rust's <c>simulate_input</c>), then presents.
    /// </summary>
    public void SimulateInput(string text) => Present(() => Visual.SimulateInput(text));

    public void SimulateScroll(Point<Pixels> position, Point<Pixels> delta) => Present(() => Visual.SimulateScroll(position, delta));

    /// <summary>Delivers the pending frame and the tasks it starts (<see cref="TestAppContext.RunUntilParkedWithFrame"/>).</summary>
    public void RunFrame() => Visual.RunUntilParkedWithFrame();

    private void Present(Action input)
    {
        input();
        Visual.RunUntilParkedWithFrame();
    }

    /// <summary>Connects assistive technology and draws the frame that sends the first full tree.</summary>
    public void SimulateA11yActivation()
    {
        PlatformWindow.SimulateA11yActivation();
        Visual.RunUntilParkedWithFrame();
    }

    /// <summary>Disconnects assistive technology and draws the next frame.</summary>
    public void SimulateA11yDeactivation()
    {
        PlatformWindow.SimulateA11yDeactivation();
        Visual.RunUntilParkedWithFrame();
    }

    /// <summary>Requests an accessible action, runs it on the foreground executor and draws what it changed.</summary>
    public void SimulateA11yAction(A11yNodeId target, AccessibleAction action, A11yActionData? data = null)
    {
        PlatformWindow.SimulateA11yAction(new A11yActionRequest(target, action, data));
        Visual.RunUntilParkedWithFrame();
    }

    /// <summary>The last accessibility tree update the window sent.</summary>
    public TestA11yUpdate? LastA11yUpdate => PlatformWindow.A11yUpdates.Count > 0 ? PlatformWindow.A11yUpdates[^1] : null;
}

/// <summary>When simulated windows draw (port-only <see cref="TestAppContext.FrameDelivery"/>).</summary>
public enum TestFrameDelivery : byte
{
    /// <summary>
    /// As in Rust (since upstream 31cacde): updates only schedule frames; a window draws when it opens and when a tick is
    /// delivered (<see cref="TestAppContext.RunFrame"/>, <see cref="TestAppContext.RunUntilParkedWithFrame"/>, before simulated
    /// input, and when action/keystroke helpers redraw a dirty window).
    /// </summary>
    Scheduled,

    /// <summary>
    /// Port-only, opt-in: dirty windows also draw whenever effects settle, so an assertion right after an update sees
    /// the new frame (GPUI's test mode before 31cacde; kept as a migration aid for older tests).
    /// </summary>
    AfterEveryUpdate,
}
