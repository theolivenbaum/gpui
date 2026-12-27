using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Gpui.Renderer.Software;

namespace Gpui.Platform.MacOS;

/// <summary>
/// An NSWindow with a layer-backed GPUI view: a CAMetalLayer drawn by the Metal renderer (MacWindow.Metal.cs), or
/// software-rendered CGImages as the layer's contents.
/// </summary>
/// <remarks>UNTESTED. TODO(port): NSTextInputClient, cursor rects. Accessibility: see
/// <see cref="Accessibility.MacA11yAdapter"/>.</remarks>
[SupportedOSPlatform("macos")]
internal sealed unsafe partial class MacWindow : IPlatformWindow
{
    private static readonly Dictionary<nint, MacWindow> s_byHandle = [];
    private static nint s_viewClass;
    private static nint s_delegateClass;

    private readonly MacPlatform _platform;
    private readonly SoftwareRenderer _renderer = new();
    private readonly Framebuffer _framebuffer = new();
    private readonly DeferredActions _pending;
    private readonly nint _window;
    private readonly nint _view;
    /// <summary>The window's content view, which holds the GPUI view in front of the native views' containers (as in Rust).</summary>
    private readonly nint _contentView;
    private readonly nint _delegate;
    private bool _frameRequested = true;
    private bool _disposed;
    private MouseButton? _pressed;
    private CursorStyle _cursor = CursorStyle.Arrow;
    private bool _nativeTitlebarVisible = true;

    public MacWindow(MacPlatform platform, WindowParams options)
    {
        _platform = platform;
        _pending = new DeferredActions(platform.WakeEventLoop);
        RegisterClasses();
        Bounds<Pixels> b = options.Bounds;
        var rect = new CGRect(b.Origin.X.Value, b.Origin.Y.Value, b.Size.Width.Value, b.Size.Height.Value);
        // Rust: a transparent titlebar (or none) lets the content view fill the titlebar area, and hides the title.
        TitlebarOptions? titlebar = options.Options.Titlebar;
        bool transparentTitlebar = titlebar is null || titlebar.AppearsTransparent;
        InitTitlebar(options.Options);
        ulong style = MacTitlebar.StyleMask(titlebar, options.Options.IsResizable, options.Options.IsMinimizable);
        _backgroundAppearance = options.Options.WindowBackground;
        _window = AppKit.SendInitWindow(ObjC.Send(s_windowClass, "alloc"), rect, style, 2 /* buffered */, false);
        ObjC.SendBool(_window, "setReleasedWhenClosed:", false);
        _contentView = ObjC.Send(ObjC.Send(ObjC.Class("NSView"), "alloc"), "init");
        ObjC.Send(_window, "setContentView:", _contentView);
        _view = ObjC.Send(ObjC.Send(s_viewClass, "alloc"), "init");
        CreateMetalLayer(_view, options.Options.WindowBackground != WindowBackgroundAppearance.Opaque);
        ObjC.SendBool(_view, "setWantsLayer:", true);
        ConfirmMetalLayer(_view);
        ObjC.SendRect(_view, "setFrame:", ObjC.SendReturnRect(_contentView, "bounds"));
        ObjC.SendULong(_view, "setAutoresizingMask:", 2 | 16); // NSViewWidthSizable | NSViewHeightSizable
        ObjC.Send(_contentView, "addSubview:", _view);
        ObjC.SendReturnBool(_window, "makeFirstResponder:", _view);
        ObjC.SendBool(_window, "setAcceptsMouseMovedEvents:", true);
        _delegate = ObjC.Send(ObjC.Send(s_delegateClass, "alloc"), "init");
        ObjC.Send(_window, "setDelegate:", _delegate);
        s_byHandle[_view] = this;
        s_byHandle[_window] = this;
        s_byHandle[_delegate] = this;
        if (transparentTitlebar)
        {
            ObjC.SendBool(_window, "setTitlebarAppearsTransparent:", true);
            ObjC.SendLong(_window, "setTitleVisibility:", 1); // NSWindowTitleHidden
        }
        if (options.Options.Titlebar?.Title is { } title)
        {
            SetTitle(title);
        }
        if (!options.Options.IsMovable)
        {
            // Rust: `setMovable:` also disables the Window menu's tiling items. AppOwnsTitlebarDrag is separate
            // (`_opaqueRectForWindowMoveWhenInTitlebar`, MacWindow.Titlebar.cs).
            ObjC.SendBool(_window, "setMovable:", false);
        }
        if (options.Options.WindowBounds is null)
        {
            ObjC.Send(_window, "center");
        }
        if (options.Options.Show)
        {
            ObjC.Send(_window, "makeKeyAndOrderFront:", 0);
        }
        MoveTrafficLight();
    }

