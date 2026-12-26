using Gpui.Scheduler;

namespace Gpui;

/// <summary>Marker for types stored as app-wide globals with <see cref="AppContextBase.SetGlobal{TGlobal}"/>.</summary>
public interface IGlobal;

/// <summary>Entities that emit events of type <typeparamref name="TEvent"/>.</summary>
public interface IEventEmitter<TEvent>;

/// <summary>
/// Operations available from both <see cref="App"/> and an entity's <see cref="Context{T}"/>,
/// the C# counterpart of Rust's <c>AppContextBase</c> trait and <c>Context: DerefMut&lt;Target = App&gt;</c>.
/// </summary>
public abstract class AppContextBase : IAppContext
{
    /// <summary>The app this context belongs to.</summary>
    internal abstract App Core { get; }

    TResult IAppContext.ReadApp<TResult>(Func<App, TResult> read) => read(Core);

    TResult IAppContext.UpdateApp<TResult>(Func<App, TResult> update) => Core.Updating(() => update(Core));

    public ForegroundExecutor ForegroundExecutor => Core.ForegroundExecutorCore;

    public BackgroundExecutor BackgroundExecutor => Core.BackgroundExecutorCore;

    public TextSystem TextSystem => Core.TextSystemCore;

    public IPlatform Platform => Core.PlatformCore;

    /// <summary>Creates an entity from state built with access to its own context.</summary>
    public Entity<T> New<T>(Func<Context<T>, T> build) where T : class => Core.NewEntity(build);

    /// <summary>Creates an entity from a factory: <c>cx.New(() =&gt; new Counter())</c>.</summary>
    public Entity<T> New<T>(Func<T> build) where T : class => Core.NewEntity<T>(_ => build());

    /// <summary>Creates an entity from existing state.</summary>
    public Entity<T> New<T>(T state) where T : class => Core.NewEntity<T>(_ => state);

    public T Read<T>(Entity<T> entity) where T : class => Core.ReadEntity(entity);

    public void Update<T>(Entity<T> entity, Action<T, Context<T>> update) where T : class => Core.UpdateEntity(entity, update);

    public TResult Update<T, TResult>(Entity<T> entity, Func<T, Context<T>, TResult> update) where T : class => Core.UpdateEntity(entity, update);

    /// <summary>Marks an entity as changed: observers run and windows showing it redraw.</summary>
    public void Notify(EntityId entityId) => Core.NotifyCore(entityId);

    /// <summary>Runs <paramref name="callback"/> after the current effect cycle.</summary>
    public void Defer(Action<App> callback) => Core.DeferCore(callback);

    /// <summary>Redraws every window.</summary>
    public void Refresh() => Core.RefreshCore();

    /// <summary>Spawns async work on the main thread with an <see cref="AsyncApp"/> handle.</summary>
    public Task Spawn(Func<AsyncApp, Task> work) => Core.SpawnCore(work);

    public Task<TResult> Spawn<TResult>(Func<AsyncApp, Task<TResult>> work) => Core.SpawnCore(work);

    /// <summary>Spawns work on the background executor (GPUI's <c>background_spawn</c>).</summary>
    public Task BackgroundSpawn(Func<Task> work) => Core.BackgroundExecutorCore.Spawn(work);

    /// <summary>Spawns work producing a value on the background executor (GPUI's <c>background_spawn</c>).</summary>
    public Task<TResult> BackgroundSpawn<TResult>(Func<Task<TResult>> work) => Core.BackgroundExecutorCore.Spawn(work);

    public void SetGlobal<TGlobal>(TGlobal value) where TGlobal : class, IGlobal => Core.SetGlobalCore(value);

    public TGlobal Global<TGlobal>() where TGlobal : class, IGlobal => Core.GlobalCore<TGlobal>();

    public TGlobal? TryGlobal<TGlobal>() where TGlobal : class, IGlobal => Core.TryGlobalCore<TGlobal>();

    public bool HasGlobal<TGlobal>() where TGlobal : class, IGlobal => Core.TryGlobalCore<TGlobal>() is not null;

    public TGlobal DefaultGlobal<TGlobal>() where TGlobal : class, IGlobal, new() => Core.TryGlobalCore<TGlobal>() ?? Core.SetGlobalCore(new TGlobal());

    public void UpdateGlobal<TGlobal>(Action<TGlobal, App> update) where TGlobal : class, IGlobal => Core.UpdateGlobalCore(update);

    public Subscription ObserveGlobal<TGlobal>(Action<App> callback) where TGlobal : class, IGlobal => Core.ObserveGlobalCore<TGlobal>(callback);

    /// <summary>Calls <paramref name="callback"/> whenever <paramref name="entity"/> notifies.</summary>
    public Subscription Observe<T>(Entity<T> entity, Action<Entity<T>, App> callback) where T : class
    {
        WeakEntity<T> weak = entity.Downgrade(this);
        return Core.ObserveCore(entity.EntityId, app =>
        {
            if (!weak.TryUpgrade(out Entity<T> strong))
            {
                return false;
            }
            callback(strong, app);
            return true;
        });
    }

