using System.Text.Json;

namespace Gpui.Tests;

/// <summary>App-level APIs from app.rs that go to the platform or the keymap: restart, credentials, the primary
/// selection, cursor hiding, keystroke interceptors, the action registry, displays and the window stack.</summary>
public class AppPlatformApiTests
{
    private sealed record Ping : IAction;

    private sealed class Counter : IRender<Counter>
    {
        public readonly FocusHandle Focus = new();
        public int Renders;
        public int Pings;

        public IIntoElement Render(Window window, Context<Counter> cx)
        {
            Renders++;
            return Div().WithId("root").TrackFocus(Focus).KeyContext("Counter").Size(Px(100))
                .OnAction<Ping>((_, _, app) => cx.Entity.Update(app, (c, _) => c.Pings++));
        }
    }

    private static TestWindowHandle<Counter> Open(TestAppContext cx)
    {
        var window = cx.OpenWindow((_, app) => app.New(() => new Counter()));
        window.SimulateClick(new Point<Pixels>(50, 50));
        return window;
    }

    [Fact]
    public void RestartRunsRestartCallbacksThenHandsThePathAndArgumentsToThePlatform()
    {
        var cx = new TestAppContext(0);
        var order = new List<string>();
        cx.App.OnAppRestart(_ => order.Add("restart")).Detach();
        Subscription dropped = cx.App.OnAppRestart(_ => order.Add("dropped"));
        dropped.Dispose();
        cx.Update(app =>
        {
            app.SetRestartPath("/opt/app/bin/app");
            app.SetRestartArguments(["--reopen"]);
            app.Restart();
        });
        cx.RunFrame();
        Assert.Equal(["restart"], order);
        Assert.Equal("/opt/app/bin/app", cx.Platform.Restarts[0].BinaryPath);
        Assert.Equal(["--reopen"], cx.Platform.Restarts[0].Arguments);

        // Rust takes the path and arguments: the next restart uses the defaults again.
        cx.Update(app => app.Restart());
        cx.RunFrame();
        Assert.Null(cx.Platform.Restarts[1].BinaryPath);
        Assert.Empty(cx.Platform.Restarts[1].Arguments);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void NewRestartObserver(TestAppContext cx, Action onRestart) =>
        cx.New<Counter>(ccx =>
        {
            ccx.OnAppRestart((_, _) => onRestart()).Detach();
            return new Counter();
        });

    [Fact]
    public void EntityRestartCallbacksStopWhenTheEntityIsReleased()
    {
        var cx = new TestAppContext(0);
        int calls = 0;
        Entity<Counter> kept = cx.New<Counter>(ccx =>
        {
            ccx.OnAppRestart((_, _) => calls++).Detach();
            return new Counter();
        });
        NewRestartObserver(cx, () => calls += 10);
        cx.App.CollectReleasedEntities();
        cx.Update(app => app.Restart());
        cx.RunFrame();
        Assert.Equal(1, calls);
        GC.KeepAlive(kept);
    }

    [Fact]
    public void PrimarySelectionIsSeparateFromTheClipboard()
    {
        var cx = new TestAppContext(0);
        cx.App.WriteToClipboard(new ClipboardItem("clipboard"));
        cx.App.WriteToPrimary(new ClipboardItem("primary"));
        Assert.Equal("primary", cx.App.ReadFromPrimary()?.Text);
        Assert.Equal("clipboard", cx.App.ReadFromClipboard()?.Text);
    }

    [Fact]
    public async Task CredentialsAndUrlSchemesGoToThePlatform()
    {
        var cx = new TestAppContext(0);
        await cx.App.WriteCredentials("com.example:host", "user", [1, 2, 3]);
        // The test platform keeps credentials in memory per key (upstream 4292f0c).
        Assert.Equal("user", (await cx.App.ReadCredentials("com.example:host"))?.Username);
        await cx.App.DeleteCredentials("com.example:host");
        Assert.Null(await cx.App.ReadCredentials("com.example:host"));
        await cx.App.RegisterUrlScheme("myapp");
        await Assert.ThrowsAsync<NotSupportedException>(() => cx.App.WriteCredentialsIfNotExists("k", "u", [1]));
    }

    [Fact]
    public void OpenUrlsReachTheRegisteredHandler()
    {
        var cx = new TestAppContext(0);
        var opened = new List<string>();
        cx.App.OnOpenUrls(urls => opened.AddRange(urls));
        cx.Platform.SimulateOpenUrls(["myapp://a", "myapp://b"]);
        Assert.Equal(["myapp://a", "myapp://b"], opened);
    }

    [Fact]
    public void TypingHidesTheCursorUntilTheMouseMoves()
    {
        var cx = new TestAppContext(0);
        var window = Open(cx);
        window.Visual.SimulateInput("a");
        Assert.False(cx.App.IsCursorVisible);
        window.SimulateMouseMove(new Point<Pixels>(10, 10));
        Assert.True(cx.App.IsCursorVisible);

        cx.App.CursorHideMode = CursorHideMode.Never;
        window.Visual.SimulateInput("a");
        Assert.True(cx.App.IsCursorVisible);
    }

    [Fact]
    public void ActionsFromKeyBindingsHideTheCursorOnlyInOnTypingAndAction()
    {
        // key_dispatch.rs: a binding without a key char hides the cursor only when the mode includes actions.
        var cx = new TestAppContext(0);
        var window = Open(cx);
        cx.Update(app => app.BindKeys(KeyBinding.Create("ctrl-p", new Ping(), "Counter")));
        cx.RunFrame();

        cx.App.CursorHideMode = CursorHideMode.OnTyping;
        window.SimulateKeystrokes("ctrl-p");
        Assert.Equal(1, cx.Update(app => window.RootView.Read(app).Pings));
        Assert.True(cx.App.IsCursorVisible);

        cx.App.CursorHideMode = CursorHideMode.OnTypingAndAction;
        window.SimulateKeystrokes("ctrl-p");
        Assert.False(cx.App.IsCursorVisible);
    }

    [Fact]
    public void InterceptorsSeeKeystrokesFirstAndCanConsumeThem()
    {
        var cx = new TestAppContext(0);
        var window = Open(cx);
        cx.Update(app => app.BindKeys(KeyBinding.Create("ctrl-p", new Ping(), "Counter")));
        cx.RunFrame();
        var intercepted = new List<(string Key, IAction? Action)>();
        var observed = new List<string>();
        bool consume = true;
        Subscription interceptor = cx.App.InterceptKeystrokes((e, w, _) =>
        {
            intercepted.Add((e.Keystroke.Key, e.Action));
            if (consume)
            {
                w.StopPropagation();
            }
        });
        cx.App.ObserveKeystrokes((e, _, _) => observed.Add(e.Keystroke.Key)).Detach();

        window.SimulateKeystrokes("ctrl-p");
        Assert.Equal([("p", (IAction?)null)], intercepted);
        Assert.Equal(0, cx.Update(app => window.RootView.Read(app).Pings));
        Assert.Empty(observed);

        consume = false;
        window.SimulateKeystrokes("ctrl-p");
        Assert.Equal(1, cx.Update(app => window.RootView.Read(app).Pings));
        Assert.Equal(["p"], observed);

        interceptor.Dispose();
        window.SimulateKeystrokes("ctrl-p");
        Assert.Equal(2, intercepted.Count);
    }

    [Fact]
    public void ClearingAndBindingKeysRedrawsTheWindows()
    {
        var cx = new TestAppContext(0);
        var window = Open(cx);
        cx.Update(app => app.BindKeys(KeyBinding.Create("ctrl-p", new Ping())));
        cx.RunFrame();
        window.Visual.RunUntilParkedWithFrame();
        int renders = cx.Update(app => window.RootView.Read(app).Renders);

        cx.Update(app => app.ClearKeyBindings());
        cx.RunFrame();
        window.Visual.RunUntilParkedWithFrame();
        Assert.Empty(cx.App.Keymap.Bindings);
        Assert.True(cx.Update(app => window.RootView.Read(app).Renders) > renders);

        renders = cx.Update(app => window.RootView.Read(app).Renders);
        cx.Update(app => app.BindKeys(KeyBinding.Create("ctrl-p", new Ping())));
        cx.RunFrame();
        window.Visual.RunUntilParkedWithFrame();
        Assert.True(cx.Update(app => window.RootView.Read(app).Renders) > renders);
    }

    private sealed record Greet(string Name) : IAction;

    [Fact]
    public void RegisteredActionsBuildByNameFromTheirJsonParameters()
    {
        string name = "test_" + Guid.NewGuid().ToString("N") + "::Greet";
        string alias = name + "Old";
        ActionRegistry.Register(new ActionRegistration(name, typeof(Greet),
            data => new Greet(data.TryGetProperty("name", out JsonElement n) ? n.GetString()! : "world"))
        {
            DeprecatedAliases = [alias],
        });
        Assert.Throws<InvalidOperationException>(() => ActionRegistry.Register(new ActionRegistration(alias, typeof(Ping), _ => new Ping())));

        var cx = new TestAppContext(0);
        Assert.Contains(name, cx.App.AllActionNames);
        Assert.Contains(alias, cx.App.AllActionNames);
        Assert.Equal(name, cx.App.ActionDeprecatedAliases[alias]);
        Assert.Equal(new Greet("world"), cx.App.BuildAction(name));
        Assert.Equal(new Greet("zed"), cx.App.BuildAction(alias, JsonElement.Parse("""{"name":"zed"}""")));

        ActionBuildException missing = Assert.Throws<ActionBuildException>(() => cx.App.BuildAction(name + "Missing"));
        Assert.True(missing.IsNotFound);
        ActionBuildException bad = Assert.Throws<ActionBuildException>(() => cx.App.BuildAction(name, JsonElement.Parse("""{"name":1}""")));
        Assert.False(bad.IsNotFound);
        Assert.StartsWith($"Error while building action \"{name}\"", bad.Message);
    }

    [Fact]
    public void AppsSnapshotTheRegistryWhenCreated()
    {
        var cx = new TestAppContext(0);
        string name = "test_" + Guid.NewGuid().ToString("N") + "::Late";
        ActionRegistry.Register(new ActionRegistration(name, typeof(Ping), _ => new Ping()));
        Assert.DoesNotContain(name, cx.App.AllActionNames);
        Assert.Contains(name, new TestAppContext(0).App.AllActionNames);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void NewObservedInWindow(TestAppContext cx, Window window, List<WindowId> released, int pings = 0)
    {
        Entity<Counter> entity = cx.New(() => new Counter { Pings = pings });
        // A separate method, so the callback's closure doesn't capture the entity.
        Action<Counter, Window, App> onRelease = RecordWindow(released);
        cx.App.ObserveReleaseIn(entity, window, onRelease).Detach();
    }

    private static Action<Counter, Window, App> RecordWindow(List<WindowId> released) => (_, w, _) => released.Add(w.Id);

    [Fact]
    public void ObserveReleaseInRunsInTheWindowUnlessItClosed()
    {
        var cx = new TestAppContext(0);
        cx.App.QuitMode = QuitMode.Explicit;
        var window = Open(cx);
        var released = new List<WindowId>();
        NewObservedInWindow(cx, window.Window, released);
        cx.App.CollectReleasedEntities();
        Assert.Equal([window.Window.Id], released);

        cx.Update(_ => window.Window.Close());
        cx.RunFrame();
        NewObservedInWindow(cx, window.Window, released);
        cx.App.CollectReleasedEntities();
        Assert.Single(released);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void ObserveNewRelease(TestAppContext cx, Window window, Entity<Counter> observer)
    {
        Entity<Counter> observed = cx.New(() => new Counter { Pings = 7 });
        cx.Update(app => observer.Update(app, (_, ccx) =>
            ccx.ObserveReleaseIn(observed, window, (me, other, _, _) => me.Pings = other.Pings).Detach()));
    }

    [Fact]
    public void ContextObserveReleaseInGivesTheObserverAndTheReleasedState()
    {
        var cx = new TestAppContext(0);
        var window = Open(cx);
        ObserveNewRelease(cx, window.Window, window.RootView);
        cx.App.CollectReleasedEntities();
        cx.RunFrame();
        Assert.Equal(7, cx.Update(app => window.RootView.Read(app).Pings));
    }

    [Fact]
    public void DisplaysAndTheWindowStackComeFromThePlatform()
    {
        var cx = new TestAppContext(0);
        var window = Open(cx);
        Assert.Same(cx.Platform.Displays[0], cx.App.FindDisplay(new DisplayId(1)));
        Assert.Null(cx.App.FindDisplay(new DisplayId(99)));
        Assert.Same(cx.Platform.Displays[0], cx.App.ActiveDisplay);
        window.PlatformWindow.Callbacks.ActiveStatusChange!(false);
        Assert.Null(cx.App.ActiveDisplay);

        Assert.Null(cx.App.WindowStack);
        cx.Platform.WindowStack = [window.Window.Id];
        Assert.Equal([window.Window.Id], cx.App.WindowStack);

        cx.App.SetWindowAppearance(WindowAppearance.Dark);
        Assert.Equal(WindowAppearance.Dark, cx.Platform.ForcedWindowAppearance);
        Assert.False(cx.App.ShouldAutoHideScrollbars);
        Assert.Equal(TextRenderingMode.PlatformDefault, cx.App.TextRenderingMode);
    }
}
