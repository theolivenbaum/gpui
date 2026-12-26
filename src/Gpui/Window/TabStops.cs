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

    // Every insert and group change in order (GPUI's `TabStopOperation`), so a cached view can
    // replay its range into the next frame's map.
    private readonly List<(FocusHandle? Handle, int TabIndex)> _operations = [];
    private const int EndGroupMarker = int.MinValue;

    /// <summary>How many operations were recorded: a position to replay from.</summary>
    public int OperationCount => _operations.Count;

    /// <summary>Replays operations <paramref name="start"/>..<paramref name="end"/> of <paramref name="source"/>.</summary>
    public void Replay(TabStopMap source, int start, int end)
    {
        for (int i = start; i < end; i++)
        {
            (FocusHandle? handle, int tabIndex) = source._operations[i];
            if (handle is not null)
            {
                Insert(handle);
            }
            else if (tabIndex == EndGroupMarker)
            {
                EndGroup();
            }
            else
            {
                BeginGroup(tabIndex);
            }
        }
    }

    private readonly record struct Node(int PathStart, int PathLength, int InsertionIndex, bool TabStop);

    private int Compare(Node a, Node b)
    {
        ReadOnlySpan<int> paths = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_paths);
        int c = paths.Slice(a.PathStart, a.PathLength).SequenceCompareTo(paths.Slice(b.PathStart, b.PathLength));
        return c != 0 ? c : a.InsertionIndex.CompareTo(b.InsertionIndex);
    }

    private Comparison<Node>? _comparison;

    public int Count => _nodes.Count;

    /// <summary>Focus handles that are tab stops (Rust's <c>tab_stop_count</c>).</summary>
    public int TabStopCount
    {
        get
        {
            int count = 0;
            foreach (int index in _byId.Values)
            {
                count += _nodes[index].TabStop ? 1 : 0;
            }
            return count;
        }
    }

    public void Insert(FocusHandle handle)
    {
        _operations.Add((handle, 0));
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
        _operations.Add((null, tabIndex == EndGroupMarker ? EndGroupMarker + 1 : tabIndex));
        _insertionHistory.Add(null);
        _currentPath.Add(tabIndex);
    }

    public void EndGroup()
    {
        _operations.Add((null, EndGroupMarker));
        _insertionHistory.Add(null);
        _currentPath.RemoveAt(_currentPath.Count - 1);
    }

    public void Clear()
    {
        _operations.Clear();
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
