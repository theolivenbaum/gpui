namespace Gpui.Samples.DiskUsage.Tests;

internal sealed class FakeTrash : ITrash
{
    public List<string> Trashed { get; } = [];
    public bool Fail { get; set; }

    public void MoveToTrash(string path)
    {
        if (Fail)
        {
            throw new IOException("Permission denied");
        }
        Trashed.Add(path);
    }
}

public class ViewTests
{
    private static (TestAppContext Cx, TestWindowHandle<DiskUsageView> Window, DiskUsageView View) Open(string? path, FakeTrash trash,
        ChartKind view = ChartKind.Sunburst, UiStyle style = UiStyle.MacOS, bool dark = false)
    {
        var cx = new TestAppContext(0);
        cx.Update(DiskUsageView.BindKeys);
        TestWindowHandle<DiskUsageView> window = cx.OpenWindow(
            (w, app) =>
            {
                Theme.Override(w, style, dark);
                return Program.Build(w, app, new LaunchOptions(path, View: view), trash);
            }, new Size<Pixels>(1180, 760));
        cx.RunUntilParked();
        window.DrawIfDirty();
        return (cx, window, window.RootView.Read(cx.App));
    }

    private static void Settle(TestAppContext cx, TestWindowHandle<DiskUsageView> window)
    {
        cx.RunUntilParked();
        window.DrawIfDirty();
    }

    [Fact]
    public void ScansTheFolderOnTheBackgroundAndShowsItInTheListAndChart()
    {
        using TempTree tree = TempTree.Sample();
        (TestAppContext cx, TestWindowHandle<DiskUsageView> window, DiskUsageView view) = Open(tree.Root, new FakeTrash());
        Assert.Equal(ScanState.Done, view.State);
        Assert.NotNull(view.Root);
        Assert.Same(view.Root, view.Zoom);
        Assert.Equal(9_968_610, view.Root!.Size);
        Assert.Equal(7, view.List.Rows.Count);
        Assert.Equal(tree.Root, view.PathField.Read(cx.App).Content);
        Assert.StartsWith("26 items in", view.Status, StringComparison.Ordinal);
        Assert.NotEmpty(view.Sunburst.Layout.Segments);
        Assert.True(window.Scene.Paths.Count >= view.Sunburst.Layout.Segments.Count);
        Assert.Equal(1, view.Sunburst.BuildCount);

        // Redrawing (e.g. on hover) reuses the cached geometry.
        Point<Pixels> overMedia = PointOn(view, view.Root.Children[0]);
        window.SimulateMouseMove(overMedia);
        Settle(cx, window);
        Assert.Same(view.Root.Children[0], view.Hovered);
        window.Refresh();
        window.DrawIfDirty();
        Assert.Equal(1, view.Sunburst.BuildCount);
    }

    private static Point<Pixels> PointOn(DiskUsageView view, FileNode node)
    {
        SunburstLayout layout = view.Sunburst.Layout;
        SunburstSegment s = layout.Segments[layout.IndexOf(node)];
        return layout.PointAt(s.Mid, (s.Inner + s.Outer) / 2);
    }

    [Fact]
    public void ClickingTheSunburstSelectsAndZoomsAndTheCenterGoesBack()
    {
        using TempTree tree = TempTree.Sample();
        (TestAppContext cx, TestWindowHandle<DiskUsageView> window, DiskUsageView view) = Open(tree.Root, new FakeTrash());
        FileNode media = view.Root!.Children[0];
        window.SimulateClick(PointOn(view, media));
        Settle(cx, window);
        Assert.Same(media, view.Selected);
        Assert.Same(media, view.Zoom);
        Assert.Same(media, view.Sunburst.Layout.Root);
        // The list revealed and selected it too.
        Assert.True(view.List.IndexOf(media) > 0);

        // Clicking a file selects without zooming.
        FileNode movie = media.Children[0];
        window.SimulateClick(PointOn(view, movie));
        Settle(cx, window);
        Assert.Same(movie, view.Selected);
        Assert.Same(media, view.Zoom);
        Assert.True(view.List.IsExpanded(media));

        // The center hole zooms out one level.
        window.SimulateClick(view.Sunburst.Layout.Center);
        Settle(cx, window);
        Assert.Same(view.Root, view.Zoom);
    }

