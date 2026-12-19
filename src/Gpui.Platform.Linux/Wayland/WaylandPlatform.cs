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
}

/// <summary>Work recorded by a protocol listener, delivered to GPUI once dispatch has returned.</summary>
internal readonly record struct PendingEvent(WaylandWindow Window, PendingEventKind Kind, PlatformInput? Input = null, bool Flag = false);

/// <summary>
/// The Wayland platform: one wl_display connection serviced by an event loop on the main thread
/// that also drains GPUI's main-thread queue. Other threads wake the loop through an eventfd.
/// Port of <c>gpui_platform_linux/src/linux/wayland/client.rs</c>.
/// </summary>
/// <remarks>
/// Listeners run inside <c>wl_display_dispatch_pending</c>. They update protocol state and queue
/// <see cref="PendingEvent"/>s; GPUI's window callbacks run from <see cref="ProcessPendingEvents"/>
/// after dispatch returns, never from inside a listener.
/// TODO(port): primary selection, drag and drop, xdg-activation, text-input-v3, pointer gestures,
/// relative pointer/constraints, touch, xdg-desktop-portal (appearance, file dialogs), cursor animation.
/// </remarks>
[SupportedOSPlatform("linux")]
public sealed unsafe class WaylandPlatform : IPlatform, IDisposable
{
    /// <summary>Lines per wheel detent, like Rust's <c>SCROLL_LINES</c>.</summary>
    private const float ScrollLines = 3f;
    private static readonly TimeSpan DoubleClickInterval = TimeSpan.FromMilliseconds(400);
    private const float DoubleClickDistance = 5f;

    private readonly MainThreadDispatcher _dispatcher = new();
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

    // Keyboard state.
    private nint _keyboardProxy;
    private WaylandWindow? _keyboardWindow;
    private Modifiers _modifiers;
    private int _repeatRate = 25;
    private TimeSpan _repeatDelay = TimeSpan.FromMilliseconds(600);
    private uint? _repeatKey;
    private Keystroke? _repeatKeystroke;
    private TimeSpan _repeatNext;

