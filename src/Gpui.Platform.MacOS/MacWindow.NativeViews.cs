using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gpui.Platform.MacOS;

// Native views: platform views composited beneath the window's GPUI content (Rust's `window/native_views.rs`).
//
// GPUI's focus decides which view receives keyboard input: the window's first responder is the native view whose handle
// GPUI has focused, and GPUI's own view otherwise. The overrides here keep AppKit from moving it anywhere else, except
// when the user clicks into a native view. A native view with keyboard input sees each key press first; GPUI is only
// offered a key ahead of it for a pending or reserved binding, and otherwise receives the keys no view used, as AppKit
// passes them back up.
//
// As in Rust, the presses and keys routed here reach GPUI synchronously from `sendEvent:` (the run loop's, never inside
// an app update), because AppKit needs to know whether GPUI kept them; anything the port queued before is applied first,
// so input stays in order. UNTESTED on macOS; the decisions are in NativeViewRouting.cs and tested everywhere.
internal sealed unsafe partial class MacWindow
{
    private const long NSWindowBelow = -1;
    private const ulong NSEventTypeLeftMouseDown = 1, NSEventTypeLeftMouseUp = 2, NSEventTypeRightMouseDown = 3, NSEventTypeRightMouseUp = 4,
        NSEventTypeMouseMoved = 5, NSEventTypeKeyDown = 10, NSEventTypeKeyUp = 11, NSEventTypeFlagsChanged = 12,
        NSEventTypeOtherMouseDown = 25, NSEventTypeOtherMouseUp = 26;

    private static nint s_windowClass;
    private static nint s_containerClass;

    private sealed class AttachedView(NativeViewId id, nint view, nint container)
    {
        public NativeViewId Id { get; } = id;
        /// <summary>The app's view, retained while attached.</summary>
        public nint View { get; } = view;
        /// <summary>The view's superview, which clips it to its element's content mask.</summary>
        public nint Container { get; } = container;
        /// <summary>Where the view was last placed, or null while it is hidden.</summary>
        public NativeViewPlacement? Placement { get; set; }
    }

    private readonly List<AttachedView> _attachedViews = [];
    private NativeViewId? _focusedNativeView;
    private NativeViewId? _clickedNativeView;
    private NativeViewId? _declinedNativeView;
    private bool _reconcilingFirstResponder;
    private bool _deliveringPressKeptByGpui;
    private readonly ButtonsPressedInView _buttonsPressedInView = new();
    private readonly List<ushort> _keysTakenBeforeView = [];
    private bool _pointerOverNativeView;
    private bool _drewSincePointerCheck;
    private bool _routingKeyEquivalent;
    private bool _deliveringKeyDown;
    private nint _passedUpKeyEquivalent;
    private readonly List<NativeViewId> _nativeViewStacking = [];
    private readonly List<NativeViewId> _sceneStacking = [];
    private Rgba? _nativeViewBackground;
    private Modifiers? _lastModifiersBesideView;
    private Func<Point<Pixels>, NativeViewId?>? _hitTestNativeView;
    private Action<NativeViewId>? _nativeViewFocused;
    private Func<KeyDownEvent, bool>? _keyDownBeforeNativeView;
    private readonly WindowBackgroundAppearance _backgroundAppearance;

    // ---- IPlatformWindow --------------------------------------------------------------------

    /// <summary>Adds <paramref name="view"/> beneath the GPUI view, in a clipping container, hidden until a scene shows it.</summary>
    public IDisposable? AttachNativeView(NativeViewId id, nint view)
    {
        if (view == 0 || _disposed || !ObjC.IsKindOf(view, "NSView"))
        {
            return null;
        }
        ObjC.Send(view, "retain");
        nint container = ObjC.Send(ObjC.Send(s_containerClass, "alloc"), "init");
        ObjC.SendBool(container, "setClipsToBounds:", true);
        ObjC.SendBool(container, "setHidden:", true);
        ObjC.Send(container, "addSubview:", view);
        AppKit.SendAddSubview(_contentView, container, NSWindowBelow, _view);
        _attachedViews.Add(new AttachedView(id, view, container));
        return new Attachment(this, id);
    }