    /// <summary>Calls <paramref name="callback"/> for every <typeparamref name="TEvent"/> the entity emits.</summary>
    public Subscription Subscribe<T, TEvent>(Entity<T> entity, Action<Entity<T>, TEvent, App> callback)
        where T : class, IEventEmitter<TEvent>
    {
        WeakEntity<T> weak = entity.Downgrade(this);
        return Core.SubscribeCore(entity.EntityId, typeof(TEvent), (evt, app) =>
        {
            if (!weak.TryUpgrade(out Entity<T> strong))
            {
                return false;
            }
            callback(strong, (TEvent)evt, app);
            return true;
        });
    }

    /// <summary>Calls <paramref name="callback"/> when the entity is released.</summary>
    public Subscription ObserveRelease<T>(Entity<T> entity, Action<T, App> callback) where T : class =>
        Core.ObserveReleaseCore(entity.EntityId, (state, app) => callback((T)state, app));

    public Task<WindowHandle<TView>> OpenWindow<TView>(WindowOptions options, Func<Window, App, Entity<TView>> buildRootView)
        where TView : class, IRender<TView> => Core.OpenWindowCore(options, buildRootView);

    public bool IsTest => Core.ForegroundExecutorCore.IsTest;
}

/// <summary>
/// A handle for async code running on the main thread. Every operation re-enters the app, so
/// it may fail with <see cref="AppReleasedException"/> after the app quits.
/// </summary>
public sealed class AsyncApp : IAppContext
{
    private readonly WeakReference<App> _app;

    internal AsyncApp(App app)
    {
        _app = new WeakReference<App>(app);
        ForegroundExecutor = app.ForegroundExecutorCore;
        BackgroundExecutor = app.BackgroundExecutorCore;
    }

    public ForegroundExecutor ForegroundExecutor { get; }

    public BackgroundExecutor BackgroundExecutor { get; }

    public App App => _app.TryGetTarget(out App? app) && !app.IsQuitting ? app : throw new AppReleasedException();

    private bool TryGetApp([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out App? app, out AppAccessError error)
    {
        if (!_app.TryGetTarget(out app) || app.IsQuitting)
        {
            (app, error) = (null, AppAccessError.Released);
            return false;
        }
        if (app.RunningQuitHandlers)
        {
            (app, error) = (null, AppAccessError.Quitting);
            return false;
        }
        error = default;
        return true;
    }

    /// <summary>Reads app state unless the app is unavailable (Rust's <c>AsyncApp::try_read</c>).</summary>
    public bool TryRead<TResult>(Func<App, TResult> read, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out TResult result, out AppAccessError error)
    {
        if (!TryGetApp(out App? app, out error))
        {
            result = default;
            return false;
        }
        result = read(app);
        return true;
    }

    /// <summary>Updates the app unless it is unavailable (Rust's <c>AsyncApp::try_update</c>).</summary>
    public bool TryUpdate<TResult>(Func<App, TResult> update, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out TResult result, out AppAccessError error)
    {
        if (!TryGetApp(out App? app, out error))
        {
            result = default;
            return false;
        }
        result = app.Updating(() => update(app));
        return true;
    }

    /// <summary>Reads a global, or returns <see langword="default"/> if it isn't set or the app is unavailable (Rust's <c>try_read_global</c>).</summary>
    public TResult? TryReadGlobal<TGlobal, TResult>(Func<TGlobal, App, TResult> read) where TGlobal : class, IGlobal =>
        TryGetApp(out App? app, out _) && app.TryGlobalCore<TGlobal>() is { } global ? read(global, app) : default;

    TResult IAppContext.ReadApp<TResult>(Func<App, TResult> read) => read(App);

    TResult IAppContext.UpdateApp<TResult>(Func<App, TResult> update)
    {
        App app = App;
        return app.Updating(() => update(app));
    }

    /// <summary>Updates the app; effects flush when the outermost update returns.</summary>
    public TResult Update<TResult>(Func<App, TResult> update)
    {
        App app = App;
        return app.Updating(() => update(app));
    }

    /// <inheritdoc cref="Update{TResult}(Func{App, TResult})"/>
    public void Update(Action<App> update)
    {
        App app = App;
        app.Updating(() => update(app));
    }

    public void Update<T>(Entity<T> entity, Action<T, Context<T>> update) where T : class => App.UpdateEntity(entity, update);

    public bool Update<T>(WeakEntity<T> entity, Action<T, Context<T>> update) where T : class => entity.Update(App, update);

    public Entity<T> New<T>(Func<Context<T>, T> build) where T : class => App.NewEntity(build);

    public ValueTask Timer(TimeSpan delay) => ForegroundExecutor.Timer(delay);
}

/// <summary>Thrown when async work touches the app after it shut down.</summary>
public sealed class AppReleasedException() : InvalidOperationException("The app was released.");
