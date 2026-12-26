namespace Gpui;

/// <summary>
/// The element inspector (port of GPUI's <c>inspector</c> feature in <c>window.rs</c>): when open, the root is laid out
/// 30 rem narrower and the <see cref="Gpui.Inspector"/> view is drawn in the strip on the right; while picking,
/// every div gets a hitbox, cached views render in full, mouse input goes to the inspector (move hovers, the wheel
/// picks deeper, a click selects) and the hovered element is highlighted.
/// </summary>
public sealed partial class Window
{
    // GPUI highlights the picked element with this color (`rgba(0x61afef4d)`).
    private static readonly Rgba InspectorHighlight = Gpui.Rgba.FromRgba(0x61afef4d);

    // Kept in sync with the X11 backend's lines per scroll notch, as in Rust.
    private const float InspectorScrollLines = 3;
    private const float InspectorScrollPixelsPerLayer = 36;

    private Entity<Inspector>? _inspector;
    // Allocated only while the inspector is open, so a closed inspector costs nothing.
    private Dictionary<InspectorElementPath, int>? _inspectorInstanceIds;
    private Dictionary<HitboxId, InspectorElementId>? _nextInspectorHitboxes;
    private Dictionary<HitboxId, InspectorElementId>? _renderedInspectorHitboxes;

    /// <summary>The open inspector, or null (GPUI keeps it in <c>Window::inspector</c>).</summary>
    public Entity<Inspector>? Inspector => _inspector;

    /// <summary>Whether the inspector is open (GPUI's <c>inspector_enabled</c>).</summary>
    public bool IsInspectorOpen => _inspector is not null;

    /// <summary>Opens or closes the inspector (GPUI's <c>toggle_inspector</c>). A new inspector starts picking.</summary>
    public void ToggleInspector()
    {
        if (_inspector is null)
        {
            _inspector = _app.New(() => new Inspector());
            _inspectorInstanceIds = [];
            _nextInspectorHitboxes = [];
            _renderedInspectorHitboxes = [];
        }
        else
        {
            _inspector = null;
            _inspectorInstanceIds = null;
            _nextInspectorHitboxes = null;
            _renderedInspectorHitboxes = null;
            EndViewCacheBypass(ViewCacheBypass.Inspector);
        }
        Refresh();
    }

    /// <summary>Whether the inspector is open and picking an element (GPUI's <c>is_inspector_picking</c>).</summary>
    public bool IsInspectorPicking => _inspector is { } inspector && inspector.Read(_app).IsPicking;

    /// <summary>
    /// Runs <paramref name="update"/> with the inspector state of type <typeparamref name="TState"/> of the element
    /// <paramref name="inspectorId"/>, if that element is the inspector's active one (GPUI's
    /// <c>with_inspector_state</c>); returns false otherwise. The state set by <paramref name="update"/> is kept for
    /// the next call.
    /// </summary>
    public bool WithInspectorState<TState>(InspectorElementId? inspectorId, InspectorStateUpdate<TState, bool> update) where TState : class =>
        WithInspectorState(inspectorId, update, out _);

    /// <inheritdoc cref="WithInspectorState{TState}(InspectorElementId?, InspectorStateUpdate{TState, bool})"/>
    public bool WithInspectorState<TState, TResult>(InspectorElementId? inspectorId, InspectorStateUpdate<TState, TResult> update, out TResult? result)
        where TState : class
    {
        result = default;
        if (inspectorId is null || _inspector is not { } inspector || inspector.Read(_app).ActiveElementId != inspectorId)
        {
            return false;
        }
        result = inspector.Update(_app, (state, _) => state.WithActiveElementState(this, update));
        return true;
    }

    /// <summary>Gives the element at <paramref name="path"/> its instance number in this frame (GPUI's <c>build_inspector_element_id</c>).</summary>
    internal InspectorElementId BuildInspectorElementId(InspectorElementPath path)
    {
        Dictionary<InspectorElementPath, int> ids = _inspectorInstanceIds!;
        ids.TryGetValue(path, out int instance);
        ids[path] = instance + 1;
        return new InspectorElementId(path, instance);
    }

    /// <summary>How many elements share each inspector path in the last frame drawn (for tests).</summary>
    internal IReadOnlyDictionary<InspectorElementPath, int>? InspectorInstanceCounts => _inspectorInstanceIds;

    /// <summary>The inspector element of each pickable hitbox of the last frame drawn (for tests).</summary>
    internal IReadOnlyDictionary<HitboxId, InspectorElementId>? InspectorHitboxes => _renderedInspectorHitboxes;

    /// <summary>The hitbox <paramref name="id"/> of the last frame drawn (for tests).</summary>
    internal Hitbox RenderedFrameHitbox(HitboxId id) => _renderedFrame.Hitboxes.First(hitbox => hitbox.Id == id);

    /// <summary>The bounds of the pickable hitbox of <paramref name="id"/> in the last frame drawn (for tests).</summary>
    internal Bounds<Pixels> InspectorRenderedBounds(InspectorElementId id) =>
        RenderedFrameHitbox(_renderedInspectorHitboxes!.First(entry => entry.Value == id).Key).Bounds;

    /// <summary>
    /// Registers a hitbox that inspector picking can select (GPUI's <c>insert_inspector_hitbox</c>). Only while
    /// picking: called in prepaint or paint.
    /// </summary>
    public void InsertInspectorHitbox(HitboxId hitboxId, InspectorElementId? inspectorId)
    {
        if (inspectorId is not null && _nextInspectorHitboxes is { } hitboxes && IsInspectorPicking)
        {
            hitboxes[hitboxId] = inspectorId;
        }
    }

