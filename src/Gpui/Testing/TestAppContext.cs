using Gpui.Scheduler;

namespace Gpui.Testing;

/// <summary>
/// Drives an <see cref="App"/> on a <see cref="TestPlatform"/> for tests, like Rust's
/// <c>TestAppContext</c>: deterministic scheduling (seed from <c>SEED</c>), virtual time,
/// synchronous redraws and simulated input.
/// </summary>
public sealed class TestAppContext
{
    public TestAppContext(ulong? seed = null, IPlatformTextSystem? textSystem = null)
    {
        Dispatcher = seed is { } s ? new TestDispatcher(s) : TestDispatcher.FromEnvironment();
        Platform = new TestPlatform(Dispatcher, textSystem);
        App = new App(Platform);
    }

    public TestDispatcher Dispatcher { get; }

    public TestPlatform Platform { get; }

    public App App { get; }

    public Entity<T> New<T>(Func<Context<T>, T> build) where T : class => App.New(build);

    public Entity<T> New<T>(Func<T> build) where T : class => App.New(build);

    public void Update(Action<App> update) => App.Updating(() => update(App));

    public TResult Update<TResult>(Func<App, TResult> update) => App.Updating(() => update(App));

    public void RunUntilParked() => Dispatcher.RunUntilParked();

    public void AdvanceClock(TimeSpan duration) => Dispatcher.AdvanceClock(duration);

    public T RunUntil<T>(Task<T> task) => Dispatcher.RunUntil(task);

    public void RunUntil(Task task) => Dispatcher.RunUntil(task);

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
        return new TestWindowHandle<TView>(this, handle, window, Platform.OpenWindows[^1]);
    }
}

/// <summary>A test window plus helpers to simulate input against it.</summary>
public sealed class TestWindowHandle<TView>(TestAppContext cx, WindowHandle<TView> handle, Window window, TestWindow platformWindow)
    where TView : class
{
    public WindowHandle<TView> Handle { get; } = handle;

    public Window Window { get; } = window;

    public TestWindow PlatformWindow { get; } = platformWindow;

    public Entity<TView> RootView => Handle.RootView(cx.App);

    public Scene Scene => Window.RenderedScene;

    /// <summary>Draws if anything invalidated the window.</summary>
    public void DrawIfDirty()
    {
        if (Window.IsDirty)
        {
            Window.Draw();
        }
    }

    /// <summary>Invalidates the window and draws the next frame, like a platform frame callback.</summary>
    public void Refresh()
    {
        Window.Refresh();
        cx.RunUntilParked();
        DrawIfDirty();
    }

    public void SimulateInput(PlatformInput input)
    {
        PlatformWindow.SimulateInput(input);
        cx.RunUntilParked();
        DrawIfDirty();
    }

    public void SimulateMouseMove(Point<Pixels> position) => SimulateInput(new MouseMoveEvent(position, null, Modifiers.None));

    public void SimulateClick(Point<Pixels> position, Modifiers modifiers = Modifiers.None)
    {
        SimulateMouseMove(position);
        SimulateInput(new MouseDownEvent(MouseButton.Left, position, modifiers));
        SimulateInput(new MouseUpEvent(MouseButton.Left, position, modifiers));
    }

    public void SimulateKeystrokes(string keystrokes)
    {
        foreach (string keystroke in keystrokes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            Keystroke parsed = Keystroke.Parse(keystroke);
            SimulateInput(new KeyDownEvent(parsed));
            SimulateInput(new KeyUpEvent(parsed));
        }
    }

    /// <summary>
    /// Types <paramref name="text"/> one character at a time, as key downs carrying the character
    /// (Rust's <c>simulate_input</c>).
    /// </summary>
    public void SimulateInput(string text)
    {
        foreach (System.Text.Rune rune in text.EnumerateRunes())
        {
            string ch = rune.ToString();
            string key = ch == " " ? "space" : ch.ToLowerInvariant();
            Modifiers modifiers = ch != key && ch.Length == 1 && char.IsUpper(ch[0]) ? Modifiers.Shift : Modifiers.None;
            var keystroke = new Keystroke(modifiers, key, ch);
            SimulateInput(new KeyDownEvent(keystroke));
            SimulateInput(new KeyUpEvent(keystroke));
        }
    }

    public void SimulateScroll(Point<Pixels> position, Point<Pixels> delta) =>
        SimulateInput(new ScrollWheelEvent(position, ScrollDelta.FromPixels(delta), Modifiers.None));

    /// <summary>Connects assistive technology and draws the frame that sends the first full tree.</summary>
    public void SimulateA11yActivation()
    {
        PlatformWindow.SimulateA11yActivation();
        cx.RunUntilParked();
        DrawIfDirty();
    }

    /// <summary>Disconnects assistive technology and draws the next frame.</summary>
    public void SimulateA11yDeactivation()
    {
        PlatformWindow.SimulateA11yDeactivation();
        cx.RunUntilParked();
        DrawIfDirty();
    }

    /// <summary>Requests an accessible action, runs it on the foreground executor and draws what it changed.</summary>
    public void SimulateA11yAction(A11yNodeId target, AccessibleAction action, A11yActionData? data = null)
    {
        PlatformWindow.SimulateA11yAction(new A11yActionRequest(target, action, data));
        cx.RunUntilParked();
        DrawIfDirty();
    }

    /// <summary>The last accessibility tree update the window sent.</summary>
    public TestA11yUpdate? LastA11yUpdate => PlatformWindow.A11yUpdates.Count > 0 ? PlatformWindow.A11yUpdates[^1] : null;
}
