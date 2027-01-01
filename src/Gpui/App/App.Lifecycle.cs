namespace Gpui;

/// <summary>Mobile lifecycle and memory-pressure notifications (Rust's <c>App::on_app_lifecycle</c>, <c>on_memory_warning</c>).</summary>
public sealed partial class App
{
    private readonly List<(ulong Id, Action<AppLifecyclePhase, App> Callback)> _appLifecycleObservers = [];
    private readonly List<(ulong Id, Action<App> Callback)> _memoryWarningObservers = [];

    private void InitLifecycle()
    {
        PlatformCore.OnAppLifecycle(phase => Updating(() =>
        {
            foreach (var (_, callback) in _appLifecycleObservers.ToArray())
            {
                callback(phase, this);
            }
        }));
        PlatformCore.OnMemoryWarning(() => NotifySettingsObservers(_memoryWarningObservers, refresh: false));
    }

    /// <summary>
    /// Observes OS-managed lifecycle changes (Rust's <c>on_app_lifecycle</c>). Desktops never report them; on iOS they
    /// describe the single connected scene. Save important changes incrementally: neither a disconnection nor a quit is
    /// guaranteed before the system kills a backgrounded app. Disposing the subscription removes the observer.
    /// </summary>
    public Subscription OnAppLifecycle(Action<AppLifecyclePhase, App> callback)
    {
        ulong id = _nextSettingsObserverId++;
        _appLifecycleObservers.Add((id, callback));
        return new Subscription(() => _appLifecycleObservers.RemoveAll(o => o.Id == id));
    }

    /// <summary>
    /// Observes the system's memory-pressure warnings, so the app can release expendable caches (Rust's
    /// <c>on_memory_warning</c>).
    /// </summary>
    public Subscription OnMemoryWarning(Action<App> callback) => AddSettingsObserver(_memoryWarningObservers, callback);
}
