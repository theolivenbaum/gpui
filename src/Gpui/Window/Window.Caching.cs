using System.Runtime.InteropServices;

namespace Gpui;

/// <summary>
/// A position in every per-frame buffer written during prepaint (GPUI's <c>PrepaintStateIndex</c>).
/// The buffers are append-only, so a pair of indices delimits what one subtree recorded.
/// </summary>
internal readonly record struct PrepaintIndex(
    int Hitboxes,
    int DeferredDraws,
    int ElementStates,
    int ViewEdges,
    int Elements,
    int AccessedEntities,
    TextSystem.LineLayoutIndex Lines,
    int A11yNodes);

/// <summary>A position in every per-frame buffer written during paint (GPUI's <c>PaintIndex</c>).</summary>
internal readonly record struct PaintIndex(
    int SceneOperations,
    int MouseListeners,
    int DispatchNodes,
    int CursorStyles,
    int InputHandlers,
    int TabStops,
    int WindowControlHitboxes,
    int GroupBindings,
    int ElementStates,
    int ViewEdges,
    int Elements,
    int AccessedEntities,
    TextSystem.LineLayoutIndex Lines,
    int NativeViews);

/// <summary>Reasons to render cached views every frame instead of reusing their output.</summary>
[Flags]
internal enum ViewCacheBypass : byte
{
    None = 0,
    /// <summary>An assistive technology is reading the window (GPUI's <c>is_a11y_active</c>).</summary>
    Accessibility = 1,
    /// <summary>The inspector is picking an element (GPUI's <c>is_inspector_picking</c>).</summary>
    Inspector = 2,
}

/// <summary>What a cached view's output depends on besides its own state (GPUI's <c>ViewCacheKey</c>).</summary>
internal readonly record struct ViewCacheKey(
    Bounds<Pixels> Bounds,
    ContentMask<Pixels> ContentMask,
    TextStyle TextStyle,
    Pixels RemSize,
    float ScaleFactor,
    TransformationMatrix PaintTransform = default);

/// <summary>A cached view's recorded output: the ranges it wrote last frame and the key they were drawn with.</summary>
internal sealed class CachedViewState
{
    public ViewCacheKey Key;
    public PrepaintIndex PrepaintStart;
    public PrepaintIndex PrepaintEnd;
    public PaintIndex PaintStart;
    public PaintIndex PaintEnd;
    public ulong PrepaintDraw;
    public ulong PaintDraw;
    public float PaintOpacity;

    /// <summary>How many groups were open around the view when it rendered (prepaint).</summary>
    public int GroupDepth;

    /// <summary>The layout scopes the view's rendering requested (or kept, for cached views inside it), kept alive while it replays.</summary>
    public readonly List<ulong> LayoutScopes = [];
}

// Cached views (Rust: view.rs `ViewElement::cached`, window.rs `reuse_prepaint`/`reuse_paint`,
// `dirty_views`, `mark_view_dirty`). A cached view that wasn't notified since the last frame,
// and whose bounds, content mask, text style, rem size and scale didn't change, replays the
// ranges it recorded in the previous frame instead of rendering again.
public sealed partial class Window
{
    // Views notified since the last frame started; turned into `_dirtyViews` (with their
    // ancestors) when the next frame starts, so notifications during a draw count for the next.
    private readonly HashSet<EntityId> _notifiedViews = [];
    private readonly HashSet<EntityId> _dirtyViews = [];
    private readonly List<EntityId> _dirtyWalk = [];
    private bool _refreshRequested = true;
    private bool _refreshing;
    private ulong _drawGeneration;

    /// <summary>
    /// Whether the frame being drawn ignores cached views: after <see cref="Refresh"/>, or while
    /// something needs every view's full output (see <see cref="ViewCacheBypass"/>).
    /// </summary>
    internal bool IsRefreshing => _refreshing || _viewCacheBypass != ViewCacheBypass.None;

