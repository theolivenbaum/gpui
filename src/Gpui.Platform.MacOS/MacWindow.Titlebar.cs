using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gpui.Platform.MacOS;

// The titlebar and its traffic lights (Rust's `move_traffic_light`, `update_native_titlebar_visibility`, the full-screen
// delegate methods, `titlebar_double_click` and `_opaqueRectForWindowMoveWhenInTitlebar`). UNTESTED on macOS.
internal sealed unsafe partial class MacWindow
{
    private Point<Pixels>? _trafficLightPosition;
    private TrafficLightFrames? _trafficLightFrames;
    private TrafficLightFrames? _preFullscreenTrafficLightFrames;
    private bool _transparentTitlebar;
    private bool _isExitingFullscreen;
    private bool _appOwnsTitlebarDrag;
    private bool _isResizable;
    private bool _isMinimizable;

    private void InitTitlebar(WindowOptions options)
    {
        _trafficLightPosition = options.Titlebar?.TrafficLightPosition;
        _transparentTitlebar = options.Titlebar is null || options.Titlebar.AppearsTransparent;
        _appOwnsTitlebarDrag = options.AppOwnsTitlebarDrag;
        _isResizable = options.IsResizable;
        _isMinimizable = options.IsMinimizable;
    }

    /// <summary>
    /// Hides or shows the titlebar container (the close button's superview's superview), traffic lights included, like
    /// Rust's <c>set_native_titlebar_visibility</c>. AppKit lays the titlebar out again on resizes, activation, title and
    /// appearance changes, so <see cref="MoveTrafficLight"/> re-applies it at each of those, as Rust does.
    /// </summary>
    public void SetNativeTitlebarVisibility(bool visible)
    {
        _nativeTitlebarVisible = visible;
        UpdateNativeTitlebarVisibility();
    }

    public void SetTrafficLightPosition(Point<Pixels> position)
    {
        _trafficLightPosition = position;
        MoveTrafficLight();
    }

    public void SetEdited(bool edited)
    {
        ObjC.SendBool(_window, "setDocumentEdited:", edited);
        // Changing the document edited state resets the traffic light position, so it is moved again (as in Rust).
        MoveTrafficLight();
    }

    public void StartWindowMove()
    {
        // Rust drags with the event being handled; the port applies input right after `sendEvent:`, so that is still it.
        nint app = ObjC.Send(ObjC.Class("NSApplication"), "sharedApplication");
        nint evt = ObjC.Send(app, "currentEvent");
        if (evt != 0)
        {
            ObjC.Send(_window, "performWindowDragWithEvent:", evt);
        }
    }

    public void TitlebarDoubleClick()
    {
        // Deferred, as Rust spawns it: the press that asked for it is still being dispatched.
        Defer(() =>
        {
            if (_disposed)
            {
                return;
            }
            nint defaults = ObjC.Send(ObjC.Class("NSUserDefaults"), "standardUserDefaults");
            nint domain = ObjC.Send(defaults, "persistentDomainForName:", ObjC.NSString("NSGlobalDomain"));
            nint value = domain == 0 ? 0 : ObjC.Send(domain, "objectForKey:", ObjC.NSString("AppleActionOnDoubleClick"));
            string? setting = ObjC.IsKindOf(value, "NSString") ? ObjC.ToManagedString(value) : null;
            TitlebarDoubleClickAction action = MacTitlebar.DoubleClickAction(setting);
            if (!MacTitlebar.Allows(action, _isResizable, _isMinimizable))
            {
                return;
            }
            switch (action)
            {
                case TitlebarDoubleClickAction.Minimize:
                    ObjC.Send(_window, "miniaturize:", 0);
                    break;
                case TitlebarDoubleClickAction.Fill when ObjC.RespondsTo(_window, "_zoomFill:"):
                    // Unlike `zoom:`, AppKit's private Fill action honors "Tiled windows have margins".
                    ObjC.Send(_window, "_zoomFill:", 0);
                    break;
                case TitlebarDoubleClickAction.Fill or TitlebarDoubleClickAction.Zoom:
                    ObjC.Send(_window, "zoom:", 0);
                    break;
                case TitlebarDoubleClickAction.None:
                    break;
            }
        });
    }

