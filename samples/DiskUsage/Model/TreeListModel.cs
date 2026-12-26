namespace Gpui.Samples.DiskUsage;

public enum SortColumn : byte
{
    Name,
    Size,
    Items,
    Modified,
}

public enum SortDirection : byte
{
    Ascending,
    Descending,
}

/// <summary>One visible row of the tree list.</summary>
public readonly record struct TreeRow(FileNode Node, int Depth);

/// <summary>
/// The tree list's state: which folders are expanded, the sort order, and the flattened visible rows (rebuilt only
/// when one of those or the tree changes, not per frame).
/// </summary>
public sealed class TreeListModel
{
    private readonly List<TreeRow> _rows = [];
    private readonly Dictionary<FileNode, int> _indexOf = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<FileNode> _expanded = new(ReferenceEqualityComparer.Instance);
    private FileNode? _root;
    private bool _dirty = true;

    public FileNode? Root
    {
        get => _root;
        set
        {
            _root = value;
            _expanded.Clear();
            if (value is not null)
            {
                _expanded.Add(value);
            }
            _dirty = true;
        }
    }

    public SortColumn SortColumn { get; private set; } = SortColumn.Size;
    public SortDirection SortDirection { get; private set; } = SortDirection.Descending;

    public IReadOnlyList<TreeRow> Rows
    {
        get
        {
            Rebuild();
            return _rows;
        }
    }

    public bool IsExpanded(FileNode node) => _expanded.Contains(node);

    /// <summary>Sorts by <paramref name="column"/>; choosing the current column again flips the direction.</summary>
    public void SortBy(SortColumn column)
    {
        if (column == SortColumn)
        {
            SortDirection = SortDirection == SortDirection.Ascending ? SortDirection.Descending : SortDirection.Ascending;
        }
        else
        {
            SortColumn = column;
            SortDirection = column == SortColumn.Name ? SortDirection.Ascending : SortDirection.Descending;
        }
        _dirty = true;
    }

    public void Toggle(FileNode node) => SetExpanded(node, !_expanded.Contains(node));

    public void SetExpanded(FileNode node, bool expanded)
    {
        if (!node.HasChildren && expanded)
        {
            return;
        }
        if (expanded ? _expanded.Add(node) : _expanded.Remove(node))
        {
            _dirty = true;
        }
    }

    /// <summary>Expands every ancestor of <paramref name="node"/> so its row is visible.</summary>
    public void Reveal(FileNode node)
    {
        for (FileNode? n = node.Parent; n is not null; n = n.Parent)
        {
            if (_expanded.Add(n))
            {
                _dirty = true;
            }
        }
    }

    /// <summary>Marks the rows stale after the tree changed (an item was moved to the trash).</summary>
    public void Invalidate() => _dirty = true;

    public int IndexOf(FileNode node)
    {
        Rebuild();
        return _indexOf.TryGetValue(node, out int index) ? index : -1;
    }

    private void Rebuild()
    {
        if (!_dirty)
        {
            return;
        }
        _dirty = false;
        _rows.Clear();
        _indexOf.Clear();
        if (_root is not null)
        {
            Append(_root, 0);
        }
    }

    private void Append(FileNode node, int depth)
    {
        _indexOf[node] = _rows.Count;
        _rows.Add(new TreeRow(node, depth));
        if (!_expanded.Contains(node) || !node.HasChildren)
        {
            return;
        }
        FileNode[] children = [.. node.Children];
        Array.Sort(children, Compare);
        foreach (FileNode child in children)
        {
            Append(child, depth + 1);
        }
    }

    private int Compare(FileNode a, FileNode b)
    {
        int order = SortColumn switch
        {
            SortColumn.Name => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
            SortColumn.Size => a.Size.CompareTo(b.Size),
            SortColumn.Items => a.Items.CompareTo(b.Items),
            SortColumn.Modified => a.Modified.CompareTo(b.Modified),
        };
        if (order == 0)
        {
            order = string.CompareOrdinal(a.Name, b.Name);
            return order;
        }
        return SortDirection == SortDirection.Ascending ? order : -order;
    }
}
