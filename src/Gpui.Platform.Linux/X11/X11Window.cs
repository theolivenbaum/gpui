using System.Runtime.Versioning;
using System.Text;
using Gpui.Renderer.Software;

namespace Gpui.Platform.Linux.X11;

/// <summary>
/// An X11 window presenting software-rendered frames (MIT-SHM or XPutImage), with EWMH window state,
/// XIM text input, XInput 2 pointer events and XDND file drops.
/// </summary>
/// <remarks>TODO(port): a Vulkan renderer; client-side decorations; _NET_WM_SYNC_REQUEST.</remarks>
[SupportedOSPlatform("linux")]
internal sealed unsafe class X11Window : IPlatformWindow
{
    /// <summary>The GPUI window this native window belongs to.</summary>
    internal WindowId Id { get; init; }

    private const int DoubleClickMilliseconds = 400;
    private const float DoubleClickDistance = 5f;

    private readonly X11Platform _platform;
    private readonly SoftwareRenderer _renderer;
    private readonly Framebuffer _framebuffer = new();
    private readonly X11Surface _surface;
    private X11VulkanPresenter? _vulkan;
    private X11InputContext? _inputContext;
    private readonly nint _eventMask;

    /// <summary>The window's input context while its input method is alive.</summary>
    private X11InputContext? Ic => _inputContext is { IsAlive: true } context ? context : null;
    private readonly nuint _colormap;
    private readonly bool[] _pressedKeys = new bool[256];
    private readonly List<PendingIme> _pendingIme = [];
    private readonly HashSet<X11Window> _children = [];
    private readonly X11Window? _parent;
    private IPlatformInputHandler? _inputHandler;
    private Bounds<Pixels> _bounds;
    private Bounds<Pixels> _restoreBounds;
    private int _deviceWidth;
    private int _deviceHeight;
    private WmState _wmState;
    private bool _stateChangePending;
    private bool _frameRequested;
    private bool _mapped;
    private bool _disposed;
    private MouseButton? _pressedButton;
    private (long Time, MouseButton Button, Point<Pixels> Position, int Count) _lastClick;
    private string _preedit = "";
    private bool _composing;
    private Xdnd _xdnd;
    private readonly nuint _syncCounter;
    private XSyncValue? _pendingSync;
    private WindowDecorations _decorations = WindowDecorations.Server;
    private bool _clientDecorationsSupported;
    private uint? _edgeConstraints;
    private (uint Left, uint Right, uint Top, uint Bottom) _frameExtents;
    private bool _hasFrameExtents;
    private bool _urgent;
    private TimeSpan? _refreshInterval;

    public X11Window(X11Platform platform, WindowParams parameters)
    {
        _platform = platform;
        _renderer = new SoftwareRenderer(executor: platform.RenderExecutor) { SubpixelLayoutIsBgr = platform.SubpixelLayoutIsBgr };
        WindowOptions options = parameters.Options;
        _backgroundAppearance = options.WindowBackground;
        _bounds = parameters.Bounds;
        float scale = platform.ScaleFactor;
        nint display = platform.Display;
        X11Atoms atoms = platform.Atoms;

        // Transparent backgrounds need a 32-bit ARGB visual; opaque windows use the default visual.
        nint visual = Xlib.XDefaultVisual(display, platform.Screen);
        int depth = Xlib.XDefaultDepth(display, platform.Screen);
        if (options.WindowBackground != WindowBackgroundAppearance.Opaque)
        {
            XVisualInfo info;
            // SAFETY: info is a stack struct the call fills.
            if (Xlib.XMatchVisualInfo(display, platform.Screen, 32, Xlib.TrueColor, &info) != 0
                && info.RedMask == 0xFF0000 && info.GreenMask == 0xFF00 && info.BlueMask == 0xFF)
            {
                visual = info.Visual;
                depth = 32;
                _colormap = Xlib.XCreateColormap(display, platform.Root, visual, Xlib.AllocNone);
                IsTransparent = true;
                _renderer.ClearColor = 0;
            }
        }

        nint eventMask = Xlib.KeyPressMask | Xlib.KeyReleaseMask | Xlib.ExposureMask | Xlib.StructureNotifyMask
            | Xlib.FocusChangeMask | Xlib.PropertyChangeMask | Xlib.VisibilityChangeMask;
        if (platform.XInput2 is null)
        {
            eventMask |= Xlib.ButtonPressMask | Xlib.ButtonReleaseMask | Xlib.EnterWindowMask | Xlib.LeaveWindowMask | Xlib.PointerMotionMask;
        }
        XSetWindowAttributes attributes = default;
        attributes.EventMask = eventMask;
        attributes.BorderPixel = Xlib.XBlackPixel(display, platform.Screen);
        attributes.BackgroundPixel = 0;
        attributes.OverrideRedirect = options.Kind == WindowKind.PopUp ? 1 : 0;
        attributes.Colormap = _colormap;
        // Start with the arrow rather than inheriting the root window's cursor.
        attributes.Cursor = platform.Cursor(CursorStyle.Arrow);
        nuint valueMask = Xlib.CWEventMask | Xlib.CWBorderPixel | Xlib.CWBackPixel | Xlib.CWOverrideRedirect | Xlib.CWCursor;
        if (_colormap != 0)
        {
            valueMask |= Xlib.CWColormap;
        }
        _deviceWidth = Math.Max(1, (int)MathF.Round(_bounds.Size.Width.Value * scale));
        _deviceHeight = Math.Max(1, (int)MathF.Round(_bounds.Size.Height.Value * scale));
        // SAFETY: attributes is a stack struct read during the call.
        XWindow = Xlib.XCreateWindow(display, platform.Root,
            (int)MathF.Round(_bounds.Origin.X.Value * scale), (int)MathF.Round(_bounds.Origin.Y.Value * scale),
            (uint)_deviceWidth, (uint)_deviceHeight, 0, depth, Xlib.InputOutput, visual, valueMask, &attributes);
        _restoreBounds = _bounds;
        Kind = options.Kind;

        nuint* protocols = stackalloc nuint[2];
        protocols[0] = atoms.WmDeleteWindow;
        int protocolCount = 1;
        if (platform.HasSync)
        {
            // _NET_WM_SYNC_REQUEST: the WM waits for us to update this counter after each resize it
            // asks for, so it doesn't outpace our redraws.
            _syncCounter = XSync.XSyncCreateCounter(display, new XSyncValue(0, 0));
            platform.SetProperty32(XWindow, atoms.NetWmSyncRequestCounter, Xlib.XA_CARDINAL, [_syncCounter]);
            protocols[protocolCount++] = atoms.NetWmSyncRequest;
        }
        // SAFETY: protocolCount atoms on the stack for the duration of the call.
        Xlib.XSetWMProtocols(display, XWindow, protocols, protocolCount);
        platform.SetProperty32(XWindow, atoms.NetWmPid, Xlib.XA_CARDINAL, [(nuint)Environment.ProcessId]);
        // XDND version 5.
        platform.SetProperty32(XWindow, atoms.XdndAware, Xlib.XA_ATOM, [5]);
        if (options.Titlebar?.Title is { } title)
        {
            SetTitle(title);
        }
        if (options.AppId is { } appId)
        {
            SetAppId(appId);
        }
        SetWindowType(options.Kind);
        SetSizeHints(options);
        if (options.Icon is { } icon)
        {
            SetIcon(icon);
        }
        // Rust's core requests the decorations of every new Linux window; doing it before mapping
        // lets the WM see _MOTIF_WM_HINTS when it first manages the window.
        RequestDecorations(options.WindowDecorations ?? WindowDecorations.Server);

        // Dialogs and floating windows belong to the focused window; dialogs block it (like Rust).
        if (options.Kind is WindowKind.Dialog or WindowKind.Floating && platform.FocusedWindow is { } owner)
        {
            Xlib.XSetTransientForHint(display, XWindow, owner.XWindow);
            if (options.Kind == WindowKind.Dialog)
            {
                _parent = owner;
                owner._children.Add(this);
            }
        }

        // EWMH: a client sets _NET_WM_STATE itself before mapping; afterwards it asks the WM.
        List<nuint> initialState = [];
        if (options.Kind == WindowKind.Dialog)
        {
            initialState.Add(atoms.NetWmStateModal);
        }
        switch (options.WindowBounds?.Kind)
        {
            case WindowBoundsKind.Maximized:
                initialState.Add(atoms.NetWmStateMaximizedVert);
                initialState.Add(atoms.NetWmStateMaximizedHorz);
                break;
            case WindowBoundsKind.Fullscreen:
                initialState.Add(atoms.NetWmStateFullscreen);
                break;
            case WindowBoundsKind.Windowed:
            case null:
                break;
        }
        if (initialState.Count > 0)
        {
            platform.SetProperty32(XWindow, atoms.NetWmState, Xlib.XA_ATOM, [.. initialState]);
        }

        platform.XInput2?.SelectWindowEvents(XWindow);
        _eventMask = eventMask;
        CreateInputContext(platform.InputMethod);
        _surface = new X11Surface(platform, XWindow, visual, depth);
        _vulkan = X11VulkanPresenter.TryCreate(display, XWindow);
        _vulkan?.SetSubpixelLayout(platform.SubpixelLayoutIsBgr);
        if (options.Show)
        {
            Xlib.XMapWindow(display, XWindow);
            if (options.Focus && !platform.HasWindowManager())
            {
                // Without a window manager nobody gives the window focus; take it once it's viewable.
                _focusOnMap = true;
            }
        }
        Xlib.XFlush(display);
    }

