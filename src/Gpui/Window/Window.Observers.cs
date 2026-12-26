using System.Runtime.CompilerServices;

namespace Gpui;

// Window state queries and observers ported from window.rs / app/context.rs: bounds, display,
// observe_window_bounds/activation/appearance, on_window_should_close, replace_root, use_state.
public sealed partial class Window
{
    private readonly List<(ulong Id, Func<Window, App, bool> Callback)> _boundsObservers = [];
    private readonly List<(ulong Id, Func<Window, App, bool> Callback)> _activationObservers = [];
    private readonly List<(ulong Id, Func<Window, App, bool> Callback)> _appearanceObservers = [];
    private Func<Window, App, bool>? _shouldClose;
    private ulong _nextObserverId;

    /// <summary>The window's bounds on screen, in global logical pixels (GPUI's <c>bounds</c>).</summary>
    public Bounds<Pixels> Bounds => PlatformWindow.Bounds;

    /// <summary>Whether the window is windowed, maximized or fullscreen, with its restore bounds (GPUI's <c>window_bounds</c>).</summary>
    public WindowBounds WindowBounds => PlatformWindow.WindowBounds;

    public bool IsFullscreen => PlatformWindow.WindowBounds.Kind == WindowBoundsKind.Fullscreen;

    /// <summary>Whether the mouse is over the window (GPUI's <c>is_window_hovered</c>).</summary>
    public bool IsHovered => PlatformWindow.IsHovered;

    /// <summary>The display showing the window's center, else the primary display (GPUI's <c>display</c>).</summary>
    public IPlatformDisplay? Display
    {
        get
        {
            Point<Pixels> center = Bounds.Center;
            foreach (IPlatformDisplay display in _app.PlatformCore.Displays)
            {
                if (display.Bounds.Contains(center))
                {
                    return display;
                }
            }
            return _app.PlatformCore.PrimaryDisplay;
        }
    }

    private Subscription AddObserver(List<(ulong Id, Func<Window, App, bool> Callback)> list, Func<Window, App, bool> callback)
    {
        ulong id = _nextObserverId++;
        list.Add((id, callback));
        return new Subscription(() => list.RemoveAll(o => o.Id == id));
    }

    private void NotifyObservers(List<(ulong Id, Func<Window, App, bool> Callback)> list)
    {
        if (list.Count == 0 || _disposed)
        {
            return;
        }
        _app.Updating(() =>
        {
            foreach ((ulong id, Func<Window, App, bool> callback) in list.ToArray())
            {
                if (!callback(this, _app))
                {
                    list.RemoveAll(o => o.Id == id);
                }
            }
        });
    }

    /// <summary>Calls <paramref name="callback"/> when the window moves or resizes (GPUI's <c>observe_window_bounds</c>).</summary>
    public Subscription ObserveWindowBounds(Action<Window, App> callback) =>
        AddObserver(_boundsObservers, (w, cx) =>
        {
            callback(w, cx);
            return true;
        });

    /// <summary>Calls <paramref name="callback"/> when the window becomes active or inactive (GPUI's <c>observe_window_activation</c>).</summary>
    public Subscription ObserveWindowActivation(Action<Window, App> callback) =>
        AddObserver(_activationObservers, (w, cx) =>
        {
            callback(w, cx);
            return true;
        });

    /// <summary>Calls <paramref name="callback"/> when the window's light/dark appearance changes (GPUI's <c>observe_window_appearance</c>).</summary>
    public Subscription ObserveWindowAppearance(Action<Window, App> callback) =>
        AddObserver(_appearanceObservers, (w, cx) =>
        {
            callback(w, cx);
            return true;
        });

    internal Subscription ObserveWindowBoundsCore(Func<Window, App, bool> callback) => AddObserver(_boundsObservers, callback);

    internal Subscription ObserveWindowActivationCore(Func<Window, App, bool> callback) => AddObserver(_activationObservers, callback);

    internal Subscription ObserveWindowAppearanceCore(Func<Window, App, bool> callback) => AddObserver(_appearanceObservers, callback);

