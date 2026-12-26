namespace Gpui;

/// <summary>Identifies a <see cref="NativeView"/> within its window (Rust's <c>NativeViewId</c>).</summary>
public readonly record struct NativeViewId(ulong Value)
{
    public NativeViewId Next() => new(Value + 1);
}

/// <summary>
/// Where a native view shows in a frame (Rust's <c>PaintNativeView</c>): the platform composites the view beneath the
/// window's content there. Renderers that don't composite native views ignore it.
/// </summary>
public readonly record struct PaintNativeView(NativeViewId Id, HitboxId HitboxId, Bounds<ScaledPixels> Bounds, ContentMask<ScaledPixels> ContentMask, Hsla Background);

/// <summary>
/// A view owned by the platform's UI toolkit, shown inside a GPUI window (Rust's <c>NativeView</c>). Only macOS
/// composites native views in Rust (an <c>NSView</c>), and so does the C# macOS backend; <see cref="TryCreate"/> fails
/// everywhere else — on Linux, Windows and the headless platform, as in Rust.
/// </summary>
/// <remarks>
/// The view shows wherever this handle is used as an element, beneath what is painted after it; mouse input over it
/// goes to the view wherever nothing painted after it blocks the mouse. While its <see cref="FocusHandle"/> is
/// focused the view takes keyboard input from the platform first, except keys bound to actions passed to
/// <see cref="ReserveAction{TAction}"/> and keys that continue a pending binding.
/// </remarks>
public sealed class NativeView : IIntoElement
{
    internal sealed class State(NativeViewId id, WindowId window, FocusHandle focusHandle, IDisposable attachment)
    {
        public NativeViewId Id { get; } = id;
        public WindowId Window { get; } = window;
        public FocusHandle FocusHandle { get; } = focusHandle;
        public Hsla Background { get; set; }
        public HashSet<Type> ReservedActions { get; } = [];
        public IDisposable Attachment { get; } = attachment;
    }

    private readonly State _state;

    private NativeView(State state) => _state = state;

    internal State Inner => _state;

    public NativeViewId Id => _state.Id;

    /// <summary>The handle that gives the view keyboard input when focused (Rust's <c>Focusable</c>).</summary>
    public FocusHandle FocusHandle => _state.FocusHandle;

    /// <summary>
    /// Attaches a platform view (an <c>NSView</c> on macOS) to <paramref name="window"/> (Rust's <c>NativeView::new</c>).
    /// Returns false on platforms that can't composite native views. The platform keeps the view until
    /// <see cref="Detach"/>; until then GPUI decides its frame, visibility and order, so leave those alone.
    /// </summary>
    public static bool TryCreate(nint view, Window window, App cx, out NativeView? nativeView)
    {
        nativeView = null;
        NativeViewId id = window.NextNativeViewId;
        if (window.PlatformWindow.AttachNativeView(id, view) is not { } attachment)
        {
            return false;
        }
        window.NextNativeViewId = id.Next();
        var state = new State(id, window.Id, cx.FocusHandle(), attachment);
        window.RegisterNativeView(state);
        nativeView = new NativeView(state);
        return true;
    }

    /// <summary>Removes the platform view from the window (Rust drops the last handle).</summary>
    public void Detach() => _state.Attachment.Dispose();

    /// <summary>
    /// Sets the color shown where the view hasn't caught up with its element (Rust's <c>set_background</c>): a color
    /// close to the view's own background hides the strip a resize uncovers for a frame or two.
    /// </summary>
    public void SetBackground(Hsla color, App cx)
    {
        if (_state.Background == color)
        {
            return;
        }
        _state.Background = color;
        WindowId window = _state.Window;
        // The color is part of what the element paints.
        cx.DeferCore(app => app.GetWindow(window)?.Refresh());
    }

    /// <summary>Makes key bindings for <typeparamref name="TAction"/> apply before the view sees the key (Rust's <c>reserve_action</c>).</summary>
    public void ReserveAction<TAction>() where TAction : IAction => _state.ReservedActions.Add(typeof(TAction));

    public Element IntoElement() => Elements.Div().TrackFocus(_state.FocusHandle).SizeFull().Child(new NativeViewElement(this));

    private sealed class NativeViewElement(NativeView view) : Element
    {
        private Hitbox? _hitbox;

        protected override LayoutId RequestLayout(GlobalElementId? id, Window window, App cx)
        {
            Style style = Style.Default;
            style.Size = style.Size with { Width = Length.Relative(1), Height = Length.Relative(1) };
            return window.RequestLayout(style, []);
        }

        protected override void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
        {
            // It shows nothing in another window.
            _hitbox = view._state.Window == window.Id ? window.InsertHitbox(bounds, HitboxBehavior.Normal) : null;
        }

        protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
        {
            if (_hitbox is { } hitbox)
            {
                // The element's own bounds: the port's hitboxes are clipped to the content mask, Rust's aren't, and the
                // platform keeps the view its full size and clips it to the mask.
                window.PaintNativeView(view._state, hitbox, bounds);
            }
        }
    }
}

public sealed partial class Window
{
    private readonly List<WeakReference<NativeView.State>> _nativeViews = [];
    private bool _nativeViewCallbacksHooked;

    internal NativeViewId NextNativeViewId { get; set; } = new(1);