    private bool _focusOnMap;

    internal nuint XWindow { get; }

    internal WindowKind Kind { get; }

    internal bool IsTransparent { get; }

    /// <summary>How frames reach the server: shared memory or XPutImage.</summary>
    internal X11PresentMode PresentMode => _vulkan is not null ? X11PresentMode.Vulkan : _surface.Mode;

    internal CursorStyle CursorStyle { get; private set; } = CursorStyle.Arrow;

    /// <summary>True while a dialog owned by this window is open: input is ignored, as in the Rust backend.</summary>
    internal bool IsBlocked => _children.Count > 0;

    public bool IsMaximized => _wmState.MaximizedHorizontal && _wmState.MaximizedVertical;

    internal bool IsFullscreen => _wmState.Fullscreen;

    internal bool IsMapped => _mapped;

    // VisibilityNotify's state: VisibilityUnobscured (0), VisibilityPartiallyObscured (1), VisibilityFullyObscured (2).
    private const int VisibilityFullyObscured = 2;
    private int _lastVisibility;
    private WindowVisibility _visibility = WindowVisibility.Hidden;

    /// <summary>
    /// Visible while mapped, not hidden by the WM (<c>_NET_WM_STATE_HIDDEN</c>, set when minimized) and not fully
    /// obscured, as Rust's X11 backend computes it; compositing WMs never report a window as obscured.
    /// </summary>
    public WindowVisibility Visibility => _visibility;

    private void UpdateVisibility()
    {
        WindowVisibility visibility = _mapped && !_wmState.Hidden && _lastVisibility != VisibilityFullyObscured
            ? WindowVisibility.Visible
            : WindowVisibility.Hidden;
        if (visibility == _visibility)
        {
            return;
        }
        _visibility = visibility;
        if (visibility == WindowVisibility.Visible)
        {
            // An Expose can arrive before the WM clears _NET_WM_STATE_HIDDEN: draw once visible again.
            _frameRequested = true;
        }
        Callbacks.VisibilityChange?.Invoke(visibility);
    }

    private WindowBackgroundAppearance _backgroundAppearance;

    public WindowBackgroundAppearance BackgroundAppearance => _backgroundAppearance;

    /// <summary>
    /// Changes the background appearance (Rust's <c>set_background_appearance</c>): the renderer clears to transparent
    /// when the window has an ARGB visual (chosen at creation) and the appearance isn't opaque.
    /// </summary>
    public void SetBackgroundAppearance(WindowBackgroundAppearance appearance)
    {
        _backgroundAppearance = appearance;
        _renderer.ClearColor = IsTransparent && appearance != WindowBackgroundAppearance.Opaque ? 0u : 0xFFFFFFFF;
        RequestFrame();
    }

    /// <summary>The bounds without the client-side decoration insets (<c>_GTK_FRAME_EXTENTS</c>), as Rust's <c>inner_window_bounds</c>.</summary>
    public WindowBounds InnerWindowBounds
    {
        get
        {
            if (IsMaximized)
            {
                return Gpui.WindowBounds.Maximized(_bounds);
            }
            float s = ScaleFactor;
            (uint left, uint right, uint top, uint bottom) = _hasFrameExtents ? _frameExtents : default;
            return Gpui.WindowBounds.Windowed(new Bounds<Pixels>(
                new Point<Pixels>(_bounds.Origin.X.Value + (left / s), _bounds.Origin.Y.Value + (top / s)),
                new Size<Pixels>(_bounds.Size.Width.Value - ((left + right) / s), _bounds.Size.Height.Value - ((top + bottom) / s))));
        }
    }

    public PlatformWindowCallbacks Callbacks { get; } = new();

    public Bounds<Pixels> Bounds => _bounds;

    public WindowBounds WindowBounds =>
        _wmState.Fullscreen ? Gpui.WindowBounds.Fullscreen(_restoreBounds)
        : IsMaximized ? Gpui.WindowBounds.Maximized(_restoreBounds)
        : Gpui.WindowBounds.Windowed(_bounds);

    public Size<Pixels> ContentSize => _bounds.Size;

    public float ScaleFactor => _platform.ScaleFactor;

    public WindowAppearance Appearance => _platform.WindowAppearance;

    public Point<Pixels> MousePosition { get; private set; }

    public Modifiers Modifiers { get; private set; }

    public bool IsActive { get; private set; }

    public bool IsHovered { get; private set; }

    public IPlatformAtlas SpriteAtlas => _vulkan?.Atlas ?? _renderer.Atlas;

    /// <summary>
    /// Subpixel text needs a renderer that can blend per channel: the software renderer always can, Vulkan with
    /// dual-source blending (Rust: the GPU context's <c>supports_dual_source_blending</c>).
    /// </summary>
    public bool IsSubpixelRenderingSupported => _vulkan?.SupportsSubpixelRendering ?? true;

    /// <summary>
    /// What renders the window (Rust's <c>gpu_specs</c>): the Vulkan device, or GPUI's software renderer (software
    /// emulated by definition; Rust has no software renderer to report).
    /// </summary>
    public GpuSpecs? GpuSpecs => _vulkan?.GpuSpecs ?? SoftwareRendererSpecs;

    internal static readonly GpuSpecs SoftwareRendererSpecs = new(true, "GPUI software renderer", "Gpui.Renderer.Software", "");

    // ---- Window management ---------------------------------------------------------------------

    private Gpui.Platform.Linux.Accessibility.AtSpiWindow? _a11y;

    public void A11yInit(A11yCallbacks callbacks)
    {
        _a11y = _platform.Accessibility.AddWindow(callbacks);
        A11yUpdateWindowBounds();
        _a11y.SetWindowActive(IsActive);
    }

    public void A11yTreeUpdate(A11yTreeUpdate update) => _a11y?.Update(update);

    public void A11yUpdateWindowBounds() =>
        _a11y?.SetScreenOrigin(_bounds.Origin.X.Value * ScaleFactor, _bounds.Origin.Y.Value * ScaleFactor);

    public void SetTitle(string title)
    {
        X11Atoms atoms = _platform.Atoms;
        _platform.SetProperty8(XWindow, Xlib.XA_WM_NAME, Xlib.XA_STRING, Encoding.Latin1.GetBytes(title));
        _platform.SetProperty8(XWindow, atoms.NetWmName, atoms.Utf8String, Encoding.UTF8.GetBytes(title));
        Xlib.XFlush(_platform.Display);
    }

    /// <summary>WM_CLASS: instance and class are both the app id, as in the Rust backend.</summary>
    public void SetAppId(string appId)
    {
        byte[] id = Encoding.UTF8.GetBytes(appId);
        byte[] data = new byte[(id.Length * 2) + 2];
        id.CopyTo(data, 0);
        id.CopyTo(data, id.Length + 1);
        _platform.SetProperty8(XWindow, Xlib.XA_WM_CLASS, Xlib.XA_STRING, data);
    }

    private void SetWindowType(WindowKind kind)
    {
        X11Atoms atoms = _platform.Atoms;
        nuint type = kind switch
        {
            // X11 has no layer shell: like Rust's X11 backend, such windows open as normal ones.
            WindowKind.Normal or WindowKind.Floating or WindowKind.LayerShell => atoms.NetWmWindowTypeNormal,
            WindowKind.PopUp => atoms.NetWmWindowTypeNotification,
            WindowKind.Dialog => atoms.NetWmWindowTypeDialog,
            // Rejected in X11Platform.OpenWindow, as Rust's X11 backend does.
            WindowKind.AnchoredPopup => throw new Gpui.Popup.PopupNotSupportedException(),
        };
        _platform.SetProperty32(XWindow, atoms.NetWmWindowType, Xlib.XA_ATOM, [type]);
    }

