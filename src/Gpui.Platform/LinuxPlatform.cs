using System.Runtime.Versioning;
using Gpui.Platform.Linux;
using Gpui.Platform.Linux.DBus;
using Gpui.Platform.Linux.Wayland;
using Gpui.Platform.Linux.X11;
using Gpui.Scheduler;

namespace Gpui.Platform;

/// <summary>
/// The Linux platform that can switch between headless and windowed modes at run time (Rust's <c>LinuxPlatform</c>
/// with its <c>DisplayConnection</c>): it services one main-thread queue and runs, in turn, a headless, X11 or
/// Wayland connection's event loop. Create it with <see cref="Application.Linux"/>.
/// </summary>
/// <remarks>
/// A switch (<see cref="RequestWindowing"/>) connects to the new display server right away, on the main thread, so a
/// server that can't be reached fails the request and leaves the current connection running. Otherwise the current
/// loop stops after its iteration, the old connection is disposed (no window can be open: the app refuses to switch
/// with windows, and opening one while a switch is pending fails), and the new one's loop takes over. The callbacks
/// the app registers once at startup are handed to every connection.
/// </remarks>
[SupportedOSPlatform("linux")]
public sealed class LinuxPlatform : IPlatform, IDisposable
{
    private readonly MainThreadDispatcher _dispatcher = new();
    private WindowingRequest? _initialWindowing;
    private IPlatform? _connection;
    private GraphicalEnvironment? _environment;
    private (IPlatform Connection, GraphicalEnvironment? Environment, TaskCompletionSource Done)? _pending;
    private bool _quit;

    // What the app registers once, replayed to every connection.
    private Action? _keyboardLayoutChanged;
    private Action? _textScaleFactorChanged;
    private Action? _buttonLayoutChanged;
    private AppMenuCallbacks? _appMenuCallbacks;
    private (IReadOnlyList<Menu> Menus, Keymap Keymap)? _menus;
    private (IReadOnlyList<MenuItem> Items, Keymap Keymap)? _dockMenu;
    private (string Identifier, string Name)? _appIdentity;
    private Action<IReadOnlyList<string>>? _openUrls;

    /// <summary>Create it on the thread that will call <see cref="Run"/>: that thread becomes GPUI's main thread.</summary>
    /// <param name="sessionBusAddress">The session bus for notifications and idle-sleep inhibition (default: the user's).</param>
    /// <param name="systemBusAddress">The system bus for logind's sleep signals and the power profile (default: the system's).</param>
    public LinuxPlatform(IPlatformTextSystem textSystem, WindowingModes allowedModes = WindowingModes.All, string? sessionBusAddress = null,
        string? systemBusAddress = null)
    {
        TextSystem = textSystem;
        AllowedModes = allowedModes;
        _notifications = new Gpui.Platform.Linux.DBus.FreedesktopNotifications(_dispatcher, sessionBusAddress);
        _sessionBusAddress = sessionBusAddress;
        _systemBusAddress = systemBusAddress ?? Gpui.Platform.Linux.DBus.SystemPower.SystemBusAddress;
    }

    // Power and sleep, session-independent as in Rust's `LinuxCommon`: listeners start when a callback is registered
    // (App registers them at creation) and report on the main thread.
    private readonly string? _sessionBusAddress;
    private readonly string _systemBusAddress;
    private PowerMode _powerMode;
    private Action? _powerModeChanged;
    private Action? _systemSleep;
    private Action? _systemWake;
    private Task<IAsyncDisposable?>? _sleepWatch;
    private Task<IAsyncDisposable?>? _powerModeWatch;
    private Gpui.Platform.Linux.DBus.XdgDesktopPortal? _inhibitPortal;

    public PowerMode PowerMode => _powerMode;

    public void OnPowerModeChange(Action callback)
    {
        _powerModeChanged = callback;
        _powerModeWatch ??= Gpui.Platform.Linux.DBus.SystemPower.MonitorPowerModeAsync(_systemBusAddress, mode => PostToMain(() =>
        {
            // Rust's `handle_system_power_event`: only a change of mode is reported.
            if (mode != _powerMode)
            {
                _powerMode = mode;
                _powerModeChanged?.Invoke();
            }
        }));
    }