    private ViewCacheBypass _viewCacheBypass;

    /// <summary>What currently makes cached views render every frame.</summary>
    internal ViewCacheBypass ViewCacheBypass => _viewCacheBypass;

    /// <summary>
    /// Makes cached views render every frame until <see cref="EndViewCacheBypass"/> (GPUI skips reuse
    /// while accessibility is active, so the tree it builds while rendering is complete, and while
    /// the inspector picks elements). Redraws everything now.
    /// </summary>
    internal void BeginViewCacheBypass(ViewCacheBypass reason)
    {
        if ((_viewCacheBypass & reason) == 0)
        {
            _viewCacheBypass |= reason;
            Refresh();
        }
    }

    internal void EndViewCacheBypass(ViewCacheBypass reason) => _viewCacheBypass &= ~reason;

    /// <summary>Whether <paramref name="view"/> or a view it renders was notified since the last frame.</summary>
    internal bool IsViewDirty(EntityId view) => _dirtyViews.Contains(view);

    internal ulong DrawGeneration => _drawGeneration;

    /// <summary>Marks <paramref name="view"/> (and so its ancestors) to be rendered again in the next frame.</summary>
    internal void MarkViewNotified(EntityId view)
    {
        _notifiedViews.Add(view);
        Invalidate();
    }

    /// <summary>
    /// Turns the views notified since the last frame into the dirty set: each one and every view
    /// it was rendered inside, following last frame's view tree (GPUI's <c>mark_view_dirty</c>).
    /// </summary>
    private void ComputeDirtyViews()
    {
        _dirtyViews.Clear();
        Frame frame = _renderedFrame;
        foreach (EntityId notified in _notifiedViews)
        {
            _dirtyWalk.Add(notified);
        }
        _notifiedViews.Clear();
        while (_dirtyWalk.Count > 0)
        {
            EntityId view = _dirtyWalk[^1];
            _dirtyWalk.RemoveAt(_dirtyWalk.Count - 1);
            if (!_dirtyViews.Add(view) || !frame.ViewEdgeHeads.TryGetValue(view, out int edge))
            {
                continue;
            }
            for (; edge >= 0; edge = frame.ViewEdges[edge].PreviousOfView)
            {
                if (frame.ViewEdges[edge].Parent is { } parent && !_dirtyViews.Contains(parent))
                {
                    _dirtyWalk.Add(parent);
                }
            }
        }
    }

    /// <summary>Marks the views that own hitboxes whose hover state changed, so hover-dependent output is redrawn.</summary>
    private void MarkHoverChangedViews(HitTest previous, HitTest current)
    {
        MarkOwnersOfMissing(previous.Ids, current);
        MarkOwnersOfMissing(current.Ids, previous);

        void MarkOwnersOfMissing(IReadOnlyList<HitboxId> ids, HitTest other)
        {
            for (int i = 0; i < ids.Count; i++)
            {
                if (!other.Hovered(ids[i]))
                {
                    MarkHitboxOwner(ids[i]);
                }
            }
        }
    }

    private void MarkHitboxOwner(HitboxId id)
    {
        List<Hitbox> hitboxes = _renderedFrame.Hitboxes;
        for (int i = hitboxes.Count - 1; i >= 0; i--)
        {
            if (hitboxes[i].Id == id)
            {
                if (_renderedFrame.HitboxOwners[i] is { } owner)
                {
                    _notifiedViews.Add(owner);
                }
                return;
            }
        }
    }

    // ---- Recording and reusing ranges -----------------------------------------------------

    internal PrepaintIndex CurrentPrepaintIndex()
    {
        Frame frame = _nextFrame;
        return new PrepaintIndex(
            frame.Hitboxes.Count,
            frame.DeferredDraws.Count,
            frame.AccessedElementStates.Count,
            frame.ViewEdges.Count,
            frame.Elements.Count,
            frame.AccessedEntities.Count,
            _app.TextSystemCore.LayoutIndex(),
            frame.A11y.Count);
    }

