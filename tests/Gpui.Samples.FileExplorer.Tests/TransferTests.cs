namespace Gpui.Samples.FileExplorer.Tests;

/// <summary>Copy and move with conflict handling, progress, cancellation, and undo of each file operation.</summary>
public class TransferTests
{
    private static TransferResult Run(TransferJob job, TransferProgress? progress = null) =>
        FileTransfer.Run(job, progress ?? new TransferProgress(), TestContext.Current.CancellationToken);

    [Fact]
    public void CopiesFilesAndWholeFoldersAndReportsProgress()
    {
        using TempDirectory dir = new();
        string file = dir.File("src/a.txt", "hello");
        dir.File("src/photos/b.png", new string('x', 3000));
        dir.File("src/photos/nested/c.txt", "c");
        string target = dir.Folder("dst");

        TransferProgress progress = new();
        TransferResult result = Run(new TransferJob([file, dir.Combine("src", "photos")], target, TransferKind.Copy), progress);

        Assert.Null(result.Error);
        Assert.Equal([dir.Combine("dst", "a.txt"), dir.Combine("dst", "photos")], result.Placed.Select(p => p.Result));
        Assert.Equal("hello", File.ReadAllText(dir.Combine("dst", "a.txt")));
        Assert.Equal("c", File.ReadAllText(dir.Combine("dst", "photos", "nested", "c.txt")));
        Assert.True(File.Exists(file));
        Assert.Equal(5 + 3000 + 1, progress.TotalBytes);
        Assert.Equal(progress.TotalBytes, progress.BytesDone);
        Assert.Equal(2, progress.ItemsDone);
        Assert.Equal(1.0, progress.Fraction);
        Assert.Empty(Directory.GetFiles(target, "*.part", SearchOption.AllDirectories));
    }

    [Fact]
    public void MovesWithinAVolumeByRenaming()
    {
        using TempDirectory dir = new();
        string file = dir.File("src/a.txt", "hello");
        string folder = dir.Folder("src/sub");
        TransferResult result = Run(new TransferJob([file, folder], dir.Folder("dst"), TransferKind.Move));
        Assert.Null(result.Error);
        Assert.False(File.Exists(file));
        Assert.False(Directory.Exists(folder));
        Assert.True(File.Exists(dir.Combine("dst", "a.txt")));
        Assert.True(Directory.Exists(dir.Combine("dst", "sub")));
    }

    [Fact]
    public void ConflictsKeepBothReplaceOrSkip()
    {
        using TempDirectory dir = new();
        string a = dir.File("src/a.txt", "new");
        string folder = dir.Folder("src/Folder.v2");
        dir.File("dst/a.txt", "old");
        dir.Folder("dst/Folder.v2");
        string dst = dir.Combine("dst");

        Assert.Equal([a, folder], FileTransfer.FindConflicts([a, folder], dst));

        TransferResult kept = Run(new TransferJob([a, folder], dst, TransferKind.Copy) { Conflicts = ConflictChoice.KeepBoth });
        Assert.Equal([dir.Combine("dst", "a (2).txt"), dir.Combine("dst", "Folder.v2 (2)")], kept.Placed.Select(p => p.Result));
        Assert.Equal("old", File.ReadAllText(dir.Combine("dst", "a.txt")));

        TransferResult skipped = Run(new TransferJob([a], dst, TransferKind.Copy) { Conflicts = ConflictChoice.Skip });
        Assert.Empty(skipped.Placed);
        Assert.Equal([a], skipped.Skipped);
        Assert.Equal("old", File.ReadAllText(dir.Combine("dst", "a.txt")));

        TransferResult replaced = Run(new TransferJob([a], dst, TransferKind.Move) { Conflicts = ConflictChoice.Replace });
        Assert.Equal([(a, dir.Combine("dst", "a.txt"))], replaced.Placed);
        Assert.Equal("new", File.ReadAllText(dir.Combine("dst", "a.txt")));
        Assert.False(File.Exists(a));
    }

