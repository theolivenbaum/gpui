namespace Gpui;

/// <summary>
/// The accessibility nodes one frame built during prepaint (gpui's <c>A11yNodeBuilder</c>). Nodes
/// are kept in prepaint (pre-)order, append-only, each knowing its parent's index, so a reused cached
/// view can copy the range of nodes it recorded last frame. Node objects are pooled and the lists are
/// cleared and reused, so building the same tree again allocates nothing.
/// </summary>
internal sealed class A11yFrameTree
{
    private readonly List<A11yNode> _nodes = [];
    private readonly Dictionary<A11yNodeId, int> _indexOf = [];
    private readonly List<int> _stack = [];
    private readonly Stack<A11yNode> _pool = new();
    private readonly List<int> _remap = [];

    /// <summary>The nodes, root first, in prepaint order.</summary>
    public IReadOnlyList<A11yNode> Nodes => _nodes;

    /// <summary>How many nodes were pushed: the position recorded in <see cref="PrepaintIndex"/>.</summary>
    public int Count => _nodes.Count;

    /// <summary>Open nodes (the root and the elements being prepainted that pushed one).</summary>
    public int Depth => _stack.Count;

    /// <summary>The innermost open node, which new nodes become children of.</summary>
    public A11yNode? Current => _stack.Count > 0 ? _nodes[_stack[^1]] : null;

    /// <summary>Duplicate ids this frame rejected (a bug in the app's ids, logged in debug builds).</summary>
    public int RejectedDuplicates { get; private set; }

    public bool Contains(A11yNodeId id) => _indexOf.ContainsKey(id);

    public A11yNode? Find(A11yNodeId id) => _indexOf.TryGetValue(id, out int index) ? _nodes[index] : null;

    public void Clear()
    {
        foreach (A11yNode node in _nodes)
        {
            node.Reset();
            _pool.Push(node);
        }
        _nodes.Clear();
        _indexOf.Clear();
        _stack.Clear();
        RejectedDuplicates = 0;
    }

    /// <summary>Starts a frame with the window's root node (gpui's <c>begin_frame</c>).</summary>
    public A11yNode BeginFrame(string? title, A11yRect bounds)
    {
        Clear();
        A11yNode root = Rent();
        root.Id = A11yNodeId.Root;
        root.Role = Role.Window;
        root.Label = title;
        root.Bounds = bounds;
        root.ParentIndex = -1;
        _indexOf[root.Id] = 0;
        _nodes.Add(root);
        _stack.Add(0);
        return root;
    }

    /// <summary>
    /// Adds a node as the last child of <see cref="Current"/> and opens it, or returns null (adding
    /// nothing) if a node with <paramref name="id"/> is already in this frame.
    /// </summary>
    public A11yNode? Push(A11yNodeId id, Role role)
    {
        A11yNode? node = Add(id, role);
        if (node is not null)
        {
            _stack.Add(_nodes.Count - 1);
        }
        return node;
    }

    /// <summary>Adds a node as the last child of <see cref="Current"/> without opening it.</summary>
    public A11yNode? PushLeaf(A11yNodeId id, Role role) => Add(id, role);

    /// <summary>
    /// Drops the nodes pushed after the first <paramref name="count"/> and closes the ones opened past
    /// <paramref name="depth"/>: what a rolled-back prepaint transaction added (Rust's <c>A11yCheckpoint</c> rollback).
    /// </summary>
    public void Truncate(int count, int depth)
    {
        for (int i = _nodes.Count - 1; i >= count; i--)
        {
            A11yNode node = _nodes[i];
            if (node.ParentIndex >= 0 && node.ParentIndex < count)
            {
                _nodes[node.ParentIndex].ChildList.Remove(node.Id);
            }
            _indexOf.Remove(node.Id);
            node.Reset();
            _pool.Push(node);
        }
        _nodes.RemoveRange(count, _nodes.Count - count);
        _stack.RemoveRange(depth, _stack.Count - depth);
    }

    /// <summary>Closes the innermost node opened with <see cref="Push"/>.</summary>
    public void Pop()
    {
        if (_stack.Count <= 1)
        {
            throw new InvalidOperationException("Popping the accessibility root.");
        }
        _stack.RemoveAt(_stack.Count - 1);
    }

