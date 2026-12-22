namespace Gpui.Samples.FileExplorer.Model;

/// <summary>Back/forward history of visited folders (rustyfiles' <c>History</c>).</summary>
public sealed class NavigationHistory(string start)
{
    private readonly List<string> _back = [];
    private readonly List<string> _forward = [];

    public string Current { get; private set; } = start;

    public bool CanGoBack => _back.Count > 0;
    public bool CanGoForward => _forward.Count > 0;

    /// <summary>Visits <paramref name="path"/>: the current folder goes on the back stack and forward history is dropped.</summary>
    public void Visit(string path)
    {
        if (PathsEqual(path, Current))
        {
            return;
        }
        _back.Add(Current);
        _forward.Clear();
        Current = path;
    }

    public string? GoBack()
    {
        if (_back.Count == 0)
        {
            return null;
        }
        _forward.Add(Current);
        Current = _back[^1];
        _back.RemoveAt(_back.Count - 1);
        return Current;
    }

    public string? GoForward()
    {
        if (_forward.Count == 0)
        {
            return null;
        }
        _back.Add(Current);
        Current = _forward[^1];
        _forward.RemoveAt(_forward.Count - 1);
        return Current;
    }

    /// <summary>Replaces the current folder without a history step (a folder renamed or removed under us).</summary>
    public void ReplaceCurrent(string path) => Current = path;

    public static bool PathsEqual(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