    private sealed class Attachment(MacWindow window, NativeViewId id) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                window.DetachNativeView(id);
            }
        }
    }

    private void DetachNativeView(NativeViewId id)
    {
        int index = _attachedViews.FindIndex(a => a.Id == id);
        if (index < 0)
        {
            return;
        }
        if (_focusedNativeView == id)
        {
            _focusedNativeView = null;
        }
        AttachedView attached = _attachedViews[index];
        _attachedViews.RemoveAt(index);
        if (!_disposed)
        {
            // AppKit would otherwise hand first responder to the window itself.
            GiveUpFirstResponder(attached.View);
        }
        ObjC.Send(attached.Container, "removeFromSuperview");
        ObjC.Send(attached.View, "removeFromSuperview");
        ObjC.Send(attached.Container, "release");
        ObjC.Send(attached.View, "release");
    }

    public void SetFocusedNativeView(NativeViewId? id)
    {
        if (_focusedNativeView != id)
        {
            _declinedNativeView = null;
        }
        _focusedNativeView = id;
        ReconcileFirstResponder();
    }

    public void OnHitTestNativeView(Func<Point<Pixels>, NativeViewId?> callback) => _hitTestNativeView = callback;

    public void OnNativeViewFocused(Action<NativeViewId> callback) => _nativeViewFocused = callback;

    public void OnKeyDownBeforeNativeView(Func<KeyDownEvent, bool> callback) => _keyDownBeforeNativeView = callback;

    /// <summary>
    /// Whether the window is routing the current key equivalent itself (Rust's <c>is_routing_key_equivalent</c>), when a
    /// GPUI view <c>performKeyEquivalent:</c> override must not also handle it. The port's view has no such override yet
    /// (key equivalents reach it as <c>keyDown:</c>); one added with NSTextInputClient has to check this.
    /// </summary>
    internal bool IsRoutingKeyEquivalent => _routingKeyEquivalent;

    /// <summary>Whether a native view sets the cursor, because the pointer is over it (the GPUI view lies over every native view).</summary>
    private bool NativeViewSetsCursor => _pointerOverNativeView && IsShowingAnyNativeView;

    private bool IsShowingAnyNativeView => _attachedViews.Exists(a => a.Placement is not null);

    private AttachedView? Shown(NativeViewId id) => _attachedViews.Find(a => a.Id == id && a.Placement is not null);

    private FocusedNativeView? FocusedView =>
        _focusedNativeView is { } id ? new FocusedNativeView(id, Shown(id) is not null, _declinedNativeView == id) : null;

    // ---- Drawing ------------------------------------------------------------------------------

    /// <summary>
    /// Moves, shows, hides and restacks the attached views for the scene being drawn (Rust's <c>plan_layout</c>,
    /// <c>update_background</c>, <c>scene_drawn</c> and <c>apply_layout</c>).
    /// </summary>
    private void LayOutNativeViews(Scene scene)
    {
        UpdateNativeViewBackground(scene);
        // A scene that shows no view can only take the pointer off one.
        _drewSincePointerCheck = _pointerOverNativeView || scene.NativeViews.Count > 0;
        if (_attachedViews.Count == 0)
        {
            return;
        }
        double scale = ScaleFactor;
        CGRectValue gpuiFrame = Frame(_view);
        bool changed = false;
        foreach (AttachedView attached in _attachedViews)
        {
            NativeViewPlacement? placement = null;
            foreach (PaintNativeView painted in scene.NativeViews)
            {
                if (painted.Id == attached.Id)
                {
                    placement = NativeViewPlacement.Create(painted.Bounds, painted.ContentMask.Bounds, scale, gpuiFrame);
                    break;
                }
            }
            if (attached.Placement == placement)
            {
                continue;
            }
            changed = true;
            attached.Placement = placement;
            if (placement is { } p)
            {
                ObjC.SendRect(attached.Container, "setFrame:", ToRect(p.Container));
                ObjC.SendRect(attached.View, "setFrame:", ToRect(p.View));
                ObjC.SendBool(attached.Container, "setHidden:", false);
            }
            else
            {
                GiveUpFirstResponder(attached.View);
                ObjC.SendBool(attached.Container, "setHidden:", true);
            }
        }

        NativeViewRouting.SceneStacking(scene.NativeViews, _sceneStacking);
        if (!_sceneStacking.SequenceEqual(_nativeViewStacking))
        {
            changed = true;
            _nativeViewStacking.Clear();
            _nativeViewStacking.AddRange(_sceneStacking);
            Restack();
        }
        if (changed)
        {
            // A view GPUI focused while it was hidden can take keyboard input now.
            ReconcileFirstResponder();
        }
    }

    private void Restack()
    {
        var frontToBack = new List<nint>(_nativeViewStacking.Count);
        for (int i = _nativeViewStacking.Count - 1; i >= 0; i--)
        {
            if (_attachedViews.Find(a => a.Id == _nativeViewStacking[i]) is { } attached)
            {
                frontToBack.Add(attached.Container);
            }
        }
        if (frontToBack.Count <= 1)
        {
            return;
        }
        nint subviews = ObjC.Send(_contentView, "subviews");
        int count = (int)ObjC.SendReturnULong(subviews, "count");
        var current = new List<nint>(count);
        for (int i = 0; i < count; i++)
        {
            current.Add(ObjC.SendReturnObject(subviews, "objectAtIndex:", (ulong)i));
        }
        var stacking = new StackingContext(_view, frontToBack, [.. _attachedViews.Select(a => a.Container)], current);
        GCHandle handle = GCHandle.Alloc(stacking);
        try
        {
            // SAFETY: the comparison only reads the context, which the handle keeps alive for the call; sorting reorders the
            // subviews in place, so none of them leaves the window.
            AppKit.SendSortSubviews(_contentView, &CompareStacking, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }
    }

    private sealed record StackingContext(nint GpuiView, List<nint> FrontToBack, List<nint> Attached, List<nint> Current);

    [UnmanagedCallersOnly]
    private static long CompareStacking(nint first, nint second, nint context)
    {
        var stacking = (StackingContext)GCHandle.FromIntPtr(context).Target!;
        return NativeViewRouting.CompareStacking(first, second, stacking.GpuiView, stacking.FrontToBack, stacking.Attached, stacking.Current);
    }

    /// <summary>
    /// Shows the scene's native view background behind the window's content (Rust's <c>update_background</c>): a view's
    /// frame change reaches the screen a frame or two before the scene that moves its opening, which briefly uncovers the
    /// window's background. The color stays until a scene without native views is drawn.
    /// </summary>
    private void UpdateNativeViewBackground(Scene scene)
    {
        // The background of a transparent or blurred window is meant to show through.
        if (_backgroundAppearance != WindowBackgroundAppearance.Opaque)
        {
            return;
        }
        Rgba? background = null;
        for (int i = scene.NativeViews.Count - 1; i >= 0; i--)
        {
            Rgba color = scene.NativeViews[i].Background.ToRgba();
            if (color.A > 0)
            {
                background = color;
                break;
            }
        }
        if (_nativeViewBackground == background)
        {
            return;
        }
        _nativeViewBackground = background;
        Rgba c = background ?? default;
        ObjC.Send(_window, "setBackgroundColor:", AppKit.SendColor(c.R, c.G, c.B, 1));
    }

    /// <summary>
    /// Looks again for whether the pointer is over a native view if a scene was drawn since it last moved (Rust's
    /// <c>check_pointer_after_frame</c>); after the frame, because finding what is under the pointer calls back into the window.
    /// </summary>
    private void CheckPointerAfterFrame()
    {
        if (!_drewSincePointerCheck)
        {
            return;
        }
        _drewSincePointerCheck = false;
        UpdatePointerOverView(ObjC.SendReturnPoint(_window, "mouseLocationOutsideOfEventStream"));
    }

    // ---- First responder ------------------------------------------------------------------------

    /// <summary>What <paramref name="responder"/> is to this window.</summary>
    private InputHolder Holder(nint responder)
    {
        if (responder == 0 || responder == _window)
        {
            return InputHolder.Window;
        }
        if (responder == _view)
        {
            return InputHolder.GpuiView;
        }
        return Containing(responder) is { } id ? InputHolder.NativeView(id) : InputHolder.Other;
    }

    /// <summary>The attached view that contains <paramref name="responder"/> (attached views are assumed not to nest).</summary>
    private NativeViewId? Containing(nint responder)
    {
        if (responder == 0 || !ObjC.IsKindOf(responder, "NSView"))
        {
            return null;
        }
        foreach (AttachedView attached in _attachedViews)
        {
            if (ObjC.SendReturnBool(responder, "isDescendantOf:", attached.View))
            {
                return attached.Id;
            }
        }
        return null;
    }

    /// <summary>
    /// Makes the window's first responder match the view GPUI has focused (Rust's <c>reconcile_first_responder</c>). A
    /// responder GPUI didn't attach, such as a titlebar control, keeps keyboard input.
    /// </summary>
    private void ReconcileFirstResponder()
    {
        // The window is asked to move first responder, and reconciles again as it does; this call sees to what's left.
        if (_reconcilingFirstResponder || _disposed)
        {
            return;
        }
        _reconcilingFirstResponder = true;
        try
        {
            // One request gives keyboard input to the focused view, a second returns it to the GPUI view if that view
            // declined. Nothing takes a third, so a responder that never settles can't keep this going.
            for (int i = 0; i < 2 && RequestFirstResponderForFocus(); i++)
            {
            }
        }
        finally
        {
            _reconcilingFirstResponder = false;
        }
    }

    private bool RequestFirstResponderForFocus()
    {
        InputHolder current = Holder(ObjC.Send(_window, "firstResponder"));
        if (NativeViewRouting.InputTargetForFocus(FocusedView, current) is not { } target)
        {
            return false;
        }
        nint responder;
        if (target.NativeView is { } id)
        {
            if (Shown(id) is not { } attached)
            {
                return false;
            }
            responder = attached.View;
        }
        else
        {
            responder = _view;
        }
        ObjC.SendReturnBool(_window, "makeFirstResponder:", responder);
        return true;
    }

    /// <summary>Returns first responder to the GPUI view if it is inside <paramref name="view"/>.</summary>
    private void GiveUpFirstResponder(nint view)
    {
        nint current = ObjC.Send(_window, "firstResponder");
        if (ObjC.IsKindOf(current, "NSView") && ObjC.SendReturnBool(current, "isDescendantOf:", view))
        {
            ObjC.SendReturnBool(_window, "makeFirstResponder:", _view);
        }
    }

    // ---- Input routing ----------------------------------------------------------------------------

    /// <summary>Asks GPUI which shown native view, if any, a point in window coordinates reaches.</summary>
    private NativeViewId? HitTestNativeView(CGPoint positionInWindow)
    {
        if (!IsShowingAnyNativeView || _deliveringPressKeptByGpui || _hitTestNativeView is not { } callback)
        {
            return null;
        }
        // Taken out for the call, so a hit test AppKit asks for meanwhile finds nothing, as Rust's try_lock does.
        _hitTestNativeView = null;
        NativeViewId? id;
        try
        {
            CGPoint local = ObjC.SendConvertPoint(_view, positionInWindow, 0);
            id = callback(new Point<Pixels>((float)local.X, (float)local.Y));
        }
        finally
        {
            _hitTestNativeView = callback;
        }
        return id is { } found && Shown(found) is not null ? found : null;
    }

    /// <summary>The native view AppKit delivers a press at this position to, if any (it may have something in front of it).</summary>
    private NativeViewId? NativeViewUnderPress(CGPoint positionInWindow)
    {
        nint contentView = ObjC.Send(_window, "contentView");
        if (contentView == 0)
        {
            return null;
        }
        // The view around the content view holds the titlebar's controls too; it has no superview, so it is asked in the
        // window's coordinates.
        nint frameView = ObjC.Send(contentView, "superview");
        nint recipient = ObjC.SendHitTest(frameView != 0 ? frameView : contentView, positionInWindow);
        return Containing(recipient);
    }

    /// <summary>Notes whether the pointer is over a native view, and has AppKit rebuild the GPUI view's cursor when that changes.</summary>
    private void UpdatePointerOverView(CGPoint positionInWindow)
    {
        bool over = HitTestNativeView(positionInWindow) is not null;
        if (_pointerOverNativeView == over)
        {
            return;
        }
        _pointerOverNativeView = over;
        ObjC.Send(_window, "invalidateCursorRectsForView:", _view);
        if (!over)
        {
            // The port sets the cursor directly rather than through cursor rects; give GPUI's back.
            CursorStyle style = _cursor;
            _cursor = CursorStyle.None;
            SetCursorStyle(style);
        }
    }

    /// <summary>Applies queued input first, then dispatches <paramref name="input"/> in GPUI now.</summary>
    private DispatchEventResult? DispatchNow(PlatformInput input)
    {
        ApplyPendingEvents();
        return Callbacks.Input?.Invoke(input);
    }

    /// <summary>Dispatches input in GPUI, and returns whether GPUI used it.</summary>
    private bool PassInputToGpui(PlatformInput input) => DispatchNow(input) is { Propagate: false };

    /// <summary>Dispatches a press over a native view in GPUI, and returns whether an element in front of the view kept it.</summary>
    private bool GpuiKeepsPress(PlatformInput mouseDown) => DispatchNow(mouseDown) is { } result && (!result.Propagate || result.DefaultPrevented);

    /// <summary>Offers GPUI a key press the native view hasn't seen, and returns whether GPUI used it.</summary>
    private bool OfferKeyDownBeforeNativeView(KeyDownEvent keyDown)
    {
        if (_keyDownBeforeNativeView is not { } callback)
        {
            return false;
        }
        ApplyPendingEvents();
        return callback(keyDown);
    }

    /// <summary>The key press <paramref name="evt"/> describes, if a native view would receive it.</summary>
    private KeyDownEvent? KeyDownForNativeView(nint evt)
    {
        if (ObjC.SendReturnULong(evt, "type") != NSEventTypeKeyDown || _attachedViews.Count == 0)
        {
            return null;
        }
        // AppKit can move first responder without asking the window, such as when the responder leaves the view
        // hierarchy. The press belongs to the view GPUI has focused, so first responder goes back to it first.
        if (_focusedNativeView is { } focused && Shown(focused) is not null)
        {
            ReconcileFirstResponder();
        }
        if (Containing(ObjC.Send(_window, "firstResponder")) is null)
        {
            return null;
        }
        return ToPlatformInput(evt) as KeyDownEvent;
    }

    private void NoteKeyTakenBeforeView(ushort keyCode, bool taken)
    {
        _keysTakenBeforeView.Remove(keyCode);
        if (taken)
        {
            _keysTakenBeforeView.Add(keyCode);
        }
    }

    /// <summary>A change of modifiers GPUI hasn't heard of while a native view has keyboard input (it consumes them).</summary>
    private ModifiersChangedEvent? ModifiersChangedBesideView(nint evt)
    {
        if (_attachedViews.Count == 0 || Containing(ObjC.Send(_window, "firstResponder")) is null)
        {
            return null;
        }
        if (ToPlatformInput(evt) is not ModifiersChangedEvent changed || _lastModifiersBesideView == changed.Modifiers)
        {
            return null;
        }
        _lastModifiersBesideView = changed.Modifiers;
        return changed;
    }

    /// <summary>The attached view that first responder is, or is inside.</summary>
    private nint NativeViewWithKeyboardInput() =>
        Containing(ObjC.Send(_window, "firstResponder")) is { } id && _attachedViews.Find(a => a.Id == id) is { } attached ? attached.View : 0;

    // ---- Objective-C methods ----------------------------------------------------------------------

    private static void RegisterNativeViewClasses(nint viewClass)
    {
        ObjC.AddMethod(viewClass, "hitTest:", (delegate* unmanaged<nint, nint, CGPoint, nint>)&ViewHitTest, "@@:{CGPoint=dd}");
        ObjC.AddMethod(viewClass, "becomeFirstResponder", (delegate* unmanaged<nint, nint, byte>)&ViewBecomeFirstResponder, "c@:");
        ObjC.AddMethod(viewClass, "resignFirstResponder", (delegate* unmanaged<nint, nint, byte>)&ViewResignFirstResponder, "c@:");

        nint window = ObjC.AllocateClass("NSWindow", "GpuiWindow");
        ObjC.AddMethod(window, "makeFirstResponder:", (delegate* unmanaged<nint, nint, nint, byte>)&WindowMakeFirstResponder, "c@:@");
        ObjC.AddMethod(window, "sendEvent:", (delegate* unmanaged<nint, nint, nint, void>)&WindowSendEvent, "v@:@");
        ObjC.AddMethod(window, "performKeyEquivalent:", (delegate* unmanaged<nint, nint, nint, byte>)&WindowPerformKeyEquivalent, "c@:@");
        ObjC.AddMethod(window, "keyDown:", (delegate* unmanaged<nint, nint, nint, void>)&WindowKeyDown, "v@:@");
        ObjC.objc_registerClassPair(window);
        s_windowClass = window;

        nint container = ObjC.AllocateClass("NSView", "GpuiNativeViewContainer");
        // Keeps key equivalents from the native view inside, which AppKit would otherwise offer it whether or not it has
        // keyboard input; the window offers them to the view that has keyboard input itself.
        ObjC.AddMethod(container, "performKeyEquivalent:", (delegate* unmanaged<nint, nint, nint, byte>)&ReturnNoWithArg, "c@:@");
        ObjC.objc_registerClassPair(container);
        s_containerClass = container;
    }

    private static MacWindow? WindowFor(nint nsWindow) =>
        s_byHandle.TryGetValue(nsWindow, out MacWindow? window) && !window._disposed ? window : null;

    [UnmanagedCallersOnly]
    private static byte ReturnNoWithArg(nint self, nint sel, nint arg) => 0;

    /// <summary>Lets mouse events that GPUI routes to a native view fall through to it.</summary>
    [UnmanagedCallersOnly]
    private static nint ViewHitTest(nint self, nint sel, CGPoint point)
    {
        nint superview = ObjC.Send(self, "superview");
        if (superview != 0 && s_byHandle.TryGetValue(self, out MacWindow? window) && !window._disposed)
        {
            CGPoint inWindow = ObjC.SendConvertPointToView(superview, point, 0);
            if (window.HitTestNativeView(inWindow) is not null)
            {
                return 0;
            }
        }
        return ObjC.SendSuperHitTest(self, ObjC.Class("NSView"), point);
    }

    [UnmanagedCallersOnly]
    private static byte ViewBecomeFirstResponder(nint self, nint sel)
    {
        bool accepted = ObjC.SendSuperReturnBool(self, ObjC.Class("NSView"), "becomeFirstResponder");
        if (accepted && s_byHandle.TryGetValue(self, out MacWindow? window) && window._attachedViews.Count > 0)
        {
            // A native first responder consumes modifier changes, so GPUI may have missed some; GPUI can be mid-update
            // here, so they are reported afterwards.
            window.Defer(() =>
            {
                Modifiers modifiers = ToModifiers(ObjC.SendReturnULong(ObjC.Class("NSEvent"), "modifierFlags"));
                if (modifiers != window.Modifiers)
                {
                    window.Modifiers = modifiers;
                    window.Callbacks.Input?.Invoke(new ModifiersChangedEvent(modifiers));
                }
            });
        }
        return accepted ? (byte)1 : (byte)0;
    }

    [UnmanagedCallersOnly]
    private static byte ViewResignFirstResponder(nint self, nint sel)
    {
        bool accepted = ObjC.SendSuperReturnBool(self, ObjC.Class("NSView"), "resignFirstResponder");
        // Keyboard input leaving GPUI would end an unfinished composition here (Rust unmarks the text and discards the
        // input context's marked text); the port has no NSTextInputClient yet, and the core already ends the composition
        // before focusing a native view.
        return accepted ? (byte)1 : (byte)0;
    }

    [UnmanagedCallersOnly]
    private static byte WindowMakeFirstResponder(nint self, nint sel, nint responder)
    {
        nint superclass = ObjC.Class("NSWindow");
        if (WindowFor(self) is not { } window || window._attachedViews.Count == 0)
        {
            return ObjC.SendSuperReturnBool(self, superclass, "makeFirstResponder:", responder) ? (byte)1 : (byte)0;
        }
        InputHolder current = window.Holder(ObjC.Send(self, "firstResponder"));
        InputHolder requested = window.Holder(responder);
        FocusedNativeView? focused = window.FocusedView;
        NativeViewId? clicked = window._clickedNativeView;
        bool requestedIsShown = requested.Kind == InputHolderKind.NativeView && window.Shown(requested.Id) is not null;
        bool voiceOver = ObjC.SendReturnBool(ObjC.Send(ObjC.Class("NSWorkspace"), "sharedWorkspace"), "isVoiceOverEnabled");
        if (!NativeViewRouting.MayTakeInput(requested, current, focused, clicked, voiceOver && requestedIsShown))
        {
            return 0;
        }
        bool accepted = ObjC.SendSuperReturnBool(self, superclass, "makeFirstResponder:", responder);
        if (!accepted)
        {
            return 0;
        }
        if (requested.Kind == InputHolderKind.NativeView)
        {
            // AppKit reports success even when the view declines, which leaves the window itself with keyboard input.
            bool tookInput = window.Containing(ObjC.Send(self, "firstResponder")) == requested.Id;
            if (!tookInput)
            {
                window._declinedNativeView = requested.Id;
            }
            else if (window._declinedNativeView == requested.Id)
            {
                window._declinedNativeView = null;
            }
            if (tookInput && focused?.Id != requested.Id && window._nativeViewFocused is { } callback)
            {
                // Synchronous, as in Rust: GPUI focuses the view's handle before reconciling below, or reconciling
                // would take keyboard input straight back.
                window._nativeViewFocused = null;
                try
                {
                    window.ApplyPendingEvents();
                    callback(requested.Id);
                }
                finally
                {
                    window._nativeViewFocused ??= callback;
                }
            }
        }
        // Whatever moved first responder away from the view GPUI has focused is undone, and a view that declined isn't
        // asked again.
        window.ReconcileFirstResponder();
        return 1;
    }

    /// <summary>
    /// Notes which native view a press is headed for while AppKit delivers it (the only time a native view may take first
    /// responder on its own) and offers GPUI each key ahead of the native view that would receive it. GPUI is given the
    /// press first: it reaches nothing behind the view, but lets an element in front of the view keep it.
    /// </summary>
    [UnmanagedCallersOnly]
    private static void WindowSendEvent(nint self, nint sel, nint evt)
    {
        nint superclass = ObjC.Class("NSWindow");
        if (WindowFor(self) is not { } window)
        {
            ObjC.SendSuperVoid(self, superclass, "sendEvent:", evt);
            return;
        }
        window.SendEvent(evt, superclass);
    }

    private void SendEvent(nint evt, nint superclass)
    {
        nint self = _window;
        if (KeyDownForNativeView(evt) is { } keyDown)
        {
            ushort keyCode = (ushort)ObjC.SendReturnULong(evt, "keyCode");
            if (OfferKeyDownBeforeNativeView(keyDown))
            {
                NoteKeyTakenBeforeView(keyCode, taken: true);
                return;
            }
            NoteKeyTakenBeforeView(keyCode, taken: false);
            _deliveringKeyDown = true;
            try
            {
                ObjC.SendSuperVoid(self, superclass, "sendEvent:", evt);
            }
            finally
            {
                _deliveringKeyDown = false;
            }
            return;
        }

        ulong type = ObjC.SendReturnULong(evt, "type");
        if (type == NSEventTypeKeyUp && _keysTakenBeforeView.Remove((ushort)ObjC.SendReturnULong(evt, "keyCode")))
        {
            // GPUI took the press ahead of the view, so the release is GPUI's too.
            if (ToPlatformInput(evt) is { } keyUp)
            {
                PassInputToGpui(keyUp);
            }
            return;
        }
        if (type == NSEventTypeFlagsChanged)
        {
            // The view with keyboard input is sent the change and GPUI isn't, though what GPUI draws can depend on it.
            ObjC.SendSuperVoid(self, superclass, "sendEvent:", evt);
            if (ModifiersChangedBesideView(evt) is { } changed)
            {
                PassInputToGpui(changed);
            }
            return;
        }
        if (type == NSEventTypeMouseMoved)
        {
            UpdatePointerOverView(ObjC.SendReturnPoint(evt, "locationInWindow"));
        }
        NativeViewId? clicked = null;
        if (type is NSEventTypeLeftMouseDown or NSEventTypeRightMouseDown or NSEventTypeOtherMouseDown)
        {
            CGPoint position = ObjC.SendReturnPoint(evt, "locationInWindow");
            // GPUI knows where its content leaves a native view uncovered, but not what else AppKit has in front of it.
            clicked = HitTestNativeView(position) is not null ? NativeViewUnderPress(position) : null;
        }
        if (clicked is null)
        {
            bool isRelease = type is NSEventTypeLeftMouseUp or NSEventTypeRightMouseUp or NSEventTypeOtherMouseUp;
            // GPUI was told of the press, so it is told of the release too, or it would go on treating the button as held.
            PlatformInput? release = isRelease && _buttonsPressedInView.TakePressed(ObjC.SendReturnLong(evt, "buttonNumber")) ? ToPlatformInput(evt) : null;
            ObjC.SendSuperVoid(self, superclass, "sendEvent:", evt);
            if (release is not null)
            {
                PassInputToGpui(release);
            }
            return;
        }
        long button = ObjC.SendReturnLong(evt, "buttonNumber");
        _clickedNativeView = clicked;
        // GPUI goes first, so focus it moves in response (such as a dismissed popover restoring focus) doesn't take keyboard
        // input back from the view.
        bool keptByGpui = ToPlatformInput(evt) is { } mouseDown && GpuiKeepsPress(mouseDown);
        if (keptByGpui)
        {
            // AppKit sends the drag and the release to whichever view it gives the press, so the GPUI view gets this one.
            _clickedNativeView = null;
            _deliveringPressKeptByGpui = true;
        }
        else
        {
            _buttonsPressedInView.NotePressed(button);
        }
        try
        {
            ObjC.SendSuperVoid(self, superclass, "sendEvent:", evt);
        }
        finally
        {
            _clickedNativeView = null;
            _deliveringPressKeptByGpui = false;
        }
    }

    /// <summary>Lets the native view with keyboard input perform a key equivalent before GPUI (Rust's <c>window_perform_key_equivalent</c>).</summary>
    [UnmanagedCallersOnly]
    private static byte WindowPerformKeyEquivalent(nint self, nint sel, nint evt)
    {
        nint superclass = ObjC.Class("NSWindow");
        if (WindowFor(self) is not { } window || window.KeyDownForNativeView(evt) is not { } keyDown)
        {
            return ObjC.SendSuperReturnBool(self, superclass, "performKeyEquivalent:", evt) ? (byte)1 : (byte)0;
        }
        bool deliveringKeyDown = window._deliveringKeyDown;
        if (!deliveringKeyDown && window.OfferKeyDownBeforeNativeView(keyDown))
        {
            window.NoteKeyTakenBeforeView((ushort)ObjC.SendReturnULong(evt, "keyCode"), taken: true);
            return 1;
        }
        nint view = window.NativeViewWithKeyboardInput();
        window._routingKeyEquivalent = true;
        bool performed;
        try
        {
            performed = view != 0 && ObjC.SendReturnBool(view, "performKeyEquivalent:", evt);
            if (!performed)
            {
                // The rest of the window is asked next, such as a control in the titlebar.
                performed = ObjC.SendSuperReturnBool(self, superclass, "performKeyEquivalent:", evt);
            }
        }
        finally
        {
            window._routingKeyEquivalent = false;
        }
        if (performed || deliveringKeyDown)
        {
            return performed ? (byte)1 : (byte)0;
        }
        // No view performed it. For a web view that means the page has seen the key and left it (a web view claims every
        // key equivalent the first time and sends back the ones its page doesn't use).
        if (window._passedUpKeyEquivalent != 0)
        {
            ObjC.Send(window._passedUpKeyEquivalent, "release");
        }
        window._passedUpKeyEquivalent = ObjC.Send(evt, "retain");
        return window.PassInputToGpui(keyDown) ? (byte)1 : (byte)0;
    }

    /// <summary>Gives GPUI a key press that came back up the responder chain unused (the window's own handling is to beep).</summary>
    [UnmanagedCallersOnly]
    private static void WindowKeyDown(nint self, nint sel, nint evt)
    {
        if (WindowFor(self) is not { } window || window.KeyDownForNativeView(evt) is not { } keyDown)
        {
            ObjC.SendSuperVoid(self, ObjC.Class("NSWindow"), "keyDown:", evt);
            return;
        }
        nint passedUp = window._passedUpKeyEquivalent;
        window._passedUpKeyEquivalent = 0;
        if (passedUp != 0)
        {
            ObjC.Send(passedUp, "release");
        }
        if (passedUp != evt)
        {
            window.PassInputToGpui(keyDown);
        }
    }

    private void DisposeNativeViews()
    {
        foreach (AttachedView attached in _attachedViews.ToArray())
        {
            DetachNativeView(attached.Id);
        }
        if (_passedUpKeyEquivalent != 0)
        {
            ObjC.Send(_passedUpKeyEquivalent, "release");
            _passedUpKeyEquivalent = 0;
        }
    }
}