    private A11yNode? Add(A11yNodeId id, Role role)
    {
        if (_stack.Count == 0)
        {
            throw new InvalidOperationException("Accessibility node pushed before the frame began.");
        }
        if (_indexOf.ContainsKey(id))
        {
            RejectedDuplicates++;
            return null;
        }
        int parent = _stack[^1];
        A11yNode node = Rent();
        node.Id = id;
        node.Role = role;
        node.ParentIndex = parent;
        _indexOf[id] = _nodes.Count;
        _nodes.Add(node);
        _nodes[parent].ChildList.Add(id);
        return node;
    }

    /// <summary>
    /// Copies nodes <paramref name="start"/>..<paramref name="end"/> of <paramref name="previous"/>
    /// under <see cref="Current"/>, keeping their structure: what a reused cached view recorded.
    /// A node whose id is already in this frame is dropped with its descendants.
    /// </summary>
    public void CopyRange(A11yFrameTree previous, int start, int end)
    {
        if (end <= start || _stack.Count == 0)
        {
            return;
        }
        int parent = _stack[^1];
        _remap.Clear();
        for (int i = start; i < end; i++)
        {
            A11yNode source = previous._nodes[i];
            int sourceParent = source.ParentIndex;
            int newParent = sourceParent >= start ? _remap[sourceParent - start] : parent;
            if (newParent < 0 || _indexOf.ContainsKey(source.Id))
            {
                // Dropped with its parent, or a duplicate: then its copied parent mustn't list it.
                _remap.Add(-1);
                if (newParent >= 0)
                {
                    RejectedDuplicates++;
                    if (sourceParent >= start)
                    {
                        _nodes[newParent].ChildList.Remove(source.Id);
                    }
                }
                continue;
            }
            A11yNode node = Rent();
            node.CopyFrameStateFrom(source);
            node.ParentIndex = newParent;
            _remap.Add(_nodes.Count);
            _indexOf[node.Id] = _nodes.Count;
            _nodes.Add(node);
            if (sourceParent < start)
            {
                // Inside the range the copied child lists already name the children.
                _nodes[parent].ChildList.Add(node.Id);
            }
        }
    }

    /// <summary>Removes child ids that name no node in this frame (gpui's <c>repair_tree_update</c>).</summary>
    public void RemoveDanglingChildren()
    {
        foreach (A11yNode node in _nodes)
        {
            List<A11yNodeId> children = node.ChildList;
            for (int i = children.Count - 1; i >= 0; i--)
            {
                if (!_indexOf.ContainsKey(children[i]))
                {
                    children.RemoveAt(i);
                }
            }
        }
    }

    /// <summary>Whether the node at <paramref name="ancestor"/> is a proper ancestor of the node at <paramref name="index"/>.</summary>
    public bool IsAncestor(int ancestor, int index)
    {
        for (int i = _nodes[index].ParentIndex; i >= 0; i = _nodes[i].ParentIndex)
        {
            if (i == ancestor)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The node to report as focused: the one tracking <paramref name="focused"/>, or a node inside it
    /// that claims to be the active descendant; the root when neither is in the tree.
    /// </summary>
    public A11yNodeId ResolveFocus(FocusId? focused) => ResolveFocus(focused, out _, out _);

    /// <summary>
    /// The node reported as focused, plus GPUI's own focus (the focused element's node) and the active descendant that
    /// overrides it, each null when there is none (Rust's <c>focus</c>/<c>active_descendant</c>, for the debug dump).
    /// </summary>
    public A11yNodeId ResolveFocus(FocusId? focused, out A11yNodeId? gpuiFocus, out A11yNodeId? activeDescendant)
    {
        gpuiFocus = activeDescendant = null;
        if (focused is not { } focusId)
        {
            return A11yNodeId.Root;
        }
        int focusIndex = -1;
        for (int i = 0; i < _nodes.Count; i++)
        {
            if (_nodes[i].FocusHandle is { } handle && handle.Id == focusId)
            {
                focusIndex = i;
                break;
            }
        }
        if (focusIndex < 0)
        {
            return A11yNodeId.Root;
        }
        gpuiFocus = _nodes[focusIndex].Id;
        for (int i = focusIndex + 1; i < _nodes.Count; i++)
        {
            if (_nodes[i].ActiveDescendant && IsAncestor(focusIndex, i))
            {
                activeDescendant = _nodes[i].Id;
                return _nodes[i].Id;
            }
        }
        return _nodes[focusIndex].Id;
    }

    private A11yNode Rent()
    {
        if (!_pool.TryPop(out A11yNode? node))
        {
            node = new A11yNode();
            node.Reset();
        }
        return node;
    }
}
