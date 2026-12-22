namespace Gpui.Samples.DiskUsage.Tests;

public class ScannerTests
{
    [Fact]
    public void TotalsItemsAndOrderMatchTheTreeWithoutFollowingSymlinks()
    {
        using TempTree tree = TempTree.Sample();
        var progress = new ScanProgress();
        ScanResult result = Scanner.Scan(tree.Root, progress, TestContext.Current.CancellationToken);
        FileNode root = result.Root;

        Assert.Equal(9_968_610, root.Size);
        Assert.Equal(26, root.Items);
        Assert.Equal(tree.Root, root.FullPath);
        Assert.Equal(["Media", "Docs", "Code", "readme", "Empty", "loop"], root.Children.Select(c => c.Name));

        // The link back to the root is a leaf: not followed, no cycle, no size.
        FileNode loop = root.Children.Single(c => c.Name == "loop");
        Assert.Equal(NodeKind.Symlink, loop.Kind);
        Assert.False(loop.HasChildren);

        FileNode media = root.Children[0];
        Assert.Equal(9_500_000, media.Size);
        Assert.Equal(5, media.Items);
        Assert.Equal(Path.Combine(tree.Root, "Media", "Photos", "a.jpg"), media.Children.Single(c => c.Name == "Photos").Children[0].FullPath);

        ScanSnapshot snapshot = progress.Snapshot();
        Assert.Equal(root.Size, snapshot.Bytes);
        Assert.Equal(20, snapshot.Files); // 19 files and the link
        Assert.Equal(7, snapshot.Directories); // the root, Media, Photos, Docs, Code, src and Empty
    }

    [Fact]
    public void ConcurrentScansOnTheBackgroundExecutorMatchSequentialOnes()
    {
        using var tree = new TempTree();
        DemoTree.Create(tree.Root, DateTime.UtcNow);
        ScanResult sequential = Scanner.Scan(tree.Root, new ScanProgress(), TestContext.Current.CancellationToken);
        var cx = new TestAppContext(7);
        var progress = new ScanProgress();
        ScanResult concurrent = cx.RunUntil(cx.Executor.Spawn(() => Scanner.ScanAsync(tree.Root, progress, cx.Executor)));
        Assert.Equal(sequential.Root.Size, concurrent.Root.Size);
        Assert.Equal(sequential.Root.Items, concurrent.Root.Items);
        Assert.Equal(Flatten(sequential.Root), Flatten(concurrent.Root));
        Assert.Equal(sequential.Extensions.All, concurrent.Extensions.All);
        Assert.Equal(concurrent.Root.Size, progress.Snapshot().Bytes);

        static List<string> Flatten(FileNode node) =>
            [$"{node.FullPath} {node.Size} {node.Items}", .. node.Children.SelectMany(Flatten)];
    }

    [Fact]
    public void ExtensionTotalsAreSortedAndColorTheLargest()
    {
        using TempTree tree = TempTree.Sample();
        ExtensionStats stats = Scanner.Scan(tree.Root, new ScanProgress(), TestContext.Current.CancellationToken).Extensions;
        Assert.Equal([".mp4", ".jpg", ".pdf", ".txt", ".cs", ""], stats.All.Select(e => e.Extension));
        Assert.Equal(new ExtensionTotal(".mp4", 8_000_000, 2), stats.All[0]);
        Assert.Equal(12, stats.All.Single(e => e.Extension == ".cs").Files);
        Assert.Equal(0, stats.ColorIndex(".mp4"));
        Assert.Equal(-1, stats.ColorIndex(".unknown"));
        Assert.Equal("No extension", stats.All[^1].Label);
    }

