namespace Gpui;

/// <summary>
/// The context passed while updating an entity of type <typeparamref name="T"/>. It offers
/// everything <see cref="AppContextBase"/> does plus operations on the entity itself.
/// One instance is cached per entity, so updates don't allocate.
/// </summary>
public sealed class Context<T> : AppContextBase where T : class
{
    private readonly App _app;

    internal Context(App app, WeakEntity<T> weak)
    {
        _app = app;
        WeakEntity = weak;
    }

    internal override App Core => _app;

    public App App => _app;

    /// <summary>A strong handle to this entity. The cached context itself only holds a weak one.</summary>
    public Entity<T> Entity => WeakEntity.Upgrade() ?? throw new InvalidOperationException($"{typeof(T).Name} was released.");

    public WeakEntity<T> WeakEntity { get; }

    public EntityId EntityId => WeakEntity.EntityId;

    /// <summary>Lets the action being handled go on to the next handler (Rust's <c>cx.propagate()</c>, <see cref="App.Propagate"/>).</summary>
    public void Propagate() => _app.Propagate();

    /// <summary>Stops the event or action being dispatched (Rust's <c>cx.stop_propagation()</c>, <see cref="App.StopPropagation"/>).</summary>
    public void StopPropagation() => _app.StopPropagation();

    /// <summary>Marks this entity as changed so observers run and windows that render it redraw.</summary>
    public void Notify() => _app.NotifyCore(EntityId);

    /// <summary>Emits an event to subscribers of this entity.</summary>
    public void Emit<TEvent>(TEvent evt) where TEvent : notnull => _app.EmitCore(EntityId, typeof(TEvent), evt);

    /// <summary>Observes another entity; the callback receives this entity's state and context.</summary>
    public Subscription Observe<TOther>(Entity<TOther> other, Action<T, Entity<TOther>, Context<T>> callback) where TOther : class
    {
        WeakEntity<T> self = WeakEntity;
        WeakEntity<TOther> weakOther = other.Downgrade(this);
        return _app.ObserveCore(other.EntityId, app =>
        {
            if (!self.TryUpgrade(out Entity<T> me) || !weakOther.TryUpgrade(out Entity<TOther> them))
            {
                return false;
            }
            app.UpdateEntity(me, (state, cx) => callback(state, them, cx));
            return true;
        });
    }

    /// <summary>Subscribes to events of another entity.</summary>
    public Subscription Subscribe<TOther, TEvent>(Entity<TOther> other, Action<T, Entity<TOther>, TEvent, Context<T>> callback)
        where TOther : class, IEventEmitter<TEvent>
    {
        WeakEntity<T> self = WeakEntity;
        WeakEntity<TOther> weakOther = other.Downgrade(this);
        return _app.SubscribeCore(other.EntityId, typeof(TEvent), (evt, app) =>
        {
            if (!self.TryUpgrade(out Entity<T> me) || !weakOther.TryUpgrade(out Entity<TOther> them))
            {
                return false;
            }
            app.UpdateEntity(me, (state, cx) => callback(state, them, (TEvent)evt, cx));
            return true;
        });
    }

    /// <summary>
    /// Subscribes to events of another entity, calling back in this entity's current window (the
    /// last window that drew it; <paramref name="window"/> until it's drawn) — GPUI's <c>subscribe_in</c>.
    /// </summary>
    public Subscription SubscribeIn<TOther, TEvent>(Entity<TOther> other, Window window, Action<T, Entity<TOther>, TEvent, Window, Context<T>> callback)
        where TOther : class, IEventEmitter<TEvent>
    {
        WeakEntity<T> self = WeakEntity;
        WeakEntity<TOther> weakOther = other.Downgrade(this);
        _app.EnsureWindow(EntityId, window.Id);
        return _app.SubscribeCore(other.EntityId, typeof(TEvent), (evt, app) =>
        {
            if (!self.TryUpgrade(out Entity<T> me) || !weakOther.TryUpgrade(out Entity<TOther> them))
            {
                return false;
            }
            app.WithWindow(me.EntityId, (w, a) => a.UpdateEntity(me, (state, cx) => callback(state, them, (TEvent)evt, w, cx)));
            return true;
        });
    }

