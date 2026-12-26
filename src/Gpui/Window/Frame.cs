namespace Gpui;

internal readonly record struct MouseListener(Type EventType, Action<PlatformInput, DispatchPhase, Window, App> Handler);

/// <summary>Which hitboxes are under the mouse, topmost first.</summary>
internal sealed class HitTest
{
    private readonly List<HitboxId> _hovered = [];
    private readonly List<HitboxId> _hoveredForScroll = [];

    public IReadOnlyList<HitboxId> Ids => _hovered;

    public void Compute(List<Hitbox> hitboxes, Point<Pixels> position)
    {
        _hovered.Clear();
        _hoveredForScroll.Clear();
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
                _hovered.Add(hitbox.Id);
            }
            switch (hitbox.Behavior)
            {
                case HitboxBehavior.Normal:
                    break;
                case HitboxBehavior.BlockMouse:
                    return;
                case HitboxBehavior.BlockMouseExceptScroll:
                    blockedExceptScroll = true;
                    break;
            }
        }
    }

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
    }

    public void Clear()
    {
        _hovered.Clear();
        _hoveredForScroll.Clear();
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

    public void ComputeHitTest(Point<Pixels> position) => HitTest.Compute(Hitboxes, position);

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