    public void OnSystemSleep(Action callback)
    {
        _systemSleep = callback;
        StartSleepListener();
    }

    public void OnSystemWake(Action callback)
    {
        _systemWake = callback;
        StartSleepListener();
    }

    private void StartSleepListener() =>
        _sleepWatch ??= Gpui.Platform.Linux.DBus.SystemPower.WatchSleepAsync(_systemBusAddress, sleeping => PostToMain(() => (sleeping ? _systemSleep : _systemWake)?.Invoke()));

    private void PostToMain(Action action) =>
        _dispatcher.DispatchOnMainThread(new Gpui.Scheduler.Runnable(static state => ((Action)state!)(), action), Gpui.Scheduler.Priority.High);

    /// <summary>
    /// Asks the XDG portal's <c>Inhibit</c> not to suspend (Rust's <c>prevent_idle_sleep</c>); disposing the guard closes
    /// the request. Fails when the portal is unavailable or refuses.
    /// </summary>
    public async Task<ActivityGuard> PreventIdleSleep(string reason)
    {
        Gpui.Platform.Linux.DBus.XdgDesktopPortal portal = _inhibitPortal ??= new Gpui.Platform.Linux.DBus.XdgDesktopPortal(_sessionBusAddress);
        PortalReply<string> reply = await portal.InhibitAsync("", Gpui.Platform.Linux.DBus.XdgDesktopPortal.InhibitSuspend, reason).ConfigureAwait(false);
        return reply switch
        {
            { Outcome: PortalOutcome.Success, Value: { } handle } => new ActivityGuard(() => _ = portal.CloseRequestAsync(handle)),
            { Outcome: PortalOutcome.Unavailable } => throw new InvalidOperationException("Idle sleep prevention portal is unavailable"),
            _ => throw new InvalidOperationException($"Idle sleep prevention request for \"{reason}\" was rejected"),
        };
    }

    // System notifications are session-independent, as Rust's `LinuxCommon::system_notifications`: shown in every mode,
    // headless included, and their responses still arrive after a switch.
    private readonly Gpui.Platform.Linux.DBus.FreedesktopNotifications _notifications;

    /// <summary>The modes this platform may start in or switch to.</summary>
    public WindowingModes AllowedModes { get; }

    /// <summary>The running connection (tests).</summary>
    internal IPlatform? Connection => _connection;

    public IDispatcher Dispatcher => _dispatcher;

    public IPlatformTextSystem TextSystem { get; }

    private IPlatform Current => _connection ?? throw new InvalidOperationException("The platform isn't running.");

    /// <summary>Which display server <paramref name="environment"/> selects among the windowed <paramref name="modes"/>: Wayland, then X11 (Rust's <c>select_backend</c>).</summary>
    public static LinuxBackend? SelectBackend(WindowingModes modes, GraphicalEnvironment environment)
    {
        if (modes.HasFlag(WindowingModes.Wayland) && !string.IsNullOrEmpty(environment.WaylandDisplay))
        {
            return LinuxBackend.Wayland;
        }
        if (modes.HasFlag(WindowingModes.X11) && !string.IsNullOrEmpty(environment.X11Display))
        {
            return LinuxBackend.X11;
        }
        return null;
    }

    public void SetInitialWindowing(WindowingRequest request) => _initialWindowing = request;

    /// <summary>
    /// Connects in the initial mode (Rust's <c>connect_initially</c>): windowed in the detected environment unless set
    /// otherwise, headless when that names no allowed display server and headless is allowed. Throws when the app can't
    /// start: the mode isn't allowed, or the display server can't be reached.
    /// </summary>
    private void ConnectInitially()
    {
        WindowingRequest request = _initialWindowing ?? new WindowingRequest.Windowed(GraphicalEnvironment.Detect());
        if (request is WindowingRequest.Windowed windowed && SelectBackend(AllowedModes, windowed.Environment) is { } backend)
        {
            IPlatform connection;
            try
            {
                connection = Connect(backend, windowed.Environment);
            }
            catch (InvalidOperationException) when (backend == LinuxBackend.Wayland && AllowedModes.HasFlag(WindowingModes.X11)
                && !string.IsNullOrEmpty(windowed.Environment.X11Display))
            {
                // The compositor is unreachable or unsuitable: fall back to XWayland/X11. (Rust panics here; the port
                // keeps the fallback its single-backend Application.Create had.)
                connection = Connect(LinuxBackend.X11, windowed.Environment);
            }
            Install(connection, windowed.Environment);
            return;
        }
        if (!AllowedModes.HasFlag(WindowingModes.Headless))
        {
            throw new InvalidOperationException($"{AllowedModes} does not allow starting headless, and no allowed display server was given");
        }
        Install(new HeadlessPlatform(TextSystem, _dispatcher), null);
    }

