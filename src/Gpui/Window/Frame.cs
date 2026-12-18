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

/// <summary>Everything one frame recorded: the scene plus what's needed to dispatch events to it.</summary>
internal sealed class Frame : IDisposable
{
    private readonly List<DispatchNode> _nodePool = [];

    public Scene Scene { get; } = new();
    public List<Hitbox> Hitboxes { get; } = [];
    public List<MouseListener> MouseListeners { get; } = [];
    public List<(HitboxId Hitbox, CursorStyle Style)> CursorStyles { get; } = [];
    public Dictionary<(GlobalElementId, Type), object> ElementStates { get; } = [];
    public HashSet<EntityId> RenderedViews { get; } = [];
    public HitTest HitTest { get; } = new();
    public List<DispatchNode> DispatchNodes { get; } = [];
    public Dictionary<FocusId, int> FocusableNodes { get; } = [];
    public List<int> DispatchStack { get; } = [];
    public List<FocusId> FocusPath { get; } = [];

    /// <summary>Elements created while this frame was drawn; recycled when the frame is cleared.</summary>
    public ElementArena Elements { get; } = new();

    /// <summary>The focused element's text input handler, registered during paint.</summary>
    public IInputHandler? InputHandler { get; set; }

    public TabStopMap TabStops { get; } = new();

    public List<(WindowControlArea Area, HitboxId Hitbox)> WindowControlHitboxes { get; } = [];

    public void Clear()
    {
        WindowControlHitboxes.Clear();
        TabStops.Clear();
        Elements.Release();
        InputHandler = null;
        Scene.Clear();
        Hitboxes.Clear();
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
