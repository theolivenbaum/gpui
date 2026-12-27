using System.Runtime.Versioning;
using Gpui.Renderer.Software;

namespace Gpui.Platform.Windows;

/// <summary>
/// A Win32 window that presents Direct3D 11 frames (<see cref="Win32D3D11Presenter"/>, through DirectComposition), or
/// software-rendered frames with <c>SetDIBitsToDevice</c> when <c>GPUI_RENDERER=software</c> or Direct3D 11 is unavailable.
/// </summary>
/// <remarks>UNTESTED. TODO(port): IME (IMM32/TSF). Accessibility: a UI Automation provider
/// (<see cref="Accessibility.UiaAdapter"/>), created by <see cref="A11yInit"/> and activated by the first <c>WM_GETOBJECT</c>.</remarks>
[SupportedOSPlatform("windows")]
internal sealed unsafe class Win32Window : IPlatformWindow
{
    private readonly SoftwareRenderer _renderer = new();
    private readonly Framebuffer _framebuffer = new();
    private readonly Queue<Action> _pending = new();
    /// <summary>Null when the window draws with the software renderer.</summary>
    private Win32D3D11Presenter? _d3d11;
    // Set when the renderer's atlas was replaced: the next frame request renders cached views again.
    private bool _forceRender;
    private Bounds<Pixels> _bounds;
    private float _scale;
    private bool _frameRequested = true;
    private bool _trackingMouse;
    private bool _disposed;
    private MouseButton? _pressed;
    private (long Time, MouseButton Button, int Count) _lastClick;
    private CursorStyle _cursor = CursorStyle.Arrow;

    private readonly bool _isMovable;
    /// <summary>The app draws the titlebar and caption buttons (<see cref="WindowDecorations.Client"/>).</summary>
    private readonly bool _clientDecorations;
    /// <summary>The caption button (HT code) the left button went down on, until it is released.</summary>
    private int _ncPressed;

    public Win32Window(Win32Platform platform, WindowParams options)
    {
        _bounds = options.Bounds;
        _isMovable = options.Options.IsMovable;
        _clientDecorations = options.Options.WindowDecorations == WindowDecorations.Client;
        uint dpi = User32.GetDpiForSystem();
        _scale = dpi / 96f;
        var rect = new RECT
        {
            Left = (int)(_bounds.Left.Value * _scale),
            Top = (int)(_bounds.Top.Value * _scale),
            Right = (int)(_bounds.Right.Value * _scale),
            Bottom = (int)(_bounds.Bottom.Value * _scale),
        };
        // A window presented through DirectComposition has no redirection surface (Rust's WS_EX_NOREDIRECTIONBITMAP).
        Renderer.D3D11.D3D11Session? session = Win32D3D11Presenter.Session();
        uint exStyle = session is { UsesDirectComposition: true } ? Win32D3D11Presenter.WsExNoRedirectionBitmap : 0;
        User32.AdjustWindowRectExForDpi(&rect, User32.WS_OVERLAPPEDWINDOW, false, exStyle, dpi);
        Hwnd = User32.CreateWindowEx(exStyle, Win32Platform.WindowClassName, options.Options.Titlebar?.Title ?? "", User32.WS_OVERLAPPEDWINDOW,
            rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top, 0, 0, platform.Instance, 0);
        if (Hwnd == 0)
        {
            throw new InvalidOperationException("CreateWindowEx failed.");
        }
        Win32Platform.Register(Hwnd, this);
        _scale = User32.GetDpiForWindow(Hwnd) / 96f;
        if (session is not null)
        {
            _d3d11 = Win32D3D11Presenter.TryCreate(session, Hwnd);
        }
        if (_clientDecorations)
        {
            // WM_NCCALCSIZE ran during CreateWindowEx, before the window was registered: recompute the frame now.
            User32.SetWindowPos(Hwnd, 0, 0, 0, 0, 0, User32.SWP_NOMOVE | User32.SWP_NOSIZE | User32.SWP_NOZORDER | User32.SWP_NOACTIVATE | User32.SWP_FRAMECHANGED);
        }
        FitFrameAroundRequestedBounds();
        UpdateClientSize();
        if (options.Options.Show)
        {
            // WindowBounds.Maximized opens maximized. For a process's first SW_SHOW, Windows uses the show command its
            // launcher supplied instead, and Explorer passes SW_SHOWNORMAL, which would restore the window; the launcher's
            // command doesn't replace SW_SHOWMAXIMIZED (Rust's 18a2ce5).
            User32.ShowWindow(Hwnd, options.Options.WindowBounds?.Kind == WindowBoundsKind.Maximized ? User32.SW_SHOWMAXIMIZED : User32.SW_SHOW);
        }
    }

