[assembly: System.Reflection.Metadata.MetadataUpdateHandler(typeof(Gpui.HotReload))]

namespace Gpui;

/// <summary>
/// Hot reload (Rust's <c>hot_reload.rs</c>, which applies <c>dx serve --hot-patch</c> patches and then calls
/// <c>refresh_windows</c>). .NET's runtime applies code edits itself (<c>dotnet watch</c>, or an IDE's hot reload, in
/// debug builds) and then calls this handler; every live app renders all its windows again, cached views included, so
/// edited render code runs on the next frame. View state is kept.
/// </summary>
internal static class HotReload
{
    private static readonly List<WeakReference<App>> s_apps = [];
    private static readonly Lock s_lock = new();

    internal static void Register(App app)
    {
        lock (s_lock)
        {
            s_apps.RemoveAll(weak => !weak.TryGetTarget(out _));
            s_apps.Add(new WeakReference<App>(app));
        }
    }

    /// <summary>Called by the runtime before <see cref="UpdateApplication"/>; GPUI keeps no caches of code.</summary>
    internal static void ClearCache(Type[]? updatedTypes)
    {
    }

    /// <summary>Called by the runtime, on a thread of its own, after an edit was applied.</summary>
    internal static void UpdateApplication(Type[]? updatedTypes) => Refresh(LiveApps());

    internal static List<App> LiveApps()
    {
        List<App> apps = [];
        lock (s_lock)
        {
            foreach (WeakReference<App> weak in s_apps)
            {
                if (weak.TryGetTarget(out App? app))
                {
                    apps.Add(app);
                }
            }
        }
        return apps;
    }

    /// <summary>Renders every window of <paramref name="apps"/> again; callable from any thread.</summary>
    internal static void Refresh(IEnumerable<App> apps)
    {
        foreach (App app in apps)
        {
            // Never touch the app off its foreground thread: refresh between foreground updates (Rust applies patches
            // between updates too, so no render is running).
            app.ForegroundExecutorCore.Post(static state =>
            {
                var target = (App)state!;
                if (!target.IsQuitting)
                {
                    target.Updating(target.RefreshCore);
                }
            }, app);
        }
    }
}
