using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Gpui.Renderer.Metal;

namespace Gpui.Platform.iOS;

/// <summary>
/// A GPUI window on iOS (Rust's <c>IosWindow</c>): a <c>UIWindow</c> filling the screen, whose root view controller's view
/// (<c>GPUIMetalView</c>) is backed by a <c>CAMetalLayer</c> that <see cref="MetalLayerRenderer"/> draws into. Touches go
/// through GPUI's gesture recognizer; a pan recognizer brings trackpad and mouse-wheel scrolling; the leading-edge swipe
/// is the back gesture, which begins only when an element claims it. A hidden <see cref="IosTextInputView"/> brings the
/// keyboard. UIKit callbacks only read native state and record it: GPUI hears about them on a later turn of the main
/// queue (<see cref="IosPlatform.Defer"/>), except the two that need an answer or a frame at once (a back gesture asking
/// to begin, and the display link's frame request).
/// </summary>
/// <remarks>UNTESTED on a device or simulator: written on Linux; validate in a macOS session (TODO.md).</remarks>
[SupportedOSPlatform("ios")]
internal sealed unsafe class IosWindow : IPlatformWindow, IIosSceneWindow
{
    private static readonly Dictionary<nint, IosWindow> s_byHandle = [];
    private static nint s_viewControllerClass, s_metalViewClass;

    private readonly IosPlatform _platform;
    private readonly nint _window;
    private readonly nint _viewController;
    private readonly nint _view;
    private readonly nint _scrollRecognizer;
    private readonly nint _backRecognizer;
    private readonly IosTextInputView _textInput;
    private readonly MetalLayerRenderer _renderer;
    private readonly KeyboardInsets _keyboard = new();
    private TouchSampleReplay _touchSampleReplay;
    private readonly List<TouchEvent> _touchEvents = [];
    private TouchSample[] _coalescedSamples = new TouchSample[8];
    private TouchSample[] _predictedSamples = new TouchSample[4];
    private readonly List<NotificationObserver> _keyboardObservers = [];
    private IPlatformInputHandler? _inputHandler;
    private Bounds<Pixels> _bounds;
    private float _scaleFactor;
    private DisplayId _displayId;
    private WindowVisibility _visibility = WindowVisibility.Visible;
    private bool _forceNextFrame = true;
    private Point<Pixels>? _backGestureStart;
    private bool _disposed;

