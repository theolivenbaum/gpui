using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Gpui.Scheduler;

namespace Gpui.Platform.Linux.Wayland;

/// <summary>What the event loop delivers to a window after a dispatch.</summary>
internal enum PendingEventKind : byte
{
    Input,
    Resize,
    ActiveChanged,
    HoverChanged,
    CloseRequested,
    Ime,
    AppearanceChanged,

    /// <summary>The compositor closed the surface (a layer surface's <c>closed</c>): it closes without asking.</summary>
    Closed,

    /// <summary>The toplevel's <c>suspended</c> state changed.</summary>
    VisibilityChanged,

    /// <summary>The surface's display (its primary output) changed.</summary>
    DisplayChanged,
}

/// <summary>Work recorded by a protocol listener, delivered to GPUI once dispatch has returned.</summary>
internal readonly record struct PendingEvent(WaylandWindow Window, PendingEventKind Kind, PlatformInput? Input = null, bool Flag = false, ImeInput Ime = default);

/// <summary>What an input method (or a Compose sequence) does to the focused input handler (Rust's <c>ImeInput</c>).</summary>
internal enum ImeInputKind : byte
{
    /// <summary>Replaces the marked text (or selection) with <see cref="ImeInput.Text"/>.</summary>
    InsertText,

    /// <summary>Shows <see cref="ImeInput.Text"/> as marked (pre-edit) text.</summary>
    SetMarkedText,

    /// <summary>Keeps the marked text as typed text.</summary>
    UnmarkText,

    /// <summary>Removes the marked text.</summary>
    DeleteText,
    /// <summary>delete_surrounding_text: remove <see cref="ImeInput.Selection"/> from the document.</summary>
    DeleteSurrounding,
}

internal readonly record struct ImeInput(ImeInputKind Kind, string Text = "", Range? Selection = null);

/// <summary>
/// The Wayland platform: one wl_display connection serviced by an event loop on the main thread
/// that also drains GPUI's main-thread queue. Other threads wake the loop through an eventfd.
/// Port of <c>gpui_platform_linux/src/linux/wayland/client.rs</c>.
/// </summary>
/// <remarks>
/// Listeners run inside <c>wl_display_dispatch_pending</c>. They update protocol state and queue
/// <see cref="PendingEvent"/>s; GPUI's window callbacks run from <see cref="ProcessPendingEvents"/>
/// after dispatch returns, never from inside a listener.
/// TODO(port): pointer gestures, relative pointer/constraints, touch, xdg-desktop-portal (appearance,
/// file dialogs), cursor animation, keyboard layout change notifications (no GPUI callback yet).
/// </remarks>
[SupportedOSPlatform("linux")]
public sealed unsafe class WaylandPlatform : IPlatform, IDisposable
{
    /// <summary>Lines per wheel detent, like Rust's <c>SCROLL_LINES</c>.</summary>
    private const float ScrollLines = 3f;
    private static readonly TimeSpan DoubleClickInterval = TimeSpan.FromMilliseconds(400);
    private const float DoubleClickDistance = 5f;
    private const string ActivationTokenVariable = "XDG_ACTIVATION_TOKEN";

    private readonly MainThreadDispatcher _dispatcher;

    /// <summary>Runs the software renderer's bands in parallel.</summary>
    internal Gpui.Scheduler.BackgroundExecutor RenderExecutor => _renderExecutor ??= new Gpui.Scheduler.BackgroundExecutor(_dispatcher);

    private Gpui.Scheduler.BackgroundExecutor? _renderExecutor;
    private readonly Dictionary<nint, WaylandWindow> _windows = [];
    private readonly List<WaylandOutput> _outputs = [];
    private readonly Queue<PendingEvent> _pending = new();
    private readonly List<WaylandWindow> _presentSnapshot = [];
    private readonly WaylandKeyboard _keyboard = new();
    private readonly int _wakeFd;
    private readonly nint _display;
    private nint _registry;
    private uint _seatName;
    private volatile bool _quit;
    private bool _flushBlocked;
    private bool _disposed;

    // Pointer state.
    private nint _pointer;
    private uint _pointerEnterSerial;
    private WaylandWindow? _pointerWindow;
    private Point<Pixels> _pointerPosition;
    private MouseButton? _pressedButton;
    private (uint Time, MouseButton Button, Point<Pixels> Position, int Count) _lastClick = (0, MouseButton.Left, default, 0);
    private uint _axisSource;
    private bool _scrollReceived;
    private Point<Pixels>? _continuousScroll;
    private (float X, float Y)? _discreteScroll;
    private nint _cursorTheme;
    private int _cursorThemeScale;
    private nint _cursorSurface;
    private nint _cursorShapeDevice;
    private (uint Serial, nint Surface)? _latestPress;
    private string? _startupActivationToken;

    // text-input-v3 state (Rust's ime_* fields); compose pre-edit is _composePreedit.
    private nint _textInput;
    private nint _textInputSurface;
    private bool _imeEnabled;
    private bool _composing;
    private string? _imePreedit;
    private Range? _imePreeditRange;
    private uint _textInputCommits;
    private Bounds<Pixels>? _lastImeRectangle;
    private string? _composePreedit;
    private KeyboardLayout _keyboardLayout = KeyboardLayout.Unknown;

    // Keyboard state.
    private nint _keyboardProxy;
    private WaylandWindow? _keyboardWindow;
    private Modifiers _modifiers;
    private int _repeatRate = 25;
    private TimeSpan _repeatDelay = TimeSpan.FromMilliseconds(600);
    private uint? _repeatKey;
    private Keystroke? _repeatKeystroke;
    private TimeSpan _repeatNext;

