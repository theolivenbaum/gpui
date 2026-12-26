using Gpui.Util.Collections;

namespace Gpui;

/// <summary>
/// Adds synthetic child nodes, which no element backs, under an element's node (gpui's
/// <c>A11ySubtreeBuilder</c>). See <see cref="Element.A11ySyntheticChildren"/>.
/// </summary>
public readonly struct A11ySubtreeBuilder
{
    private readonly A11yFrameTree _tree;

    internal A11ySubtreeBuilder(A11yFrameTree tree, A11yNodeId parent)
    {
        _tree = tree;
        ParentId = parent;
    }

    /// <summary>The id of the element's node, which synthetic children are added to.</summary>
    public A11yNodeId ParentId { get; }

    /// <summary>The element's node itself, to adjust after its children are known.</summary>
    public A11yNode ParentNode => _tree.Current ?? throw new InvalidOperationException("The element's node is not open.");

    /// <summary>
    /// An id for a synthetic child derived from the parent's id and <paramref name="key"/>: keys must
    /// be unique within one element's children, and may repeat across elements.
    /// </summary>
    public A11yNodeId SyntheticNodeId(ulong key)
    {
        FxHasher hasher = default;
        hasher.Add(ParentId.Value);
        hasher.Add(key);
        return new A11yNodeId(hasher.Finish());
    }

    /// <inheritdoc cref="SyntheticNodeId(ulong)"/>
    public A11yNodeId SyntheticNodeId(ReadOnlySpan<char> key)
    {
        FxHasher hasher = default;
        hasher.Add(ParentId.Value);
        hasher.Add(key);
        return new A11yNodeId(hasher.Finish());
    }

    /// <summary>
    /// Appends a leaf node with <paramref name="role"/> to the element's node and returns it to fill
    /// in, or null if a node with <paramref name="id"/> is already in the tree.
    /// </summary>
    public A11yNode? PushChild(A11yNodeId id, Role role)
    {
        A11yNode? child = _tree.PushLeaf(id, role);
        if (child is not null && _tree.Current is { } parent)
        {
            // Debug provenance: the element whose synthetic children these are.
            child.CopyProvenanceFrom(parent);
            child.Synthetic = true;
        }
        return child;
    }
}
