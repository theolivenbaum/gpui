namespace Gpui.Tests;

/// <summary>App and window APIs ported from app.rs / window.rs / app/context.rs that the port lacked.</summary>
public class AppWindowApiTests
{
    private sealed class EmptyView : IRender<EmptyView>
    {
        public int Renders;

        public IIntoElement Render(Window window, Context<EmptyView> cx)
        {
            Renders++;
            return Div().Size(Px(10));
        }
    }

    private sealed class Model
    {
        public int Value;
    }

    private static TestWindowHandle<EmptyView> Open(TestAppContext cx) => cx.OpenWindow((_, app) => app.New(() => new EmptyView()));

    [Fact]
    public void OnWindowClosedRunsAfterTheWindowIsRemoved()
    {
        var cx = new TestAppContext(0);
        cx.App.QuitMode = QuitMode.Explicit;
        var first = Open(cx);
        var second = Open(cx);
        var closed = new List<(WindowId Id, int Remaining)>();
        Subscription subscription = cx.App.OnWindowClosed((app, id) => closed.Add((id, app.Windows.Count)));

        cx.Update(_ => first.Window.Close());
        cx.RunFrame();
        Assert.Equal([(first.Window.Id, 1)], closed);

        subscription.Dispose();
        cx.Update(_ => second.Window.Close());
        cx.RunFrame();
        Assert.Single(closed);
    }

    [Fact]
    public void ClosingTheLastWindowFromOnWindowClosedQuits()
    {
        // on_window_close_quit.rs: quit once every window is closed, with an explicit quit mode.
        var cx = new TestAppContext(0);
        cx.App.QuitMode = QuitMode.Explicit;
        cx.App.OnWindowClosed((app, _) =>
        {
            if (app.Windows.Count == 0)
            {
                app.Quit();
            }
        }).Detach();
        var first = Open(cx);
        var second = Open(cx);
        first.PlatformWindow.Callbacks.Close!();
        Assert.False(cx.Platform.QuitRequested);
        second.PlatformWindow.Callbacks.Close!();
        Assert.True(cx.Platform.QuitRequested);
    }

    [Fact]
    public void ObserveNewSeesEntitiesOfItsTypeAndTheWindowTheyWereCreatedIn()
    {
        var cx = new TestAppContext(0);
        var seen = new List<(int Value, bool InWindow)>();
        cx.App.ObserveNew<Model>((model, window, _) => seen.Add((model.Value, window is not null))).Detach();
        cx.New(() => new Model { Value = 1 });
        cx.New(() => new EmptyView());
        var window = Open(cx);
        cx.Update(app => app.UpdateWindow(window.Window.Id, (_, a) => a.New(() => new Model { Value = 2 })));
        cx.RunFrame();
        Assert.Equal([(1, false), (2, true)], seen);
    }

    // Upstream 3b72814 (#890): a window that closes before the creation is delivered gives observers null.
    [Fact]
    public void EntityCreationSurvivesWindowCloseBeforeDelivery()
    {
        var cx = new TestAppContext(0);
        var window = Open(cx);
        var seen = new List<bool>();
        cx.App.ObserveNew<Model>((_, w, _) => seen.Add(w is null)).Detach();
        Entity<Model> model = cx.Update(app => app.UpdateWindow(window.Window.Id, (_, a) =>
        {
            Entity<Model> created = a.New(() => new Model { Value = 1 });
            window.PlatformWindow.Callbacks.Close!();
            return created;
        }));
        Assert.Equal([true], seen);
        Assert.False(cx.App.WithWindow(model.EntityId, (_, _) => { }));
    }

    [Fact]
    public void WindowObserversSeeBoundsActivationAndAppearanceChanges()
    {
        var cx = new TestAppContext(0);
        var window = Open(cx);
        var log = new List<string>();
        Entity<EmptyView> view = window.RootView;
        cx.Update(app => view.Update(app, (_, vcx) =>
        {
            vcx.ObserveWindowBounds(window.Window, (_, w, _) => log.Add($"bounds {w.Bounds.Size.Width.Value}")).Detach();
            vcx.ObserveWindowActivation(window.Window, (_, w, _) => log.Add($"active {w.IsActive}")).Detach();
            vcx.ObserveWindowAppearance(window.Window, (_, _, _) => log.Add("appearance")).Detach();
        }));
        cx.RunFrame();

        window.PlatformWindow.SimulateResize(new Size<Pixels>(300, 200));
        window.PlatformWindow.Callbacks.Moved!();
        window.PlatformWindow.Callbacks.ActiveStatusChange!(false);
        window.PlatformWindow.Callbacks.AppearanceChanged!();

        Assert.Equal(["bounds 300", "bounds 300", "active False", "appearance"], log);
    }