    [Fact]
    public void UnreadableFoldersAreReportedAndTheScanGoesOn()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || Environment.UserName == "root", "root (and Windows ACLs) can read mode-000 folders.");
        using TempTree tree = TempTree.Sample();
        string blocked = tree.Dir("Blocked");
        tree.File("Blocked/secret.bin", 1000);
        File.SetUnixFileMode(blocked, UnixFileMode.None);
        try
        {
            ScanResult result = Scanner.Scan(tree.Root, new ScanProgress(), TestContext.Current.CancellationToken);
            Assert.True(result.Root.Children.Single(c => c.Name == "Blocked").Unreadable);
            Assert.Equal(1, result.Errors);
            Assert.Equal(9_968_610, result.Root.Size);
        }
        finally
        {
            File.SetUnixFileMode(blocked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public void MissingFoldersAndCancellationAreErrors()
    {
        Assert.Throws<DirectoryNotFoundException>(() => Scanner.Scan("/does-not-exist-gpui-disk-usage", new ScanProgress(), TestContext.Current.CancellationToken));
        using TempTree tree = TempTree.Sample();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => Scanner.Scan(tree.Root, new ScanProgress(), cancelled.Token));
    }

    [Fact]
    public void DemoTreeIsRealisticAndScansQuickly()
    {
        using var tree = new TempTree();
        DemoTree.Create(tree.Root, DateTime.UtcNow);
        ScanResult result = Scanner.Scan(tree.Root, new ScanProgress(), TestContext.Current.CancellationToken);
        Assert.True(result.Root.Items > 1000);
        Assert.True(result.Root.Size > 50_000_000_000L);
        Assert.Equal("Virtual Machines", result.Root.Children[0].Name);
        Assert.True(result.Extensions.All.Count > ExtensionStats.ColoredCount);
    }
}

public class FormatTests
{
    [Theory]
    [InlineData(0, "0 bytes")]
    [InlineData(1, "1 byte")]
    [InlineData(999, "999 bytes")]
    [InlineData(1000, "1.0 kB")]
    [InlineData(1_499_000, "1.5 MB")]
    [InlineData(999_960, "1.0 MB")]
    [InlineData(123_400_000, "123 MB")]
    [InlineData(83_000_000_000, "83.0 GB")]
    [InlineData(2_500_000_000_000, "2.5 TB")]
    public void SizesUseDecimalUnits(long bytes, string expected) => Assert.Equal(expected, Format.Size(bytes));

    [Fact]
    public void PercentagesAndDates()
    {
        Assert.Equal("43%", Format.Percent(0.431));
        Assert.Equal("2.9%", Format.Percent(0.029));
        Assert.Equal("<0.1%", Format.Percent(0.0001));
        Assert.Equal("0%", Format.Percent(0));
        var now = new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Local).ToUniversalTime();
        Assert.Equal("Today", Format.Date(now.AddHours(-1), now));
        Assert.Equal("Yesterday", Format.Date(now.AddDays(-1), now));
        Assert.Equal("3 Mar 2025", Format.Date(new DateTime(2025, 3, 3, 12, 0, 0, DateTimeKind.Local).ToUniversalTime(), now));
        Assert.Equal("—", Format.Date(default, now));
    }

    [Fact]
    public void ExtensionsIgnoreDotfiles()
    {
        Assert.Equal(".mp4", FileNode.ExtensionOf("Movie.MP4"));
        Assert.Equal(".gz", FileNode.ExtensionOf("a.tar.gz"));
        Assert.Equal("", FileNode.ExtensionOf(".bashrc"));
        Assert.Equal("", FileNode.ExtensionOf("Makefile"));
        Assert.Equal("", FileNode.ExtensionOf("trailing."));
    }
}

public class TreeModelTests
{
    private static FileNode Scan(TempTree tree) => Scanner.Scan(tree.Root, new ScanProgress(), TestContext.Current.CancellationToken).Root;

    [Fact]
    public void RowsFollowExpansionAndSortOrder()
    {
        using TempTree tree = TempTree.Sample();
        FileNode root = Scan(tree);
        var list = new TreeListModel { Root = root };
        Assert.Equal(["", "Media", "Docs", "Code", "readme", "Empty", "loop"], list.Rows.Select(r => r.Depth == 0 ? "" : r.Node.Name));

        list.SortBy(SortColumn.Name);
        Assert.Equal(SortDirection.Ascending, list.SortDirection);
        Assert.Equal(["Code", "Docs", "Empty", "loop", "Media", "readme"], list.Rows.Skip(1).Select(r => r.Node.Name));
        list.SortBy(SortColumn.Name);
        Assert.Equal(SortDirection.Descending, list.SortDirection);
        Assert.Equal("readme", list.Rows[1].Node.Name);

        list.SortBy(SortColumn.Items);
        Assert.Equal("Code", list.Rows[1].Node.Name);

        FileNode media = root.Children[0];
        list.SortBy(SortColumn.Size);
        list.Toggle(media);
        Assert.Equal(["Media", "movie.mp4", "clip.mp4", "Photos", "Docs"], list.Rows.Skip(1).Take(5).Select(r => r.Node.Name));
        Assert.Equal(2, list.Rows[2].Depth);
        list.Toggle(media);
        Assert.Equal(7, list.Rows.Count);
    }

