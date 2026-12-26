using System.Diagnostics.CodeAnalysis;

namespace Gpui;

/// <summary>
/// A context that lends the <see cref="App"/> for the duration of a callback (Rust's <c>AppContext</c> trait, which
/// now requires only <c>read_app</c> and <c>update_app</c>). Implement it to give your own context type the entity and
/// window helpers that take an <see cref="IAppContext"/> (<see cref="AppContextExtensions"/>); <see cref="App"/>, an
/// entity's <see cref="Context{T}"/>, <see cref="AsyncApp"/>, <see cref="ApplicationHandle"/> and the test contexts all
/// implement it.
/// </summary>
public interface IAppContext
{
    /// <summary>Reads app state without starting an update.</summary>
    TResult ReadApp<TResult>(Func<App, TResult> read);

    /// <summary>Runs <paramref name="update"/> as an update: effects flush when the outermost update returns.</summary>
    TResult UpdateApp<TResult>(Func<App, TResult> update);
}

/// <summary>
/// An <see cref="IAppContext"/> tied to one window (Rust's <c>WindowContext</c>, formerly <c>VisualContext</c>): the
/// context window, which can differ from the window an entity is currently rendered in.
/// </summary>
public interface IWindowContext : IAppContext
{
    /// <summary>The context's window (Rust's <c>window_handle</c>).</summary>
    WindowId WindowId { get; }

    /// <summary>Updates the context's window (Rust's <c>update_context_window</c>).</summary>
    TResult UpdateContextWindow<TResult>(Func<Window, App, TResult> update);
}

/// <summary>Why an application couldn't be read or updated (Rust's <c>AppAccessError</c>).</summary>
public enum AppAccessError : byte
{
    /// <summary>The app was released: no strong handle remains.</summary>
    Released,

    /// <summary>The app is running its quit handlers.</summary>
    Quitting,

    /// <summary>The access conflicts with an update in progress, e.g. opening a window synchronously during an update.</summary>
    Borrowed,
}

/// <summary>Thrown by an infallible app access that hit an <see cref="AppAccessError"/>.</summary>
public sealed class AppAccessException(AppAccessError error) : InvalidOperationException(Describe(error))
{
    public AppAccessError Error { get; } = error;

    internal static string Describe(AppAccessError error) => error switch
    {
        AppAccessError.Released => "app was released",
        AppAccessError.Quitting => "app is quitting",
        AppAccessError.Borrowed => "app is already being updated",
    };
}

/// <summary>
/// A strong handle to a launched app (Rust's <c>ApplicationHandle</c>), returned by <c>Application.RunEmbedded</c> for
/// apps whose run loop belongs to someone else, and used by the test contexts. It keeps the app alive; updates through it
/// flush effects when the outermost one returns.
/// </summary>
public sealed class ApplicationHandle : AppContextBase
{
    private readonly App _app;

    internal ApplicationHandle(App app) => _app = app;

    internal override App Core => _app;

    /// <summary>
    /// Creates the app on <paramref name="platform"/>, lets <paramref name="configure"/> set it up, then runs the
    /// platform with the launch callback (Rust's shared <c>run</c>/<c>run_embedded</c> launch path): the launch reads the
    /// displays again (some platforms only connect to their display server in <see cref="IPlatform.Run"/>), runs
    /// <paramref name="onLaunch"/> and flushes its effects. An embedded platform returns from <c>Run</c> right away; a
    /// native one returns when the app quits.
    /// </summary>
    public static ApplicationHandle Launch(IPlatform platform, Action<App>? configure, Action<App> onLaunch)
    {
        var app = new App(platform);
        configure?.Invoke(app);
        var handle = new ApplicationHandle(app);
        platform.Run(() => app.Updating(() =>
        {
            app.RefreshDisplays();
            onLaunch(app);
        }));
        return handle;
    }

    /// <summary>Reads app state without starting an update.</summary>
    public TResult Read<TResult>(Func<App, TResult> read) => read(_app);

    /// <summary>Updates the app; effects flush when the outermost update returns.</summary>
    public TResult Update<TResult>(Func<App, TResult> update) => _app.Updating(() => update(_app));

    /// <inheritdoc cref="Update{TResult}(Func{App, TResult})"/>
    public void Update(Action<App> update) => _app.Updating(() => update(_app));

    /// <summary>Reads app state unless the app is unavailable (Rust's <c>try_read</c>).</summary>
    public bool TryRead<TResult>(Func<App, TResult> read, [MaybeNullWhen(false)] out TResult result, out AppAccessError error)
    {
        if (_app.RunningQuitHandlers)
        {
            (result, error) = (default, AppAccessError.Quitting);
            return false;
        }
        (result, error) = (read(_app), default);
        return true;
    }

    /// <summary>Updates the app unless it is unavailable (Rust's <c>try_update</c>).</summary>
    public bool TryUpdate<TResult>(Func<App, TResult> update, [MaybeNullWhen(false)] out TResult result, out AppAccessError error)
    {
        if (_app.RunningQuitHandlers)
        {
            (result, error) = (default, AppAccessError.Quitting);
            return false;
        }
        (result, error) = (Update(update), default);
        return true;
    }