    private IPlatform Connect(LinuxBackend backend, GraphicalEnvironment environment) => backend switch
    {
        LinuxBackend.Wayland => ConnectWayland(environment),
        LinuxBackend.X11 => new X11Platform(TextSystem, new X11PlatformOptions { DisplayName = environment.X11Display, Dispatcher = _dispatcher }),
        LinuxBackend.Headless => new HeadlessPlatform(TextSystem, _dispatcher),
    };

    private WaylandPlatform ConnectWayland(GraphicalEnvironment environment)
    {
        var wayland = new WaylandPlatform(TextSystem, WaylandSocket(environment), _dispatcher);
        wayland.UseActivationToken(environment.ActivationToken);
        return wayland;
    }

    /// <summary>The socket to connect to: <c>WAYLAND_DISPLAY</c> as a path, or relative to the environment's runtime directory.</summary>
    internal static string? WaylandSocket(GraphicalEnvironment environment) =>
        environment.WaylandDisplay is { } display && !Path.IsPathRooted(display) && environment.XdgRuntimeDir is { } runtimeDir
            ? Path.Combine(runtimeDir, display)
            : environment.WaylandDisplay;

    /// <summary>Makes <paramref name="connection"/> current and hands it the app's callbacks.</summary>
    private ClipboardImagePreferences? _clipboardImagePreferences;

    private void Install(IPlatform connection, GraphicalEnvironment? environment)
    {
        _connection = connection;
        if (_clipboardImagePreferences is { } preferences)
        {
            connection.SetClipboardImagePreferences(preferences);
        }
        // Programs the connection launches (xdg-open) run in its session, as Rust's `apply_to`.
        switch (connection)
        {
            case X11Platform x11:
                x11.LaunchEnvironment = environment;
                break;
            case WaylandPlatform wayland:
                wayland.LaunchEnvironment = environment;
                break;
            default:
                break;
        }
        // Its activation token is spent by the connection.
        _environment = environment is null ? null : environment with { ActivationToken = null };
        if (_displaysChanged is { } displays)
        {
            connection.OnDisplaysChanged(displays);
        }
        if (_keyboardLayoutChanged is { } keyboard)
        {
            connection.OnKeyboardLayoutChange(keyboard);
        }
        if (_textScaleFactorChanged is { } textScale)
        {
            connection.OnTextScaleFactorChange(textScale);
        }
        if (_buttonLayoutChanged is { } buttonLayout)
        {
            connection.OnButtonLayoutChange(buttonLayout);
        }
        if (_appMenuCallbacks is { } menuCallbacks)
        {
            connection.SetAppMenuCallbacks(menuCallbacks);
        }
        if (_menus is { } menus)
        {
            connection.InstallMenus(menus.Menus, menus.Keymap);
        }
        if (_dockMenu is { } dock)
        {
            connection.SetDockMenu(dock.Items, dock.Keymap);
        }
        if (_appIdentity is { } identity)
        {
            connection.SetAppIdentity(identity.Identifier, identity.Name);
        }
        if (_openUrls is { } openUrls)
        {
            connection.OnOpenUrls(openUrls);
        }
    }

    public void Run(Action onFinishLaunching)
    {
        ConnectInitially();
        bool launched = false;
        void Launch()
        {
            if (!launched)
            {
                launched = true;
                onFinishLaunching();
            }
        }
        while (true)
        {
            Current.Run(Launch);
            if (_quit || _pending is not { } pending)
            {
                break;
            }
            // Between loops, so no event source of either connection is mid-dispatch.
            _pending = null;
            IPlatform previous = Current;
            Install(pending.Connection, pending.Environment);
            (previous as IDisposable)?.Dispose();
            // The app caches the keyboard layout and the displays, which belong to the connection (Rust's
            // `apply_pending_mode`).
            _keyboardLayoutChanged?.Invoke();
            _displaysChanged?.Invoke();
            pending.Done.SetResult();
        }
    }