    public IosWindow(IosPlatform platform, WindowParams options)
    {
        _platform = platform;
        RegisterClasses();
        nint scene = platform.Application.Scene;
        nint screen;
        CGRect screenBounds;
        if (scene != 0)
        {
            screen = ObjC.Send(scene, "screen");
            screenBounds = ObjC.SendReturnRect(screen, "bounds");
            _window = ObjC.Send(ObjC.Send(ObjC.Class("UIWindow"), "alloc"), "initWithWindowScene:", scene);
            ObjC.SendRect(_window, "setFrame:", screenBounds);
        }
        else
        {
            // Legacy hosts can create a window before any scene connects.
            screen = ObjC.Send(ObjC.Class("UIScreen"), "mainScreen");
            screenBounds = ObjC.SendReturnRect(screen, "bounds");
            _window = UIKit.SendInitWithFrame(ObjC.Send(ObjC.Class("UIWindow"), "alloc"), screenBounds);
        }
        double scale = ObjC.SendReturnDouble(screen, "scale");
        _scaleFactor = (float)scale;
        _bounds = new Bounds<Pixels>(default, new Size<Pixels>((float)screenBounds.Size.Width, (float)screenBounds.Size.Height));
        _displayId = IosDisplay.IdOf(screen);

        _view = UIKit.SendInitWithFrame(ObjC.Send(s_metalViewClass, "alloc"), new CGRect(0, 0, screenBounds.Size.Width, screenBounds.Size.Height));
        s_byHandle[_view] = this;
        nint layer = ObjC.Send(_view, "layer");
        ObjC.SendDouble(layer, "setContentsScale:", scale);
        _renderer = MetalLayerRenderer.TryCreateForLayer(layer, transparent: false, out string? error)
            ?? throw new InvalidOperationException($"GPUI iOS needs Metal: {error}");
        _renderer.UpdateDrawableSize(DevicePixels(_bounds.Size.Width), DevicePixels(_bounds.Size.Height), scale);
        // Rotation resizes the view with its controller.
        ObjC.SendULong(_view, "setAutoresizingMask:", UIKit.UIViewAutoresizingFlexibleWidth | UIKit.UIViewAutoresizingFlexibleHeight);
        ObjC.SendBool(_view, "setUserInteractionEnabled:", true);
        ObjC.SendBool(_view, "setMultipleTouchEnabled:", true);

        // UIKit has no API for the display's corner radius, but since iOS 26 a view filling the window with a
        // container-concentric corner configuration resolves its radii to the display's (the drawable isn't clipped).
        if (ReportsCornerRadii && ObjC.Class("UICornerConfiguration") is not 0 and var configurationClass && ObjC.Class("UICornerRadius") is not 0 and var radiusClass)
        {
            nint radius = ObjC.Send(radiusClass, "containerConcentricRadius");
            ObjC.Send(_view, "setCornerConfiguration:", ObjC.Send(configurationClass, "configurationWithRadius:", radius));
        }

        // Trackpad and mouse-wheel scrolling reach UIKit apps only through a pan recognizer that accepts scroll types;
        // with no touch types it never claims fingers, which keep reaching touchesBegan and GPUI's own recognizer.
        _scrollRecognizer = UIKit.SendObjectSelector(ObjC.Send(ObjC.Class("UIPanGestureRecognizer"), "alloc"), "initWithTarget:action:", _view, ObjC.Sel("handleScroll:"));
        ObjC.SendLong(_scrollRecognizer, "setAllowedScrollTypesMask:", UIKit.UIScrollTypeMaskAll);
        ObjC.Send(_scrollRecognizer, "setAllowedTouchTypes:", ObjC.NSArray([]));
        ObjC.SendBool(_scrollRecognizer, "setCancelsTouchesInView:", false);
        ObjC.Send(_view, "addGestureRecognizer:", _scrollRecognizer);

        // The leading-edge swipe is iOS's back gesture. The view, its delegate, lets it begin only when an element
        // claims it; it then cancels the touches it took over, so GPUI's recognizer abandons any pan it had started.
        _backRecognizer = UIKit.SendObjectSelector(ObjC.Send(ObjC.Class("UIScreenEdgePanGestureRecognizer"), "alloc"), "initWithTarget:action:", _view, ObjC.Sel("handleBackGesture:"));
        bool rightToLeft = ObjC.SendReturnLong(_view, "effectiveUserInterfaceLayoutDirection") == UIKit.UIUserInterfaceLayoutDirectionRightToLeft;
        ObjC.SendULong(_backRecognizer, "setEdges:", rightToLeft ? UIKit.UIRectEdgeRight : UIKit.UIRectEdgeLeft);
        ObjC.Send(_backRecognizer, "setDelegate:", _view);
        ObjC.Send(_view, "addGestureRecognizer:", _backRecognizer);

        _viewController = ObjC.Send(ObjC.Send(s_viewControllerClass, "alloc"), "init");
        s_byHandle[_viewController] = this;
        ObjC.Send(_viewController, "setView:", _view);
        ObjC.Send(_window, "setRootViewController:", _viewController);
        ObjC.Send(_window, "makeKeyAndVisible");

        // The hidden view UIKit routes keyboard text to.
        _textInput = new IosTextInputView(() => _inputHandler);
        ObjC.Send(_view, "addSubview:", _textInput.Handle);
        _ = options;
    }

