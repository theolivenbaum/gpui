namespace Gpui.Samples.FileExplorer.Tests;

/// <summary>Drives the browser window on the test platform: keyboard, mouse, file operations, search, views.</summary>
public sealed class ExplorerViewTests : IDisposable
{
    private const float Width = 1180;
    private const float Height = 720;
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    private string Root => _dir.Combine("home");

    private (TestAppContext Cx, TestWindowHandle<ExplorerView> Window) Open(ExplorerOptions? options = null)
    {
        _dir.Folder("home/Documents/Projects");
        _dir.Folder("home/Desktop");
        _dir.File("home/Documents/Projects/plan.md", "# Plan\n\nShip it.");
        _dir.File("home/Documents/notes.md", "# Notes\nfirst line");
        _dir.File("home/Documents/budget.csv", "a,b\n1,2");
        _dir.File("home/Documents/photo.png", "not really a png");
        _dir.File("home/Documents/.hidden", "secret");

        var cx = new TestAppContext(0);
        cx.Update(app =>
        {
            app.SetAssetSource(new EmbeddedResourceAssetSource(typeof(ExplorerView).Assembly));
            ExplorerKeys.Bind(app);
        });
        ExplorerOptions opts = options ?? new ExplorerOptions
        {
            Home = Root,
            StartPath = Path.Combine(Root, "Documents"),
            WatchFileSystem = false,
            TrashDirectory = _dir.Combine("Trash"),
            Locations = [new Place("Disk", Path.GetPathRoot(Root)!, Icons.Drive)],
        };
        TestWindowHandle<ExplorerView> window = cx.OpenWindow((w, app) => ExplorerView.Build(w, app, opts), new Size<Pixels>(Width, Height));
        Settle(cx, window);
        return (cx, window);
    }

    private static void Settle(TestAppContext cx, TestWindowHandle<ExplorerView> window)
    {
        cx.RunUntilParked();
        window.DrawIfDirty();
        cx.RunUntilParked();
        window.DrawIfDirty();
    }

    private static ExplorerView View(TestAppContext cx, TestWindowHandle<ExplorerView> window) => window.RootView.Read(cx.App);

    private static string[] Names(ExplorerView view) => [.. view.Folder.Visible.Select(e => e.Name)];

    private static string[] SelectedNames(ExplorerView view) => [.. view.Folder.SelectedEntries.Select(e => e.Name)];

    /// <summary>The middle of list row <paramref name="index"/> (titlebar, column header, list padding, rows).</summary>
    private static Point<Pixels> RowPoint(int index) =>
        new(Px(Theme.SidebarWidth + 120), Px(Theme.TitlebarHeight + ExplorerView.HeaderHeight + 4 + (index * ExplorerView.RowHeight) + (ExplorerView.RowHeight / 2)));

