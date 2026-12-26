using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Gpui.Platform.Linux.DBus;
using Gpui.Scheduler;

namespace Gpui.Platform.Linux.X11;

/// <summary>Options for <see cref="X11Platform"/>. Everything defaults to the environment.</summary>
public sealed record X11PlatformOptions
{
    /// <summary>The X display to connect to, e.g. <c>":1"</c>. Defaults to <c>$DISPLAY</c>.</summary>
    public string? DisplayName { get; init; }

    /// <summary>Forces a scale factor, overriding <c>GPUI_X11_SCALE_FACTOR</c>, <c>Xft.dpi</c> and RandR.</summary>
    public float? ScaleFactor { get; init; }

    /// <summary>Present with plain XPutImage even when MIT-SHM is available.</summary>
    public bool DisableShm { get; init; }

    /// <summary>Don't use XInput 2 for pointer events; use core events instead.</summary>
    public bool DisableXInput2 { get; init; }

    /// <summary>
    /// The D-Bus bus for XDG desktop portals (file dialogs, open URI, color scheme), e.g.
    /// <c>unix:path=/run/user/1000/bus</c>. Defaults to the session bus.
    /// </summary>
    public string? SessionBusAddress { get; init; }

    /// <summary>
    /// When to expose windows to assistive technology over AT-SPI (on <see cref="SessionBusAddress"/>'s
    /// accessibility bus). Defaults to <c>GPUI_A11Y</c>, else only when the session says it's enabled.
    /// </summary>
    public Gpui.Platform.Linux.Accessibility.AccessibilityMode? Accessibility { get; init; }

    /// <summary>Tests: keep the server's release/press auto-repeat pairs to exercise their detection.</summary>
    internal bool DisableDetectableAutoRepeat { get; init; }

    /// <summary>Tests: the XIM locale modifiers (e.g. <c>@im=uim</c>) instead of <c>$XMODIFIERS</c>.</summary>
    internal string? InputMethodModifiers { get; init; }

    /// <summary>
    /// The main-thread queue to service instead of a new one, so a platform that switches display servers keeps one
    /// dispatcher (and the app its executors) across connections. Must belong to the thread that runs the platform.
    /// </summary>
    public MainThreadDispatcher? Dispatcher { get; init; }
}

/// <summary>How a window's frames reach the X server.</summary>
public enum X11PresentMode : byte
{
    /// <summary>XPutImage: the frame is copied through the X connection.</summary>
    PutImage,
    /// <summary>XShmPutImage: the server reads the frame from a shared-memory segment.</summary>
    SharedMemory,
    /// <summary>A Vulkan swapchain (<c>GPUI_RENDERER=vulkan</c>).</summary>
    Vulkan,
}

/// <summary>A predicate over X events, for <see cref="X11Platform.WaitForEvent"/>.</summary>
internal delegate bool XEventPredicate(in XEvent evt);

/// <summary>
/// The X11 platform: one Xlib connection serviced by an event loop on the main thread that also
/// drains GPUI's main-thread queue. Other threads wake the loop through an eventfd.
/// </summary>
/// <remarks>
/// Create it on the thread that will call <see cref="Run"/>: that thread becomes GPUI's main thread.
/// Several platforms (on different displays and threads) can coexist in one process.
/// </remarks>
[SupportedOSPlatform("linux")]
public sealed unsafe class X11Platform : IPlatform, IDisposable
{
    private static readonly object InitLock = new();
    private static bool s_initialized;
    [ThreadStatic] private static int t_errorCount;
    [ThreadStatic] private static byte t_lastErrorCode;

    private readonly MainThreadDispatcher _dispatcher;

    /// <summary>Runs the software renderer's bands in parallel.</summary>
    internal Gpui.Scheduler.BackgroundExecutor RenderExecutor => _renderExecutor ??= new Gpui.Scheduler.BackgroundExecutor(_dispatcher);

    private Gpui.Scheduler.BackgroundExecutor? _renderExecutor;
    private readonly Dictionary<nuint, X11Window> _windows = [];
    private readonly List<X11Window> _windowSnapshot = [];
    private readonly List<XEvent> _deferred = [];
    private readonly List<X11Window> _pendingImeWindows = [];
    private XEvent _pendingRelease;
    private bool _hasPendingRelease;
    private long _pendingReleaseDeadline;
    private readonly int _wakeFd;
    private readonly Dictionary<CursorStyle, nuint> _cursors = [];
    private readonly X11Options _options;
    private nuint _invisibleCursor;
    private nuint _cursorHiddenWindow;
    private bool _quit;
    private bool _disposed;
    private WindowAppearance _appearance = WindowAppearance.Light;
    private IDisposable? _appearanceWatch;

    public X11Platform(IPlatformTextSystem textSystem)
        : this(textSystem, new X11PlatformOptions())
    {
    }

