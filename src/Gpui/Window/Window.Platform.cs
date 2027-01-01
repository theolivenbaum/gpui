namespace Gpui;

// Window APIs ported from window.rs that go to the platform window or the keymap: visibility, display changes,
// app id, background appearance, edited state, character palette, insets, pointer capture, key bindings for
// actions, available actions, paint layers and pixel snapping.
public sealed partial class Window
{
    private readonly List<(ulong Id, Func<WindowVisibility, Window, App, bool> Callback)> _visibilityObservers = [];
    private readonly List<(ulong Id, Func<Window, App, bool> Callback)> _displayObservers = [];
    private WindowVisibility _visibility;
    private HitboxId? _capturedHitbox;

    private void HookWindowServiceCallbacks()
    {
        _visibility = PlatformWindow.Visibility;
        PlatformWindowCallbacks callbacks = PlatformWindow.Callbacks;
        callbacks.VisibilityChange = _ => RefreshVisibility();
        callbacks.DisplayChanged = NotifyDisplayObservers;
        // Rust redraws on both: views read the new geometry while drawing.
        callbacks.InsetsChanged = _ => Refresh();
        callbacks.VisualViewportChanged = Refresh;
    }

    /// <summary>Rereads the platform's visibility and tells the observers when it changed (Rust's <c>refresh_visibility</c>).</summary>
    private void RefreshVisibility()
    {
        WindowVisibility visibility = PlatformWindow.Visibility;
        if (_visibility == visibility || _disposed)
        {
            return;
        }
        _visibility = visibility;
        if (_visibilityObservers.Count == 0)
        {
            return;
        }
        _app.Updating(() =>
        {
            foreach ((ulong id, Func<WindowVisibility, Window, App, bool> callback) in _visibilityObservers.ToArray())
            {
                if (!callback(visibility, this, _app))
                {
                    _visibilityObservers.RemoveAll(o => o.Id == id);
                }
            }
        });
    }

    /// <summary>Whether the platform presents this window's frames (Rust's <c>visibility</c>).</summary>
    public WindowVisibility Visibility => _visibility;

    /// <summary>
    /// Whether frames drawn for this window are shown (Rust's <c>is_visible</c>): false for a shown window that is
    /// minimized or covered, where the platform reports it.
    /// </summary>
    public bool IsVisible => _visibility == WindowVisibility.Visible;

    /// <summary>Calls <paramref name="callback"/> when the window's visibility changes (Rust's <c>observe_window_visibility</c>).</summary>
    public Subscription ObserveWindowVisibility(Action<WindowVisibility, Window, App> callback) =>
        ObserveWindowVisibilityCore((visibility, w, cx) =>
        {
            callback(visibility, w, cx);
            return true;
        });

    internal Subscription ObserveWindowVisibilityCore(Func<WindowVisibility, Window, App, bool> callback)
    {
        ulong id = _nextObserverId++;
        _visibilityObservers.Add((id, callback));
        return new Subscription(() => _visibilityObservers.RemoveAll(o => o.Id == id));
    }

    /// <summary>
    /// Calls <paramref name="callback"/> when the window moves to another display or its display changes (Rust's
    /// <c>observe_window_display</c>). Rust's X11 backend never reports it; Wayland does when the surface enters an output.
    /// </summary>
    public Subscription ObserveWindowDisplay(Action<Window, App> callback) =>
        AddObserver(_displayObservers, (w, cx) =>
        {
            callback(w, cx);
            return true;
        });

    /// <summary>What renders this window (Rust's <c>gpu_specs</c>); null where the platform doesn't say.</summary>
    public GpuSpecs? GpuSpecs => PlatformWindow.GpuSpecs;

    /// <summary>
    /// Tells the platform the corner radii the app draws the window with, so effects such as background blur match its
    /// shape (Rust's <c>set_client_corner_radii</c>; only Wayland uses it).
    /// </summary>
    public void SetClientCornerRadii(Corners<Pixels> radii) => PlatformWindow.SetClientCornerRadii(radii);

