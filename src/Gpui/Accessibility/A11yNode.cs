namespace Gpui;

/// <summary>
/// One node of a window's accessibility tree (AccessKit's <c>Node</c>): a role, properties and the
/// ids of its children. Elements fill it in <see cref="Element.WriteA11yInfo"/>. Nodes are pooled by
/// the window, so don't keep references to them past the call that handed them out.
/// </summary>
public sealed class A11yNode
{
    private readonly List<A11yNodeId> _children = [];
    private ulong _actions;

    public A11yNode()
    {
    }

    /// <summary>A detached node, for hand-built updates (platform adapters' tests). Windows make their own.</summary>
    public A11yNode(A11yNodeId id, Role role)
    {
        Reset();
        Id = id;
        Role = role;
    }

    public A11yNodeId Id { get; internal set; }

    public Role Role { get; set; }

    /// <summary>Device-pixel bounds relative to the window's content area.</summary>
    public A11yRect Bounds { get; set; }

    /// <summary>The accessible name (<c>aria-label</c>).</summary>
    public string? Label { get; set; }

    public string? Description { get; set; }

    /// <summary>The text of a label or text field, or a value as text.</summary>
    public string? Value { get; set; }

    public string? Placeholder { get; set; }

    /// <summary>Shortcut keys, as <c>aria-keyshortcuts</c> spells them.</summary>
    public string? KeyboardShortcut { get; set; }

    /// <summary>An author-supplied identifier; platforms map it to their automation id where they have one.</summary>
    public string? AuthorId { get; set; }

    public bool Disabled { get; set; }

    public bool? Selected { get; set; }

    public bool? Expanded { get; set; }

    public Toggled? Toggled { get; set; }

    public double? NumericValue { get; set; }

    public double? MinNumericValue { get; set; }

    public double? MaxNumericValue { get; set; }

    public double? NumericValueStep { get; set; }

    public Orientation? Orientation { get; set; }

    /// <summary>Heading or tree level, 1-based.</summary>
    public int? Level { get; set; }

    /// <summary>0-based position among its set (AccessKit's convention; <c>aria-posinset</c> minus one).</summary>
    public int? PositionInSet { get; set; }

    public int? SizeOfSet { get; set; }

    public int? RowIndex { get; set; }

    public int? ColumnIndex { get; set; }

    public int? RowCount { get; set; }

    public int? ColumnCount { get; set; }

    /// <summary>The children's ids, in order.</summary>
    public IReadOnlyList<A11yNodeId> Children => _children;

    /// <summary>The supported actions as a bit mask: bit <c>(int)action</c> is set for each.</summary>
    public ulong ActionMask => _actions;

    public void AddAction(AccessibleAction action) => _actions |= 1UL << (int)action;

    public void RemoveAction(AccessibleAction action) => _actions &= ~(1UL << (int)action);

    public bool SupportsAction(AccessibleAction action) => (_actions & (1UL << (int)action)) != 0;

    /// <summary>Appends a child id; for synthetic subtrees built by hand (<see cref="A11ySubtreeBuilder"/>).</summary>
    public void PushChild(A11yNodeId child) => _children.Add(child);

    // ---- Window bookkeeping (not part of what platforms see) ----------------------------------

    /// <summary>The index of the node's parent in its frame's node list (-1 for the root and published copies).</summary>
    internal int ParentIndex;

    /// <summary>The diff pass that last saw this published copy.</summary>
    internal ulong Stamp;

    /// <summary>The focus handle the node focuses (from <see cref="Div.TrackFocus"/>), for focus reporting and the Focus action.</summary>
    internal FocusHandle? FocusHandle;

    /// <summary>Reports focus here when its focused ancestor is (<c>aria-activedescendant</c>).</summary>
    internal bool ActiveDescendant;

    /// <summary>Window-coordinate bounds, for the built-in Click action.</summary>
    internal Bounds<Pixels> LogicalBounds;

    /// <summary>Action listeners registered for this node this frame.</summary>
    internal List<(AccessibleAction Action, A11yActionListener Listener)>? Listeners;

    internal List<A11yNodeId> ChildList => _children;

    // Provenance for the debug dump (Rust's `NodeDebugInfo`): the view rendering when the node was made, the leaf id
    // and source location of the element that made it, and whether it is a synthetic child of that element.
    internal EntityId? CreatorView;
    internal ElementId? CreatorElementId;
    internal SourceLocation? CreatorSourceLocation;
    internal bool Synthetic;