    [Fact]
    public void PastingIntoTheSameFolderMakesANumberedCopyWithoutAsking()
    {
        using TempDirectory dir = new();
        string a = dir.File("a.txt", "x");
        Assert.Empty(FileTransfer.FindConflicts([a], dir.Path));
        Assert.Equal(dir.Combine("a (2).txt"), Run(new TransferJob([a], dir.Path, TransferKind.Copy)).Placed[0].Result);
        Assert.Equal(dir.Combine("a (3).txt"), Run(new TransferJob([a], dir.Path, TransferKind.Copy)).Placed[0].Result);
        // A move into its own folder does nothing.
        TransferResult moved = Run(new TransferJob([a], dir.Path, TransferKind.Move));
        Assert.Empty(moved.Placed);
        Assert.True(File.Exists(a));
    }

    [Fact]
    public void RefusesToPutAFolderInsideItself()
    {
        using TempDirectory dir = new();
        string folder = dir.Folder("work");
        string inner = dir.Folder("work/inner");
        Assert.True(FileTransfer.IsInsideItself(folder, inner));
        Assert.True(FileTransfer.IsInsideItself(folder, folder));
        Assert.False(FileTransfer.IsInsideItself(inner, dir.Path));
        Assert.False(FileTransfer.IsInsideItself(dir.Combine("work"), dir.Combine("workshop")));
        TransferResult result = Run(new TransferJob([folder], inner, TransferKind.Copy));
        Assert.NotNull(result.Error);
        Assert.False(Directory.Exists(Path.Combine(inner, "work")));
    }

    [Fact]
    public void ACancelledCopyLeavesNoPartialFile()
    {
        using TempDirectory dir = new();
        string big = dir.File("big.bin", new string('x', 3 << 20));
        string dst = dir.Folder("dst");
        using CancellationTokenSource cancel = new();
        cancel.Cancel();
        TransferResult result = FileTransfer.Run(new TransferJob([big], dst, TransferKind.Copy), new TransferProgress(), cancel.Token);
        Assert.True(result.Cancelled);
        Assert.Empty(Directory.GetFileSystemEntries(dst));
    }

    [Fact]
    public void UndoMovesBackTrashesCopiesRenamesBackAndPutsBackFromTheTrash()
    {
        using TempDirectory dir = new();
        string trash = dir.Combine("Trash");
        string a = dir.File("src/a.txt", "a");
        string dst = dir.Folder("dst");

        TransferResult moved = Run(new TransferJob([a], dst, TransferKind.Move));
        Assert.Equal([a], UndoStack.Revert(new UndoOp.Moved(moved.Placed), trash));
        Assert.True(File.Exists(a));
        Assert.False(File.Exists(Path.Combine(dst, "a.txt")));

        TransferResult copied = Run(new TransferJob([a], dst, TransferKind.Copy));
        UndoStack.Revert(new UndoOp.Copied([.. copied.Placed.Select(p => p.Result)]), trash);
        Assert.False(File.Exists(Path.Combine(dst, "a.txt")));
        Assert.True(File.Exists(Path.Combine(trash, "files", "a.txt")));

        string renamed = FileOperations.Rename(a, "b.txt");
        Assert.Equal([a], UndoStack.Revert(new UndoOp.Renamed(a, renamed), trash));

        IReadOnlyList<(string, string?)> trashed = FileOperations.MoveToTrash([a], trash);
        Assert.False(File.Exists(a));
        UndoStack.Revert(new UndoOp.Trashed(trashed), trash);
        Assert.True(File.Exists(a));
        Assert.False(File.Exists(Path.Combine(trash, "info", Path.GetFileName(trashed[0].Item2!) + ".trashinfo")));
    }

    [Fact]
    public void TheUndoStackKeepsTheLastFifty()
    {
        UndoStack stack = new();
        for (int i = 0; i < 60; i++)
        {
            stack.Push(new UndoOp.CreatedFolder($"/f{i}"));
        }
        Assert.Equal(UndoStack.Limit, stack.Count);
        Assert.Equal(new UndoOp.CreatedFolder("/f59"), stack.Pop());
        Assert.Equal("New Folder", stack.Peek!.Name);
    }

    [Fact]
    public void WindowsDetailsViewFormatsDatesAndKilobytes()
    {
        Assert.Equal("12/20/2026 8:41 PM", Formatting.WindowsDate(new DateTime(2026, 12, 20, 20, 41, 0)));
        Assert.Equal("1 KB", Formatting.WindowsSize(151));
        Assert.Equal("14,612 KB", Formatting.WindowsSize(14_962_000));
    }
}