    /// <summary>Registers with the application and starts observing the keyboard (Rust's <c>register</c>).</summary>
    public void Register()
    {
        _platform.Application.State.RegisterWindow(this);
        nint frameKey = UIKit.StringConstant("UIKeyboardFrameEndUserInfoKey");
        _keyboardObservers.Add(NotificationObserver.Observe(UIKit.StringConstant("UIKeyboardWillChangeFrameNotification"), 0, notification =>
        {
            nint userInfo = ObjC.Send(notification, "userInfo");
            nint frame = userInfo == 0 || frameKey == 0 ? 0 : ObjC.Send(userInfo, "objectForKey:", frameKey);
            if (frame != 0)
            {
                SetKeyboardHeight((float)ObjC.SendReturnRect(frame, "CGRectValue").Size.Height);
            }
        }));
        _keyboardObservers.Add(NotificationObserver.Observe(UIKit.StringConstant("UIKeyboardWillHideNotification"), 0, _ => SetKeyboardHeight(0)));
    }

    public PlatformWindowCallbacks Callbacks { get; } = new();

    public Bounds<Pixels> Bounds => _bounds;

    /// <summary>iOS windows always fill their screen (or their split of it on iPad).</summary>
    public WindowBounds WindowBounds => WindowBounds.Fullscreen(_bounds);

    public Size<Pixels> ContentSize => _bounds.Size;

    public float ScaleFactor => _scaleFactor;

    public WindowAppearance Appearance =>
        ObjC.SendReturnLong(ObjC.Send(_view, "traitCollection"), "userInterfaceStyle") == UIKit.UIUserInterfaceStyleDark
            ? WindowAppearance.Dark
            : WindowAppearance.Light;

    public Point<Pixels> MousePosition { get; private set; }

    public Modifiers Modifiers { get; private set; }

    public bool IsActive => ObjC.SendReturnBool(_window, "isKeyWindow");

    /// <summary>The backend doesn't track a pointer, so hover follows activation (as in Rust).</summary>
    public bool IsHovered => IsActive;

    public IPlatformAtlas SpriteAtlas => _renderer.Atlas;

    public WindowVisibility Visibility => _visibility;

    public bool IsMaximized => true;

    public GpuSpecs? GpuSpecs => _renderer.GpuSpecs;

    public WindowInsets Insets => KeyboardInsets.Compose(UIKit.SendReturnEdgeInsets(_view, "safeAreaInsets"), _keyboard.KeyboardHeight, DisplayCornerRadii());

    public BgraImage RenderToImage(Scene scene) =>
        _renderer.RenderToImage(scene, new Size<DevicePixels>(DevicePixels(_bounds.Size.Width), DevicePixels(_bounds.Size.Height)));

    public void SetTitle(string title)
    {
        // iOS windows have no titles.
    }

    public void Activate() => ObjC.Send(_window, "makeKeyAndVisible");

    public void Minimize()
    {
    }

    public void Zoom()
    {
    }

    public void ToggleFullscreen()
    {
    }

    public void Resize(Size<Pixels> size)
    {
        // iOS windows can't be resized by the app.
    }

    public void SetCursorStyle(CursorStyle style)
    {
    }

    /// <summary>The display link asks every window for a frame each refresh while the scene is in the foreground.</summary>
    public void RequestFrame()
    {
    }

    public void Draw(Scene scene)
    {
        if (!_disposed)
        {
            _renderer.UpdateDrawableSize(DevicePixels(_bounds.Size.Width), DevicePixels(_bounds.Size.Height), _scaleFactor);
            _renderer.Draw(scene);
        }
    }

    /// <summary>
    /// The window's text input handler changed (Rust's <c>set_input_handler</c>/<c>take_input_handler</c>). Losing the
    /// handler doesn't clear the field's identity: GPUI reports <see cref="TextInputStateChange.FocusLost"/> for that.
    /// </summary>
    public void SetInputHandler(IPlatformInputHandler? handler)
    {
        if (handler is not null)
        {
            _textInput.Session.SetInputField(handler.FocusId);
        }
        _inputHandler = handler;
        _textInput.Session.RefreshKeyboard();
    }

    public void ShowSoftKeyboard() => _textInput.Session.SetKeyboardVisible(true);

    public void HideSoftKeyboard() => _textInput.Session.SetKeyboardVisible(false);