    public PlatformWindowCallbacks Callbacks { get; } = new();

    public Bounds<Pixels> Bounds
    {
        get
        {
            CGRect frame = ObjC.SendReturnRect(_window, "frame");
            CGRect content = ObjC.SendReturnRect(_view, "bounds");
            return new Bounds<Pixels>(new Point<Pixels>((float)frame.Origin.X, (float)frame.Origin.Y), new Size<Pixels>((float)content.Size.Width, (float)content.Size.Height));
        }
    }

    public WindowBounds WindowBounds => Gpui.WindowBounds.Windowed(Bounds);

    public Size<Pixels> ContentSize
    {
        get
        {
            CGRect content = ObjC.SendReturnRect(_view, "bounds");
            return new Size<Pixels>((float)content.Size.Width, (float)content.Size.Height);
        }
    }

    public float ScaleFactor => (float)ObjC.SendReturnDouble(_window, "backingScaleFactor");

    public WindowAppearance Appearance => MacAppearance.FromNative(ObjC.Send(_window, "effectiveAppearance"));

    public Point<Pixels> MousePosition { get; private set; }

    public Modifiers Modifiers { get; private set; }

    public bool IsActive { get; private set; }

    public bool IsHovered { get; private set; }

    public IPlatformAtlas SpriteAtlas => _metal?.Atlas ?? _renderer.Atlas;

    public void SetTitle(string title)
    {
        ObjC.Send(_window, "setTitle:", ObjC.NSString(title));
        // AppKit lays the titlebar out again for a new title (Rust's `set_title`).
        MoveTrafficLight();
    }

    public void Activate() => ObjC.Send(_window, "makeKeyAndOrderFront:", 0);

    public void Minimize() => ObjC.Send(_window, "miniaturize:", 0);

    public void Zoom() => ObjC.Send(_window, "zoom:", 0);

    public void ToggleFullscreen() => ObjC.Send(_window, "toggleFullScreen:", 0);

    public void Resize(Size<Pixels> size) => ObjC.SendSize(_window, "setContentSize:", new CGSize(size.Width.Value, size.Height.Value));

    public void SetCursorStyle(CursorStyle style)
    {
        if (style == _cursor)
        {
            return;
        }
        _cursor = style;
        if (NativeViewSetsCursor)
        {
            // The pointer is over a native view, which sets its own cursor.
            return;
        }
        ApplyCursor(style);
    }

    private static void ApplyCursor(CursorStyle style)
    {
        string selector = style switch
        {
            CursorStyle.IBeam or CursorStyle.IBeamCursorForVerticalLayout => "IBeamCursor",
            CursorStyle.PointingHand or CursorStyle.DragLink => "pointingHandCursor",
            CursorStyle.Crosshair => "crosshairCursor",
            CursorStyle.ClosedHand => "closedHandCursor",
            CursorStyle.OpenHand => "openHandCursor",
            CursorStyle.ResizeLeft => "resizeLeftCursor",
            CursorStyle.ResizeRight => "resizeRightCursor",
            CursorStyle.ResizeLeftRight or CursorStyle.ResizeColumn => "resizeLeftRightCursor",
            CursorStyle.ResizeUp => "resizeUpCursor",
            CursorStyle.ResizeDown => "resizeDownCursor",
            CursorStyle.ResizeUpDown or CursorStyle.ResizeRow => "resizeUpDownCursor",
            CursorStyle.OperationNotAllowed => "operationNotAllowedCursor",
            CursorStyle.DragCopy => "dragCopyCursor",
            CursorStyle.ContextualMenu => "contextualMenuCursor",
            CursorStyle.Arrow or CursorStyle.ResizeUpLeftDownRight or CursorStyle.ResizeUpRightDownLeft or CursorStyle.None => "arrowCursor",
        };
        ObjC.Send(ObjC.Send(ObjC.Class("NSCursor"), selector), "set");
    }

    public void RequestFrame() => _frameRequested = true;

    internal bool PresentIfRequested()
    {
        if (!_frameRequested || _disposed)
        {
            return false;
        }
        _frameRequested = false;
        Callbacks.RequestFrame?.Invoke(NextFrameOptions());
        CheckPointerAfterFrame();
        return _frameRequested;
    }

