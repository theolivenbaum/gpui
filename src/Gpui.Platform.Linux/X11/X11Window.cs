using System.Runtime.Versioning;
using System.Text;
using Gpui.Renderer.Software;

namespace Gpui.Platform.Linux.X11;

/// <summary>An X11 window presenting software-rendered frames with XPutImage.</summary>
/// <remarks>TODO(port): a Vulkan renderer; XShm for faster presents; IME through XIM.</remarks>
[SupportedOSPlatform("linux")]
internal sealed unsafe class X11Window : IPlatformWindow
{
    private readonly X11Platform _platform;
    private readonly nint _gc;
    private readonly SoftwareRenderer _renderer = new();
    private readonly Framebuffer _framebuffer = new();
    private XImage* _image;
    private X11VulkanPresenter? _vulkan;
    private Bounds<Pixels> _bounds;
    private bool _frameRequested;
    private bool _mapped;
    private bool _disposed;
    private MouseButton? _pressedButton;
    private (long Time, MouseButton Button, Point<Pixels> Position, int Count) _lastClick;
    private CursorStyle _cursor = CursorStyle.Arrow;

    public X11Window(X11Platform platform, WindowParams options)
    {
        _platform = platform;
        _bounds = options.Bounds;
        float scale = platform.ScaleFactor;
        nint display = platform.Display;
        XWindow = Xlib.XCreateSimpleWindow(display, platform.Root,
            (int)(_bounds.Origin.X.Value * scale), (int)(_bounds.Origin.Y.Value * scale),
            (uint)Math.Max(1, _bounds.Size.Width.Value * scale), (uint)Math.Max(1, _bounds.Size.Height.Value * scale),
            0, Xlib.XBlackPixel(display, platform.Screen), Xlib.XWhitePixel(display, platform.Screen));
        Xlib.XSelectInput(display, XWindow,
            Xlib.KeyPressMask | Xlib.KeyReleaseMask | Xlib.ButtonPressMask | Xlib.ButtonReleaseMask | Xlib.EnterWindowMask
            | Xlib.LeaveWindowMask | Xlib.PointerMotionMask | Xlib.ExposureMask | Xlib.StructureNotifyMask | Xlib.FocusChangeMask);
        nuint deleteWindow = platform.WmDeleteWindow;
        // SAFETY: one atom on the stack for the duration of the call.
        Xlib.XSetWMProtocols(display, XWindow, &deleteWindow, 1);
        _gc = Xlib.XCreateGC(display, XWindow, 0, 0);
        _vulkan = X11VulkanPresenter.TryCreate(display, XWindow);
        if (options.Options.Show)
        {
            Xlib.XMapWindow(display, XWindow);
            _mapped = true;
        }
        Xlib.XFlush(display);
    }

    internal nuint XWindow { get; }

    public PlatformWindowCallbacks Callbacks { get; } = new();

    public Bounds<Pixels> Bounds => _bounds;

    public WindowBounds WindowBounds => Gpui.WindowBounds.Windowed(_bounds);

    public Size<Pixels> ContentSize => _bounds.Size;

    public float ScaleFactor => _platform.ScaleFactor;

    public WindowAppearance Appearance => WindowAppearance.Light;

    public Point<Pixels> MousePosition { get; private set; }

    public Modifiers Modifiers { get; private set; }

    public bool IsActive { get; private set; }

    public bool IsHovered { get; private set; }

    public IPlatformAtlas SpriteAtlas => _vulkan?.Atlas ?? _renderer.Atlas;