    /// <summary>Tells the window's display observers its display changed (or moved: Rust's <c>notify_display_observers</c>).</summary>
    internal void NotifyDisplayObservers() => NotifyObservers(_displayObservers);

    internal Subscription ObserveWindowDisplayCore(Func<Window, App, bool> callback) => AddObserver(_displayObservers, callback);

    /// <summary>Marks the window as having unsaved changes (Rust's <c>set_window_edited</c>; only macOS shows it).</summary>
    public void SetWindowEdited(bool edited) => PlatformWindow.SetEdited(edited);

    /// <summary>
    /// Shows or hides the native titlebar where supported (Rust's <c>set_native_titlebar_visibility</c>). Only macOS
    /// supports it, and hiding includes the traffic lights: for windows that draw their own caption buttons.
    /// </summary>
    public void SetNativeTitlebarVisibility(bool visible) => PlatformWindow.SetNativeTitlebarVisibility(visible);

    /// <summary>Sets the position of the macOS traffic light buttons (Rust's <c>set_traffic_light_position</c>; ignored elsewhere).</summary>
    public void SetTrafficLightPosition(Point<Pixels> position) => PlatformWindow.SetTrafficLightPosition(position);

    /// <summary>Sets the application id the desktop groups the window by (Rust's <c>set_app_id</c>).</summary>
    public void SetAppId(string appId) => PlatformWindow.SetAppId(appId);

    /// <summary>The window's background appearance.</summary>
    public WindowBackgroundAppearance BackgroundAppearance => PlatformWindow.BackgroundAppearance;

    /// <summary>Makes the window's background opaque, transparent or blurred (Rust's <c>set_background_appearance</c>).</summary>
    public void SetBackgroundAppearance(WindowBackgroundAppearance appearance) => PlatformWindow.SetBackgroundAppearance(appearance);

    /// <summary>Shows the platform's emoji and symbol picker (Rust's <c>show_character_palette</c>; macOS only).</summary>
    public void ShowCharacterPalette() => PlatformWindow.ShowCharacterPalette();

    /// <summary>The window bounds without client-side decoration insets (Rust's <c>inner_window_bounds</c>).</summary>
    public WindowBounds InnerWindowBounds => PlatformWindow.InnerWindowBounds;

    /// <summary>The regions of the window obscured by system UI and the keyboard (Rust's <c>insets</c>).</summary>
    public WindowInsets Insets => PlatformWindow.Insets;

    /// <summary>
    /// Renders the last frame's scene offscreen and returns its pixels, without presenting it (Rust's
    /// <c>render_to_image</c>): for visual tests. Throws <see cref="NotSupportedException"/> where the window can't.
    /// </summary>
    public BgraImage RenderToImage() => PlatformWindow.RenderToImage(_renderedFrame.Scene);

    // ---- Pointer capture ---------------------------------------------------------------------

    /// <summary>
    /// Captures the pointer for <paramref name="hitbox"/>: until <see cref="ReleasePointer"/> or the next mouse up,
    /// it counts as hovered wherever the pointer is, so a drag keeps reaching it (Rust's <c>capture_pointer</c>).
    /// </summary>
    public void CapturePointer(HitboxId hitbox) => _capturedHitbox = hitbox;

    /// <summary>Releases the pointer capture, if any (Rust's <c>release_pointer</c>).</summary>
    public void ReleasePointer() => _capturedHitbox = null;

    /// <summary>The hitbox that captured the pointer, if any (Rust's <c>captured_hitbox</c>).</summary>
    public HitboxId? CapturedHitbox => _capturedHitbox;

    // ---- Key bindings and actions ------------------------------------------------------------

    /// <summary>
    /// The bindings that would dispatch <paramref name="action"/> on the focused element, in the order they were added;
    /// for display, the last one wins (Rust's <c>bindings_for_action</c>).
    /// </summary>
    public IReadOnlyList<KeyBinding> BindingsForAction(IAction action) => _app.Keymap.BindingsForActionInContext(action, ContextStack());

