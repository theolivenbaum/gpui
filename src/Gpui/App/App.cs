using Gpui.Scheduler;

namespace Gpui;

/// <summary>
/// The application: owns every entity, window and global, and runs effects (notifications,
/// events, deferred callbacks) after each top-level update. Lives on the main thread.
/// </summary>
public sealed partial class App : AppContextBase
{
    private readonly Queue<Effect> _pendingEffects = new();
    private readonly HashSet<EntityId> _pendingNotifications = [];
    private readonly HashSet<Type> _pendingGlobalNotifications = [];
    private readonly SubscriberSet<EntityId, Func<App, bool>> _observers = new();
    private readonly SubscriberSet<EntityId, (Type EventType, Func<object, App, bool> Handler)> _eventListeners = new();
    private readonly Dictionary<EntityId, List<Action<object, App>>> _releaseListeners = [];
    private readonly SubscriberSet<Type, Func<App, bool>> _globalObservers = new();
    private readonly Dictionary<Type, object> _globals = [];
    private readonly Dictionary<WindowId, Window> _windows = [];
    private readonly List<Action<App>> _quitHandlers = [];
    private int _pendingUpdates;
    private bool _flushingEffects;
    private ulong _nextWindowId = 1;

    public App(IPlatform platform)
    {
        PlatformCore = platform;
        ForegroundExecutorCore = new ForegroundExecutor(platform.Dispatcher);
        BackgroundExecutorCore = new BackgroundExecutor(platform.Dispatcher);
        TextSystemCore = new TextSystem(platform.TextSystem);
        Keymap = new Keymap();
        AsyncApp = new AsyncApp(this);
        SyncedAnimationEpoch = ForegroundExecutorCore.Now;
        InitAppMenus();
        InitPlatformSettings();
        InitPower();
        InitLifecycle();
        HotReload.Register(this);
    }

    internal override App Core => this;

    internal IPlatform PlatformCore { get; }
    internal ForegroundExecutor ForegroundExecutorCore { get; }
    internal BackgroundExecutor BackgroundExecutorCore { get; }
    internal TextSystem TextSystemCore { get; }
    internal EntityMap Entities { get; } = new();

    /// <summary>The window whose frame is being drawn: entity reads and updates are recorded into it.</summary>
    internal Window? DrawingWindow { get; set; }

    public Keymap Keymap { get; }

    /// <summary>The drag in progress, started by an element's <c>OnDrag</c> (GPUI's <c>cx.active_drag</c>).</summary>
    public ActiveDrag? ActiveDrag { get; internal set; }

    public bool HasActiveDrag => ActiveDrag is not null;

    /// <summary>The dragged value if a drag of type <typeparamref name="T"/> is in progress.</summary>
    public T? ActiveDragValue<T>() where T : class => ActiveDrag?.Value as T;

    /// <summary>Cancels the drag in progress without dropping it.</summary>
    public void StopActiveDrag(Window window)
    {
        if (ActiveDrag is not null)
        {
            ActiveDrag = null;
            window.Refresh();
        }
    }

    public AsyncApp AsyncApp { get; }

    public bool IsQuitting { get; private set; }

    public IReadOnlyCollection<Window> Windows => _windows.Values;

    public int EntityCount => Entities.Count;

    // ---- Entities --------------------------------------------------------------------------

    internal Entity<T> NewEntity<T>(Func<Context<T>, T> build) where T : class
    {
        return Updating(() =>
        {
            // Reserve the slot first so the builder can capture its own handle.
            (EntitySlot slot, EntityToken token) = Entities.Insert(Placeholder.Instance);
            var entity = new Entity<T>(token);
            Context<T> cx = ContextFor(slot, entity);
            slot.Leased = true;
            try
            {
                slot.State = build(cx);
            }
            finally
            {
                slot.Leased = false;
            }
            NotifyEntityCreated(entity);
            return entity;
        });
    }

    private sealed class Placeholder
    {
        public static readonly Placeholder Instance = new();
    }

    internal T ReadEntity<T>(Entity<T> entity) where T : class
    {
        EntitySlot slot = Entities.Get(entity.EntityId);
        DrawingWindow?.RecordAccessedEntity(slot.Id);
        if (slot.Leased)
        {
            throw new InvalidOperationException($"Cannot read {typeof(T).Name} while it is being updated.");
        }
        return (T)slot.State!;
    }