    internal nint Hwnd { get; }

    public PlatformWindowCallbacks Callbacks { get; } = new();

    public Bounds<Pixels> Bounds => _bounds;

    public WindowBounds WindowBounds => Gpui.WindowBounds.Windowed(_bounds);

    public Size<Pixels> ContentSize => _bounds.Size;

    public float ScaleFactor => _scale;

    public WindowAppearance Appearance => WindowAppearance.Light;

    public Point<Pixels> MousePosition { get; private set; }

    public Modifiers Modifiers => CurrentModifiers();

    public bool IsActive { get; private set; }

    public bool IsHovered { get; private set; }

    public IPlatformAtlas SpriteAtlas => _d3d11?.Atlas ?? _renderer.Atlas;

    /// <summary>
    /// What renders the window (Rust's <c>gpu_specs</c>): the Direct3D adapter, or GPUI's software renderer (software
    /// emulated by definition; Rust has no software renderer to report).
    /// </summary>
    public GpuSpecs? GpuSpecs => _d3d11?.GpuSpecs ?? SoftwareRendererSpecs;

    internal static readonly GpuSpecs SoftwareRendererSpecs = new(true, "GPUI software renderer", "Gpui.Renderer.Software", "");

    /// <summary>The window presents with Direct3D 11 (diagnostics and tests).</summary>
    internal bool UsesD3D11 => _d3d11 is not null;

    /// <summary>
    /// Moves and resizes the window so its client area is exactly the requested bounds. The window was created from
    /// <c>AdjustWindowRectExForDpi</c>, which counts a caption that a client-decorated window removes (its client area
    /// started a caption above the requested top and could come out taller) and uses the system DPI where the window
    /// may have another.
    /// </summary>
    private void FitFrameAroundRequestedBounds()
    {
        RECT window, client;
        var origin = new POINT();
        // SAFETY: stack structs the calls fill in.
        if (!User32.GetWindowRect(Hwnd, &window) || !User32.GetClientRect(Hwnd, &client) || !User32.ClientToScreen(Hwnd, &origin))
        {
            return;
        }
        var requested = new RECT
        {
            Left = (int)(_bounds.Left.Value * _scale),
            Top = (int)(_bounds.Top.Value * _scale),
            Right = (int)(_bounds.Right.Value * _scale),
            Bottom = (int)(_bounds.Bottom.Value * _scale),
        };
        RECT fitted = RECT.AroundClient(requested, window, origin, new POINT { X = client.Right - client.Left, Y = client.Bottom - client.Top });
        if (fitted.Left != window.Left || fitted.Top != window.Top || fitted.Right != window.Right || fitted.Bottom != window.Bottom)
        {
            User32.SetWindowPos(Hwnd, 0, fitted.Left, fitted.Top, fitted.Right - fitted.Left, fitted.Bottom - fitted.Top, User32.SWP_NOZORDER | User32.SWP_NOACTIVATE);
        }
    }

    private void UpdateClientSize()
    {
        RECT client;
        User32.GetClientRect(Hwnd, &client);
        _bounds = _bounds with { Size = new Size<Pixels>((client.Right - client.Left) / _scale, (client.Bottom - client.Top) / _scale) };
    }

    public void SetTitle(string title) => User32.SetWindowText(Hwnd, title);

    public void Activate()
    {
        User32.SetForegroundWindow(Hwnd);
        User32.SetFocus(Hwnd);
    }

    public void Minimize() => User32.ShowWindow(Hwnd, User32.SW_MINIMIZE);

    /// <summary>Maximizes, or restores a maximized window (the maximize/restore caption button).</summary>
    public void Zoom() => User32.ShowWindow(Hwnd, User32.IsZoomed(Hwnd) ? User32.SW_RESTORE : User32.SW_MAXIMIZE);