    internal void CopyProvenanceFrom(A11yNode other)
    {
        CreatorView = other.CreatorView;
        CreatorElementId = other.CreatorElementId;
        CreatorSourceLocation = other.CreatorSourceLocation;
        Synthetic = other.Synthetic;
    }

    internal void Reset()
    {
        Id = default;
        Role = Role.Unknown;
        Bounds = default;
        Label = Description = Value = Placeholder = KeyboardShortcut = AuthorId = null;
        Disabled = false;
        Selected = Expanded = null;
        Toggled = null;
        NumericValue = MinNumericValue = MaxNumericValue = NumericValueStep = null;
        Orientation = null;
        Level = PositionInSet = SizeOfSet = RowIndex = ColumnIndex = RowCount = ColumnCount = null;
        _children.Clear();
        _actions = 0;
        ParentIndex = -1;
        Stamp = 0;
        FocusHandle = null;
        ActiveDescendant = false;
        LogicalBounds = default;
        Listeners?.Clear();
        CreatorView = null;
        CreatorElementId = null;
        CreatorSourceLocation = null;
        Synthetic = false;
    }

    /// <summary>Copies what platforms see: properties, actions and children.</summary>
    internal void CopyContentFrom(A11yNode other)
    {
        Id = other.Id;
        Role = other.Role;
        Bounds = other.Bounds;
        Label = other.Label;
        Description = other.Description;
        Value = other.Value;
        Placeholder = other.Placeholder;
        KeyboardShortcut = other.KeyboardShortcut;
        AuthorId = other.AuthorId;
        Disabled = other.Disabled;
        Selected = other.Selected;
        Expanded = other.Expanded;
        Toggled = other.Toggled;
        NumericValue = other.NumericValue;
        MinNumericValue = other.MinNumericValue;
        MaxNumericValue = other.MaxNumericValue;
        NumericValueStep = other.NumericValueStep;
        Orientation = other.Orientation;
        Level = other.Level;
        PositionInSet = other.PositionInSet;
        SizeOfSet = other.SizeOfSet;
        RowIndex = other.RowIndex;
        ColumnIndex = other.ColumnIndex;
        RowCount = other.RowCount;
        ColumnCount = other.ColumnCount;
        _actions = other._actions;
        _children.Clear();
        _children.AddRange(other._children);
    }

    /// <summary>Copies everything a reused cached view needs: content plus focus, bounds and listeners.</summary>
    internal void CopyFrameStateFrom(A11yNode other)
    {
        CopyContentFrom(other);
        CopyProvenanceFrom(other);
        FocusHandle = other.FocusHandle;
        ActiveDescendant = other.ActiveDescendant;
        LogicalBounds = other.LogicalBounds;
        if (other.Listeners is { Count: > 0 } listeners)
        {
            (Listeners ??= []).AddRange(listeners);
        }
    }

    /// <summary>A detached copy of what platforms see, for adapters that keep nodes past an update.</summary>
    public A11yNode Clone()
    {
        var copy = new A11yNode();
        copy.Reset();
        copy.CopyContentFrom(this);
        return copy;
    }

    /// <summary>Whether platforms would see the same node (listeners and bookkeeping aside).</summary>
    public bool ContentEquals(A11yNode other) =>
        Id == other.Id
        && Role == other.Role
        && Bounds == other.Bounds
        && string.Equals(Label, other.Label, StringComparison.Ordinal)
        && string.Equals(Description, other.Description, StringComparison.Ordinal)
        && string.Equals(Value, other.Value, StringComparison.Ordinal)
        && string.Equals(Placeholder, other.Placeholder, StringComparison.Ordinal)
        && string.Equals(KeyboardShortcut, other.KeyboardShortcut, StringComparison.Ordinal)
        && string.Equals(AuthorId, other.AuthorId, StringComparison.Ordinal)
        && Disabled == other.Disabled
        && Selected == other.Selected
        && Expanded == other.Expanded
        && Toggled == other.Toggled
        && NumericValue.Equals(other.NumericValue)
        && MinNumericValue.Equals(other.MinNumericValue)
        && MaxNumericValue.Equals(other.MaxNumericValue)
        && NumericValueStep.Equals(other.NumericValueStep)
        && Orientation == other.Orientation
        && Level == other.Level
        && PositionInSet == other.PositionInSet
        && SizeOfSet == other.SizeOfSet
        && RowIndex == other.RowIndex
        && ColumnIndex == other.ColumnIndex
        && RowCount == other.RowCount
        && ColumnCount == other.ColumnCount
        && _actions == other._actions
        && System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_children).SequenceEqual(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(other._children));

    public override string ToString() => $"{Role} {Id} \"{Label ?? Value}\"";
}
