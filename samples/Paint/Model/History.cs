namespace Gpui.Samples.Paint;

/// <summary>
/// One undoable step: the pixels of <see cref="Rect"/> before and after it. A step that changes the canvas size keeps
/// the whole canvas on both sides, and <see cref="Rect"/> is then the larger of the two sizes' bounds.
/// </summary>
public sealed class Change
{
    public required string Label { get; init; }
    public required PixelRect Rect { get; init; }
    public required uint[] Before { get; init; }
    public required uint[] After { get; init; }
    public required (int Width, int Height) SizeBefore { get; init; }
    public required (int Width, int Height) SizeAfter { get; init; }

    public bool Resizes => SizeBefore != SizeAfter;

    public long Bytes => ((long)Before.Length + After.Length) * sizeof(uint);
}

/// <summary>Undo and redo stacks of <see cref="Change"/>s, bounded by count and memory.</summary>
public sealed class History
{
    public const int MaxSteps = 200;
    public const long MaxBytes = 256L * 1024 * 1024;

    private readonly List<Change> _undo = [];
    private readonly List<Change> _redo = [];
    private long _bytes;

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    public int UndoCount => _undo.Count;

    public int RedoCount => _redo.Count;

    public string? UndoLabel => _undo.Count > 0 ? _undo[^1].Label : null;

    public string? RedoLabel => _redo.Count > 0 ? _redo[^1].Label : null;

    public void Record(Change change)
    {
        foreach (Change dropped in _redo)
        {
            _bytes -= dropped.Bytes;
        }
        _redo.Clear();
        _undo.Add(change);
        _bytes += change.Bytes;
        while (_undo.Count > 1 && (_undo.Count > MaxSteps || _bytes > MaxBytes))
        {
            _bytes -= _undo[0].Bytes;
            _undo.RemoveAt(0);
        }
    }

    internal Change? PopUndo()
    {
        if (_undo.Count == 0)
        {
            return null;
        }
        Change change = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Add(change);
        return change;
    }

    internal Change? PopRedo()
    {
        if (_redo.Count == 0)
        {
            return null;
        }
        Change change = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        _undo.Add(change);
        return change;
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        _bytes = 0;
    }
}