    private bool IsFullscreen => (ObjC.SendReturnULong(_window, "styleMask") & MacTitlebar.FullScreen) != 0;

    private void UpdateNativeTitlebarVisibility()
    {
        nint close = ObjC.SendReturnObject(_window, "standardWindowButton:", 0); // NSWindowCloseButton
        if (close != 0 && TitlebarContainer(close) is var container and not 0)
        {
            ObjC.SendBool(container, "setHidden:", !_nativeTitlebarVisible);
        }
    }

    /// <summary>The close button's superview's superview: the view AppKit keeps the titlebar in.</summary>
    private static nint TitlebarContainer(nint closeButton)
    {
        nint buttons = ObjC.Send(closeButton, "superview");
        return buttons == 0 ? 0 : ObjC.Send(buttons, "superview");
    }

    private bool TryGetTrafficLightButtons(out nint close, out nint minimize, out nint zoom)
    {
        // AppKit can recreate the standard buttons, so the live views are fetched for each layout pass.
        close = ObjC.SendReturnObject(_window, "standardWindowButton:", 0);
        minimize = ObjC.SendReturnObject(_window, "standardWindowButton:", 1);
        zoom = ObjC.SendReturnObject(_window, "standardWindowButton:", 2);
        return close != 0 && minimize != 0 && zoom != 0;
    }

    private static CGRectValue Frame(nint view)
    {
        CGRect r = ObjC.SendReturnRect(view, "frame");
        return new CGRectValue(r.Origin.X, r.Origin.Y, r.Size.Width, r.Size.Height);
    }

    private static CGRect ToRect(CGRectValue r) => new(r.X, r.Y, r.Width, r.Height);

    /// <summary>Rust's <c>move_traffic_light</c>: re-applies the titlebar's visibility, then the custom button position.</summary>
    private void MoveTrafficLight()
    {
        if (_disposed)
        {
            return;
        }
        if (!_nativeTitlebarVisible)
        {
            UpdateNativeTitlebarVisibility();
        }
        if (_trafficLightPosition is not { } position)
        {
            return;
        }
        if (IsFullscreen && !_isExitingFullscreen)
        {
            RestoreTrafficLight();
            return;
        }
        _trafficLightFrames ??= CaptureTrafficLightFrames();
        if (_trafficLightFrames is null || !TryGetTrafficLightButtons(out nint close, out nint minimize, out nint zoom))
        {
            return;
        }
        nint container = TitlebarContainer(close);
        if (container == 0)
        {
            return;
        }
        double windowHeight = ObjC.SendReturnRect(_window, "frame").Size.Height;
        TrafficLightLayout layout = MacTitlebar.LayOutTrafficLights(position, Frame(container), Frame(close), Frame(minimize), windowHeight);
        ObjC.SendRect(container, "setFrame:", ToRect(layout.Titlebar));
        ObjC.SendPoint(close, "setFrameOrigin:", new CGPoint(layout.Close.X, layout.Close.Y));
        ObjC.SendPoint(minimize, "setFrameOrigin:", new CGPoint(layout.Minimize.X, layout.Minimize.Y));
        ObjC.SendPoint(zoom, "setFrameOrigin:", new CGPoint(layout.Zoom.X, layout.Zoom.Y));
        UpdateTracking(container, close, minimize, zoom);
    }

    private TrafficLightFrames? CaptureTrafficLightFrames()
    {
        if (!TryGetTrafficLightButtons(out nint close, out nint minimize, out nint zoom) || TitlebarContainer(close) is var container && container == 0)
        {
            return null;
        }
        return new TrafficLightFrames(Frame(container), Frame(close), Frame(minimize), Frame(zoom));
    }

