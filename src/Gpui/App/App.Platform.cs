namespace Gpui;

// App-level platform calls ported from app.rs: hide/unhide, restart, app_path, credentials, URL schemes, the
// primary selection, cursor hiding, text rendering mode, the window stack and displays.
public sealed partial class App
{
    private readonly List<(ulong Id, Action<App> Callback)> _restartObservers = [];
    private ulong _nextRestartObserverId;
    private string? _restartPath;
    private IReadOnlyList<string> _restartArguments = [];

    /// <summary>Hides the application (Rust's <c>hide</c>; only macOS does anything).</summary>
    public void Hide() => PlatformCore.Hide();

    /// <summary>Hides the other applications (Rust's <c>hide_other_apps</c>; only macOS does anything).</summary>
    public void HideOtherApps() => PlatformCore.HideOtherApps();

    /// <summary>Shows the other applications again (Rust's <c>unhide_other_apps</c>; only macOS does anything).</summary>
    public void UnhideOtherApps() => PlatformCore.UnhideOtherApps();

    /// <summary>
    /// Restarts the application (Rust's <c>restart</c>): runs the <see cref="OnAppRestart"/> callbacks, then asks the
    /// platform to relaunch the binary set by <see cref="SetRestartPath"/> (else <see cref="AppPath"/>) with the
    /// arguments set by <see cref="SetRestartArguments"/> once this process exits, and to quit.
    /// </summary>
    public void Restart()
    {
        foreach ((_, Action<App> callback) in _restartObservers.ToArray())
        {
            callback(this);
        }
        string? path = _restartPath;
        IReadOnlyList<string> arguments = _restartArguments;
        _restartPath = null;
        _restartArguments = [];
        PlatformCore.Restart(path, arguments);
    }

    /// <summary>Sets the binary <see cref="Restart"/> launches (Rust's <c>set_restart_path</c>).</summary>
    public void SetRestartPath(string path) => _restartPath = path;

    /// <summary>Sets the arguments <see cref="Restart"/> passes (Rust's <c>set_restart_arguments</c>).</summary>
    public void SetRestartArguments(IReadOnlyList<string> arguments) => _restartArguments = arguments;

    /// <summary>Calls <paramref name="callback"/> when the app is about to restart, before any quit callback (Rust's <c>on_app_restart</c>).</summary>
    public Subscription OnAppRestart(Action<App> callback)
    {
        ulong id = _nextRestartObserverId++;
        _restartObservers.Add((id, callback));
        return new Subscription(() => _restartObservers.RemoveAll(o => o.Id == id));
    }

    /// <summary>The path of the running app: the executable, or the bundle on macOS (Rust's <c>app_path</c>).</summary>
    public string AppPath() => PlatformCore.AppPath();

    /// <summary>
    /// Writes credentials to the platform keychain (Rust's <c>write_credentials</c>). Choose a stable,
    /// application-specific key such as <c>com.example.myapp:github.com</c>; it can be visible in the credential manager.
    /// </summary>
    public Task WriteCredentials(string key, string username, byte[] password) => PlatformCore.WriteCredentials(key, username, password);

    /// <summary>Writes credentials unless an item with this key and username exists; true if written (Rust's <c>write_credentials_if_not_exists</c>).</summary>
    public Task<bool> WriteCredentialsIfNotExists(string key, string username, byte[] password) =>
        PlatformCore.WriteCredentialsIfNotExists(key, username, password);

    /// <summary>Reads the credentials written under <paramref name="key"/>, or null (Rust's <c>read_credentials</c>).</summary>
    public Task<Credentials?> ReadCredentials(string key) => PlatformCore.ReadCredentials(key);

    /// <summary>Deletes the credentials written under <paramref name="key"/> (Rust's <c>delete_credentials</c>).</summary>
    public Task DeleteCredentials(string key) => PlatformCore.DeleteCredentials(key);

    /// <summary>Registers this app to open <paramref name="scheme"/> URLs (e.g. <c>myapp</c> for <c>myapp://</c>; Rust's <c>register_url_scheme</c>).</summary>
    public Task RegisterUrlScheme(string scheme) => PlatformCore.RegisterUrlScheme(scheme);

    /// <summary>Sets the handler for the OS asking the app to open URLs (Rust's <c>on_open_urls</c>). Replaces the previous one.</summary>
    public void OnOpenUrls(Action<IReadOnlyList<string>> callback) => PlatformCore.OnOpenUrls(callback);

    /// <summary>Reads the primary selection (null except on Linux).</summary>
    [Obsolete("Use ReadClipboard(ClipboardKind.Primary).")]
    public ClipboardItem? ReadFromPrimary() => ReadClipboard(ClipboardKind.Primary);

    /// <summary>Writes the primary selection (Linux only).</summary>
    [Obsolete("Use WriteClipboard(ClipboardKind.Primary, item).")]
    public void WriteToPrimary(ClipboardItem item) => WriteClipboard(ClipboardKind.Primary, item);