    public void SetTextInputConfiguration(TextInputConfiguration configuration) => _textInput.Session.SetConfiguration(configuration);

    public void TextInputStateChanged(TextInputStateChange change) => _textInput.Session.StateChanged(change);

    // ---- IIosSceneWindow ---------------------------------------------------------------------------------------

    public void NotifyVisibilityChange(WindowVisibility visibility)
    {
        if (_visibility != visibility)
        {
            _visibility = visibility;
            Callbacks.VisibilityChange?.Invoke(visibility);
        }
    }

    public void NotifyActiveStatusChange(bool active)
    {
        // Hover follows activation; update it first so activation observers see both change.
        Callbacks.HoverStatusChange?.Invoke(active);
        Callbacks.ActiveStatusChange?.Invoke(active);
    }

    void IIosSceneWindow.RequestFrame()
    {
        if (_disposed)
        {
            return;
        }
        bool force = _forceNextFrame;
        _forceNextFrame = false;
        Callbacks.RequestFrame?.Invoke(new RequestFrameOptions { ForceRender = force });
    }

    /// <summary>UIKit reconnected the scene: move the window into it (Rust's <c>attach_to_scene</c>).</summary>
    public void AttachToScene(nint scene)
    {
        ObjC.Send(_window, "setWindowScene:", scene);
        ObjC.Send(_window, "makeKeyAndVisible");
        HandleLayoutChange();
    }

    /// <summary>Asks the root view controller to query <c>preferredStatusBarStyle</c> again.</summary>
    public void SetNeedsStatusBarAppearanceUpdate() => ObjC.Send(_viewController, "setNeedsStatusBarAppearanceUpdate");

    // ---- UIKit callbacks ---------------------------------------------------------------------------------------

    private void SetKeyboardHeight(float height)
    {
        if (_keyboard.SetKeyboardHeight(height))
        {
            NotifyInsetsChanged();
        }
    }

    private void NotifyInsetsChanged()
    {
        WindowInsets insets = Insets;
        _platform.Defer(() =>
        {
            if (!_disposed)
            {
                Callbacks.InsetsChanged?.Invoke(insets);
            }
        });
    }

    /// <summary>After UIKit laid the view out (rotation, split view, a new screen): the new size, scale and insets.</summary>
    private void HandleLayoutChange()
    {
        CGRect viewBounds = ObjC.SendReturnRect(_view, "bounds");
        nint screen = ObjC.Send(_window, "screen");
        DisplayId displayId = IosDisplay.IdOf(screen);
        if (displayId != _displayId)
        {
            _displayId = displayId;
            _platform.Defer(() => Callbacks.DisplayChanged?.Invoke());
        }
        float scale = (float)ObjC.SendReturnDouble(screen, "scale");
        var size = new Size<Pixels>((float)viewBounds.Size.Width, (float)viewBounds.Size.Height);
        NotifyInsetsChanged();
        if (!KeyboardInsets.LayoutChanged(_bounds.Size, _scaleFactor, size, scale))
        {
            return;
        }
        _bounds = new Bounds<Pixels>(default, size);
        _scaleFactor = scale;
        _renderer.UpdateDrawableSize(DevicePixels(size.Width), DevicePixels(size.Height), scale);
        _platform.Defer(() =>
        {
            if (!_disposed)
            {
                Callbacks.Resize?.Invoke(size, scale);
            }
        });
    }

    /// <summary>Port-only <see cref="Window.TouchSampleReplay"/>: read on the main thread by the touch callbacks.</summary>
    public void SetTouchSampleReplay(TouchSampleReplay replay) => _touchSampleReplay = replay;

