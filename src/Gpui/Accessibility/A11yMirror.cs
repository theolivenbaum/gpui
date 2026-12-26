namespace Gpui;

/// <summary>What changed about the tree an adapter mirrors, as <see cref="A11yMirror.Apply(A11yTreeUpdate, List{A11yChange})"/> reports it.</summary>
public enum A11yChangeKind : byte
{
    /// <summary>Keyboard focus moved to <see cref="A11yChange.Node"/> from <see cref="A11yChange.Other"/>.</summary>
    Focus,
    /// <summary>The accessible name (<see cref="A11yMirror.Name"/>) changed.</summary>
    Name,
    Description,
    /// <summary>The text value changed.</summary>
    Value,
    NumericValue,
    Toggled,
    Expanded,
    /// <summary>The node's own selected state changed (an item; see <see cref="SelectionChanged"/> for its container).</summary>
    Selected,
    /// <summary>The items selected in container <see cref="A11yChange.Node"/> changed (at most once per container and update).</summary>
    SelectionChanged,
    /// <summary>The node became disabled or enabled.</summary>
    Enabled,
    Bounds,
    /// <summary>The role, or which actions the node supports, changed (the platform object's shape changed).</summary>
    Shape,
    /// <summary><see cref="A11yChange.Other"/> became a child of <see cref="A11yChange.Node"/> at <see cref="A11yChange.Index"/>.</summary>
    ChildAdded,
    /// <summary><see cref="A11yChange.Other"/>, at <see cref="A11yChange.Index"/> in the old children, left <see cref="A11yChange.Node"/>.</summary>
    ChildRemoved,
    /// <summary>The same children of <see cref="A11yChange.Node"/> are in a new order.</summary>
    ChildrenReordered,
    /// <summary>The node left the tree.</summary>
    Removed,
}

/// <summary>One change to a mirrored tree. <see cref="Other"/> and <see cref="Index"/> are only meaningful for some kinds.</summary>
public readonly record struct A11yChange(A11yChangeKind Kind, A11yNodeId Node, A11yNodeId Other = default, int Index = -1)
{
    public override string ToString() => Kind switch
    {
        A11yChangeKind.Focus => $"Focus {Node} (from {Other})",
        A11yChangeKind.ChildAdded => $"ChildAdded {Node} +{Other}@{Index}",
        A11yChangeKind.ChildRemoved => $"ChildRemoved {Node} -{Other}@{Index}",
        A11yChangeKind.Name or A11yChangeKind.Description or A11yChangeKind.Value or A11yChangeKind.NumericValue
            or A11yChangeKind.Toggled or A11yChangeKind.Expanded or A11yChangeKind.Selected or A11yChangeKind.SelectionChanged
            or A11yChangeKind.Enabled or A11yChangeKind.Bounds or A11yChangeKind.Shape or A11yChangeKind.ChildrenReordered
            or A11yChangeKind.Removed => $"{Kind} {Node}",
    };
}

/// <summary>
/// A platform adapter's copy of a window's accessibility tree (what AccessKit's consumer <c>Tree</c> is to its
/// platform adapters), kept current from <see cref="A11yTreeUpdate"/>s, with the parent links, focus, hit testing and
/// selection helpers adapters need, and the list of changes each update made, which adapters turn into platform events.
/// </summary>
/// <remarks>
/// Not thread safe: adapters that are queried from other threads (UI Automation) guard it with a lock. Updating
/// reuses the node objects it already has, so a steady stream of small updates allocates little.
/// </remarks>
public sealed class A11yMirror
{
    private readonly Dictionary<A11yNodeId, A11yNode> _nodes = [];
    private readonly Dictionary<A11yNodeId, A11yNodeId> _parents = [];
    private readonly Stack<A11yNode> _pool = new();
    private readonly A11yNode _old = new();
    private readonly HashSet<A11yNodeId> _scratch = [];
    private readonly HashSet<A11yNodeId> _scratch2 = [];
    private readonly HashSet<A11yNodeId> _selectionContainers = [];
    private readonly List<A11yNodeId> _removed = [];

    public A11yMirror() => _old.Reset();

    /// <summary>The nodes, by id.</summary>
    public IReadOnlyDictionary<A11yNodeId, A11yNode> Nodes => _nodes;

    /// <summary>The focused node (the root when nothing exposed is focused).</summary>
    public A11yNodeId Focus { get; private set; } = A11yNodeId.Root;