    private void SetSizeHints(WindowOptions options)
    {
        float s = ScaleFactor;
        XSizeHints hints = default;
        if (options.WindowMinSize is { } min)
        {
            hints.Flags |= Xlib.PMinSize;
            // Size hints are in device pixels.
            hints.MinWidth = (int)MathF.Ceiling(min.Width.Value * s);
            hints.MinHeight = (int)MathF.Ceiling(min.Height.Value * s);
        }
        if (!options.IsResizable)
        {
            hints.Flags |= Xlib.PMinSize | Xlib.PMaxSize;
            hints.MinWidth = hints.MaxWidth = _deviceWidth;
            hints.MinHeight = hints.MaxHeight = _deviceHeight;
        }
        if (options.WindowBounds is not null)
        {
            // The app chose the position: ask the WM to honor it.
            hints.Flags |= Xlib.PPosition | Xlib.PSize;
        }
        if (hints.Flags != 0)
        {
            // SAFETY: hints is a stack struct; Xlib copies it into WM_NORMAL_HINTS.
            Xlib.XSetWMNormalHints(_platform.Display, XWindow, &hints);
        }
    }

    public void Activate()
    {
        if (_platform.HasWindowManager())
        {
            // Source indication 1: a normal application.
            _platform.SendClientMessage(_platform.Root, XWindow, _platform.Atoms.NetActiveWindow,
                Xlib.SubstructureRedirectMask | Xlib.SubstructureNotifyMask, 1, (nint)Xlib.CurrentTime);
        }
        else if (_mapped)
        {
            Xlib.XRaiseWindow(_platform.Display, XWindow);
            Xlib.XSetInputFocus(_platform.Display, XWindow, Xlib.RevertToParent, Xlib.CurrentTime);
            Xlib.XFlush(_platform.Display);
        }
    }

    /// <summary>Iconifies through the WM (WM_CHANGE_STATE IconicState).</summary>
    public void Minimize()
    {
        Xlib.XIconifyWindow(_platform.Display, XWindow, _platform.Screen);
        Xlib.XFlush(_platform.Display);
    }

    public void Zoom()
    {
        X11Atoms atoms = _platform.Atoms;
        ToggleWmState(atoms.NetWmStateMaximizedVert, atoms.NetWmStateMaximizedHorz);
    }

    public void ToggleFullscreen() => ToggleWmState(_platform.Atoms.NetWmStateFullscreen, 0);

    private void ToggleWmState(nuint first, nuint second)
    {
        X11Atoms atoms = _platform.Atoms;
        if (_mapped)
        {
            // The WM may resize before it updates _NET_WM_STATE: keep the windowed bounds as the
            // restore bounds until the new state arrives.
            _stateChangePending = true;
            const nint Toggle = 2;
            // Source indication 1: a normal application.
            _platform.SendClientMessage(_platform.Root, XWindow, atoms.NetWmState,
                Xlib.SubstructureRedirectMask | Xlib.SubstructureNotifyMask, Toggle, (nint)first, (nint)second, 1);
            return;
        }
        // Not managed yet: edit the property the WM will read when the window is mapped.
        var state = new List<nuint>(_platform.GetProperty32(XWindow, atoms.NetWmState, Xlib.XA_ATOM));
        bool add = !state.Contains(first);
        foreach (nuint atom in (ReadOnlySpan<nuint>)[first, second])
        {
            if (atom == 0)
            {
                continue;
            }
            state.Remove(atom);
            if (add)
            {
                state.Add(atom);
            }
        }
        _platform.SetProperty32(XWindow, atoms.NetWmState, Xlib.XA_ATOM, [.. state]);
        ReadWmState();
    }

    public void Resize(Size<Pixels> size)
    {
        float s = ScaleFactor;
        Xlib.XResizeWindow(_platform.Display, XWindow, (uint)Math.Max(1, MathF.Round(size.Width.Value * s)), (uint)Math.Max(1, MathF.Round(size.Height.Value * s)));
        Xlib.XFlush(_platform.Display);
    }

    /// <summary>
    /// Moves and resizes (Rust's <c>set_bounds</c>): <c>_NET_MOVERESIZE_WINDOW</c> with static gravity
    /// for mapped windows when the WM supports it, so the origin is the client's and not its frame's;
    /// otherwise a plain ConfigureWindow. The ConfigureNotify that follows reports the result.
    /// </summary>
    public void SetBounds(Bounds<Pixels> bounds, DisplayId? displayId)
    {
        if (_wmState.Fullscreen || IsMaximized || _disposed)
        {
            return;
        }
        float s = ScaleFactor;
        int x = (int)MathF.Round(bounds.Origin.X.Value * s);
        int y = (int)MathF.Round(bounds.Origin.Y.Value * s);
        int width = Math.Max(1, (int)MathF.Round(bounds.Size.Width.Value * s));
        int height = Math.Max(1, (int)MathF.Round(bounds.Size.Height.Value * s));
        if (_mapped && Kind != WindowKind.PopUp && _platform.SupportsNetMoveResizeWindow())
        {
            const nint StaticGravity = 10, FlagX = 1 << 8, FlagY = 1 << 9, FlagWidth = 1 << 10, FlagHeight = 1 << 11, SourceApplication = 1 << 12;
            _platform.SendClientMessage(_platform.Root, XWindow, _platform.Atoms.NetMoveResizeWindow,
                Xlib.SubstructureRedirectMask | Xlib.SubstructureNotifyMask,
                StaticGravity | FlagX | FlagY | FlagWidth | FlagHeight | SourceApplication, x, y, width, height);
        }
        else
        {
            Xlib.XMoveResizeWindow(_platform.Display, XWindow, x, y, (uint)width, (uint)height);
        }
        Xlib.XFlush(_platform.Display);
    }

    /// <summary>Restricts pointer input to <paramref name="region"/> with the SHAPE extension's input kind (Rust's <c>set_input_region</c>).</summary>
    public void SetInputRegion(IReadOnlyList<Bounds<Pixels>>? region)
    {
        if (!_platform.HasShape || _disposed)
        {
            return;
        }
        nint display = _platform.Display;
        if (region is null)
        {
            // A None mask resets the input shape to the window's bounding shape.
            XShape.XShapeCombineMask(display, XWindow, XShape.ShapeInput, 0, 0, 0, XShape.ShapeSet);
        }
        else
        {
            float s = ScaleFactor;
            Span<XRectangle> rects = region.Count <= 32 ? stackalloc XRectangle[region.Count] : new XRectangle[region.Count];
            int count = 0;
            foreach (Bounds<Pixels> rect in region)
            {
                int x = (int)MathF.Round(rect.Origin.X.Value * s), y = (int)MathF.Round(rect.Origin.Y.Value * s);
                int w = (int)MathF.Round(rect.Size.Width.Value * s), h = (int)MathF.Round(rect.Size.Height.Value * s);
                if (w <= 0 || h <= 0)
                {
                    continue;
                }
                if (x is < short.MinValue or > short.MaxValue || y is < short.MinValue or > short.MaxValue || w > ushort.MaxValue || h > ushort.MaxValue)
                {
                    // Beyond X11's 16-bit coordinates (Rust logs and gives up too).
                    return;
                }
                rects[count++] = new XRectangle { X = (short)x, Y = (short)y, Width = (ushort)w, Height = (ushort)h };
            }
            fixed (XRectangle* p = rects)
            {
                // SAFETY: p holds count rectangles for the call; Xlib copies them into the request.
                XShape.XShapeCombineRectangles(display, XWindow, XShape.ShapeInput, 0, 0, p, count, XShape.ShapeSet, XShape.Unsorted);
            }
        }
        Xlib.XFlush(display);
    }

    /// <summary>Rings the X server's bell (Rust's <c>play_system_bell</c>).</summary>
    public void PlaySystemBell()
    {
        Xlib.XBell(_platform.Display, 0);
        Xlib.XFlush(_platform.Display);
    }

    public void SetCursorStyle(CursorStyle style)
    {
        if (style != CursorStyle)
        {
            CursorStyle = style;
            if (_platform.IsCursorVisible || !IsHovered)
            {
                Xlib.XDefineCursor(_platform.Display, XWindow, _platform.Cursor(style));
                Xlib.XFlush(_platform.Display);
            }
        }
    }

    // ---- Window-manager interaction: move/resize, menu, decorations, icon, urgency -------------