    private void HandleTouches(nint touches, nint uiEvent)
    {
        nint all = ObjC.Send(touches, "allObjects");
        int count = (int)UIKit.SendReturnUInt(all, "count");
        double uptime = ObjC.SendReturnDouble(ObjC.Send(ObjC.Class("NSProcessInfo"), "processInfo"), "systemUptime");
        TimeSpan now = _platform.Dispatcher.Now;
        TouchSampleReplay replay = uiEvent == 0 ? TouchSampleReplay.None : _touchSampleReplay;
        for (int i = 0; i < count; i++)
        {
            // By default only the newest sample of each touch is delivered, as in Rust; the port-only replay adds UIKit's
            // coalesced samples before it and its predicted position.
            nint touch = UIKit.SendReturnObject(all, "objectAtIndex:", (nuint)i);
            TouchPhase phase = IosEvents.TouchPhaseFromNative(ObjC.SendReturnLong(touch, "phase"));
            int coalesced = (replay & TouchSampleReplay.Coalesced) != 0 && phase is TouchPhase.Moved or TouchPhase.Ended
                ? ReadSamples(ObjC.Send(uiEvent, "coalescedTouchesForTouch:", touch), ref _coalescedSamples, uptime, now)
                : 0;
            int predicted = (replay & TouchSampleReplay.Predicted) != 0 && phase == TouchPhase.Moved
                ? ReadSamples(ObjC.Send(uiEvent, "predictedTouchesForTouch:", touch), ref _predictedSamples, uptime, now)
                : 0;
            _touchEvents.Clear();
            IosEvents.AppendTouchSamples(
                IosEvents.TouchIdFromNative(touch), phase, Sample(touch, uptime, now),
                _coalescedSamples.AsSpan(0, coalesced), _predictedSamples.AsSpan(0, predicted), replay, _touchEvents);
            foreach (TouchEvent touchEvent in _touchEvents)
            {
                MousePosition = touchEvent.Position;
                if (_keyboard.HandleDismissTouch(touchEvent))
                {
                    HideSoftKeyboard();
                }
                DeliverInput(touchEvent);
            }
        }
        _touchEvents.Clear();
    }

    private TouchSample Sample(nint touch, double uptime, TimeSpan now)
    {
        CGPoint location = UIKit.SendReturnPoint(touch, "locationInView:", _view);
        return new TouchSample(
            new Point<Pixels>((float)location.X, (float)location.Y),
            IosEvents.TouchTimestamp(uptime, ObjC.SendReturnDouble(touch, "timestamp"), now),
            IosEvents.TouchForce(ObjC.SendReturnDouble(touch, "force"), ObjC.SendReturnDouble(touch, "maximumPossibleForce")));
    }

    /// <summary>Reads an <c>NSArray</c> of <c>UITouch</c> samples (nil reads as none) into a buffer grown as needed.</summary>
    private int ReadSamples(nint array, ref TouchSample[] buffer, double uptime, TimeSpan now)
    {
        int length = array == 0 ? 0 : (int)UIKit.SendReturnUInt(array, "count");
        if (length > buffer.Length)
        {
            buffer = new TouchSample[Math.Max(length, buffer.Length * 2)];
        }
        for (int i = 0; i < length; i++)
        {
            buffer[i] = Sample(UIKit.SendReturnObject(array, "objectAtIndex:", (nuint)i), uptime, now);
        }
        return length;
    }

    private void HandleScroll(nint recognizer)
    {
        CGPoint translation = UIKit.SendReturnPoint(recognizer, "translationInView:", _view);
        UIKit.SendPointObject(recognizer, "setTranslation:inView:", default, _view);
        CGPoint location = UIKit.SendReturnPoint(recognizer, "locationInView:", _view);
        if (IosEvents.ScrollEvent(ObjC.SendReturnLong(recognizer, "state"), translation, location, ObjC.SendReturnLong(recognizer, "modifierFlags")) is not { } scroll)
        {
            return;
        }
        MousePosition = scroll.Position;
        Modifiers = scroll.Modifiers;
        DeliverInput(scroll);
    }