    /// <summary>The bindings that would dispatch <paramref name="action"/> in exactly <paramref name="context"/> (Rust's <c>bindings_for_action_in_context</c>).</summary>
    public IReadOnlyList<KeyBinding> BindingsForActionInContext(IAction action, KeyContext context) =>
        _app.Keymap.BindingsForActionInContext(action, [context]);

    /// <summary>The highest precedence binding for <paramref name="action"/> in <paramref name="context"/> (Rust's <c>highest_precedence_binding_for_action_in_context</c>).</summary>
    public KeyBinding? HighestPrecedenceBindingForActionInContext(IAction action, KeyContext context) =>
        _app.Keymap.HighestPrecedenceBindingFor(action, [context]);

    /// <summary>
    /// The bindings that would dispatch <paramref name="action"/> if <paramref name="focus"/> were focused, empty when it
    /// wasn't rendered last frame (Rust's <c>bindings_for_action_in</c>).
    /// </summary>
    public IReadOnlyList<KeyBinding> BindingsForActionIn(IAction action, FocusHandle focus) =>
        ContextStackFor(focus) is { } contexts ? _app.Keymap.BindingsForActionInContext(action, contexts) : [];

    /// <summary>The highest precedence binding for <paramref name="action"/> if <paramref name="focus"/> were focused (Rust's <c>highest_precedence_binding_for_action_in</c>).</summary>
    public KeyBinding? HighestPrecedenceBindingForActionIn(IAction action, FocusHandle focus) =>
        ContextStackFor(focus) is { } contexts ? _app.Keymap.HighestPrecedenceBindingFor(action, contexts) : null;

    // Rust's context_stack_for_focus_handle: the contexts from the root to the element that rendered the handle.
    private List<KeyContext>? ContextStackFor(FocusHandle focus)
    {
        Frame frame = _renderedFrame;
        if (!frame.FocusableNodes.TryGetValue(focus.Id, out int node))
        {
            return null;
        }
        var contexts = new List<KeyContext>();
        for (; node >= 0; node = frame.DispatchNodes[node].Parent)
        {
            if (frame.DispatchNodes[node].Context is { } context)
            {
                contexts.Add(context);
            }
        }
        contexts.Add(s_defaultContext);
        contexts.Reverse();
        return contexts;
    }

    /// <summary>
    /// The actions a handler on the focused element's path or the app would take, built from the action registry with
    /// no parameters; action types that aren't registered, or need parameters, are left out (Rust's <c>available_actions</c>).
    /// </summary>
    public IReadOnlyList<IAction> AvailableActions()
    {
        var types = new List<Type>();
        Frame frame = _renderedFrame;
        foreach (int index in DispatchPath())
        {
            if (frame.DispatchNodes[index].ActionListeners is { } listeners)
            {
                foreach ((Type actionType, _) in listeners)
                {
                    if (!types.Contains(actionType))
                    {
                        types.Add(actionType);
                    }
                }
            }
        }
        _app.IncludeGlobalActionTypes(types);
        var actions = new List<IAction>(types.Count);
        foreach (Type type in types)
        {
            if (_app.TryBuildActionType(type) is { } action)
            {
                actions.Add(action);
            }
        }
        return actions;
    }

    /// <summary>
    /// Registers an action handler on the current dispatch node for this frame only when <paramref name="condition"/>
    /// holds (Rust's <c>on_action_when</c>). Call it while painting.
    /// </summary>
    public void OnActionWhen<TAction>(bool condition, Action<TAction, Window, App> handler) where TAction : IAction
    {
        if (condition)
        {
            OnAction(handler);
        }
    }

    // ---- Painting ----------------------------------------------------------------------------

    /// <summary>
    /// Paints <paramref name="paint"/> into a new scene layer: what it paints is drawn above this layer, including above
    /// what is painted after it (Rust's <c>paint_layer</c>). Call it while painting.
    /// </summary>
    public void PaintLayer(Action paint)
    {
        BeginPaintLayer();
        try
        {
            paint();
        }
        finally
        {
            EndPaintLayer();
        }
    }