    [Fact]
    public void OnWindowShouldCloseCanKeepTheWindowOpen()
    {
        var cx = new TestAppContext(0);
        var window = Open(cx);
        bool allow = false;
        window.Window.OnWindowShouldClose((_, _) => allow);
        Assert.False(window.PlatformWindow.Callbacks.ShouldClose!());
        allow = true;
        Assert.True(window.PlatformWindow.Callbacks.ShouldClose!());
    }

    [Fact]
    public void RequestCloseAsksShouldCloseLikeTheTitleBarButton()
    {
        // App-drawn close buttons (client decorations) must go through OnWindowShouldClose, as the OS close does.
        var cx = new TestAppContext(0);
        var window = Open(cx);
        int asked = 0;
        bool allow = false;
        window.Window.OnWindowShouldClose((_, _) => { asked++; return allow; });

        window.Window.RequestClose();
        cx.RunUntilParked();
        Assert.Equal(1, asked);
        Assert.Single(cx.App.Windows);

        allow = true;
        window.Window.RequestClose();
        cx.RunUntilParked();
        Assert.Equal(2, asked);
        Assert.Empty(cx.App.Windows);
    }

    [Fact]
    public void AWindowKeptOpenForAnAsyncConfirmationClosesWhenTheAppSaysSo()
    {
        // Paint's unsaved-changes prompt: refuse the close, ask, then close programmatically on "Discard".
        var cx = new TestAppContext(0);
        var window = Open(cx);
        int asked = 0;
        window.Window.OnWindowShouldClose((w, app) =>
        {
            asked++;
            Task<int> answer = w.Prompt(PromptLevel.Warning, "Discard unsaved changes?", null, [PromptButton.Ok("Discard"), PromptButton.Cancel()]);
            app.Spawn(async _ =>
            {
                if (await answer == 0)
                {
                    w.Close();
                }
            });
            return false;
        });

        Assert.False(window.PlatformWindow.SimulateCloseRequest());
        cx.RunUntilParked();
        window.DrawIfDirty();
        Assert.Single(cx.App.Windows);
        Assert.True(window.Window.HasActivePrompt);

        // Cancel: still open; asking again prompts again.
        ClickPromptButton(window, 1);
        cx.RunUntilParked();
        Assert.Single(cx.App.Windows);
        Assert.False(window.PlatformWindow.SimulateCloseRequest());
        cx.RunUntilParked();
        window.DrawIfDirty();
        ClickPromptButton(window, 0);
        cx.RunUntilParked();
        Assert.Empty(cx.App.Windows);
        Assert.Equal(2, asked);
    }

    private static void ClickPromptButton(TestWindowHandle<EmptyView> window, int index)
    {
        Quad[] buttons = [.. window.Scene.Quads.AsSpan().ToArray().Where(q => q.BorderWidths.Top.Value > 0).OrderBy(q => q.Bounds.Origin.Y.Value)];
        Quad button = buttons[index];
        window.SimulateClick(new Point<Pixels>(button.Bounds.Origin.X.Value + 5, button.Bounds.Origin.Y.Value + 5));
    }

    [Fact]
    public void ACloseRequestWithoutAHandlerCloses()
    {
        var cx = new TestAppContext(0);
        var window = Open(cx);
        Assert.True(window.PlatformWindow.SimulateCloseRequest());
        cx.RunUntilParked();
        Assert.Empty(cx.App.Windows);
    }

    private sealed class StateView : IRender<StateView>
    {
        public bool Show = true;
        public Entity<Model>? Last;

        public IIntoElement Render(Window window, Context<StateView> cx)
        {
            if (!Show)
            {
                return Div();
            }
            Last = window.UseKeyedState<Model>("counter", cx, (_, _) => new Model { Value = 7 });
            return Div().Size(Px(10));
        }
    }