    /// <summary>Whether the mirror has a tree (it has received one since it was created or cleared).</summary>
    public bool HasTree => _nodes.ContainsKey(A11yNodeId.Root);

    public A11yNode? Root => _nodes.GetValueOrDefault(A11yNodeId.Root);

    public bool TryGetNode(A11yNodeId id, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out A11yNode? node) => _nodes.TryGetValue(id, out node);

    /// <summary>The node's parent, or null for the root and unknown nodes.</summary>
    public A11yNode? Parent(A11yNodeId id) =>
        _parents.TryGetValue(id, out A11yNodeId parent) && _nodes.TryGetValue(parent, out A11yNode? node) ? node : null;

    /// <summary>The node's position among its parent's children, or -1.</summary>
    public int IndexInParent(A11yNodeId id)
    {
        if (Parent(id) is not { } parent)
        {
            return -1;
        }
        IReadOnlyList<A11yNodeId> children = parent.Children;
        for (int i = 0; i < children.Count; i++)
        {
            if (children[i] == id)
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>The node's sibling <paramref name="offset"/> places away (1: next, -1: previous), if it exists in the mirror.</summary>
    public A11yNode? Sibling(A11yNodeId id, int offset)
    {
        if (Parent(id) is not { } parent)
        {
            return null;
        }
        int index = IndexInParent(id) + offset;
        return index >= 0 && index < parent.Children.Count ? _nodes.GetValueOrDefault(parent.Children[index]) : null;
    }

    /// <summary>The first (or last) child that exists in the mirror.</summary>
    public A11yNode? Child(A11yNode node, bool last)
    {
        IReadOnlyList<A11yNodeId> children = node.Children;
        if (children.Count == 0)
        {
            return null;
        }
        return _nodes.GetValueOrDefault(children[last ? children.Count - 1 : 0]);
    }

    /// <summary>Forgets the tree (an adapter that deactivated).</summary>
    public void Clear()
    {
        foreach (A11yNode node in _nodes.Values)
        {
            Recycle(node);
        }
        _nodes.Clear();
        _parents.Clear();
        Focus = A11yNodeId.Root;
    }

    /// <summary>Mirrors <paramref name="update"/>; with <paramref name="changes"/>, appends what it changed.</summary>
    public void Apply(A11yTreeUpdate update, List<A11yChange>? changes = null) =>
        Apply(update.Nodes, update.Removed, update.Focus, update.FocusChanged, update.IsFullTree, changes);

    /// <summary>
    /// Mirrors an update given by parts (see <see cref="A11yTreeUpdate"/>). The first tree a mirror receives reports no
    /// changes: there was nothing for the platform to have seen before it. Later updates, full trees included, report
    /// every difference.
    /// </summary>
    public void Apply(IReadOnlyList<A11yNode> nodes, IReadOnlyList<A11yNodeId> removed, A11yNodeId focus, bool focusChanged, bool isFullTree,
        List<A11yChange>? changes = null)
    {
        bool hadTree = HasTree;
        List<A11yChange>? report = hadTree ? changes : null;
        _selectionContainers.Clear();
        _removed.Clear();
        if (isFullTree)
        {
            // Nodes the full tree doesn't mention are gone.
            _scratch.Clear();
            for (int i = 0; i < nodes.Count; i++)
            {
                _scratch.Add(nodes[i].Id);
            }
            foreach (A11yNodeId id in _nodes.Keys)
            {
                if (!_scratch.Contains(id))
                {
                    _removed.Add(id);
                }
            }
        }
        // Indexed loops: enumerating the IReadOnlyLists would allocate.
        for (int n = 0; n < nodes.Count; n++)
        {
            A11yNode source = nodes[n];
            if (_nodes.TryGetValue(source.Id, out A11yNode? existing))
            {
                if (report is not null)
                {
                    _old.CopyContentFrom(existing);
                }
                existing.CopyContentFrom(source);
                if (report is not null)
                {
                    Diff(_old, existing, report);
                }
            }
            else
            {
                A11yNode copy = Rent();
                copy.CopyContentFrom(source);
                _nodes[copy.Id] = copy;
            }
        }
        // Parent links after every node is in: a node can arrive before its new parent.
        for (int n = 0; n < nodes.Count; n++)
        {
            A11yNode source = nodes[n];
            IReadOnlyList<A11yNodeId> children = source.Children;
            for (int i = 0; i < children.Count; i++)
            {
                _parents[children[i]] = source.Id;
            }
        }
        for (int i = 0; i < removed.Count; i++)
        {
            _removed.Add(removed[i]);
        }
        foreach (A11yNodeId id in _removed)
        {
            if (id == A11yNodeId.Root || !_nodes.Remove(id, out A11yNode? gone))
            {
                continue;
            }
            Recycle(gone);
            // A node that moved keeps the link its new parent set; only drop links that still point at it.
            if (_parents.TryGetValue(id, out A11yNodeId parent) && (!_nodes.TryGetValue(parent, out A11yNode? p) || !Contains(p.Children, id)))
            {
                _parents.Remove(id);
            }
            report?.Add(new A11yChange(A11yChangeKind.Removed, id));
        }
        if (report is not null)
        {
            foreach (A11yNodeId container in _selectionContainers)
            {
                if (_nodes.ContainsKey(container))
                {
                    report.Add(new A11yChange(A11yChangeKind.SelectionChanged, container));
                }
            }
        }
        if (focusChanged || isFullTree)
        {
            A11yNodeId previous = Focus;
            Focus = _nodes.ContainsKey(focus) ? focus : A11yNodeId.Root;
            if (report is not null && previous != Focus)
            {
                report.Add(new A11yChange(A11yChangeKind.Focus, Focus, previous));
            }
        }
        else if (!_nodes.ContainsKey(Focus))
        {
            Focus = A11yNodeId.Root;
        }
    }

    private static bool Contains(IReadOnlyList<A11yNodeId> list, A11yNodeId id)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] == id)
            {
                return true;
            }
        }
        return false;
    }

    private void Diff(A11yNode old, A11yNode node, List<A11yChange> report)
    {
        A11yNodeId id = node.Id;
        if (old.Role != node.Role || old.ActionMask != node.ActionMask)
        {
            report.Add(new A11yChange(A11yChangeKind.Shape, id));
        }
        if (!string.Equals(Name(old), Name(node), StringComparison.Ordinal))
        {
            report.Add(new A11yChange(A11yChangeKind.Name, id));
        }
        if (!string.Equals(old.Description, node.Description, StringComparison.Ordinal))
        {
            report.Add(new A11yChange(A11yChangeKind.Description, id));
        }
        if (!string.Equals(old.Value, node.Value, StringComparison.Ordinal))
        {
            report.Add(new A11yChange(A11yChangeKind.Value, id));
        }
        if (!old.NumericValue.Equals(node.NumericValue))
        {
            report.Add(new A11yChange(A11yChangeKind.NumericValue, id));
        }
        if (old.Toggled != node.Toggled)
        {
            report.Add(new A11yChange(A11yChangeKind.Toggled, id));
        }
        if (old.Expanded != node.Expanded)
        {
            report.Add(new A11yChange(A11yChangeKind.Expanded, id));
        }
        if (old.Selected != node.Selected)
        {
            report.Add(new A11yChange(A11yChangeKind.Selected, id));
            if (IsItemLike(node.Role) && SelectionContainerOf(id) is { } container)
            {
                // accesskit_consumer's selection-changed events: the item's container reports it, once per update.
                _selectionContainers.Add(container);
            }
        }
        if (old.Disabled != node.Disabled)
        {
            report.Add(new A11yChange(A11yChangeKind.Enabled, id));
        }
        if (old.Bounds != node.Bounds)
        {
            report.Add(new A11yChange(A11yChangeKind.Bounds, id));
        }
        DiffChildren(old.Children, node.Children, id, report);
    }

    /// <summary>Removals (at their old index, last first), then additions (at their new index); a pure reorder is one event.</summary>
    private void DiffChildren(IReadOnlyList<A11yNodeId> oldChildren, IReadOnlyList<A11yNodeId> newChildren, A11yNodeId parent, List<A11yChange> report)
    {
        if (SequenceEqual(oldChildren, newChildren))
        {
            return;
        }
        _scratch.Clear();
        _scratch2.Clear();
        for (int i = 0; i < newChildren.Count; i++)
        {
            _scratch.Add(newChildren[i]);
        }
        for (int i = 0; i < oldChildren.Count; i++)
        {
            _scratch2.Add(oldChildren[i]);
        }
        bool membershipChanged = false;
        for (int i = oldChildren.Count - 1; i >= 0; i--)
        {
            if (!_scratch.Contains(oldChildren[i]))
            {
                report.Add(new A11yChange(A11yChangeKind.ChildRemoved, parent, oldChildren[i], i));
                membershipChanged = true;
            }
        }
        for (int i = 0; i < newChildren.Count; i++)
        {
            if (!_scratch2.Contains(newChildren[i]))
            {
                report.Add(new A11yChange(A11yChangeKind.ChildAdded, parent, newChildren[i], i));
                membershipChanged = true;
            }
        }
        if (!membershipChanged)
        {
            report.Add(new A11yChange(A11yChangeKind.ChildrenReordered, parent));
        }
    }

    private static bool SequenceEqual(IReadOnlyList<A11yNodeId> a, IReadOnlyList<A11yNodeId> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i] != b[i])
            {
                return false;
            }
        }
        return true;
    }

    private A11yNode Rent()
    {
        if (_pool.TryPop(out A11yNode? node))
        {
            return node;
        }
        node = new A11yNode();
        node.Reset();
        return node;
    }

    private void Recycle(A11yNode node)
    {
        node.Reset();
        _pool.Push(node);
    }

    // ---- Queries adapters share -----------------------------------------------------------------

    /// <summary>The deepest node at a point in device pixels relative to the content area, or the root.</summary>
    public A11yNode? HitTest(double x, double y)
    {
        if (Root is not { } root)
        {
            return null;
        }
        A11yNode current = root;
        while (true)
        {
            A11yNode? hit = null;
            IReadOnlyList<A11yNodeId> children = current.Children;
            for (int i = children.Count - 1; i >= 0; i--)
            {
                if (_nodes.TryGetValue(children[i], out A11yNode? child) && child.Bounds.Contains(x, y))
                {
                    hit = child;
                    break;
                }
            }
            if (hit is null)
            {
                return current;
            }
            current = hit;
        }
    }

    /// <summary>The nearest selection container above <paramref name="id"/> (AccessKit's <c>selection_container</c>).</summary>
    public A11yNodeId? SelectionContainerOf(A11yNodeId id)
    {
        while (_parents.TryGetValue(id, out A11yNodeId parent))
        {
            if (_nodes.TryGetValue(parent, out A11yNode? node) && IsSelectionContainer(node.Role))
            {
                return parent;
            }
            id = parent;
        }
        return null;
    }

    /// <summary>
    /// A selection container's items (AccessKit's <c>items</c>): item-like descendants, looking through the ones that
    /// aren't items but not into items.
    /// </summary>
    public void Items(A11yNode container, List<A11yNode> items)
    {
        foreach (A11yNodeId id in container.Children)
        {
            if (!_nodes.TryGetValue(id, out A11yNode? child))
            {
                continue;
            }
            if (IsItemLike(child.Role))
            {
                items.Add(child);
            }
            else
            {
                Items(child, items);
            }
        }
    }

    /// <summary>The accessible name: the label, else a text role's value (as the AT-SPI bridge and AccessKit name text).</summary>
    public static string Name(A11yNode node) => node.Label ?? (IsTextRole(node.Role) ? node.Value : null) ?? "";

    /// <summary>Roles whose text is their content (their value is their name).</summary>
    public static bool IsTextRole(Role role) => role is Role.Label or Role.Heading or Role.Paragraph;

    /// <summary>Roles the user types text into.</summary>
    public static bool IsTextInput(Role role) =>
        role is Role.TextInput or Role.MultilineTextInput or Role.SearchInput or Role.PasswordInput or Role.ComboBox;

    /// <summary>Roles whose children are selected (AccessKit's <c>is_container_with_selectable_children</c>).</summary>
    public static bool IsSelectionContainer(Role role) =>
        role is Role.ComboBox or Role.Grid or Role.ListBox or Role.Menu or Role.MenuBar or Role.RadioGroup or Role.TabList
            or Role.Toolbar or Role.Tree;

    /// <summary>AccessKit's <c>is_item_like</c>, for the roles GPUI has.</summary>
    public static bool IsItemLike(Role role) =>
        role is Role.ListItem or Role.MenuItem or Role.MenuItemRadio or Role.Tab or Role.MenuItemCheckBox or Role.TreeItem
            or Role.ListBoxOption or Role.RadioButton;
}