    /// <summary>When keyboard input hides the cursor (Rust's <c>cursor_hide_mode</c>/<c>set_cursor_hide_mode</c>).</summary>
    public CursorHideMode CursorHideMode { get; set; } = CursorHideMode.OnTypingAndAction;

    /// <summary>Whether the cursor is visible: false after typing hid it, until the mouse moves (Rust's <c>is_cursor_visible</c>).</summary>
    public bool IsCursorVisible => PlatformCore.IsCursorVisible;

    /// <summary>
    /// Accessibility is forcibly off (Rust's <c>accessibility_force_disabled</c>, set by <c>Application::new_inaccessible</c>):
    /// windows never hand the platform an accessibility tree, and the accessibility element APIs build none. Set it
    /// before opening windows.
    /// </summary>
    public bool AccessibilityForceDisabled { get; set; }

    /// <summary>
    /// The text rendering mode (Rust's <c>text_rendering_mode</c>/<c>set_text_rendering_mode</c>). Subpixel text only
    /// applies on opaque windows whose renderer supports it (<see cref="IPlatformWindow.IsSubpixelRenderingSupported"/>);
    /// <see cref="TextRenderingMode.PlatformDefault"/> follows the text system (on Linux, the desktop's antialiasing).
    /// </summary>
    public TextRenderingMode TextRenderingMode { get; set; }

    /// <summary>Whether the user configured scrollbars to auto-hide (Rust's <c>should_auto_hide_scrollbars</c>).</summary>
    public bool ShouldAutoHideScrollbars => PlatformCore.ShouldAutoHideScrollbars;

    /// <summary>
    /// The app's windows front to back (the first is the topmost), or null where the platform can't tell
    /// (Rust's <c>window_stack</c>; X11 reads <c>_NET_CLIENT_LIST_STACKING</c>, Wayland can't).
    /// </summary>
    public IReadOnlyList<WindowId>? WindowStack => PlatformCore.WindowStack;

    /// <summary>The display of the active window (Rust's <c>active_display</c>).</summary>
    public IPlatformDisplay? ActiveDisplay => ActiveWindow?.Display;

    /// <summary>The display with id <paramref name="id"/>, if connected (Rust's <c>find_display</c>).</summary>
    public IPlatformDisplay? FindDisplay(DisplayId id)
    {
        foreach (IPlatformDisplay display in PlatformCore.Displays)
        {
            if (display.Id == id)
            {
                return display;
            }
        }
        return null;
    }

    /// <summary>
    /// Forces light or dark window chrome, or follows the system again for null (Rust's <c>set_window_appearance</c>;
    /// only Windows does anything).
    /// </summary>
    public void SetWindowAppearance(WindowAppearance? appearance) => PlatformCore.SetWindowAppearance(appearance);

    /// <summary>Removes every key binding and redraws the windows (Rust's <c>clear_key_bindings</c>).</summary>
    public void ClearKeyBindings()
    {
        Keymap.Clear();
        RefreshCore();
    }

    /// <summary>
    /// Calls <paramref name="onRelease"/> in <paramref name="window"/> when <paramref name="entity"/> is released
    /// (Rust's <c>observe_release_in</c>); skipped if the window was closed by then.
    /// </summary>
    public Subscription ObserveReleaseIn<T>(Entity<T> entity, Window window, Action<T, Window, App> onRelease) where T : class
    {
        WindowId windowId = window.Id;
        return ObserveReleaseCore(entity.EntityId, (state, app) =>
        {
            if (app.GetWindow(windowId) is not null)
            {
                app.UpdateWindow(windowId, (w, a) =>
                {
                    onRelease((T)state, w, a);
                    return 0;
                });
            }
        });
    }
}

public sealed partial class App
{
    /// <summary>
    /// Set while painting the subtree of an element styled <c>DebugBelow</c>: every element inside paints a debug outline
    /// (Rust's <c>DebugBelow</c> global).
    /// </summary>
    internal bool DebugBelow { get; set; }

    // Loaded when the app is created, like Rust's ActionRegistry::default().
    private readonly LoadedActions _actions = new();

    private LoadedActions Actions => _actions;

    /// <summary>
    /// Builds the action registered under <paramref name="name"/> from its keymap parameters (<c>{}</c> for null),
    /// Rust's <c>build_action</c>; throws <see cref="ActionBuildException"/>.
    /// </summary>
    public IAction BuildAction(string name, System.Text.Json.JsonElement? data = null) => Actions.Build(name, data);

    /// <summary>Every registered action name, deprecated aliases included (Rust's <c>all_action_names</c>).</summary>
    public IReadOnlyList<string> AllActionNames => Actions.AllNames;

    /// <summary>Builds the action of type <paramref name="type"/> with no parameters, or null (Rust's <c>build_action_type</c>).</summary>
    internal IAction? TryBuildActionType(Type type) => Actions.TryBuildType(type);