    public void Draw(Scene scene)
    {
        if (TryDrawMetal(scene))
        {
            LayOutNativeViews(scene);
            return;
        }
        float scale = ScaleFactor;
        Size<Pixels> size = ContentSize;
        int width = Math.Max(1, (int)MathF.Round(size.Width.Value * scale));
        int height = Math.Max(1, (int)MathF.Round(size.Height.Value * scale));
        _framebuffer.Resize(width, height);
        _renderer.Draw(scene, _framebuffer);
        nint colorSpace = CoreGraphics.CGColorSpaceCreateDeviceRGB();
        fixed (uint* pixels = _framebuffer.Pixels)
        {
            // SAFETY: the context only reads the pinned pixels until CGBitmapContextCreateImage copies them.
            nint context = CoreGraphics.CGBitmapContextCreate(pixels, (nuint)width, (nuint)height, 8, (nuint)(width * 4), colorSpace, CoreGraphics.BitmapInfoBgraPremultiplied);
            if (context != 0)
            {
                nint image = CoreGraphics.CGBitmapContextCreateImage(context);
                nint layer = ObjC.Send(_view, "layer");
                if (layer != 0 && image != 0)
                {
                    ObjC.SendDouble(layer, "setContentsScale:", scale);
                    ObjC.Send(layer, "setContents:", image);
                }
                if (image != 0)
                {
                    CoreGraphics.CGImageRelease(image);
                }
                CoreGraphics.CGContextRelease(context);
            }
        }
        CoreGraphics.CGColorSpaceRelease(colorSpace);
        // After the frame, as Rust applies the layout once the renderer has drawn.
        LayOutNativeViews(scene);
    }

    public void SetInputHandler(IPlatformInputHandler? handler)
    {
    }

    private Accessibility.MacA11yAdapter? _a11y;

    /// <summary>Like Rust's: the content view activates the tree when the accessibility API first queries it.</summary>
    public void A11yInit(A11yCallbacks callbacks) => _a11y = new Accessibility.MacA11yAdapter(_window, _view, callbacks, IsActive);

    public void A11yTreeUpdate(A11yTreeUpdate update) => _a11y?.Update(update);

    /// <summary>Frames are computed on demand from the content view's screen rectangle, as AccessKit's adapter does.</summary>
    public void A11yUpdateWindowBounds()
    {
    }

    internal void ApplyPendingEvents()
    {
        while (_pending.TryDequeue(out Action? action))
        {
            action();
        }
    }

    private void Defer(Action action) => _pending.Enqueue(action);

    private void DeferInput(PlatformInput input) => Defer(() => Callbacks.Input?.Invoke(input));

    // ---- Objective-C classes ---------------------------------------------------------------

    private static void RegisterClasses()
    {
        if (s_viewClass != 0)
        {
            return;
        }
        AppKit.LoadAppKit();
        nint view = ObjC.AllocateClass("NSView", "GpuiView");
        ObjC.AddMethod(view, "isFlipped", (delegate* unmanaged<nint, nint, byte>)&ReturnYes, "c@:");
        ObjC.AddMethod(view, "makeBackingLayer", (delegate* unmanaged<nint, nint, nint>)&MakeBackingLayer, "@@:");
        ObjC.AddMethod(view, "acceptsFirstResponder", (delegate* unmanaged<nint, nint, byte>)&ReturnYes, "c@:");
        ObjC.AddMethod(view, "acceptsFirstMouse:", (delegate* unmanaged<nint, nint, nint, byte>)&ReturnYesWithArg, "c@:@");
        foreach (string selector in new[] { "mouseDown:", "mouseUp:", "rightMouseDown:", "rightMouseUp:", "otherMouseDown:", "otherMouseUp:", "mouseMoved:", "mouseDragged:", "rightMouseDragged:", "otherMouseDragged:", "mouseExited:", "scrollWheel:", "pressureChangeWithEvent:", "keyDown:", "keyUp:", "flagsChanged:" })
        {
            ObjC.AddMethod(view, selector, (delegate* unmanaged<nint, nint, nint, void>)&HandleViewEvent, "v@:@");
        }
        Accessibility.MacA11yAdapter.AddViewMethods(view);
        s_viewClass = view;

        nint windowDelegate = ObjC.AllocateClass("NSObject", "GpuiWindowDelegate");
        ObjC.AddMethod(windowDelegate, "windowShouldClose:", (delegate* unmanaged<nint, nint, nint, byte>)&WindowShouldClose, "c@:@");
        ObjC.AddMethod(windowDelegate, "windowDidResize:", (delegate* unmanaged<nint, nint, nint, void>)&WindowDidResize, "v@:@");
        ObjC.AddMethod(windowDelegate, "windowDidChangeBackingProperties:", (delegate* unmanaged<nint, nint, nint, void>)&WindowDidResize, "v@:@");
        ObjC.AddMethod(windowDelegate, "windowDidBecomeKey:", (delegate* unmanaged<nint, nint, nint, void>)&WindowDidBecomeKey, "v@:@");
        ObjC.AddMethod(windowDelegate, "windowDidResignKey:", (delegate* unmanaged<nint, nint, nint, void>)&WindowDidResignKey, "v@:@");
        AddTitlebarMethods(view, windowDelegate);
        RegisterNativeViewClasses(view);
        ObjC.objc_registerClassPair(view);
        ObjC.objc_registerClassPair(windowDelegate);
        s_delegateClass = windowDelegate;
    }