    /// <summary>_NET_WM_MOVERESIZE directions (EWMH).</summary>
    internal static nint MoveResizeDirection(ResizeEdge edge) => edge switch
    {
        ResizeEdge.TopLeft => 0,
        ResizeEdge.Top => 1,
        ResizeEdge.TopRight => 2,
        ResizeEdge.Right => 3,
        ResizeEdge.BottomRight => 4,
        ResizeEdge.Bottom => 5,
        ResizeEdge.BottomLeft => 6,
        ResizeEdge.Left => 7,
    };

    private const nint MoveResizeMove = 8;

    /// <summary>Hands the pointer press to the WM to move the window (_NET_WM_MOVERESIZE).</summary>
    public void StartWindowMove() => SendMoveResize(MoveResizeMove);

    public void StartWindowResize(ResizeEdge edge) => SendMoveResize(MoveResizeDirection(edge));

    private void SendMoveResize(nint direction)
    {
        nint display = _platform.Display;
        // Our implicit grab from the button press would keep the WM from grabbing the pointer.
        Xlib.XUngrabPointer(display, Xlib.CurrentTime);
        _platform.XInput2?.UngrabPointer();
        nuint root, child;
        int rootX, rootY, winX, winY;
        uint mask;
        // SAFETY: stack out-parameters.
        if (Xlib.XQueryPointer(display, XWindow, &root, &child, &rootX, &rootY, &winX, &winY, &mask) == 0)
        {
            return;
        }
        _pressedButton = null;
        // Button 1 (Rust's comment says the left button; it sends 0, "any"), source 1: a normal application.
        _platform.SendClientMessage(_platform.Root, XWindow, _platform.Atoms.NetWmMoveResize,
            Xlib.SubstructureRedirectMask | Xlib.SubstructureNotifyMask, rootX, rootY, direction, 1, 1);
    }

    /// <summary>Asks the WM for its window menu at <paramref name="position"/> (GTK's _GTK_SHOW_WINDOW_MENU).</summary>
    public void ShowWindowMenu(Point<Pixels> position)
    {
        nint display = _platform.Display;
        Xlib.XUngrabPointer(display, Xlib.CurrentTime);
        _platform.XInput2?.UngrabPointer();
        float s = ScaleFactor;
        int rootX, rootY;
        nuint child;
        // SAFETY: stack out-parameters.
        if (Xlib.XTranslateCoordinates(display, XWindow, _platform.Root, (int)(position.X.Value * s), (int)(position.Y.Value * s), &rootX, &rootY, &child) == 0)
        {
            return;
        }
        // Device 1: all master devices (XIAllMasterDevices), as Rust sends.
        _platform.SendClientMessage(_platform.Root, XWindow, _platform.Atoms.GtkShowWindowMenu,
            Xlib.SubstructureRedirectMask | Xlib.SubstructureNotifyMask, 1, rootX, rootY);
    }

    /// <summary>
    /// Client-side decorations need a WM that supports _GTK_FRAME_EXTENTS; elsewhere the request
    /// falls back to server-side ones, as in Rust. Writes _MOTIF_WM_HINTS (decorations flag only).
    /// </summary>
    public void RequestDecorations(WindowDecorations decorations)
    {
        _clientDecorationsSupported = _platform.SupportsClientDecorations();
        if (decorations == WindowDecorations.Client && !_clientDecorationsSupported)
        {
            decorations = WindowDecorations.Server;
        }
        // flags = MWM_HINTS_DECORATIONS; decorations = 1 (all) or 0 (none).
        nuint[] hints = decorations switch
        {
            WindowDecorations.Server => [1 << 1, 0, 1, 0, 0],
            WindowDecorations.Client => [1 << 1, 0, 0, 0, 0],
        };
        X11Atoms atoms = _platform.Atoms;
        _platform.SetProperty32(XWindow, atoms.MotifWmHints, atoms.MotifWmHints, hints);
        Xlib.XFlush(_platform.Display);
        bool changed = decorations != _decorations;
        _decorations = decorations;
        if (changed)
        {
            Callbacks.AppearanceChanged?.Invoke();
        }
    }

    public Decorations Decorations => _decorations switch
    {
        WindowDecorations.Server => Decorations.Server,
        WindowDecorations.Client when !_clientDecorationsSupported => Decorations.Server,
        WindowDecorations.Client => Decorations.Client(CurrentTiling),
    };

    /// <summary>
    /// Tiled edges: all when fullscreen, else GTK's _GTK_EDGE_CONSTRAINTS when the WM sets it, else
    /// the maximized axes (as Chromium and Rust do).
    /// </summary>
    internal Tiling CurrentTiling
    {
        get
        {
            if (_wmState.Fullscreen)
            {
                return Tiling.Tiled;
            }
            if (_edgeConstraints is { } e)
            {
                return new Tiling(Top: (e & (1 << 0)) != 0, Left: (e & (1 << 6)) != 0, Right: (e & (1 << 2)) != 0, Bottom: (e & (1 << 4)) != 0);
            }
            bool vertical = _wmState.MaximizedVertical, horizontal = _wmState.MaximizedHorizontal;
            return new Tiling(Top: vertical, Left: horizontal, Right: horizontal, Bottom: vertical);
        }
    }

    /// <summary>
    /// The invisible border the app draws around its decorations (shadow, resize handles), as
    /// _GTK_FRAME_EXTENTS so the WM places and snaps the visible part. Tiled edges get none.
    /// </summary>
    public void SetClientInset(Pixels inset)
    {
        uint dp = (uint)Math.Max(0f, inset.Value * ScaleFactor);
        Tiling tiling = CurrentTiling;
        (uint Left, uint Right, uint Top, uint Bottom) extents = (tiling.Left ? 0 : dp, tiling.Right ? 0 : dp, tiling.Top ? 0 : dp, tiling.Bottom ? 0 : dp);
        if (_hasFrameExtents && extents == _frameExtents)
        {
            return;
        }
        _frameExtents = extents;
        _hasFrameExtents = true;
        _platform.SetProperty32(XWindow, _platform.Atoms.GtkFrameExtents, Xlib.XA_CARDINAL, [extents.Left, extents.Right, extents.Top, extents.Bottom]);
        Xlib.XFlush(_platform.Display);
    }

    private void ReadEdgeConstraints()
    {
        nuint[] values = _platform.GetProperty32(XWindow, _platform.Atoms.GtkEdgeConstraints, Xlib.XA_CARDINAL);
        if (values.Length > 0)
        {
            _edgeConstraints = (uint)values[0];
            Callbacks.Moved?.Invoke();
        }
    }

    /// <summary>
    /// _NET_WM_ICON: width, height, then non-premultiplied ARGB pixels, each in a C long. Uses the
    /// image's first frame.
    /// </summary>
    internal void SetIcon(RenderImage icon)
    {
        if (icon.FrameCount == 0 || icon.Bytes(0) is not { } bgra)
        {
            return;
        }
        Size<DevicePixels> size = icon.Size(0);
        _platform.SetProperty32(XWindow, _platform.Atoms.NetWmIcon, Xlib.XA_CARDINAL, IconProperty(size.Width.Value, size.Height.Value, bgra));
    }

    internal static nuint[] IconProperty(int width, int height, ReadOnlySpan<byte> premultipliedBgra)
    {
        var data = new nuint[2 + (width * height)];
        data[0] = (nuint)width;
        data[1] = (nuint)height;
        for (int i = 0; i < width * height; i++)
        {
            uint b = premultipliedBgra[(i * 4) + 0], g = premultipliedBgra[(i * 4) + 1], r = premultipliedBgra[(i * 4) + 2], a = premultipliedBgra[(i * 4) + 3];
            if (a is not 0 and not 255)
            {
                b = Math.Min(255u, ((b * 255) + (a / 2)) / a);
                g = Math.Min(255u, ((g * 255) + (a / 2)) / a);
                r = Math.Min(255u, ((r * 255) + (a / 2)) / a);
            }
            data[2 + i] = (a << 24) | (r << 16) | (g << 8) | b;
        }
        return data;
    }

    /// <summary>Sets the ICCCM urgency hint unless the window is active; focusing the window clears it (as in Rust).</summary>
    public void RequestAttention()
    {
        if (!IsActive)
        {
            SetUrgency(true);
        }
    }

    internal bool IsUrgent => _urgent;

    /// <summary>The button held since a press this window received (tests wait for the press before starting a move).</summary>
    internal MouseButton? PressedButton => _pressedButton;