    internal PaintIndex CurrentPaintIndex()
    {
        Frame frame = _nextFrame;
        return new PaintIndex(
            frame.Scene.PaintOperationCount,
            frame.MouseListeners.Count,
            frame.DispatchNodes.Count,
            frame.CursorStyles.Count,
            frame.InputHandlers.Count,
            frame.TabStops.OperationCount,
            frame.WindowControlHitboxes.Count,
            frame.GroupBindings.Count,
            frame.AccessedElementStates.Count,
            frame.ViewEdges.Count,
            frame.Elements.Count,
            frame.AccessedEntities.Count,
            _app.TextSystemCore.LayoutIndex(),
            frame.Scene.NativeViews.Count);
    }

    /// <summary>Copies what the previous frame recorded between two prepaint indices into this frame (GPUI's <c>reuse_prepaint</c>).</summary>
    internal void ReusePrepaint(in PrepaintIndex start, in PrepaintIndex end)
    {
        Frame previous = _renderedFrame;
        Frame next = _nextFrame;
        PrepaintIndex target = CurrentPrepaintIndex();
        for (int i = start.Hitboxes; i < end.Hitboxes; i++)
        {
            next.Hitboxes.Add(previous.Hitboxes[i]);
            next.HitboxOwners.Add(previous.HitboxOwners[i]);
            next.HitboxKeys.Add(previous.HitboxKeys[i]);
        }
        for (int i = start.DeferredDraws; i < end.DeferredDraws; i++)
        {
            // The element belongs to the previous frame: the deferred pass replays its ranges.
            DeferredDraw draw = previous.DeferredDraws[i];
            draw.Element = null;
            next.DeferredDraws.Add(draw);
        }
        ReuseElementStates(start.ElementStates, end.ElementStates);
        ReuseViewEdges(start.ViewEdges, end.ViewEdges);
        next.Elements.TakeFrom(previous.Elements, start.Elements, end.Elements);
        ReuseAccessedEntities(start.AccessedEntities, end.AccessedEntities);
        _app.TextSystemCore.ReuseLayouts(start.Lines, end.Lines);
        if (_a11yActiveThisFrame)
        {
            next.A11y.CopyRange(previous.A11y, start.A11yNodes, end.A11yNodes);
        }

        // Cached views nested in the range now have their output at new positions.
        for (int i = start.ElementStates; i < end.ElementStates; i++)
        {
            if (previous.AccessedElementStates[i].Type == typeof(CachedViewState)
                && next.ElementStates.TryGetValue(previous.AccessedElementStates[i], out object? value)
                && value is CachedViewState nested
                && nested.PrepaintDraw + 1 == _drawGeneration)
            {
                nested.PrepaintStart = Shift(nested.PrepaintStart, start, target);
                nested.PrepaintEnd = Shift(nested.PrepaintEnd, start, target);
                nested.PrepaintDraw = _drawGeneration;
            }
        }
    }

    private static PrepaintIndex Shift(in PrepaintIndex index, in PrepaintIndex from, in PrepaintIndex to) => new(
        index.Hitboxes - from.Hitboxes + to.Hitboxes,
        index.DeferredDraws - from.DeferredDraws + to.DeferredDraws,
        index.ElementStates - from.ElementStates + to.ElementStates,
        index.ViewEdges - from.ViewEdges + to.ViewEdges,
        index.Elements - from.Elements + to.Elements,
        index.AccessedEntities - from.AccessedEntities + to.AccessedEntities,
        Shift(index.Lines, from.Lines, to.Lines),
        index.A11yNodes - from.A11yNodes + to.A11yNodes);

