namespace Gpui;

/// <summary>
/// The window's tab order: every focusable element is inserted each frame (in paint order), and
/// the nodes are sorted by (group path, tab index, insertion order) the first time the order is
/// needed. Port of GPUI's <c>TabStopMap</c>.
/// </summary>
internal sealed class TabStopMap
{
    private readonly List<int> _currentPath = [];
    private readonly List<FocusHandle?> _insertionHistory = [];
    private readonly Dictionary<FocusId, int> _byId = [];
    private readonly List<Node> _nodes = [];
    // Every node's path, back to back (no per-node arrays: this is rebuilt each frame).
    private readonly List<int> _paths = [];
    private bool _sorted;

    private readonly record struct Node(int PathStart, int PathLength, int InsertionIndex, bool TabStop);

    private int Compare(Node a, Node b)
    {
        ReadOnlySpan<int> paths = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_paths);
        int c = paths.Slice(a.PathStart, a.PathLength).SequenceCompareTo(paths.Slice(b.PathStart, b.PathLength));
        return c != 0 ? c : a.InsertionIndex.CompareTo(b.InsertionIndex);
    }

    private Comparison<Node>? _comparison;

    public int Count => _nodes.Count;

    public void Insert(FocusHandle handle)
    {
        int start = _paths.Count;
        _paths.AddRange(_currentPath);
        _paths.Add(handle.TabIndex);
        _byId[handle.Id] = _nodes.Count;
        _sorted = false;
        _nodes.Add(new Node(start, _currentPath.Count + 1, _insertionHistory.Count, handle.TabStop));
        _insertionHistory.Add(handle);
    }

    public void BeginGroup(int tabIndex)
    {
        _insertionHistory.Add(null);
        _currentPath.Add(tabIndex);
    }

    public void EndGroup()
    {
        _insertionHistory.Add(null);
        _currentPath.RemoveAt(_currentPath.Count - 1);
    }

    public void Clear()
    {
        _currentPath.Clear();
        _insertionHistory.Clear();
        _byId.Clear();
        _nodes.Clear();
        _paths.Clear();
        _sorted = false;
    }

    public FocusHandle? Next(FocusId? focused)
    {
        EnsureSorted();
        int start = focused is { } id && _byId.TryGetValue(id, out int position) ? position + 1 : 0;
        for (int i = 0; i < _nodes.Count; i++)
        {
            Node node = _nodes[(start + i) % _nodes.Count];
            if (node.TabStop)
            {
                return _insertionHistory[node.InsertionIndex];
            }
        }
        return null;
    }

    public FocusHandle? Prev(FocusId? focused)
    {
        EnsureSorted();
        int end = focused is { } id && _byId.TryGetValue(id, out int position) ? position : _nodes.Count;
        for (int i = 1; i <= _nodes.Count; i++)
        {
            Node node = _nodes[((end - i) % _nodes.Count + _nodes.Count) % _nodes.Count];
            if (node.TabStop)
            {
                return _insertionHistory[node.InsertionIndex];
            }
        }
        return null;
    }

    private void EnsureSorted()
    {
        if (_sorted)
        {
            return;
        }
        // Insertion indices are unique, so an unstable sort gives the stable order.
        _nodes.Sort(_comparison ??= Compare);
        _byId.Clear();
        for (int position = 0; position < _nodes.Count; position++)
        {
            FocusHandle? handle = _insertionHistory[_nodes[position].InsertionIndex];
            if (handle is null)
            {
                continue;
            }
            // A handle inserted twice keeps the position of its most recent insertion.
            if (!_byId.TryGetValue(handle.Id, out int latest) || _nodes[latest].InsertionIndex < _nodes[position].InsertionIndex)
            {
                _byId[handle.Id] = position;
            }
        }
        _sorted = true;
    }
}