    /// <summary>Observes another entity, calling back in this entity's current window (GPUI's <c>observe_in</c>).</summary>
    public Subscription ObserveIn<TOther>(Entity<TOther> other, Window window, Action<T, Entity<TOther>, Window, Context<T>> callback) where TOther : class
    {
        WeakEntity<T> self = WeakEntity;
        WeakEntity<TOther> weakOther = other.Downgrade(this);
        _app.EnsureWindow(EntityId, window.Id);
        return _app.ObserveCore(other.EntityId, app =>
        {
            if (!self.TryUpgrade(out Entity<T> me) || !weakOther.TryUpgrade(out Entity<TOther> them))
            {
                return false;
            }
            app.WithWindow(me.EntityId, (w, a) => a.UpdateEntity(me, (state, cx) => callback(state, them, w, cx)));
            return true;
        });
    }

    /// <summary>
    /// Spawns async work bound to this entity and window; use <see cref="WeakEntity{T}.UpdateIn"/> inside it
    /// to reach the entity in its current window (GPUI's <c>spawn_in</c>).
    /// </summary>
    public Task SpawnIn(Window window, Func<WeakEntity<T>, AsyncApp, Task> work)
    {
        _app.EnsureWindow(EntityId, window.Id);
        return Spawn(work);
    }

    /// <summary>Runs <paramref name="callback"/> with this entity after the current effect cycle.</summary>
    public void Defer(Action<T, Context<T>> callback)
    {
        WeakEntity<T> self = WeakEntity;
        _app.DeferCore(app => self.Update(app, callback));
    }

    /// <summary>
    /// Spawns async work bound to this entity. The callback gets a weak handle so the task
    /// doesn't keep the entity alive.
    /// </summary>
    public Task Spawn(Func<WeakEntity<T>, AsyncApp, Task> work)
    {
        WeakEntity<T> self = WeakEntity;
        return _app.SpawnCore(cx => work(self, cx));
    }

    public Task<TResult> Spawn<TResult>(Func<WeakEntity<T>, AsyncApp, Task<TResult>> work)
    {
        WeakEntity<T> self = WeakEntity;
        return _app.SpawnCore(cx => work(self, cx));
    }

    /// <summary>
    /// Wraps an event handler so it updates this entity when invoked. Use for element listeners:
    /// <c>.OnClick(cx.Listener&lt;ClickEvent&gt;((view, e, window, cx) =&gt; ...))</c>.
    /// </summary>
    public Action<TEvent, Window, App> Listener<TEvent>(Action<T, TEvent, Window, Context<T>> handler)
    {
        WeakEntity<T> self = WeakEntity;
        return (evt, window, app) => self.Update(app, (state, cx) => handler(state, evt, window, cx));
    }

    /// <summary>Calls <paramref name="callback"/> with this entity when <paramref name="window"/> moves or resizes (GPUI's <c>observe_window_bounds</c>).</summary>
    public Subscription ObserveWindowBounds(Window window, Action<T, Window, Context<T>> callback) =>
        window.ObserveWindowBoundsCore(WindowCallback(callback));

    /// <summary>Calls <paramref name="callback"/> with this entity when <paramref name="window"/> is activated or deactivated (GPUI's <c>observe_window_activation</c>).</summary>
    public Subscription ObserveWindowActivation(Window window, Action<T, Window, Context<T>> callback) =>
        window.ObserveWindowActivationCore(WindowCallback(callback));

    /// <summary>Calls <paramref name="callback"/> with this entity when <paramref name="window"/>'s appearance changes (GPUI's <c>observe_window_appearance</c>).</summary>
    public Subscription ObserveWindowAppearance(Window window, Action<T, Window, Context<T>> callback) =>
        window.ObserveWindowAppearanceCore(WindowCallback(callback));

    /// <summary>Calls <paramref name="callback"/> with this entity when <paramref name="window"/>'s visibility changes (GPUI's <c>observe_window_visibility</c>).</summary>
    public Subscription ObserveWindowVisibility(Window window, Action<T, WindowVisibility, Window, Context<T>> callback)
    {
        WeakEntity<T> self = WeakEntity;
        return window.ObserveWindowVisibilityCore((visibility, w, app) => self.Update(app, (state, cx) => callback(state, visibility, w, cx)));
    }

