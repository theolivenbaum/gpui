namespace Gpui;

internal readonly record struct MouseListener(Type EventType, Action<PlatformInput, DispatchPhase, Window, App> Handler);

/// <summary>Which hitboxes are under the mouse, topmost first.</summary>
internal sealed class HitTest
{
    private readonly List<HitboxId> _hovered = [];
    private readonly List<HitboxId> _hoveredForScroll = [];
    // With a touch-hover filter: the hitboxes under the pointer, which _hovered then differs from.
    private readonly List<HitboxId> _pointer = [];
    private bool _filtered;

    public IReadOnlyList<HitboxId> Ids => _hovered;

    public void Compute(List<Hitbox> hitboxes, Point<Pixels> position) => Compute(hitboxes, null, position, null);

    /// <summary>
    /// Hit-tests <paramref name="position"/>. With <paramref name="touchHovered"/> (the port-only
    /// <see cref="Window.TouchHover"/>'s <see cref="Gpui.TouchHover.TappedElements"/>), a hitbox whose element has an id
    /// (<paramref name="keys"/>, parallel to <paramref name="hitboxes"/>) is hovered only if that id is in the set,
    /// wherever the pointer is; hitboxes of elements without an id follow the pointer. Scroll targets always do.
    /// </summary>
    public void Compute(List<Hitbox> hitboxes, List<GlobalElementId>? keys, Point<Pixels> position, HashSet<GlobalElementId>? touchHovered)
    {
        _hovered.Clear();
        _hoveredForScroll.Clear();
        _pointer.Clear();
        _filtered = touchHovered is not null;
        List<HitboxId> pointer = _filtered ? _pointer : _hovered;
        bool blockedExceptScroll = false;
        for (int i = hitboxes.Count - 1; i >= 0; i--)
        {
            Hitbox hitbox = hitboxes[i];
            if (!hitbox.Bounds.Contains(position))
            {
                continue;
            }
            _hoveredForScroll.Add(hitbox.Id);
            if (!blockedExceptScroll)
            {
                pointer.Add(hitbox.Id);
            }
            if (hitbox.Behavior == HitboxBehavior.BlockMouse)
            {
                break;
            }
            blockedExceptScroll |= hitbox.Behavior == HitboxBehavior.BlockMouseExceptScroll;
        }
        if (touchHovered is null)
        {
            return;
        }
        for (int i = hitboxes.Count - 1; i >= 0; i--)
        {
            GlobalElementId key = keys![i];
            HitboxId id = hitboxes[i].Id;
            if (key != default ? touchHovered.Contains(key) : _pointer.Contains(id))
            {
                _hovered.Add(id);
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="id"/> is under the pointer, even where <see cref="Window.TouchHover"/> keeps hover on tapped
    /// elements instead (GPUI's <c>is_hovered_ignoring_last_input</c> queries this).
    /// </summary>
    public bool UnderPointer(HitboxId id) => (_filtered ? _pointer : _hovered).Contains(id);

    public bool Hovered(HitboxId id) => _hovered.Contains(id);

    public bool HoveredForScroll(HitboxId id) => _hoveredForScroll.Contains(id);

    public bool SameAs(HitTest other)
    {
        if (_hovered.Count != other._hovered.Count)
        {
            return false;
        }
        for (int i = 0; i < _hovered.Count; i++)
        {
            if (_hovered[i] != other._hovered[i])
            {
                return false;
            }
        }
        return true;
    }

    public void CopyFrom(HitTest other)
    {
        _hovered.Clear();
        _hovered.AddRange(other._hovered);
        _hoveredForScroll.Clear();
        _hoveredForScroll.AddRange(other._hoveredForScroll);
        _pointer.Clear();
        _pointer.AddRange(other._pointer);
        _filtered = other._filtered;
    }

    public void Clear()
    {
        _hovered.Clear();
        _hoveredForScroll.Clear();
        _pointer.Clear();
        _filtered = false;
    }
}

/// <summary>A node of the key dispatch tree, pushed by focusable or key-handling elements during paint.</summary>
internal sealed class DispatchNode
{
    public int Parent = -1;
    public KeyContext? Context;
    public FocusId? FocusId;
    public List<Action<PlatformInput, DispatchPhase, Window, App>>? KeyListeners;
    public List<(Type ActionType, Action<IAction, DispatchPhase, Window, App> Handler)>? ActionListeners;

    public void Reset()
    {
        Parent = -1;
        Context = null;
        FocusId = null;
        KeyListeners?.Clear();
        ActionListeners?.Clear();
    }
}

/// <summary>
/// An element styled from the group <see cref="Name"/> while painting: the group's depth in the
/// paint-time group stack (-1 if no such group was found), its hitbox, and whether the mouse was
/// inside it and it was hovered (GPUI's <c>OuterGroupBinding</c>).
/// </summary>
internal readonly record struct GroupBinding(string Name, int ProviderDepth, HitboxId Hitbox, bool WasContaining, bool WasHovered);

/// <summary>A view rendered inside <see cref="Parent"/> (null for the root), linked to the view's previous edge.</summary>
internal readonly record struct ViewEdge(EntityId View, EntityId? Parent, int PreviousOfView);

/// <summary>
/// An element drawn after the main tree (GPUI's <c>DeferredDraw</c>). A reused cached view
/// carries its deferred draws over with no element, replaying the recorded ranges instead.
/// </summary>
internal struct DeferredDraw
{
    public Element? Element;
    public int Priority;
    public Point<Pixels> Offset;
    public TextStyle TextStyle;
    public GlobalElementId[] IdStack;
    public EntityId? View;
    public PrepaintIndex PrepaintStart;
    public PrepaintIndex PrepaintEnd;
    public PaintIndex PaintStart;
    public PaintIndex PaintEnd;

    /// <summary>
    /// The dispatch node the deferring element was painted under, so the deferred element's key and action dispatch
    /// bubbles through its ancestors (Rust's <c>parent_node</c>); -1 until then, which leaves the window's root node.
    /// </summary>
    public int ParentDispatchNode;
}

/// <summary>Everything one frame recorded: the scene plus what's needed to dispatch events to it.</summary>
internal sealed class Frame : IDisposable
{
    private readonly List<DispatchNode> _nodePool = [];

    public Scene Scene { get; } = new();
    public List<Hitbox> Hitboxes { get; } = [];

    /// <summary>The view that inserted each hitbox (parallel to <see cref="Hitboxes"/>), redrawn when its hover changes.</summary>
    public List<EntityId?> HitboxOwners { get; } = [];

    /// <summary>
    /// The id of the element that inserted each hitbox (parallel to <see cref="Hitboxes"/>; default when it had none), for
    /// the port-only <see cref="Window.TouchHover"/>, which tells tapped elements apart across frames by it.
    /// </summary>
    public List<GlobalElementId> HitboxKeys { get; } = [];
    public List<MouseListener> MouseListeners { get; } = [];
    public List<(HitboxId Hitbox, CursorStyle Style)> CursorStyles { get; } = [];
    public Dictionary<(GlobalElementId, Type), object> ElementStates { get; } = [];
    public HashSet<EntityId> RenderedViews { get; } = [];

    /// <summary>Each rendered view and the view it was rendered in, append-only (GPUI's dispatch tree view ids).</summary>
    public List<ViewEdge> ViewEdges { get; } = [];

    /// <summary>The latest <see cref="ViewEdges"/> entry of each view; entries link to the view's earlier ones.</summary>
    public Dictionary<EntityId, int> ViewEdgeHeads { get; } = [];

    /// <summary>Element state keys written this frame, in order (GPUI's <c>accessed_element_states</c>).</summary>
    public List<(GlobalElementId Id, Type Type)> AccessedElementStates { get; } = [];

    /// <summary>
    /// Entities read or updated while this frame was drawn, append-only so cached views replay
    /// theirs (GPUI's <c>accessed_entities</c>). The window redraws when one of them notifies.
    /// </summary>
    public List<EntityId> AccessedEntities { get; } = [];

    /// <summary>Group lookups made while painting, append-only so cached views replay theirs.</summary>
    public List<GroupBinding> GroupBindings { get; } = [];

    /// <summary>Draws deferred to after the main tree, with the ranges they recorded.</summary>
    public List<DeferredDraw> DeferredDraws { get; } = [];
    public HitTest HitTest { get; } = new();
    public List<DispatchNode> DispatchNodes { get; } = [];
    public Dictionary<FocusId, int> FocusableNodes { get; } = [];
    public List<int> DispatchStack { get; } = [];
    public List<FocusId> FocusPath { get; } = [];

    /// <summary>Elements created while this frame was drawn; recycled when the frame is cleared.</summary>
    public ElementArena Elements { get; } = new();

    /// <summary>The focused element's text input handler, registered during paint (the last one wins).</summary>
    public IInputHandler? InputHandler => InputHandlers.Count > 0 ? InputHandlers[^1] : null;

    /// <summary>Every input handler registered during paint, append-only so cached views can replay theirs.</summary>
    public List<IInputHandler> InputHandlers { get; } = [];

    public TabStopMap TabStops { get; } = new();

    public List<(WindowControlArea Area, HitboxId Hitbox)> WindowControlHitboxes { get; } = [];

    /// <summary>The accessibility nodes built during prepaint (empty unless assistive technology is connected).</summary>
    public A11yFrameTree A11y { get; } = new();

    public void Clear()
    {
        A11y.Clear();
        WindowControlHitboxes.Clear();
        TabStops.Clear();
        Elements.Release();
        InputHandlers.Clear();
        Scene.Clear();
        Hitboxes.Clear();
        HitboxOwners.Clear();
        HitboxKeys.Clear();
        ViewEdges.Clear();
        ViewEdgeHeads.Clear();
        AccessedElementStates.Clear();
        AccessedEntities.Clear();
        GroupBindings.Clear();
        DeferredDraws.Clear();
        MouseListeners.Clear();
        CursorStyles.Clear();
        ElementStates.Clear();
        RenderedViews.Clear();
        HitTest.Clear();
        foreach (DispatchNode node in DispatchNodes)
        {
            node.Reset();
            _nodePool.Add(node);
        }
        DispatchNodes.Clear();
        FocusableNodes.Clear();
        DispatchStack.Clear();
        FocusPath.Clear();
    }

    public void AddViewEdge(EntityId view, EntityId? parent)
    {
        int previous = ViewEdgeHeads.TryGetValue(view, out int head) ? head : -1;
        ViewEdgeHeads[view] = ViewEdges.Count;
        ViewEdges.Add(new ViewEdge(view, parent, previous));
        RenderedViews.Add(view);
    }

    public void ComputeHitTest(Point<Pixels> position, HashSet<GlobalElementId>? touchHovered = null) =>
        HitTest.Compute(Hitboxes, HitboxKeys, position, touchHovered);

    /// <summary>Adds the ids of the elements hovered at <paramref name="position"/> (those with one) to <paramref name="keys"/>.</summary>
    public void CollectHoveredKeys(Point<Pixels> position, HashSet<GlobalElementId> keys)
    {
        for (int i = Hitboxes.Count - 1; i >= 0; i--)
        {
            Hitbox hitbox = Hitboxes[i];
            if (!hitbox.Bounds.Contains(position))
            {
                continue;
            }
            if (HitboxKeys[i] != default)
            {
                keys.Add(HitboxKeys[i]);
            }
            if (hitbox.Behavior is HitboxBehavior.BlockMouse or HitboxBehavior.BlockMouseExceptScroll)
            {
                return;
            }
        }
    }

    public DispatchNode RentNode()
    {
        if (_nodePool.Count > 0)
        {
            DispatchNode node = _nodePool[^1];
            _nodePool.RemoveAt(_nodePool.Count - 1);
            return node;
        }
        return new DispatchNode();
    }

    public void Dispose() => Clear();
}