    /// <summary>
    /// Offers a starting back gesture to GPUI; true if an element claimed it. UIKit needs the answer now, so this one
    /// event is dispatched synchronously; <c>gestureRecognizerShouldBegin:</c> runs from touch handling in the run loop,
    /// never inside a GPUI update.
    /// </summary>
    private bool BeginBackGesture(nint recognizer)
    {
        CGPoint location = UIKit.SendReturnPoint(recognizer, "locationInView:", _view);
        var start = new Point<Pixels>((float)location.X, (float)location.Y);
        bool claimed = !_disposed && Callbacks.Input?.Invoke(new BackGestureEvent(BackGesturePhase.Started, start, 0)) is { DefaultPrevented: true };
        _backGestureStart = claimed ? start : null;
        return claimed;
    }

    private void HandleBackGesture(nint recognizer)
    {
        if (_backGestureStart is not { } start)
        {
            return;
        }
        CGRect viewBounds = ObjC.SendReturnRect(_view, "bounds");
        bool fromRight = ObjC.SendReturnULong(recognizer, "edges") == UIKit.UIRectEdgeRight;
        BackGestureEvent? step = IosEvents.BackEvent(
            ObjC.SendReturnLong(recognizer, "state"),
            fromRight,
            viewBounds.Size.Width,
            UIKit.SendReturnPoint(recognizer, "translationInView:", _view).X,
            UIKit.SendReturnPoint(recognizer, "velocityInView:", _view).X,
            start);
        if (step is null)
        {
            return;
        }
        if (step.Phase is BackGesturePhase.Committed or BackGesturePhase.Cancelled)
        {
            _backGestureStart = null;
        }
        DeliverInput(step);
    }

    private void DeliverInput(PlatformInput input) => _platform.Defer(() =>
    {
        if (!_disposed)
        {
            Callbacks.Input?.Invoke(input);
        }
    });

    private static bool ReportsCornerRadiiFor(nint view) => ObjC.RespondsTo(view, "effectiveRadiusForCorner:");

    private bool ReportsCornerRadii => ReportsCornerRadiiFor(_view);

    /// <summary>The display's corner radii where UIKit resolves corner configurations (iOS 26), else zero.</summary>
    private Corners<Pixels> DisplayCornerRadii()
    {
        if (!ReportsCornerRadii)
        {
            return default;
        }
        Pixels Radius(ulong corner) => new((float)UIKit.SendReturnDouble(_view, "effectiveRadiusForCorner:", corner));
        return new Corners<Pixels>(
            Radius(UIKit.UIRectCornerTopLeft), Radius(UIKit.UIRectCornerTopRight), Radius(UIKit.UIRectCornerBottomRight), Radius(UIKit.UIRectCornerBottomLeft));
    }

