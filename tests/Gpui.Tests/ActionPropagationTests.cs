namespace Gpui.Tests;

/// <summary>
/// Action propagation as in Rust GPUI (<c>window/dispatch.rs</c> <c>dispatch_action_on_node</c>, <c>app/actions.rs</c>):
/// global capture, element capture (root to focus), element bubble (focus to root), global bubble. A bubble handler
/// stops propagation unless it calls <c>cx.propagate()</c>; a capture handler continues unless it calls
/// <c>cx.stop_propagation()</c>. In a window each global bubble handler (newest first) must propagate to reach the next;
/// without a window they all run until one stops.
/// </summary>
public class ActionPropagationTests
{
    private sealed record Escape : IAction;

    private sealed class Nested : IRender<Nested>
    {
        public readonly FocusHandle Focus = new();
        public readonly List<string> Log = [];
        public bool InnerPropagates;
        public bool CaptureStops;
        public bool OuterCaptures;
        public bool OuterPropagates;

        public IIntoElement Render(Window window, Context<Nested> cx)
        {
            Div outer = Div().SizeFull().KeyContext(Gpui.KeyContext.Parse("Outer"))
                .OnAction<Escape>((_, w, _) =>
                {
                    Log.Add("outer");
                    if (OuterPropagates)
                    {
                        w.Propagate();
                    }
                })
                .OnKeyDown((e, _, _) => Log.Add("keydown " + e.Keystroke.Key));
            if (OuterCaptures)
            {
                outer = outer.CaptureAction<Escape>((_, w, _) =>
                {
                    Log.Add("outer-capture");
                    if (CaptureStops)
                    {
                        w.StopPropagation();
                    }
                });
            }
            return outer.Child(Div().Size(Px(50)).KeyContext(Gpui.KeyContext.Parse("Inner")).TrackFocus(Focus)
                .OnAction<Escape>(cx.Listener<Escape>((view, _, _, vcx) =>
                {
                    view.Log.Add("inner");
                    if (view.InnerPropagates)
                    {
                        vcx.Propagate();
                    }
                })));
        }
    }

    private static (TestAppContext Cx, TestWindowHandle<Nested> Window, Nested View) Open()
    {
        var cx = new TestAppContext(0);
        cx.Update(app => app.BindKeys(KeyBinding.Create("escape", new Escape(), "Inner")));
        var window = cx.OpenWindow((_, app) => app.New(() => new Nested()), new Size<Pixels>(200, 200));
        Nested view = cx.Update(app => window.RootView.Read(app));
        window.Window.Focus(view.Focus);
        cx.RunFrame();
        return (cx, window, view);
    }

    [Fact]
    public void ABubbleHandlerConsumesTheActionByDefault()
    {
        var (_, window, view) = Open();
        window.SimulateKeystrokes("escape");
        Assert.Equal(["inner"], view.Log);
    }

    [Fact]
    public void PropagateFromTheInnerHandlerReachesTheOuterOne()
    {
        var (_, window, view) = Open();
        view.InnerPropagates = true;
        window.SimulateKeystrokes("escape");
        Assert.Equal(["inner", "outer"], view.Log);
    }

    [Fact]
    public void AppPropagateWorksFromAnElementHandler()
    {
        var cx = new TestAppContext(0);
        var log = new List<string>();
        cx.Update(app => app.BindKeys(KeyBinding.Create("escape", new Escape())));
        var focus = new FocusHandle();
        var window = cx.OpenWindow((_, app) => app.New(() => new Lambda(() =>
            Div().SizeFull().OnAction<Escape>((_, _, _) => log.Add("outer"))
                .Child(Div().Size(Px(10)).TrackFocus(focus).OnAction<Escape>((_, _, app) =>
                {
                    log.Add("inner");
                    app.Propagate();
                })))), new Size<Pixels>(100, 100));
        window.Window.Focus(focus);
        cx.RunFrame();
        window.SimulateKeystrokes("escape");
        Assert.Equal(["inner", "outer"], log);
    }

    private sealed class Lambda(Func<IIntoElement> render) : IRender<Lambda>
    {
        public IIntoElement Render(Window window, Context<Lambda> cx) => render();
    }

    [Fact]
    public void CaptureHandlersRunRootFirstAndContinueUnlessStopped()
    {
        var (cx, window, view) = Open();
        view.OuterCaptures = true;
        cx.Update(app => window.RootView.Update(app, (_, c) => c.Notify()));
        cx.RunFrame();
        window.SimulateKeystrokes("escape");
        Assert.Equal(["outer-capture", "inner"], view.Log);

        view.Log.Clear();
        view.CaptureStops = true;
        window.SimulateKeystrokes("escape");
        Assert.Equal(["outer-capture"], view.Log);
    }

