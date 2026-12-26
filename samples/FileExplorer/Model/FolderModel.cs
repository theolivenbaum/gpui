namespace Gpui.Samples.FileExplorer.Model;

/// <summary>How a click changes the selection: plain, Cmd/Ctrl (toggle one item), Shift (extend a range from the anchor).</summary>
public enum SelectGesture
{
    Replace,
    Toggle,
    Extend,
}

/// <summary>Whether cursor movement extends the selection (Shift held) or moves it.</summary>
public enum CursorMove
{
    Move,
    Extend,
}

/// <summary>
/// The open folder: its listing, the filtered and sorted rows the views show, and the selection over them. The selection
/// is kept by path, so it survives re-sorting, filtering and a refresh after the folder changed on disk. Pure C#: the
/// views drive it, the tests drive it directly.
/// </summary>
public sealed class FolderModel
{
    private static readonly StringComparer s_pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private List<FileEntry> _entries = [];
    private readonly List<FileEntry> _visible = [];
    private readonly HashSet<string> _selected = new(s_pathComparer);

    public string Path { get; private set; } = "";
    public IReadOnlyList<FileEntry> Entries => _entries;
    /// <summary>The rows shown, in order: hidden items and filter misses removed, sorted by <see cref="Sort"/>.</summary>
    public IReadOnlyList<FileEntry> Visible => _visible;
    public SortSpec Sort { get; private set; } = SortSpec.Default;
    /// <summary>Case-insensitive name filter (the search field); empty shows everything.</summary>
    public string Query { get; private set; } = "";
    public bool ShowHidden { get; private set; }

    /// <summary>The item keyboard navigation moves from (Finder's "last clicked" item).</summary>
    public string? CursorPath { get; private set; }
    /// <summary>Where a Shift range starts.</summary>
    public string? AnchorPath { get; private set; }

    public int SelectedCount => _selected.Count;

    public bool IsSelected(FileEntry entry) => _selected.Contains(entry.FullPath);

    public int CursorIndex => CursorPath is null ? -1 : IndexOf(CursorPath);

    /// <summary>The selected rows, in display order.</summary>
    public IEnumerable<FileEntry> SelectedEntries => _visible.Where(e => _selected.Contains(e.FullPath));

    /// <summary>The single selected row, or null when none or several are selected.</summary>
    public FileEntry? SingleSelection => _selected.Count == 1 ? SelectedEntries.FirstOrDefault() : null;

    /// <summary>
    /// Shows a new listing. Loading a different folder clears the selection; reloading the same one keeps what is still
    /// there.
    /// </summary>
    public void SetListing(string path, IEnumerable<FileEntry> entries)
    {
        bool sameFolder = NavigationHistory.PathsEqual(path, Path);
        Path = path;
        _entries = [.. entries];
        if (!sameFolder)
        {
            _selected.Clear();
            CursorPath = AnchorPath = null;
            Query = "";
        }
        Recompute();
    }

    public void SetSort(SortSpec sort)
    {
        Sort = sort;
        Recompute();
    }

    public void ToggleSort(SortColumn column) => SetSort(Sort.Toggled(column));

    public void SetQuery(string query)
    {
        Query = query.Trim();
        Recompute();
    }

    public void SetShowHidden(bool show)
    {
        ShowHidden = show;
        Recompute();
    }