    public bool IsMaximized => User32.IsZoomed(Hwnd);

    public Decorations Decorations => _clientDecorations ? Decorations.Client(default) : Decorations.Server;

    /// <summary>The invisible resize border kept around a client-decorated window, in device pixels.</summary>
    private (int X, int Y) FrameThickness()
    {
        uint dpi = User32.GetDpiForWindow(Hwnd);
        int padding = User32.GetSystemMetricsForDpi(User32.SM_CXPADDEDBORDER, dpi);
        return (User32.GetSystemMetricsForDpi(User32.SM_CXFRAME, dpi) + padding, User32.GetSystemMetricsForDpi(User32.SM_CYFRAME, dpi) + padding);
    }

    /// <summary>
    /// Non-client messages of a client-decorated window: the titlebar is removed (the client area extends to the top
    /// edge, keeping the side and bottom resize borders), hit testing maps the app's <see cref="WindowControlArea"/>s
    /// to the caption and its buttons (so snap layouts work), and caption button clicks run here, since a press on
    /// HTCLOSE etc. never becomes a client mouse message.
    /// </summary>
    private bool HandleClientDecorations(uint msg, nuint wParam, nint lParam, out nint result)
    {
        result = 0;
        switch (msg)
        {
            case User32.WM_NCCALCSIZE when wParam != 0:
            {
                // SAFETY: with wParam TRUE, lParam points at NCCALCSIZE_PARAMS, whose first member is the proposed client RECT.
                RECT* rect = (RECT*)lParam;
                (int fx, int fy) = FrameThickness();
                rect->Left += fx;
                rect->Right -= fx;
                rect->Bottom -= fy;
                if (User32.IsZoomed(Hwnd))
                {
                    rect->Top += fy; // a maximized window's frame hangs off the screen
                }
                return true;
            }
            case User32.WM_NCHITTEST:
            {
                nint hit = User32.DefWindowProc(Hwnd, msg, wParam, lParam);
                if (hit != User32.HTCLIENT)
                {
                    result = hit;
                    return true;
                }
                var point = new POINT { X = (short)(lParam & 0xFFFF), Y = (short)((lParam >> 16) & 0xFFFF) };
                // SAFETY: point is a stack POINT the call converts in place.
                User32.ScreenToClient(Hwnd, &point);
                if (!User32.IsZoomed(Hwnd) && point.Y < FrameThickness().Y)
                {
                    result = User32.HTTOP;
                    return true;
                }
                // The last frame's control hitboxes; reading them doesn't change app state (Rust's WM_NCHITTEST does the same).
                MousePosition = new Point<Pixels>(point.X / _scale, point.Y / _scale);
                result = Callbacks.HitTestWindowControl?.Invoke() switch
                {
                    WindowControlArea.Drag => (nint)User32.HTCAPTION,
                    WindowControlArea.Min => User32.HTMINBUTTON,
                    WindowControlArea.Max => User32.HTMAXBUTTON,
                    WindowControlArea.Close => User32.HTCLOSE,
                    null => User32.HTCLIENT,
                };
                return true;
            }
            case User32.WM_NCMOUSEMOVE when (int)wParam is User32.HTMINBUTTON or User32.HTMAXBUTTON or User32.HTCLOSE:
            {
                // Hovering a caption button: forward the position so the app draws its hover state.
                var point = new POINT { X = (short)(lParam & 0xFFFF), Y = (short)((lParam >> 16) & 0xFFFF) };
                // SAFETY: as above.
                User32.ScreenToClient(Hwnd, &point);
                MousePosition = new Point<Pixels>(point.X / _scale, point.Y / _scale);
                var tme = new TRACKMOUSEEVENT { cbSize = (uint)sizeof(TRACKMOUSEEVENT), dwFlags = User32.TME_LEAVE | User32.TME_NONCLIENT, hwndTrack = Hwnd };
                User32.TrackMouseEvent(&tme);
                DeferInput(new MouseMoveEvent(MousePosition, null, CurrentModifiers()));
                return true;
            }
            case User32.WM_NCMOUSELEAVE:
                DeferInput(new MouseExitEvent(MousePosition, null, CurrentModifiers()));
                return false;
            case User32.WM_NCLBUTTONDOWN when (int)wParam is User32.HTMINBUTTON or User32.HTMAXBUTTON or User32.HTCLOSE:
                // Swallowed: DefWindowProc would track and draw classic caption buttons.
                _ncPressed = (int)wParam;
                return true;
            case User32.WM_NCLBUTTONUP when _ncPressed != 0:
            {
                int pressed = _ncPressed;
                _ncPressed = 0;
                if ((int)wParam == pressed)
                {
                    switch (pressed)
                    {
                        case User32.HTMINBUTTON:
                            User32.ShowWindow(Hwnd, User32.SW_MINIMIZE);
                            break;
                        case User32.HTMAXBUTTON:
                            Zoom();
                            break;
                        case User32.HTCLOSE:
                            User32.PostMessage(Hwnd, User32.WM_CLOSE, 0, 0);
                            break;
                    }
                }
                return true;
            }
            default:
                return false;
        }
    }