    /// <summary>Linux apps quit when their last window closes.</summary>
    public bool QuitsAfterLastWindowByDefault => true;

    public void Quit()
    {
        _quit = true;
        _connection?.Quit();
    }

    /// <summary>
    /// Validates a switch, connects to the new display server, then stops the current loop so the switch is applied
    /// between loops (Rust's <c>request_mode</c>/<c>apply_pending_mode</c>).
    /// </summary>
    public Task RequestWindowing(WindowingRequest request)
    {
        if (_connection is null)
        {
            return Task.FromException(new InvalidOperationException("The platform isn't running."));
        }
        if (_pending is not null)
        {
            return Task.FromException(new InvalidOperationException("a display mode transition is already in progress"));
        }
        bool isHeadless = _connection is HeadlessPlatform;
        IPlatform next;
        GraphicalEnvironment? environment = null;
        switch (request)
        {
            case WindowingRequest.Headless when !AllowedModes.HasFlag(WindowingModes.Headless):
                return Task.FromException(new InvalidOperationException($"{AllowedModes} does not allow headless mode"));
            case WindowingRequest.Headless when isHeadless:
                return Task.FromException(new InvalidOperationException("already headless"));
            case WindowingRequest.Headless:
                next = new HeadlessPlatform(TextSystem, _dispatcher);
                break;
            case WindowingRequest.Windowed when !isHeadless:
                return Task.FromException(new InvalidOperationException($"already windowed ({_connection.CompositorName}); switch to headless mode first"));
            case WindowingRequest.Windowed windowed:
                if (SelectBackend(AllowedModes, windowed.Environment) is not { } backend)
                {
                    return Task.FromException(new InvalidOperationException($"the environment names no display server that {AllowedModes} allows"));
                }
                try
                {
                    next = Connect(backend, windowed.Environment);
                }
                catch (InvalidOperationException e)
                {
                    return Task.FromException(e);
                }
                environment = windowed.Environment;
                break;
            default:
                throw new System.Diagnostics.UnreachableException();
        }
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending = (next, environment, done);
        _connection.Quit();
        return done.Task;
    }

    public GraphicalEnvironment? GraphicalEnvironment => _connection is HeadlessPlatform or null ? null : _environment;

    public string CompositorName => _connection?.CompositorName ?? "";

    public void Activate(bool ignoringOtherApps) => Current.Activate(ignoringOtherApps);

    // The app snapshots the displays when it is created, before the first connection.
    public IReadOnlyList<IPlatformDisplay> Displays => _connection?.Displays ?? [];

    public IPlatformDisplay? PrimaryDisplay => _connection?.PrimaryDisplay;

    public IPlatformWindow OpenWindow(WindowId id, WindowParams options) =>
        _pending is not null
            ? throw new InvalidOperationException("a window was opened while switching display modes")
            : Current.OpenWindow(id, options);

    public WindowAppearance WindowAppearance => Current.WindowAppearance;

    public void WriteClipboard(ClipboardKind kind, ClipboardItem item) => Current.WriteClipboard(kind, item);

    public ClipboardItem? ReadClipboard(ClipboardKind kind) => Current.ReadClipboard(kind);

    public Task<ClipboardItem?> ReadClipboardAsync(ClipboardKind kind) => Current.ReadClipboardAsync(kind);

    /// <summary>Kept across connections, as Rust's <c>LinuxPlatform</c> keeps them.</summary>
    public void SetClipboardImagePreferences(ClipboardImagePreferences preferences)
    {
        _clipboardImagePreferences = preferences;
        _connection?.SetClipboardImagePreferences(preferences);
    }

    public void OpenUrl(string url) => Current.OpenUrl(url);

    public Task<IReadOnlyList<string>?> PromptForPaths(PathPromptOptions options) => Current.PromptForPaths(options);

    public Task<string?> PromptForNewPath(string directory, string? suggestedName) => Current.PromptForNewPath(directory, suggestedName);