    /// <summary>Rust's <c>restore_traffic_light</c>: puts the buttons and container back where AppKit had them.</summary>
    private void RestoreTrafficLight()
    {
        if (_trafficLightFrames is not { } frames)
        {
            return;
        }
        _trafficLightFrames = null;
        if (!TryGetTrafficLightButtons(out nint close, out nint minimize, out nint zoom))
        {
            return;
        }
        nint container = TitlebarContainer(close);
        if (container == 0)
        {
            return;
        }
        ObjC.SendRect(close, "setFrame:", ToRect(frames.Close));
        ObjC.SendRect(minimize, "setFrame:", ToRect(frames.Minimize));
        ObjC.SendRect(zoom, "setFrame:", ToRect(frames.Zoom));
        ObjC.SendRect(container, "setFrame:", ToRect(frames.Titlebar));
        UpdateTracking(container, close, minimize, zoom);
    }

    private static void UpdateTracking(nint container, nint close, nint minimize, nint zoom)
    {
        ObjC.Send(container, "updateTrackingAreas");
        ObjC.Send(close, "updateTrackingAreas");
        ObjC.Send(minimize, "updateTrackingAreas");
        ObjC.Send(zoom, "updateTrackingAreas");
        // The frame view tracks hover over the rect the buttons had when it last built its tracking areas; its private
        // `_updateMouseTracking` rebuilds that rect, or the glyphs flicker where the old and new rects don't overlap.
        nint frameView = ObjC.Send(container, "superview");
        if (frameView != 0 && ObjC.RespondsTo(frameView, "_updateMouseTracking"))
        {
            ObjC.Send(frameView, "_updateMouseTracking");
        }
    }

    /// <summary>On macOS 15.3 and later a full-screen titlebar is opaque, as Rust's <c>apply_fullscreen_titlebar_opacity</c>.</summary>
    private void ApplyFullscreenTitlebarOpacity()
    {
        if (OperatingSystem.IsMacOSVersionAtLeast(15, 3))
        {
            ObjC.SendBool(_window, "setTitlebarAppearsTransparent:", false);
        }
    }

    private void RestoreWindowedTitlebarTransparency()
    {
        if (OperatingSystem.IsMacOSVersionAtLeast(15, 3) && _transparentTitlebar)
        {
            ObjC.SendBool(_window, "setTitlebarAppearsTransparent:", true);
        }
    }

    // ---- Objective-C methods ----------------------------------------------------------------

    private static void AddTitlebarMethods(nint viewClass, nint delegateClass)
    {
        ObjC.AddMethod(viewClass, "_opaqueRectForWindowMoveWhenInTitlebar", (delegate* unmanaged<nint, nint, CGRect>)&OpaqueRectForWindowMoveWhenInTitlebar, "{CGRect={CGPoint=dd}{CGSize=dd}}@:");
        ObjC.AddMethod(viewClass, "viewDidChangeEffectiveAppearance", (delegate* unmanaged<nint, nint, void>)&ViewDidChangeEffectiveAppearance, "v@:");
        ObjC.AddMethod(delegateClass, "windowDidChangeOcclusionState:", (delegate* unmanaged<nint, nint, nint, void>)&WindowDidChangeOcclusionState, "v@:@");
        ObjC.AddMethod(delegateClass, "windowWillEnterFullScreen:", (delegate* unmanaged<nint, nint, nint, void>)&WindowWillEnterFullScreen, "v@:@");
        ObjC.AddMethod(delegateClass, "windowDidFailToEnterFullScreen:", (delegate* unmanaged<nint, nint, nint, void>)&WindowDidFailToEnterFullScreen, "v@:@");
        ObjC.AddMethod(delegateClass, "windowWillExitFullScreen:", (delegate* unmanaged<nint, nint, nint, void>)&WindowWillExitFullScreen, "v@:@");
        ObjC.AddMethod(delegateClass, "windowDidFailToExitFullScreen:", (delegate* unmanaged<nint, nint, nint, void>)&WindowDidFailToExitFullScreen, "v@:@");
        ObjC.AddMethod(delegateClass, "windowDidExitFullScreen:", (delegate* unmanaged<nint, nint, nint, void>)&WindowDidExitFullScreen, "v@:@");
    }