    public void ToggleFullscreen()
    {
        // TODO(port): borderless fullscreen via SetWindowLongPtr + monitor bounds.
    }

    public void Resize(Size<Pixels> size) =>
        User32.SetWindowPos(Hwnd, 0, 0, 0, (int)(size.Width.Value * _scale), (int)(size.Height.Value * _scale), User32.SWP_NOMOVE | User32.SWP_NOZORDER | User32.SWP_NOACTIVATE);

    public void SetCursorStyle(CursorStyle style) => _cursor = style;

    /// <summary>Hands the press to the window manager as a caption drag, unless the window isn't movable (Rust's <c>start_window_move</c>).</summary>
    public void StartWindowMove()
    {
        if (!_isMovable)
        {
            return;
        }
        POINT screen;
        // SAFETY: screen is a stack POINT the call writes; the window is alive.
        if (!User32.GetCursorPos(&screen))
        {
            return;
        }
        User32.ReleaseCapture();
        nint packed = (nint)(((uint)screen.Y << 16) | (ushort)screen.X);
        User32.PostMessage(Hwnd, User32.WM_NCLBUTTONDOWN, User32.HTCAPTION, packed);
    }

    private static nint CursorHandle(CursorStyle style) => User32.LoadCursor(0, style switch
    {
        CursorStyle.Arrow or CursorStyle.ContextualMenu or CursorStyle.None or CursorStyle.DragCopy => 32512,
        CursorStyle.IBeam or CursorStyle.IBeamCursorForVerticalLayout => 32513,
        CursorStyle.Crosshair => 32515,
        CursorStyle.PointingHand or CursorStyle.DragLink => 32649,
        CursorStyle.ClosedHand or CursorStyle.OpenHand => 32646,
        CursorStyle.ResizeLeft or CursorStyle.ResizeRight or CursorStyle.ResizeLeftRight or CursorStyle.ResizeColumn => 32644,
        CursorStyle.ResizeUp or CursorStyle.ResizeDown or CursorStyle.ResizeUpDown or CursorStyle.ResizeRow => 32645,
        CursorStyle.ResizeUpLeftDownRight => 32642,
        CursorStyle.ResizeUpRightDownLeft => 32643,
        CursorStyle.OperationNotAllowed => 32648,
    });

    public void RequestFrame() => _frameRequested = true;