    [UnmanagedCallersOnly]
    private static byte ReturnYes(nint self, nint sel) => 1;

    [UnmanagedCallersOnly]
    private static byte ReturnYesWithArg(nint self, nint sel, nint arg) => 1;

    [UnmanagedCallersOnly]
    private static byte WindowShouldClose(nint self, nint sel, nint sender)
    {
        if (s_byHandle.TryGetValue(self, out MacWindow? window))
        {
            window.Defer(() =>
            {
                if (window.Callbacks.ShouldClose?.Invoke() ?? true)
                {
                    window.Callbacks.Close?.Invoke();
                }
            });
        }
        return 0; // GPUI closes the window itself.
    }

    [UnmanagedCallersOnly]
    private static void WindowDidResize(nint self, nint sel, nint notification)
    {
        if (s_byHandle.TryGetValue(self, out MacWindow? window))
        {
            // AppKit lays the titlebar out again on resize (Rust's `window_did_resize`).
            window.MoveTrafficLight();
            window.Defer(() => window.Callbacks.Resize?.Invoke(window.ContentSize, window.ScaleFactor));
        }
    }

    [UnmanagedCallersOnly]
    private static void WindowDidBecomeKey(nint self, nint sel, nint notification)
    {
        if (s_byHandle.TryGetValue(self, out MacWindow? window))
        {
            window.IsActive = true;
            window._a11y?.SetWindowFocused(true);
            window.Defer(() =>
            {
                // AppKit lays the titlebar out again on activation, after this notification: Rust moves the traffic
                // lights (and re-hides a hidden titlebar) from a spawned task, as this deferred action does.
                window.MoveTrafficLight();
                window.Callbacks.ActiveStatusChange?.Invoke(true);
            });
        }
    }

    [UnmanagedCallersOnly]
    private static void WindowDidResignKey(nint self, nint sel, nint notification)
    {
        if (s_byHandle.TryGetValue(self, out MacWindow? window))
        {
            window.IsActive = false;
            window._a11y?.SetWindowFocused(false);
            window.Defer(() => window.Callbacks.ActiveStatusChange?.Invoke(false));
        }
    }

    [UnmanagedCallersOnly]
    private static void HandleViewEvent(nint self, nint sel, nint evt)
    {
        if (evt != 0 && s_byHandle.TryGetValue(self, out MacWindow? window))
        {
            window.TranslateEvent(evt);
        }
    }

    private static Modifiers ToModifiers(ulong flags)
    {
        Modifiers m = Modifiers.None;
        if ((flags & (1 << 17)) != 0) m |= Modifiers.Shift;
        if ((flags & (1 << 18)) != 0) m |= Modifiers.Control;
        if ((flags & (1 << 19)) != 0) m |= Modifiers.Alt;
        if ((flags & (1 << 20)) != 0) m |= Modifiers.Platform;
        if ((flags & (1 << 23)) != 0) m |= Modifiers.Function;
        return m;
    }

    private void TranslateEvent(nint evt)
    {
        if (_deliveringPressKeptByGpui)
        {
            // GPUI was already given this press, over a native view (MacWindow.NativeViews.cs).
            return;
        }
        if (ToPlatformInput(evt) is { } input)
        {
            DeferInput(input);
        }
    }