    internal void UpdateEntity<T>(Entity<T> entity, Action<T, Context<T>> update) where T : class =>
        UpdateEntity(entity, (state, cx) =>
        {
            update(state, cx);
            return 0;
        });

    internal TResult UpdateEntity<T, TResult>(Entity<T> entity, Func<T, Context<T>, TResult> update) where T : class
    {
        _pendingUpdates++;
        EntitySlot slot = Entities.Get(entity.EntityId);
        DrawingWindow?.RecordAccessedEntity(slot.Id);
        if (slot.Leased)
        {
            _pendingUpdates--;
            throw new InvalidOperationException($"Cannot update {typeof(T).Name} while it is already being updated.");
        }
        slot.Leased = true;
        TResult result;
        try
        {
            result = update((T)slot.State!, ContextFor(slot, entity));
        }
        finally
        {
            slot.Leased = false;
            _pendingUpdates--;
        }
        if (_pendingUpdates == 0)
        {
            FlushEffects();
        }
        return result;
    }

    private Context<T> ContextFor<T>(EntitySlot slot, Entity<T> entity) where T : class
    {
        if (slot.Context is Context<T> cached)
        {
            return cached;
        }
        var cx = new Context<T>(this, new WeakEntity<T>(slot.Id, slot.Token));
        slot.Context = cx;
        return cx;
    }

    /// <summary>Runs <paramref name="work"/> as one update: effects flush once at the end.</summary>
    public TResult Updating<TResult>(Func<TResult> work)
    {
        _pendingUpdates++;
        TResult result;
        try
        {
            result = work();
        }
        finally
        {
            _pendingUpdates--;
        }
        if (_pendingUpdates == 0)
        {
            FlushEffects();
        }
        return result;
    }

    public void Updating(Action work)
    {
        _pendingUpdates++;
        try
        {
            work();
        }
        finally
        {
            _pendingUpdates--;
        }
        if (_pendingUpdates == 0)
        {
            FlushEffects();
        }
    }