    [Fact]
    public void CaptureActionDoesNotConsumeInTheBubblePhase()
    {
        // Rust's capture_action calls cx.propagate() when it's invoked for the bubble phase.
        var (cx, window, view) = Open();
        view.OuterCaptures = true;
        view.InnerPropagates = true;
        cx.Update(app => window.RootView.Update(app, (_, c) => c.Notify()));
        cx.RunFrame();
        window.SimulateKeystrokes("escape");
        Assert.Equal(["outer-capture", "inner", "outer"], view.Log);
    }

    [Fact]
    public void GlobalHandlersAreTheFallbackAndRunNewestFirstUntilOneDoesNotPropagate()
    {
        var (cx, window, view) = Open();
        view.InnerPropagates = true;
        var log = new List<string>();
        cx.Update(app =>
        {
            app.OnAction<Escape>((_, _) => log.Add("global-1"));
            app.OnAction<Escape>((_, _) => log.Add("global-2"));
        });

        // The outer div consumes it: no global handler runs.
        window.SimulateKeystrokes("escape");
        Assert.Empty(log);

        // When the focus path propagates, the newest global handler runs; it propagates, so the next one runs
        // and consumes it.
        cx.Update(app => app.OnAction<Escape>((_, a) =>
        {
            log.Add("global-3");
            a.Propagate();
        }));
        view.Log.Clear();
        view.OuterPropagates = true;
        cx.DispatchAction(window.Window.Id, new Escape());
        Assert.Equal(["inner", "outer"], view.Log);
        Assert.Equal(["global-3", "global-2"], log);
    }

    [Fact]
    public void GlobalHandlersInAWindowStopAfterTheFirstUnlessItPropagates()
    {
        var cx = new TestAppContext(0);
        var log = new List<string>();
        cx.Update(app =>
        {
            app.OnAction<Escape>((_, _) => log.Add("global-1"));
            app.OnAction<Escape>((_, _) => log.Add("global-2"));
        });
        var window = cx.OpenWindow((_, app) => app.New(() => new Nested()), new Size<Pixels>(200, 200));
        cx.RunFrame();

        cx.DispatchAction(window.Window.Id, new Escape());
        Assert.Equal(["global-2"], log);

        log.Clear();
        cx.Update(app => app.OnAction<Escape>((_, a) =>
        {
            log.Add("global-3");
            a.Propagate();
        }));
        cx.DispatchAction(window.Window.Id, new Escape());
        Assert.Equal(["global-3", "global-2"], log);
    }

    [Fact]
    public void WithoutAWindowEveryGlobalHandlerRunsUntilOneStops()
    {
        var cx = new TestAppContext(0);
        var log = new List<string>();
        cx.Update(app =>
        {
            app.OnAction<Escape>((_, _) => log.Add("global-1"));
            app.OnAction<Escape>((_, a) =>
            {
                log.Add("global-2");
                a.StopPropagation();
            });
            app.OnAction<Escape>((_, _) => log.Add("global-3"));
        });
        cx.Update(app => app.DispatchAction(new Escape()));
        Assert.Equal(["global-3", "global-2"], log);
    }

    [Fact]
    public void AKeyBindingWhoseHandlersAllPropagateFallsThroughToKeyListeners()
    {
        // Rust: the keystroke goes on to key listeners (and typing) when every binding's action propagated.
        var (_, window, view) = Open();
        window.SimulateKeystrokes("escape");
        Assert.Equal(["inner"], view.Log);

        view.Log.Clear();
        view.InnerPropagates = true;
        view.OuterPropagates = true;
        window.SimulateKeystrokes("escape");
        Assert.Equal(["inner", "outer", "keydown escape"], view.Log);
    }

    [Fact]
    public void DispatchActionReportsWhetherAHandlerStoppedPropagation()
    {
        var o = Open();
        var (cx, window, view) = (o.Cx, o.Window, o.View);
        Assert.True(cx.Update(app => window.Window.DispatchAction(new Escape())));
        view.InnerPropagates = true;
        view.OuterPropagates = true;
        Assert.False(cx.Update(app => window.Window.DispatchAction(new Escape())));
        Assert.Equal(["inner", "inner", "outer"], view.Log);
    }
}