    [Fact]
    public void LoadsTheStartFolderSortedWithFoldersFirstAndHiddenItemsHidden()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        ExplorerView view = View(cx, window);
        Assert.False(view.IsLoading);
        Assert.Equal(["Projects", "budget.csv", "notes.md", "photo.png"], Names(view));
        Assert.Equal(["Home", "Desktop", "Documents"], view.Favorites.Select(p => p.Name));
        Assert.Equal(["Home", "Documents"], view.BreadcrumbSegments().Select(s => s.Name));
        Assert.StartsWith("4 items", view.StatusText(), StringComparison.Ordinal);
        Assert.True(window.Scene.MonochromeSprites.Count > 0 || window.Scene.Quads.Count > 0);
    }

    [Fact]
    public void ArrowKeysSelectAndEnterOpensAFolderThenBackReturnsWithItSelected()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        window.SimulateKeystrokes("down");
        Assert.Equal(["Projects"], SelectedNames(View(cx, window)));
        window.SimulateKeystrokes("secondary-down");
        Settle(cx, window);
        Assert.Equal(Path.Combine(Root, "Documents", "Projects"), View(cx, window).CurrentPath);
        Assert.Equal(["plan.md"], Names(View(cx, window)));

        window.SimulateKeystrokes("secondary-[");
        Settle(cx, window);
        Assert.Equal(Path.Combine(Root, "Documents"), View(cx, window).CurrentPath);
        Assert.Equal(["Projects"], SelectedNames(View(cx, window)));

        window.SimulateKeystrokes("secondary-]");
        Settle(cx, window);
        Assert.EndsWith("Projects", View(cx, window).CurrentPath, StringComparison.Ordinal);

        window.SimulateKeystrokes("secondary-up");
        Settle(cx, window);
        Assert.Equal(Path.Combine(Root, "Documents"), View(cx, window).CurrentPath);
        Assert.Equal(["Projects"], SelectedNames(View(cx, window)));
    }

    [Fact]
    public void ClicksSelectCommandClickTogglesShiftClickExtendsDoubleClickOpens()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        window.SimulateClick(RowPoint(1));
        window.DrawIfDirty();
        Assert.Equal(["budget.csv"], SelectedNames(View(cx, window)));
        window.SimulateClick(RowPoint(3), ModifiersExtensions.Secondary);
        window.DrawIfDirty();
        Assert.Equal(["budget.csv", "photo.png"], SelectedNames(View(cx, window)));
        window.SimulateClick(RowPoint(2), Modifiers.Shift);
        window.DrawIfDirty();
        Assert.Equal(["notes.md", "photo.png"], SelectedNames(View(cx, window)));
        Assert.StartsWith("4 items, 2 selected", View(cx, window).StatusText(), StringComparison.Ordinal);

        // A click below the rows clears the selection.
        window.SimulateClick(RowPoint(10));
        window.DrawIfDirty();
        Assert.Empty(SelectedNames(View(cx, window)));

        window.Visual.SimulateEvent(new MouseDownEvent(MouseButton.Left, RowPoint(0), Modifiers.None, ClickCount: 2));
        window.Visual.SimulateEvent(new MouseUpEvent(MouseButton.Left, RowPoint(0), Modifiers.None, ClickCount: 2));
        Settle(cx, window);
        Assert.EndsWith("Projects", View(cx, window).CurrentPath, StringComparison.Ordinal);
    }

    [Fact]
    public void NewFolderStartsAnInlineRenameThatEnterCommits()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        window.SimulateKeystrokes("secondary-shift-n");
        Settle(cx, window);
        string created = Path.Combine(Root, "Documents", "untitled folder");
        Assert.True(Directory.Exists(created));
        ExplorerView view = View(cx, window);
        Assert.Equal(created, view.RenamingPath);
        Assert.True(view.RenameField.Read(cx.App).FocusHandle.IsFocused(window.Window));
        Assert.Equal(new Range(0, "untitled folder".Length), view.RenameField.Read(cx.App).SelectedRange);

        window.SimulateInput("Reports");
        window.SimulateKeystrokes("enter");
        Settle(cx, window);
        Assert.False(Directory.Exists(created));
        Assert.True(Directory.Exists(Path.Combine(Root, "Documents", "Reports")));
        Assert.Null(View(cx, window).RenamingPath);
        Assert.Equal(["Reports"], SelectedNames(View(cx, window)));
        Assert.True(View(cx, window).ListFocus.IsFocused(window.Window));
    }

    [Fact]
    public void F2RenamesSelectingTheNameWithoutItsExtensionAndEscapeCancels()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        window.SimulateClick(RowPoint(2));
        window.SimulateKeystrokes("f2");
        window.DrawIfDirty();
        TextField field = View(cx, window).RenameField.Read(cx.App);
        Assert.Equal("notes.md", field.Content);
        Assert.Equal(new Range(0, 5), field.SelectedRange);
        window.SimulateInput("journal");
        window.SimulateKeystrokes("escape");
        Settle(cx, window);
        Assert.Null(View(cx, window).RenamingPath);
        Assert.True(File.Exists(Path.Combine(Root, "Documents", "notes.md")));

        window.SimulateKeystrokes("f2");
        window.SimulateInput("journal");
        window.SimulateKeystrokes("enter");
        Settle(cx, window);
        Assert.True(File.Exists(Path.Combine(Root, "Documents", "journal.md")));
        Assert.Equal(["journal.md"], SelectedNames(View(cx, window)));
    }

    [Fact]
    public void RenamingToATakenNameShowsAnErrorSheet()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        window.SimulateClick(RowPoint(2));
        window.SimulateKeystrokes("f2 secondary-a");
        window.SimulateInput("budget.csv");
        window.SimulateKeystrokes("enter");
        Settle(cx, window);
        ExplorerView view = View(cx, window);
        Assert.NotNull(view.ActiveSheet);
        Assert.Contains("already taken", view.ActiveSheet.Message, StringComparison.Ordinal);
        window.SimulateKeystrokes("enter");
        window.DrawIfDirty();
        Assert.Null(View(cx, window).ActiveSheet);
        Assert.True(File.Exists(Path.Combine(Root, "Documents", "notes.md")));
    }

    [Fact]
    public void DeleteKeyMovesTheSelectionToTheTrash()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        window.SimulateClick(RowPoint(1));
        window.SimulateClick(RowPoint(2), Modifiers.Shift);
        window.SimulateKeystrokes("delete");
        Settle(cx, window);
        Assert.False(File.Exists(Path.Combine(Root, "Documents", "budget.csv")));
        Assert.True(File.Exists(_dir.Combine("Trash", "files", "notes.md")));
        Assert.Equal(["Projects", "photo.png"], Names(View(cx, window)));
        Assert.Empty(SelectedNames(View(cx, window)));
    }

    [Fact]
    public void ShiftDeleteAsksFirstAndDeletesOnConfirm()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        window.SimulateClick(RowPoint(3));
        window.SimulateKeystrokes("shift-delete");
        window.DrawIfDirty();
        Assert.NotNull(View(cx, window).ActiveSheet);
        Assert.True(View(cx, window).DialogFocus.IsFocused(window.Window));

        // Escape cancels and keeps the file.
        window.SimulateKeystrokes("escape");
        window.DrawIfDirty();
        Assert.Null(View(cx, window).ActiveSheet);
        Assert.True(File.Exists(Path.Combine(Root, "Documents", "photo.png")));

        window.SimulateKeystrokes("shift-delete");
        window.DrawIfDirty();
        window.SimulateKeystrokes("enter");
        Settle(cx, window);
        Assert.False(File.Exists(Path.Combine(Root, "Documents", "photo.png")));
        Assert.False(Directory.Exists(_dir.Combine("Trash")));
        Assert.Equal(3, View(cx, window).Folder.Visible.Count);
    }

    [Fact]
    public void SearchFiltersTheFolderAndEscapeClearsIt()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        window.SimulateKeystrokes("secondary-f");
        window.DrawIfDirty();
        Assert.True(View(cx, window).Search.Read(cx.App).FocusHandle.IsFocused(window.Window));
        window.SimulateInput("OT");
        window.DrawIfDirty();
        Assert.Equal(["notes.md", "photo.png"], Names(View(cx, window)));

        // Enter selects the first match and moves to the list.
        window.SimulateKeystrokes("enter");
        window.DrawIfDirty();
        Assert.Equal(["notes.md"], SelectedNames(View(cx, window)));
        Assert.True(View(cx, window).ListFocus.IsFocused(window.Window));

        window.SimulateKeystrokes("secondary-f escape");
        window.DrawIfDirty();
        Assert.Equal(4, View(cx, window).Folder.Visible.Count);
        Assert.Equal("", View(cx, window).Search.Read(cx.App).Content);
    }

    [Fact]
    public void ClickingAColumnHeaderSortsByIt()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        // The "Size" header sits left of the 140 px Kind column, right of Date Modified.
        float contentRight = Width - ExplorerView.PreviewWidth - 16;
        Point<Pixels> size = new(Px(contentRight - 140 - 30), Px(Theme.TitlebarHeight + (ExplorerView.HeaderHeight / 2)));
        window.SimulateClick(size);
        window.DrawIfDirty();
        Assert.Equal(new SortSpec(SortColumn.Size, SortDirection.Descending), View(cx, window).Folder.Sort);
        Assert.Equal(["Projects", "notes.md", "photo.png", "budget.csv"], Names(View(cx, window)));
        window.SimulateClick(size);
        window.DrawIfDirty();
        Assert.Equal(SortDirection.Ascending, View(cx, window).Folder.Sort.Direction);
    }

    [Fact]
    public void CopyPathPutsTheSelectedPathsOnTheClipboard()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        window.SimulateClick(RowPoint(1));
        window.SimulateClick(RowPoint(2), ModifiersExtensions.Secondary);
        window.SimulateKeystrokes("secondary-alt-c");
        Assert.Equal(Path.Combine(Root, "Documents", "budget.csv") + "\n" + Path.Combine(Root, "Documents", "notes.md"), cx.App.ReadFromClipboard()?.Text);
        Assert.Equal("Copied 2 paths", View(cx, window).StatusMessage);
        cx.AdvanceClock(TimeSpan.FromSeconds(3));
        Assert.Null(View(cx, window).StatusMessage);
    }

    [Fact]
    public void PreviewShowsTheStartOfATextFileAndAFoldersItemCount()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        window.SimulateClick(RowPoint(2));
        Settle(cx, window);
        Assert.Equal("# Notes\nfirst line", View(cx, window).PreviewText);
        window.SimulateClick(RowPoint(0));
        Settle(cx, window);
        Assert.Equal(1, View(cx, window).PreviewItemCount);
        Assert.Null(View(cx, window).PreviewText);
    }

    [Fact]
    public void IconViewMovesByColumnsAndRows()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        window.SimulateKeystrokes("secondary-2");
        window.DrawIfDirty();
        ExplorerView view = View(cx, window);
        Assert.Equal(ViewMode.Icons, view.Mode);
        Assert.True(view.GridColumns >= 4);
        window.SimulateKeystrokes("right right right");
        Assert.Equal(["notes.md"], SelectedNames(View(cx, window)));
        window.SimulateKeystrokes("left");
        Assert.Equal(["budget.csv"], SelectedNames(View(cx, window)));
        // Down moves a whole row: past the last item it stops at the end.
        window.SimulateKeystrokes("down");
        Assert.Equal(["photo.png"], SelectedNames(View(cx, window)));
        window.SimulateKeystrokes("secondary-1");
        window.DrawIfDirty();
        Assert.Equal(ViewMode.List, View(cx, window).Mode);
    }

    [Fact]
    public void SidebarFavoritesNavigateAndRecordHistory()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        // Desktop is the second favorite: section header, then 28 px rows.
        window.SimulateClick(new Point<Pixels>(Px(60), Px(Theme.TitlebarHeight + 2 + 12 + 17 + 4 + 28 + 14)));
        Settle(cx, window);
        Assert.Equal(Path.Combine(Root, "Desktop"), View(cx, window).CurrentPath);
        Assert.True(View(cx, window).History.CanGoBack);
    }

    [Fact]
    public void RefreshPicksUpChangesMadeOutsideAndKeepsTheSelection()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        window.SimulateClick(RowPoint(2));
        _dir.File("home/Documents/added.txt", "new");
        window.SimulateKeystrokes("secondary-r");
        Settle(cx, window);
        Assert.Contains("added.txt", Names(View(cx, window)));
        Assert.Equal(["notes.md"], SelectedNames(View(cx, window)));
    }

    [Fact]
    public void ShowsHiddenFilesOnRequest()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        window.SimulateKeystrokes("secondary-shift-.");
        window.DrawIfDirty();
        Assert.Contains(".hidden", Names(View(cx, window)));
    }

    [Fact]
    public void RightClickOpensAContextMenuForTheItem()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        window.Visual.SimulateMouseDown(RowPoint(1), MouseButton.Right);
        window.Visual.SimulateMouseUp(RowPoint(1), MouseButton.Right);
        window.DrawIfDirty();
        ExplorerView view = View(cx, window);
        Assert.NotNull(view.Menu);
        Assert.True(view.Menu.OnItems);
        Assert.Equal(["budget.csv"], SelectedNames(view));
        // Escape closes the menu but keeps the selection; a second Escape clears it.
        window.SimulateKeystrokes("escape");
        window.DrawIfDirty();
        Assert.Null(View(cx, window).Menu);
        Assert.Equal(["budget.csv"], SelectedNames(View(cx, window)));
        window.SimulateKeystrokes("escape");
        Assert.Empty(SelectedNames(View(cx, window)));
    }

    [Fact]
    public void TypingInTheListSelectsByNamePrefixUntilAPause()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        window.SimulateInput("ph");
        Assert.Equal(["photo.png"], SelectedNames(View(cx, window)));
        Assert.Equal("ph", View(cx, window).TypeSelectBuffer);
        cx.AdvanceClock(ExplorerView.TypeSelectTimeout + TimeSpan.FromMilliseconds(100));
        Assert.Equal("", View(cx, window).TypeSelectBuffer);
        window.SimulateInput("P");
        Assert.Equal(["Projects"], SelectedNames(View(cx, window)));
    }

    [Fact]
    public void LargeFoldersRenderOnlyTheVisibleRows()
    {
        for (int i = 0; i < 1500; i++)
        {
            _dir.File($"home/Big/item-{i:0000}.txt", "x");
        }
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open(new ExplorerOptions
        {
            Home = Root,
            StartPath = Path.Combine(Root, "Big"),
            WatchFileSystem = false,
            Locations = [],
        });
        Assert.Equal(1500, View(cx, window).Folder.Visible.Count);
        // Far fewer glyph runs than rows: the list is virtualized.
        Assert.True(window.Scene.MonochromeSprites.Count < 1500 * 2, $"{window.Scene.MonochromeSprites.Count} sprites");
        window.SimulateKeystrokes("end");
        window.DrawIfDirty();
        Assert.Equal(["item-1499.txt"], SelectedNames(View(cx, window)));
        Assert.True(View(cx, window).ListScroll.ScrollOffset > Px(1000));
    }
}