    public X11Platform(IPlatformTextSystem textSystem, X11PlatformOptions options)
    {
        EnsureXlibInitialized();
        _dispatcher = options.Dispatcher ?? new MainThreadDispatcher();
        TextSystem = textSystem;
        DisplayName = options.DisplayName ?? Environment.GetEnvironmentVariable("DISPLAY");
        _options = new X11Options(options.DisableShm || Environment.GetEnvironmentVariable("GPUI_X11_NO_SHM") is "1",
            options.DisableXInput2 || Environment.GetEnvironmentVariable("GPUI_X11_NO_XINPUT2") is "1");
        if (options.DisplayName is { } name)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(name + "\0");
            fixed (byte* p = bytes)
            {
                // SAFETY: p is a NUL-terminated buffer that lives for the call; the result is checked.
                Display = Xlib.XOpenDisplay(p);
            }
        }
        else
        {
            // SAFETY: a null name opens $DISPLAY; the result is checked before use.
            Display = Xlib.XOpenDisplay(null);
        }
        if (Display == 0)
        {
            throw new InvalidOperationException($"Could not open the X display '{options.DisplayName ?? Environment.GetEnvironmentVariable("DISPLAY")}'. Is DISPLAY set?");
        }
        Screen = Xlib.XDefaultScreen(Display);
        Root = Xlib.XRootWindow(Display, Screen);
        Atoms = new X11Atoms(Display);
        int supported;
        // SAFETY: supported is a stack int the call writes.
        DetectableAutoRepeat = !options.DisableDetectableAutoRepeat
            && Xlib.XkbSetDetectableAutoRepeat(Display, 1, &supported) != 0 && supported != 0;
        InitRandR();
        ScaleFactor = ReadScaleFactor(options.ScaleFactor);
        Shm = _options.DisableShm ? null : X11ShmSupport.TryCreate(Display);
        XInput2 = _options.DisableXInput2 ? null : X11XInput2.TryCreate(this);
        InputMethod = X11InputMethod.TryOpen(Display, options.InputMethodModifiers ?? "");
        HasSync = InitSync();
        InitXkbEvents();
        Clipboard = new X11Clipboard(this);
        Portal = new XdgDesktopPortal(options.SessionBusAddress);
        Accessibility = new Gpui.Platform.Linux.Accessibility.AtSpiBridge(options.SessionBusAddress, options.Accessibility);
        Notifications = new FreedesktopNotifications(_dispatcher, options.SessionBusAddress);
        _wakeFd = LibC.eventfd(0, LibC.EFD_NONBLOCK | LibC.EFD_CLOEXEC);
        _dispatcher.Wake += WakeLoop;
    }

    private readonly record struct X11Options(bool DisableShm, bool DisableXInput2);

    internal nint Display { get; }
    internal int Screen { get; }
    internal nuint Root { get; }
    internal X11Atoms Atoms { get; }
    internal float ScaleFactor { get; }
    internal bool DetectableAutoRepeat { get; }
    internal X11ShmSupport? Shm { get; }
    internal X11XInput2? XInput2 { get; }
    internal X11InputMethod? InputMethod { get; private set; }

    /// <summary>Whether the X Synchronization extension is available (for <c>_NET_WM_SYNC_REQUEST</c>).</summary>
    internal bool HasSync { get; }
    internal X11Clipboard Clipboard { get; }

    /// <summary>The XDG desktop portal (connected on first use).</summary>
    internal XdgDesktopPortal Portal { get; }

    /// <summary>System notifications over <c>org.freedesktop.Notifications</c>.</summary>
    internal FreedesktopNotifications Notifications { get; }

    /// <summary>The AT-SPI bridge (connects to the accessibility bus only once assistive technology is enabled).</summary>
    internal Gpui.Platform.Linux.Accessibility.AtSpiBridge Accessibility { get; }
    internal int RandREventBase { get; private set; } = -1;
    internal bool HasRandRMonitors { get; private set; }

    /// <summary>The window that has keyboard focus, if it's one of ours.</summary>
    internal X11Window? FocusedWindow { get; set; }

    /// <summary>The window under the pointer, if it's one of ours.</summary>
    internal X11Window? HoveredWindow { get; set; }

    public IDispatcher Dispatcher => _dispatcher;

    public IPlatformTextSystem TextSystem { get; }

    /// <summary>Whether the X server suppresses synthetic key releases during auto-repeat.</summary>
    public bool SupportsDetectableAutoRepeat => DetectableAutoRepeat;

    /// <summary>True when an input method (an IM server such as IBus, or Xlib's built-in compose) is open.</summary>
    public bool HasInputMethod => InputMethod is not null;

    /// <summary>Whether keys go through an input method server (not Xlib's local compose method).</summary>
    internal bool InputMethodIsServer => InputMethod is { IsServer: true };

    /// <summary>True when pointer events come from XInput 2.</summary>
    public bool UsesXInput2 => XInput2 is not null;

    /// <summary>
    /// The monitors, from RandR 1.5 when available and otherwise the whole X screen. Queried on
    /// each access, so it reflects monitor changes immediately.
    /// </summary>
    public IReadOnlyList<IPlatformDisplay> Displays => QueryDisplays();

    public IPlatformDisplay? PrimaryDisplay
    {
        get
        {
            IReadOnlyList<IPlatformDisplay> displays = QueryDisplays();
            foreach (IPlatformDisplay display in displays)
            {
                if (display is X11Display { IsPrimary: true })
                {
                    return display;
                }
            }
            return displays.Count > 0 ? displays[0] : null;
        }
    }

    /// <summary>The desktop's appearance from the portal's <c>color-scheme</c> (light until it answers, or without a portal).</summary>
    public WindowAppearance WindowAppearance => _appearance;

    private async Task WatchAppearanceAsync()
    {
        // Rust's X11 client follows the text rendering mode, appearance and button layout; X11 handles cursors and text scale itself (Xft.dpi).
        IDisposable? watch = await Portal.FollowSettingsAsync(_dispatcher, new DesktopSettingsHandlers(Appearance: SetAppearance, ButtonLayout: SetButtonLayout, TextRenderingMode: SetTextRenderingMode)).ConfigureAwait(false);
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
        foreach (X11Window window in _windows.Values.ToArray())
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
        foreach (X11Window window in _windows.Values.ToArray())
        {
            window.Callbacks.AppearanceChanged?.Invoke();
        }
    }

    /// <summary>The portal's identifier for the focused window (<c>x11:&lt;hex xid&gt;</c>), or "" for none.</summary>
    internal string PortalParentWindow => FocusedWindow is { } window ? "x11:" + window.XWindow.ToString("x", System.Globalization.CultureInfo.InvariantCulture) : "";

    internal static void EnsureXlibInitialized()
    {
        lock (InitLock)
        {
            if (s_initialized)
            {
                return;
            }
            // Several platforms may live on different threads, and Xlib's IM and error state is
            // process-global, so Xlib must be thread-safe before the first connection opens.
            Xlib.XInitThreads();
            // SAFETY: OnXError is an unmanaged-callable static method that lives for the process.
            Xlib.XSetErrorHandler(&OnXError);
            s_initialized = true;
        }
    }

    /// <summary>
    /// Records X errors instead of exiting the process (Xlib's default). Errors are expected for
    /// requests that race with other clients, such as writing a selection to a window that was just
    /// destroyed. Xlib calls this on the thread that made the failing request.
    /// </summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnXError(nint display, XErrorEvent* error)
    {
        t_errorCount++;
        t_lastErrorCode = error->ErrorCode;
        return 0;
    }

    /// <summary>Runs <paramref name="request"/> and reports whether it caused an X error (synchronous: one round trip).</summary>
    internal bool CausesXError(Action request)
    {
        Xlib.XSync(Display, 0);
        int before = t_errorCount;
        request();
        Xlib.XSync(Display, 0);
        return t_errorCount != before;
    }

    internal static byte LastXErrorCode => t_lastErrorCode;

    internal nuint Atom(string name)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(name + "\0");
        fixed (byte* p = bytes)
        {
            // SAFETY: p is a NUL-terminated buffer that lives for the call.
            return Xlib.XInternAtom(Display, p, 0);
        }
    }

    internal string? AtomName(nuint atom)
    {
        if (atom == 0)
        {
            return null;
        }
        // SAFETY: Xlib returns a NUL-terminated string we own and free with XFree, or null.
        nint name = Xlib.XGetAtomName(Display, atom);
        if (name == 0)
        {
            return null;
        }
        string? result = Marshal.PtrToStringUTF8(name);
        Xlib.XFree(name);
        return result;
    }

    // ---- Window properties ---------------------------------------------------------------------

    /// <summary>Reads a whole window property. For format 32, items are C longs (8 bytes each on LP64).</summary>
    internal byte[]? GetProperty(nuint window, nuint property, nuint requestedType, bool delete, out nuint actualType, out int actualFormat)
    {
        nuint type;
        int format;
        nuint count;
        nuint after;
        byte* data;
        // SAFETY: out pointers are stack locals; data is freed with XFree below. A length of
        // 0x1FFFFFFF 32-bit units asks for the whole property in one reply.
        int status = Xlib.XGetWindowProperty(Display, window, property, 0, 0x1FFFFFFF, delete ? 1 : 0, requestedType,
            &type, &format, &count, &after, &data);
        actualType = type;
        actualFormat = format;
        if (status != 0 || type == 0)
        {
            if (data != null)
            {
                Xlib.XFree((nint)data);
            }
            return null;
        }
        int itemSize = format switch
        {
            8 => 1,
            16 => sizeof(short),
            32 => sizeof(nint),
            _ => 1,
        };
        byte[] result = new ReadOnlySpan<byte>(data, checked((int)count * itemSize)).ToArray();
        if (data != null)
        {
            Xlib.XFree((nint)data);
        }
        return result;
    }

    /// <summary>Reads a format-32 property as a list of values (atoms, windows, cardinals).</summary>
    internal nuint[] GetProperty32(nuint window, nuint property, nuint requestedType)
    {
        byte[]? bytes = GetProperty(window, property, requestedType, false, out _, out int format);
        if (bytes is null || format != 32)
        {
            return [];
        }
        return MemoryMarshal.Cast<byte, nuint>(bytes).ToArray();
    }

    internal void SetProperty32(nuint window, nuint property, nuint type, ReadOnlySpan<nuint> values)
    {
        fixed (nuint* p = values)
        {
            // SAFETY: format-32 data is an array of C longs (nuint on LP64), pinned for the call, which copies it.
            Xlib.XChangeProperty(Display, window, property, type, 32, Xlib.PropModeReplace, (byte*)p, values.Length);
        }
    }

    internal void SetProperty8(nuint window, nuint property, nuint type, ReadOnlySpan<byte> bytes)
    {
        fixed (byte* p = bytes)
        {
            // SAFETY: bytes are pinned for the call, which copies them.
            Xlib.XChangeProperty(Display, window, property, type, 8, Xlib.PropModeReplace, p, bytes.Length);
        }
    }

    internal void SendClientMessage(nuint destination, nuint window, nuint type, nint mask, nint d0, nint d1 = 0, nint d2 = 0, nint d3 = 0, nint d4 = 0)
    {
        XEvent evt = default;
        evt.Type = Xlib.ClientMessage;
        evt.Window = window;
        evt.MessageType = type;
        evt.Format = 32;
        evt.Data0 = d0;
        evt.Data1 = d1;
        evt.Data2 = d2;
        evt.Data3 = d3;
        evt.Data4 = d4;
        // SAFETY: evt is a fully initialized stack XEvent; XSendEvent copies it.
        Xlib.XSendEvent(Display, destination, 0, mask, &evt);
        Xlib.XFlush(Display);
    }

    /// <summary>True when an EWMH window manager is running (it sets _NET_SUPPORTING_WM_CHECK on the root).</summary>
    internal bool HasWindowManager()
    {
        nuint[] check = GetProperty32(Root, Atoms.NetSupportingWmCheck, Xlib.XA_WINDOW);
        return check.Length > 0 && check[0] != 0;
    }

    private bool InitSync()
    {
        try
        {
            int eventBase, errorBase, major = 3, minor = 1;
            // SAFETY: stack out-parameters.
            return XSync.XSyncQueryExtension(Display, &eventBase, &errorBase) != 0 && XSync.XSyncInitialize(Display, &major, &minor) != 0;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether windows can draw their own decorations, as in Rust: a compositing or EWMH window
    /// manager that supports <c>_GTK_FRAME_EXTENTS</c> (so the invisible resize border and
    /// shadow are outside the window's frame).
    /// </summary>
    internal bool SupportsClientDecorations()
    {
        bool compositor = Xlib.XGetSelectionOwner(Display, Atom("_NET_WM_CM_S" + Screen.ToString(System.Globalization.CultureInfo.InvariantCulture))) != 0
            || HasWindowManager();
        return compositor && GetProperty32(Root, Atoms.NetSupported, Xlib.XA_ATOM).Contains(Atoms.GtkFrameExtents);
    }

    /// <summary>Whether the window manager advertises <c>_NET_MOVERESIZE_WINDOW</c> in <c>_NET_SUPPORTED</c>.</summary>
    internal bool SupportsNetMoveResizeWindow() => GetProperty32(Root, Atoms.NetSupported, Xlib.XA_ATOM).Contains(Atoms.NetMoveResizeWindow);

    private bool? _hasShape;

    /// <summary>Whether the X server has the SHAPE extension (input regions).</summary>
    internal bool HasShape
    {
        get
        {
            if (_hasShape is null)
            {
                int eventBase, errorBase;
                try
                {
                    // SAFETY: stack out-parameters.
                    _hasShape = XShape.XShapeQueryExtension(Display, &eventBase, &errorBase) != 0;
                }
                catch (DllNotFoundException)
                {
                    _hasShape = false;
                }
            }
            return _hasShape.Value;
        }
    }

    // ---- Keyboard layout -----------------------------------------------------------------------

    private const uint XkbUseCoreKbd = 0x100;
    private const uint XkbGroupNamesMask = 1 << 12;

    /// <summary>
    /// The active XKB group's name (e.g. "English (US)"), what Rust reads from xkbcommon's
    /// <c>layout_get_name</c>; id and name are both the name, as in Rust. Queried on each access.
    /// </summary>
    public KeyboardLayout KeyboardLayout
    {
        get
        {
            XkbStateRec state;
            // SAFETY: state is a stack struct the call fills; Status 0 is Success.
            if (Xlib.XkbGetState(Display, XkbUseCoreKbd, &state) != 0)
            {
                return KeyboardLayout.Unknown;
            }
            nint xkb = Xlib.XkbAllocKeyboard();
            if (xkb == 0)
            {
                return KeyboardLayout.Unknown;
            }
            try
            {
                // SAFETY: xkb is an XkbDescRec we own; XkbGetNames fills its names, whose groups[4]
                // atoms follow keycodes, geometry, symbols, types, compat, vmods[16] and indicators[32].
                // XkbDescRec.names is at offset 48 on LP64.
                if (Xlib.XkbGetNames(Display, XkbGroupNamesMask, xkb) != 0)
                {
                    return KeyboardLayout.Unknown;
                }
                nint names = *(nint*)(xkb + 48);
                if (names == 0)
                {
                    return KeyboardLayout.Unknown;
                }
                nuint group = ((nuint*)(names + ((5 + 16 + 32) * sizeof(nuint))))[state.Group & 3];
                return AtomName(group) is { Length: > 0 } name ? new KeyboardLayout(name, name) : KeyboardLayout.Unknown;
            }
            finally
            {
                // SAFETY: frees the descriptor and everything XkbGetNames allocated in it.
                Xlib.XkbFreeKeyboard(xkb, 0, 1);
            }
        }
    }

    private const int XkbNewKeyboardNotify = 0, XkbMapNotify = 1, XkbStateNotify = 2;
    private const uint XkbGroupStateMasks = 0xF0; // XkbGroupState|GroupBase|GroupLatch|GroupLock
    private const uint XkbModifierStateMask = 0x1;

    /// <summary>The keyboard's Caps Lock state, from XKB state notifications.</summary>
    internal Capslock Capslock { get; private set; }

    /// <summary>The XKB event code, or -1 without XKB.</summary>
    internal int XkbEventBase { get; private set; } = -1;

    private KeyboardLayout? _lastKeyboardLayout;
    private Action? _keyboardLayoutChanged;

    /// <summary>Times the layout-change callback ran (tests).</summary>
    internal int KeyboardLayoutChanges { get; private set; }

    /// <summary>Selects XKB new-keyboard, map and state notifications, as Rust does, to follow layout switches.</summary>
    private void InitXkbEvents()
    {
        int opcode, eventBase, errorBase, major = 1, minor = 0;
        // SAFETY: stack ints the call writes; major/minor are in-out (the library's version).
        if (Xlib.XkbQueryExtension(Display, &opcode, &eventBase, &errorBase, &major, &minor) == 0)
        {
            return;
        }
        XkbEventBase = eventBase;
        const nuint mask = (1 << XkbNewKeyboardNotify) | (1 << XkbMapNotify) | (1 << XkbStateNotify);
        Xlib.XkbSelectEvents(Display, XkbUseCoreKbd, mask, mask);
        _lastKeyboardLayout = KeyboardLayout;
    }

    public void OnKeyboardLayoutChange(Action callback) => _keyboardLayoutChanged = callback;

    /// <summary>
    /// A new keymap, or a state change that touched the group: if the layout name changed, tell GPUI
    /// (Rust's <c>handle_keyboard_layout_change</c>).
    /// </summary>
    private void HandleXkbEvent(in XEvent evt)
    {
        if (evt.XkbType == XkbStateNotify && (evt.XkbChanged & XkbModifierStateMask) != 0)
        {
            // Caps Lock is the core Lock modifier, effective mods as Rust's `capslock_from_xkb`.
            var capslock = new Capslock((evt.XkbMods & Xlib.LockMask) != 0);
            if (capslock != Capslock)
            {
                Capslock = capslock;
                if (FocusedWindow is { } focused)
                {
                    focused.OnCapslockChanged(capslock);
                }
            }
        }
        if (evt.XkbType == XkbStateNotify && (evt.XkbChanged & XkbGroupStateMasks) == 0)
        {
            return;
        }
        if (evt.XkbType is not (XkbNewKeyboardNotify or XkbMapNotify or XkbStateNotify))
        {
            return;
        }
        if (evt.XkbType == XkbMapNotify)
        {
            XEvent copy = evt;
            // SAFETY: copy is a live XkbMapNotifyEvent; Xlib updates its keysym tables from it.
            Xlib.XkbRefreshKeyboardMapping(&copy);
        }
        KeyboardLayout layout = KeyboardLayout;
        if (layout != _lastKeyboardLayout)
        {
            _lastKeyboardLayout = layout;
            KeyboardLayoutChanges++;
            _keyboardLayoutChanged?.Invoke();
        }
    }

    // ---- Scale and displays --------------------------------------------------------------------

    private void InitRandR()
    {
        int eventBase, errorBase, major = 0, minor = 0;
        try
        {
            // SAFETY: stack out-parameters.
            if (XRandR.XRRQueryExtension(Display, &eventBase, &errorBase) != 0 && XRandR.XRRQueryVersion(Display, &major, &minor) != 0)
            {
                RandREventBase = eventBase;
                HasRandRMonitors = major > 1 || (major == 1 && minor >= 5);
                XRandR.XRRSelectInput(Display, Root, XRandR.RRScreenChangeNotifyMask | XRandR.RRCrtcChangeNotifyMask | XRandR.RROutputChangeNotifyMask);
            }
        }
        catch (DllNotFoundException)
        {
            // libXrandr isn't installed: the whole X screen is the only display.
        }
    }

    private float ReadScaleFactor(float? forced)
    {
        if (forced is > 0)
        {
            return forced.Value;
        }
        string? env = Environment.GetEnvironmentVariable("GPUI_X11_SCALE_FACTOR") ?? Environment.GetEnvironmentVariable("GPUI_SCALE_FACTOR");
        if (env is { Length: > 0 })
        {
            if (string.Equals(env, "randr", StringComparison.OrdinalIgnoreCase))
            {
                return RandRScaleFactor() ?? 1f;
            }
            if (float.TryParse(env, System.Globalization.CultureInfo.InvariantCulture, out float value) && value > 0 && float.IsNormal(value))
            {
                return value;
            }
        }
        if (XftDpi() is { } dpi)
        {
            return dpi / 96f;
        }
        return RandRScaleFactor() ?? 1f;
    }

    private float? XftDpi() =>
        XResource("Xft.dpi") is { } value && float.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out float dpi) && dpi > 0 ? dpi : null;

    /// <summary>
    /// Whether the panel is BGR for subpixel text: the <c>Xft.rgba</c> resource is <c>bgr</c> (Rust reads it once, when the
    /// client connects, and hands it to every window's renderer).
    /// </summary>
    internal bool SubpixelLayoutIsBgr => _subpixelLayoutIsBgr ??= XResource("Xft.rgba") == "bgr";

    private bool? _subpixelLayoutIsBgr;

    /// <summary>A value of the X resource database (<c>RESOURCE_MANAGER</c>), by its exact name; null when unset.</summary>
    internal string? XResource(string name)
    {
        // SAFETY: Xlib owns the returned string; it may be null when no resources are set.
        nint resources = Xlib.XResourceManagerString(Display);
        string? text = resources == 0 ? null : Marshal.PtrToStringUTF8(resources);
        if (text is null)
        {
            return null;
        }
        foreach (string line in text.Split('\n'))
        {
            if (line.Length > name.Length && line.StartsWith(name, StringComparison.Ordinal) && line[name.Length] == ':')
            {
                return line[(name.Length + 1)..].Trim();
            }
        }
        return null;
    }

    /// <summary>The primary monitor's DPI factor, quantized to twelfths like GTK and the Rust backend.</summary>
    private float? RandRScaleFactor()
    {
        float? fallback = null;
        foreach (MonitorInfo monitor in QueryMonitors())
        {
            if (monitor.WidthMM <= 0 || monitor.HeightMM <= 0)
            {
                continue;
            }
            float scale = DpiFactor(monitor.Width, monitor.Height, monitor.WidthMM, monitor.HeightMM);
            if (monitor.Primary)
            {
                return scale;
            }
            fallback ??= scale;
        }
        return fallback;
    }

    internal static float DpiFactor(int widthPx, int heightPx, int widthMm, int heightMm)
    {
        double ppmm = Math.Sqrt((double)widthPx * heightPx / ((double)widthMm * heightMm));
        const double MmPerInch = 25.4, BaseDpi = 96.0, Step = 12.0;
        double factor = Math.Max(Math.Round(ppmm * (Step * MmPerInch / BaseDpi)) / Step, 1.0);
        return factor <= 20.0 ? (float)factor : 1f;
    }

    private readonly record struct MonitorInfo(nuint Name, bool Primary, int X, int Y, int Width, int Height, int WidthMM, int HeightMM, TimeSpan RefreshInterval);

    /// <summary>A frame interval when RandR reports no usable mode (Rust uses 16 ms too).</summary>
    internal static readonly TimeSpan DefaultRefreshInterval = TimeSpan.FromMilliseconds(16);

    /// <summary>A mode's frame interval from its pixel clock (Hz) and total size, as Rust's <c>mode_refresh_rate</c>.</summary>
    internal static TimeSpan ModeRefreshInterval(ulong dotClock, uint hTotal, uint vTotal)
    {
        if (dotClock == 0 || hTotal == 0 || vTotal == 0)
        {
            return DefaultRefreshInterval;
        }
        ulong millihertz = dotClock * 1000 / ((ulong)hTotal * vTotal);
        return millihertz == 0 ? DefaultRefreshInterval : TimeSpan.FromMicroseconds((long)(1_000_000_000UL / millihertz));
    }

    /// <summary>The frame interval of the CRTC driving <paramref name="output"/> (or the first active CRTC for output 0).</summary>
    private TimeSpan RefreshInterval(XRRScreenResources* resources, nuint output)
    {
        if (resources == null)
        {
            return DefaultRefreshInterval;
        }
        var crtcs = new List<nuint>();
        if (output != 0)
        {
            // SAFETY: resources is live; the output info is freed below.
            XRROutputInfo* info = XRandR.XRRGetOutputInfo(Display, resources, output);
            if (info != null)
            {
                crtcs.Add(info->Crtc);
                XRandR.XRRFreeOutputInfo(info);
            }
        }
        else
        {
            for (int i = 0; i < resources->CrtcCount; i++)
            {
                crtcs.Add(resources->Crtcs[i]);
            }
        }
        foreach (nuint crtc in crtcs)
        {
            if (crtc == 0)
            {
                continue;
            }
            // SAFETY: as above; the CRTC info is freed before returning.
            XRRCrtcInfo* crtcInfo = XRandR.XRRGetCrtcInfo(Display, resources, crtc);
            if (crtcInfo == null)
            {
                continue;
            }
            nuint mode = crtcInfo->Mode;
            XRandR.XRRFreeCrtcInfo(crtcInfo);
            for (int m = 0; m < resources->ModeCount; m++)
            {
                if (resources->Modes[m].Id == mode && mode != 0)
                {
                    XRRModeInfo info = resources->Modes[m];
                    return ModeRefreshInterval(info.DotClock, info.HTotal, info.VTotal);
                }
            }
        }
        return DefaultRefreshInterval;
    }

    private List<MonitorInfo> QueryMonitors()
    {
        var monitors = new List<MonitorInfo>();
        XRRScreenResources* resources = null;
        try
        {
            if (RandREventBase >= 0)
            {
                // SAFETY: freed in the finally block.
                resources = XRandR.XRRGetScreenResourcesCurrent(Display, Root);
            }
            if (HasRandRMonitors)
            {
                int count;
                // SAFETY: XRRGetMonitors returns count entries (or null), freed with XRRFreeMonitors.
                XRRMonitorInfo* info = XRandR.XRRGetMonitors(Display, Root, 1, &count);
                if (info != null)
                {
                    for (int i = 0; i < count; i++)
                    {
                        XRRMonitorInfo m = info[i];
                        if (m.Width > 0 && m.Height > 0)
                        {
                            nuint output = m.OutputCount > 0 && m.Outputs != null ? m.Outputs[0] : 0;
                            monitors.Add(new MonitorInfo(m.Name, m.Primary != 0, m.X, m.Y, m.Width, m.Height, m.WidthMM, m.HeightMM,
                                RefreshInterval(resources, output)));
                        }
                    }
                    XRandR.XRRFreeMonitors(info);
                }
            }
            if (monitors.Count == 0)
            {
                monitors.Add(new MonitorInfo(0, true, 0, 0, Xlib.XDisplayWidth(Display, Screen), Xlib.XDisplayHeight(Display, Screen),
                    Xlib.XDisplayWidthMM(Display, Screen), Xlib.XDisplayHeightMM(Display, Screen), RefreshInterval(resources, 0)));
            }
        }
        finally
        {
            if (resources != null)
            {
                XRandR.XRRFreeScreenResources(resources);
            }
        }
        _monitorCache = monitors;
        return monitors;
    }

    private List<MonitorInfo>? _monitorCache;

    /// <summary>
    /// The frame interval of the monitor containing <paramref name="deviceBounds"/>' center (device
    /// pixels), from the monitor list cached until RandR reports a change.
    /// </summary>
    internal TimeSpan RefreshIntervalAt(int x, int y, int width, int height)
    {
        List<MonitorInfo> monitors = _monitorCache ?? QueryMonitors();
        int cx = x + (width / 2), cy = y + (height / 2);
        foreach (MonitorInfo m in monitors)
        {
            if (cx >= m.X && cy >= m.Y && cx < m.X + m.Width && cy < m.Y + m.Height)
            {
                return m.RefreshInterval;
            }
        }
        foreach (MonitorInfo m in monitors)
        {
            if (m.Primary)
            {
                return m.RefreshInterval;
            }
        }
        return monitors.Count > 0 ? monitors[0].RefreshInterval : DefaultRefreshInterval;
    }

    private List<IPlatformDisplay> QueryDisplays()
    {
        float s = ScaleFactor;
        var displays = new List<IPlatformDisplay>();
        foreach (MonitorInfo m in QueryMonitors())
        {
            var bounds = new Bounds<Pixels>(new Point<Pixels>(m.X / s, m.Y / s), new Size<Pixels>(m.Width / s, m.Height / s));
            // RandR monitor names are atoms, which are stable for the server's lifetime.
            displays.Add(new X11Display(new DisplayId((uint)m.Name), bounds, s, m.Primary, AtomName(m.Name), m.RefreshInterval));
        }
        return displays;
    }

    // ---- Event loop ----------------------------------------------------------------------------

    private void WakeLoop()
    {
        ulong one = 1;
        // SAFETY: writes 8 bytes from a stack value to our eventfd.
        LibC.write(_wakeFd, &one, sizeof(ulong));
    }

    /// <summary>The display this platform connected to.</summary>
    public string? DisplayName { get; }

    /// <summary>Whether the connection was closed (tests).</summary>
    internal bool IsDisposed => _disposed;

    public string CompositorName => "X11";

    public GraphicalEnvironment? GraphicalEnvironment => new() { X11Display = DisplayName };

    public void Run(Action onFinishLaunching)
    {
        // Run can follow a Quit (a platform that switches display servers stops this loop to switch, and resumes it
        // when the switch fails).
        _quit = false;
        _ = WatchAppearanceAsync();
        onFinishLaunching();
        var fds = stackalloc LibC.PollFd[2];
        fds[0] = new LibC.PollFd { Fd = Xlib.XConnectionNumber(Display), Events = LibC.POLLIN };
        fds[1] = new LibC.PollFd { Fd = _wakeFd, Events = LibC.POLLIN };
        while (!_quit)
        {
            PumpEvents();
            _dispatcher.DrainMainThreadQueue(TimeSpan.FromMilliseconds(10));
            if (_quit)
            {
                break;
            }
            PumpEvents();

            bool framePending = false;
            TimeSpan frameInterval = TimeSpan.MaxValue;
            _windowSnapshot.Clear();
            _windowSnapshot.AddRange(_windows.Values);
            foreach (X11Window window in _windowSnapshot)
            {
                if (window.PresentIfRequested())
                {
                    framePending = true;
                    // Pace at the fastest monitor a window with pending frames is on.
                    TimeSpan interval = window.RefreshInterval;
                    frameInterval = interval < frameInterval ? interval : frameInterval;
                }
            }
            Xlib.XFlush(Display);
            if (_quit)
            {
                break;
            }
            if (_deferred.Count > 0 || Xlib.XPending(Display) > 0 || _dispatcher.HasMainThreadWork)
            {
                continue;
            }
            // Frames are paced at the monitor's refresh rate; otherwise sleep until X or GPUI has work.
            fds[0].Revents = 0;
            fds[1].Revents = 0;
            int timeout = framePending ? Math.Max(1, (int)frameInterval.TotalMilliseconds) : -1;
            if (_hasPendingRelease)
            {
                int remaining = (int)Math.Max(0, _pendingReleaseDeadline - Environment.TickCount64);
                timeout = timeout < 0 ? remaining : Math.Min(timeout, remaining);
            }
            LibC.poll(fds, 2, timeout);
            if ((fds[1].Revents & LibC.POLLIN) != 0)
            {
                ulong value;
                LibC.read(_wakeFd, &value, sizeof(ulong));
            }
            if ((fds[0].Revents & LibC.POLLIN) == 0)
            {
                FlushPendingRelease(force: false);
            }
        }
    }

    /// <summary>Handles deferred events, then everything the X connection has queued.</summary>
    private void PumpEvents()
    {
        XEvent evt;
        while (_deferred.Count > 0 && !_quit)
        {
            evt = _deferred[0];
            _deferred.RemoveAt(0);
            RouteEvent(ref evt);
        }
        while (!_quit && Xlib.XPending(Display) > 0)
        {
            // SAFETY: evt is a 192-byte stack buffer matching XEvent.
            Xlib.XNextEvent(Display, &evt);
            if (evt.Type == Xlib.GenericEvent)
            {
                // Claim the cookie's data so it stays valid until ProcessEvent frees it.
                Xlib.XGetEventData(Display, &evt);
            }
            RouteEvent(ref evt);
        }
    }

    /// <summary>
    /// Without detectable auto-repeat the server reports a held key as release+press pairs with the
    /// same timestamp. Drop such releases so the press is seen as held. When a release is the last
    /// event read, its press may not have arrived yet: hold the release back briefly.
    /// </summary>
    private void RouteEvent(ref XEvent evt)
    {
        if (_hasPendingRelease)
        {
            _hasPendingRelease = false;
            if (evt.Type == Xlib.KeyPress && IsRepeatOf(_pendingRelease, evt))
            {
                ProcessEvent(ref evt);
                return;
            }
            XEvent release = _pendingRelease;
            ProcessEvent(ref release);
        }
        if (evt.Type == Xlib.KeyRelease && !DetectableAutoRepeat)
        {
            if (_deferred.Count == 0 && Xlib.XEventsQueued(Display, Xlib.QueuedAfterReading) == 0)
            {
                _pendingRelease = evt;
                _hasPendingRelease = true;
                _pendingReleaseDeadline = Environment.TickCount64 + AutoRepeatPairingMilliseconds;
                return;
            }
            if (IsAutoRepeatRelease(evt))
            {
                return;
            }
        }
        ProcessEvent(ref evt);
    }

    /// <summary>How long a key release waits for an auto-repeat press before it's delivered.</summary>
    private const int AutoRepeatPairingMilliseconds = 15;

    private static bool IsRepeatOf(in XEvent release, in XEvent press) =>
        press.Detail == release.Detail && press.Window == release.Window && press.Time - release.Time <= 20;

    private void FlushPendingRelease(bool force)
    {
        if (_hasPendingRelease && (force || Environment.TickCount64 >= _pendingReleaseDeadline))
        {
            _hasPendingRelease = false;
            XEvent release = _pendingRelease;
            ProcessEvent(ref release);
        }
    }

    private void ProcessEvent(ref XEvent evt)
    {
        try
        {
            fixed (XEvent* p = &evt)
            {
                // SAFETY: p points at a live XEvent. XFilterEvent hands events to the input method;
                // a filtered event must not be processed further.
                if (Xlib.XFilterEvent(p, 0) != 0)
                {
                    return;
                }
            }
            HandleEvent(ref evt);
        }
        finally
        {
            if (evt.Type == Xlib.GenericEvent && evt.CookieData != 0)
            {
                fixed (XEvent* p = &evt)
                {
                    // SAFETY: the cookie was claimed with XGetEventData when it was read.
                    Xlib.XFreeEventData(Display, p);
                }
                evt.CookieData = 0;
            }
        }
        if (InputMethod is { Destroyed: true })
        {
            ReplaceDestroyedInputMethod();
        }
        // Preedit callbacks only record what the input method did; apply it now, outside Xlib.
        while (_pendingImeWindows.Count > 0)
        {
            X11Window pending = _pendingImeWindows[^1];
            _pendingImeWindows.RemoveAt(_pendingImeWindows.Count - 1);
            pending.FlushPendingIme();
        }
    }

    /// <summary>
    /// The input method server went away (Rust drops its XIM client then and keeps handling keys): carry on with Xlib's
    /// local method, so lookups stay UTF-8 and Compose keeps working, and give every window a context from it.
    /// </summary>
    private void ReplaceDestroyedInputMethod()
    {
        X11InputMethod? destroyed = InputMethod;
        InputMethod = X11InputMethod.TryOpen(Display, "@im=none");
        foreach (X11Window window in _windows.Values.ToArray())
        {
            window.ReplaceInputContext(InputMethod);
        }
        destroyed?.Dispose();
    }

    /// <summary>Called from input-method callbacks: <paramref name="window"/> has preedit changes to apply.</summary>
    internal void QueueImeFlush(X11Window window)
    {
        if (!_pendingImeWindows.Contains(window))
        {
            _pendingImeWindows.Add(window);
        }
    }

    private void HandleEvent(ref XEvent evt)
    {
        if (Clipboard.HandleServiceEvent(evt))
        {
            return;
        }
        switch (evt.Type)
        {
            case Xlib.GenericEvent:
                if (XInput2 is { } xi && evt.CookieExtension == xi.Opcode && evt.CookieData != 0)
                {
                    xi.HandleEvent(evt.CookieEvType, evt.CookieData);
                }
                return;
            case Xlib.MappingNotify:
                fixed (XEvent* p = &evt)
                {
                    // SAFETY: p points at a live MappingNotify event.
                    Xlib.XRefreshKeyboardMapping(p);
                }
                return;
            default:
                break;
        }
        if (XkbEventBase >= 0 && evt.Type == XkbEventBase)
        {
            HandleXkbEvent(evt);
            return;
        }
        if (RandREventBase >= 0 && (evt.Type == RandREventBase + XRandR.RRScreenChangeNotify || evt.Type == RandREventBase + XRandR.RRNotify))
        {
            fixed (XEvent* p = &evt)
            {
                // SAFETY: p points at a live RandR event.
                XRandR.XRRUpdateConfiguration(p);
            }
            _monitorCache = null;
            foreach (X11Window each in _windows.Values)
            {
                each.InvalidateRefreshInterval();
            }
            return;
        }
        if (Shm is { } shm && evt.Type == shm.CompletionEventType)
        {
            if (_windows.TryGetValue(evt.Window, out X11Window? drawn))
            {
                drawn.OnShmCompletion();
            }
            return;
        }
        if (_windows.TryGetValue(evt.Window, out X11Window? window))
        {
            window.HandleEvent(ref evt);
        }
    }

    private bool IsAutoRepeatRelease(in XEvent release)
    {
        // SAFETY: peeking copies the next queued event into a stack buffer.
        if (Xlib.XEventsQueued(Display, Xlib.QueuedAfterReading) == 0)
        {
            return false;
        }
        XEvent next;
        Xlib.XPeekEvent(Display, &next);
        return next.Type == Xlib.KeyPress && IsRepeatOf(release, next);
    }

    /// <summary>
    /// Waits up to <paramref name="timeout"/> for an event matching <paramref name="match"/>, without
    /// dispatching anything to GPUI: other events are queued for the event loop, except selection
    /// requests, which are answered immediately so two clients waiting on each other can't deadlock.
    /// Safe to call while the app is updating (it never re-enters <see cref="App"/>).
    /// </summary>
    internal bool WaitForEvent(XEventPredicate match, TimeSpan timeout, out XEvent result)
    {
        for (int i = 0; i < _deferred.Count; i++)
        {
            if (match(_deferred[i]))
            {
                result = _deferred[i];
                _deferred.RemoveAt(i);
                return true;
            }
        }
        long deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        int fd = Xlib.XConnectionNumber(Display);
        XEvent evt;
        while (true)
        {
            Xlib.XFlush(Display);
            while (Xlib.XPending(Display) > 0)
            {
                // SAFETY: evt is a stack XEvent; generic cookies are claimed so their data
                // survives until the event loop processes (and frees) them.
                Xlib.XNextEvent(Display, &evt);
                if (evt.Type == Xlib.GenericEvent)
                {
                    Xlib.XGetEventData(Display, &evt);
                }
                if (match(evt))
                {
                    result = evt;
                    return true;
                }
                if (evt.Type is Xlib.SelectionRequest or Xlib.SelectionClear || (evt.Type == Xlib.PropertyNotify && !_windows.ContainsKey(evt.Window)))
                {
                    if (Clipboard.HandleServiceEvent(evt))
                    {
                        continue;
                    }
                }
                _deferred.Add(evt);
            }
            long remaining = deadline - Environment.TickCount64;
            if (remaining <= 0)
            {
                result = default;
                return false;
            }
            var pollFd = new LibC.PollFd { Fd = fd, Events = LibC.POLLIN };
            LibC.poll(&pollFd, 1, (int)Math.Min(remaining, int.MaxValue));
        }
    }

    /// <summary>Drops queued events matching <paramref name="match"/>.</summary>
    internal void DiscardDeferred(XEventPredicate match)
    {
        for (int i = _deferred.Count - 1; i >= 0; i--)
        {
            if (match(_deferred[i]))
            {
                _deferred.RemoveAt(i);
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

    public void Activate(bool ignoringOtherApps)
    {
    }

    public IPlatformWindow OpenWindow(WindowId id, WindowParams options)
    {
        // Native popups aren't implemented on X11 (as in Rust): callers fall back to in-window popovers.
        if (options.Options.Kind == WindowKind.AnchoredPopup)
        {
            throw new Gpui.Popup.PopupNotSupportedException();
        }
        var window = new X11Window(this, options) { Id = id };
        _windows.Add(window.XWindow, window);
        return window;
    }

    internal void ForgetWindow(X11Window window)
    {
        _windows.Remove(window.XWindow);
        if (FocusedWindow == window)
        {
            FocusedWindow = null;
        }
        if (HoveredWindow == window)
        {
            HoveredWindow = null;
        }
        if (_cursorHiddenWindow == window.XWindow)
        {
            _cursorHiddenWindow = 0;
        }
    }

    internal X11Window? FindWindow(nuint xWindow) => _windows.GetValueOrDefault(xWindow);

    // ---- Cursors -------------------------------------------------------------------------------

    internal nuint Cursor(CursorStyle style)
    {
        if (style == CursorStyle.None)
        {
            return InvisibleCursor();
        }
        if (!_cursors.TryGetValue(style, out nuint cursor))
        {
            foreach (string name in CursorNames(style))
            {
                cursor = LoadThemedCursor(name);
                if (cursor != 0)
                {
                    break;
                }
            }
            if (cursor == 0)
            {
                cursor = Xlib.XCreateFontCursor(Display, FontCursorShape(style));
            }
            _cursors.Add(style, cursor);
        }
        return cursor;
    }

    private nuint LoadThemedCursor(string name)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(name + "\0");
        try
        {
            fixed (byte* p = bytes)
            {
                // SAFETY: p is NUL-terminated and outlives the call; 0 means not found.
                return XCursor.XcursorLibraryLoadCursor(Display, p);
            }
        }
        catch (DllNotFoundException)
        {
            return 0;
        }
    }

    /// <summary>Cursor names, like Chromium's and the Rust backend's, ending in core cursor-font names.</summary>
    private static string[] CursorNames(CursorStyle style) => style switch
    {
        CursorStyle.Arrow => ["left_ptr"],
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
        CursorStyle.IBeamCursorForVerticalLayout => ["vertical-text", "xterm"],
        CursorStyle.OperationNotAllowed => ["not-allowed", "crossed_circle"],
        CursorStyle.DragLink => ["alias", "hand2"],
        CursorStyle.DragCopy => ["copy", "plus"],
        CursorStyle.ContextualMenu => ["context-menu", "left_ptr"],
        CursorStyle.None => [],
    };

    private static uint FontCursorShape(CursorStyle style) => style switch
    {
        CursorStyle.Arrow => 68,
        CursorStyle.IBeam or CursorStyle.IBeamCursorForVerticalLayout => 152,
        CursorStyle.PointingHand or CursorStyle.DragLink => 60,
        CursorStyle.Crosshair => 34,
        CursorStyle.ClosedHand or CursorStyle.OpenHand => 52,
        CursorStyle.ResizeLeft or CursorStyle.ResizeRight or CursorStyle.ResizeLeftRight or CursorStyle.ResizeColumn => 108,
        CursorStyle.ResizeUp or CursorStyle.ResizeDown or CursorStyle.ResizeUpDown or CursorStyle.ResizeRow => 116,
        CursorStyle.ResizeUpLeftDownRight => 14,
        CursorStyle.ResizeUpRightDownLeft => 12,
        CursorStyle.OperationNotAllowed => 88,
        CursorStyle.DragCopy => 90,
        CursorStyle.ContextualMenu => 68,
        CursorStyle.None => 68,
    };

    private nuint InvisibleCursor()
    {
        if (_invisibleCursor == 0)
        {
            nuint pixmap = Xlib.XCreatePixmap(Display, Root, 1, 1, 1);
            XColor black = default;
            // SAFETY: an all-zero 1x1 bitmap is both source and mask, so every pixel is transparent.
            _invisibleCursor = Xlib.XCreatePixmapCursor(Display, pixmap, pixmap, &black, &black, 0, 0);
            Xlib.XFreePixmap(Display, pixmap);
        }
        return _invisibleCursor;
    }

    /// <summary>Hides the pointer over the hovered window until the mouse next moves (e.g. while typing).</summary>
    public void HideCursorUntilMouseMoves()
    {
        if (_cursorHiddenWindow != 0 || HoveredWindow is not { } window)
        {
            return;
        }
        Xlib.XDefineCursor(Display, window.XWindow, InvisibleCursor());
        Xlib.XFlush(Display);
        _cursorHiddenWindow = window.XWindow;
    }

    /// <summary>False while <see cref="HideCursorUntilMouseMoves"/> is in effect.</summary>
    public bool IsCursorVisible => _cursorHiddenWindow == 0;

    internal void RestoreCursorAfterHide()
    {
        if (_cursorHiddenWindow == 0)
        {
            return;
        }
        nuint hidden = _cursorHiddenWindow;
        _cursorHiddenWindow = 0;
        if (_windows.TryGetValue(hidden, out X11Window? window))
        {
            Xlib.XDefineCursor(Display, hidden, Cursor(window.CursorStyle));
            Xlib.XFlush(Display);
        }
    }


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
    /// The app's windows front to back, from the window manager's <c>_NET_CLIENT_LIST_STACKING</c> (back to front),
    /// as Rust's X11 backend reads it; null when the property can't be read.
    /// </summary>
    public IReadOnlyList<WindowId>? WindowStack
    {
        get
        {
            nuint[] stacking = GetProperty32(Root, Atoms.NetClientListStacking, Xlib.XA_WINDOW);
            var stack = new List<WindowId>(stacking.Length);
            for (int i = stacking.Length - 1; i >= 0; i--)
            {
                if (_windows.TryGetValue(stacking[i], out X11Window? window))
                {
                    stack.Add(window.Id);
                }
            }
            return stack;
        }
    }

    // ---- Clipboard, URLs, dialogs --------------------------------------------------------------

    /// <summary>
    /// Owns CLIPBOARD (<see cref="ClipboardKind.Standard"/>) or PRIMARY (<see cref="ClipboardKind.Primary"/>, middle-click
    /// paste) with <paramref name="item"/>. X11 has no find pasteboard.
    /// </summary>
    public void WriteClipboard(ClipboardKind kind, ClipboardItem item)
    {
        if (Selection(kind) is { } selection)
        {
            Clipboard.Write(selection, item);
        }
    }

    /// <summary>Reads CLIPBOARD or PRIMARY, pumping only selection traffic while it waits (at most a few seconds).</summary>
    public ClipboardItem? ReadClipboard(ClipboardKind kind) => Selection(kind) is { } selection ? Clipboard.Read(selection) : null;

    private static X11Selection? Selection(ClipboardKind kind) => kind switch
    {
        ClipboardKind.Standard => X11Selection.Clipboard,
        ClipboardKind.Primary => X11Selection.Primary,
        ClipboardKind.Find => null,
    };

    public void SetClipboardImagePreferences(ClipboardImagePreferences preferences) => Clipboard.ImagePreferences = preferences;

    /// <summary>Opens <paramref name="url"/> with xdg-open, else the portal's OpenURI (as Rust does); never blocks.</summary>
    public void OpenUrl(string url)
    {
        Task<bool> opened = LinuxFileDialogs.OpenUri(url, PortalParentWindow, Portal, environment: LaunchEnvironment);
        _ = opened.ContinueWith(static t => _ = t.Exception, TaskScheduler.Default);
    }

    /// <summary>
    /// The graphical session programs this platform launches run in (Rust's connection <c>graphical_environment</c>):
    /// <see cref="LinuxPlatform"/> sets the one it connected with. Null leaves their environment as this process's.
    /// </summary>
    public GraphicalEnvironment? LaunchEnvironment { get; set; }

    /// <summary>
    /// The portal's file chooser, else zenity's or kdialog's; null when the user cancels or nothing can
    /// show a dialog.
    /// </summary>
    public void RevealPath(string path) =>
        _ = LinuxFileDialogs.RevealPath(path, PortalParentWindow, Portal, environment: LaunchEnvironment).ContinueWith(static t => _ = t.Exception, TaskScheduler.Default);

    public void OpenWithSystem(string path) =>
        _ = LinuxFileDialogs.OpenWithSystem(path, PortalParentWindow, Portal, environment: LaunchEnvironment).ContinueWith(static t => _ = t.Exception, TaskScheduler.Default);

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
        // Let a clipboard manager keep what we copied once we're gone.
        Clipboard.HandOverToClipboardManager();
        foreach (X11Window window in _windows.Values.ToArray())
        {
            window.Dispose();
        }
        Clipboard.Dispose();
        _appearanceWatch?.Dispose();
        Portal.Dispose();
        Accessibility.Dispose();
        Notifications.Dispose();
        InputMethod?.Dispose();
        foreach (nuint cursor in _cursors.Values)
        {
            Xlib.XFreeCursor(Display, cursor);
        }
        if (_invisibleCursor != 0)
        {
            Xlib.XFreeCursor(Display, _invisibleCursor);
        }
        foreach (XEvent evt in _deferred)
        {
            if (evt.Type == Xlib.GenericEvent && evt.CookieData != 0)
            {
                XEvent copy = evt;
                // SAFETY: deferred cookies were claimed when read.
                Xlib.XFreeEventData(Display, &copy);
            }
        }
        _deferred.Clear();
        _dispatcher.Wake -= WakeLoop;
        LibC.close(_wakeFd);
        Xlib.XCloseDisplay(Display);
    }
}

/// <summary>One RandR monitor (or the whole X screen), in logical pixels.</summary>
[SupportedOSPlatform("linux")]
internal sealed record X11Display(DisplayId Id, Bounds<Pixels> Bounds, float ScaleFactor, bool IsPrimary, string? Name, TimeSpan RefreshInterval) : IPlatformDisplay
{
    public Bounds<Pixels> VisibleBounds => Bounds;
}