    /// <summary>
    /// Connects to <paramref name="displayName"/>, or to <c>$WAYLAND_DISPLAY</c> when null. <paramref name="dispatcher"/>
    /// is a main-thread queue to service instead of a new one (a platform that switches display servers keeps one).
    /// </summary>
    public WaylandPlatform(IPlatformTextSystem textSystem, string? displayName = null, MainThreadDispatcher? dispatcher = null)
    {
        _dispatcher = dispatcher ?? new MainThreadDispatcher();
        TextSystem = textSystem;
        DisplayName = displayName ?? Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
        SelfHandle = GCHandle.Alloc(this);
        Clipboard = new WaylandClipboard(this);
        Notifications = new Gpui.Platform.Linux.DBus.FreedesktopNotifications(_dispatcher);
        byte[]? name = displayName is null ? null : Encoding.UTF8.GetBytes(displayName + "\0");
        fixed (byte* p = name)
        {
            // SAFETY: p is null (use $WAYLAND_DISPLAY) or a NUL-terminated string alive for the call.
            _display = Wl.wl_display_connect(p);
        }
        if (_display == 0)
        {
            SelfHandle.Free();
            _keyboard.Dispose();
            throw new InvalidOperationException($"Could not connect to the Wayland display '{displayName ?? Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")}'.");
        }
        _registry = Proxy.Create(_display, Op.DisplayGetRegistry, Protocol.Registry, WlArgument.NewId);
        Proxy.AddListener(_registry, Listeners.Registry, SelfHandle);
        // First roundtrip: globals (bound in OnGlobal). Second: their initial events (seat
        // capabilities, output modes, keymap).
        Roundtrip();
        Roundtrip();
        if (Seat != 0)
        {
            // Third: events of objects created in the second (keymap, repeat info, selection).
            Roundtrip();
        }
        if (Compositor == 0 || Shm == 0 || WmBase == 0)
        {
            string missing = string.Join(", ", new[] { (Compositor, "wl_compositor"), (Shm, "wl_shm"), (WmBase, "xdg_wm_base") }
                .Where(g => g.Item1 == 0).Select(g => g.Item2));
            Dispose();
            throw new InvalidOperationException($"The Wayland compositor lacks required globals: {missing}.");
        }
        _wakeFd = Posix.eventfd(0, Posix.EFD_NONBLOCK | Posix.EFD_CLOEXEC);
        _dispatcher.Wake += WakeLoop;
        // Per the xdg-activation spec: use the launcher's token for our first window, and don't
        // pass it on to programs we start.
        _startupActivationToken = Environment.GetEnvironmentVariable(ActivationTokenVariable) is { Length: > 0 } token ? token : null;
        Environment.SetEnvironmentVariable(ActivationTokenVariable, null);
    }

    internal GCHandle SelfHandle { get; }

    internal WaylandClipboard Clipboard { get; }

    internal nint Display => _display;
    internal nint Compositor { get; private set; }
    internal nint Shm { get; private set; }
    internal nint WmBase { get; private set; }
    internal nint Seat { get; private set; }
    internal nint DataDeviceManager { get; private set; }
    internal nint DataDevice { get; private set; }
    internal nint DecorationManager { get; private set; }
    internal nint Viewporter { get; private set; }
    internal nint FractionalScaleManager { get; private set; }
    internal nint PrimarySelectionDeviceManager { get; private set; }
    internal nint PrimarySelectionDevice { get; private set; }
    internal nint Activation { get; private set; }
    internal nint TextInputManager { get; private set; }
    internal nint CursorShapeManager { get; private set; }
    internal nint KdeBlurManager { get; private set; }
    internal nint BackgroundEffectManager { get; private set; }

    /// <summary>xdg_system_bell_v1, when the compositor has it (Rust's <c>play_system_bell</c>).</summary>
    internal nint SystemBell { get; private set; }

    /// <summary>xdg_wm_dialog_v1, when the compositor has it: dialogs are marked modal (Rust's <c>globals.dialog</c>).</summary>
    internal nint WmDialog { get; private set; }

    /// <summary>The window with keyboard focus, which new dialogs and floating windows are parented to (as in Rust).</summary>
    internal WaylandWindow? KeyboardFocusedWindow => _keyboardWindow is { IsDisposed: false } window ? window : null;

    /// <summary>zxdg_exporter_v2: handles for our toplevels that other clients (the portal) can parent dialogs to.</summary>
    internal nint XdgExporter { get; private set; }

    internal nint PointerGestures { get; private set; }

    /// <summary>zwlr_layer_shell_v1, for <see cref="WindowKind.LayerShell"/> windows (wlroots compositors, KDE, …).</summary>
    internal nint LayerShell { get; private set; }

    private nint _pinchGesture;

    /// <summary>The pinch gesture object on the current pointer (tests).</summary>
    internal nint PinchGesture => _pinchGesture;

    private double _pinchScale = 1;

    private void EnsurePinchGesture()
    {
        if (_pinchGesture == 0 && PointerGestures != 0 && _pointer != 0)
        {
            _pinchGesture = Proxy.Create(PointerGestures, Op.PointerGesturesGetPinchGesture, Protocol.PointerGesturePinch, WlArgument.NewId, WlArgument.Ptr(_pointer));
            Proxy.AddListener(_pinchGesture, Listeners.PointerGesturePinch, SelfHandle);
        }
    }

    /// <summary>
    /// A pinch step on the focused window (Rust's zwp_pointer_gesture_pinch_v1 handling): the protocol
    /// reports the absolute scale since the gesture began, GPUI wants the change since the last step.
    /// </summary>
    internal void OnPinch(TouchPhase phase, double scale)
    {
        float delta = 0;
        if (phase == TouchPhase.Moved)
        {
            delta = (float)(scale - _pinchScale);
            _pinchScale = scale;
        }
        else
        {
            _pinchScale = 1;
        }
        if (_pointerWindow is { } window)
        {
            EnqueueInput(window, new PinchEvent(_pointerPosition, delta, _modifiers, phase));
        }
    }

    /// <summary>ext_background_effect_manager_v1.capabilities (bit 0: blur).</summary>
    internal uint BackgroundEffectCapabilities { get; set; }

    /// <summary>The zwp_text_input_v3 for the seat's keyboard, when the compositor has text-input-v3.</summary>
    internal nint TextInputProxy => _textInput;

    /// <summary>The surface the text input entered (focused for input methods), or 0.</summary>
    internal nint TextInputSurface => _textInputSurface;

    /// <summary>True after zwp_text_input_v3.enable was committed for the focused window.</summary>
    internal bool ImeEnabled => _imeEnabled;

    /// <summary>The last cursor rectangle sent to the input method.</summary>
    internal Bounds<Pixels>? LastImeRectangle => _lastImeRectangle;

    /// <summary>The cursor-shape device for the pointer, when the compositor has cursor-shape-v1.</summary>
    internal nint CursorShapeDevice => _cursorShapeDevice;

    /// <summary>The startup activation token not yet used by a window.</summary>
    internal string? StartupActivationToken => _startupActivationToken;

    /// <summary>
    /// Uses <paramref name="token"/> (a switched-to environment's <c>XDG_ACTIVATION_TOKEN</c>) for the first window instead
    /// of the process's (Rust's <c>environment.activation_token.or(startup.activation_token)</c>). Null keeps the process's.
    /// </summary>
    public void UseActivationToken(string? token)
    {
        if (!string.IsNullOrEmpty(token))
        {
            _startupActivationToken = token;
        }
    }

    /// <summary>Interfaces of every global the compositor advertised (diagnostics, tests).</summary>
    internal HashSet<string> AdvertisedGlobals { get; } = [];

    internal bool IsDisposed => _disposed;

    /// <summary>New windows present through Vulkan when true (<c>GPUI_RENDERER=vulkan</c>; tests set it directly).</summary>
    internal bool UseVulkan { get; set; } = WaylandVulkanPresenter.Requested;

    internal bool HasPointer => _pointer != 0;
    internal bool HasKeyboard => _keyboardProxy != 0;

    /// <summary>The newest serial from a key press, button press or focus enter, for set_selection.</summary>
    internal uint LastInputSerial { get; private set; }

    /// <summary>The newest pointer button press serial (drags and interactive moves need one).</summary>
    internal uint? LastPointerPressSerial { get; private set; }

    /// <summary>The serial of the latest pointer button or key press, which a popup grab must reference (0 before any).</summary>
    internal uint LatestPressSerial => _latestPress?.Serial ?? 0;

    /// <summary>The window GPUI knows as <paramref name="id"/>, if this platform opened it.</summary>
    internal WaylandWindow? WindowById(WindowId id) => _windows.Values.FirstOrDefault(w => w.Id == id && !w.IsDisposed);

    /// <summary>The serial set_selection requests carry: the latest press, else the latest input serial.</summary>
    internal uint SelectionSerial => _latestPress?.Serial ?? LastInputSerial;

    /// <summary>The latest key or button press and the surface focused when it arrived (Rust's <c>activation_context</c>).</summary>
    internal (uint Serial, nint Surface)? ActivationContext =>
        _latestPress is { } press && WindowFor(press.Surface) is not null ? press : null;

    internal IReadOnlyList<WaylandOutput> Outputs => _outputs;

    internal IReadOnlyCollection<WaylandWindow> Windows => _windows.Values;

    internal WaylandKeyboard Keyboard => _keyboard;

    internal int PendingEventCount => _pending.Count;

    /// <summary>Raised on the main thread after each pass of the event loop (tests check conditions here).</summary>
    internal event Action? LoopIteration;

    public IDispatcher Dispatcher => _dispatcher;

    public IPlatformTextSystem TextSystem { get; }

    public IReadOnlyList<IPlatformDisplay> Displays => [.. _outputs.Where(o => o.Ready)];

    public IPlatformDisplay? PrimaryDisplay => _outputs.FirstOrDefault(o => o.Ready);

    /// <summary>The XDG desktop portal on the session bus (connected on first use), shared with X11's implementation.</summary>
    internal Gpui.Platform.Linux.DBus.XdgDesktopPortal Portal { get; } = new();

    /// <summary>System notifications over <c>org.freedesktop.Notifications</c>.</summary>
    internal Gpui.Platform.Linux.DBus.FreedesktopNotifications Notifications { get; }

    /// <summary>The AT-SPI bridge (connects to the accessibility bus only once assistive technology is enabled).</summary>
    /// <summary>The AT-SPI bridge (tests may replace it, e.g. with one on a private session bus, before opening windows).</summary>
    internal Gpui.Platform.Linux.Accessibility.AtSpiBridge Accessibility { get; set; } = new();

    private WindowAppearance _appearance = WindowAppearance.Light;
    private IDisposable? _appearanceWatch;

    /// <summary>The portal's <c>color-scheme</c> (light until it answers, or without a portal).</summary>
    public WindowAppearance WindowAppearance => _appearance;

    private async Task WatchAppearanceAsync()
    {
        IDisposable? watch = await Portal.FollowSettingsAsync(_dispatcher, new Gpui.Platform.Linux.DBus.DesktopSettingsHandlers(
            Appearance: SetAppearance, CursorTheme: SetCursorTheme, CursorSize: SetCursorSize, ButtonLayout: SetButtonLayout, TextScaleFactor: SetTextScaleFactor, TextRenderingMode: SetTextRenderingMode)).ConfigureAwait(false);
        _dispatcher.DispatchOnMainThread(new Runnable(_ =>
        {
            if (_disposed)
            {
                watch?.Dispose();
            }
            else
            {
                _appearanceWatch = watch;
            }
        }, null), Priority.High);
    }

    private WindowButtonLayout? _buttonLayout;
    private Action? _buttonLayoutChanged;

    /// <summary>The desktop's titlebar button layout from the portal (GNOME's <c>button-layout</c>), or null until it answers.</summary>
    public WindowButtonLayout? ButtonLayout => _buttonLayout;

    public void OnButtonLayoutChange(Action callback) => _buttonLayoutChanged = callback;

    /// <summary>Applies a <c>button-layout</c> string; unparseable ones fall back to the Linux default, as in Rust.</summary>
    internal void SetButtonLayout(string layout)
    {
        WindowButtonLayout parsed = WindowButtonLayout.TryParse(layout, out WindowButtonLayout result) ? result : WindowButtonLayout.LinuxDefault;
        if (_disposed || parsed.Equals(_buttonLayout))
        {
            return;
        }
        _buttonLayout = parsed;
        _buttonLayoutChanged?.Invoke();
    }

    private float _textScaleFactor = 1f;
    private Action? _textScaleFactorChanged;

    /// <summary>GNOME's <c>text-scaling-factor</c> from the portal (1 until it answers).</summary>
    public float TextScaleFactor => _textScaleFactor;

    public void OnTextScaleFactorChange(Action callback) => _textScaleFactorChanged = callback;

    internal void SetTextScaleFactor(float factor)
    {
        if (_disposed || factor == _textScaleFactor)
        {
            return;
        }
        _textScaleFactor = factor;
        _textScaleFactorChanged?.Invoke();
    }

    private string? _cursorThemeName = Environment.GetEnvironmentVariable("XCURSOR_THEME");
    private int _cursorSize = int.TryParse(Environment.GetEnvironmentVariable("XCURSOR_SIZE"), out int size) && size > 0 ? size : 24;

    /// <summary>The cursor theme and size used when the compositor has no cursor-shape-v1 (portal, else XCURSOR_*).</summary>
    internal (string? Theme, int Size) CursorThemeSettings => (_cursorThemeName, _cursorSize);

    internal void SetCursorTheme(string theme)
    {
        if (!_disposed && theme != _cursorThemeName)
        {
            _cursorThemeName = theme;
            ReloadCursorTheme();
        }
    }

    internal void SetCursorSize(int size)
    {
        if (!_disposed && size > 0 && size != _cursorSize)
        {
            _cursorSize = size;
            ReloadCursorTheme();
        }
    }

    /// <summary>Drops the loaded theme so the next cursor loads the new one, and redraws the current cursor (Rust's <c>Cursor::set_theme</c>).</summary>
    private void ReloadCursorTheme()
    {
        if (_cursorTheme != 0)
        {
            WlCursorLib.wl_cursor_theme_destroy(_cursorTheme);
            _cursorTheme = 0;
        }
        if (_pointerWindow is { } window)
        {
            ApplyCursor(window);
        }
    }

    /// <summary>
    /// Hands the desktop's antialiasing to the text system and redraws every window when it changed (Rust's
    /// <c>XDPEvent::TextRenderingMode</c>).
    /// </summary>
    internal void SetTextRenderingMode(SystemTextRenderingMode mode)
    {
        if (_disposed || !TextSystem.SetSystemRenderingMode(mode))
        {
            return;
        }
        foreach (WaylandWindow window in _windows.Values.ToArray())
        {
            window.Callbacks.TextRenderingChanged?.Invoke();
        }
    }

    private void SetAppearance(WindowAppearance appearance)
    {
        if (_disposed || appearance == _appearance)
        {
            return;
        }
        _appearance = appearance;
        foreach (WaylandWindow window in _windows.Values.ToArray())
        {
            window.Callbacks.AppearanceChanged?.Invoke();
        }
    }

    /// <summary>The effective xkb layout of the seat's keymap (Rust's <c>LinuxKeyboardLayout</c>: id and name are the layout name).</summary>
    public KeyboardLayout KeyboardLayout => _keyboardLayout;

    // ---- connection --------------------------------------------------------------------------

    internal void Roundtrip()
    {
        if (Wl.wl_display_roundtrip(_display) < 0)
        {
            ThrowProtocolError();
        }
        Listeners.RethrowCaptured();
    }

    internal void Flush()
    {
        if (Wl.wl_display_flush(_display) < 0)
        {
            int errno = Marshal.GetLastPInvokeError();
            if (errno == Posix.EAGAIN)
            {
                // The socket buffer is full: the loop polls for POLLOUT and retries.
                _flushBlocked = true;
            }
            else
            {
                ThrowProtocolError(errno);
            }
        }
        else
        {
            _flushBlocked = false;
        }
    }

    private unsafe void ThrowProtocolError(int errno = 0)
    {
        int error = Wl.wl_display_get_error(_display);
        if (error == 0 && errno == Posix.EPIPE)
        {
            // The compositor closed the connection, usually right after sending wl_display.error:
            // read it so the exception names the protocol error instead of the broken pipe.
            if (Wl.wl_display_prepare_read(_display) == 0)
            {
                Wl.wl_display_read_events(_display);
            }
            Wl.wl_display_dispatch_pending(_display);
            error = Wl.wl_display_get_error(_display);
        }
        string detail = "";
        if (error == Posix.EPROTO)
        {
            // SAFETY: both out pointers are locals; libwayland writes the failing interface (owned by
            // its static tables) and object id.
            WlInterface* iface = null;
            uint id = 0;
            uint code = Wl.wl_display_get_protocol_error(_display, &iface, &id);
            string name = iface is null ? "?" : Marshal.PtrToStringUTF8((nint)iface->Name) ?? "?";
            detail = $": {name}#{id} error {code}";
        }
        throw new InvalidOperationException($"The Wayland connection failed (error {error}, errno {errno}){detail}. A protocol error is logged with WAYLAND_DEBUG=1.");
    }

    private void WakeLoop()
    {
        ulong one = 1;
        // SAFETY: writes 8 bytes from a stack value to our eventfd.
        Posix.write(_wakeFd, &one, sizeof(ulong));
    }

    // ---- event loop --------------------------------------------------------------------------

    /// <summary>The socket this platform connected to (a name relative to <c>XDG_RUNTIME_DIR</c>, or a path).</summary>
    public string? DisplayName { get; }

    public string CompositorName => "Wayland";

    public GraphicalEnvironment? GraphicalEnvironment => new()
    {
        WaylandDisplay = DisplayName,
        XdgRuntimeDir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"),
    };

    public void Run(Action onFinishLaunching)
    {
        _quit = false;
        _ = WatchAppearanceAsync();
        onFinishLaunching();
        var fds = stackalloc Posix.PollFd[2];
        int displayFd = Wl.wl_display_get_fd(_display);
        while (!_quit)
        {
            DispatchPending();
            _dispatcher.DrainMainThreadQueue(TimeSpan.FromMilliseconds(10));
            ProcessPendingEvents();
            FireKeyRepeat();
            // GPUI can open or close windows while drawing, so iterate a snapshot (reused, no per-pass allocation).
            _presentSnapshot.AddRange(_windows.Values);
            foreach (WaylandWindow window in _presentSnapshot)
            {
                window.PresentIfRequested();
            }
            _presentSnapshot.Clear();
            LoopIteration?.Invoke();
            if (_quit)
            {
                break;
            }
            Flush();

            // prepare_read fails while events are queued; dispatch them first.
            while (Wl.wl_display_prepare_read(_display) != 0)
            {
                DispatchPending();
            }
            Flush();
            fds[0] = new Posix.PollFd { Fd = displayFd, Events = (short)(Posix.POLLIN | (_flushBlocked ? Posix.POLLOUT : 0)) };
            fds[1] = new Posix.PollFd { Fd = _wakeFd, Events = Posix.POLLIN };
            int timeout = PollTimeout();
            // SAFETY: two pollfds on the stack.
            int ready = Posix.poll(fds, 2, timeout);
            if (ready > 0 && (fds[0].Revents & Posix.POLLIN) != 0)
            {
                if (Wl.wl_display_read_events(_display) < 0)
                {
                    ThrowProtocolError();
                }
            }
            else
            {
                Wl.wl_display_cancel_read(_display);
            }
            if (ready > 0 && (fds[0].Revents & (Posix.POLLERR | Posix.POLLHUP)) != 0)
            {
                ThrowProtocolError();
            }
            if (ready > 0 && (fds[1].Revents & Posix.POLLIN) != 0)
            {
                ulong value;
                // SAFETY: reads the 8-byte eventfd counter into a stack value.
                Posix.read(_wakeFd, &value, sizeof(ulong));
            }
        }
        Flush();
    }

    private int PollTimeout()
    {
        if (_pending.Count > 0 || _dispatcher.HasMainThreadWork || _quit)
        {
            return 0;
        }
        foreach (WaylandWindow window in _windows.Values)
        {
            if (window.HasPresentWork)
            {
                return 0;
            }
        }
        if (_repeatKey is not null && _repeatKeystroke is not null)
        {
            TimeSpan wait = _repeatNext - _dispatcher.Now;
            return wait <= TimeSpan.Zero ? 0 : (int)Math.Ceiling(wait.TotalMilliseconds);
        }
        return -1;
    }

    /// <summary>Runs queued listeners, then rethrows anything they threw.</summary>
    internal void DispatchPending()
    {
        if (Wl.wl_display_dispatch_pending(_display) < 0)
        {
            ThrowProtocolError();
        }
        Listeners.RethrowCaptured();
    }

    /// <summary>
    /// Pumps the connection without blocking: flushes requests, reads whatever the compositor has
    /// sent, dispatches it, and delivers queued events to GPUI. For tests and nested loops.
    /// </summary>
    internal void PumpOnce(int timeoutMs)
    {
        Flush();
        while (Wl.wl_display_prepare_read(_display) != 0)
        {
            DispatchPending();
        }
        var pfd = new Posix.PollFd { Fd = Wl.wl_display_get_fd(_display), Events = Posix.POLLIN };
        // SAFETY: one pollfd on the stack.
        if (Posix.poll(&pfd, 1, timeoutMs) > 0 && (pfd.Revents & Posix.POLLIN) != 0)
        {
            Wl.wl_display_read_events(_display);
        }
        else
        {
            Wl.wl_display_cancel_read(_display);
        }
        DispatchPending();
        ProcessPendingEvents();
    }

    internal void Enqueue(PendingEvent pending) => _pending.Enqueue(pending);

    /// <summary>Delivers what listeners recorded to GPUI's window callbacks.</summary>
    internal void ProcessPendingEvents()
    {
        // Commits whose done hasn't arrived apply anyway (Rust applies them on arrival).
        FlushHeldCommits();
        if (_keyboardLayoutChangePending)
        {
            _keyboardLayoutChangePending = false;
            KeyboardLayoutChanges++;
            _keyboardLayoutChanged?.Invoke();
        }
        if (_displaysChangePending)
        {
            // An output's properties were completed, or an output left (Rust's `report_displays_changed`).
            _displaysChangePending = false;
            _displaysChanged?.Invoke();
        }
        foreach (WaylandWindow window in _windows.Values)
        {
            window.UpdateScale();
        }
        while (_pending.TryDequeue(out PendingEvent pending))
        {
            WaylandWindow window = pending.Window;
            if (window.IsDisposed)
            {
                continue;
            }
            switch (pending.Kind)
            {
                case PendingEventKind.Input:
                    window.HandleInput(pending.Input!);
                    break;
                case PendingEventKind.Ime:
                    window.HandleIme(pending.Ime);
                    break;
                case PendingEventKind.Resize:
                    window.Callbacks.Resize?.Invoke(window.ContentSize, window.ScaleFactor);
                    break;
                case PendingEventKind.ActiveChanged:
                    window.IsActive = pending.Flag;
                    window.A11y?.SetWindowActive(pending.Flag);
                    window.Callbacks.ActiveStatusChange?.Invoke(pending.Flag);
                    break;
                case PendingEventKind.HoverChanged:
                    window.IsHovered = pending.Flag;
                    window.Callbacks.HoverStatusChange?.Invoke(pending.Flag);
                    break;
                case PendingEventKind.AppearanceChanged:
                    window.Callbacks.AppearanceChanged?.Invoke();
                    break;
                case PendingEventKind.CloseRequested:
                    if (window.Callbacks.ShouldClose?.Invoke() ?? true)
                    {
                        window.Close();
                    }
                    break;
                case PendingEventKind.Closed:
                    window.Close();
                    break;
                case PendingEventKind.VisibilityChanged:
                    window.Callbacks.VisibilityChange?.Invoke(window.Visibility);
                    break;
                case PendingEventKind.DisplayChanged:
                    window.Callbacks.DisplayChanged?.Invoke();
                    break;
            }
        }
    }

    public void SetAppIdentity(string identifier, string name)
    {
        Notifications.AppId = identifier;
        Notifications.AppName = name;
    }

    public void ShowSystemNotification(SystemNotification notification) => Notifications.Show(notification);

    /// <summary>Does nothing, as in Rust: notifications age out of the shade.</summary>
    public Task DismissSystemNotification(string tag) => Task.CompletedTask;

    public void OnSystemNotificationResponse(Action<SystemNotificationResponse> callback) => Notifications.OnResponse(callback);

    /// <summary>Linux apps quit when their last window closes.</summary>
    public bool QuitsAfterLastWindowByDefault => true;

    public void Quit()
    {
        _quit = true;
        WakeLoop();
    }

    /// <summary>Wayland has no application-level activation (Rust's is a no-op too); windows use xdg-activation.</summary>
    public void Activate(bool ignoringOtherApps)
    {
    }

    public IPlatformWindow OpenWindow(WindowId id, WindowParams options)
    {
        var window = new WaylandWindow(this, options) { Id = id };
        _windows.Add(window.Surface, window);
        // The launcher's startup token goes to the first window (Rust's consume_startup_activation_token).
        if (_startupActivationToken is { } token && Activation != 0)
        {
            _startupActivationToken = null;
            window.ActivateWithToken(token);
        }
        return window;
    }

    internal WaylandWindow? WindowForSurface(nint surface) => WindowFor(surface);

    internal void ForgetWindow(WaylandWindow window)
    {
        _windows.Remove(window.Surface);
        Clipboard.ForgetWindow(window);
        if (_latestPress is { } press && press.Surface == window.Surface)
        {
            _latestPress = null;
        }
        if (_textInputSurface == window.Surface)
        {
            _textInputSurface = 0;
        }
        if (_pointerWindow == window)
        {
            _pointerWindow = null;
        }
        if (_cursorHiddenWindow == window)
        {
            _cursorHiddenWindow = null;
        }
        if (_keyboardWindow == window)
        {
            _keyboardWindow = null;
            StopKeyRepeat();
        }
    }

    // ---- registry ------------------------------------------------------------------------------

    internal void OnGlobal(uint name, string iface, uint version)
    {
        AdvertisedGlobals.Add(iface);
        switch (iface)
        {
            case "wl_compositor":
                Compositor = Bind(name, Protocol.Compositor, version, Protocol.CompositorVersion);
                break;
            case "wl_shm":
                Shm = Bind(name, Protocol.Shm, version, Protocol.ShmVersion);
                Proxy.AddListener(Shm, Listeners.Shm, SelfHandle);
                break;
            case "xdg_wm_base":
                WmBase = Bind(name, Protocol.XdgWmBase, version, Protocol.XdgWmBaseVersion);
                Proxy.AddListener(WmBase, Listeners.XdgWmBase, SelfHandle);
                break;
            case "wl_seat" when Seat == 0:
                Seat = Bind(name, Protocol.Seat, version, Protocol.SeatVersion);
                _seatName = name;
                Proxy.AddListener(Seat, Listeners.Seat, SelfHandle);
                EnsureDataDevice();
                break;
            case "wl_output":
                _outputs.Add(new WaylandOutput(Bind(name, Protocol.Output, version, Protocol.OutputVersion), name, () => _displaysChangePending = true));
                break;
            case "wl_data_device_manager":
                DataDeviceManager = Bind(name, Protocol.DataDeviceManager, version, Protocol.DataDeviceManagerVersion);
                EnsureDataDevice();
                break;
            case "zxdg_decoration_manager_v1":
                DecorationManager = Bind(name, Protocol.DecorationManager, version, Protocol.DecorationManagerVersion);
                break;
            case "wp_viewporter":
                Viewporter = Bind(name, Protocol.Viewporter, version, Protocol.ViewporterVersion);
                break;
            case "wp_fractional_scale_manager_v1":
                FractionalScaleManager = Bind(name, Protocol.FractionalScaleManager, version, Protocol.FractionalScaleManagerVersion);
                break;
            case "zwp_primary_selection_device_manager_v1":
                PrimarySelectionDeviceManager = Bind(name, Protocol.PrimarySelectionDeviceManager, version, Protocol.PrimarySelectionDeviceManagerVersion);
                EnsureDataDevice();
                break;
            case "xdg_activation_v1":
                Activation = Bind(name, Protocol.Activation, version, Protocol.ActivationVersion);
                break;
            case "zwp_text_input_manager_v3":
                TextInputManager = Bind(name, Protocol.TextInputManager, version, Protocol.TextInputManagerVersion);
                EnsureTextInput();
                break;
            case "wp_cursor_shape_manager_v1":
                CursorShapeManager = Bind(name, Protocol.CursorShapeManager, version, Protocol.CursorShapeManagerVersion);
                EnsureCursorShapeDevice();
                break;
            case "org_kde_kwin_blur_manager":
                KdeBlurManager = Bind(name, Protocol.KdeBlurManager, version, Protocol.KdeBlurManagerVersion);
                break;
            case "xdg_system_bell_v1":
                SystemBell = Bind(name, Protocol.SystemBell, version, Protocol.SystemBellVersion);
                break;
            case "xdg_wm_dialog_v1":
                WmDialog = Bind(name, Protocol.WmDialog, version, Protocol.WmDialogVersion);
                break;
            case "zxdg_exporter_v2":
                XdgExporter = Bind(name, Protocol.XdgExporter, version, Protocol.XdgExporterVersion);
                break;
            case "zwlr_layer_shell_v1":
                LayerShell = Bind(name, Protocol.LayerShell, version, Protocol.LayerShellVersion);
                break;
            case "zwp_pointer_gestures_v1":
                PointerGestures = Bind(name, Protocol.PointerGestures, version, Protocol.PointerGesturesVersion);
                EnsurePinchGesture();
                break;
            case "ext_background_effect_manager_v1":
                BackgroundEffectManager = Bind(name, Protocol.BackgroundEffectManager, version, Protocol.BackgroundEffectManagerVersion);
                Proxy.AddListener(BackgroundEffectManager, Listeners.BackgroundEffectManager, SelfHandle);
                break;
            default:
                break;
        }
    }

    internal void OnGlobalRemove(uint name)
    {
        int index = _outputs.FindIndex(o => o.GlobalName == name);
        if (index >= 0)
        {
            WaylandOutput output = _outputs[index];
            _outputs.RemoveAt(index);
            // Only an output GPUI saw complete was reported, so only its removal is a change (Rust's `was_complete`).
            _displaysChangePending |= output.Ready;
            output.Dispose();
        }
        else if (name == _seatName && Seat != 0)
        {
            ReleaseSeat();
        }
    }

    private nint Bind(uint name, WlInterface* iface, uint advertised, uint supported)
    {
        uint version = Math.Min(advertised, supported);
        return Proxy.CreateVersioned(_registry, Op.RegistryBind, iface, version,
            WlArgument.UInt(name), WlArgument.Ptr((nint)iface->Name), WlArgument.UInt(version), WlArgument.NewId);
    }

    private void EnsureDataDevice()
    {
        if (DataDevice == 0 && Seat != 0 && DataDeviceManager != 0)
        {
            DataDevice = Proxy.Create(DataDeviceManager, Op.DataDeviceManagerGetDataDevice, Protocol.DataDevice, WlArgument.NewId, WlArgument.Ptr(Seat));
            Proxy.AddListener(DataDevice, Listeners.DataDevice, SelfHandle);
        }
        if (PrimarySelectionDevice == 0 && Seat != 0 && PrimarySelectionDeviceManager != 0)
        {
            PrimarySelectionDevice = Proxy.Create(PrimarySelectionDeviceManager, Op.PrimarySelectionDeviceManagerGetDevice, Protocol.PrimarySelectionDevice,
                WlArgument.NewId, WlArgument.Ptr(Seat));
            Proxy.AddListener(PrimarySelectionDevice, Listeners.PrimarySelectionDevice, SelfHandle);
        }
    }

    /// <summary>A text input per keyboard, as in Rust (created with the wl_keyboard).</summary>
    private void EnsureTextInput()
    {
        if (_textInput == 0 && TextInputManager != 0 && Seat != 0 && _keyboardProxy != 0)
        {
            _textInput = Proxy.Create(TextInputManager, Op.TextInputManagerGetTextInput, Protocol.TextInput, WlArgument.NewId, WlArgument.Ptr(Seat));
            Proxy.AddListener(_textInput, Listeners.TextInput, SelfHandle);
        }
    }

    private void DestroyTextInput()
    {
        if (_textInput != 0)
        {
            Proxy.Destroy(_textInput, Op.TextInputDestroy);
            _textInput = 0;
        }
        _textInputSurface = 0;
        _imeEnabled = false;
        _composing = false;
        _imePreedit = null;
        _imePreeditRange = null;
        _lastImeRectangle = null;
        _textInputCommits = 0;
    }

    private void EnsureCursorShapeDevice()
    {
        if (_cursorShapeDevice == 0 && CursorShapeManager != 0 && _pointer != 0)
        {
            _cursorShapeDevice = Proxy.Create(CursorShapeManager, Op.CursorShapeManagerGetPointer, Protocol.CursorShapeDevice, WlArgument.NewId, WlArgument.Ptr(_pointer));
        }
    }

    private void ReleaseSeat()
    {
        OnSeatCapabilities(0);
        if (PrimarySelectionDevice != 0)
        {
            Proxy.Destroy(PrimarySelectionDevice, Op.PrimarySelectionDeviceDestroy);
            PrimarySelectionDevice = 0;
        }
        if (DataDevice != 0)
        {
            if (Wl.wl_proxy_get_version(DataDevice) >= 2)
            {
                Proxy.Destroy(DataDevice, Op.DataDeviceRelease);
            }
            else
            {
                Wl.wl_proxy_destroy(DataDevice);
            }
            DataDevice = 0;
        }
        if (Wl.wl_proxy_get_version(Seat) >= 5)
        {
            Proxy.Destroy(Seat, Op.SeatRelease);
        }
        else
        {
            Wl.wl_proxy_destroy(Seat);
        }
        Seat = 0;
    }

    // ---- seat ------------------------------------------------------------------------------------

    internal void OnSeatCapabilities(uint capabilities)
    {
        const uint pointerCap = 1, keyboardCap = 2;
        bool hasPointer = (capabilities & pointerCap) != 0;
        bool hasKeyboard = (capabilities & keyboardCap) != 0;
        if (hasPointer && _pointer == 0)
        {
            _pointer = Proxy.Create(Seat, Op.SeatGetPointer, Protocol.Pointer, WlArgument.NewId);
            Proxy.AddListener(_pointer, Listeners.Pointer, SelfHandle);
            EnsureCursorShapeDevice();
            EnsurePinchGesture();
        }
        else if (!hasPointer && _pointer != 0)
        {
            if (_pinchGesture != 0)
            {
                Proxy.Destroy(_pinchGesture, Op.PointerGesturePinchDestroy);
                _pinchGesture = 0;
            }
            if (_cursorShapeDevice != 0)
            {
                Proxy.Destroy(_cursorShapeDevice, Op.CursorShapeDeviceDestroy);
                _cursorShapeDevice = 0;
            }
            ReleaseInputProxy(_pointer, Op.PointerRelease);
            _pointer = 0;
            _pointerWindow = null;
        }
        if (hasKeyboard && _keyboardProxy == 0)
        {
            _keyboardProxy = Proxy.Create(Seat, Op.SeatGetKeyboard, Protocol.Keyboard, WlArgument.NewId);
            Proxy.AddListener(_keyboardProxy, Listeners.Keyboard, SelfHandle);
            EnsureTextInput();
        }
        else if (!hasKeyboard && _keyboardProxy != 0)
        {
            DestroyTextInput();
            _composePreedit = null;
            ReleaseInputProxy(_keyboardProxy, Op.KeyboardRelease);
            _keyboardProxy = 0;
            _keyboardWindow = null;
            StopKeyRepeat();
        }
    }

    private static void ReleaseInputProxy(nint proxy, uint releaseOpcode)
    {
        if (Wl.wl_proxy_get_version(proxy) >= 3)
        {
            Proxy.Destroy(proxy, releaseOpcode);
        }
        else
        {
            Wl.wl_proxy_destroy(proxy);
        }
    }

    private WaylandWindow? WindowFor(nint surface) => surface != 0 && _windows.TryGetValue(surface, out WaylandWindow? window) ? window : null;

    private void EnqueueInput(WaylandWindow window, PlatformInput input) => _pending.Enqueue(new PendingEvent(window, PendingEventKind.Input, input));

    // ---- pointer ---------------------------------------------------------------------------------

    internal void OnPointerEnter(uint serial, nint surface, double x, double y)
    {
        _cursorHiddenWindow = null;
        _pointerEnterSerial = serial;
        _pointerWindow = WindowFor(surface);
        _pointerPosition = new Point<Pixels>((float)x, (float)y);
        if (_pointerWindow is { } window)
        {
            window.MousePosition = _pointerPosition;
            _pending.Enqueue(new PendingEvent(window, PendingEventKind.HoverChanged, Flag: true));
            EnqueueInput(window, new MouseMoveEvent(_pointerPosition, _pressedButton, _modifiers));
            ApplyCursor(window);
        }
    }

    internal void OnPointerLeave(uint serial, nint surface)
    {
        if (_pointerWindow is { } window)
        {
            EnqueueInput(window, new MouseExitEvent(_pointerPosition, _pressedButton, _modifiers));
            _pending.Enqueue(new PendingEvent(window, PendingEventKind.HoverChanged, Flag: false));
        }
        _pointerWindow = null;
        _pressedButton = null;
        _cursorHiddenWindow = null;
    }

    internal void OnPointerMotion(uint time, double x, double y)
    {
        if (_pointerWindow is null)
        {
            return;
        }
        _pointerPosition = new Point<Pixels>((float)x, (float)y);
        RestoreCursorAfterHide();
        if (_pointerWindow is { } window)
        {
            window.MousePosition = _pointerPosition;
            window.Modifiers = _modifiers;
            EnqueueInput(window, new MouseMoveEvent(_pointerPosition, _pressedButton, _modifiers));
        }
    }

    internal void OnPointerButton(uint serial, uint time, uint button, uint state)
    {
        MouseButton? mapped = button switch
        {
            0x110 => MouseButton.Left,      // BTN_LEFT
            0x111 => MouseButton.Right,     // BTN_RIGHT
            0x112 => MouseButton.Middle,    // BTN_MIDDLE
            0x113 => MouseButton.Back,      // BTN_SIDE
            0x114 => MouseButton.Forward,   // BTN_EXTRA
            _ => null,
        };
        bool pressed = state == 1;
        if (pressed)
        {
            LastInputSerial = serial;
            LastPointerPressSerial = serial;
            _latestPress = (serial, _pointerWindow?.Surface ?? 0);
        }
        if (mapped is not { } mouseButton || _pointerWindow is not { } window)
        {
            return;
        }
        if (pressed && _keyboardWindow is { } focused)
        {
            if (_composing && _textInput != 0)
            {
                // text-input-v3 has no reset request: disable and enable again, keeping the text.
                SetImeEnabled(false);
                SetImeEnabled(true);
                _pending.Enqueue(new PendingEvent(focused, PendingEventKind.Ime, Ime: new ImeInput(ImeInputKind.UnmarkText)));
            }
            else if (_composePreedit is { } text)
            {
                _composePreedit = null;
                _keyboard.ResetCompose();
                _pending.Enqueue(new PendingEvent(focused, PendingEventKind.Ime, Ime: new ImeInput(ImeInputKind.InsertText, text)));
            }
        }
        if (pressed)
        {
            bool repeat = _lastClick.Count > 0 && _lastClick.Button == mouseButton
                && TimeSpan.FromMilliseconds(unchecked(time - _lastClick.Time)) <= DoubleClickInterval
                && Math.Abs(_pointerPosition.X.Value - _lastClick.Position.X.Value) <= DoubleClickDistance
                && Math.Abs(_pointerPosition.Y.Value - _lastClick.Position.Y.Value) <= DoubleClickDistance;
            int count = repeat ? _lastClick.Count + 1 : 1;
            _lastClick = (time, mouseButton, _pointerPosition, count);
            _pressedButton = mouseButton;
            EnqueueInput(window, new MouseDownEvent(mouseButton, _pointerPosition, _modifiers, count));
        }
        else
        {
            _pressedButton = null;
            EnqueueInput(window, new MouseUpEvent(mouseButton, _pointerPosition, _modifiers, Math.Max(1, _lastClick.Count)));
        }
    }

    internal void OnPointerAxisSource(uint source) => _axisSource = source;

    internal void OnPointerAxis(uint time, uint axis, double value)
    {
        const uint wheel = 0;
        // Wheels also send discrete steps; prefer those.
        if (_axisSource == wheel && Wl.wl_proxy_get_version(_pointer) >= 5)
        {
            return;
        }
        bool horizontal = axis == 1 || _modifiers.Has(Modifiers.Shift);
        float delta = (float)(value * 3.0 * -1.0);
        Point<Pixels> current = _continuousScroll ?? default;
        _continuousScroll = horizontal ? new Point<Pixels>(current.X + delta, current.Y) : new Point<Pixels>(current.X, current.Y + delta);
        _scrollReceived = true;
        if (_pointer == 0 || Wl.wl_proxy_get_version(_pointer) < 5)
        {
            OnPointerFrame();
        }
    }

    internal void OnPointerAxisDiscrete(uint axis, int discrete)
    {
        bool horizontal = axis == 1 || _modifiers.Has(Modifiers.Shift);
        float delta = discrete * -1f * ScrollLines;
        (float x, float y) = _discreteScroll ?? (0, 0);
        _discreteScroll = horizontal ? (x + delta, y) : (x, y + delta);
        _scrollReceived = true;
    }

    internal void OnPointerFrame()
    {
        if (!_scrollReceived)
        {
            return;
        }
        _scrollReceived = false;
        Point<Pixels>? continuous = _continuousScroll;
        (float X, float Y)? discrete = _discreteScroll;
        _continuousScroll = null;
        _discreteScroll = null;
        if (_pointerWindow is not { } window)
        {
            return;
        }
        if (continuous is { } pixels)
        {
            EnqueueInput(window, new ScrollWheelEvent(_pointerPosition, ScrollDelta.FromPixels(pixels), _modifiers));
        }
        else if (discrete is { } lines)
        {
            EnqueueInput(window, new ScrollWheelEvent(_pointerPosition, ScrollDelta.FromLines(lines.X, lines.Y), _modifiers));
        }
    }

    // ---- cursor ----------------------------------------------------------------------------------

    private WaylandWindow? _cursorHiddenWindow;

    /// <summary>Hides the pointer over the hovered surface until it moves (Rust's <c>hide_cursor_until_mouse_moves</c>).</summary>
    public void HideCursorUntilMouseMoves()
    {
        if (_cursorHiddenWindow is not null || _pointerWindow is not { } window || _pointer == 0)
        {
            return;
        }
        Proxy.Send(_pointer, Op.PointerSetCursor, WlArgument.UInt(_pointerEnterSerial), WlArgument.Ptr(0), WlArgument.Int(0), WlArgument.Int(0));
        _cursorHiddenWindow = window;
    }

    /// <summary>False while <see cref="HideCursorUntilMouseMoves"/> is in effect.</summary>
    public bool IsCursorVisible => _cursorHiddenWindow is null;

    internal void RestoreCursorAfterHide()
    {
        if (_cursorHiddenWindow is null)
        {
            return;
        }
        _cursorHiddenWindow = null;
        if (_pointerWindow is { } window)
        {
            ApplyCursor(window);
        }
    }

    /// <summary>Shows <paramref name="window"/>'s cursor if the pointer is over it.</summary>
    internal void ApplyCursor(WaylandWindow window)
    {
        // Don't clobber the invisible cursor; restoring applies the window's style.
        if (_pointer == 0 || _pointerWindow != window || _cursorHiddenWindow is not null)
        {
            return;
        }
        // A window blocked by a dialog shows the default cursor (Rust's pointer motion over a blocked window).
        CursorStyle style = window.IsBlocked ? CursorStyle.Arrow : window.CursorStyle;
        if (style == CursorStyle.None)
        {
            Proxy.Send(_pointer, Op.PointerSetCursor, WlArgument.UInt(_pointerEnterSerial), WlArgument.Ptr(0), WlArgument.Int(0), WlArgument.Int(0));
            return;
        }
        if (_cursorShapeDevice != 0)
        {
            // The compositor draws the cursor from its own theme (cursor-shape-v1).
            Proxy.Send(_cursorShapeDevice, Op.CursorShapeDeviceSetShape, WlArgument.UInt(_pointerEnterSerial), WlArgument.UInt(CursorShape(style)));
            LastCursorShape = CursorShape(style);
            return;
        }
        int scale = Math.Max(1, (int)MathF.Ceiling(window.ScaleFactor));
        WlCursorImage* image = LoadCursorImage(style, scale);
        if (image == null)
        {
            return;
        }
        nint buffer = WlCursorLib.wl_cursor_image_get_buffer(image);
        if (buffer == 0)
        {
            return;
        }
        if (_cursorSurface == 0)
        {
            _cursorSurface = Proxy.Create(Compositor, Op.CompositorCreateSurface, Protocol.Surface, WlArgument.NewId);
        }
        if (Wl.wl_proxy_get_version(_cursorSurface) >= 3)
        {
            Proxy.Send(_cursorSurface, Op.SurfaceSetBufferScale, WlArgument.Int(scale));
        }
        Proxy.Send(_cursorSurface, Op.SurfaceAttach, WlArgument.Ptr(buffer), WlArgument.Int(0), WlArgument.Int(0));
        Proxy.Send(_cursorSurface, Op.SurfaceDamage, WlArgument.Int(0), WlArgument.Int(0), WlArgument.Int(int.MaxValue), WlArgument.Int(int.MaxValue));
        Proxy.Send(_cursorSurface, Op.SurfaceCommit);
        Proxy.Send(_pointer, Op.PointerSetCursor, WlArgument.UInt(_pointerEnterSerial), WlArgument.Ptr(_cursorSurface),
            WlArgument.Int((int)(image->HotspotX / scale)), WlArgument.Int((int)(image->HotspotY / scale)));
        LastCursorImageSize = (image->Width, image->Height);
    }

    /// <summary>The size of the last themed cursor image set on the pointer (tests).</summary>
    internal (uint Width, uint Height) LastCursorImageSize { get; private set; }

    private WlCursorImage* LoadCursorImage(CursorStyle style, int scale)
    {
        if (_cursorTheme == 0 || _cursorThemeScale != scale)
        {
            if (_cursorTheme != 0)
            {
                WlCursorLib.wl_cursor_theme_destroy(_cursorTheme);
            }
            int size = _cursorSize;
            string? themeName = _cursorThemeName;
            byte[]? nameBytes = themeName is null ? null : Encoding.UTF8.GetBytes(themeName + "\0");
            fixed (byte* p = nameBytes)
            {
                // SAFETY: p is null (default theme) or NUL-terminated; libwayland-cursor copies it.
                _cursorTheme = WlCursorLib.wl_cursor_theme_load(p, size * scale, Shm);
            }
            _cursorThemeScale = scale;
            if (_cursorTheme == 0)
            {
                return null;
            }
        }
        foreach (string name in CursorNames(style))
        {
            byte[] bytes = Encoding.ASCII.GetBytes(name + "\0");
            fixed (byte* p = bytes)
            {
                // SAFETY: p is NUL-terminated; the theme owns the returned cursor.
                WlCursor* cursor = WlCursorLib.wl_cursor_theme_get_cursor(_cursorTheme, p);
                if (cursor != null && cursor->ImageCount > 0 && cursor->Images != null && cursor->Images[0] != null)
                {
                    // TODO(port): animated cursors (image delays).
                    return cursor->Images[0];
                }
            }
        }
        return null;
    }

    /// <summary>The last wp_cursor_shape_device_v1 shape sent (tests).</summary>
    internal uint LastCursorShape { get; private set; }

    /// <summary><c>wp_cursor_shape_device_v1.shape</c> for a style (Rust's <c>to_shape</c>).</summary>
    internal static uint CursorShape(CursorStyle style) => style switch
    {
        CursorStyle.Arrow => 1,                          // default
        CursorStyle.IBeam => 9,                          // text
        CursorStyle.Crosshair => 8,                      // crosshair
        CursorStyle.ClosedHand => 17,                    // grabbing
        CursorStyle.OpenHand => 16,                      // grab
        CursorStyle.PointingHand => 4,                   // pointer
        CursorStyle.ResizeLeft => 25,                    // w_resize
        CursorStyle.ResizeRight => 18,                   // e_resize
        CursorStyle.ResizeLeftRight => 26,               // ew_resize
        CursorStyle.ResizeUp => 19,                      // n_resize
        CursorStyle.ResizeDown => 22,                    // s_resize
        CursorStyle.ResizeUpDown => 27,                  // ns_resize
        CursorStyle.ResizeUpLeftDownRight => 29,         // nwse_resize
        CursorStyle.ResizeUpRightDownLeft => 28,         // nesw_resize
        CursorStyle.ResizeColumn => 30,                  // col_resize
        CursorStyle.ResizeRow => 31,                     // row_resize
        CursorStyle.IBeamCursorForVerticalLayout => 10,  // vertical_text
        CursorStyle.OperationNotAllowed => 15,           // not_allowed
        CursorStyle.DragLink => 11,                      // alias
        CursorStyle.DragCopy => 12,                      // copy
        CursorStyle.ContextualMenu => 2,                 // context_menu
        CursorStyle.None => 1,
    };

    /// <summary>Cursor names to try in order, from Rust's <c>cursor_style_to_icon_names</c>.</summary>
    internal static string[] CursorNames(CursorStyle style) => style switch
    {
        CursorStyle.Arrow => ["default", "left_ptr"],
        CursorStyle.IBeam => ["text", "xterm"],
        CursorStyle.Crosshair => ["crosshair", "cross"],
        CursorStyle.ClosedHand => ["closedhand", "grabbing", "hand2"],
        CursorStyle.OpenHand => ["openhand", "grab", "hand1"],
        CursorStyle.PointingHand => ["pointer", "hand", "hand2"],
        CursorStyle.ResizeLeft => ["w-resize", "left_side"],
        CursorStyle.ResizeRight => ["e-resize", "right_side"],
        CursorStyle.ResizeLeftRight => ["ew-resize", "sb_h_double_arrow"],
        CursorStyle.ResizeUp => ["n-resize", "top_side"],
        CursorStyle.ResizeDown => ["s-resize", "bottom_side"],
        CursorStyle.ResizeUpDown => ["sb_v_double_arrow", "ns-resize"],
        CursorStyle.ResizeUpLeftDownRight => ["size_fdiag", "bd_double_arrow", "nwse-resize"],
        CursorStyle.ResizeUpRightDownLeft => ["size_bdiag", "nesw-resize", "fd_double_arrow"],
        CursorStyle.ResizeColumn => ["col-resize", "sb_h_double_arrow"],
        CursorStyle.ResizeRow => ["row-resize", "sb_v_double_arrow"],
        CursorStyle.IBeamCursorForVerticalLayout => ["vertical-text"],
        CursorStyle.OperationNotAllowed => ["not-allowed", "crossed_circle"],
        CursorStyle.DragLink => ["alias"],
        CursorStyle.DragCopy => ["copy"],
        CursorStyle.ContextualMenu => ["context-menu"],
        CursorStyle.None => [],
    };

    // ---- keyboard --------------------------------------------------------------------------------

    internal void OnKeymap(uint format, int fd, uint size)
    {
        try
        {
            if (format != 1 || size == 0)
            {
                return;
            }
            // SAFETY: a read-only private mapping of the compositor's keymap fd, unmapped below.
            void* data = Posix.mmap(null, size, Posix.PROT_READ, Posix.MAP_PRIVATE, fd, 0);
            if (data == Posix.MAP_FAILED)
            {
                return;
            }
            try
            {
                _keyboard.LoadKeymap(new ReadOnlySpan<byte>(data, (int)size));
                UpdateKeyboardLayout();
            }
            finally
            {
                Posix.munmap(data, size);
            }
        }
        finally
        {
            Posix.close(fd);
        }
    }

    internal void OnKeyboardEnter(uint serial, nint surface)
    {
        LastInputSerial = serial;
        _keyboardWindow = WindowFor(surface);
        if (_keyboardWindow is { } window)
        {
            _pending.Enqueue(new PendingEvent(window, PendingEventKind.ActiveChanged, Flag: true));
        }
        UpdateIme();
    }

    internal void OnKeyboardLeave(uint serial, nint surface)
    {
        StopKeyRepeat();
        RestoreCursorAfterHide();
        if (_keyboardWindow is { } window)
        {
            _keyboard.ResetCompose();
            _composePreedit = null;
            _pending.Enqueue(new PendingEvent(window, PendingEventKind.Ime, Ime: new ImeInput(ImeInputKind.DeleteText)));
            _pending.Enqueue(new PendingEvent(window, PendingEventKind.ActiveChanged, Flag: false));
        }
        _keyboardWindow = null;
        UpdateIme();
    }

    internal void OnKey(uint serial, uint time, uint key, uint state)
    {
        bool pressed = state == 1;
        if (pressed)
        {
            LastInputSerial = serial;
            _latestPress = (serial, _keyboardWindow?.Surface ?? 0);
        }
        if (_keyboardWindow is not { } window || !_keyboard.HasKeymap)
        {
            return;
        }
        uint sym = _keyboard.KeySym(key);
        if (WaylandKeyboard.IsModifierKeySym(sym))
        {
            return;
        }
        Keystroke keystroke = _keyboard.ToKeystroke(key);
        window.Modifiers = _modifiers;
        if (pressed)
        {
            keystroke = Compose(window, sym, keystroke);
            EnqueueInput(window, new KeyDownEvent(keystroke));
            if (_repeatRate > 0 && _keyboard.KeyRepeats(key))
            {
                _repeatKey = key;
                _repeatKeystroke = keystroke;
                _repeatNext = _dispatcher.Now + _repeatDelay;
            }
            else
            {
                StopKeyRepeat();
            }
        }
        else
        {
            EnqueueInput(window, new KeyUpEvent(keystroke));
            if (_repeatKey == key)
            {
                StopKeyRepeat();
            }
        }
    }

    /// <summary>
    /// Dead keys and Compose sequences, as in Rust's wl_keyboard key handler: while composing the
    /// partial sequence is marked text and the key types nothing; the final key carries the composed
    /// character; a cancelled sequence types what it had and starts over with the new key.
    /// </summary>
    private Keystroke Compose(WaylandWindow window, uint sym, Keystroke keystroke)
    {
        if (!_keyboard.HasCompose)
        {
            return keystroke;
        }
        switch (_keyboard.FeedCompose(sym))
        {
            case ComposeStatus.Composing:
                _composePreedit = _keyboard.ComposeUtf8() ?? WaylandKeyboard.UnderlyingDeadKey(sym);
                _pending.Enqueue(new PendingEvent(window, PendingEventKind.Ime, Ime: new ImeInput(ImeInputKind.SetMarkedText, _composePreedit ?? "")));
                return keystroke with { KeyChar = null };
            case ComposeStatus.Composed:
            {
                _composePreedit = null;
                string? composed = _keyboard.ComposeUtf8();
                uint composedSym = _keyboard.ComposeKeySym();
                return keystroke with
                {
                    KeyChar = composed,
                    Key = composedSym != 0 ? WaylandKeyboard.KeySymName(composedSym) : keystroke.Key,
                };
            }
            case ComposeStatus.Cancelled:
            {
                string? previous = _composePreedit;
                _composePreedit = WaylandKeyboard.UnderlyingDeadKey(sym);
                if (previous is not null)
                {
                    _pending.Enqueue(new PendingEvent(window, PendingEventKind.Ime, Ime: new ImeInput(ImeInputKind.InsertText, previous)));
                }
                if (_composePreedit is { } current)
                {
                    _pending.Enqueue(new PendingEvent(window, PendingEventKind.Ime, Ime: new ImeInput(ImeInputKind.SetMarkedText, current)));
                }
                // The cancelling key may start a new sequence.
                _keyboard.FeedCompose(sym);
                return keystroke;
            }
            case ComposeStatus.Nothing:
                return keystroke;
        }
        return keystroke;
    }

    private Capslock _capslock;

    internal void OnModifiers(uint serial, uint depressed, uint latched, uint locked, uint group)
    {
        uint oldLayout = _keyboard.LayoutIndex;
        Modifiers modifiers = _keyboard.UpdateMask(depressed, latched, locked, group);
        Capslock capslock = _keyboard.Capslock;
        if (modifiers != _modifiers || capslock != _capslock)
        {
            _modifiers = modifiers;
            _capslock = capslock;
            if (_keyboardWindow is { } window)
            {
                window.Modifiers = modifiers;
                window.Capslock = capslock;
                EnqueueInput(window, new ModifiersChangedEvent(modifiers, capslock));
            }
        }
        if (_keyboard.LayoutIndex != oldLayout)
        {
            UpdateKeyboardLayout();
        }
    }

    private Action? _keyboardLayoutChanged;
    private Action? _displaysChanged;
    private bool _displaysChangePending;

    public void OnDisplaysChanged(Action callback) => _displaysChanged = callback;
    private bool _keyboardLayoutChangePending;

    public void OnKeyboardLayoutChange(Action callback) => _keyboardLayoutChanged = callback;

    /// <summary>Times GPUI was told the layout changed (tests).</summary>
    internal int KeyboardLayoutChanges { get; private set; }

    /// <summary>Rust's <c>handle_keyboard_layout_change</c>: GPUI hears about it after dispatch returns.</summary>
    private void UpdateKeyboardLayout()
    {
        string name = _keyboard.HasKeymap ? _keyboard.LayoutName : KeyboardLayout.Unknown.Name;
        if (name != _keyboardLayout.Name)
        {
            bool first = _keyboardLayout == KeyboardLayout.Unknown;
            _keyboardLayout = name == KeyboardLayout.Unknown.Name ? KeyboardLayout.Unknown : new KeyboardLayout(name, name);
            // The first keymap isn't a change: the layout was just unknown until the seat sent it.
            _keyboardLayoutChangePending |= !first;
        }
    }

    // ---- text-input-v3 ---------------------------------------------------------------------------

    internal void OnTextInputEnter(nint surface)
    {
        _textInputSurface = surface;
        UpdateIme();
    }

    internal void OnTextInputLeave(nint surface)
    {
        _textInputSurface = 0;
        UpdateIme();
    }

    internal void OnTextInputPreedit(string? text, int cursorBegin, int cursorEnd)
    {
        _composing = true;
        _imePreedit = text;
        _imePreeditRange = text is null ? null : Utf8ByteRangeToUtf16(text, cursorBegin, cursorEnd);
    }

    /// <summary>
    /// Committed text, applied right away as Rust does. One-byte (ASCII) commits become key presses so
    /// key bindings still see characters an IME passed through; longer text is inserted.
    /// </summary>
    internal void OnTextInputCommit(string? text)
    {
        _composing = false;
        if (_keyboardWindow is not { } window || text is null)
        {
            return;
        }
        _imeChangedText = true;
        // Held until done (or the end of this dispatch), so a delete_surrounding_text of the same batch
        // applies first, as text-input-v3 orders them.
        _heldCommits.Add(Encoding.UTF8.GetByteCount(text) == 1
            ? new PendingEvent(window, PendingEventKind.Input, new KeyDownEvent(new Keystroke(Modifiers.None, text, text)))
            : new PendingEvent(window, PendingEventKind.Ime, Ime: new ImeInput(ImeInputKind.InsertText, text)));
    }

    internal void OnTextInputDone(uint serial)
    {
        if (_keyboardWindow is not { } window)
        {
            _pendingDelete = null;
            FlushHeldCommits();
            return;
        }
        ApplyDeleteSurrounding(window);
        FlushHeldCommits();
        if (_imePreedit is { } text)
        {
            Range? range = _imePreeditRange;
            _imePreedit = null;
            _imePreeditRange = null;
            _pending.Enqueue(new PendingEvent(window, PendingEventKind.Ime, Ime: new ImeInput(ImeInputKind.SetMarkedText, text, range)));
            // The marked text moves the caret; tell the input method where once GPUI has applied it.
            _imeRectanglePending = serial == _textInputCommits;
        }
        else
        {
            _composing = false;
            _imePreeditRange = null;
            _pending.Enqueue(new PendingEvent(window, PendingEventKind.Ime, Ime: new ImeInput(ImeInputKind.DeleteText)));
        }
    }

    private bool _imeRectanglePending;

    /// <summary>What we last sent with set_surrounding_text: the text, where it starts in the document (UTF-16) and the cursor (UTF-8 bytes).</summary>
    private (string Text, int Base, int CursorBytes)? _lastSurrounding;
    private (uint Before, uint After)? _pendingDelete;
    private readonly List<PendingEvent> _heldCommits = [];
    private bool _imeChangedText;

    private void FlushHeldCommits()
    {
        foreach (PendingEvent commit in _heldCommits)
        {
            _pending.Enqueue(commit);
        }
        _heldCommits.Clear();
    }

    /// <summary>The surrounding text last sent to the input method (tests).</summary>
    internal (string Text, int Cursor, int Anchor)? LastSurroundingText { get; private set; }

    internal void OnTextInputDeleteSurrounding(uint before, uint after) => _pendingDelete = (before, after);

    /// <summary>
    /// delete_surrounding_text, in bytes around the cursor of the surrounding text we sent; applied before
    /// the batch's commit. The part after the cursor goes first so the part before keeps its offsets.
    /// </summary>
    private void ApplyDeleteSurrounding(WaylandWindow window)
    {
        (uint Before, uint After)? pending = _pendingDelete;
        _pendingDelete = null;
        if (pending is not { } delete || _lastSurrounding is not { } snapshot)
        {
            return;
        }
        int cursorBytes = snapshot.CursorBytes;
        if (Utf8ByteRangeToUtf16(snapshot.Text, Math.Max(0, cursorBytes - (int)delete.Before), cursorBytes) is { } before
            && Utf8ByteRangeToUtf16(snapshot.Text, cursorBytes, cursorBytes + (int)delete.After) is { } after)
        {
            _imeChangedText = true;
            if (after.End.Value > after.Start.Value)
            {
                var range = new Range(snapshot.Base + after.Start.Value, snapshot.Base + after.End.Value);
                _pending.Enqueue(new PendingEvent(window, PendingEventKind.Ime, Ime: new ImeInput(ImeInputKind.DeleteSurrounding, "", range)));
            }
            if (before.End.Value > before.Start.Value)
            {
                var range = new Range(snapshot.Base + before.Start.Value, snapshot.Base + before.End.Value);
                _pending.Enqueue(new PendingEvent(window, PendingEventKind.Ime, Ime: new ImeInput(ImeInputKind.DeleteSurrounding, "", range)));
            }
        }
    }

    /// <summary>How much text around the selection set_surrounding_text carries (the protocol caps it at 4000 bytes).</summary>
    private const int SurroundingContext = 500;

    /// <summary>
    /// The text around the caret for set_surrounding_text: up to <see cref="SurroundingContext"/> UTF-16 units each
    /// side of the selection, with the cursor and anchor as UTF-8 byte offsets. Null without a selection.
    /// </summary>
    internal static (string Text, int Base, int Cursor, int Anchor)? SurroundingText(IPlatformInputHandler handler)
    {
        if (handler.SelectedTextRange() is not { } selection)
        {
            return null;
        }
        int start = selection.Range.Start.Value, end = selection.Range.End.Value;
        string? text = handler.TextForRange(new Range(Math.Max(0, start - SurroundingContext), end + SurroundingContext), out Range adjusted);
        if (text is null)
        {
            return null;
        }
        int origin = adjusted.Start.Value;
        int cursor = Math.Clamp((selection.Reversed ? start : end) - origin, 0, text.Length);
        int anchor = Math.Clamp((selection.Reversed ? end : start) - origin, 0, text.Length);
        if (Encoding.UTF8.GetByteCount(text) >= 4000)
        {
            return null;
        }
        return (text, origin, Encoding.UTF8.GetByteCount(text.AsSpan(0, cursor)), Encoding.UTF8.GetByteCount(text.AsSpan(0, anchor)));
    }

    /// <summary>Sends set_surrounding_text (and the cause of the change) when it differs from the last; true if sent.</summary>
    private bool SendSurroundingText(WaylandWindow window)
    {
        if (window.InputHandler is not { } handler || SurroundingText(handler) is not { } surrounding)
        {
            return false;
        }
        var value = (surrounding.Text, surrounding.Cursor, surrounding.Anchor);
        if (LastSurroundingText == value && _lastSurrounding?.Base == surrounding.Base)
        {
            return false;
        }
        LastSurroundingText = value;
        _lastSurrounding = (surrounding.Text, surrounding.Base, surrounding.Cursor);
        Proxy.SendString(_textInput, Op.TextInputSetSurroundingText, surrounding.Text, WlArgument.Int(surrounding.Cursor), WlArgument.Int(surrounding.Anchor));
        // 0: the input method changed it; 1: something else did.
        Proxy.Send(_textInput, Op.TextInputSetTextChangeCause, WlArgument.UInt(_imeChangedText ? 0u : 1u));
        _imeChangedText = false;
        return true;
    }

    /// <summary>UTF-8 byte offsets (text-input-v3) → a UTF-16 range (GPUI); null when they don't fall on characters.</summary>
    internal static Range? Utf8ByteRangeToUtf16(string text, int begin, int end)
    {
        if (begin < 0 || end < begin)
        {
            return null;
        }
        int? start = null, finish = null;
        int bytes = 0, utf16 = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (bytes == begin)
            {
                start ??= utf16;
            }
            if (bytes == end)
            {
                finish ??= utf16;
            }
            bytes += rune.Utf8SequenceLength;
            utf16 += rune.Utf16SequenceLength;
        }
        if (bytes == begin)
        {
            start ??= utf16;
        }
        if (bytes == end)
        {
            finish ??= utf16;
        }
        return start is { } s && finish is { } f ? new Range(s, f) : null;
    }

    /// <summary>
    /// Enables the text input while one of our windows has both keyboard and text-input focus and an
    /// input handler (Rust's update_ime_enabled; GPUI has no query_accepts_text_input here, so a
    /// handler means it accepts text).
    /// </summary>
    internal void UpdateIme()
    {
        bool wanted = _textInput != 0 && _textInputSurface != 0 && _keyboardWindow is { HasInputHandler: true } window
            && window.Surface == _textInputSurface;
        if (wanted != _imeEnabled)
        {
            SetImeEnabled(wanted);
        }
    }

    /// <summary>Rust's enable_ime / disable_ime.</summary>
    private void SetImeEnabled(bool enabled)
    {
        if (_textInput == 0)
        {
            return;
        }
        _imeEnabled = enabled;
        if (enabled)
        {
            const uint contentHintNone = 0, contentPurposeNormal = 0;
            _lastImeRectangle = null;
            Proxy.Send(_textInput, Op.TextInputEnable);
            Proxy.Send(_textInput, Op.TextInputSetContentType, WlArgument.UInt(contentHintNone), WlArgument.UInt(contentPurposeNormal));
            if (_keyboardWindow?.ImeCandidateBounds() is { } area)
            {
                SendCursorRectangle(area);
            }
            LastSurroundingText = null;
            _lastSurrounding = null;
            if (_keyboardWindow is { } focused)
            {
                SendSurroundingText(focused);
            }
        }
        else
        {
            _composing = false;
            Proxy.Send(_textInput, Op.TextInputDisable);
        }
        CommitTextInput();
    }

    private void CommitTextInput()
    {
        Proxy.Send(_textInput, Op.TextInputCommit);
        _textInputCommits++;
    }

    private void SendCursorRectangle(Bounds<Pixels> area)
    {
        _lastImeRectangle = area;
        Proxy.Send(_textInput, Op.TextInputSetCursorRectangle, WlArgument.Int((int)area.Origin.X.Value), WlArgument.Int((int)area.Origin.Y.Value),
            WlArgument.Int((int)area.Size.Width.Value), WlArgument.Int((int)area.Size.Height.Value));
    }

    /// <summary>
    /// After a frame of the focused window: moves the input method's candidate window to the caret when
    /// it changed (Rust's update_ime_position), and re-checks whether text input is wanted.
    /// </summary>
    internal void AfterFrame(WaylandWindow window)
    {
        if (window != _keyboardWindow)
        {
            return;
        }
        UpdateIme();
        if (!_imeEnabled || _composePreedit is not null)
        {
            return;
        }
        // The surrounding text doesn't change while composing (marked text isn't part of it).
        bool changed = !_composing && SendSurroundingText(window);
        if (window.ImeCandidateBounds() is { } area && (_imeRectanglePending || _lastImeRectangle != area))
        {
            _imeRectanglePending = false;
            SendCursorRectangle(area);
            changed = true;
        }
        if (changed)
        {
            CommitTextInput();
        }
    }

    internal void OnRepeatInfo(int rate, int delay)
    {
        _repeatRate = Math.Max(0, rate);
        _repeatDelay = TimeSpan.FromMilliseconds(Math.Max(0, delay));
        if (_repeatRate == 0)
        {
            StopKeyRepeat();
        }
    }

    private void StopKeyRepeat()
    {
        _repeatKey = null;
        _repeatKeystroke = null;
    }

    /// <summary>Emits held key repeats that are due, at the compositor's rate after its delay.</summary>
    internal void FireKeyRepeat()
    {
        if (_repeatKey is null || _repeatKeystroke is not { } keystroke || _keyboardWindow is not { } window || _repeatRate <= 0)
        {
            return;
        }
        TimeSpan now = _dispatcher.Now;
        var interval = TimeSpan.FromSeconds(1.0 / _repeatRate);
        int fired = 0;
        while (_repeatNext <= now && fired < 8)
        {
            EnqueueInput(window, new KeyDownEvent(keystroke, IsHeld: true));
            _repeatNext += interval;
            fired++;
        }
        if (_repeatNext <= now)
        {
            // Too far behind (the loop was busy): don't flood, resume from now.
            _repeatNext = now + interval;
        }
        ProcessPendingEvents();
    }

    // ---- clipboard, misc -----------------------------------------------------------------------


    // ---- App services shared with the other Linux connections (Rust's LinuxPlatform) ----------

    public void Restart(string? binaryPath, IReadOnlyList<string> arguments) => LinuxAppServices.Restart(binaryPath, arguments, Quit);

    public string AppPath() => LinuxAppServices.AppPath();

    public Task WriteCredentials(string key, string username, byte[] password) => LinuxAppServices.Keyring.WriteAsync(key, username, password);

    public Task<Credentials?> ReadCredentials(string key) => LinuxAppServices.Keyring.ReadAsync(key);

    public Task DeleteCredentials(string key) => LinuxAppServices.Keyring.DeleteAsync(key);

    public Task RegisterUrlScheme(string scheme) => LinuxAppServices.RegisterUrlScheme(scheme);

    /// <summary>Kept like Rust's <c>open_urls</c> callback, which nothing on Linux invokes.</summary>
    public void OnOpenUrls(Action<IReadOnlyList<string>> callback) => _openUrls = callback;

    private Action<IReadOnlyList<string>>? _openUrls;

    /// <summary>
    /// Sets CLIPBOARD (<see cref="ClipboardKind.Standard"/>) or PRIMARY (<see cref="ClipboardKind.Primary"/>, middle-click
    /// paste). Wayland has no find pasteboard.
    /// </summary>
    public void WriteClipboard(ClipboardKind kind, ClipboardItem item)
    {
        if (Selection(kind) is { } selection)
        {
            Clipboard.Write(selection, item);
        }
    }

    public ClipboardItem? ReadClipboard(ClipboardKind kind) => Selection(kind) is { } selection ? Clipboard.Read(selection) : null;

    private static WaylandSelection? Selection(ClipboardKind kind) => kind switch
    {
        ClipboardKind.Standard => WaylandSelection.Clipboard,
        ClipboardKind.Primary => WaylandSelection.Primary,
        ClipboardKind.Find => null,
    };

    public void SetClipboardImagePreferences(ClipboardImagePreferences preferences) => Clipboard.ImagePreferences = preferences;

    /// <summary>Opens <paramref name="url"/> with xdg-open, else the portal's OpenURI (as Rust does); never blocks.</summary>
    /// <summary>
    /// The graphical session programs this platform launches run in (Rust's connection <c>graphical_environment</c>):
    /// <see cref="LinuxPlatform"/> sets the one it connected with. Null leaves their environment as this process's.
    /// </summary>
    public GraphicalEnvironment? LaunchEnvironment { get; set; }

    /// <summary>
    /// Opens <paramref name="url"/> (Rust's <c>open_uri</c>): with xdg-activation and a recent press, an activation token
    /// for that press is asked for first and handed to xdg-open (<c>XDG_ACTIVATION_TOKEN</c>) or the portal, so the
    /// browser can take focus; otherwise it opens at once without one.
    /// </summary>
    public void OpenUrl(string url) =>
        WithLaunchToken(token => LinuxFileDialogs.OpenUri(url, PortalParentWindow, Portal, OpenCommands, token, LaunchEnvironment));

    /// <summary>Shows <paramref name="path"/> in the file manager, with an activation token as <see cref="OpenUrl"/> (Rust's <c>reveal_path</c>).</summary>
    public void RevealPath(string path) =>
        WithLaunchToken(token => LinuxFileDialogs.RevealPath(path, PortalParentWindow, Portal, OpenCommands, token, LaunchEnvironment));

    public void OpenWithSystem(string path) =>
        _ = LinuxFileDialogs.OpenWithSystem(path, PortalParentWindow, Portal, environment: LaunchEnvironment).ContinueWith(static t => _ = t.Exception, TaskScheduler.Default);

    /// <summary>The programs that open URLs and folders (tests replace xdg-open); null is xdg-open.</summary>
    internal IReadOnlyList<string>? OpenCommands { get; set; }

    /// <summary>Launches handed out (tests): how many asked for a token, and the tokens they got.</summary>
    internal List<string?> LaunchTokens { get; } = [];

    private void WithLaunchToken(Func<string?, Task<bool>> launch)
    {
        void Run(string? token)
        {
            LaunchTokens.Add(token);
            _ = launch(token).ContinueWith(static t => _ = t.Exception, TaskScheduler.Default);
        }
        if (Activation == 0 || ActivationContext is not { } press || Seat == 0)
        {
            Run(null);
            return;
        }
        var pending = new PendingLaunch(Run);
        nint token = Proxy.Create(Activation, Op.ActivationGetActivationToken, Protocol.ActivationToken, WlArgument.NewId);
        Proxy.AddListener(token, Listeners.ActivationToken, pending.Handle);
        Proxy.Send(token, Op.ActivationTokenSetSerial, WlArgument.UInt(press.Serial), WlArgument.Ptr(Seat));
        Proxy.Send(token, Op.ActivationTokenSetSurface, WlArgument.Ptr(press.Surface));
        Proxy.Send(token, Op.ActivationTokenCommit);
        Flush();
    }

    /// <summary>A launch waiting for its activation token (Rust's <c>PendingActivation::Uri</c>/<c>Path</c>).</summary>
    private sealed class PendingLaunch : IActivationTokenTarget
    {
        private readonly Action<string?> _run;

        public PendingLaunch(Action<string?> run)
        {
            _run = run;
            Handle = GCHandle.Alloc(this);
        }

        public GCHandle Handle { get; }

        public void OnActivationTokenDone(nint token, string value)
        {
            Proxy.Destroy(token, Op.ActivationTokenDestroy);
            Handle.Free();
            _run(value);
        }
    }

    /// <summary>The portal's identifier for the focused window (its xdg-foreign handle), or "" (Rust passes none on Wayland).</summary>
    internal string PortalParentWindow => (_keyboardWindow ?? _windows.Values.FirstOrDefault())?.PortalParentWindow ?? "";

    public Task<IReadOnlyList<string>?> PromptForPaths(PathPromptOptions options) =>
        LinuxFileDialogs.PromptForPaths(options, PortalParentWindow, LinuxFileDialogs.UsePortal ? Portal : null, LinuxFileDialogs.FindTool());

    public Task<string?> PromptForNewPath(string directory, string? suggestedName) =>
        LinuxFileDialogs.PromptForNewPath(directory, suggestedName, PortalParentWindow, LinuxFileDialogs.UsePortal ? Portal : null, LinuxFileDialogs.FindTool());

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _dispatcher.Wake -= WakeLoop;
        foreach (WaylandWindow window in _windows.Values.ToArray())
        {
            window.Dispose();
        }
        Clipboard.Dispose();
        _appearanceWatch?.Dispose();
        Portal.Dispose();
        Accessibility.Dispose();
        Notifications.Dispose();
        if (_cursorSurface != 0)
        {
            Proxy.Destroy(_cursorSurface, Op.SurfaceDestroy);
        }
        if (_cursorTheme != 0)
        {
            WlCursorLib.wl_cursor_theme_destroy(_cursorTheme);
        }
        if (Seat != 0)
        {
            ReleaseSeat();
        }
        DestroyTextInput();
        foreach (WaylandOutput output in _outputs)
        {
            output.Dispose();
        }
        _outputs.Clear();
        if (WmBase != 0)
        {
            Proxy.Destroy(WmBase, Op.XdgWmBaseDestroy);
        }
        // These globals have a destroy request (opcode 0); the others are only freed client-side.
        Proxy.Destroy(Viewporter, 0);
        Proxy.Destroy(DecorationManager, 0);
        Proxy.Destroy(FractionalScaleManager, 0);
        Proxy.Destroy(Activation, Op.ActivationDestroy);
        Proxy.Destroy(TextInputManager, Op.TextInputManagerDestroy);
        Proxy.Destroy(CursorShapeManager, Op.CursorShapeManagerDestroy);
        Proxy.Destroy(PrimarySelectionDeviceManager, Op.PrimarySelectionDeviceManagerDestroy);
        Proxy.Destroy(BackgroundEffectManager, Op.BackgroundEffectManagerDestroy);
        Proxy.Destroy(SystemBell, Op.SystemBellDestroy);
        Proxy.Destroy(XdgExporter, Op.XdgExporterDestroy);
        Proxy.Destroy(WmDialog, Op.WmDialogDestroy);
        if (PointerGestures != 0)
        {
            Wl.wl_proxy_destroy(PointerGestures);
        }
        foreach (nint global in new[] { Compositor, Shm, DataDeviceManager, KdeBlurManager, _registry })
        {
            if (global != 0)
            {
                Wl.wl_proxy_destroy(global);
            }
        }
        _registry = 0;
        if (_display != 0)
        {
            Wl.wl_display_flush(_display);
            Wl.wl_display_disconnect(_display);
        }
        if (_wakeFd > 0)
        {
            Posix.close(_wakeFd);
        }
        _keyboard.Dispose();
        if (SelfHandle.IsAllocated)
        {
            SelfHandle.Free();
        }
    }
}