    internal void RegisterNativeView(NativeView.State state)
    {
        _nativeViews.Add(new WeakReference<NativeView.State>(state));
        if (!_nativeViewCallbacksHooked)
        {
            _nativeViewCallbacksHooked = true;
            PlatformWindow.OnHitTestNativeView(HitTestNativeView);
            PlatformWindow.OnNativeViewFocused(id => _app.Updating(() => FocusNativeView(id)));
            PlatformWindow.OnKeyDownBeforeNativeView(e => _app.Updating(() => DispatchKeyDownBeforeNativeView(e)));
        }
        SyncNativeViewFocus();
    }

    private IEnumerable<NativeView.State> LiveNativeViews()
    {
        _nativeViews.RemoveAll(w => !w.TryGetTarget(out _));
        foreach (WeakReference<NativeView.State> weak in _nativeViews)
        {
            if (weak.TryGetTarget(out NativeView.State? state))
            {
                yield return state;
            }
        }
    }

    /// <summary>Records where a native view shows this frame; only where it is painted first counts.</summary>
    internal void PaintNativeView(NativeView.State state, Hitbox hitbox, Bounds<Pixels> elementBounds)
    {
        AssertPhase(DrawPhase.Paint, nameof(PaintNativeView));
        foreach (PaintNativeView painted in Scene.NativeViews)
        {
            if (painted.Id == state.Id)
            {
                return;
            }
        }
        Bounds<ScaledPixels> bounds = SnapBounds(elementBounds);
        if (bounds.Intersect(ScaledContentMask().Bounds).IsEmpty)
        {
            return;
        }
        Scene.NativeViews.Add(new PaintNativeView(state.Id, hitbox.Id, bounds, ScaledContentMask(), state.Background));
    }

    /// <summary>
    /// Ends an unfinished composition in the window's own content when keyboard input is about to move to a native view
    /// (Rust's <c>end_composition_before_focusing_native_view</c>). Deferred: focus often moves from inside an update of
    /// the very entity that holds the composition.
    /// </summary>
    private void EndCompositionBeforeFocusingNativeView(FocusId focus)
    {
        bool native = false;
        foreach (NativeView.State view in LiveNativeViews())
        {
            native |= view.FocusHandle.Id == focus;
        }
        if (!native)
        {
            return;
        }
        _app.DeferCore(app =>
        {
            if (!_disposed && _platformInputHandler is { } handler)
            {
                handler.UnmarkText(this, app);
            }
        });
    }

    /// <summary>Tells the platform which native view, if any, the focused handle belongs to (Rust's <c>sync_native_view_focus</c>).</summary>
    internal void SyncNativeViewFocus()
    {
        if (_nativeViews.Count == 0)
        {
            return;
        }
        NativeViewId? focused = null;
        foreach (NativeView.State view in LiveNativeViews())
        {
            if (view.FocusHandle.Id == _focusedId)
            {
                focused = view.Id;
            }
        }
        PlatformWindow.SetFocusedNativeView(focused);
    }

    /// <summary>The native view a mouse event at <paramref name="position"/> reaches: the one whose hitbox is hovered there (Rust's <c>hit_test_native_view</c>).</summary>
    internal NativeViewId? HitTestNativeView(Point<Pixels> position)
    {
        var hitTest = new HitTest();
        hitTest.Compute(_renderedFrame.Hitboxes, position);
        foreach (PaintNativeView view in RenderedScene.NativeViews)
        {
            if (hitTest.Hovered(view.HitboxId))
            {
                return view.Id;
            }
        }
        return null;
    }

    /// <summary>Focuses the handle of a native view the platform gave keyboard input to (Rust's <c>focus_native_view</c>).</summary>
    internal void FocusNativeView(NativeViewId id)
    {
        foreach (NativeView.State view in LiveNativeViews())
        {
            if (view.Id == id)
            {
                Focus(view.FocusHandle);
                return;
            }
        }
    }

    /// <summary>
    /// Dispatches a key press the focused native view hasn't seen yet when it continues a pending binding or is bound to
    /// an action the view reserved; otherwise leaves it to the view (Rust's <c>dispatch_key_down_before_native_view</c>).
    /// </summary>
    internal bool DispatchKeyDownBeforeNativeView(KeyDownEvent keyDown)
    {
        NativeView.State? view = LiveNativeViews().FirstOrDefault(v => v.FocusHandle.Id == _focusedId);
        if (view is null)
        {
            return false;
        }
        List<KeyContext> contexts = ContextStack();
        bool isPending = _pendingKeystrokes.Count > 0;
        bool continuesPending = false;
        if (isPending)
        {
            KeymapMatch next = _app.Keymap.BindingsForInput([.. _pendingKeystrokes, keyDown.Keystroke], contexts);
            continuesPending = next.Pending || next.Bindings.Count > 0;
        }
        bool isReserved = false;
        if (!continuesPending)
        {
            Keystroke[] input = [keyDown.Keystroke];
            KeymapMatch match = _app.Keymap.BindingsForInput(input, contexts);
            bool Reserved(KeyBinding binding) => binding.Action is { } action && view.ReservedActions.Contains(action.GetType());
            // The first key of a longer binding is reserved too, or the view could keep it and the binding would never begin.
            isReserved = (match.Bindings.Count > 0 && Reserved(match.Bindings[0]))
                || _app.Keymap.Bindings.Any(b => b.Match(input) is true && (b.Context is null || b.Context.DepthOf(contexts) is not null) && Reserved(b));
        }
        if (isPending && !continuesPending)
        {
            // The pending binding ends here, as it would in the window's own content.
            FlushPendingKeystrokes();
        }
        if (!continuesPending && !isReserved)
        {
            // Left for the view; dispatching it here too would dispatch it twice when the view leaves it.
            return false;
        }
        DispatchEvent(keyDown);
        return true;
    }
}