    /// <summary><see cref="PaintLayer(Action)"/> without a closure, for hot paths; pair with <see cref="EndPaintLayer"/>.</summary>
    internal void BeginPaintLayer()
    {
        AssertPhase(DrawPhase.Paint, nameof(PaintLayer));
        Scene.PushLayer();
    }

    internal void EndPaintLayer() => Scene.PopLayer();

    /// <summary>Like <see cref="PaintLayer(Action)"/>, returning what <paramref name="paint"/> returns.</summary>
    public TResult PaintLayer<TResult>(Func<TResult> paint)
    {
        TResult result = default!;
        PaintLayer(() => { result = paint(); });
        return result;
    }

    /// <summary>Rounds a logical value to the nearest device pixel, half toward zero (Rust's <c>pixel_snap_f64</c>).</summary>
    public double PixelSnap(double value)
    {
        double scale = ScaleFactor;
        double scaled = value * scale;
        return Math.CopySign(Math.Ceiling(Math.Abs(scaled) - 0.5), scaled) / scale;
    }

    /// <summary>Snaps a bounds' origin and size to the nearest device pixel (Rust's <c>pixel_snap_bounds</c>).</summary>
    public Bounds<Pixels> PixelSnapBounds(Bounds<Pixels> bounds) =>
        new(PixelSnapPoint(bounds.Origin), new Size<Pixels>(PixelSnap(bounds.Size.Width), PixelSnap(bounds.Size.Height)));

    /// <summary>How many hitboxes the last frame registered (tests).</summary>
    internal int RenderedHitboxCount => _renderedFrame.Hitboxes.Count;

    // ---- Prepaint transactions and autoscroll ------------------------------------------------

    private Bounds<Pixels>? _requestedAutoscroll;

    /// <summary>
    /// Runs <paramref name="attempt"/> during prepaint so it can be retried (Rust's <c>transact</c>): when it returns false,
    /// what it recorded is rolled back (hitboxes, deferred draws and accessibility nodes), as if it never ran. Element
    /// state and text layouts it produced are kept for the retry, as Rust keeps state slots alive. Used by
    /// <see cref="List"/> to prepaint again after an autoscroll request.
    /// </summary>
    public bool Transact(Func<bool> attempt)
    {
        AssertPhase(DrawPhase.Prepaint, nameof(Transact));
        Frame frame = _nextFrame;
        int hitboxes = frame.Hitboxes.Count;
        int deferredDraws = frame.DeferredDraws.Count;
        int a11yNodes = frame.A11y.Count;
        int a11yDepth = frame.A11y.Depth;
        if (attempt())
        {
            return true;
        }
        frame.Hitboxes.RemoveRange(hitboxes, frame.Hitboxes.Count - hitboxes);
        frame.HitboxOwners.RemoveRange(hitboxes, frame.HitboxOwners.Count - hitboxes);
        frame.HitboxKeys.RemoveRange(hitboxes, frame.HitboxKeys.Count - hitboxes);
        frame.DeferredDraws.RemoveRange(deferredDraws, frame.DeferredDraws.Count - deferredDraws);
        if (_a11yActiveThisFrame)
        {
            frame.A11y.Truncate(a11yNodes, a11yDepth);
        }
        return false;
    }

    /// <summary>
    /// Asks the containing scrollable element (e.g. <see cref="List"/>) to scroll so <paramref name="bounds"/> becomes
    /// visible; it prepaints again with the new offset (Rust's <c>request_autoscroll</c>). Call it during prepaint.
    /// </summary>
    public void RequestAutoscroll(Bounds<Pixels> bounds)
    {
        AssertPhase(DrawPhase.Prepaint, nameof(RequestAutoscroll));
        _requestedAutoscroll = bounds;
    }

    /// <summary>Takes the pending autoscroll request, if any (Rust's <c>take_autoscroll</c>). Call it during prepaint.</summary>
    public Bounds<Pixels>? TakeAutoscroll()
    {
        AssertPhase(DrawPhase.Prepaint, nameof(TakeAutoscroll));
        Bounds<Pixels>? requested = _requestedAutoscroll;
        _requestedAutoscroll = null;
        return requested;
    }
}