    public void SetTitle(string title)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(title + "\0");
        fixed (byte* p = bytes)
        {
            // SAFETY: p is NUL-terminated and outlives both calls, which copy it.
            Xlib.XStoreName(_platform.Display, XWindow, p);
            Xlib.XChangeProperty(_platform.Display, XWindow, _platform.NetWmName, _platform.Utf8String, 8, Xlib.PropModeReplace, p, bytes.Length - 1);
        }
    }

    public void Activate()
    {
        Xlib.XRaiseWindow(_platform.Display, XWindow);
        Xlib.XSetInputFocus(_platform.Display, XWindow, 1, 0);
    }

    public void Minimize() => Xlib.XIconifyWindow(_platform.Display, XWindow, _platform.Screen);

    public void Zoom()
    {
        // TODO(port): _NET_WM_STATE_MAXIMIZED_* client messages.
    }

    public void ToggleFullscreen()
    {
        // TODO(port): _NET_WM_STATE_FULLSCREEN client message.
    }

    public void Resize(Size<Pixels> size)
    {
        float s = ScaleFactor;
        Xlib.XResizeWindow(_platform.Display, XWindow, (uint)(size.Width.Value * s), (uint)(size.Height.Value * s));
    }

    public void SetCursorStyle(CursorStyle style)
    {
        if (style != _cursor)
        {
            _cursor = style;
            Xlib.XDefineCursor(_platform.Display, XWindow, _platform.Cursor(style));
        }
    }

    public void RequestFrame() => _frameRequested = true;

    /// <summary>Called by the event loop: asks GPUI for a frame if one was requested.</summary>
    internal bool PresentIfRequested()
    {
        if (!_frameRequested || !_mapped || _disposed)
        {
            return false;
        }
        _frameRequested = false;
        Callbacks.RequestFrame?.Invoke();
        return _frameRequested;
    }

    public void Draw(Scene scene)
    {
        float s = ScaleFactor;
        int width = Math.Max(1, (int)MathF.Round(_bounds.Size.Width.Value * s));
        int height = Math.Max(1, (int)MathF.Round(_bounds.Size.Height.Value * s));
        if (_vulkan is { } vulkan)
        {
            if (vulkan.TryDraw(scene, width, height))
            {
                return;
            }
            // This scene's sprites live in the Vulkan atlas: redraw next frame with the software atlas.
            _vulkan = null;
            vulkan.Dispose();
            RequestFrame();
            return;
        }
        if (_image == null || _framebuffer.Width != width || _framebuffer.Height != height)
        {
            RecreateImage(width, height);
        }
        _renderer.Draw(scene, _framebuffer);
        // SAFETY: _image points at the pinned framebuffer, which is at least width*height pixels.
        Xlib.XPutImage(_platform.Display, XWindow, _gc, _image, 0, 0, 0, 0, (uint)width, (uint)height);
    }

    private void RecreateImage(int width, int height)
    {
        DestroyImage();
        _framebuffer.Resize(width, height);
        nint display = _platform.Display;
        // SAFETY: the framebuffer's array is pinned (allocated with pinned: true) and is only
        // replaced by Resize, after which we recreate this image. XImage never frees it: we null
        // its data pointer before XDestroyImage.
        fixed (byte* data = _framebuffer.Bytes)
        {
            _image = Xlib.XCreateImage(display, Xlib.XDefaultVisual(display, _platform.Screen), (uint)Xlib.XDefaultDepth(display, _platform.Screen),
                Xlib.ZPixmap, 0, data, (uint)width, (uint)height, 32, width * 4);
        }
    }

    private void DestroyImage()
    {
        if (_image != null)
        {
            _image->Data = null;
            Xlib.XDestroyImage(_image);
            _image = null;
        }
    }

    public void SetInputHandler(IPlatformInputHandler? handler)
    {
        // TODO(port): XIM / IBus text input.
    }

    internal void HandleEvent(in XEvent evt)
    {
        float s = ScaleFactor;
        switch (evt.Type)
        {
            case Xlib.Expose:
                Callbacks.RequestFrame?.Invoke();
                break;
            case Xlib.ConfigureNotify:
            {
                var size = new Size<Pixels>(evt.ConfigureWidth / s, evt.ConfigureHeight / s);
                bool resized = size != _bounds.Size;
                _bounds = new Bounds<Pixels>(new Point<Pixels>(evt.ConfigureX / s, evt.ConfigureY / s), size);
                if (resized)
                {
                    Callbacks.Resize?.Invoke(size, s);
                }
                Callbacks.Moved?.Invoke();
                break;
            }
            case Xlib.MapNotify:
                _mapped = true;
                _frameRequested = true;
                break;
            case Xlib.UnmapNotify:
                _mapped = false;
                break;
            case Xlib.FocusIn:
                IsActive = true;
                Callbacks.ActiveStatusChange?.Invoke(true);
                break;
            case Xlib.FocusOut:
                IsActive = false;
                Callbacks.ActiveStatusChange?.Invoke(false);
                break;
            case Xlib.EnterNotify:
                IsHovered = true;
                Callbacks.HoverStatusChange?.Invoke(true);
                break;
            case Xlib.LeaveNotify:
                IsHovered = false;
                Callbacks.HoverStatusChange?.Invoke(false);
                Dispatch(new MouseExitEvent(new Point<Pixels>(evt.X / s, evt.Y / s), _pressedButton, ToModifiers(evt.CrossingState)));
                break;
            case Xlib.MotionNotify:
                MousePosition = new Point<Pixels>(evt.X / s, evt.Y / s);
                Modifiers = ToModifiers(evt.State);
                Dispatch(new MouseMoveEvent(MousePosition, _pressedButton, Modifiers));
                break;
            case Xlib.ButtonPress:
            case Xlib.ButtonRelease:
                HandleButton(evt, evt.Type == Xlib.ButtonPress);
                break;
            case Xlib.KeyPress:
            case Xlib.KeyRelease:
                HandleKey(evt, evt.Type == Xlib.KeyPress);
                break;
            case Xlib.ClientMessage:
                if ((nuint)evt.Data0 == _platform.WmDeleteWindow && (Callbacks.ShouldClose?.Invoke() ?? true))
                {
                    Callbacks.Close?.Invoke();
                }
                break;
            case Xlib.DestroyNotify:
                break;
            default:
                break;
        }
    }

    private void HandleButton(in XEvent evt, bool pressed)
    {
        float s = ScaleFactor;
        var position = new Point<Pixels>(evt.X / s, evt.Y / s);
        MousePosition = position;
        Modifiers = ToModifiers(evt.State);
        switch (evt.Detail)
        {
            // Buttons 4–7 are the scroll wheel; only presses carry meaning.
            case 4 or 5 or 6 or 7:
                if (pressed)
                {
                    float dx = evt.Detail == 6 ? 1 : evt.Detail == 7 ? -1 : 0;
                    float dy = evt.Detail == 4 ? 1 : evt.Detail == 5 ? -1 : 0;
                    Dispatch(new ScrollWheelEvent(position, ScrollDelta.FromLines(dx, dy), Modifiers));
                }
                return;
            default:
                break;
        }
        MouseButton button = evt.Detail switch
        {
            1 => MouseButton.Left,
            2 => MouseButton.Middle,
            3 => MouseButton.Right,
            8 => MouseButton.Back,
            9 => MouseButton.Forward,
            _ => MouseButton.Left,
        };
        if (pressed)
        {
            long time = (long)evt.Time;
            int count = _lastClick.Button == button && time - _lastClick.Time < 400 && (position - _lastClick.Position).Magnitude() < 4
                ? _lastClick.Count + 1
                : 1;
            _lastClick = (time, button, position, count);
            _pressedButton = button;
            Dispatch(new MouseDownEvent(button, position, Modifiers, count));
        }
        else
        {
            _pressedButton = null;
            Dispatch(new MouseUpEvent(button, position, Modifiers, _lastClick.Count));
        }
    }

    private void HandleKey(XEvent evt, bool pressed)
    {
        Modifiers = ToModifiers(evt.State);
        byte* buffer = stackalloc byte[32];
        nuint keysym;
        // SAFETY: XLookupString writes at most 32 bytes into the stack buffer.
        int length = Xlib.XLookupString(&evt, buffer, 32, &keysym, 0);
        nuint baseKeysym = Xlib.XLookupKeysym(&evt, 0);
        string? keyChar = length > 0 && buffer[0] >= 0x20 && buffer[0] != 0x7F ? Encoding.UTF8.GetString(buffer, length) : null;
        string? key = KeyName(baseKeysym);
        if (key is null)
        {
            return;
        }
        if (key.Length > 1)
        {
            keyChar = key == "space" ? " " : null;
        }
        var keystroke = new Keystroke(Modifiers, key, keyChar);
        Dispatch(pressed ? new KeyDownEvent(keystroke) : new KeyUpEvent(keystroke));
    }

    private static string? KeyName(nuint keysym) => keysym switch
    {
        0xFF0D or 0xFF8D => "enter",
        0xFF1B => "escape",
        0xFF08 => "backspace",
        0xFF09 or 0xFE20 => "tab",
        0xFFFF => "delete",
        0xFF51 => "left",
        0xFF52 => "up",
        0xFF53 => "right",
        0xFF54 => "down",
        0xFF50 => "home",
        0xFF57 => "end",
        0xFF55 => "pageup",
        0xFF56 => "pagedown",
        0xFF63 => "insert",
        0x0020 => "space",
        >= 0xFFBE and <= 0xFFC9 => "f" + (int)(keysym - 0xFFBE + 1),
        >= 0xFFE1 and <= 0xFFEE => null, // modifier keys
        < 0x80 => ((char)keysym).ToString().ToLowerInvariant(),
        >= 0x01000100 and < 0x01110000 => char.ConvertFromUtf32((int)(keysym - 0x01000000)),
        _ => null,
    };

    private static Modifiers ToModifiers(uint state)
    {
        Modifiers m = Modifiers.None;
        if ((state & Xlib.ShiftMask) != 0) m |= Modifiers.Shift;
        if ((state & Xlib.ControlMask) != 0) m |= Modifiers.Control;
        if ((state & Xlib.Mod1Mask) != 0) m |= Modifiers.Alt;
        if ((state & Xlib.Mod4Mask) != 0) m |= Modifiers.Platform;
        return m;
    }

    private void Dispatch(PlatformInput input) => Callbacks.Input?.Invoke(input);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _platform.ForgetWindow(this);
        _vulkan?.Dispose();
        DestroyImage();
        Xlib.XFreeGC(_platform.Display, _gc);
        Xlib.XDestroyWindow(_platform.Display, XWindow);
        Xlib.XFlush(_platform.Display);
    }
}