    /// <summary>
    /// Forces a GC so entities without strong handles are released now. Releases otherwise
    /// happen whenever the GC notices. Intended for tests and leak checks.
    /// </summary>
    public void CollectReleasedEntities()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Updating(() => { });
    }

    private void ReleaseDroppedFocusHandles()
    {
        foreach (Window window in _windows.Values)
        {
            window.BlurIfFocusReleased();
        }
    }

    private void ReleaseDroppedEntities()
    {
        while (Entities.TryTakeReleased(out EntitySlot? slot))
        {
            _observers.RemoveKey(slot.Id);
            _eventListeners.RemoveKey(slot.Id);
            if (_releaseListeners.Remove(slot.Id, out List<Action<object, App>>? listeners) && slot.State is { } state)
            {
                // A snapshot: a listener may unsubscribe others (an Observation completing drops its subscriptions).
                foreach (Action<object, App> listener in listeners.ToArray())
                {
                    listener(state, this);
                }
            }
            if (slot.State is IDisposable disposable)
            {
                disposable.Dispose();
            }
            slot.State = null;
            slot.Context = null;
        }
    }

    // ---- Effects ---------------------------------------------------------------------------

    private abstract record Effect
    {
        public sealed record Notify(EntityId Emitter) : Effect;
        public sealed record Emit(EntityId Emitter, Type EventType, object Event) : Effect;
        public sealed record RefreshWindows : Effect;
        public sealed record NotifyGlobalObservers(Type GlobalType) : Effect;
        public sealed record Defer(Action<App> Callback) : Effect;
    }

    internal void NotifyCore(EntityId entityId)
    {
        foreach (Window window in _windows.Values)
        {
            window.InvalidateIfRendered(entityId);
        }
        if (_pendingNotifications.Add(entityId))
        {
            PushEffect(new Effect.Notify(entityId));
        }
    }

    /// <summary>Whether the app holds notification state for <paramref name="entityId"/> (tests: upstream #799).</summary>
    internal bool HasNotificationEntry(EntityId entityId) => _pendingNotifications.Contains(entityId);

    /// <summary>Re-renders <paramref name="view"/> in the windows showing it, without notifying its observers.</summary>
    internal void InvalidateView(EntityId view)
    {
        foreach (Window window in _windows.Values)
        {
            window.InvalidateIfRendered(view);
        }
        if (_pendingUpdates == 0)
        {
            FlushEffects();
        }
    }

    internal void EmitCore(EntityId emitter, Type eventType, object evt) => PushEffect(new Effect.Emit(emitter, eventType, evt));

    internal void DeferCore(Action<App> callback) => PushEffect(new Effect.Defer(callback));

    internal void RefreshCore() => PushEffect(new Effect.RefreshWindows());

    private void PushEffect(Effect effect)
    {
        _pendingEffects.Enqueue(effect);
        if (_pendingUpdates == 0)
        {
            FlushEffects();
        }
    }

    private void FlushEffects()
    {
        if (_flushingEffects)
        {
            return;
        }
        _flushingEffects = true;
        _pendingUpdates++;
        try
        {
            while (true)
            {
                ReleaseDroppedEntities();
                ReleaseDroppedFocusHandles();
                if (_pendingEffects.TryDequeue(out Effect? effect))
                {
                    Apply(effect);
                    continue;
                }

                // Port-only opt-in (TestFrameDelivery.AfterEveryUpdate): draw dirty windows as effects settle, as GPUI's
                // test mode did before upstream 31cacde. By default windows only schedule a frame, as on every platform.
                if (DrawDirtyWindowsOnFlush)
                {
                    foreach (Window window in _windows.Values.ToArray())
                    {
                        if (window.IsDirty)
                        {
                            window.Draw();
                        }
                    }
                }
                if (_pendingEffects.Count == 0)
                {
                    foreach (Window window in _windows.Values)
                    {
                        if (window.IsDirty)
                        {
                            window.PlatformWindow.RequestFrame();
                        }
                    }
                    break;
                }
            }
        }
        finally
        {
            _pendingUpdates--;
            _flushingEffects = false;
        }
    }

    private void Apply(Effect effect)
    {
        switch (effect)
        {
            case Effect.Notify notify:
                _pendingNotifications.Remove(notify.Emitter);
                _observers.Retain(notify.Emitter, handler => handler(this));
                break;
            case Effect.Emit emit:
                _eventListeners.Retain(emit.Emitter, listener => listener.EventType != emit.EventType || listener.Handler(emit.Event, this));
                break;
            case Effect.RefreshWindows:
                foreach (Window window in _windows.Values)
                {
                    window.Refresh();
                }
                break;
            case Effect.NotifyGlobalObservers notify:
                _pendingGlobalNotifications.Remove(notify.GlobalType);
                _globalObservers.Retain(notify.GlobalType, handler => handler(this));
                break;
            case Effect.Defer defer:
                defer.Callback(this);
                break;
            default:
                throw new InvalidOperationException($"Unknown effect {effect}.");
        }
    }

    // New subscribers activate after effects already queued, as in Rust, so they don't see
    // notifications that happened before they subscribed.
    internal Subscription ObserveCore(EntityId emitter, Func<App, bool> handler) =>
        _observers.Insert(emitter, handler, DeferCore);

    internal Subscription SubscribeCore(EntityId emitter, Type eventType, Func<object, App, bool> handler) =>
        _eventListeners.Insert(emitter, (eventType, handler), DeferCore);

    /// <summary>How many observers, event listeners and release listeners <paramref name="entity"/> has (for tests).</summary>
    internal (int Observers, int EventListeners, int ReleaseListeners) ListenerCounts(EntityId entity) =>
        (_observers.Count(entity), _eventListeners.Count(entity), _releaseListeners.TryGetValue(entity, out List<Action<object, App>>? list) ? list.Count : 0);

    internal Subscription ObserveReleaseCore(EntityId entity, Action<object, App> callback)
    {
        if (!_releaseListeners.TryGetValue(entity, out List<Action<object, App>>? list))
        {
            list = [];
            _releaseListeners.Add(entity, list);
        }
        list.Add(callback);
        var app = new WeakReference<App>(this);
        return new Subscription(() =>
        {
            list.Remove(callback);
            if (list.Count == 0 && app.TryGetTarget(out App? target) && target._releaseListeners.TryGetValue(entity, out List<Action<object, App>>? current) && current == list)
            {
                target._releaseListeners.Remove(entity);
            }
        });
    }

    // ---- Globals ---------------------------------------------------------------------------

    internal TGlobal SetGlobalCore<TGlobal>(TGlobal value) where TGlobal : class, IGlobal
    {
        _globals[typeof(TGlobal)] = value;
        NotifyGlobal(typeof(TGlobal));
        return value;
    }

    internal TGlobal GlobalCore<TGlobal>() where TGlobal : class, IGlobal =>
        TryGlobalCore<TGlobal>() ?? throw new InvalidOperationException($"No global of type {typeof(TGlobal).Name} has been set.");

    internal TGlobal? TryGlobalCore<TGlobal>() where TGlobal : class, IGlobal => _globals.TryGetValue(typeof(TGlobal), out object? value) ? (TGlobal)value : null;

    internal void UpdateGlobalCore<TGlobal>(Action<TGlobal, App> update) where TGlobal : class, IGlobal
    {
        Updating(() => update(GlobalCore<TGlobal>(), this));
        NotifyGlobal(typeof(TGlobal));
    }

    internal Subscription ObserveGlobalCore<TGlobal>(Action<App> callback) where TGlobal : class, IGlobal =>
        _globalObservers.Insert(typeof(TGlobal), app =>
        {
            callback(app);
            return true;
        }, DeferCore);

    private void NotifyGlobal(Type type)
    {
        if (_pendingGlobalNotifications.Add(type))
        {
            PushEffect(new Effect.NotifyGlobalObservers(type));
        }
    }

    // ---- Async -----------------------------------------------------------------------------

    internal Task SpawnCore(Func<AsyncApp, Task> work) => ForegroundExecutorCore.Spawn(() => work(AsyncApp));

    internal Task<TResult> SpawnCore<TResult>(Func<AsyncApp, Task<TResult>> work) => ForegroundExecutorCore.Spawn(() => work(AsyncApp));

    // ---- Windows ---------------------------------------------------------------------------

    internal Task<WindowHandle<TView>> OpenWindowCore<TView>(WindowOptions options, Func<Window, App, Entity<TView>> buildRootView)
        where TView : class, IRender<TView>
    {
        WindowHandle<TView> handle = Updating(() =>
        {
            var id = new WindowId(_nextWindowId++);
            var window = new Window(id, options, this);
            _windows.Add(id, window);
            Entity<TView> root = buildRootView(window, this);
            window.SetRootView(new AnyView(root.ToAny(), RenderThunk<TView>.Instance));
            window.Invalidate();
            // Draw once before returning (Rust's open_window_sync), so a new window always has a rendered frame.
            window.Draw();
            return new WindowHandle<TView>(id);
        });
        return Task.FromResult(handle);
    }

    public Window? GetWindow(WindowId id) => _windows.GetValueOrDefault(id);

    public TResult UpdateWindow<TResult>(WindowId id, Func<Window, App, TResult> update)
    {
        Window window = _windows.GetValueOrDefault(id) ?? throw new InvalidOperationException($"Window {id.Value} is closed.");
        return Updating(() =>
        {
            _windowUpdateStack.Add(window);
            try
            {
                return update(window, this);
            }
            finally
            {
                _windowUpdateStack.RemoveAt(_windowUpdateStack.Count - 1);
            }
        });
    }

    internal void RemoveWindow(WindowId id)
    {
        if (_windows.Remove(id, out Window? window))
        {
            EndPlatformDrag(id);
            window.Dispose();
            NotifyWindowClosed(id);
        }
        if (_windows.Count == 0 && QuitsOnLastWindowClosed())
        {
            Quit();
        }
    }

    private bool QuitsOnLastWindowClosed() => QuitMode switch
    {
        QuitMode.Default => PlatformCore.QuitsAfterLastWindowByDefault,
        QuitMode.LastWindowClosed => true,
        QuitMode.Explicit => false,
    };

    /// <summary>When the app quits on its own; Rust's default, <see cref="QuitMode.Default"/>, lets the platform decide.</summary>
    public QuitMode QuitMode { get; set; } = QuitMode.Default;

    public void OnQuit(Action<App> handler) => _quitHandlers.Add(handler);

    /// <summary>Whether the app is running its quit handlers (Rust's quitting phase: <see cref="AppAccessError.Quitting"/>).</summary>
    internal bool RunningQuitHandlers { get; private set; }

    /// <summary>Whether flushing effects draws dirty windows synchronously (see <c>TestFrameDelivery.AfterEveryUpdate</c>).</summary>
    internal bool DrawDirtyWindowsOnFlush { get; set; }

    /// <summary>How many effects are queued (for tests: zero between updates).</summary>
    internal int PendingEffectCount => _pendingEffects.Count;

    /// <summary>Whether an update is in progress (effects flush when it returns).</summary>
    internal bool IsUpdating => _pendingUpdates > 0;

    /// <summary>Asks the platform to leave its run loop.</summary>
    public void Quit()
    {
        if (IsQuitting)
        {
            return;
        }
        RunningQuitHandlers = true;
        try
        {
            foreach (Action<App> handler in _quitHandlers.ToArray())
            {
                handler(this);
            }
        }
        finally
        {
            RunningQuitHandlers = false;
        }
        IsQuitting = true;
        PlatformCore.Quit();
    }

    /// <summary>Brings the app to the foreground.</summary>
    public void Activate(bool ignoringOtherApps) => PlatformCore.Activate(ignoringOtherApps);

    public IReadOnlyList<IPlatformDisplay> Displays => PlatformCore.Displays;

    public IPlatformDisplay? PrimaryDisplay => PlatformCore.PrimaryDisplay;

    /// <summary>Reads data from the given clipboard (Rust's <c>read_clipboard</c>).</summary>
    public ClipboardItem? ReadClipboard(ClipboardKind kind) => PlatformCore.ReadClipboard(kind);

    /// <summary>
    /// Reads data from the given clipboard, completing once the contents are available (Rust's
    /// <c>read_clipboard_async</c>). Prefer it in code that can await: platforms whose clipboard access is asynchronous
    /// can only answer here.
    /// </summary>
    public Task<ClipboardItem?> ReadClipboardAsync(ClipboardKind kind) => PlatformCore.ReadClipboardAsync(kind);

    /// <summary>Writes data to the given clipboard (Rust's <c>write_clipboard</c>).</summary>
    public void WriteClipboard(ClipboardKind kind, ClipboardItem item) => PlatformCore.WriteClipboard(kind, item);

    /// <summary>Writes data to the standard clipboard.</summary>
    [Obsolete("Use WriteClipboard(ClipboardKind.Standard, item).")]
    public void WriteToClipboard(ClipboardItem item) => WriteClipboard(ClipboardKind.Standard, item);

    /// <summary>Reads data from the standard clipboard.</summary>
    [Obsolete("Use ReadClipboard(ClipboardKind.Standard).")]
    public ClipboardItem? ReadFromClipboard() => ReadClipboard(ClipboardKind.Standard);

    /// <summary>Ranks the image formats clipboard reads prefer when a source offers several (Rust's <c>set_clipboard_image_preferences</c>).</summary>
    public void SetClipboardImagePreferences(ClipboardImagePreferences preferences) => PlatformCore.SetClipboardImagePreferences(preferences);

    public void OpenUrl(string url) => PlatformCore.OpenUrl(url);

    // ---- Actions ---------------------------------------------------------------------------

    /// <summary>Adds key bindings and redraws the windows (Rust's <c>bind_keys</c>).</summary>
    public void BindKeys(params KeyBinding[] bindings)
    {
        Keymap.Add(bindings);
        RefreshCore();
    }

    private readonly Dictionary<Type, List<Action<IAction, App>>> _globalActionListeners = [];

    /// <summary>
    /// Registers an app-level handler, run at the end of the bubble phase for actions no focused element took (Rust's
    /// <c>App::on_action</c>). Handlers run newest first; in a window each must call <see cref="Propagate"/> to reach
    /// the next, without one they run until one calls <see cref="StopPropagation"/>.
    /// </summary>
    public void OnAction<TAction>(Action<TAction, App> handler) where TAction : IAction
    {
        if (!_globalActionListeners.TryGetValue(typeof(TAction), out List<Action<IAction, App>>? list))
        {
            list = [];
            _globalActionListeners.Add(typeof(TAction), list);
        }
        list.Add((action, app) => handler((TAction)action, app));
    }

    internal bool HasGlobalActionListener(Type actionType) =>
        _globalActionListeners.TryGetValue(actionType, out List<Action<IAction, App>>? list) && list.Count > 0;

    private IReadOnlyList<Menu>? _menus;

    internal IReadOnlyList<Menu>? MenusCore => _menus;

    internal void SetMenusCore(IReadOnlyList<Menu> menus)
    {
        _menus = menus;
        PlatformCore.InstallMenus(menus, Keymap);
    }

    /// <summary>The active window, if the platform reports one.</summary>
    public Window? ActiveWindow => _windows.Values.FirstOrDefault(w => w.IsActive);

    /// <summary>Wires native menus to action dispatch (GPUI's <c>init_app_menus</c>).</summary>
    private void InitAppMenus() => PlatformCore.SetAppMenuCallbacks(new AppMenuCallbacks
    {
        OnWillOpen = () => ForegroundExecutorCore.Spawn(() =>
        {
            Updating(() =>
            {
                foreach (Window window in _windows.Values)
                {
                    window.ClearPendingKeystrokes();
                }
            });
            return Task.CompletedTask;
        }),
        Validate = action =>
        {
            if (ActiveWindow is { } window)
            {
                return new MenuCommandState(window.IsActionAvailable(action), window.HighestPrecedenceBindingForAction(action));
            }
            return new MenuCommandState(HasGlobalActionListener(action.GetType()), Keymap.HighestPrecedenceBindingFor(action, []));
        },
        OnAction = action => ForegroundExecutorCore.Spawn(() =>
        {
            if (ActiveWindow is { } window)
            {
                Updating(() => window.DispatchAction(action));
            }
            else
            {
                DispatchGlobalAction(action);
            }
            return Task.CompletedTask;
        }),
    });

    /// <summary>
    /// Dispatches <paramref name="action"/> to the active window's focused element, or with no active window to the
    /// app-level handlers (Rust's <c>App::dispatch_action</c>). Without a window every app-level handler runs, newest
    /// first, until one calls <see cref="StopPropagation"/>.
    /// </summary>
    public void DispatchAction(IAction action)
    {
        if (ActiveWindow is { } window)
        {
            Updating(() => window.DispatchAction(action));
            return;
        }
        DispatchGlobalAction(action);
    }

    internal void DispatchGlobalAction(IAction action) => Updating(() =>
    {
        bool outer = _propagateEvent;
        Propagate();
        DispatchGlobalActionBubble(action, window: null);
        _propagateEvent = outer;
    });

    /// <summary>
    /// Rust's <c>dispatch_global_action_phase</c> for the bubble phase: handlers run newest first. In a window each one
    /// stops propagation unless it calls <see cref="Propagate"/>; without one they run until one stops it.
    /// </summary>
    internal void DispatchGlobalActionBubble(IAction action, Window? window)
    {
        if (!_globalActionListeners.TryGetValue(action.GetType(), out List<Action<IAction, App>>? list) || list.Count == 0)
        {
            return;
        }
        Action<IAction, App>[] listeners = list.ToArray();
        for (int i = listeners.Length - 1; i >= 0; i--)
        {
            if (window is not null)
            {
                StopPropagation();
            }
            listeners[i](action, this);
            if (!_propagateEvent)
            {
                break;
            }
        }
    }

    private bool _propagateEvent = true;

    /// <summary>Whether the event or action being dispatched still goes on to further listeners.</summary>
    internal bool IsPropagating => _propagateEvent;

    internal void SetPropagating(bool propagate) => _propagateEvent = propagate;

    /// <summary>
    /// Stops the event or action being dispatched from reaching further listeners (Rust's <c>stop_propagation</c>):
    /// mouse listeners below, key and action listeners higher in the tree, later app-level action handlers.
    /// </summary>
    public void StopPropagation() => _propagateEvent = false;

    /// <summary>
    /// Lets the action being handled go on to the next handler (Rust's <c>propagate</c>): bubble-phase action handlers,
    /// and app-level handlers while a window dispatches, stop propagation unless they call this.
    /// </summary>
    public void Propagate() => _propagateEvent = true;

    private sealed class RenderThunk<TView> : IViewRenderer where TView : class, IRender<TView>
    {
        public static readonly RenderThunk<TView> Instance = new();

        public IIntoElement Render(AnyEntity entity, Window window, App app) =>
            app.UpdateEntity(entity.Downcast<TView>(), (view, cx) => view.Render(window, cx));
    }
}

/// <summary>When the application quits on its own (Rust's <c>QuitMode</c>).</summary>
public enum QuitMode : byte
{
    /// <summary>
    /// Follow the platform's convention (<see cref="IPlatform.QuitsAfterLastWindowByDefault"/>): quit when the last
    /// window closes on Windows and Linux, and only when asked on macOS.
    /// </summary>
    Default,

    /// <summary>Quit automatically when the last window is closed.</summary>
    LastWindowClosed,

    /// <summary>Quit only when <see cref="App.Quit"/> is called.</summary>
    Explicit,
}