    /// <summary>Connects to <paramref name="displayName"/>, or to <c>$WAYLAND_DISPLAY</c> when null.</summary>
    public WaylandPlatform(IPlatformTextSystem textSystem, string? displayName = null)
    {
        TextSystem = textSystem;
        SelfHandle = GCHandle.Alloc(this);
        Clipboard = new WaylandClipboard(this);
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

    internal bool HasPointer => _pointer != 0;
    internal bool HasKeyboard => _keyboardProxy != 0;

    /// <summary>The newest serial from a key press, button press or focus enter, for set_selection.</summary>
    internal uint LastInputSerial { get; private set; }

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

    private WindowAppearance _appearance = WindowAppearance.Light;
    private IDisposable? _appearanceWatch;

    /// <summary>The portal's <c>color-scheme</c> (light until it answers, or without a portal).</summary>
    public WindowAppearance WindowAppearance => _appearance;

    private async Task WatchAppearanceAsync()
    {
        IDisposable? watch = await Portal.FollowAppearanceAsync(_dispatcher, SetAppearance).ConfigureAwait(false);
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
                ThrowProtocolError();
            }
        }
        else
        {
            _flushBlocked = false;
        }
    }

    private void ThrowProtocolError()
    {
        int error = Wl.wl_display_get_error(_display);
        throw new InvalidOperationException($"The Wayland connection failed (error {error}). A protocol error is logged with WAYLAND_DEBUG=1.");
    }

    private void WakeLoop()
    {
        ulong one = 1;
        // SAFETY: writes 8 bytes from a stack value to our eventfd.
        Posix.write(_wakeFd, &one, sizeof(ulong));
    }

    // ---- event loop --------------------------------------------------------------------------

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
                    window.Callbacks.Input?.Invoke(pending.Input!);
                    break;
                case PendingEventKind.Resize:
                    window.Callbacks.Resize?.Invoke(window.ContentSize, window.ScaleFactor);
                    break;
                case PendingEventKind.ActiveChanged:
                    window.IsActive = pending.Flag;
                    window.Callbacks.ActiveStatusChange?.Invoke(pending.Flag);
                    break;
                case PendingEventKind.HoverChanged:
                    window.IsHovered = pending.Flag;
                    window.Callbacks.HoverStatusChange?.Invoke(pending.Flag);
                    break;
                case PendingEventKind.CloseRequested:
                    if (window.Callbacks.ShouldClose?.Invoke() ?? true)
                    {
                        window.Callbacks.Close?.Invoke();
                    }
                    break;
            }
        }
    }

    public void Quit()
    {
        _quit = true;
        WakeLoop();
    }

    public void Activate(bool ignoringOtherApps)
    {
    }

    public IPlatformWindow OpenWindow(WindowId id, WindowParams options)
    {
        var window = new WaylandWindow(this, options);
        _windows.Add(window.Surface, window);
        return window;
    }

    internal void ForgetWindow(WaylandWindow window)
    {
        _windows.Remove(window.Surface);
        if (_pointerWindow == window)
        {
            _pointerWindow = null;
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
                _outputs.Add(new WaylandOutput(Bind(name, Protocol.Output, version, Protocol.OutputVersion), name));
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
    }

    private void ReleaseSeat()
    {
        OnSeatCapabilities(0);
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
        }
        else if (!hasPointer && _pointer != 0)
        {
            ReleaseInputProxy(_pointer, Op.PointerRelease);
            _pointer = 0;
            _pointerWindow = null;
        }
        if (hasKeyboard && _keyboardProxy == 0)
        {
            _keyboardProxy = Proxy.Create(Seat, Op.SeatGetKeyboard, Protocol.Keyboard, WlArgument.NewId);
            Proxy.AddListener(_keyboardProxy, Listeners.Keyboard, SelfHandle);
        }
        else if (!hasKeyboard && _keyboardProxy != 0)
        {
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
    }

    internal void OnPointerMotion(uint time, double x, double y)
    {
        _pointerPosition = new Point<Pixels>((float)x, (float)y);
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
        }
        if (mapped is not { } mouseButton || _pointerWindow is not { } window)
        {
            return;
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

    /// <summary>Shows <paramref name="window"/>'s cursor if the pointer is over it.</summary>
    internal void ApplyCursor(WaylandWindow window)
    {
        if (_pointer == 0 || _pointerWindow != window)
        {
            return;
        }
        CursorStyle style = window.CursorStyle;
        if (style == CursorStyle.None)
        {
            Proxy.Send(_pointer, Op.PointerSetCursor, WlArgument.UInt(_pointerEnterSerial), WlArgument.Ptr(0), WlArgument.Int(0), WlArgument.Int(0));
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
    }

    private WlCursorImage* LoadCursorImage(CursorStyle style, int scale)
    {
        if (_cursorTheme == 0 || _cursorThemeScale != scale)
        {
            if (_cursorTheme != 0)
            {
                WlCursorLib.wl_cursor_theme_destroy(_cursorTheme);
            }
            int size = int.TryParse(Environment.GetEnvironmentVariable("XCURSOR_SIZE"), out int s) && s > 0 ? s : 24;
            string? themeName = Environment.GetEnvironmentVariable("XCURSOR_THEME");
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
    }

    internal void OnKeyboardLeave(uint serial, nint surface)
    {
        StopKeyRepeat();
        if (_keyboardWindow is { } window)
        {
            _pending.Enqueue(new PendingEvent(window, PendingEventKind.ActiveChanged, Flag: false));
        }
        _keyboardWindow = null;
    }

    internal void OnKey(uint serial, uint time, uint key, uint state)
    {
        bool pressed = state == 1;
        if (pressed)
        {
            LastInputSerial = serial;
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

    internal void OnModifiers(uint serial, uint depressed, uint latched, uint locked, uint group)
    {
        Modifiers modifiers = _keyboard.UpdateMask(depressed, latched, locked, group);
        if (modifiers != _modifiers)
        {
            _modifiers = modifiers;
            if (_keyboardWindow is { } window)
            {
                window.Modifiers = modifiers;
                EnqueueInput(window, new ModifiersChangedEvent(modifiers));
            }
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

    public void WriteToClipboard(ClipboardItem item) => Clipboard.Write(item);

    public ClipboardItem? ReadFromClipboard() => Clipboard.Read();

    /// <summary>Opens <paramref name="url"/> with xdg-open, else the portal's OpenURI (as Rust does); never blocks.</summary>
    public void OpenUrl(string url) =>
        _ = LinuxFileDialogs.OpenUri(url, "", Portal).ContinueWith(static t => _ = t.Exception, TaskScheduler.Default);

    // TODO(port): pass an xdg-foreign handle ("wayland:<handle>") as the dialog's parent window.
    public Task<IReadOnlyList<string>?> PromptForPaths(PathPromptOptions options) =>
        LinuxFileDialogs.PromptForPaths(options, "", LinuxFileDialogs.UsePortal ? Portal : null, LinuxFileDialogs.FindTool());

    public Task<string?> PromptForNewPath(string directory, string? suggestedName) =>
        LinuxFileDialogs.PromptForNewPath(directory, suggestedName, "", LinuxFileDialogs.UsePortal ? Portal : null, LinuxFileDialogs.FindTool());

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        foreach (WaylandWindow window in _windows.Values.ToArray())
        {
            window.Dispose();
        }
        Clipboard.Dispose();
        _appearanceWatch?.Dispose();
        Portal.Dispose();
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
        foreach (nint global in new[] { Compositor, Shm, DataDeviceManager, _registry })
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
