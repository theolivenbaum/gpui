namespace Gpui;

/// <summary>Group styles, tooltips, drag and drop, and tab navigation for <see cref="Div"/>.</summary>
public partial class Div
{
    /// <summary>How long the mouse must rest on an element before its tooltip shows (GPUI's <c>DEFAULT_TOOLTIP_SHOW_DELAY</c>).</summary>
    public static readonly TimeSpan TooltipShowDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>How long a hoverable tooltip stays after the mouse leaves it and its element (GPUI's <c>HOVERABLE_TOOLTIP_HIDE_DELAY</c>).</summary>
    public static readonly TimeSpan HoverableTooltipHideDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>How far the mouse must move with the button down before a drag starts (GPUI's <c>DRAG_THRESHOLD</c>).</summary>
    public const float DragThreshold = 2f;

    private string? _group;
    private (string Group, StyleRefinement Style)? _groupHoverStyle;
    private (string Group, StyleRefinement Style)? _groupActiveStyle;
    private Func<Window, App, IIntoElement>? _tooltip;
    private bool _tooltipHoverable;
    private DragListener? _dragListener;
    private List<(Type Type, Action<object, Window, App> Handler)>? _dropListeners;
    private List<(Type Type, StyleRefinement Style)>? _dragOverStyles;
    private List<(Type Type, string Group, StyleRefinement Style)>? _groupDragOverStyles;
    private Func<object, Window, App, bool>? _canDrop;
    private int? _tabIndex;
    private bool _tabGroup;
    private WindowControlArea? _windowControlArea;
    private List<(DispatchPhase Phase, Action<PinchEvent, Window, App> Handler)>? _pinchListeners;
    private List<(DispatchPhase Phase, Action<MousePressureEvent, Window, App> Handler)>? _pressureListeners;
    private List<Action<BackGestureEvent, Window, App>>? _backGestureListeners;

    private sealed record DragListener(object Value, Func<Point<Pixels>, Window, App, IIntoElement> Render)
    {
        /// <summary>Resolves what to hand the platform if the drag leaves the window (GPUI's <c>external_drag_payload</c>).</summary>
        public Func<Window, App, ExternalDragPayload?>? ExternalPayload { get; set; }
    }

    private void ResetInteractions()
    {
        _group = null;
        _groupHoverStyle = null;
        _groupActiveStyle = null;
        _tooltip = null;
        _tooltipHoverable = false;
        _tooltipShowDelay = null;
        _dragListener = null;
        _dropListeners = null;
        _dragOverStyles = null;
        _groupDragOverStyles = null;
        _canDrop = null;
        _tabIndex = null;
        _tabGroup = false;
        _windowControlArea = null;
        _pinchListeners = null;
        _pressureListeners = null;
        _backGestureListeners = null;
    }

    private bool HasExtendedInteractivity =>
        _group is not null || _tooltip is not null || _dragListener is not null || _dropListeners is not null
        || _dragOverStyles is not null || _groupDragOverStyles is not null || _groupActiveStyle is not null || _tabIndex is not null || _windowControlArea is not null
        || _pinchListeners is not null || _pressureListeners is not null || _backGestureListeners is not null;

    /// <summary>Whether this div's paint-time style depends on hit testing (and must be recomputed in paint).</summary>
    private bool HasPaintTimeStyles =>
        _groupHoverStyle is not null || _groupActiveStyle is not null || _dragOverStyles is not null || _groupDragOverStyles is not null;

    /// <summary>Names this div as a group, for descendants' <see cref="GroupHover"/> and <see cref="GroupActive"/>.</summary>
    public Div Group(string name)
    {
        _group = name;
        return this;
    }

    /// <summary>Style applied while the nearest ancestor group named <paramref name="group"/> is hovered.</summary>
    public Div GroupHover(string group, Action<StyleRefinement> refine)
    {
        var style = _groupHoverStyle?.Style ?? new StyleRefinement();
        refine(style);
        _groupHoverStyle = (group, style);
        return this;
    }

    /// <summary>Style applied while the nearest ancestor group named <paramref name="group"/> is pressed.</summary>
    public Div GroupActive(string group, Action<StyleRefinement> refine)
    {
        var style = _groupActiveStyle?.Style ?? new StyleRefinement();
        refine(style);
        _groupActiveStyle = (group, style);
        return this;
    }

    /// <summary>
    /// Shows <paramref name="build"/>'s element next to the mouse after it rests on this element for
    /// <see cref="TooltipShowDelay"/>. Requires an id.
    /// </summary>
    public Div Tooltip(Func<Window, App, IIntoElement> build)
    {
        _tooltip = build;
        _tooltipHoverable = false;
        return this;
    }

    /// <summary>
    /// Like <see cref="Tooltip"/>, but the tooltip itself can be hovered: it stays while the mouse is
    /// over it, and hides <see cref="HoverableTooltipHideDelay"/> after the mouse leaves both it and
    /// this element (GPUI's <c>hoverable_tooltip</c>). Requires an id.
    /// </summary>
    public Div HoverableTooltip(Func<Window, App, IIntoElement> build)
    {
        _tooltip = build;
        _tooltipHoverable = true;
        return this;
    }

    /// <summary>
    /// Makes this element draggable, carrying <paramref name="value"/>. <paramref name="render"/> builds the
    /// preview that follows the mouse; it receives the cursor offset within this element. Requires an id.
    /// </summary>
    public Div OnDrag<T>(T value, Func<T, Point<Pixels>, Window, App, IIntoElement> render) where T : class
    {
        _dragListener = new DragListener(value, (offset, window, app) => render(value, offset, window, app));
        return this;
    }

    /// <summary>
    /// Resolves a payload (e.g. files) to offer the platform if a drag started by this element leaves the window: the
    /// drag then continues as a native one other apps can take (GPUI's <c>external_drag_payload</c>). It is asked at most
    /// once per drag, when the pointer leaves the window. Call it after <see cref="OnDrag{T}"/>, with the same type.
    /// Supported where the platform window can start drags (Wayland, Windows and macOS in Rust; not X11).
    /// </summary>
    public Div ExternalDragPayload<T>(Func<T, Window, App, ExternalDragPayload?> resolve) where T : class
    {
        if (_dragListener is not { Value: T value } drag)
        {
            throw new InvalidOperationException("ExternalDragPayload must be called after OnDrag, with the same dragged value type.");
        }
        drag.ExternalPayload = (window, app) => resolve(value, window, app);
        return this;
    }

    /// <summary>Called when a drag carrying a <typeparamref name="T"/> is released over this element.</summary>
    public Div OnDrop<T>(Action<T, Window, App> handler) where T : class
    {
        (_dropListeners ??= []).Add((typeof(T), (value, window, app) => handler((T)value, window, app)));
        return this;
    }

    /// <summary>Style applied while a drag carrying a <typeparamref name="T"/> is over this element.</summary>
    public Div DragOver<T>(Action<StyleRefinement> refine) where T : class
    {
        var style = new StyleRefinement();
        refine(style);
        (_dragOverStyles ??= []).Add((typeof(T), style));
        return this;
    }

    /// <summary>
    /// Style applied while a drag carrying a <typeparamref name="T"/> is over the innermost painted <see cref="Group"/>
    /// named <paramref name="group"/> around this element (GPUI's <c>group_drag_over</c>). Like a group hover style,
    /// it gives the element a hitbox of its own, so it works without other interactivity (upstream #933).
    /// </summary>
    public Div GroupDragOver<T>(string group, Action<StyleRefinement> refine) where T : class
    {
        var style = new StyleRefinement();
        refine(style);
        (_groupDragOverStyles ??= []).Add((typeof(T), group, style));
        return this;
    }

    /// <summary>Filters which drags this element accepts (drag-over styles and drops).</summary>
    public Div CanDrop(Func<object, Window, App, bool> predicate)
    {
        _canDrop = predicate;
        return this;
    }

    /// <summary>
    /// Puts this element in the tab order at <paramref name="index"/>. Without <see cref="TrackFocus"/> the div
    /// gets its own focus handle (requires an id); with it, the handle's <see cref="FocusHandle.TabIndex"/> applies.
    /// </summary>
    public Div TabIndex(int index)
    {
        _tabIndex = index;
        return this;
    }

    /// <summary>Makes this div act as a native window control (titlebar drag area, close/maximize/minimize button).</summary>
    public Div WindowControlArea(WindowControlArea area)
    {
        _windowControlArea = area;
        return this;
    }

    /// <summary>
    /// Makes this div a tab group: it takes one position (its tab index) in the parent's order, and its
    /// descendants are ordered among themselves.
    /// </summary>
    public Div TabGroup()
    {
        _tabGroup = true;
        _tabIndex ??= 0;
        return this;
    }

    /// <summary>The focus handle for <see cref="TabIndex"/> without <see cref="TrackFocus"/>: kept in element state.</summary>
    private void EnsureTabIndexFocusHandle(GlobalElementId? id, Window window)
    {
        if (_tabIndex is not { } index || _focusHandle is not null || _tabGroup || id is not { } gid)
        {
            return;
        }
        _focusHandle = window.ElementState<TabFocusState>(gid).Handle;
        _focusHandle.TabIndex = index;
        _focusHandle.TabStop = _tabStop ?? true;
    }

    private sealed class TabFocusState
    {
        public FocusHandle Handle { get; } = new();
    }

    private bool AcceptsDrag(ActiveDrag drag, Window window, App cx) => _canDrop is null || _canDrop(drag.Value, window, cx);

    /// <summary>The paint-time refinements after hover and active: group active and drag-over. Port of part of <c>compute_style_internal</c>.</summary>
    private void RefinePaintTimeStyle(ref Style style, Window window, App cx)
    {
        if (_groupActiveStyle is { } groupActive && window.StyleFromGroup(groupActive.Group) is { } activeHitbox
            && window.PendingMouseDown is { Button: MouseButton.Left } down && activeHitbox.Bounds.Contains(down.Position))
        {
            style.Refine(groupActive.Style);
        }
        if (_groupDragOverStyles is { } groupDragOver && cx.ActiveDrag is { } groupDrag && _hitbox is not null
            && AcceptsDrag(groupDrag, window, cx))
        {
            Type type = groupDrag.Value.GetType();
            foreach ((Type styleType, string group, StyleRefinement refinement) in groupDragOver)
            {
                if (styleType.IsAssignableFrom(type) && window.StyleFromGroup(group) is { } groupHitbox && groupHitbox.IsHovered(window))
                {
                    style.Refine(refinement);
                }
            }
        }
        if (_dragOverStyles is { } dragOver && cx.ActiveDrag is { } drag && _hitbox is { } hitbox && hitbox.IsHovered(window)
            && AcceptsDrag(drag, window, cx))
        {
            Type type = drag.Value.GetType();
            foreach ((Type styleType, StyleRefinement refinement) in dragOver)
            {
                if (styleType.IsAssignableFrom(type))
                {
                    style.Refine(refinement);
                }
            }
        }
    }

    /// <summary>Runs <paramref name="handler"/> for pinch gestures over this element, in the bubble phase (Rust's <c>on_pinch</c>).</summary>
    public Div OnPinch(Action<PinchEvent, Window, App> handler)
    {
        (_pinchListeners ??= []).Add((DispatchPhase.Bubble, handler));
        return this;
    }

    /// <summary>Runs <paramref name="handler"/> for every pinch gesture in the capture phase, wherever it is (Rust's <c>capture_pinch</c>).</summary>
    public Div CapturePinch(Action<PinchEvent, Window, App> handler)
    {
        (_pinchListeners ??= []).Add((DispatchPhase.Capture, handler));
        return this;
    }

    /// <summary>Runs <paramref name="handler"/> when the trackpad pressure changes over this element, in the bubble phase (Rust's <c>on_mouse_pressure</c>).</summary>
    public Div OnMousePressure(Action<MousePressureEvent, Window, App> handler)
    {
        (_pressureListeners ??= []).Add((DispatchPhase.Bubble, handler));
        return this;
    }

    /// <summary>Like <see cref="OnMousePressure"/>, in the capture phase (Rust's <c>capture_mouse_pressure</c>); also only while hovered.</summary>
    public Div CaptureMousePressure(Action<MousePressureEvent, Window, App> handler)
    {
        (_pressureListeners ??= []).Add((DispatchPhase.Capture, handler));
        return this;
    }

    /// <summary>
    /// Runs <paramref name="handler"/> for back gestures (iOS's swipe from the leading edge) that start over this element
    /// (Rust's <c>on_back_gesture</c>). The innermost such element claims the gesture: the listener prevents the default
    /// and stops propagation, so the platform runs the gesture and delivers its later phases at the same position.
    /// </summary>
    public Div OnBackGesture(Action<BackGestureEvent, Window, App> handler)
    {
        (_backGestureListeners ??= []).Add(handler);
        return this;
    }

    private void RegisterExtendedMouseListeners(Hitbox hitbox, Window window)
    {
        if (_backGestureListeners is { } backGestures)
        {
            window.OnMouseEvent<BackGestureEvent>((e, phase, w, cx) =>
            {
                if (phase != DispatchPhase.Bubble || !hitbox.IsHovered(w))
                {
                    return;
                }
                // The first listener claims it and stops propagation, so later ones (as separate listeners in Rust) don't run.
                backGestures[0](e, w, cx);
                w.PreventDefault();
                cx.StopPropagation();
            });
        }
        if (_pressureListeners is { } pressures)
        {
            window.OnMouseEvent<MousePressureEvent>((e, phase, w, cx) =>
            {
                foreach (var (listenerPhase, handler) in pressures)
                {
                    if (phase == listenerPhase && hitbox.IsHovered(w))
                    {
                        handler(e, w, cx);
                    }
                }
            });
        }
        if (_pinchListeners is { } pinches)
        {
            window.OnMouseEvent<PinchEvent>((e, phase, w, cx) =>
            {
                foreach (var (listenerPhase, handler) in pinches)
                {
                    // Keyboard input suppresses hover until the pointer moves, but not pinches (Rust's #1258).
                    if (phase == listenerPhase && (phase == DispatchPhase.Capture || hitbox.IsHoveredIgnoringLastInput(w)))
                    {
                        handler(e, w, cx);
                    }
                }
            });
        }
        if (_windowControlArea is { } controlArea)
        {
            window.InsertWindowControlHitbox(controlArea, hitbox);
        }
        InteractiveState? state = _state;

        if (_groupActiveStyle is not null)
        {
            // Pressing and releasing changes the group-active style.
            window.OnMouseEvent<MouseDownEvent>((_, phase, w, _) =>
            {
                if (phase == DispatchPhase.Capture)
                {
                    w.Refresh();
                }
            });
            window.OnMouseEvent<MouseUpEvent>((_, phase, w, _) =>
            {
                if (phase == DispatchPhase.Capture)
                {
                    w.Refresh();
                }
            });
        }

        if (_dragListener is { } drag && state is not null)
        {
            Point<Pixels> origin = hitbox.Bounds.Origin;
            CursorStyle? cursor = Style.MouseCursor;
            window.OnMouseEvent<MouseDownEvent>((e, phase, w, _) =>
            {
                if (phase == DispatchPhase.Bubble && e.Button == MouseButton.Left && hitbox.IsHovered(w))
                {
                    state.DragStart = e.Position;
                }
            });
            window.OnMouseEvent<MouseMoveEvent>((e, phase, w, cx) =>
            {
                if (phase != DispatchPhase.Bubble || state.DragStart is not { } start || cx.HasActiveDrag)
                {
                    return;
                }
                if (e.PressedButton != MouseButton.Left)
                {
                    state.DragStart = null;
                    return;
                }
                Point<Pixels> delta = e.Position - start;
                if (MathF.Sqrt((delta.X.Value * delta.X.Value) + (delta.Y.Value * delta.Y.Value)) <= DragThreshold)
                {
                    return;
                }
                state.DragStart = null;
                state.Pressed = false;
                Point<Pixels> cursorOffset = e.Position - origin;
                cx.ActiveDrag = new ActiveDrag(drag.Value, (rw, ra) => drag.Render(cursorOffset, rw, ra), cursorOffset, cursor)
                {
                    ExternalPayloadSource = drag.ExternalPayload,
                };
                w.Refresh();
                w.StopPropagation();
            });
            window.OnMouseEvent<MouseUpEvent>((_, phase, _, _) =>
            {
                if (phase == DispatchPhase.Capture)
                {
                    state.DragStart = null;
                }
            });
        }

        if (_dropListeners is { } drops)
        {
            Func<object, Window, App, bool>? canDrop = _canDrop;
            window.OnMouseEvent<MouseUpEvent>((_, phase, w, cx) =>
            {
                if (phase != DispatchPhase.Bubble || !hitbox.IsHovered(w) || cx.ActiveDrag is not { } active)
                {
                    return;
                }
                if (canDrop is not null && !canDrop(active.Value, w, cx))
                {
                    return;
                }
                Type type = active.Value.GetType();
                foreach ((Type dropType, Action<object, Window, App> handler) in drops)
                {
                    if (dropType.IsAssignableFrom(type))
                    {
                        handler(active.Value, w, cx);
                    }
                }
            });
        }

        if (_tooltip is { } build && state is not null)
        {
            RegisterTooltipListeners(hitbox, build, _tooltipHoverable, _tooltipShowDelay ?? TooltipShowDelay, state, window);
        }
    }

    private static void RegisterTooltipListeners(Hitbox hitbox, Func<Window, App, IIntoElement> build, bool hoverable, TimeSpan showDelay, InteractiveState state, Window window)
    {
        window.OnMouseEvent<MouseMoveEvent>((e, phase, w, cx) =>
        {
            if (phase != DispatchPhase.Capture)
            {
                return;
            }
            bool visible = ReferenceEquals(w.TooltipOwner, state);
            // A tooltip a long press showed stays until the touch ends (Rust's check_visible_and_update).
            if (visible && state.LongPressTooltipActive)
            {
                return;
            }
            bool hovered = hitbox.IsHovered(w) && e.PressedButton is null && !cx.HasActiveDrag;
            if (!hovered && visible && hoverable)
            {
                if (w.TooltipContainsMouse)
                {
                    CancelTooltipHide(state);
                }
                else
                {
                    ScheduleTooltipHide(state, w, cx);
                }
                return;
            }
            if (!hovered)
            {
                CancelTooltip(state, w);
                return;
            }
            CancelTooltipHide(state);
            if (state.TooltipPending || visible)
            {
                return;
            }
            state.TooltipPending = true;
            int generation = ++state.TooltipGeneration;
            _ = cx.ForegroundExecutor.Spawn(async () =>
            {
                await cx.ForegroundExecutor.Timer(showDelay);
                if (state.TooltipGeneration == generation && state.TooltipPending)
                {
                    state.TooltipPending = false;
                    w.ShowTooltip(build, state, hoverable);
                }
            });
        });
        window.OnMouseEvent<MouseDownEvent>((_, phase, w, _) =>
        {
            if (phase == DispatchPhase.Capture)
            {
                CancelTooltipUnlessHoverable(state, hoverable, w);
            }
        });
        window.OnMouseEvent<ScrollWheelEvent>((_, phase, w, _) =>
        {
            if (phase == DispatchPhase.Capture)
            {
                CancelTooltipUnlessHoverable(state, hoverable, w);
            }
        });
        // A touch long press shows the tooltip at once and claims the press; it hides when the touch ends (Rust's
        // LongPressEvent handler in register_tooltip_mouse_handlers).
        window.OnMouseEvent<LongPressEvent>((e, phase, w, cx) =>
        {
            if (phase != DispatchPhase.Bubble)
            {
                return;
            }
            switch (e.Phase)
            {
                case TouchPhase.Started when !w.DefaultPrevented && hitbox.IsHovered(w):
                    CancelTooltipHide(state);
                    state.TooltipPending = false;
                    state.TooltipGeneration++;
                    w.ShowTooltip(build, state, hoverable);
                    state.LongPressTooltipActive = true;
                    w.PreventDefault();
                    cx.StopPropagation();
                    break;
                case TouchPhase.Ended or TouchPhase.Cancelled when state.LongPressTooltipActive:
                    state.LongPressTooltipActive = false;
                    CancelTooltip(state, w);
                    cx.StopPropagation();
                    break;
                case TouchPhase.Started or TouchPhase.Moved or TouchPhase.Ended or TouchPhase.Cancelled:
                    break;
            }
        });
    }

    // A pending tooltip is cancelled; a visible hoverable one stays until the mouse leaves it (GPUI's
    // `clear_active_tooltip_if_not_hoverable`).
    private static void CancelTooltipUnlessHoverable(InteractiveState state, bool hoverable, Window window)
    {
        if (hoverable && ReferenceEquals(window.TooltipOwner, state))
        {
            return;
        }
        CancelTooltip(state, window);
    }

    private static void ScheduleTooltipHide(InteractiveState state, Window window, App cx)
    {
        if (state.TooltipHidePending)
        {
            return;
        }
        state.TooltipHidePending = true;
        int generation = ++state.TooltipHideGeneration;
        _ = cx.ForegroundExecutor.Spawn(async () =>
        {
            await cx.ForegroundExecutor.Timer(HoverableTooltipHideDelay);
            if (state.TooltipHideGeneration == generation && state.TooltipHidePending)
            {
                state.TooltipHidePending = false;
                window.HideTooltip(state);
            }
        });
    }

    private static void CancelTooltipHide(InteractiveState state)
    {
        if (state.TooltipHidePending)
        {
            state.TooltipHidePending = false;
            state.TooltipHideGeneration++;
        }
    }

    private static void CancelTooltip(InteractiveState state, Window window)
    {
        CancelTooltipHide(state);
        state.TooltipPending = false;
        state.TooltipGeneration++;
        window.HideTooltip(state);
    }
}