    /// <summary>Adds the action types with app-level handlers (Rust's <c>include_global_actions</c>).</summary>
    internal void IncludeGlobalActionTypes(List<Type> types)
    {
        foreach ((Type type, List<Action<IAction, App>> listeners) in _globalActionListeners)
        {
            if (listeners.Count > 0 && !types.Contains(type))
            {
                types.Add(type);
            }
        }
    }

    /// <summary>Deprecated action names and the names they stand for (Rust's <c>action_deprecated_aliases</c>).</summary>
    public IReadOnlyDictionary<string, string> ActionDeprecatedAliases => Actions.DeprecatedAliases;

    /// <summary>Deprecation messages by action name (Rust's <c>action_deprecation_messages</c>).</summary>
    public IReadOnlyDictionary<string, string> ActionDeprecationMessages => Actions.DeprecationMessages;

    /// <summary>Documentation by action name (Rust's <c>action_documentation</c>).</summary>
    public IReadOnlyDictionary<string, string> ActionDocumentation => Actions.Documentation;

    /// <summary>
    /// Every registered action name (deprecated aliases included, in <see cref="AllActionNames"/> order) with the JSON
    /// schema of its parameters, null for actions without any (Rust's <c>action_schemas</c>). The nodes are new on
    /// every call.
    /// </summary>
    public List<(string Name, System.Text.Json.Nodes.JsonNode? Schema)> ActionSchemas() => Actions.Schemas();

    /// <summary>
    /// The schema of the action named <paramref name="name"/> (Rust's <c>action_schema_by_name</c>): false when no action
    /// has the name; true with a null schema when it has no parameters.
    /// </summary>
    public bool TryGetActionSchema(string name, out System.Text.Json.Nodes.JsonNode? schema) => Actions.TryGetSchema(name, out schema);
}

// Native drags (Rust's app/drag.rs): an element's drag that leaves the window is handed to the platform with its
// external payload and suspended; it comes back as the active drag if the pointer re-enters the source window, and
// ends when the platform reports the native session over.
public sealed partial class App
{
    // The window a native drag started from, and the suspended drag (null once it was restored in that window).
    private (WindowId Source, ActiveDrag? Suspended)? _platformDrag;

    /// <summary>The cursor style of the drag in progress (Rust's <c>active_drag_cursor_style</c>).</summary>
    public CursorStyle? ActiveDragCursorStyle => ActiveDrag?.CursorStyle;

    /// <summary>Changes the cursor shown while the current drag lasts (Rust's <c>set_active_drag_cursor_style</c>); false without a drag.</summary>
    public bool SetActiveDragCursorStyle(CursorStyle style, Window window)
    {
        if (ActiveDrag is not { } drag)
        {
            return false;
        }
        drag.CursorStyle = style;
        window.Refresh();
        return true;
    }

    /// <summary>Hands the active drag to the platform with its external payload, if it has one (Rust's <c>promote_active_drag</c>).</summary>
    internal void PromoteActiveDrag(Window window)
    {
        if (ActiveDrag is not { ExternalPayloadSource: { } source } drag)
        {
            return;
        }
        // Asked at most once per drag gesture.
        drag.ExternalPayloadSource = null;
        if (source(window, this) is not { } payload || !window.PlatformWindow.StartExternalDrag(payload))
        {
            return;
        }
        ActiveDrag = null;
        _platformDrag = (window.Id, drag);
        window.Refresh();
    }

    /// <summary>
    /// A native file drag entered <paramref name="window"/> (Rust's <c>enter_platform_file_drag</c>): a drag that started
    /// there is restored; otherwise, unless a drag is already active, the files become the active drag as
    /// <see cref="ExternalPaths"/>, previewed by nothing.
    /// </summary>
    internal void EnterPlatformFileDrag(WindowId window, Point<Pixels> position, IReadOnlyList<string> paths)
    {
        if (_platformDrag is { Suspended: { } drag } platform && platform.Source == window)
        {
            ActiveDrag = drag;
            _platformDrag = (window, null);
        }
        else if (!HasActiveDrag)
        {
            ActiveDrag = new ActiveDrag(new ExternalPaths(paths), static (_, _) => Elements.Empty(), position, null);
        }
    }

    /// <summary>
    /// The native drag left <paramref name="window"/> (Rust's <c>exit_platform_file_drag</c>): the active drag ends here;
    /// one restored in its source window is suspended again until it comes back.
    /// </summary>
    internal void ExitPlatformFileDrag(WindowId window)
    {
        if (ActiveDrag is not { } drag)
        {
            return;
        }
        ActiveDrag = null;
        if (_platformDrag is { Suspended: null } platform && platform.Source == window)
        {
            _platformDrag = (window, drag);
        }
    }

    /// <summary>The native session started from <paramref name="window"/> ended (Rust's <c>end_platform_drag</c>); false if there was none.</summary>
    internal bool EndPlatformDrag(WindowId window)
    {
        if (_platformDrag is not { } platform || platform.Source != window)
        {
            return false;
        }
        if (platform.Suspended is null)
        {
            ActiveDrag = null;
        }
        _platformDrag = null;
        return true;
    }
}