    private static PaintIndex Shift(in PaintIndex index, in PaintIndex from, in PaintIndex to) => new(
        index.SceneOperations - from.SceneOperations + to.SceneOperations,
        index.MouseListeners - from.MouseListeners + to.MouseListeners,
        index.DispatchNodes - from.DispatchNodes + to.DispatchNodes,
        index.CursorStyles - from.CursorStyles + to.CursorStyles,
        index.InputHandlers - from.InputHandlers + to.InputHandlers,
        index.TabStops - from.TabStops + to.TabStops,
        index.WindowControlHitboxes - from.WindowControlHitboxes + to.WindowControlHitboxes,
        index.GroupBindings - from.GroupBindings + to.GroupBindings,
        index.ElementStates - from.ElementStates + to.ElementStates,
        index.ViewEdges - from.ViewEdges + to.ViewEdges,
        index.Elements - from.Elements + to.Elements,
        index.AccessedEntities - from.AccessedEntities + to.AccessedEntities,
        Shift(index.Lines, from.Lines, to.Lines),
        index.NativeViews - from.NativeViews + to.NativeViews);

    private static TextSystem.LineLayoutIndex Shift(TextSystem.LineLayoutIndex index, TextSystem.LineLayoutIndex from, TextSystem.LineLayoutIndex to) =>
        new(to.Generation, index.Lines - from.Lines + to.Lines, index.Texts - from.Texts + to.Texts);

    /// <summary>
    /// Copies what the previous frame recorded between two paint indices into this frame (GPUI's
    /// <c>reuse_paint</c>). Returns whether a group outside the range that the output styled itself
    /// from is now hovered differently.
    /// </summary>
    /// <summary>
    /// Paints the primitives of a range painted earlier in this frame again (only the scene: the
    /// range's listeners and states are already in the frame). See <see cref="ViewElement"/>.
    /// </summary>
    internal void RepaintCurrentFrameRange(in PaintIndex start, in PaintIndex end) =>
        _nextFrame.Scene.Replay(_nextFrame.Scene, start.SceneOperations, end.SceneOperations);

    internal bool ReusePaint(in PaintIndex start, in PaintIndex end, int recordedGroupDepth = 0)
    {
        int groupDelta = _groupHitboxes.Count - recordedGroupDepth;
        Frame previous = _renderedFrame;
        Frame next = _nextFrame;
        PaintIndex target = CurrentPaintIndex();
        next.Scene.Replay(previous.Scene, start.SceneOperations, end.SceneOperations);
        // Native views' paint records replay with the scene, as Rust's are primitives; a view painted earlier in this
        // frame too is dropped again when the scene finishes (only its first paint counts).
        for (int i = start.NativeViews; i < end.NativeViews; i++)
        {
            next.Scene.NativeViews.Add(previous.Scene.NativeViews[i]);
        }
        for (int i = start.MouseListeners; i < end.MouseListeners; i++)
        {
            next.MouseListeners.Add(previous.MouseListeners[i]);
        }
        ReuseDispatchNodes(start.DispatchNodes, end.DispatchNodes);
        for (int i = start.CursorStyles; i < end.CursorStyles; i++)
        {
            next.CursorStyles.Add(previous.CursorStyles[i]);
        }
        for (int i = start.InputHandlers; i < end.InputHandlers; i++)
        {
            next.InputHandlers.Add(previous.InputHandlers[i]);
        }
        next.TabStops.Replay(previous.TabStops, start.TabStops, end.TabStops);
        for (int i = start.WindowControlHitboxes; i < end.WindowControlHitboxes; i++)
        {
            next.WindowControlHitboxes.Add(previous.WindowControlHitboxes[i]);
        }
        bool groupHoverChanged = ReuseGroupBindings(start.GroupBindings, end.GroupBindings, recordedGroupDepth);
        ReuseElementStates(start.ElementStates, end.ElementStates);
        ReuseViewEdges(start.ViewEdges, end.ViewEdges);
        next.Elements.TakeFrom(previous.Elements, start.Elements, end.Elements);
        ReuseAccessedEntities(start.AccessedEntities, end.AccessedEntities);
        _app.TextSystemCore.ReuseLayouts(start.Lines, end.Lines);

        for (int i = start.ElementStates; i < end.ElementStates; i++)
        {
            if (previous.AccessedElementStates[i].Type == typeof(CachedViewState)
                && next.ElementStates.TryGetValue(previous.AccessedElementStates[i], out object? value)
                && value is CachedViewState nested
                && nested.PaintDraw + 1 == _drawGeneration)
            {
                nested.PaintStart = Shift(nested.PaintStart, start, target);
                nested.PaintEnd = Shift(nested.PaintEnd, start, target);
                nested.PaintDraw = _drawGeneration;
                nested.GroupDepth += groupDelta;
            }
        }
        return groupHoverChanged;
    }

