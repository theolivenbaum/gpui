namespace Gpui.Samples.FileExplorer.Model;

/// <summary>
/// A file operation the browser can take back (rustyfiles' <c>undo::UndoOp</c>, reduced): it records what each
/// operation did, and undo runs the inverse.
/// </summary>
public abstract record UndoOp
{
    private UndoOp()
    {
    }

    /// <summary>The menu label: "Undo Move", "Undo Copy"…</summary>
    public abstract string Name { get; }

    /// <summary>Items moved (cut and paste, a drag): undo moves each result back to its source.</summary>
    public sealed record Moved(IReadOnlyList<(string Source, string Result)> Pairs) : UndoOp
    {
        public override string Name => "Move";
    }

    /// <summary>Items copied: undo moves the copies to the trash.</summary>
    public sealed record Copied(IReadOnlyList<string> Copies) : UndoOp
    {
        public override string Name => "Copy";
    }

    /// <summary>An item renamed: undo renames it back.</summary>
    public sealed record Renamed(string From, string To) : UndoOp
    {
        public override string Name => "Rename";
    }

    /// <summary>Items moved to the trash: undo puts them back.</summary>
    public sealed record Trashed(IReadOnlyList<(string Original, string? Trashed)> Items) : UndoOp
    {
        public override string Name => "Move to Trash";
    }

    /// <summary>A new folder: undo moves it to the trash.</summary>
    public sealed record CreatedFolder(string Path) : UndoOp
    {
        public override string Name => "New Folder";
    }
}

/// <summary>The undo history: the last <see cref="Limit"/> operations, most recent last. Pure state; the view runs the inverses.</summary>
public sealed class UndoStack
{
    public const int Limit = 50;
    private readonly List<UndoOp> _ops = [];

    public int Count => _ops.Count;
    public UndoOp? Peek => _ops.Count > 0 ? _ops[^1] : null;

    public void Push(UndoOp op)
    {
        _ops.Add(op);
        if (_ops.Count > Limit)
        {
            _ops.RemoveAt(0);
        }
    }

    public UndoOp? Pop()
    {
        if (_ops.Count == 0)
        {
            return null;
        }
        UndoOp op = _ops[^1];
        _ops.RemoveAt(_ops.Count - 1);
        return op;
    }

    /// <summary>Runs the inverse of <paramref name="op"/> (blocking: call it on the background executor). Returns the paths to select afterwards.</summary>
    public static IReadOnlyList<string> Revert(UndoOp op, string? trashDirectory) => op switch
    {
        UndoOp.Moved moved => [.. FileTransfer.MoveBack(moved.Pairs).Select(p => p.Result)],
        UndoOp.Copied copied => Trash(copied.Copies, trashDirectory),
        UndoOp.Renamed renamed => [FileOperations.Rename(renamed.To, Path.GetFileName(renamed.From))],
        UndoOp.Trashed trashed => [.. FileOperations.PutBack(trashed.Items).Select(p => p.Result)],
        UndoOp.CreatedFolder created => Trash([created.Path], trashDirectory),
        _ => [],
    };

    private static IReadOnlyList<string> Trash(IReadOnlyList<string> paths, string? trashDirectory)
    {
        FileOperations.MoveToTrash(paths.Where(FileOperations.Exists), trashDirectory);
        return [];
    }
}
