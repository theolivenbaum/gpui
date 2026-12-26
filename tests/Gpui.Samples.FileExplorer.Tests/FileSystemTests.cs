namespace Gpui.Samples.FileExplorer.Tests;

public class FileOperationsTests
{
    [Fact]
    public void NewFoldersAreNumberedLikeFinder()
    {
        using TempDirectory dir = new();
        Assert.Equal(dir.Combine("untitled folder"), FileOperations.CreateFolder(dir.Path));
        Assert.Equal(dir.Combine("untitled folder 2"), FileOperations.CreateFolder(dir.Path));
        Assert.Equal(dir.Combine("untitled folder 3"), FileOperations.CreateFolder(dir.Path));
        dir.File("notes.txt");
        Assert.Equal("notes 2.txt", FileOperations.UniqueName(dir.Path, "notes.txt"));
    }

    [Fact]
    public void ValidateNameRejectsEmptyReservedAndSlashes()
    {
        Assert.NotNull(FileOperations.ValidateName(""));
        Assert.NotNull(FileOperations.ValidateName("   "));
        Assert.NotNull(FileOperations.ValidateName(".."));
        Assert.NotNull(FileOperations.ValidateName("a/b"));
        Assert.Null(FileOperations.ValidateName(".hidden"));
        Assert.Null(FileOperations.ValidateName("Report (final).pdf"));
    }

    [Fact]
    public void RenameMovesFilesAndFoldersAndRefusesTakenNames()
    {
        using TempDirectory dir = new();
        string file = dir.File("a.txt", "hello");
        dir.File("b.txt");
        string folder = dir.Folder("docs");

        string renamed = FileOperations.Rename(file, "c.txt");
        Assert.Equal(dir.Combine("c.txt"), renamed);
        Assert.Equal("hello", File.ReadAllText(renamed));
        Assert.False(File.Exists(file));

        IOException taken = Assert.Throws<IOException>(() => FileOperations.Rename(renamed, "b.txt"));
        Assert.Contains("already taken", taken.Message, StringComparison.Ordinal);
        Assert.Throws<IOException>(() => FileOperations.Rename(renamed, "x/y"));

        Assert.Equal(dir.Combine("Docs"), FileOperations.Rename(folder, "Docs"));
        Assert.True(Directory.Exists(dir.Combine("Docs")));
        Assert.Throws<FileNotFoundException>(() => FileOperations.Rename(dir.Combine("missing"), "z"));
    }

    [Fact]
    public void MoveToTrashUsesTheFreedesktopLayout()
    {
        using TempDirectory dir = new();
        string trash = dir.Combine("Trash");
        string file = dir.File("work/report.txt", "draft");
        string folder = dir.Folder("work/old stuff");
        dir.File("work/old stuff/inner.txt");

        FileOperations.MoveToTrash([file, folder], trash);
        Assert.False(File.Exists(file));
        Assert.False(Directory.Exists(folder));
        Assert.Equal("draft", File.ReadAllText(Path.Combine(trash, "files", "report.txt")));
        Assert.True(File.Exists(Path.Combine(trash, "files", "old stuff", "inner.txt")));
        string info = File.ReadAllText(Path.Combine(trash, "info", "old stuff.trashinfo"));
        Assert.StartsWith("[Trash Info]\nPath=", info, StringComparison.Ordinal);
        Assert.Contains("old%20stuff", info, StringComparison.Ordinal);
        Assert.Contains("DeletionDate=", info, StringComparison.Ordinal);

        // A second item with the same name gets a unique name in the trash.
        string again = dir.File("work/report.txt", "second");
        FileOperations.MoveToTrash([again], trash);
        Assert.Equal("second", File.ReadAllText(Path.Combine(trash, "files", "report 2.txt")));
        Assert.True(File.Exists(Path.Combine(trash, "info", "report 2.txt.trashinfo")));
    }

    [Fact]
    public void DeleteRemovesFilesAndWholeFolders()
    {
        using TempDirectory dir = new();
        string file = dir.File("a.txt");
        string folder = dir.Folder("tree");
        dir.File("tree/deep/x.txt");
        FileOperations.Delete([file, folder]);
        Assert.False(File.Exists(file));
        Assert.False(Directory.Exists(folder));
    }
}