    private void SetUrgency(bool urgent)
    {
        nint display = _platform.Display;
        // SAFETY: XGetWMHints returns a copy we free with XFree, or null when the window has none.
        XWMHints* existing = Xlib.XGetWMHints(display, XWindow);
        XWMHints hints = existing != null ? *existing : default;
        if (existing != null)
        {
            Xlib.XFree((nint)existing);
        }
        bool isSet = (hints.Flags & XWMHints.XUrgencyHint) != 0;
        // Clearing an unset flag would create WM_HINTS on windows that never asked for attention.
        if (urgent == isSet)
        {
            _urgent = urgent;
            return;
        }
        hints.Flags = urgent ? hints.Flags | XWMHints.XUrgencyHint : hints.Flags & ~XWMHints.XUrgencyHint;
        // SAFETY: hints is a stack struct Xlib copies into WM_HINTS.
        Xlib.XSetWMHints(display, XWindow, &hints);
        Xlib.XFlush(display);
        _urgent = urgent;
    }

    /// <summary>The frame interval of the monitor this window is on.</summary>
    internal TimeSpan RefreshInterval => _refreshInterval ??= _platform.RefreshIntervalAt(
        (int)MathF.Round(_bounds.Origin.X.Value * ScaleFactor), (int)MathF.Round(_bounds.Origin.Y.Value * ScaleFactor), _deviceWidth, _deviceHeight);

    internal void InvalidateRefreshInterval() => _refreshInterval = null;

    // ---- Frames --------------------------------------------------------------------------------

    public void RequestFrame() => _frameRequested = true;

    // Set when the renderer's atlas was replaced: the next frame request renders cached views again.
    private bool _forceRender;

    /// <summary>A zenity/kdialog message box; null (GPUI draws the prompt in the window) when neither is installed.</summary>
    public Task<int>? Prompt(PromptLevel level, string message, string? detail, IReadOnlyList<PromptButton> answers) =>
        LinuxFileDialogs.FindTool() is { } tool ? LinuxFileDialogs.Prompt(tool, level, message, detail, answers) : null;

    /// <summary>Called by the event loop: asks GPUI for a frame if one was requested.</summary>
    internal bool PresentIfRequested()
    {
        if (!_frameRequested || !_mapped || _disposed)
        {
            return false;
        }
        _frameRequested = false;
        // A pending forced render (after a device recovery) goes with the next frame request, as in Rust.
        bool force = _forceRender;
        _forceRender = false;
        Callbacks.RequestFrame?.Invoke(new RequestFrameOptions { ForceRender = force });
        return _frameRequested;
    }

    public void Draw(Scene scene)
    {
        if (_disposed)
        {
            return;
        }
        if (_vulkan is { } vulkan)
        {
            if (vulkan.TryDraw(scene, _deviceWidth, _deviceHeight, out bool repaint))
            {
                if (repaint)
                {
                    // The device was recreated with a new atlas: render everything again with it (cached views too,
                    // whose replayed sprites point at the old atlas).
                    _forceRender = true;
                    RequestFrame();
                    return;
                }
                FrameCount++;
                return;
            }
            // This scene's sprites live in the Vulkan atlas: render again next frame with the software atlas.
            _vulkan = null;
            vulkan.Dispose();
            _forceRender = true;
            RequestFrame();
            return;
        }
        if (_framebuffer.Width != _deviceWidth || _framebuffer.Height != _deviceHeight)
        {
            _framebuffer.Resize(_deviceWidth, _deviceHeight);
        }
        _renderer.Draw(scene, _framebuffer);
        _surface.Present(_framebuffer);
        FrameCount++;
    }

    /// <summary>Frames presented so far (diagnostics).</summary>
    internal int FrameCount { get; private set; }

    /// <summary>Renders <paramref name="scene"/> with the software renderer offscreen (Rust's <c>render_to_image</c>).</summary>
    public BgraImage RenderToImage(Scene scene) => _vulkan is not null
        ? throw new NotSupportedException("render_to_image needs the software renderer (the scene's sprites live in the Vulkan atlas)")
        : _renderer.RenderToImage(scene, new Size<DevicePixels>(_deviceWidth, _deviceHeight));

    internal void OnShmCompletion() => _surface.OnCompletion();

    // ---- Text input ----------------------------------------------------------------------------

    public void SetInputHandler(IPlatformInputHandler? handler) => _inputHandler = handler;

    internal IPlatformInputHandler? InputHandler => _inputHandler;

    private enum PendingImeKind : byte
    {
        SetMarkedText,
        Done,
    }

    private readonly record struct PendingIme(PendingImeKind Kind, string Text, int Caret);

    // Preedit callbacks run inside Xlib (XFilterEvent). They only record; FlushPendingIme applies
    // the changes from the event loop, outside the callback.
    internal void OnPreeditStart()
    {
        _preedit = "";
        _composing = true;
    }

    internal void OnPreeditDraw(int caret, int changeFirst, int changeLength, string? text)
    {
        int first = Math.Clamp(changeFirst, 0, _preedit.Length);
        int length = Math.Clamp(changeLength, 0, _preedit.Length - first);
        _preedit = _preedit.Remove(first, length).Insert(first, text ?? "");
        _composing = _preedit.Length > 0;
        _pendingIme.Add(new PendingIme(PendingImeKind.SetMarkedText, _preedit, Math.Clamp(caret, 0, _preedit.Length)));
        _platform.QueueImeFlush(this);
    }

    internal void OnPreeditDone()
    {
        _composing = false;
        _pendingIme.Add(new PendingIme(PendingImeKind.Done, "", 0));
        _platform.QueueImeFlush(this);
    }

    internal void FlushPendingIme()
    {
        if (_pendingIme.Count == 0)
        {
            return;
        }
        PendingIme[] pending = [.. _pendingIme];
        _pendingIme.Clear();
        if (IsBlocked || _inputHandler is not { } handler)
        {
            return;
        }
        foreach (PendingIme ime in pending)
        {
            switch (ime.Kind)
            {
                case PendingImeKind.SetMarkedText:
                    ApplyPreedit(handler, ime.Text, ime.Caret);
                    UpdateImeSpot(handler);
                    break;
                case PendingImeKind.Done:
                    break;
            }
        }
    }

    /// <summary>
    /// Shows the preedit as marked text (Rust's <c>xim_handle_preedit</c>). An empty preedit only empties marked text
    /// (Rust's <c>ImeInput::ClearMarkedText</c>): input methods such as fcitx5 answer the reset a pointer press causes
    /// with an empty preedit, which can arrive after the click made a selection; replacing that would delete it.
    /// </summary>
    internal static void ApplyPreedit(IPlatformInputHandler handler, string text, int caret)
    {
        if (text.Length == 0)
        {
            if (handler.MarkedTextRange() is not null)
            {
                handler.ReplaceAndMarkTextInRange(null, "", null);
            }
            return;
        }
        handler.ReplaceAndMarkTextInRange(null, text, new Range(caret, caret));
    }

    /// <summary>Moves the input method's candidate window under the selection, as the Rust backend does.</summary>
    private void UpdateImeSpot(IPlatformInputHandler handler)
    {
        if (Ic is null || handler.SelectedTextRange() is not { } selection || handler.BoundsForRange(selection.Range) is not { } bounds)
        {
            return;
        }
        float s = ScaleFactor;
        Ic.SetSpotLocation((int)((bounds.Origin.X.Value + bounds.Size.Width.Value) * s), (int)((bounds.Origin.Y.Value + bounds.Size.Height.Value) * s));
        LastImeSpot = bounds;
    }

    /// <summary>Diagnostics for tests: the last caret bounds sent to the input method.</summary>
    internal Bounds<Pixels>? LastImeSpot { get; private set; }

    /// <summary>Text the input method committed (not a plain key press).</summary>
    private void CommitText(string text)
    {
        _composing = false;
        _preedit = "";
        if (_inputHandler is { } handler)
        {
            handler.ReplaceTextInRange(null, text);
            return;
        }
        // No text input handler: deliver the text as a key so plain KeyDown listeners still see it.
        Dispatch(new KeyDownEvent(new Keystroke(Modifiers, text, text)));
    }

    private void ResetIme()
    {
        if (Ic is null || !_composing)
        {
            return;
        }
        Ic.Reset();
        _composing = false;
        _preedit = "";
        _inputHandler?.UnmarkText();
    }

    // ---- Events --------------------------------------------------------------------------------