    [Fact]
    public void RevealExpandsAncestors()
    {
        using TempTree tree = TempTree.Sample();
        FileNode root = Scan(tree);
        var list = new TreeListModel { Root = root };
        FileNode photo = root.Children[0].Children.Single(c => c.Name == "Photos").Children[1];
        Assert.Equal(-1, list.IndexOf(photo));
        list.Reveal(photo);
        int index = list.IndexOf(photo);
        Assert.True(index > 0);
        Assert.Same(photo, list.Rows[index].Node);
        Assert.Equal(3, list.Rows[index].Depth);
    }

    [Fact]
    public void DetachingSubtractsFromEveryAncestorAndKeepsLargestFirst()
    {
        using TempTree tree = TempTree.Sample();
        FileNode root = Scan(tree);
        FileNode media = root.Children[0];
        FileNode movie = media.Children[0];
        Assert.Equal("movie.mp4", movie.Name);
        Assert.True(movie.Detach());
        Assert.Equal(3_500_000, media.Size);
        Assert.Equal(4, media.Items);
        Assert.Equal(3_968_610, root.Size);
        Assert.Equal(25, root.Items);
        Assert.DoesNotContain(movie, media.Children);
        Assert.Null(movie.Parent);
        Assert.False(root.Detach());

        // Media shrank below nothing else here, but removing more of it re-sorts the root's children.
        foreach (FileNode child in media.Children.ToArray())
        {
            child.Detach();
        }
        Assert.Equal(0, media.Size);
        Assert.Equal(["Docs", "Code", "readme", "Empty", "Media", "loop"], root.Children.Select(c => c.Name));
        Assert.Equal(ExtensionStats.From(root).All.Select(e => e.Extension), [".pdf", ".txt", ".cs", ""]);
    }
}

public class TrashTests
{
    [Fact]
    public void FreedesktopTrashMovesItemsAndRecordsWhereTheyCameFrom()
    {
        using TempTree tree = TempTree.Sample();
        string trashDir = Path.Combine(tree.Root, ".trash-test");
        var trash = new FreedesktopTrash(trashDir);

        string pdf = Path.Combine(tree.Root, "Docs", "report.pdf");
        trash.MoveToTrash(pdf);
        Assert.False(File.Exists(pdf));
        Assert.True(File.Exists(Path.Combine(trashDir, "files", "report.pdf")));
        string info = File.ReadAllText(Path.Combine(trashDir, "info", "report.pdf.trashinfo"));
        Assert.StartsWith("[Trash Info]\nPath=" + FreedesktopTrash.EscapePath(pdf) + "\nDeletionDate=", info, StringComparison.Ordinal);

        // A second item with the same name gets a fresh one.
        tree.File("Other/report.pdf", 5);
        trash.MoveToTrash(Path.Combine(tree.Root, "Other", "report.pdf"));
        Assert.True(File.Exists(Path.Combine(trashDir, "files", "report 2.pdf")));

        // Folders move whole.
        trash.MoveToTrash(Path.Combine(tree.Root, "Media"));
        Assert.False(Directory.Exists(Path.Combine(tree.Root, "Media")));
        Assert.True(File.Exists(Path.Combine(trashDir, "files", "Media", "Photos", "a.jpg")));

        Assert.ThrowsAny<IOException>(() => trash.MoveToTrash(Path.Combine(tree.Root, "missing")));
        Assert.False(File.Exists(Path.Combine(trashDir, "info", "missing.trashinfo")));
    }

    [Fact]
    public void TrashInfoPathsArePercentEncoded() =>
        Assert.Equal("/home/u/My%20Files/caf%C3%A9%25.txt", FreedesktopTrash.EscapePath("/home/u/My Files/café%.txt"));
}