public class DirectoryLoaderTests
{
    [Fact]
    public void LoadsKindsSizesDatesAndHiddenFlags()
    {
        using TempDirectory dir = new();
        DateTime modified = new(2025, 5, 4, 3, 2, 1);
        dir.File("notes.md", "12345", modified);
        dir.File(".secret", "x");
        dir.Folder("Photos");

        DirectoryListing listing = DirectoryLoader.Load(dir.Path, TestContext.Current.CancellationToken);
        Assert.True(listing.Succeeded);
        Dictionary<string, FileEntry> byName = listing.Entries.ToDictionary(e => e.Name);
        Assert.Equal(3, byName.Count);
        Assert.Equal(5, byName["notes.md"].Size);
        Assert.Equal(modified, byName["notes.md"].Modified);
        Assert.Equal(FileType.Text, byName["notes.md"].Type);
        Assert.True(byName[".secret"].IsHidden);
        Assert.True(byName["Photos"].IsFolder);
        Assert.Equal(0, DirectoryLoader.CountItems(dir.Combine("Photos")));
        Assert.Equal(3, DirectoryLoader.CountItems(dir.Path));
    }

    [Fact]
    public void MissingFolderIsAnErrorNotAnException()
    {
        DirectoryListing listing = DirectoryLoader.Load(Path.Combine(Path.GetTempPath(), "no-such-folder-" + Guid.NewGuid()), TestContext.Current.CancellationToken);
        Assert.False(listing.Succeeded);
        Assert.Empty(listing.Entries);
    }

    [Fact]
    public void TextPreviewReadsTextAndRejectsBinary()
    {
        using TempDirectory dir = new();
        string text = dir.File("a.txt", string.Join('\n', Enumerable.Range(1, 200).Select(i => "line\t" + i)));
        string? preview = TextPreview.Load(text);
        Assert.NotNull(preview);
        string[] lines = preview.Split('\n');
        Assert.Equal(TextPreview.MaxLines, lines.Length);
        Assert.Equal("line    1", lines[0]);

        string binary = dir.Combine("b.bin");
        File.WriteAllBytes(binary, [1, 2, 0, 3]);
        Assert.Null(TextPreview.Load(binary));
    }
}

public class DemoTreeTests
{
    [Fact]
    public void CreatesAHomeWithFavoritesPicturesAndALargeFolder()
    {
        using TempDirectory dir = new();
        DateTime now = new(2026, 12, 22, 12, 0, 0);
        string home = DemoTree.Create(dir.Path, now);
        foreach (string name in new[] { "Desktop", "Documents", "Downloads", "Pictures" })
        {
            Assert.True(Directory.Exists(Path.Combine(home, name)), name);
        }
        Assert.Equal(["Home", "Desktop", "Documents", "Downloads", "Pictures", "Music"], Places.Favorites(home).Select(p => p.Name));
        Assert.Equal(2000, Directory.GetFiles(Path.Combine(home, "Downloads", "Sensor Data")).Length);
        Assert.Equal(now - TimeSpan.FromHours(1), Directory.GetLastWriteTime(Path.Combine(home, "Documents")));

        // The generated pictures are real PNGs the port's decoder reads.
        byte[] png = File.ReadAllBytes(Path.Combine(home, "Documents", "Cover Art.png"));
        Gpui.Imaging.DecodedImage image = Gpui.Imaging.ImageDecoder.Decode(png);
        Assert.Equal(480, image.Width);
        Assert.Equal(320, image.Height);

        // Running it again starts from a fresh tree.
        File.WriteAllText(Path.Combine(home, "Desktop", "stray.txt"), "x");
        DemoTree.Create(dir.Path, now);
        Assert.False(File.Exists(Path.Combine(home, "Desktop", "stray.txt")));
    }
}

public class FolderWatcherTests
{
    [Fact]
    public async Task SignalsWhenTheFolderChanges()
    {
        using TempDirectory dir = new();
        using FolderWatcher watcher = new(dir.Path);
        Assert.True(watcher.IsWatching);
        dir.File("new.txt", "x");
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        Assert.True(await watcher.Changes.WaitToReadAsync(timeout.Token));
        Assert.True(watcher.Changes.TryRead(out _));
        watcher.Dispose();
        Assert.False(await watcher.Changes.WaitToReadAsync(timeout.Token));
    }
}