    internal void HandleEvent(ref XEvent evt)
    {
        switch (evt.Type)
        {
            case Xlib.Expose:
                if (evt.ExposeCount == 0 && !_surface.Represent())
                {
                    _frameRequested = true;
                }
                break;
            case Xlib.ConfigureNotify:
                HandleConfigure(evt);
                break;
            case Xlib.MapNotify:
                _mapped = true;
                _frameRequested = true;
                if (_focusOnMap)
                {
                    _focusOnMap = false;
                    Xlib.XSetInputFocus(_platform.Display, XWindow, Xlib.RevertToParent, Xlib.CurrentTime);
                }
                UpdateVisibility();
                break;
            case Xlib.UnmapNotify:
                _mapped = false;
                UpdateVisibility();
                break;
            case Xlib.VisibilityNotify:
                _lastVisibility = evt.VisibilityState;
                UpdateVisibility();
                break;
            case Xlib.PropertyNotify:
                if (evt.PropertyAtom == _platform.Atoms.NetWmState)
                {
                    ReadWmState();
                }
                else if (evt.PropertyAtom == _platform.Atoms.GtkEdgeConstraints)
                {
                    ReadEdgeConstraints();
                }
                break;
            case Xlib.FocusIn:
                if (evt.FocusDetail != Xlib.NotifyPointer)
                {
                    IsActive = true;
                    _a11y?.SetWindowActive(true);
                    _platform.FocusedWindow = this;
                    // The urgency hint has no withdrawal signal of its own: focus is the conventional one.
                    if (_urgent)
                    {
                        SetUrgency(false);
                    }
                    Ic?.Focus();
                    Callbacks.ActiveStatusChange?.Invoke(true);
                }
                break;
            case Xlib.FocusOut:
                if (evt.FocusDetail != Xlib.NotifyPointer)
                {
                    IsActive = false;
                    _a11y?.SetWindowActive(false);
                    if (_platform.FocusedWindow == this)
                    {
                        _platform.FocusedWindow = null;
                    }
                    Array.Clear(_pressedKeys);
                    _platform.XInput2?.ResetScrollPositions();
                    _platform.RestoreCursorAfterHide();
                    if (_composing)
                    {
                        Ic?.Reset();
                        _composing = false;
                        _preedit = "";
                    }
                    // Composition can't continue unfocused: drop uncommitted marked text (Rust's DeleteText).
                    if (_inputHandler is { } focusHandler && focusHandler.MarkedTextRange() is { } marked)
                    {
                        focusHandler.ReplaceTextInRange(marked, "");
                    }
                    Ic?.Unfocus();
                    Callbacks.ActiveStatusChange?.Invoke(false);
                }
                break;
            case Xlib.EnterNotify when evt.CrossingMode == Xlib.NotifyNormal:
                SetHovered(true);
                break;
            case Xlib.LeaveNotify when evt.CrossingMode == Xlib.NotifyNormal:
            {
                float s = ScaleFactor;
                Modifiers = X11Keys.FromState(evt.CrossingState);
                if (!IsBlocked)
                {
                    Dispatch(new MouseExitEvent(new Point<Pixels>(evt.X / s, evt.Y / s), _pressedButton, Modifiers));
                }
                SetHovered(false);
                break;
            }
            case Xlib.MotionNotify:
            {
                float s = ScaleFactor;
                _platform.RestoreCursorAfterHide();
                MousePosition = new Point<Pixels>(evt.X / s, evt.Y / s);
                Modifiers = X11Keys.FromState(evt.State);
                if (!IsBlocked)
                {
                    Dispatch(new MouseMoveEvent(MousePosition, PressedButtonFromState(evt.State), Modifiers));
                }
                break;
            }
            case Xlib.ButtonPress:
            case Xlib.ButtonRelease:
            {
                float s = ScaleFactor;
                HandleButton((int)evt.Detail, evt.Type == Xlib.ButtonPress, new Point<Pixels>(evt.X / s, evt.Y / s),
                    X11Keys.FromState(evt.State), (long)evt.Time, emulatedScroll: false);
                break;
            }
            case Xlib.KeyPress:
                HandleKeyPress(ref evt);
                break;
            case Xlib.KeyRelease:
                HandleKeyRelease(ref evt);
                break;
            case Xlib.ClientMessage:
                HandleClientMessage(evt);
                break;
            case Xlib.SelectionNotify when evt.NotifySelection == _platform.Atoms.XdndSelection:
                HandleXdndData(evt);
                break;
            default:
                break;
        }
    }

    private void SetHovered(bool hovered)
    {
        IsHovered = hovered;
        _platform.HoveredWindow = hovered ? this : _platform.HoveredWindow == this ? null : _platform.HoveredWindow;
        if (!hovered)
        {
            _platform.RestoreCursorAfterHide();
        }
        Callbacks.HoverStatusChange?.Invoke(hovered);
    }

    private void HandleConfigure(in XEvent evt)
    {
        float s = ScaleFactor;
        int x = evt.ConfigureX, y = evt.ConfigureY;
        if (evt.SendEvent == 0)
        {
            // Real ConfigureNotify coordinates are relative to the parent (the WM's frame, if it
            // reparents); synthetic ones (ICCCM 4.1.5) are already root-relative.
            int rootX, rootY;
            nuint child;
            // SAFETY: stack out-parameters.
            if (Xlib.XTranslateCoordinates(_platform.Display, XWindow, _platform.Root, 0, 0, &rootX, &rootY, &child) != 0)
            {
                x = rootX;
                y = rootY;
            }
        }
        bool resized = evt.ConfigureWidth != _deviceWidth || evt.ConfigureHeight != _deviceHeight;
        var origin = new Point<Pixels>(x / s, y / s);
        bool moved = origin != _bounds.Origin;
        _deviceWidth = Math.Max(1, evt.ConfigureWidth);
        _deviceHeight = Math.Max(1, evt.ConfigureHeight);
        _bounds = new Bounds<Pixels>(origin, new Size<Pixels>(_deviceWidth / s, _deviceHeight / s));
        A11yUpdateWindowBounds();
        if (!_wmState.Fullscreen && !IsMaximized && !_stateChangePending)
        {
            _restoreBounds = _bounds;
        }
        if (moved || resized)
        {
            _refreshInterval = null;
        }
        if (_pendingSync is { } sync && _syncCounter != 0)
        {
            // Tell the WM we've handled the configure it asked for (Rust does it here too).
            _pendingSync = null;
            XSync.XSyncSetCounter(_platform.Display, _syncCounter, sync);
            Xlib.XFlush(_platform.Display);
        }
        if (resized)
        {
            Callbacks.Resize?.Invoke(_bounds.Size, s);
        }
        else if (moved)
        {
            Callbacks.Moved?.Invoke();
        }
    }

    private void ReadWmState()
    {
        X11Atoms atoms = _platform.Atoms;
        bool wasFullscreen = _wmState.Fullscreen, wasMaximized = IsMaximized;
        var state = new WmState();
        foreach (nuint atom in _platform.GetProperty32(XWindow, atoms.NetWmState, Xlib.XA_ATOM))
        {
            if (atom == atoms.NetWmStateFullscreen) state.Fullscreen = true;
            else if (atom == atoms.NetWmStateMaximizedVert) state.MaximizedVertical = true;
            else if (atom == atoms.NetWmStateMaximizedHorz) state.MaximizedHorizontal = true;
            else if (atom == atoms.NetWmStateHidden) state.Hidden = true;
            else if (atom == atoms.NetWmStateFocused) state.Focused = true;
        }
        _wmState = state;
        _stateChangePending = false;
        UpdateVisibility();
        if (!state.Fullscreen && !IsMaximized)
        {
            _restoreBounds = _bounds;
        }
        if (state.Fullscreen != wasFullscreen)
        {
            Callbacks.Resize?.Invoke(_bounds.Size, ScaleFactor);
        }
        else if (IsMaximized != wasMaximized)
        {
            // Maximizing without a geometry change sends no ConfigureNotify: report it as a move.
            Callbacks.Moved?.Invoke();
        }
    }

    private struct WmState
    {
        public bool Fullscreen;
        public bool MaximizedVertical;
        public bool MaximizedHorizontal;
        public bool Hidden;
        public bool Focused;
    }