    [Fact]
    public void UseKeyedStateKeepsOneEntityWhileTheElementIsRendered()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new StateView()));
        Entity<Model> first = cx.Update(app => window.RootView.Read(app).Last!.Value);
        cx.Update(app => first.Update(app, (m, _) => m.Value = 8));
        cx.RunFrame();
        window.Refresh();
        Entity<Model> again = cx.Update(app => window.RootView.Read(app).Last!.Value);
        Assert.Equal(first, again);
        Assert.Equal(8, cx.Update(app => again.Read(app).Value));

        // Not rendered for a frame: the state is dropped, and a new one is made next time.
        cx.Update(app => window.RootView.Update(app, (v, vcx) =>
        {
            v.Show = false;
            vcx.Notify();
        }));
        cx.RunFrame();
        cx.Update(app => window.RootView.Update(app, (v, vcx) =>
        {
            v.Show = true;
            vcx.Notify();
        }));
        cx.RunFrame();
        Entity<Model> fresh = cx.Update(app => window.RootView.Read(app).Last!.Value);
        Assert.NotEqual(first, fresh);
        Assert.Equal(7, cx.Update(app => fresh.Read(app).Value));
    }

    [Fact]
    public void UseKeyedStateNotifiesTheViewWhenTheStateNotifies()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new StateView()));
        int frames = window.Window.FrameCount;
        Entity<Model> state = cx.Update(app => window.RootView.Read(app).Last!.Value);
        cx.Update(app => state.Update(app, (_, scx) => scx.Notify()));
        cx.RunFrame();
        Assert.Equal(frames + 1, window.Window.FrameCount);
    }

    [Fact]
    public void ReplaceRootRendersTheNewView()
    {
        var cx = new TestAppContext(0);
        var window = Open(cx);
        Entity<StateView> replaced = cx.Update(app => window.Window.ReplaceRoot(app, (_, a) => a.New(() => new StateView())));
        window.DrawIfDirty();
        Assert.Equal(replaced.ToAny(), window.Window.RootView.Entity);
        Assert.NotNull(cx.Update(app => replaced.Read(app).Last));
    }

    [Fact]
    public void WindowBoundsComeFromThePlatformWindow()
    {
        var cx = new TestAppContext(0);
        var window = Open(cx);
        window.PlatformWindow.SimulateResize(new Size<Pixels>(320, 240));
        Assert.Equal(new Size<Pixels>(320, 240), window.Window.Bounds.Size);
        Assert.Equal(WindowBounds.Windowed(window.Window.Bounds), window.Window.WindowBounds);
        Assert.False(window.Window.IsFullscreen);
        Assert.Same(cx.App.PrimaryDisplay, window.Window.Display);
    }

    private sealed class AGlobal : IGlobal;

    [Fact]
    public void RemoveGlobalReturnsAndForgetsIt()
    {
        var cx = new TestAppContext(0);
        var global = new AGlobal();
        cx.Update(app => app.SetGlobal(global));
        cx.RunFrame();
        Assert.Same(global, cx.Update(app => app.RemoveGlobal<AGlobal>()));
        Assert.False(cx.Update(app => app.HasGlobal<AGlobal>()));
        Assert.Null(cx.Update(app => app.RemoveGlobal<AGlobal>()));
    }

    private sealed class NestedFocusView : IRender<NestedFocusView>
    {
        public readonly FocusHandle Outer = new();
        public readonly FocusHandle Inner = new();
        public bool InnerPreventsDefault;

        public IIntoElement Render(Window window, Context<NestedFocusView> cx)
        {
            Div inner = Div().WithId("inner").Size(Px(20));
            inner = InnerPreventsDefault
                ? inner.OnMouseDown(MouseButton.Left, (_, w, _) => w.PreventDefault())
                : inner.TrackFocus(Inner);
            return Div().WithId("outer").TrackFocus(Outer).Size(Px(100)).Child(inner);
        }
    }

    [Fact]
    public void ClickingANestedFocusableFocusesTheInnermostAndPreventDefaultStopsFocusTransfer()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new NestedFocusView()));
        NestedFocusView view = cx.Update(app => window.RootView.Read(app));
        window.SimulateClick(new Point<Pixels>(5, 5));
        Assert.Equal(view.Inner.Id, window.Window.FocusedId);

        window.Window.Blur();
        cx.Update(app => window.RootView.Update(app, (v, vcx) =>
        {
            v.InnerPreventsDefault = true;
            vcx.Notify();
        }));
        cx.RunFrame();
        window.DrawIfDirty();
        window.SimulateClick(new Point<Pixels>(5, 5));
        Assert.Null(window.Window.FocusedId);
        window.SimulateClick(new Point<Pixels>(50, 50));
        Assert.Equal(view.Outer.Id, window.Window.FocusedId);
    }

    [Fact]
    public void WithRemSizeAndWithIdScopeTheirValues()
    {
        var cx = new TestAppContext(0);
        var window = Open(cx);
        Window w = window.Window;
        Pixels inside = default;
        GlobalElementId a = default, b = default;
        w.WithRemSize(Px(10), () => inside = w.RemSize);
        Assert.Equal(Px(10), inside);
        Assert.Equal(Px(16), w.RemSize);
        w.WithId("x", () => a = w.CurrentGlobalId);
        w.WithId("x", () => b = w.CurrentGlobalId);
        Assert.Equal(a, b);
        Assert.NotEqual(default, a);
        Assert.Equal(default, w.CurrentGlobalId);
    }

    private sealed record Moved;

    private sealed class MovableView : IRender<MovableView>, IEventEmitter<Moved>
    {
        public readonly List<WindowId> HandledIn = [];

        public IIntoElement Render(Window window, Context<MovableView> cx) => Div().Size(Px(10));
    }

    [Fact]
    public void InCallbacksRunInTheEntitysCurrentWindow()
    {
        // move_entity_between_windows.rs: callbacks registered with the `_in` family follow the
        // entity to the window that rendered it last.
        var cx = new TestAppContext(0);
        cx.App.QuitMode = QuitMode.Explicit;
        var first = cx.OpenWindow((window, app) => app.New<MovableView>(vcx =>
        {
            vcx.SubscribeIn<MovableView, Moved>(vcx.Entity, window, (view, _, _, w, _) => view.HandledIn.Add(w.Id)).Detach();
            return new MovableView();
        }));
        Entity<MovableView> entity = first.RootView;
        cx.Update(app => entity.Update(app, (_, vcx) => vcx.Emit(new Moved())));
        cx.RunFrame();

        var second = cx.OpenWindow((_, _) => entity);
        cx.Update(_ => first.Window.Close());
        cx.RunFrame();
        cx.Update(app => entity.Update(app, (_, vcx) => vcx.Emit(new Moved())));
        cx.RunFrame();

        Assert.Equal([first.Window.Id, second.Window.Id], cx.Update(app => entity.Read(app).HandledIn));
        bool ran = cx.Update(app => entity.Downgrade(app).UpdateIn(app, (_, w, _) => Assert.Equal(second.Window.Id, w.Id)));
        Assert.True(ran);
    }

    private sealed class ListenerView : IRender<ListenerView>
    {
        public readonly List<string> Log = [];
        public readonly FocusHandle Focus = new();

        public IIntoElement Render(Window window, Context<ListenerView> cx) =>
            Div().WithId("outer").Size(Px(100)).TrackFocus(Focus)
                .CaptureAnyMouseDown((e, _, _) => Log.Add($"capture down {e.Button}"))
                .OnAnyMouseDown((e, _, _) => Log.Add($"down {e.Button}"))
                .CaptureAnyMouseUp((_, _, _) => Log.Add("capture up"))
                .OnAnyMouseUp((_, _, _) => Log.Add("up"))
                .CaptureKeyDown((e, _, _) => Log.Add($"capture key {e.Keystroke.Key}"))
                .OnKeyDown((e, _, _) => Log.Add($"key {e.Keystroke.Key}"))
                .CaptureKeyUp((_, _, _) => Log.Add("capture key up"))
                .OnModifiersChanged((e, _, _) => Log.Add($"modifiers {e.Modifiers}"))
                .Child(Div().WithId("inner").Size(Px(50))
                    .OnAnyMouseDown((_, w, _) => Log.Add("inner down"))
                    .TooltipDelay(TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void AnyButtonAndCaptureListenersRunInDispatchOrder()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new ListenerView()));
        ListenerView view = cx.Update(app => window.RootView.Read(app));
        window.Window.Focus(view.Focus);
        window.DrawIfDirty();

        window.SimulateInput(new MouseDownEvent(MouseButton.Right, new Point<Pixels>(10, 10), Modifiers.None));
        window.SimulateInput(new MouseUpEvent(MouseButton.Right, new Point<Pixels>(10, 10), Modifiers.None));
        window.SimulateKeystrokes("a");
        window.SimulateInput(new ModifiersChangedEvent(Modifiers.Shift));

        Assert.Equal(
            ["capture down Right", "inner down", "down Right", "capture up", "up", "capture key a", "key a", "capture key up", "modifiers Shift"],
            view.Log);
    }

    [Fact]
    public void NewStyledHelpersSetTheirFields()
    {
        Div div = Div().FlexGrow0().FlexShrink1().FlexNowrap().SelfBaseline().ContentCenter().ContentNormal()
            .ScrollbarWidth(Px(6)).TextAlign(TextAlign.Right);
        Assert.Equal(0f, div.Style.FlexGrow);
        Assert.Equal(1f, div.Style.FlexShrink);
        Assert.Equal(FlexWrap.NoWrap, div.Style.FlexWrap);
        Assert.Equal(AlignItems.Baseline, div.Style.AlignSelf);
        Assert.Null(div.Style.AlignContent);
        Assert.Equal(TextAlign.Right, div.Style.Text?.TextAlign);
        Assert.Equal(FlexWrap.NoWrap, Div().FlexNowrap().Style.FlexWrap);
        Assert.Equal(AlignItems.FlexStart, Div().SelfFlexStart().Style.AlignSelf);
        Assert.Equal(AlignItems.FlexEnd, Div().SelfFlexEnd().Style.AlignSelf);
        Assert.Equal(1f, Div().FlexGrow1().Style.FlexGrow);
    }
}
