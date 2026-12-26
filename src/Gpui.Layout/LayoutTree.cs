using System.Runtime.CompilerServices;

namespace Gpui.Layout;

/// <summary>
/// A tree of layout nodes and the CSS layout algorithms that size and place them: a port of Taffy's
/// <c>TaffyTree</c> with its flexbox, block and leaf algorithms.
/// </summary>
/// <remarks>
/// Nodes live in flat arrays that grow to the largest tree seen and are reused after <see cref="Clear"/> or
/// <see cref="Remove"/>, so a tree rebuilt or updated every frame allocates nothing in steady state. Nodes can be
/// kept across layouts: <see cref="SetStyle"/>, <see cref="SetChildren"/> and <see cref="MarkDirty"/> invalidate
/// only the cached layouts that depend on what changed, so an unchanged subtree is not laid out again. A node can
/// have at most one parent.
/// </remarks>
public sealed partial class LayoutTree
{
    private const int NoParent = -1;

    private Node[] _nodes;
    // Slots in use or freed: node ids index below this.
    private int _nodeCount;
    private int _liveCount;
    private int[] _freeSlots = [];
    private int _freeSlotCount;

    // Every node's children are a range of this array. A node keeps its range while its children fit, and
    // moves to the end otherwise; the abandoned ranges are compacted away once they're half the array.
    private NodeId[] _children;
    private NodeId[] _childrenScratch = [];
    private int _childCount;
    private int _wastedChildren;

    // Layout holds references into the node array, so measure functions must not change the tree.
    private bool _computing;

    /// <summary>Creates an empty tree.</summary>
    public LayoutTree(int initialCapacity = 64)
    {
        _nodes = new Node[Math.Max(initialCapacity, 4)];
        _children = new NodeId[Math.Max(initialCapacity, 4)];
    }

    /// <summary>
    /// Whether <see cref="ComputeLayout"/> rounds layouts to whole units, as Taffy does by default.
    /// GPUI turns this off and snaps to device pixels itself.
    /// </summary>
    public bool UseRounding { get; set; } = true;

    /// <summary>The number of nodes in the tree.</summary>
    public int Count => _liveCount;

    /// <summary>Removes every node. Node ids from before the call become invalid.</summary>
    public void Clear()
    {
        ThrowIfComputing();
        // Drop measure references so the tree does not keep them alive until the slot is reused.
        for (var i = 0; i < _nodeCount; i++)
        {
            _nodes[i].Measure = null;
        }

        _nodeCount = 0;
        _liveCount = 0;
        _freeSlotCount = 0;
        _childCount = 0;
        _wastedChildren = 0;
    }

    /// <summary>Adds a node without children or content.</summary>
    public NodeId NewLeaf(in LayoutStyle style) => AddNode(style, null, []);

    /// <summary>Adds a leaf whose content size <paramref name="measure"/> reports.</summary>
    public NodeId NewLeafWithMeasure(in LayoutStyle style, ILayoutMeasure measure)
    {
        ArgumentNullException.ThrowIfNull(measure);
        return AddNode(style, measure, []);
    }

    /// <summary>Adds a node with <paramref name="children"/>, which must not have a parent yet.</summary>
    public NodeId NewWithChildren(in LayoutStyle style, ReadOnlySpan<NodeId> children) => AddNode(style, null, children);

    /// <summary>The style of <paramref name="id"/>.</summary>
    public ref readonly LayoutStyle GetStyle(NodeId id) => ref NodeRef(id).Style;

    /// <summary>Replaces the style of <paramref name="id"/> and invalidates the cached layouts that depend on it.</summary>
    public void SetStyle(NodeId id, in LayoutStyle style)
    {
        ThrowIfComputing();
        NodeRef(id).Style = style;
        MarkDirty(id);
    }

    /// <summary>The measure function of <paramref name="id"/>, if it has one.</summary>
    public ILayoutMeasure? GetMeasure(NodeId id) => NodeRef(id).Measure;

    /// <summary>Replaces the measure function of a leaf and invalidates the cached layouts that depend on it.</summary>
    public void SetMeasure(NodeId id, ILayoutMeasure? measure)
    {
        ThrowIfComputing();
        NodeRef(id).Measure = measure;
        MarkDirty(id);
    }

    /// <summary>
    /// Replaces the measure function of a leaf without invalidating its cached layouts: the caller vouches that
    /// <paramref name="measure"/> measures exactly as the previous one did (GPUI's keyed measures).
    /// </summary>
    public void ReplaceMeasure(NodeId id, ILayoutMeasure? measure)
    {
        ThrowIfComputing();
        NodeRef(id).Measure = measure;
    }

    /// <summary>The children of <paramref name="id"/>.</summary>
    public ReadOnlySpan<NodeId> GetChildren(NodeId id)
    {
        ref readonly var node = ref NodeRef(id);
        return new ReadOnlySpan<NodeId>(_children, node.ChildStart, node.ChildCount);
    }

    /// <summary>The parent of <paramref name="id"/>, or null for a root.</summary>
    public NodeId? GetParent(NodeId id)
    {
        var parent = NodeRef(id).Parent;
        return parent == NoParent ? null : new NodeId(parent);
    }