    private void HandleClientMessage(in XEvent evt)
    {
        X11Atoms atoms = _platform.Atoms;
        if (evt.MessageType == atoms.WmProtocols && (nuint)evt.Data0 == atoms.NetWmSyncRequest)
        {
            // data.l[2] is the low word, data.l[3] the high word of the value to set after the resize.
            _pendingSync = new XSyncValue((int)evt.Data3, (uint)evt.Data2);
            return;
        }
        if (evt.MessageType == atoms.WmProtocols && (nuint)evt.Data0 == atoms.WmDeleteWindow)
        {
            if (Callbacks.ShouldClose?.Invoke() ?? true)
            {
                Close();
            }
            return;
        }
        if (evt.MessageType == atoms.XdndEnter)
        {
            HandleXdndEnter(evt);
        }
        else if (evt.MessageType == atoms.XdndPosition)
        {
            HandleXdndPosition(evt);
        }
        else if (evt.MessageType == atoms.XdndLeave)
        {
            Point<Pixels> position = _xdnd.Position;
            IReadOnlyList<string> paths = _xdnd.Paths ?? [];
            _xdnd = default;
            Dispatch(new FileDropEvent(position, paths, FileDropPhase.Pending));
            Dispatch(new FileDropEvent(position, paths, FileDropPhase.Exited));
        }
        else if (evt.MessageType == atoms.XdndDrop)
        {
            nuint source = _xdnd.Source;
            bool accepted = _xdnd.Paths is { Count: > 0 };
            _platform.SendClientMessage(source, source, atoms.XdndFinished, 0, (nint)XWindow, accepted ? 1 : 0,
                accepted ? (nint)atoms.XdndActionCopy : 0);
            Point<Pixels> position = _xdnd.Position;
            IReadOnlyList<string> paths = _xdnd.Paths ?? [];
            _xdnd = default;
            Dispatch(new FileDropEvent(position, paths, FileDropPhase.Submit));
        }
    }

    /// <summary>Closes child dialogs first, then this window (as the Rust backend does).</summary>
    private void Close()
    {
        foreach (X11Window child in _children.ToArray())
        {
            child.Close();
        }
        Callbacks.Close?.Invoke();
    }

    // ---- XDND ----------------------------------------------------------------------------------

    private struct Xdnd
    {
        public nuint Source;
        public nuint Type;
        public bool Requested;
        public Point<Pixels> Position;
        public IReadOnlyList<string>? Paths;
    }

    private void HandleXdndEnter(in XEvent evt)
    {
        X11Atoms atoms = _platform.Atoms;
        _xdnd = new Xdnd { Source = (nuint)evt.Data0 };
        // Data1 bit 0: more than three types, listed in XdndTypeList on the source.
        List<nuint> types = (evt.Data1 & 1) != 0
            ? [.. _platform.GetProperty32(_xdnd.Source, atoms.XdndTypeList, Xlib.XA_ATOM)]
            : [(nuint)evt.Data2, (nuint)evt.Data3, (nuint)evt.Data4];
        _xdnd.Type = types.Contains(atoms.TextUriList) ? atoms.TextUriList : 0;
    }

    private void HandleXdndPosition(in XEvent evt)
    {
        X11Atoms atoms = _platform.Atoms;
        if (_xdnd.Source == 0)
        {
            _xdnd.Source = (nuint)evt.Data0;
        }
        // Data2 is the pointer's root position packed as (x << 16) | y.
        int rootX = (int)((evt.Data2 >> 16) & 0xFFFF), rootY = (int)(evt.Data2 & 0xFFFF);
        int x, y;
        nuint child;
        // SAFETY: stack out-parameters.
        Xlib.XTranslateCoordinates(_platform.Display, _platform.Root, XWindow, rootX, rootY, &x, &y, &child);
        float s = ScaleFactor;
        _xdnd.Position = new Point<Pixels>(x / s, y / s);
        if (!_xdnd.Requested && _xdnd.Type != 0)
        {
            _xdnd.Requested = true;
            Xlib.XConvertSelection(_platform.Display, atoms.XdndSelection, _xdnd.Type, atoms.XdndData, XWindow, (nuint)evt.Data3);
        }
        bool accept = _xdnd.Type != 0;
        // XdndStatus: accept (bit 0), no empty rectangle, copy action.
        _platform.SendClientMessage(_xdnd.Source, _xdnd.Source, atoms.XdndStatus, 0, (nint)XWindow, accept ? 1 : 0, 0, 0,
            accept ? (nint)atoms.XdndActionCopy : 0);
        Dispatch(new FileDropEvent(_xdnd.Position, _xdnd.Paths ?? [], FileDropPhase.Pending));
    }

    private void HandleXdndData(in XEvent evt)
    {
        if (evt.NotifyProperty == 0)
        {
            return;
        }
        byte[]? data = _platform.GetProperty(XWindow, evt.NotifyProperty, Xlib.AnyPropertyType, true, out _, out _);
        if (data is null)
        {
            return;
        }
        var paths = new List<string>();
        foreach (string line in Encoding.UTF8.GetString(data).Split('\n'))
        {
            string uri = line.TrimEnd('\r', '\0');
            if (uri.Length == 0 || uri.StartsWith('#'))
            {
                continue;
            }
            if (Uri.TryCreate(uri, UriKind.Absolute, out Uri? parsed) && parsed.IsFile)
            {
                paths.Add(parsed.LocalPath);
            }
        }
        _xdnd.Paths = paths;
        Dispatch(new FileDropEvent(_xdnd.Position, paths, FileDropPhase.Entered));
    }

    // ---- Pointer -------------------------------------------------------------------------------

    internal void HandleXIMotion(XIDeviceEvent* evt, System.Numerics.Vector2? scroll)
    {
        float s = ScaleFactor;
        _platform.RestoreCursorAfterHide();
        var position = new Point<Pixels>((float)(evt->EventX / s), (float)(evt->EventY / s));
        Modifiers = X11Keys.FromState((uint)evt->ModsEffective);
        if (IsBlocked)
        {
            return;
        }
        // Valuators 0 and 1 are the pointer position; scroll-only events don't move it.
        if (evt->ValuatorsMaskLength > 0 && (evt->ValuatorsMask[0] & 3) != 0)
        {
            MousePosition = position;
            MouseButton? pressed = evt->ButtonsMaskLength > 0 ? PressedButtonFromMask(evt->ButtonsMask[0]) : null;
            Dispatch(new MouseMoveEvent(position, pressed, Modifiers));
        }
        if (scroll is { } delta)
        {
            DispatchScroll(position, delta);
        }
    }

    /// <summary>A pinch gesture step at device position (<paramref name="x"/>, <paramref name="y"/>).</summary>
    internal void HandlePinch(double x, double y, float delta, Modifiers modifiers, TouchPhase phase)
    {
        float s = ScaleFactor;
        var position = new Point<Pixels>((float)(x / s), (float)(y / s));
        Modifiers = modifiers;
        if (IsBlocked)
        {
            return;
        }
        MousePosition = position;
        Dispatch(new PinchEvent(position, delta, modifiers, phase));
    }

    internal void HandleXIButton(XIDeviceEvent* evt, bool pressed, bool sourceHasSmoothScrolling)
    {
        float s = ScaleFactor;
        var position = new Point<Pixels>((float)(evt->EventX / s), (float)(evt->EventY / s));
        // Emulated wheel buttons accompany smooth-scroll motion events, which already scrolled.
        bool emulated = (evt->Flags & XInput2.XIPointerEmulated) != 0 && sourceHasSmoothScrolling;
        HandleButton(evt->Detail, pressed, position, X11Keys.FromState((uint)evt->ModsEffective), (long)evt->Time, emulated);
    }

    internal void HandleXICrossing(XIEnterEvent* evt, bool entered)
    {
        if (entered)
        {
            _platform.RestoreCursorAfterHide();
            SetHovered(true);
            return;
        }
        float s = ScaleFactor;
        Modifiers = X11Keys.FromState((uint)evt->ModsEffective);
        var position = new Point<Pixels>((float)(evt->EventX / s), (float)(evt->EventY / s));
        MouseButton? pressed = evt->ButtonsMaskLength > 0 ? PressedButtonFromMask(evt->ButtonsMask[0]) : null;
        if (!IsBlocked)
        {
            Dispatch(new MouseExitEvent(position, pressed, Modifiers));
        }
        SetHovered(false);
    }

    private static MouseButton? PressedButtonFromMask(byte mask) =>
        (mask & 2) != 0 ? MouseButton.Left : (mask & 4) != 0 ? MouseButton.Middle : (mask & 8) != 0 ? MouseButton.Right : null;

    private static MouseButton? PressedButtonFromState(uint state) =>
        (state & Xlib.Button1Mask) != 0 ? MouseButton.Left : (state & Xlib.Button2Mask) != 0 ? MouseButton.Middle
        : (state & Xlib.Button3Mask) != 0 ? MouseButton.Right : null;