    private void ReuseElementStates(int start, int end)
    {
        Frame previous = _renderedFrame;
        Frame next = _nextFrame;
        for (int i = start; i < end; i++)
        {
            (GlobalElementId, Type) key = previous.AccessedElementStates[i];
            if (!next.ElementStates.ContainsKey(key) && previous.ElementStates.TryGetValue(key, out object? state))
            {
                next.ElementStates[key] = state;
            }
            next.AccessedElementStates.Add(key);
        }
    }

    private void ReuseAccessedEntities(int start, int end)
    {
        List<EntityId> previous = _renderedFrame.AccessedEntities;
        List<EntityId> next = _nextFrame.AccessedEntities;
        for (int i = start; i < end; i++)
        {
            next.Add(previous[i]);
        }
    }

    // ---- Accessed entities ----------------------------------------------------------------

    // Every entity the last completed frame read (GPUI's `tracked_entities` for this window).
    private readonly HashSet<EntityId> _trackedEntities = [];

    /// <summary>Records that the frame being drawn read or updated <paramref name="entity"/>.</summary>
    internal void RecordAccessedEntity(EntityId entity)
    {
        List<EntityId> accessed = _nextFrame.AccessedEntities;
        // Consecutive reads of one entity are common (a view reading its model field by field).
        if (accessed.Count == 0 || accessed[^1] != entity)
        {
            accessed.Add(entity);
        }
    }

    /// <summary>Subscribes the window to exactly the entities the frame just drawn accessed (GPUI's <c>record_frame_entity_accesses</c>).</summary>
    private void TrackAccessedEntities()
    {
        _trackedEntities.Clear();
        foreach (EntityId entity in _renderedFrame.AccessedEntities)
        {
            if (_trackedEntities.Add(entity))
            {
                _app.SetCurrentWindow(entity, Id);
            }
        }
    }

    private void ReuseViewEdges(int start, int end)
    {
        Frame previous = _renderedFrame;
        Frame next = _nextFrame;
        for (int i = start; i < end; i++)
        {
            ViewEdge edge = previous.ViewEdges[i];
            next.AddViewEdge(edge.View, edge.Parent);
        }
    }

    /// <summary>
    /// Copies dispatch nodes <paramref name="start"/>..<paramref name="end"/> of the previous frame
    /// under the current node: nodes keep their relative structure, and the range's top-level
    /// nodes get the current node as parent.
    /// </summary>
    private void ReuseDispatchNodes(int start, int end)
    {
        Frame previous = _renderedFrame;
        Frame next = _nextFrame;
        int parent = next.DispatchStack.Count > 0 ? next.DispatchStack[^1] : -1;
        int offset = next.DispatchNodes.Count - start;
        for (int i = start; i < end; i++)
        {
            DispatchNode source = previous.DispatchNodes[i];
            DispatchNode node = next.RentNode();
            node.Parent = source.Parent >= start ? source.Parent + offset : parent;
            node.Context = source.Context;
            node.FocusId = source.FocusId;
            if (source.KeyListeners is { Count: > 0 } keys)
            {
                (node.KeyListeners ??= []).AddRange(keys);
            }
            if (source.ActionListeners is { Count: > 0 } actions)
            {
                (node.ActionListeners ??= []).AddRange(actions);
            }
            int index = next.DispatchNodes.Count;
            next.DispatchNodes.Add(node);
            if (node.FocusId is { } focus)
            {
                next.FocusableNodes[focus] = index;
            }
        }
    }