    public int IndexOf(string path)
    {
        for (int i = 0; i < _visible.Count; i++)
        {
            if (s_pathComparer.Equals(_visible[i].FullPath, path))
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>A click on row <paramref name="index"/> (Finder's rules: Cmd toggles, Shift extends from the anchor).</summary>
    public void Click(int index, SelectGesture gesture)
    {
        if (index < 0 || index >= _visible.Count)
        {
            return;
        }
        string path = _visible[index].FullPath;
        switch (gesture)
        {
            case SelectGesture.Replace:
                _selected.Clear();
                _selected.Add(path);
                AnchorPath = path;
                break;
            case SelectGesture.Toggle:
                if (!_selected.Remove(path))
                {
                    _selected.Add(path);
                }
                AnchorPath = path;
                break;
            case SelectGesture.Extend:
                int anchor = AnchorPath is null ? -1 : IndexOf(AnchorPath);
                if (anchor < 0)
                {
                    anchor = index;
                    AnchorPath = path;
                }
                _selected.Clear();
                for (int i = Math.Min(anchor, index); i <= Math.Max(anchor, index); i++)
                {
                    _selected.Add(_visible[i].FullPath);
                }
                break;
        }
        CursorPath = path;
    }

    /// <summary>Right-click: keeps a selection that contains the row, otherwise selects only it.</summary>
    public void ContextClick(int index)
    {
        if (index >= 0 && index < _visible.Count && !_selected.Contains(_visible[index].FullPath))
        {
            Click(index, SelectGesture.Replace);
        }
    }

    /// <summary>Arrow keys: moves the cursor by <paramref name="delta"/> rows (clamped), selecting or extending to it.</summary>
    public void MoveCursor(int delta, CursorMove move)
    {
        if (_visible.Count == 0)
        {
            return;
        }
        int current = CursorIndex;
        int target = current < 0
            ? (delta >= 0 ? 0 : _visible.Count - 1)
            : Math.Clamp(current + delta, 0, _visible.Count - 1);
        Click(target, move == CursorMove.Extend && current >= 0 ? SelectGesture.Extend : SelectGesture.Replace);
    }

    /// <summary>Home/End.</summary>
    public void MoveCursorTo(int index, CursorMove move)
    {
        if (_visible.Count == 0)
        {
            return;
        }
        Click(Math.Clamp(index, 0, _visible.Count - 1), move == CursorMove.Extend && CursorIndex >= 0 ? SelectGesture.Extend : SelectGesture.Replace);
    }

    /// <summary>
    /// Type-to-select (Finder, rustyfiles' quick jump): selects the first row, in display order, whose name starts with
    /// <paramref name="prefix"/> (case-insensitive). Returns whether one matched.
    /// </summary>
    public bool SelectByPrefix(string prefix)
    {
        if (prefix.Length == 0)
        {
            return false;
        }
        for (int i = 0; i < _visible.Count; i++)
        {
            if (_visible[i].Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                Click(i, SelectGesture.Replace);
                return true;
            }
        }
        return false;
    }

    public void SelectAll()
    {
        foreach (FileEntry entry in _visible)
        {
            _selected.Add(entry.FullPath);
        }
        if (_visible.Count > 0)
        {
            CursorPath ??= _visible[0].FullPath;
            AnchorPath ??= _visible[0].FullPath;
        }
    }

    public void ClearSelection()
    {
        _selected.Clear();
        AnchorPath = null;
    }

    /// <summary>Selects exactly <paramref name="path"/> (a new folder, a renamed item, the folder we came back from).</summary>
    public bool SelectPath(string path)
    {
        int index = IndexOf(path);
        if (index < 0)
        {
            return false;
        }
        Click(index, SelectGesture.Replace);
        return true;
    }

    /// <summary>Selects exactly the items of <paramref name="paths"/> that are listed (pasted or dropped items); the cursor goes to the first.</summary>
    public int SelectPaths(IEnumerable<string> paths)
    {
        _selected.Clear();
        int first = int.MaxValue;
        foreach (string path in paths)
        {
            int index = IndexOf(path);
            if (index >= 0)
            {
                _selected.Add(_visible[index].FullPath);
                first = Math.Min(first, index);
            }
        }
        if (first != int.MaxValue)
        {
            CursorPath = _visible[first].FullPath;
            AnchorPath = CursorPath;
        }
        return _selected.Count;
    }

    private void Recompute()
    {
        _visible.Clear();
        foreach (FileEntry entry in _entries)
        {
            if (!ShowHidden && entry.IsHidden)
            {
                continue;
            }
            if (Query.Length > 0 && !entry.Name.Contains(Query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            _visible.Add(entry);
        }
        _visible.Sort(Sort.Comparer);

        // Selected items that went away (deleted, filtered out) are no longer selected.
        if (_selected.Count > 0)
        {
            HashSet<string> shown = new(_visible.Select(e => e.FullPath), s_pathComparer);
            _selected.IntersectWith(shown);
        }
        if (CursorPath is not null && IndexOf(CursorPath) < 0)
        {
            CursorPath = null;
        }
        if (AnchorPath is not null && IndexOf(AnchorPath) < 0)
        {
            AnchorPath = null;
        }
    }
}
