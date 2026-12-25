namespace Gpui;

// App-level observers and helpers ported from app.rs: on_window_closed, observe_new,
// remove_global, prompt_for_paths/prompt_for_new_path.
public sealed partial class App
{
    private readonly List<(ulong Id, Action<App, WindowId> Callback)> _windowClosedObservers = [];
    private readonly Dictionary<Type, List<(ulong Id, Action<object, Window?, App> Callback)>> _newEntityObservers = [];
    private readonly List<Window> _windowUpdateStack = [];
    private ulong _nextObserverId;

    // The window each entity was last drawn in, or created in (GPUI's `current_window_by_entity`).
    private readonly Dictionary<EntityId, WindowId> _currentWindowByEntity = [];

    /// <summary>Records that <paramref name="window"/>'s last frame accessed <paramref name="entity"/>.</summary>
    internal void SetCurrentWindow(EntityId entity, WindowId window) => _currentWindowByEntity[entity] = window;

    /// <summary>Gives <paramref name="entity"/> a current window if it has none yet (GPUI's <c>ensure_window</c>).</summary>
    internal void EnsureWindow(EntityId entity, WindowId window) => _currentWindowByEntity.TryAdd(entity, window);

    private void ForgetWindow(WindowId window)
    {
        List<EntityId>? stale = null;
        foreach ((EntityId entity, WindowId current) in _currentWindowByEntity)
        {
            if (current == window)
            {
                (stale ??= []).Add(entity);
            }
        }
        if (stale is not null)
        {
            foreach (EntityId entity in stale)
            {
                _currentWindowByEntity.Remove(entity);
            }
        }
    }

    /// <summary>
    /// Runs <paramref name="update"/> in <paramref name="entity"/>'s current window: the last window that
    /// drew it, else the one it was created in. Returns false if it has none or that window closed
    /// (GPUI's <c>with_window</c>).
    /// </summary>
    public bool WithWindow(EntityId entity, Action<Window, App> update)
    {
        if (!_currentWindowByEntity.TryGetValue(entity, out WindowId id) || GetWindow(id) is null)
        {
            return false;
        }
        UpdateWindow(id, (w, app) =>
        {
            update(w, app);
            return 0;
        });
        return true;
    }

    /// <summary>
    /// Calls <paramref name="callback"/> after a window closes, once it's gone from <see cref="Windows"/>
    /// (GPUI's <c>on_window_closed</c>).
    /// </summary>
    public Subscription OnWindowClosed(Action<App, WindowId> callback)
    {
        ulong id = _nextObserverId++;
        _windowClosedObservers.Add((id, callback));
        return new Subscription(() => _windowClosedObservers.RemoveAll(o => o.Id == id));
    }

    private void NotifyWindowClosed(WindowId window)
    {
        ForgetWindow(window);
        if (_windowClosedObservers.Count == 0)
        {
            return;
        }
        foreach ((_, Action<App, WindowId> callback) in _windowClosedObservers.ToArray())
        {
            callback(this, window);
        }
    }

    /// <summary>
    /// Calls <paramref name="callback"/> for every entity of type <typeparamref name="T"/> created from
    /// now on, right after the update that created it, with the window it was created in, if any
    /// (GPUI's <c>observe_new</c>).
    /// </summary>
    public Subscription ObserveNew<T>(Action<T, Window?, Context<T>> callback) where T : class
    {
        if (!_newEntityObservers.TryGetValue(typeof(T), out var list))
        {
            list = [];
            _newEntityObservers.Add(typeof(T), list);
        }
        ulong id = _nextObserverId++;
        list.Add((id, (entity, window, app) => app.UpdateEntity((Entity<T>)entity, (state, cx) => callback(state, window, cx))));
        return new Subscription(() => list.RemoveAll(o => o.Id == id));
    }

    private void NotifyEntityCreated<T>(Entity<T> entity) where T : class
    {
        Window? window = OpenWindowOrNull(DrawingWindow ?? (_windowUpdateStack.Count > 0 ? _windowUpdateStack[^1] : null));
        if (window is not null)
        {
            // Seeded from the creation context so `WithWindow` works before the entity is drawn.
            _currentWindowByEntity[entity.EntityId] = window.Id;
        }
        if (!_newEntityObservers.TryGetValue(typeof(T), out var list) || list.Count == 0)
        {
            return;
        }
        var observers = list.ToArray();
        DeferCore(app =>
        {
            // A creation window that closed before delivery reaches observers as null (upstream #890).
            Window? creationWindow = app.OpenWindowOrNull(window);
            foreach ((_, Action<object, Window?, App> callback) in observers)
            {
                callback(entity, creationWindow, app);
            }
        });
    }

    private Window? OpenWindowOrNull(Window? window) =>
        window is not null && ReferenceEquals(GetWindow(window.Id), window) ? window : null;

    /// <summary>Removes the global of type <typeparamref name="TGlobal"/> and returns it, or null if none was set.</summary>
    public TGlobal? RemoveGlobal<TGlobal>() where TGlobal : class, IGlobal =>
        _globals.Remove(typeof(TGlobal), out object? value) ? (TGlobal)value : null;

    /// <summary>Shows the platform's open dialog; completes with the chosen paths, or null if cancelled or unavailable.</summary>
    public Task<IReadOnlyList<string>?> PromptForPaths(PathPromptOptions options) => PlatformCore.PromptForPaths(options);

    /// <summary>Shows the platform's save dialog; completes with the chosen path, or null if cancelled or unavailable.</summary>
    public Task<string?> PromptForNewPath(string directory, string? suggestedName = null) => PlatformCore.PromptForNewPath(directory, suggestedName);
}