    public void InstallMenus(IReadOnlyList<Menu> menus, Keymap keymap)
    {
        _menus = (menus, keymap);
        _connection?.InstallMenus(menus, keymap);
    }

    public void SetDockMenu(IReadOnlyList<MenuItem> items, Keymap keymap)
    {
        _dockMenu = (items, keymap);
        _connection?.SetDockMenu(items, keymap);
    }

    public void SetAppMenuCallbacks(AppMenuCallbacks callbacks)
    {
        _appMenuCallbacks = callbacks;
        _connection?.SetAppMenuCallbacks(callbacks);
    }

    public KeyboardLayout KeyboardLayout => _connection?.KeyboardLayout ?? KeyboardLayout.Unknown;

    public void OnKeyboardLayoutChange(Action callback)
    {
        _keyboardLayoutChanged = callback;
        _connection?.OnKeyboardLayoutChange(callback);
    }

    private Action? _displaysChanged;

    public void OnDisplaysChanged(Action callback)
    {
        _displaysChanged = callback;
        _connection?.OnDisplaysChanged(callback);
    }

    public void RevealPath(string path) => Current.RevealPath(path);

    public void OpenWithSystem(string path) => Current.OpenWithSystem(path);

    public WindowButtonLayout? ButtonLayout => _connection?.ButtonLayout;

    public float TextScaleFactor => _connection?.TextScaleFactor ?? 1f;

    public void OnTextScaleFactorChange(Action callback)
    {
        _textScaleFactorChanged = callback;
        _connection?.OnTextScaleFactorChange(callback);
    }

    public void OnButtonLayoutChange(Action callback)
    {
        _buttonLayoutChanged = callback;
        _connection?.OnButtonLayoutChange(callback);
    }

    public void SetAppIdentity(string identifier, string name)
    {
        _appIdentity = (identifier, name);
        _notifications.AppId = identifier;
        _notifications.AppName = name;
        _connection?.SetAppIdentity(identifier, name);
    }

    public void ShowSystemNotification(SystemNotification notification) => _notifications.Show(notification);

    public Task DismissSystemNotification(string tag) => Task.CompletedTask;

    public void OnSystemNotificationResponse(Action<SystemNotificationResponse> callback) => _notifications.OnResponse(callback);

    // ---- App services shared by every connection, as in Rust's LinuxPlatform ------------------

    public void Restart(string? binaryPath, IReadOnlyList<string> arguments) => LinuxAppServices.Restart(binaryPath, arguments, Quit);

    public string AppPath() => LinuxAppServices.AppPath();

    public Task WriteCredentials(string key, string username, byte[] password) => LinuxAppServices.Keyring.WriteAsync(key, username, password);

    public Task<Credentials?> ReadCredentials(string key) => LinuxAppServices.Keyring.ReadAsync(key);

    public Task DeleteCredentials(string key) => LinuxAppServices.Keyring.DeleteAsync(key);

    public Task RegisterUrlScheme(string scheme) => LinuxAppServices.RegisterUrlScheme(scheme);

    public void OnOpenUrls(Action<IReadOnlyList<string>> callback)
    {
        _openUrls = callback;
        _connection?.OnOpenUrls(callback);
    }

    public void HideCursorUntilMouseMoves() => _connection?.HideCursorUntilMouseMoves();

    public bool IsCursorVisible => _connection?.IsCursorVisible ?? true;

    public IReadOnlyList<WindowId>? WindowStack => _connection?.WindowStack;

    public void Dispose()
    {
        if (_pending is { } pending)
        {
            _pending = null;
            (pending.Connection as IDisposable)?.Dispose();
            pending.Done.TrySetCanceled();
        }
        (_connection as IDisposable)?.Dispose();
        _connection = null;
        _notifications.Dispose();
        _inhibitPortal?.Dispose();
        foreach (Task<IAsyncDisposable?>? watch in (ReadOnlySpan<Task<IAsyncDisposable?>?>)[_sleepWatch, _powerModeWatch])
        {
            _ = watch?.ContinueWith(static t =>
            {
                if (t.IsCompletedSuccessfully && t.Result is { } running)
                {
                    _ = running.DisposeAsync().AsTask();
                }
            }, TaskScheduler.Default);
        }
    }
}