    /// <summary>Calls <paramref name="callback"/> with this entity when <paramref name="window"/> moves to another display (GPUI's <c>observe_window_display</c>).</summary>
    public Subscription ObserveWindowDisplay(Window window, Action<T, Window, Context<T>> callback) =>
        window.ObserveWindowDisplayCore(WindowCallback(callback));

    // The observer goes away with the entity, like GPUI's window observers on a Context.
    private Func<Window, App, bool> WindowCallback(Action<T, Window, Context<T>> callback)
    {
        WeakEntity<T> self = WeakEntity;
        return (window, app) => self.Update(app, (state, cx) => callback(state, window, cx));
    }

    /// <summary>
    /// Calls <paramref name="listener"/> with this entity when <paramref name="handle"/> itself becomes
    /// focused in <paramref name="window"/> (GPUI's <c>Context::on_focus</c>). The listener goes away with
    /// the subscription or the entity.
    /// </summary>
    public Subscription OnFocus(FocusHandle handle, Window window, Action<T, Window, Context<T>> listener)
    {
        WeakEntity<T> self = WeakEntity;
        FocusId id = handle.Id;
        return window.AddFocusListener((e, w, app) => self.Update(app, (state, cx) =>
        {
            if (e.PreviousFocused != id && e.CurrentFocused == id)
            {
                listener(state, w, cx);
            }
        }));
    }

    /// <summary>
    /// Calls <paramref name="listener"/> with this entity when <paramref name="handle"/> itself loses
    /// focus in <paramref name="window"/> (GPUI's <c>Context::on_blur</c>). The listener goes away with
    /// the subscription or the entity.
    /// </summary>
    public Subscription OnBlur(FocusHandle handle, Window window, Action<T, Window, Context<T>> listener)
    {
        WeakEntity<T> self = WeakEntity;
        FocusId id = handle.Id;
        return window.AddFocusListener((e, w, app) => self.Update(app, (state, cx) =>
        {
            if (e.PreviousFocused == id && e.CurrentFocused != id)
            {
                listener(state, w, cx);
            }
        }));
    }

    /// <summary>Runs <paramref name="callback"/> when this entity is released.</summary>
    public Subscription OnRelease(Action<T, App> callback) => _app.ObserveReleaseCore(EntityId, (state, app) => callback((T)state, app));

    /// <summary>
    /// Runs <paramref name="onRelease"/> in <paramref name="window"/> when this entity is released, unless the window
    /// closed first (Rust's <c>on_release_in</c>).
    /// </summary>
    public Subscription OnReleaseIn(Window window, Action<T, Window, App> onRelease) => _app.ObserveReleaseIn(Entity, window, onRelease);

    /// <summary>
    /// Runs <paramref name="onRelease"/> with this entity in <paramref name="window"/> when <paramref name="observed"/> is
    /// released (Rust's <c>observe_release_in</c>); skipped if this entity or the window is gone by then.
    /// </summary>
    public Subscription ObserveReleaseIn<TOther>(Entity<TOther> observed, Window window, Action<T, TOther, Window, Context<T>> onRelease) where TOther : class
    {
        WeakEntity<T> self = WeakEntity;
        return _app.ObserveReleaseIn(observed, window, (other, w, app) =>
        {
            if (self.TryUpgrade(out Entity<T> me))
            {
                app.UpdateEntity(me, (state, cx) => onRelease(state, other, w, cx));
            }
        });
    }

    /// <summary>Runs <paramref name="onRestart"/> with this entity when the app is about to restart (Rust's <c>on_app_restart</c>).</summary>
    public Subscription OnAppRestart(Action<T, App> onRestart)
    {
        WeakEntity<T> self = WeakEntity;
        return _app.OnAppRestart(app =>
        {
            if (self.TryUpgrade(out Entity<T> me))
            {
                app.UpdateEntity(me, (state, _) => onRestart(state, app));
            }
        });
    }
}