    /// <summary>Starts an inspector frame: picking bypasses view caching (GPUI's <c>caching_disabled</c> check).</summary>
    private void BeginInspectorFrame()
    {
        _inspectorInstanceIds?.Clear();
        _nextInspectorHitboxes?.Clear();
        // Set directly rather than through BeginViewCacheBypass: this frame is the one that must render in full.
        if (IsInspectorPicking)
        {
            _viewCacheBypass |= ViewCacheBypass.Inspector;
        }
        else
        {
            _viewCacheBypass &= ~ViewCacheBypass.Inspector;
        }
    }

    private void EndInspectorFrame() => (_renderedInspectorHitboxes, _nextInspectorHitboxes) = (_nextInspectorHitboxes, _renderedInspectorHitboxes);

    /// <summary>The width the open inspector takes from the root (30 rem, GPUI's <c>_inspector_width</c>).</summary>
    private Pixels InspectorWidth => _inspector is null ? 0 : RemSize * 30;

    /// <summary>Lays out and prepaints the inspector view in its strip on the right (GPUI's <c>prepaint_inspector</c>).</summary>
    private Element? PrepaintInspector()
    {
        if (_inspector is not { } inspector)
        {
            return null;
        }
        Pixels width = InspectorWidth;
        Element element = AnyView.From(inspector).IntoElement();
        element.LayoutAsRoot(new SizeOf<AvailableSpace>(AvailableSpace.Definite(width), AvailableSpace.Definite(ViewportSize.Height)), this, _app);
        element.PrepaintAt(new Point<Pixels>(ViewportSize.Width - width, 0), this, _app);
        return element;
    }

    private void PaintInspector(Element? element) => element?.PaintInternal(this, _app);

    /// <summary>Highlights the element picking would select (GPUI's <c>paint_inspector_hitbox</c>).</summary>
    private void PaintInspectorHitbox()
    {
        if (_inspector is not { } inspector || _nextInspectorHitboxes is not { } hitboxes)
        {
            return;
        }
        if (HoveredInspectorHitbox(inspector.Read(_app), _nextFrame, hitboxes) is ({ } hitboxId, _))
        {
            foreach (Hitbox hitbox in _nextFrame.Hitboxes)
            {
                if (hitbox.Id == hitboxId)
                {
                    PaintQuad(Gpui.PaintQuad.Fill(hitbox.Bounds, InspectorHighlight));
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Handles mouse input while picking (GPUI's <c>handle_inspector_mouse_event</c>): moves hover, a mouse down
    /// selects, the wheel moves the pick depth through the stack of hit hitboxes. Returns whether it consumed the event.
    /// </summary>
    private bool HandleInspectorMouseEvent(PlatformInput input)
    {
        if (!IsInspectorPicking || _inspector is not { } inspector || _renderedInspectorHitboxes is not { } hitboxes)
        {
            return false;
        }
        UpdateCursorStyle();
        switch (input)
        {
            case MouseMoveEvent:
                inspector.Update(_app, (state, _) =>
                {
                    if (HoveredInspectorHitbox(state, _renderedFrame, hitboxes) is (_, { } id))
                    {
                        state.Hover(id, this);
                    }
                });
                break;
            case MouseDownEvent:
                inspector.Update(_app, (state, _) =>
                {
                    if (HoveredInspectorHitbox(state, _renderedFrame, hitboxes) is (_, { } id))
                    {
                        state.Select(id, this);
                    }
                });
                break;
            case ScrollWheelEvent scroll:
                float deltaY = scroll.Delta.PixelDelta(InspectorScrollPixelsPerLayer / InspectorScrollLines).Y.Value;
                inspector.Update(_app, (state, _) =>
                {
                    if (state.PickDepth is not { } depth)
                    {
                        return;
                    }
                    depth += deltaY / InspectorScrollPixelsPerLayer;
                    float maxDepth = _renderedFrame.HitTest.Ids.Count - 0.5f;
                    state.PickDepth = depth < 0 ? 0 : depth > maxDepth ? maxDepth : depth;
                    if (HoveredInspectorHitbox(state, _renderedFrame, hitboxes) is (_, { } id))
                    {
                        state.SetActiveElementId(id, this);
                    }
                });
                break;
            default:
                break;
        }
        return true;
    }

    /// <summary>
    /// The pickable hitbox under the mouse, skipping as many hit hitboxes as the pick depth (GPUI's
    /// <c>hovered_inspector_hitbox</c>).
    /// </summary>
    private static (HitboxId Hitbox, InspectorElementId Id)? HoveredInspectorHitbox(Inspector inspector, Frame frame, Dictionary<HitboxId, InspectorElementId> hitboxes)
    {
        if (inspector.PickDepth is not { } pickDepth)
        {
            return null;
        }
        IReadOnlyList<HitboxId> ids = frame.HitTest.Ids;
        int depth = Math.Max((int)pickDepth, 0);
        int skip = Math.Min(depth, Math.Max(ids.Count - 1, 0));
        for (int i = skip; i < ids.Count; i++)
        {
            if (hitboxes.TryGetValue(ids[i], out InspectorElementId? id))
            {
                return (ids[i], id);
            }
        }
        return null;
    }
}