    // ---- Element state without closures ---------------------------------------------------

    /// <summary>The state of type <typeparamref name="TState"/> for <paramref name="id"/> from this frame, or else the last one.</summary>
    internal TState? GetElementState<TState>(GlobalElementId id) where TState : class
    {
        var key = (id, typeof(TState));
        if (!_nextFrame.ElementStates.TryGetValue(key, out object? state))
        {
            _renderedFrame.ElementStates.TryGetValue(key, out state);
        }
        return (TState?)state;
    }

    /// <summary>Stores <paramref name="state"/> for <paramref name="id"/>, carrying it into the next frame.</summary>
    internal void SetElementState<TState>(GlobalElementId id, TState state) where TState : class
    {
        var key = (id, typeof(TState));
        _nextFrame.ElementStates[key] = state;
        _nextFrame.AccessedElementStates.Add(key);
    }

    // ---- Deferred draws -------------------------------------------------------------------

    private void PrepaintDeferredDraw(int index)
    {
        DeferredDraw draw = _nextFrame.DeferredDraws[index];
        if (draw.View is { } view)
        {
            _renderingViews.Push(view);
        }
        try
        {
            PrepaintIndex start = CurrentPrepaintIndex();
            if (draw.Element is { } element)
            {
                RestoreDeferredContext(draw.IdStack, draw.TextStyle, () =>
                {
                    bool pushed = PushElementOffset(draw.Offset);
                    try
                    {
                        element.PrepaintInternal(this, _app);
                    }
                    finally
                    {
                        if (pushed)
                        {
                            PopElementOffset();
                        }
                    }
                });
            }
            else
            {
                ReusePrepaint(draw.PrepaintStart, draw.PrepaintEnd);
            }
            // The list may have grown (deferred draws can defer more): index again.
            ref DeferredDraw updated = ref CollectionsMarshal.AsSpan(_nextFrame.DeferredDraws)[index];
            updated.PrepaintStart = start;
            updated.PrepaintEnd = CurrentPrepaintIndex();
        }
        finally
        {
            if (draw.View is not null)
            {
                _renderingViews.Pop();
            }
        }
    }

    private void PaintDeferredDraw(int index)
    {
        DeferredDraw draw = _nextFrame.DeferredDraws[index];
        if (draw.View is { } view)
        {
            _renderingViews.Push(view);
        }
        try
        {
            Scene.PushLayer();
            PaintIndex start = CurrentPaintIndex();
            if (draw.Element is { } element)
            {
                bool hasParent = draw.ParentDispatchNode >= 0;
                if (hasParent)
                {
                    _nextFrame.DispatchStack.Add(draw.ParentDispatchNode);
                }
                try
                {
                    RestoreDeferredContext(draw.IdStack, draw.TextStyle, () => element.PaintInternal(this, _app));
                }
                finally
                {
                    if (hasParent)
                    {
                        _nextFrame.DispatchStack.RemoveAt(_nextFrame.DispatchStack.Count - 1);
                    }
                }
            }
            else
            {
                ReusePaint(draw.PaintStart, draw.PaintEnd);
            }
            ref DeferredDraw updated = ref CollectionsMarshal.AsSpan(_nextFrame.DeferredDraws)[index];
            updated.PaintStart = start;
            updated.PaintEnd = CurrentPaintIndex();
            Scene.PopLayer();
        }
        finally
        {
            if (draw.View is not null)
            {
                _renderingViews.Pop();
            }
        }
    }
}
