using System.Runtime.CompilerServices;

namespace Gpui.Layout;

/// <summary>
/// A tree of layout nodes and the CSS layout algorithms that size and place them: a port of Taffy's
/// <c>TaffyTree</c> with its flexbox, block and leaf algorithms.
/// </summary>
/// <remarks>
/// Nodes live in flat arrays that grow to the largest tree seen and are reused after <see cref="Clear"/>, so
/// rebuilding the tree every frame allocates nothing in steady state. Build bottom-up: create leaves, then
/// parents with <see cref="NewWithChildren"/>. A node can have at most one parent.
/// </remarks>
public sealed partial class LayoutTree
{
    private const int NoParent = -1;

    private Node[] _nodes;
    private int _nodeCount;
    private NodeId[] _children;
    private int _childCount;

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
    public int Count => _nodeCount;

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
        _childCount = 0;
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

    /// <summary>Replaces the measure function of a leaf and invalidates the cached layouts that depend on it.</summary>
    public void SetMeasure(NodeId id, ILayoutMeasure? measure)
    {
        ThrowIfComputing();
        NodeRef(id).Measure = measure;
        MarkDirty(id);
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

    /// <summary>Invalidates the cached layouts of <paramref name="id"/> and its ancestors.</summary>
    public void MarkDirty(NodeId id)
    {
        var index = id.Index;
        while (index != NoParent)
        {
            ref var node = ref _nodes[index];
            if (!node.Cache.Clear())
            {
                // An empty cache means the ancestors were cleared too (or never computed).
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
        if (_nodeCount == _nodes.Length)
        {
            Array.Resize(ref _nodes, _nodes.Length * 2);
        }

        var childStart = _childCount;
        if (!children.IsEmpty)
        {
            var needed = _childCount + children.Length;
            if (needed > _children.Length)
            {
                Array.Resize(ref _children, Math.Max(needed, _children.Length * 2));
            }

            var index = _nodeCount;
            foreach (var child in children)
            {
                ref var childNode = ref NodeRef(child);
                if (childNode.Parent != NoParent)
                {
                    throw new InvalidOperationException($"{child} already has a parent");
                }

                childNode.Parent = index;
            }

            children.CopyTo(_children.AsSpan(_childCount));
            _childCount = needed;
        }

        var id = new NodeId(_nodeCount);
        _nodes[_nodeCount++] = new Node
        {
            Style = style,
            Measure = measure,
            ChildStart = childStart,
            ChildCount = children.Length,
            Parent = NoParent,
            Cache = new LayoutCache(),
        };
        return id;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ref Node NodeRef(NodeId id)
    {
        if ((uint)id.Index >= (uint)_nodeCount)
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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void SetUnroundedLayout(NodeId id, in NodeLayout layout) => _nodes[id.Index].UnroundedLayout = layout;

    private struct Node
    {
        public LayoutStyle Style;
        public ILayoutMeasure? Measure;
        public int ChildStart;
        public int ChildCount;
        public int Parent;
        public NodeLayout UnroundedLayout;
        public NodeLayout FinalLayout;
        public LayoutCache Cache;
    }
}
