namespace Gpui;

/// <summary>Desktop settings and shell integration the platform reports (keyboard layout, text scale, button layout, files).</summary>
public sealed partial class App
{
    private readonly List<(ulong Id, Action<App> Callback)> _keyboardLayoutObservers = [];
    private readonly List<(ulong Id, Action<App> Callback)> _textScaleFactorObservers = [];
    private readonly List<(ulong Id, Action<App> Callback)> _buttonLayoutObservers = [];
    private ulong _nextSettingsObserverId;

    private void InitPlatformSettings()
    {
        PlatformCore.OnKeyboardLayoutChange(() => NotifySettingsObservers(_keyboardLayoutObservers, refresh: false));
        PlatformCore.OnTextScaleFactorChange(() => NotifySettingsObservers(_textScaleFactorObservers, refresh: true));
        PlatformCore.OnButtonLayoutChange(() => NotifySettingsObservers(_buttonLayoutObservers, refresh: true));
    }

    private void NotifySettingsObservers(List<(ulong Id, Action<App> Callback)> observers, bool refresh) => Updating(() =>
    {
        foreach (var (_, callback) in observers.ToArray())
        {
            callback(this);
        }
        if (refresh)
        {
            RefreshCore();
        }
    });

    private Subscription AddSettingsObserver(List<(ulong Id, Action<App> Callback)> observers, Action<App> callback)
    {
        ulong id = _nextSettingsObserverId++;
        observers.Add((id, callback));
        return new Subscription(() => observers.RemoveAll(o => o.Id == id));
    }

    /// <summary>Calls <paramref name="callback"/> after the keyboard layout changes (Rust's <c>on_keyboard_layout_change</c>).</summary>
    public Subscription OnKeyboardLayoutChange(Action<App> callback) => AddSettingsObserver(_keyboardLayoutObservers, callback);

    /// <summary>Calls <paramref name="callback"/> after the desktop's text scale factor changes (Rust's <c>on_text_scale_factor_change</c>).</summary>
    public Subscription OnTextScaleFactorChange(Action<App> callback) => AddSettingsObserver(_textScaleFactorObservers, callback);

    /// <summary>Calls <paramref name="callback"/> after the desktop's titlebar button layout changes. Windows also re-render.</summary>
    public Subscription OnButtonLayoutChange(Action<App> callback) => AddSettingsObserver(_buttonLayoutObservers, callback);

    /// <summary>The desktop's text scaling factor (Rust's <c>text_scale_factor</c>).</summary>
    public float TextScaleFactor => PlatformCore.TextScaleFactor;

    /// <summary>The desktop's titlebar button layout, or null for the platform default (Rust's <c>button_layout</c>).</summary>
    public WindowButtonLayout? ButtonLayout => PlatformCore.ButtonLayout;

    /// <summary>Shows <paramref name="path"/> in the file manager (Rust's <c>reveal_path</c>).</summary>
    public void RevealPath(string path) => PlatformCore.RevealPath(path);

    /// <summary>Opens <paramref name="path"/> with the default application (Rust's <c>open_with_system</c>).</summary>
    public void OpenWithSystem(string path) => PlatformCore.OpenWithSystem(path);
}