    /// <summary>Whether <paramref name="id"/> names a node of this tree.</summary>
    public bool Contains(NodeId id) => (uint)id.Index < (uint)_nodeCount && _nodes[id.Index].Alive;

    /// <summary>
    /// Replaces the children of <paramref name="parent"/> (Taffy's <c>set_children</c>): its previous children
    /// become roots, and a new child that has another parent is removed from that parent first.
    /// </summary>
    public void SetChildren(NodeId parent, ReadOnlySpan<NodeId> children)
    {
        ThrowIfComputing();
        ref var parentNode = ref NodeRef(parent);
        foreach (var child in GetChildren(parent))
        {
            _nodes[child.Index].Parent = NoParent;
        }

        foreach (var child in children)
        {
            ref var childNode = ref NodeRef(child);
            if (childNode.Parent != NoParent)
            {
                RemoveChild(new NodeId(childNode.Parent), child);
            }

            childNode.Parent = parent.Index;
        }

        parentNode = ref _nodes[parent.Index];
        if (children.Length > parentNode.ChildCapacity)
        {
            _wastedChildren += parentNode.ChildCapacity;
            parentNode.ChildCount = 0;
            parentNode.ChildCapacity = 0;
            var start = ReserveChildren(children.Length);
            parentNode = ref _nodes[parent.Index];
            parentNode.ChildStart = start;
            parentNode.ChildCapacity = children.Length;
        }

        children.CopyTo(_children.AsSpan(parentNode.ChildStart));
        parentNode.ChildCount = children.Length;
        MarkDirty(parent);
    }

    /// <summary>
    /// Detaches <paramref name="child"/> from <paramref name="parent"/> (Taffy's <c>remove_child</c>): the child
    /// stays in the tree as a root.
    /// </summary>
    public void RemoveChild(NodeId parent, NodeId child)
    {
        ThrowIfComputing();
        ref var parentNode = ref NodeRef(parent);
        var children = _children.AsSpan(parentNode.ChildStart, parentNode.ChildCount);
        var index = children.IndexOf(child);
        if (index < 0)
        {
            throw new ArgumentException($"{child} is not a child of {parent}", nameof(child));
        }

        children[(index + 1)..].CopyTo(children[index..]);
        parentNode.ChildCount--;
        _nodes[child.Index].Parent = NoParent;
        MarkDirty(parent);
    }

    /// <summary>
    /// Removes <paramref name="id"/> from the tree (Taffy's <c>remove</c>): it is detached from its parent, and its
    /// children become roots. Its id may be handed out again by a later node.
    /// </summary>
    public void Remove(NodeId id)
    {
        ThrowIfComputing();
        ref var node = ref NodeRef(id);
        if (node.Parent != NoParent)
        {
            RemoveChild(new NodeId(node.Parent), id);
            node = ref _nodes[id.Index];
        }

        foreach (var child in _children.AsSpan(node.ChildStart, node.ChildCount))
        {
            _nodes[child.Index].Parent = NoParent;
        }

        _wastedChildren += node.ChildCapacity;
        node = default;
        if (_freeSlotCount == _freeSlots.Length)
        {
            Array.Resize(ref _freeSlots, Math.Max(16, _freeSlots.Length * 2));
        }

        _freeSlots[_freeSlotCount++] = id.Index;
        _liveCount--;
    }

    /// <summary>Invalidates the cached layouts of <paramref name="id"/> and its ancestors.</summary>
    public void MarkDirty(NodeId id)
    {
        _ = NodeRef(id);
        var index = id.Index;
        while (index != NoParent)
        {
            // An empty cache means the ancestors were cleared too (or never computed), as in Taffy, except that a
            // hidden layout empties a display: none subtree's caches while its visible parent keeps its own (as Taffy
            // does), so the walk goes on through hidden nodes. Taffy stops there, and a subtree changed while hidden
            // keeps its stale layouts until something else invalidates the parent.
            ref var node = ref _nodes[index];
            if (!node.Cache.Clear() && !node.HiddenLayout)
            {
                break;
            }

            index = node.Parent;
        }
    }

    /// <summary>
    /// Lays out the tree rooted at <paramref name="root"/> within <paramref name="availableSpace"/>. Results are
    /// read with <see cref="GetLayout"/>.
    /// </summary>
    public void ComputeLayout(NodeId root, Size<AvailableSpace> availableSpace)
    {
        _ = NodeRef(root);
        ThrowIfComputing();
        _computing = true;
        try
        {
            ComputeRootLayout(root, availableSpace);
            if (UseRounding)
            {
                RoundLayout(root, 0f, 0f);
            }
        }
        finally
        {
            _computing = false;
        }
    }

    /// <summary>The layout of <paramref name="id"/> from the last <see cref="ComputeLayout"/> covering it.</summary>
    public ref readonly NodeLayout GetLayout(NodeId id)
    {
        ref readonly var node = ref NodeRef(id);
        return ref UseRounding ? ref node.FinalLayout : ref node.UnroundedLayout;
    }