    [Fact]
    public void SelectingInTheListHighlightsInTheTreemapAndKeysMoveTheSelection()
    {
        using TempTree tree = TempTree.Sample();
        (TestAppContext cx, TestWindowHandle<DiskUsageView> window, DiskUsageView view) = Open(tree.Root, new FakeTrash(), ChartKind.Treemap);
        Assert.Equal(1, view.Treemap.BuildCount);
        FileNode docs = view.Root!.Children[1];

        // Rows are 26 px tall below the 46 px toolbar, the 28 px header and 4 px of padding: row 2 is "Docs".
        window.SimulateClick(new Point<Pixels>(Px(200), Px(46 + 28 + 4 + (2 * DiskUsageView.RowHeight) + 10)));
        Settle(cx, window);
        Assert.Same(docs, view.Selected);
        Assert.True(view.Treemap.Layout.IndexOf(docs) >= 0);

        window.SimulateKeystrokes("down");
        Assert.Same(view.Root.Children[2], view.Selected);
        window.SimulateKeystrokes("right");
        Assert.True(view.List.IsExpanded(view.Root.Children[2]));
        window.SimulateKeystrokes("up up");
        Assert.Same(view.Root.Children[0], view.Selected);
        window.SimulateKeystrokes("enter");
        Assert.Same(view.Root.Children[0], view.Zoom);

        // Clicking a treemap cell selects the file under the pointer; double-clicking zooms to its folder.
        Settle(cx, window);
        TreemapCell clip = view.Treemap.Layout.Cells.First(c => c.Node.Name == "clip.mp4");
        Point<Pixels> center = clip.Bounds.Center;
        window.SimulateClick(center);
        Settle(cx, window);
        Assert.Same(clip.Node, view.Selected);
        window.SimulateKeystrokes("secondary-up");
        Assert.Same(view.Root, view.Zoom);
    }

    [Fact]
    public void MovingToTheTrashAsksFirstThenUpdatesTheTree()
    {
        using TempTree tree = TempTree.Sample();
        var trash = new FakeTrash();
        (TestAppContext cx, TestWindowHandle<DiskUsageView> window, DiskUsageView view) = Open(tree.Root, trash);
        FileNode media = view.Root!.Children[0];
        FileNode movie = media.Children[0];
        window.RootView.Update(cx.App, (v, c) => v.Select(movie, c));
        Settle(cx, window);

        window.SimulateKeystrokes("delete");
        Assert.Same(movie, view.PendingTrash);
        Settle(cx, window);
        window.SimulateKeystrokes("escape");
        Assert.Null(view.PendingTrash);
        Assert.Empty(trash.Trashed);

        window.SimulateKeystrokes("secondary-backspace");
        Assert.Same(movie, view.PendingTrash);
        Settle(cx, window);
        window.SimulateKeystrokes("enter");
        Settle(cx, window);
        Assert.Equal([Path.Combine(tree.Root, "Media", "movie.mp4")], trash.Trashed);
        Assert.Equal(3_500_000, media.Size);
        Assert.Equal(3_968_610, view.Root.Size);
        Assert.Same(media, view.Selected);
        Assert.Equal(2_000_000, view.Extensions.All.Single(e => e.Extension == ".mp4").Bytes);
        Assert.Contains("freed", view.Status, StringComparison.Ordinal);

        // A failure leaves the tree alone and says why.
        trash.Fail = true;
        window.RootView.Update(cx.App, (v, c) => v.Select(media.Children[0], c));
        window.SimulateKeystrokes("delete enter");
        Settle(cx, window);
        Assert.Equal(3_500_000, media.Size);
        Assert.Contains("Permission denied", view.Error, StringComparison.Ordinal);

        // The scan root itself can't be trashed.
        window.RootView.Update(cx.App, (v, c) => v.Select(v.Root, c));
        window.SimulateKeystrokes("delete");
        Assert.Null(view.PendingTrash);
    }

    [Fact]
    public void RevealAndOpenUseTheSystemFileManager()
    {
        using TempTree tree = TempTree.Sample();
        (TestAppContext cx, TestWindowHandle<DiskUsageView> window, DiskUsageView view) = Open(tree.Root, new FakeTrash());
        FileNode docs = view.Root!.Children[1];
        window.RootView.Update(cx.App, (v, c) => v.Select(docs, c));
        window.SimulateKeystrokes("secondary-shift-r");
        Assert.Equal([docs.FullPath], cx.Platform.RevealedPaths);
        window.SimulateKeystrokes("secondary-down");
        Assert.Equal([docs.FullPath], cx.Platform.OpenedPaths);
    }