    /// <summary>The GPUI input for an <c>NSEvent</c> (Rust's <c>platform_input_from_native</c>), tracking the pointer and modifiers.</summary>
    private PlatformInput? ToPlatformInput(nint evt)
    {
        ulong type = ObjC.SendReturnULong(evt, "type");
        Modifiers = ToModifiers(ObjC.SendReturnULong(evt, "modifierFlags"));
        CGPoint location = ObjC.SendConvertPoint(_view, ObjC.SendReturnPoint(evt, "locationInWindow"), 0);
        var position = new Point<Pixels>((float)location.X, (float)location.Y);
        switch (type)
        {
            case 1 or 3 or 25: // left/right/other mouse down
            {
                MouseButton button = type switch { 1 => MouseButton.Left, 3 => MouseButton.Right, _ => ButtonNumber(evt) };
                _pressed = button;
                MousePosition = position;
                return new MouseDownEvent(button, position, Modifiers, (int)ObjC.SendReturnLong(evt, "clickCount"));
            }
            case 2 or 4 or 26: // mouse up
            {
                MouseButton button = type switch { 2 => MouseButton.Left, 4 => MouseButton.Right, _ => ButtonNumber(evt) };
                _pressed = null;
                return new MouseUpEvent(button, position, Modifiers, (int)ObjC.SendReturnLong(evt, "clickCount"));
            }
            case 5 or 6 or 7 or 27: // moved / dragged
                MousePosition = position;
                IsHovered = true;
                return new MouseMoveEvent(position, _pressed, Modifiers);
            case 9: // exited
                IsHovered = false;
                return new MouseExitEvent(position, _pressed, Modifiers);
            case 22: // scroll wheel
            {
                float dx = (float)ObjC.SendReturnDouble(evt, "scrollingDeltaX");
                float dy = (float)ObjC.SendReturnDouble(evt, "scrollingDeltaY");
                ScrollDelta delta = ObjC.SendReturnBool(evt, "hasPreciseScrollingDeltas")
                    ? ScrollDelta.FromPixels(new Point<Pixels>(dx, dy))
                    : ScrollDelta.FromLines(dx, dy);
                return new ScrollWheelEvent(position, delta, Modifiers);
            }
            case 10 or 11: // key down / up
            {
                string? characters = ObjC.ToManagedString(ObjC.Send(evt, "characters"));
                string? plain = ObjC.ToManagedString(ObjC.Send(evt, "charactersIgnoringModifiers"));
                string? key = KeyName((ushort)ObjC.SendReturnULong(evt, "keyCode"), plain);
                if (key is null)
                {
                    return null;
                }
                string? keyChar = characters is { Length: > 0 } && characters[0] >= 0x20 && characters[0] < 0xF700 ? characters : null;
                var keystroke = new Keystroke(Modifiers, key, keyChar);
                return type == 10 ? new KeyDownEvent(keystroke, ObjC.SendReturnBool(evt, "isARepeat")) : new KeyUpEvent(keystroke);
            }
            case 12: // flags changed
                return new ModifiersChangedEvent(Modifiers);
            case 34: // NSEventTypePressure (Rust's events.rs)
            {
                PressureStage stage = ObjC.SendReturnLong(evt, "stage") switch
                {
                    1 => PressureStage.Normal,
                    2 => PressureStage.Force,
                    _ => PressureStage.Zero,
                };
                return new MousePressureEvent(ObjC.SendReturnFloat(evt, "pressure"), stage, position, Modifiers);
            }
            default:
                return null;
        }
    }

    private static MouseButton ButtonNumber(nint evt) => ObjC.SendReturnLong(evt, "buttonNumber") switch
    {
        2 => MouseButton.Middle,
        3 => MouseButton.Back,
        4 => MouseButton.Forward,
        _ => MouseButton.Middle,
    };

    private static string? KeyName(ushort keyCode, string? plain) => keyCode switch
    {
        36 or 76 => "enter",
        48 => "tab",
        49 => "space",
        51 => "backspace",
        53 => "escape",
        117 => "delete",
        123 => "left",
        124 => "right",
        125 => "down",
        126 => "up",
        115 => "home",
        119 => "end",
        116 => "pageup",
        121 => "pagedown",
        122 => "f1", 120 => "f2", 99 => "f3", 118 => "f4", 96 => "f5", 97 => "f6",
        98 => "f7", 100 => "f8", 101 => "f9", 109 => "f10", 103 => "f11", 111 => "f12",
        _ => plain is { Length: > 0 } ? plain.ToLowerInvariant() : null,
    };

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _platform.Forget(this);
        _a11y?.Dispose();
        _a11y = null;
        DisposeNativeViews();
        s_byHandle.Remove(_view);
        s_byHandle.Remove(_window);
        s_byHandle.Remove(_delegate);
        s_backingLayers.Remove(_view);
        DisposeMetal();
        ObjC.Send(_window, "setDelegate:", 0);
        ObjC.Send(_window, "close");
        ObjC.Send(_window, "release");
        ObjC.Send(_delegate, "release");
        ObjC.Send(_view, "release");
        ObjC.Send(_contentView, "release");
        _ = Marshal.SizeOf<CGRect>();
    }
}