    /// <summary>
    /// Asks <paramref name="shouldClose"/> whether the window may close when the user closes it (the
    /// title bar button, Alt+F4, the window manager); false keeps it open (GPUI's
    /// <c>on_window_should_close</c>). Replaces the previous callback.
    /// </summary>
    public void OnWindowShouldClose(Func<Window, App, bool> shouldClose) => _shouldClose = shouldClose;

    /// <summary>
    /// Closes the window the way the user's close does: asks the <see cref="OnWindowShouldClose"/> callback first and
    /// closes only if it allows it. App-drawn close buttons (client-side decorations) use this; <see cref="Close"/>
    /// closes without asking.
    /// </summary>
    public void RequestClose()
    {
        if (ShouldClose())
        {
            Close();
        }
    }

    private bool ShouldClose() =>
        _shouldClose is not { } shouldClose || _disposed || _app.Updating(() => shouldClose(this, _app));

    /// <summary>Replaces the root view with one built by <paramref name="build"/> and redraws (GPUI's <c>replace_root</c>).</summary>
    public Entity<TView> ReplaceRoot<TView>(App cx, Func<Window, App, Entity<TView>> build) where TView : class, IRender<TView>
    {
        Entity<TView> view = build(this, cx);
        SetRootView(AnyView.From(view));
        Refresh();
        return view;
    }

    /// <summary>
    /// An entity kept in element state under <paramref name="key"/> (within the current element id
    /// path) for as long as it's used every frame, created with <paramref name="init"/> the first
    /// time; the view being rendered is notified when it notifies (GPUI's <c>use_keyed_state</c>).
    /// </summary>
    public Entity<TState> UseKeyedState<TState>(ElementId key, AppContextBase cx, Func<Window, Context<TState>, TState> init)
        where TState : class
    {
        EntityId? currentView = CurrentView;
        PushElementId(key);
        try
        {
            return WithElementState<KeyedState<TState>, Entity<TState>>(CurrentGlobalId, state =>
            {
                if (state is not null)
                {
                    return (state.Entity, state);
                }
                Entity<TState> entity = cx.New<TState>(scx => init(this, scx));
                if (currentView is { } view)
                {
                    // GPUI notifies the view's entity here. A view keyed on a data entity (an IView such as the
                    // view_example's string-backed Input) would then notify that data entity, and state observing it
                    // (the example's editor) loops forever (upstream hangs too). Re-render the view instead.
                    cx.Observe(entity, (_, app) => app.InvalidateView(view)).Detach();
                }
                var created = new KeyedState<TState>(entity);
                return (entity, created);
            });
        }
        finally
        {
            PopElementId();
        }
    }

    /// <summary>
    /// <see cref="UseKeyedState"/> keyed by the calling source line (GPUI's <c>use_state</c>, which
    /// keys by caller location). Call it once per line and element.
    /// </summary>
    public Entity<TState> UseState<TState>(
        AppContextBase cx,
        Func<Window, Context<TState>, TState> init,
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0) where TState : class =>
        UseKeyedState(ElementId.Named(file, (ulong)line), cx, init);

    /// <summary>Runs <paramref name="draw"/> with <see cref="RemSize"/> set to <paramref name="remSize"/> (unchanged for null), then restores it (GPUI's <c>with_rem_size</c>).</summary>
    public void WithRemSize(Pixels? remSize, Action draw)
    {
        Pixels previous = RemSize;
        if (remSize is { } size)
        {
            RemSize = size;
        }
        try
        {
            draw();
        }
        finally
        {
            RemSize = previous;
        }
    }

    /// <summary>Runs <paramref name="draw"/> with <paramref name="id"/> pushed onto the element id path (GPUI's <c>with_id</c>).</summary>
    public void WithId(ElementId id, Action draw)
    {
        PushElementId(id);
        try
        {
            draw();
        }
        finally
        {
            PopElementId();
        }
    }

    /// <summary>The global id of <paramref name="id"/> under the current element id path (GPUI's <c>with_global_id</c>).</summary>
    public TResult WithGlobalId<TResult>(ElementId id, Func<GlobalElementId, TResult> use)
    {
        PushElementId(id);
        try
        {
            return use(CurrentGlobalId);
        }
        finally
        {
            PopElementId();
        }
    }

    private sealed class KeyedState<TState>(Entity<TState> entity) where TState : class
    {
        public Entity<TState> Entity { get; } = entity;
    }
}