    [Fact]
    public void TypingAPathAndPressingReturnScansIt()
    {
        using TempTree tree = TempTree.Sample();
        (TestAppContext cx, TestWindowHandle<DiskUsageView> window, DiskUsageView view) = Open(null, new FakeTrash());
        Assert.Equal(ScanState.Idle, view.State);
        Assert.Null(view.Root);

        window.Window.Focus(view.PathField.Read(cx.App).FocusHandle);
        window.SimulateKeystrokes("secondary-a backspace");
        window.SimulateInput(Path.Combine(tree.Root, "Media"));
        window.SimulateKeystrokes("enter");
        Settle(cx, window);
        Assert.Equal(ScanState.Done, view.State);
        Assert.Equal("Media", view.Root!.Name);
        Assert.Equal(9_500_000, view.Root.Size);

        // A path that isn't a folder fails with a message.
        window.RootView.Update(cx.App, (v, c) => v.StartScan(Path.Combine(tree.Root, "nope"), c));
        Settle(cx, window);
        Assert.Equal(ScanState.Failed, view.State);
        Assert.Contains("is not a folder", view.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void CancellingAScanKeepsThePreviousResults()
    {
        using TempTree tree = TempTree.Sample();
        (TestAppContext cx, TestWindowHandle<DiskUsageView> window, DiskUsageView view) = Open(tree.Root, new FakeTrash());
        FileNode previous = view.Root!;
        window.RootView.Update(cx.App, (v, c) => v.StartScan(Path.Combine(tree.Root, "Media"), c));
        Assert.Equal(ScanState.Scanning, view.State);
        window.SimulateKeystrokes("escape");
        Settle(cx, window);
        Assert.Equal(ScanState.Done, view.State);
        Assert.Same(previous, view.Root);
        Assert.Contains("cancelled", view.Status, StringComparison.Ordinal);
    }

    [Fact]
    public void ProgressIsPolledWhileScanning()
    {
        using TempTree tree = TempTree.Sample();
        (TestAppContext cx, TestWindowHandle<DiskUsageView> window, DiskUsageView view) = Open(null, new FakeTrash());
        window.RootView.Update(cx.App, (v, c) => v.StartScan(tree.Root, c));
        window.DrawIfDirty(); // the scanning panel
        Assert.Equal(ScanState.Scanning, view.State);
        Assert.Equal(0, view.Progress.Files);
        cx.RunUntilParked();
        Assert.Equal(ScanState.Done, view.State);
        Assert.Equal(20, view.Progress.Files);
        Assert.Equal(9_968_610, view.Progress.Bytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WorksInTheWindows11Style(bool dark)
    {
        using TempTree tree = TempTree.Sample();
        var trash = new FakeTrash();
        (TestAppContext cx, TestWindowHandle<DiskUsageView> window, DiskUsageView view) = Open(tree.Root, trash, ChartKind.Treemap, UiStyle.Windows11, dark);
        Theme theme = Theme.For(window.Window);
        Assert.True(theme.IsWindows);
        Assert.Equal(ScanState.Done, view.State);

        // The caption row carries the caption buttons at the right; the command bar sits below it.
        Assert.Equal(WindowControlArea.Close, window.Window.WindowControlAreaAt(new Point<Pixels>(Px(1180 - 23), Px(16))));
        Assert.Equal(WindowControlArea.Min, window.Window.WindowControlAreaAt(new Point<Pixels>(Px(1180 - 92 - 23), Px(16))));

        // Rows are 32 px below the 32 px caption row, the 48 px command bar, the 1 px layer edge, the 28 px header and 4 px padding.
        float top = 32 + 48 + 1 + 28 + 4;
        window.SimulateClick(new Point<Pixels>(Px(200), Px(top + (2 * DiskUsageView.RowHeightFor(theme)) + 12)));
        Assert.Same(view.Root!.Children[1], view.Selected);

        // The themed sheet confirms with Return.
        window.SimulateKeystrokes("delete");
        Assert.NotNull(view.PendingTrash);
        window.DrawIfDirty();
        window.SimulateKeystrokes("enter");
        cx.RunUntilParked();
        window.DrawIfDirty();
        Assert.Single(trash.Trashed);
        Assert.Null(view.PendingTrash);
    }
}