    private void HandleButton(int detail, bool pressed, Point<Pixels> position, Modifiers modifiers, long time, bool emulatedScroll)
    {
        MousePosition = position;
        Modifiers = modifiers;
        if (IsBlocked)
        {
            return;
        }
        if (pressed && _composing)
        {
            // Clicking elsewhere ends composition, as in the Rust backend.
            ResetIme();
        }
        switch (detail)
        {
            // Buttons 4–7 are the scroll wheel; only presses carry meaning.
            case 4 or 5 or 6 or 7:
                if (pressed && !emulatedScroll)
                {
                    float lines = X11XInput2.ScrollLines;
                    float dx = detail == 6 ? lines : detail == 7 ? -lines : 0;
                    float dy = detail == 4 ? lines : detail == 5 ? -lines : 0;
                    DispatchScroll(position, new System.Numerics.Vector2(dx, dy));
                }
                return;
            default:
                break;
        }
        MouseButton? mapped = detail switch
        {
            1 => MouseButton.Left,
            2 => MouseButton.Middle,
            3 => MouseButton.Right,
            8 => MouseButton.Back,
            9 => MouseButton.Forward,
            _ => null,
        };
        if (mapped is not { } button)
        {
            return;
        }
        if (pressed)
        {
            int count = _lastClick.Button == button && time - _lastClick.Time < DoubleClickMilliseconds
                && MathF.Abs((position.X - _lastClick.Position.X).Value) <= DoubleClickDistance
                && MathF.Abs((position.Y - _lastClick.Position.Y).Value) <= DoubleClickDistance
                ? _lastClick.Count + 1
                : 1;
            _lastClick = (time, button, position, count);
            _pressedButton = button;
            Dispatch(new MouseDownEvent(button, position, modifiers, count));
        }
        else
        {
            _pressedButton = null;
            Dispatch(new MouseUpEvent(button, position, modifiers, _lastClick.Count));
        }
    }

    private void DispatchScroll(Point<Pixels> position, System.Numerics.Vector2 delta)
    {
        // Shift turns vertical scrolling horizontal, as in the Rust backend.
        if (Modifiers.Has(Modifiers.Shift))
        {
            delta = new System.Numerics.Vector2(delta.Y, 0);
        }
        Dispatch(new ScrollWheelEvent(position, ScrollDelta.FromLines(delta.X, delta.Y), Modifiers));
    }

    // ---- Keyboard ------------------------------------------------------------------------------

    private void CreateInputContext(X11InputMethod? method)
    {
        _inputContext = method?.CreateContext(XWindow, this);
        if (_inputContext is { FilterEvents: not 0 } context)
        {
            Xlib.XSelectInput(_platform.Display, XWindow, _eventMask | context.FilterEvents);
        }
    }

    /// <summary>
    /// The platform replaced an input method whose server went away: the composition it held is gone (as on focus
    /// loss, uncommitted marked text is dropped), and keys go through a context of <paramref name="method"/>.
    /// </summary>
    internal void ReplaceInputContext(X11InputMethod? method)
    {
        _inputContext?.Dispose();
        _inputContext = null;
        _composing = false;
        _preedit = "";
        if (_inputHandler is { } handler && handler.MarkedTextRange() is { } marked)
        {
            handler.ReplaceTextInRange(marked, "");
        }
        CreateInputContext(method);
        if (IsActive)
        {
            Ic?.Focus();
        }
    }

    private void HandleKeyPress(ref XEvent evt)
    {
        Modifiers = X11Keys.FromState(evt.State);
        byte* buffer = stackalloc byte[64];
        nuint keysym = 0;
        int length;
        int status = Xlib.XLookupBoth;
        string text;
        fixed (XEvent* p = &evt)
        {
            if (Ic is { } ic)
            {
                // SAFETY: Xutf8LookupString writes at most 64 bytes; on overflow it reports the size
                // needed and we retry with a heap buffer of that size.
                length = Xlib.Xutf8LookupString(ic.Handle, p, buffer, 64, &keysym, &status);
                if (status == Xlib.XBufferOverflow)
                {
                    byte[] large = new byte[length];
                    fixed (byte* l = large)
                    {
                        length = Xlib.Xutf8LookupString(ic.Handle, p, l, large.Length, &keysym, &status);
                        text = Encoding.UTF8.GetString(l, Math.Max(0, length));
                    }
                }
                else
                {
                    text = Encoding.UTF8.GetString(buffer, Math.Max(0, length));
                }
            }
            else
            {
                // SAFETY: XLookupString writes at most 64 Latin-1 bytes into the stack buffer.
                length = Xlib.XLookupString(p, buffer, 64, &keysym, 0);
                text = Encoding.Latin1.GetString(buffer, Math.Max(0, length));
            }
        }
        if (IsBlocked)
        {
            return;
        }
        uint keycode = evt.Detail;
        if (status == Xlib.XLookupNone)
        {
            return;
        }
        if (status == Xlib.XLookupChars || (keysym == 0 && text.Length > 0))
        {
            // A commit from the input method (composed text, or an IM server's result).
            CommitText(text);
            return;
        }
        if (X11Keys.IsModifierKey(keysym))
        {
            UpdateModifiers(keysym, evt.State, pressed: true);
            return;
        }
        bool held = keycode < _pressedKeys.Length && _pressedKeys[keycode];
        if (keycode < _pressedKeys.Length)
        {
            _pressedKeys[keycode] = true;
        }
        Keystroke keystroke = X11Keys.Keystroke(keysym, status == Xlib.XLookupKeySym ? "" : text, keycode, Modifiers);
        HandleInput(new KeyDownEvent(keystroke, held));
    }

    private void HandleKeyRelease(ref XEvent evt)
    {
        Modifiers = X11Keys.FromState(evt.State);
        byte* buffer = stackalloc byte[64];
        nuint keysym;
        int length;
        fixed (XEvent* p = &evt)
        {
            // SAFETY: XLookupString writes at most 64 bytes into the stack buffer.
            length = Xlib.XLookupString(p, buffer, 64, &keysym, 0);
        }
        uint keycode = evt.Detail;
        if (keycode < _pressedKeys.Length)
        {
            _pressedKeys[keycode] = false;
        }
        if (IsBlocked)
        {
            return;
        }
        if (X11Keys.IsModifierKey(keysym))
        {
            UpdateModifiers(keysym, evt.State, pressed: false);
            return;
        }
        string text = Encoding.Latin1.GetString(buffer, Math.Max(0, length));
        Dispatch(new KeyUpEvent(X11Keys.Keystroke(keysym, text, keycode, Modifiers)));
    }

    public Capslock Capslock => _platform.Capslock;

    /// <summary>Caps Lock toggled (an XKB state notification): GPUI hears it as a modifiers change, as in Rust.</summary>
    internal void OnCapslockChanged(Capslock capslock)
    {
        if (!IsBlocked)
        {
            Dispatch(new ModifiersChangedEvent(Modifiers, capslock));
        }
    }

    /// <summary>Key events carry the state before the key; apply the key's own modifier.</summary>
    private void UpdateModifiers(nuint keysym, uint stateBefore, bool pressed)
    {
        Modifiers before = X11Keys.FromState(stateBefore);
        Modifiers flag = X11Keys.ModifierOf(keysym);
        Modifiers after = pressed ? before | flag : before & ~flag;
        Modifiers = after;
        if (after != before)
        {
            Dispatch(new ModifiersChangedEvent(after, _platform.Capslock));
        }
    }

    /// <summary>Dispatches a key and, if nothing handled it, types its character (like the Rust backend's handle_input).</summary>
    private void HandleInput(KeyDownEvent keyDown)
    {
        DispatchEventResult? result = Callbacks.Input?.Invoke(keyDown);
        if (result is { Propagate: false })
        {
            return;
        }
        // Only shift may be held when typing text.
        if ((keyDown.Keystroke.Modifiers & ~Modifiers.Shift) == 0 && keyDown.Keystroke.KeyChar is { } keyChar && _inputHandler is { } handler)
        {
            handler.ReplaceTextInRange(null, keyChar);
        }
    }

    private void Dispatch(PlatformInput input) => Callbacks.Input?.Invoke(input);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _a11y?.Dispose();
        foreach (X11Window child in _children.ToArray())
        {
            child._parent?._children.Remove(child);
        }
        _parent?._children.Remove(this);
        _platform.ForgetWindow(this);
        _inputContext?.Dispose();
        _vulkan?.Dispose();
        _surface.Dispose();
        if (_syncCounter != 0)
        {
            XSync.XSyncDestroyCounter(_platform.Display, _syncCounter);
        }
        Xlib.XDestroyWindow(_platform.Display, XWindow);
        if (_colormap != 0)
        {
            Xlib.XFreeColormap(_platform.Display, _colormap);
        }
        Xlib.XFlush(_platform.Display);
    }
}