    internal bool PresentIfRequested()
    {
        if (!_frameRequested || _disposed)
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

    private (int Width, int Height) DeviceSize() =>
        (Math.Max(1, (int)MathF.Round(_bounds.Size.Width.Value * _scale)), Math.Max(1, (int)MathF.Round(_bounds.Size.Height.Value * _scale)));

    public void Draw(Scene scene)
    {
        if (_disposed)
        {
            return;
        }
        (int width, int height) = DeviceSize();
        if (_d3d11 is { } d3d11)
        {
            if (d3d11.TryDraw(scene, width, height, out bool repaint))
            {
                if (repaint)
                {
                    // The device was recreated with a new atlas (or is retried): render everything again with it (cached
                    // views too, whose replayed sprites point at the old atlas).
                    _forceRender = true;
                    RequestFrame();
                }
                return;
            }
            // This scene's sprites live in the Direct3D atlas: render again next frame with the software atlas. A window
            // made for DirectComposition has no GDI surface, so software frames may not show (see TODO.md).
            _d3d11 = null;
            d3d11.Dispose();
            _forceRender = true;
            RequestFrame();
            return;
        }
        _framebuffer.Resize(width, height);
        _renderer.Draw(scene, _framebuffer);
        Present();
    }

    /// <summary>Renders <paramref name="scene"/> offscreen at the window's size without presenting it (Rust's <c>render_to_image</c>).</summary>
    public BgraImage RenderToImage(Scene scene)
    {
        (int width, int height) = DeviceSize();
        return _d3d11 is { } d3d11
            ? d3d11.RenderToImage(scene, width, height)
            : _renderer.RenderToImage(scene, new Size<DevicePixels>(width, height));
    }

    private void Present()
    {
        nint hdc = User32.GetDC(Hwnd);
        if (hdc == 0)
        {
            return;
        }
        var info = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)sizeof(BITMAPINFOHEADER),
                biWidth = _framebuffer.Width,
                biHeight = -_framebuffer.Height, // top-down rows
                biPlanes = 1,
                biBitCount = 32,
            },
        };
        fixed (uint* bits = _framebuffer.Pixels)
        {
            // SAFETY: bits covers Width*Height BGRA pixels and is only read during the call.
            Gdi32.SetDIBitsToDevice(hdc, 0, 0, (uint)_framebuffer.Width, (uint)_framebuffer.Height, 0, 0, 0, (uint)_framebuffer.Height, bits, &info, 0);
        }
        User32.ReleaseDC(Hwnd, hdc);
    }

    public void SetInputHandler(IPlatformInputHandler? handler)
    {
    }

    private Accessibility.UiaAdapter? _a11y;

    /// <summary>Like Rust's: the adapter waits for a UI Automation client's <c>WM_GETOBJECT</c> before asking for a tree.</summary>
    public void A11yInit(A11yCallbacks callbacks) => _a11y = new Accessibility.UiaAdapter(Hwnd, callbacks, _clientDecorations, IsActive);

    public void A11yTreeUpdate(A11yTreeUpdate update) => _a11y?.Update(update);

    /// <summary>UI Automation reads bounds on demand (from the client area's screen origin), as AccessKit's adapter does.</summary>
    public void A11yUpdateWindowBounds()
    {
    }

    internal void ApplyPendingEvents()
    {
        // An earlier event (a click on a close button) can close the window: GPUI has removed it by then, so the
        // events recorded after it, such as the mouse leaving, aren't reported (Rust's dcda181).
        while (!_disposed && _pending.TryDequeue(out Action? action))
        {
            action();
        }
    }

    private void Defer(Action action) => _pending.Enqueue(action);

    private void DeferInput(PlatformInput input) => Defer(() => Callbacks.Input?.Invoke(input));

    private Point<Pixels> PointFromLParam(nint lParam) =>
        new((short)(lParam & 0xFFFF) / _scale, (short)((lParam >> 16) & 0xFFFF) / _scale);

    private static Modifiers CurrentModifiers()
    {
        Modifiers m = Modifiers.None;
        if (User32.GetKeyState(0x10) < 0) m |= Modifiers.Shift;
        if (User32.GetKeyState(0x11) < 0) m |= Modifiers.Control;
        if (User32.GetKeyState(0x12) < 0) m |= Modifiers.Alt;
        if (User32.GetKeyState(0x5B) < 0 || User32.GetKeyState(0x5C) < 0) m |= Modifiers.Platform;
        return m;
    }

    /// <summary>Called from the window procedure. Records events; never re-enters GPUI.</summary>
    internal bool HandleMessage(uint msg, nuint wParam, nint lParam, out nint result)
    {
        if (_clientDecorations && HandleClientDecorations(msg, wParam, lParam, out result))
        {
            return true;
        }
        result = 0;
        switch (msg)
        {
            case User32.WM_PAINT:
            {
                PAINTSTRUCT ps;
                User32.BeginPaint(Hwnd, &ps);
                User32.EndPaint(Hwnd, &ps);
                // A swap chain keeps its last frame; the software path repaints its framebuffer.
                if (_d3d11 is null && _framebuffer.Width > 0)
                {
                    Present();
                }
                _frameRequested = true;
                return true;
            }
            case User32.WM_ERASEBKGND:
                result = 1;
                return true;
            case User32.WM_SIZE:
                UpdateClientSize();
                Defer(() => Callbacks.Resize?.Invoke(_bounds.Size, _scale));
                return true;
            case User32.WM_MOVE:
                Defer(() => Callbacks.Moved?.Invoke());
                return true;
            case User32.WM_DPICHANGED:
            {
                _scale = (uint)(wParam & 0xFFFF) / 96f;
                var suggested = *(RECT*)lParam;
                User32.SetWindowPos(Hwnd, 0, suggested.Left, suggested.Top, suggested.Right - suggested.Left, suggested.Bottom - suggested.Top, User32.SWP_NOZORDER | User32.SWP_NOACTIVATE);
                UpdateClientSize();
                Defer(() => Callbacks.Resize?.Invoke(_bounds.Size, _scale));
                return true;
            }
            case User32.WM_SETFOCUS:
            case User32.WM_KILLFOCUS:
            {
                bool active = msg == User32.WM_SETFOCUS;
                IsActive = active;
                _a11y?.SetWindowFocused(active);
                Defer(() => Callbacks.ActiveStatusChange?.Invoke(active));
                return true;
            }
            case User32.WM_SETCURSOR:
                if ((lParam & 0xFFFF) == 1) // HTCLIENT
                {
                    User32.SetCursor(CursorHandle(_cursor));
                    result = 1;
                    return true;
                }
                return false;
            case User32.WM_MOUSEMOVE:
                if (!_trackingMouse)
                {
                    var tme = new TRACKMOUSEEVENT { cbSize = (uint)sizeof(TRACKMOUSEEVENT), dwFlags = User32.TME_LEAVE, hwndTrack = Hwnd };
                    User32.TrackMouseEvent(&tme);
                    _trackingMouse = true;
                    IsHovered = true;
                    Defer(() => Callbacks.HoverStatusChange?.Invoke(true));
                }
                MousePosition = PointFromLParam(lParam);
                DeferInput(new MouseMoveEvent(MousePosition, _pressed, CurrentModifiers()));
                return true;
            case User32.WM_MOUSELEAVE:
                _trackingMouse = false;
                IsHovered = false;
                Defer(() => Callbacks.HoverStatusChange?.Invoke(false));
                DeferInput(new MouseExitEvent(MousePosition, _pressed, CurrentModifiers()));
                return true;
            case User32.WM_LBUTTONDOWN or User32.WM_RBUTTONDOWN or User32.WM_MBUTTONDOWN or User32.WM_XBUTTONDOWN:
            {
                MouseButton button = ButtonFor(msg, wParam);
                long time = Environment.TickCount64;
                int count = _lastClick.Button == button && time - _lastClick.Time <= User32.GetDoubleClickTime() ? _lastClick.Count + 1 : 1;
                _lastClick = (time, button, count);
                _pressed = button;
                User32.SetCapture(Hwnd);
                DeferInput(new MouseDownEvent(button, PointFromLParam(lParam), CurrentModifiers(), count));
                return true;
            }
            case User32.WM_LBUTTONUP or User32.WM_RBUTTONUP or User32.WM_MBUTTONUP or User32.WM_XBUTTONUP:
            {
                MouseButton button = ButtonFor(msg, wParam);
                _pressed = null;
                User32.ReleaseCapture();
                DeferInput(new MouseUpEvent(button, PointFromLParam(lParam), CurrentModifiers(), _lastClick.Count));
                return true;
            }
            case User32.WM_MOUSEWHEEL or User32.WM_MOUSEHWHEEL:
            {
                float delta = (short)((wParam >> 16) & 0xFFFF) / 120f;
                ScrollDelta scroll = msg == User32.WM_MOUSEWHEEL ? ScrollDelta.FromLines(0, delta) : ScrollDelta.FromLines(-delta, 0);
                DeferInput(new ScrollWheelEvent(MousePosition, scroll, CurrentModifiers()));
                return true;
            }
            case User32.WM_KEYDOWN or User32.WM_SYSKEYDOWN or User32.WM_KEYUP or User32.WM_SYSKEYUP:
            {
                bool down = msg is User32.WM_KEYDOWN or User32.WM_SYSKEYDOWN;
                if (KeyFor((uint)wParam, (uint)((lParam >> 16) & 0xFF), out string key, out string? keyChar))
                {
                    var keystroke = new Keystroke(CurrentModifiers(), key, keyChar);
                    bool held = down && (lParam & (1 << 30)) != 0;
                    DeferInput(down ? new KeyDownEvent(keystroke, held) : new KeyUpEvent(keystroke));
                }
                return msg is User32.WM_KEYDOWN or User32.WM_KEYUP;
            }
            case User32.WM_CHAR:
                // Text arrives with the key event's KeyChar. TODO(port): IME composition.
                return true;
            case Accessibility.UiaAdapter.WM_GETOBJECT:
                // Answered synchronously (it needs an LRESULT); activating the tree only queues work for GPUI.
                if (_a11y is not null)
                {
                    return _a11y.HandleGetObject(wParam, lParam, out result);
                }
                if (Accessibility.UiaMapping.ClassifyGetObject(lParam, _clientDecorations) == Accessibility.GetObjectTarget.HiddenTitlebar)
                {
                    result = Accessibility.Uia.E_NOINTERFACE;
                    return true;
                }
                return false;
            case User32.WM_CLOSE:
                Defer(() =>
                {
                    if (Callbacks.ShouldClose?.Invoke() ?? true)
                    {
                        Callbacks.Close?.Invoke();
                    }
                });
                return true;
            default:
                return false;
        }
    }

    private static MouseButton ButtonFor(uint msg, nuint wParam) => msg switch
    {
        User32.WM_LBUTTONDOWN or User32.WM_LBUTTONUP => MouseButton.Left,
        User32.WM_RBUTTONDOWN or User32.WM_RBUTTONUP => MouseButton.Right,
        User32.WM_MBUTTONDOWN or User32.WM_MBUTTONUP => MouseButton.Middle,
        _ => ((wParam >> 16) & 0xFFFF) == 1 ? MouseButton.Back : MouseButton.Forward,
    };

    private static bool KeyFor(uint vk, uint scanCode, out string key, out string? keyChar)
    {
        keyChar = null;
        string? named = vk switch
        {
            0x08 => "backspace",
            0x09 => "tab",
            0x0D => "enter",
            0x1B => "escape",
            0x20 => "space",
            0x21 => "pageup",
            0x22 => "pagedown",
            0x23 => "end",
            0x24 => "home",
            0x25 => "left",
            0x26 => "up",
            0x27 => "right",
            0x28 => "down",
            0x2D => "insert",
            0x2E => "delete",
            >= 0x70 and <= 0x7B => "f" + (vk - 0x6F),
            0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 => "",
            _ => null,
        };
        if (named is not null)
        {
            key = named;
            keyChar = named == "space" ? " " : null;
            return named.Length > 0;
        }
        byte* state = stackalloc byte[256];
        char* buffer = stackalloc char[8];
        User32.GetKeyboardState(state);
        // SAFETY: buffers sized for the call; flag 4 keeps ToUnicode from changing dead-key state.
        int typed = User32.ToUnicode(vk, scanCode, state, buffer, 8, 4);
        if (typed > 0 && buffer[0] >= 0x20)
        {
            keyChar = new string(buffer, 0, typed);
        }
        // The key name is the unmodified character.
        state[0x10] = state[0x11] = state[0x12] = 0;
        int plain = User32.ToUnicode(vk, scanCode, state, buffer, 8, 4);
        key = plain > 0 && buffer[0] >= 0x20 ? char.ToLowerInvariant(buffer[0]).ToString() : $"vk{vk}";
        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _pending.Clear();
        // UI Automation drops its references to the window's providers before the HWND goes.
        _a11y?.Dispose();
        _a11y = null;
        _d3d11?.Dispose();
        _d3d11 = null;
        // Unregistered before the HWND goes, so the messages DestroyWindow sends (and hit tests, Rust's b0a2d07) never
        // reach a window GPUI has removed.
        Win32Platform.Unregister(Hwnd);
        User32.DestroyWindow(Hwnd);
    }
}