    /// <summary>The layout of <paramref name="id"/> before rounding.</summary>
    public ref readonly NodeLayout GetUnroundedLayout(NodeId id) => ref NodeRef(id).UnroundedLayout;

    private void ThrowIfComputing()
    {
        if (_computing)
        {
            throw new InvalidOperationException("the layout tree cannot be changed while ComputeLayout is running");
        }
    }

    private NodeId AddNode(in LayoutStyle style, ILayoutMeasure? measure, ReadOnlySpan<NodeId> children)
    {
        ThrowIfComputing();
        foreach (var child in children)
        {
            if (NodeRef(child).Parent != NoParent)
            {
                throw new InvalidOperationException($"{child} already has a parent");
            }
        }

        var childStart = children.IsEmpty ? 0 : ReserveChildren(children.Length);
        int index;
        if (_freeSlotCount > 0)
        {
            index = _freeSlots[--_freeSlotCount];
        }
        else
        {
            if (_nodeCount == _nodes.Length)
            {
                Array.Resize(ref _nodes, _nodes.Length * 2);
            }

            index = _nodeCount++;
        }

        foreach (var child in children)
        {
            _nodes[child.Index].Parent = index;
        }

        children.CopyTo(_children.AsSpan(childStart));
        _liveCount++;
        // Field by field in place: a whole-Node initializer is built on the stack and then copied into the array
        // with a write-barrier bulk move (the style holds references), the largest cost of building a tree.
        ref var node = ref _nodes[index];
        node.Style = style;
        node.Measure = measure;
        node.ChildStart = childStart;
        node.ChildCount = children.Length;
        node.ChildCapacity = children.Length;
        node.Parent = NoParent;
        node.Alive = true;
        node.HiddenLayout = false;
        node.UnroundedLayout = default;
        node.FinalLayout = default;
        node.Cache = new LayoutCache();
        return new NodeId(index);
    }

    /// <summary>Reserves <paramref name="count"/> slots at the end of the children array and returns where they start.</summary>
    private int ReserveChildren(int count)
    {
        if (_childCount + count > _children.Length)
        {
            if (_wastedChildren > 0 && _wastedChildren >= _childCount / 2)
            {
                CompactChildren();
            }

            if (_childCount + count > _children.Length)
            {
                Array.Resize(ref _children, Math.Max(_childCount + count, _children.Length * 2));
            }
        }

        var start = _childCount;
        _childCount += count;
        return start;
    }

    /// <summary>Packs every live node's children range to the front of the array, dropping abandoned ranges.</summary>
    private void CompactChildren()
    {
        if (_childrenScratch.Length < _children.Length)
        {
            _childrenScratch = new NodeId[_children.Length];
        }

        var write = 0;
        for (var i = 0; i < _nodeCount; i++)
        {
            ref var node = ref _nodes[i];
            if (!node.Alive)
            {
                continue;
            }

            _children.AsSpan(node.ChildStart, node.ChildCount).CopyTo(_childrenScratch.AsSpan(write));
            node.ChildStart = write;
            node.ChildCapacity = node.ChildCount;
            write += node.ChildCount;
        }

        (_children, _childrenScratch) = (_childrenScratch, _children);
        _childCount = write;
        _wastedChildren = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ref Node NodeRef(NodeId id)
    {
        if ((uint)id.Index >= (uint)_nodeCount || !_nodes[id.Index].Alive)
        {
            ThrowInvalidNode(id);
        }

        return ref _nodes[id.Index];
    }

    private static void ThrowInvalidNode(NodeId id) => throw new ArgumentOutOfRangeException(nameof(id), $"{id} is not in this tree");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ref readonly LayoutStyle StyleOf(NodeId id) => ref _nodes[id.Index].Style;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int ChildCountOf(NodeId id) => _nodes[id.Index].ChildCount;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private NodeId ChildAt(NodeId id, int index) => _children[_nodes[id.Index].ChildStart + index];

    /// <summary>The children of <paramref name="id"/> during a layout, which does not change the tree.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ReadOnlySpan<NodeId> ChildrenOf(NodeId id)
    {
        ref readonly var node = ref _nodes[id.Index];
        return new ReadOnlySpan<NodeId>(_children, node.ChildStart, node.ChildCount);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void SetUnroundedLayout(NodeId id, in NodeLayout layout)
    {
        _nodes[id.Index].UnroundedLayout = layout;
        _layoutWrites++;
    }

    // Counts SetUnroundedLayout calls, so ComputeChildLayout can tell when sizing a node laid out its descendants.
    private uint _layoutWrites;

    private struct Node
    {
        public LayoutStyle Style;
        public ILayoutMeasure? Measure;
        public int ChildStart;
        public int ChildCount;
        public int ChildCapacity;
        public int Parent;
        public bool Alive;

        /// <summary>Whether the last layout of the node was a hidden one, which empties its cache while its parent keeps its own.</summary>
        public bool HiddenLayout;
        public NodeLayout UnroundedLayout;
        public NodeLayout FinalLayout;
        public LayoutCache Cache;
    }
}