    private int DevicePixels(Pixels logical) => Math.Max(1, (int)(logical.Value * _scaleFactor));

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _platform.Application.State.UnregisterWindow(this);
        foreach (NotificationObserver observer in _keyboardObservers)
        {
            observer.Dispose();
        }
        _keyboardObservers.Clear();
        _textInput.Dispose();
        s_byHandle.Remove(_view);
        s_byHandle.Remove(_viewController);
        ObjC.SendBool(_window, "setHidden:", true);
        ObjC.Send(_window, "setRootViewController:", 0);
        _renderer.Dispose();
        ObjC.Send(_scrollRecognizer, "release");
        ObjC.Send(_backRecognizer, "release");
        ObjC.Send(_view, "release");
        ObjC.Send(_viewController, "release");
        ObjC.Send(_window, "release");
    }

    // ---- Classes ------------------------------------------------------------------------------------------------

    private static IosWindow? Of(nint self) => s_byHandle.TryGetValue(self, out IosWindow? window) ? window : null;

    private static void RegisterClasses()
    {
        if (s_metalViewClass != 0)
        {
            return;
        }
        nint controller = ObjC.AllocateClass("UIViewController", "GPUIViewController");
        ObjC.AddMethod(controller, "preferredStatusBarStyle", (delegate* unmanaged<nint, nint, long>)&PreferredStatusBarStyle, "q@:");
        ObjC.AddMethod(controller, "viewDidLayoutSubviews", (delegate* unmanaged<nint, nint, void>)&ViewDidLayoutSubviews, "v@:");
        ObjC.objc_registerClassPair(controller);
        s_viewControllerClass = controller;

        nint view = ObjC.AllocateClass("UIView", "GPUIMetalView");
        ObjC.AddProtocol(view, "UIGestureRecognizerDelegate");
        ObjC.AddMethod(ObjC.object_getClass(view), "layerClass", (delegate* unmanaged<nint, nint, nint>)&LayerClass, "#@:");
        ObjC.AddMethod(view, "traitCollectionDidChange:", (delegate* unmanaged<nint, nint, nint, void>)&TraitCollectionDidChange, "v@:@");
        ObjC.AddMethod(view, "touchesBegan:withEvent:", (delegate* unmanaged<nint, nint, nint, nint, void>)&Touches, "v@:@@");
        ObjC.AddMethod(view, "touchesMoved:withEvent:", (delegate* unmanaged<nint, nint, nint, nint, void>)&Touches, "v@:@@");
        ObjC.AddMethod(view, "touchesEnded:withEvent:", (delegate* unmanaged<nint, nint, nint, nint, void>)&Touches, "v@:@@");
        ObjC.AddMethod(view, "touchesCancelled:withEvent:", (delegate* unmanaged<nint, nint, nint, nint, void>)&Touches, "v@:@@");
        ObjC.AddMethod(view, "handleScroll:", (delegate* unmanaged<nint, nint, nint, void>)&HandleScrollImpl, "v@:@");
        ObjC.AddMethod(view, "handleBackGesture:", (delegate* unmanaged<nint, nint, nint, void>)&HandleBackGestureImpl, "v@:@");
        ObjC.AddMethod(view, "gestureRecognizerShouldBegin:", (delegate* unmanaged<nint, nint, nint, byte>)&GestureRecognizerShouldBegin, UIKit.BoolEncoding + "@:@");
        ObjC.objc_registerClassPair(view);
        s_metalViewClass = view;
    }

    [UnmanagedCallersOnly]
    private static long PreferredStatusBarStyle(nint self, nint sel) =>
        StatusBar.Style == StatusBarContentStyle.Light ? UIKit.UIStatusBarStyleLightContent : UIKit.UIStatusBarStyleDarkContent;

    [UnmanagedCallersOnly]
    private static void ViewDidLayoutSubviews(nint self, nint sel)
    {
        ObjC.SendSuperVoid(self, ObjC.Class("UIViewController"), "viewDidLayoutSubviews");
        Of(self)?.HandleLayoutChange();
    }

    [UnmanagedCallersOnly]
    private static nint LayerClass(nint self, nint sel) => ObjC.Class("CAMetalLayer");

    /// <summary>This callback also covers iOS 15/16, before UIKit's trait-registration API.</summary>
    [UnmanagedCallersOnly]
    private static void TraitCollectionDidChange(nint self, nint sel, nint previous)
    {
        ObjC.SendSuperVoid(self, ObjC.Class("UIView"), "traitCollectionDidChange:", previous);
        if (Of(self) is { } window
            && ObjC.SendReturnBool(ObjC.Send(self, "traitCollection"), "hasDifferentColorAppearanceComparedToTraitCollection:", previous))
        {
            window._platform.Defer(() => window.Callbacks.AppearanceChanged?.Invoke());
        }
    }

    [UnmanagedCallersOnly]
    private static void Touches(nint self, nint sel, nint touches, nint uiEvent) => Of(self)?.HandleTouches(touches, uiEvent);

    [UnmanagedCallersOnly]
    private static void HandleScrollImpl(nint self, nint sel, nint recognizer) => Of(self)?.HandleScroll(recognizer);

    [UnmanagedCallersOnly]
    private static void HandleBackGestureImpl(nint self, nint sel, nint recognizer) => Of(self)?.HandleBackGesture(recognizer);

    /// <summary>Only the back-gesture recognizer has the view as its delegate.</summary>
    [UnmanagedCallersOnly]
    private static byte GestureRecognizerShouldBegin(nint self, nint sel, nint recognizer) =>
        Of(self)?.BeginBackGesture(recognizer) == true ? (byte)1 : (byte)0;
}
