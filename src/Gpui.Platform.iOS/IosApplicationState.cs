namespace Gpui.Platform.iOS;

/// <summary>What the application state needs from a window: lifecycle notifications and frames.</summary>
internal interface IIosSceneWindow
{
    void NotifyVisibilityChange(WindowVisibility visibility);

    void NotifyActiveStatusChange(bool active);

    void RequestFrame();
}

/// <summary>
/// The application's callbacks and windows (Rust's <c>IosApplicationState</c>), apart from the UIKit delegates that drive
/// it, so it is tested without UIKit. Main thread only.
/// </summary>
internal sealed class IosApplicationState
{
    private readonly List<IIosSceneWindow> _windows = [];
    private Action? _finishLaunching;

    public CallbackSlot<Action> Quit { get; } = new();

    public CallbackSlot<Action<IReadOnlyList<string>>> OpenUrls { get; } = new();

    public CallbackSlot<Action<AppLifecyclePhase>> AppLifecycle { get; } = new();

    public CallbackSlot<Action> MemoryWarning { get; } = new();

    /// <summary>The callback <see cref="IPlatform.Run"/> was given; it runs once, when a scene can host a window.</summary>
    public void SetFinishLaunching(Action callback) => _finishLaunching = callback;

    public void FinishLaunching()
    {
        Action? callback = _finishLaunching;
        _finishLaunching = null;
        callback?.Invoke();
    }

    public void RegisterWindow(IIosSceneWindow window) => _windows.Add(window);

    public void UnregisterWindow(IIosSceneWindow window) => _windows.Remove(window);

    public int WindowCount => _windows.Count;

    /// <summary>
    /// Calls <paramref name="callback"/> for each window. Callbacks may open or close windows: this walks a snapshot and
    /// skips windows closed since it was taken.
    /// </summary>
    public void WithWindows(Action<IIosSceneWindow> callback)
    {
        if (_windows.Count == 0)
        {
            return;
        }
        IIosSceneWindow[] snapshot = [.. _windows];
        foreach (IIosSceneWindow window in snapshot)
        {
            if (_windows.Contains(window))
            {
                callback(window);
            }
        }
    }

    public void NotifyMemoryWarning() => MemoryWarning.With(callback => callback());

    /// <summary>
    /// Tells the windows and then the app about a lifecycle transition (Rust's <c>notify_app_lifecycle</c>): visible on
    /// foreground, active and inactive with input, and inactive then hidden on background or disconnection.
    /// </summary>
    public void NotifyAppLifecycle(AppLifecyclePhase phase)
    {
        switch (phase)
        {
            case AppLifecyclePhase.Foreground:
                WithWindows(window => window.NotifyVisibilityChange(WindowVisibility.Visible));
                break;
            case AppLifecyclePhase.Active:
                WithWindows(window => window.NotifyActiveStatusChange(true));
                break;
            case AppLifecyclePhase.Inactive:
                WithWindows(window => window.NotifyActiveStatusChange(false));
                break;
            case AppLifecyclePhase.Background or AppLifecyclePhase.Disconnected:
                WithWindows(window => window.NotifyActiveStatusChange(false));
                // An activation observer may have closed a window; walk the registry again.
                WithWindows(window => window.NotifyVisibilityChange(WindowVisibility.Hidden));
                break;
        }
        AppLifecycle.With(callback => callback(phase));
    }

    /// <summary>Delivers the URLs a scene was opened with; nothing for an empty set (Rust's <c>open_urls</c>).</summary>
    public void DeliverUrls(IReadOnlyList<string> urls)
    {
        if (urls.Count > 0)
        {
            OpenUrls.With(callback => callback(urls));
        }
    }

    /// <summary>
    /// A universal link the app was asked to continue (Rust's <c>continue_user_activity</c>): only web-browsing activities
    /// with a URL, delivered whole, query and fragment included.
    /// </summary>
    public void ContinueUserActivity(string? activityType, string? browsingWebType, string? webpageUrl)
    {
        if (activityType is null || activityType != browsingWebType || webpageUrl is null)
        {
            return;
        }
        OpenUrls.With(callback => callback([webpageUrl]));
    }
}