    /// <summary>
    /// Which region of the view AppKit treats as app-owned titlebar content. With <see cref="WindowOptions.AppOwnsTitlebarDrag"/>
    /// the whole view is, so AppKit neither drags the window from the titlebar nor delays titlebar clicks to tell double
    /// clicks apart (the macOS 27 delay); such windows move through <see cref="StartWindowMove"/>. Otherwise none of it is,
    /// and AppKit's own titlebar dragging works. Independent of <c>isMovable</c>, so the Window menu's tiling items stay.
    /// </summary>
    [UnmanagedCallersOnly]
    private static CGRect OpaqueRectForWindowMoveWhenInTitlebar(nint self, nint sel) =>
        s_byHandle.TryGetValue(self, out MacWindow? window) && window._appOwnsTitlebarDrag
            ? ObjC.SendReturnRect(self, "bounds")
            : default;

    [UnmanagedCallersOnly]
    private static void ViewDidChangeEffectiveAppearance(nint self, nint sel)
    {
        if (s_byHandle.TryGetValue(self, out MacWindow? window))
        {
            window.Defer(() => window.Callbacks.AppearanceChanged?.Invoke());
            // AppKit can lay the standard buttons out again as it applies an appearance.
            window.MoveTrafficLight();
        }
    }

    [UnmanagedCallersOnly]
    private static void WindowDidChangeOcclusionState(nint self, nint sel, nint notification)
    {
        if (s_byHandle.TryGetValue(self, out MacWindow? window) && (ObjC.SendReturnULong(window._window, "occlusionState") & 2) != 0)
        {
            window.MoveTrafficLight();
        }
    }

    [UnmanagedCallersOnly]
    private static void WindowWillEnterFullScreen(nint self, nint sel, nint notification)
    {
        if (s_byHandle.TryGetValue(self, out MacWindow? window))
        {
            window._isExitingFullscreen = false;
            window._preFullscreenTrafficLightFrames = window._trafficLightFrames;
            window.RestoreTrafficLight();
            window.ApplyFullscreenTitlebarOpacity();
        }
    }

    [UnmanagedCallersOnly]
    private static void WindowDidFailToEnterFullScreen(nint self, nint sel, nint notification)
    {
        if (s_byHandle.TryGetValue(self, out MacWindow? window))
        {
            window.RestoreWindowedTitlebarTransparency();
            window._trafficLightFrames = window._preFullscreenTrafficLightFrames;
            window._preFullscreenTrafficLightFrames = null;
            window.MoveTrafficLight();
        }
    }

    [UnmanagedCallersOnly]
    private static void WindowWillExitFullScreen(nint self, nint sel, nint notification)
    {
        if (s_byHandle.TryGetValue(self, out MacWindow? window))
        {
            window._isExitingFullscreen = true;
            window.RestoreWindowedTitlebarTransparency();
            window.MoveTrafficLight();
        }
    }

    [UnmanagedCallersOnly]
    private static void WindowDidFailToExitFullScreen(nint self, nint sel, nint notification)
    {
        if (s_byHandle.TryGetValue(self, out MacWindow? window))
        {
            window._isExitingFullscreen = false;
            if (window.IsFullscreen)
            {
                window.ApplyFullscreenTitlebarOpacity();
            }
            window.RestoreTrafficLight();
        }
    }

    [UnmanagedCallersOnly]
    private static void WindowDidExitFullScreen(nint self, nint sel, nint notification)
    {
        if (s_byHandle.TryGetValue(self, out MacWindow? window))
        {
            window._isExitingFullscreen = false;
            // Moving the buttons during the transition captured their full-screen frames; the windowed ones are kept
            // for the next entry.
            window._trafficLightFrames = window._preFullscreenTrafficLightFrames;
            window._preFullscreenTrafficLightFrames = null;
            window.MoveTrafficLight();
        }
    }
}