    /// <summary>
    /// Opens a window now, between event-loop turns, so the builder may use local state (Rust's
    /// <c>ApplicationHandle::open_window</c>). Throws <see cref="AppAccessException"/> with
    /// <see cref="AppAccessError.Borrowed"/> during an update (where <see cref="App"/>'s <c>OpenWindow</c> queues the
    /// request instead) and <see cref="AppAccessError.Quitting"/> while the app quits; the builder doesn't run then.
    /// </summary>
    public new WindowHandle<TView> OpenWindow<TView>(WindowOptions options, Func<Window, App, Entity<TView>> buildRootView)
        where TView : class, IRender<TView>
    {
        if (_app.IsUpdating)
        {
            throw new AppAccessException(AppAccessError.Borrowed);
        }
        if (_app.RunningQuitHandlers || _app.IsQuitting)
        {
            throw new AppAccessException(AppAccessError.Quitting);
        }
        Task<WindowHandle<TView>> opened = _app.OpenWindowCore(options, buildRootView);
        return opened.IsCompletedSuccessfully ? opened.Result : opened.GetAwaiter().GetResult();
    }
}

/// <summary>Entity and window helpers for any <see cref="IAppContext"/>.</summary>
public static class AppContextExtensions
{
    /// <summary>Creates an entity through the context.</summary>
    public static Entity<T> New<T>(this IAppContext cx, Func<Context<T>, T> build) where T : class =>
        cx.UpdateApp(app => app.NewEntity(build));

    /// <summary>Updates an entity through the context.</summary>
    public static TResult Update<T, TResult>(this Entity<T> entity, IAppContext cx, Func<T, Context<T>, TResult> update) where T : class =>
        cx.UpdateApp(app => app.UpdateEntity(entity, update));

    /// <summary>Updates an entity through the context.</summary>
    public static void Update<T>(this Entity<T> entity, IAppContext cx, Action<T, Context<T>> update) where T : class =>
        cx.UpdateApp(app =>
        {
            app.UpdateEntity(entity, update);
            return 0;
        });

    /// <summary>Reads an entity with the app (Rust's <c>read_with</c>) without starting an update.</summary>
    public static TResult ReadWith<T, TResult>(this Entity<T> entity, IAppContext cx, Func<T, App, TResult> read) where T : class =>
        cx.ReadApp(app => read(app.ReadEntity(entity), app));

    /// <summary>Updates an entity with the context's window (Rust's <c>update_in</c>).</summary>
    public static TResult UpdateIn<T, TResult>(this Entity<T> entity, IWindowContext cx, Func<T, Window, Context<T>, TResult> update) where T : class =>
        cx.UpdateContextWindow((window, app) => app.UpdateEntity(entity, (state, ecx) => update(state, window, ecx)));

    /// <inheritdoc cref="UpdateIn{T, TResult}(Entity{T}, IWindowContext, Func{T, Window, Context{T}, TResult})"/>
    public static void UpdateIn<T>(this Entity<T> entity, IWindowContext cx, Action<T, Window, Context<T>> update) where T : class =>
        cx.UpdateContextWindow((window, app) =>
        {
            app.UpdateEntity(entity, (state, ecx) => update(state, window, ecx));
            return 0;
        });

    /// <summary>The root view of <paramref name="window"/>, read without starting a window update (Rust's <c>WindowHandle::entity</c>).</summary>
    public static Entity<TView> Entity<TView>(this WindowHandle<TView> window, IAppContext cx) where TView : class =>
        cx.ReadApp(app => window.RootView(app));

    /// <summary>Updates the root view of <paramref name="window"/> inside a window update (Rust's <c>WindowHandle::update</c>).</summary>
    public static TResult Update<TView, TResult>(this WindowHandle<TView> window, IAppContext cx, Func<TView, Window, Context<TView>, TResult> update)
        where TView : class =>
        cx.UpdateApp(app => app.UpdateWindow(window.Id, (w, a) => a.UpdateEntity(window.RootView(a), (view, vcx) => update(view, w, vcx))));

    /// <inheritdoc cref="Update{TView, TResult}(WindowHandle{TView}, IAppContext, Func{TView, Window, Context{TView}, TResult})"/>
    public static void Update<TView>(this WindowHandle<TView> window, IAppContext cx, Action<TView, Window, Context<TView>> update)
        where TView : class =>
        window.Update(cx, (view, w, vcx) =>
        {
            update(view, w, vcx);
            return 0;
        });

    /// <summary>Reads the root view of <paramref name="window"/> (Rust's <c>WindowHandle::read_with</c>).</summary>
    public static TResult ReadWith<TView, TResult>(this WindowHandle<TView> window, IAppContext cx, Func<TView, App, TResult> read)
        where TView : class =>
        cx.ReadApp(app => read(app.ReadEntity(window.RootView(app)), app));
}
