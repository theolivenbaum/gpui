namespace Gpui.Samples.FileExplorer.Tests;

/// <summary>Drives the browser window on the test platform: keyboard, mouse, file operations, search, views.</summary>
public sealed class ExplorerViewTests : IDisposable
{
    private const float Width = 1180;
    private const float Height = 720;
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    private string Root => _dir.Combine("home");

    private (TestAppContext Cx, TestWindowHandle<ExplorerView> Window) Open(ExplorerOptions? options = null, UiStyle style = UiStyle.MacOS, bool dark = false)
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
            SampleApp.Install(app);
            ExplorerKeys.Bind(app);
        });
        ExplorerOptions opts = options ?? new ExplorerOptions
        {
            Home = Root,
            StartPath = Path.Combine(Root, "Documents"),
            WatchFileSystem = false,
            TrashDirectory = _dir.Combine("Trash"),
            Locations = [new Place("Disk", Path.GetPathRoot(Root)!, Icons.Drive)],
            RecordBounds = true,
        };
        TestWindowHandle<ExplorerView> window = cx.OpenWindow((w, app) =>
        {
            Theme.Override(w, style, dark);
            return ExplorerView.Build(w, app, opts);
        }, new Size<Pixels>(Width, Height));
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

    /// <summary>The middle of the element recorded as <paramref name="probe"/> in the last frame.</summary>
    private static Point<Pixels> At(TestAppContext cx, TestWindowHandle<ExplorerView> window, string probe)
    {
        ExplorerView view = View(cx, window);
        Assert.True(view.Probes.TryGetValue(probe, out Bounds<Pixels> bounds), $"no element '{probe}' in the last frame");
        return bounds.Center;
    }

    /// <summary>The middle of list row <paramref name="index"/>, a little right of the icon (the rows below the last are empty space).</summary>
    private static Point<Pixels> RowPoint(TestAppContext cx, TestWindowHandle<ExplorerView> window, int index)
    {
        ExplorerView view = View(cx, window);
        Theme theme = Theme.For(window.Window);
        Bounds<Pixels> first = view.Probes["row-" + view.Folder.Visible[0].Name];
        return new Point<Pixels>(first.Left + Px(140), first.Top + Px((index + 0.5f) * ExplorerView.RowHeightFor(theme)));
    }

    [Fact]
    public void LoadsTheStartFolderSortedWithFoldersFirstAndHiddenItemsHidden()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        ExplorerView view = View(cx, window);
        Assert.False(view.IsLoading);
        Assert.Equal(["Projects", "budget.csv", "notes.md", "photo.png"], Names(view));
        Assert.Equal(["Home", "Desktop", "Documents"], view.Favorites.Select(p => p.Name));
        Assert.Single(view.Tabs);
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
        window.SimulateClick(RowPoint(cx, window, 1));
        window.DrawIfDirty();
        Assert.Equal(["budget.csv"], SelectedNames(View(cx, window)));
        window.SimulateClick(RowPoint(cx, window, 3), ModifiersExtensions.Secondary);
        window.DrawIfDirty();
        Assert.Equal(["budget.csv", "photo.png"], SelectedNames(View(cx, window)));
        window.SimulateClick(RowPoint(cx, window, 2), Modifiers.Shift);
        window.DrawIfDirty();
        Assert.Equal(["notes.md", "photo.png"], SelectedNames(View(cx, window)));
        Assert.StartsWith("4 items, 2 selected", View(cx, window).StatusText(), StringComparison.Ordinal);

        // A click below the rows clears the selection.
        window.SimulateClick(RowPoint(cx, window, 10));
        window.DrawIfDirty();
        Assert.Empty(SelectedNames(View(cx, window)));

        Point<Pixels> firstRow = RowPoint(cx, window, 0);
        window.Visual.SimulateEvent(new MouseDownEvent(MouseButton.Left, firstRow, Modifiers.None, ClickCount: 2));
        window.Visual.SimulateEvent(new MouseUpEvent(MouseButton.Left, firstRow, Modifiers.None, ClickCount: 2));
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
        window.SimulateClick(RowPoint(cx, window, 2));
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
        window.SimulateClick(RowPoint(cx, window, 2));
        window.SimulateKeystrokes("f2 secondary-a");
        window.SimulateInput("budget.csv");
        window.SimulateKeystrokes("enter");
        Settle(cx, window);
        ExplorerView view = View(cx, window);
        Assert.NotNull(view.ActiveSheet);
        Assert.Contains("already taken", view.ActiveSheet.Spec.Message, StringComparison.Ordinal);
        window.SimulateKeystrokes("enter");
        window.DrawIfDirty();
        Assert.Null(View(cx, window).ActiveSheet);
        Assert.True(File.Exists(Path.Combine(Root, "Documents", "notes.md")));
    }

    [Fact]
    public void DeleteKeyMovesTheSelectionToTheTrash()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        window.SimulateClick(RowPoint(cx, window, 1));
        window.SimulateClick(RowPoint(cx, window, 2), Modifiers.Shift);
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
        window.SimulateClick(RowPoint(cx, window, 3));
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
        Point<Pixels> size = At(cx, window, "header-Size");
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
        window.SimulateClick(RowPoint(cx, window, 1));
        window.SimulateClick(RowPoint(cx, window, 2), ModifiersExtensions.Secondary);
        window.SimulateKeystrokes("secondary-alt-c");
        Assert.Equal(Path.Combine(Root, "Documents", "budget.csv") + "\n" + Path.Combine(Root, "Documents", "notes.md"), cx.App.ReadClipboard(ClipboardKind.Standard)?.Text);
        Assert.Equal("Copied 2 paths", View(cx, window).StatusMessage);
        cx.AdvanceClock(TimeSpan.FromSeconds(3));
        Assert.Null(View(cx, window).StatusMessage);
    }

    [Fact]
    public void PreviewShowsTheStartOfATextFileAndAFoldersItemCount()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        window.SimulateClick(RowPoint(cx, window, 2));
        Settle(cx, window);
        Assert.Equal("# Notes\nfirst line", View(cx, window).PreviewText);
        window.SimulateClick(RowPoint(cx, window, 0));
        Settle(cx, window);
        Assert.Equal(1, View(cx, window).PreviewItemCount);
        Assert.Null(View(cx, window).PreviewText);
    }

    [Fact]
    public void AnImagesDimensionsArriveAfterThePreviewSettles()
    {
        string path = _dir.Combine("home", "Documents", "real.png");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (FileStream file = File.Create(path))
        {
            PngWriter.Write(file, 4, 3, new byte[4 * 3 * 3]);
        }
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        window.RootView.Update(cx.App, (v, c) =>
        {
            v.Folder.SelectPath(path);
            v.AfterSelectionChange(c);
        });
        // The screenshot waits on PreviewPending, so the Dimensions row is always in it.
        Assert.True(View(cx, window).PreviewPending);
        Settle(cx, window);
        Assert.False(View(cx, window).PreviewPending);
        Assert.Equal((4, 3), View(cx, window).PreviewDimensions);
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
        window.SimulateClick(At(cx, window, "place-Desktop"));
        Settle(cx, window);
        Assert.Equal(Path.Combine(Root, "Desktop"), View(cx, window).CurrentPath);
        Assert.True(View(cx, window).History.CanGoBack);
    }

    [Fact]
    public void RefreshPicksUpChangesMadeOutsideAndKeepsTheSelection()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        window.SimulateClick(RowPoint(cx, window, 2));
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
        window.Visual.SimulateMouseDown(RowPoint(cx, window, 1), MouseButton.Right);
        window.Visual.SimulateMouseUp(RowPoint(cx, window, 1), MouseButton.Right);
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

    // ---- Copy, cut and paste ---------------------------------------------------------------

    private static void Select(TestAppContext cx, TestWindowHandle<ExplorerView> window, params string[] names)
    {
        window.SimulateClick(At(cx, window, "row-" + names[0]));
        window.DrawIfDirty();
        foreach (string name in names.Skip(1))
        {
            window.SimulateClick(At(cx, window, "row-" + name), ModifiersExtensions.Secondary);
            window.DrawIfDirty();
        }
    }

    private static void GoTo(TestAppContext cx, TestWindowHandle<ExplorerView> window, string path)
    {
        window.RootView.Update(cx.App, (v, c) => v.Navigate(path, HistoryStep.Record, null, c));
        Settle(cx, window);
    }

    [Fact]
    public void CopyAndPasteIntoAnotherFolderThenUndoTakesTheCopyBack()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        Select(cx, window, "notes.md", "budget.csv");
        window.SimulateKeystrokes("secondary-c");
        Assert.Equal("Copied 2 items", View(cx, window).StatusMessage);
        GoTo(cx, window, Path.Combine(Root, "Desktop"));
        window.SimulateKeystrokes("secondary-v");
        Settle(cx, window);

        Assert.Equal("# Notes\nfirst line", File.ReadAllText(Path.Combine(Root, "Desktop", "notes.md")));
        Assert.True(File.Exists(Path.Combine(Root, "Documents", "notes.md")));
        Assert.Equal(["budget.csv", "notes.md"], SelectedNames(View(cx, window)));
        Assert.Empty(View(cx, window).Transfers);

        window.SimulateKeystrokes("secondary-z");
        Settle(cx, window);
        Assert.Empty(Names(View(cx, window)));
        Assert.True(File.Exists(_dir.Combine("Trash", "files", "notes.md")));
    }

    [Fact]
    public void CutDimsTheItemsAndPasteMovesThemOnceAndUndoMovesThemBack()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        Select(cx, window, "notes.md");
        window.SimulateKeystrokes("secondary-x");
        window.DrawIfDirty();
        Assert.True(View(cx, window).IsCut(Path.Combine(Root, "Documents", "notes.md"), cx.App));
        GoTo(cx, window, Path.Combine(Root, "Documents", "Projects"));
        window.SimulateKeystrokes("secondary-v");
        Settle(cx, window);
        Assert.True(File.Exists(Path.Combine(Root, "Documents", "Projects", "notes.md")));
        Assert.False(File.Exists(Path.Combine(Root, "Documents", "notes.md")));
        Assert.Equal(["notes.md", "plan.md"], Names(View(cx, window)));
        // The cut is used up: a second paste does nothing.
        Assert.False(View(cx, window).IsCut(Path.Combine(Root, "Documents", "notes.md"), cx.App));
        Assert.False(View(cx, window).CanPaste(cx.App));

        window.SimulateKeystrokes("secondary-z");
        Settle(cx, window);
        Assert.True(File.Exists(Path.Combine(Root, "Documents", "notes.md")));
        Assert.Equal(["plan.md"], Names(View(cx, window)));
        Assert.Equal("Undid Move", View(cx, window).StatusMessage);
    }

    [Fact]
    public void PastingIntoTheSameFolderKeepsBothWithoutAsking()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        Select(cx, window, "notes.md");
        window.SimulateKeystrokes("secondary-c secondary-v");
        Settle(cx, window);
        Assert.Null(View(cx, window).PendingConflict);
        Assert.Contains("notes (2).md", Names(View(cx, window)));
        Assert.Equal(["notes (2).md"], SelectedNames(View(cx, window)));
    }

    [Theory]
    [InlineData("enter", "keep both")]
    [InlineData("replace", "replace")]
    [InlineData("skip", "skip")]
    [InlineData("escape", "stop")]
    public void ANameClashAsksToKeepBothReplaceOrSkip(string answer, string outcome)
    {
        _dir.File("home/Desktop/notes.md", "older notes");
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        Select(cx, window, "notes.md");
        window.SimulateKeystrokes("secondary-c");
        GoTo(cx, window, Path.Combine(Root, "Desktop"));
        window.SimulateKeystrokes("secondary-v");
        Settle(cx, window);
        ExplorerView view = View(cx, window);
        Assert.NotNull(view.PendingConflict);
        Assert.True(view.DialogFocus.IsFocused(window.Window));
        if (answer is "enter" or "escape")
        {
            window.SimulateKeystrokes(answer);
        }
        else
        {
            window.SimulateClick(At(cx, window, "conflict-" + answer));
        }
        Settle(cx, window);
        Assert.Null(View(cx, window).PendingConflict);
        string desktop = Path.Combine(Root, "Desktop");
        switch (outcome)
        {
            case "keep both":
                Assert.Equal("older notes", File.ReadAllText(Path.Combine(desktop, "notes.md")));
                Assert.Equal("# Notes\nfirst line", File.ReadAllText(Path.Combine(desktop, "notes (2).md")));
                break;
            case "replace":
                Assert.Equal("# Notes\nfirst line", File.ReadAllText(Path.Combine(desktop, "notes.md")));
                Assert.Single(Directory.GetFiles(desktop));
                break;
            case "skip" or "stop":
                Assert.Equal("older notes", File.ReadAllText(Path.Combine(desktop, "notes.md")));
                Assert.Single(Directory.GetFiles(desktop));
                break;
        }
    }

    [Fact]
    public void ARunningCopyShowsItsProgressInTheStatusBar()
    {
        _dir.File("home/Documents/big.bin", new string('x', 3 << 20));
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        string desktop = Path.Combine(Root, "Desktop");
        window.RootView.Update(cx.App, (v, c) => v.RunTransferNow(new TransferJob([Path.Combine(Root, "Documents", "big.bin")], desktop, TransferKind.Copy), c));
        window.DrawIfDirty();
        RunningTransfer transfer = Assert.Single(View(cx, window).Transfers);
        Assert.Contains("cancel-transfer", View(cx, window).Probes.Keys);
        Assert.Equal(0, transfer.Progress.BytesDone);

        Settle(cx, window);
        Assert.Empty(View(cx, window).Transfers);
        Assert.Equal(3 << 20, transfer.Progress.BytesDone);
        Assert.Equal(3 << 20, new FileInfo(Path.Combine(desktop, "big.bin")).Length);
        Assert.Equal("Copied 1 item to “Desktop”", View(cx, window).StatusMessage);
    }

    [Fact]
    public void StoppingACopyLeavesNothingBehind()
    {
        _dir.File("home/Documents/big.bin", new string('x', 3 << 20));
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        string desktop = Path.Combine(Root, "Desktop");
        window.RootView.Update(cx.App, (v, c) => v.RunTransferNow(new TransferJob([Path.Combine(Root, "Documents", "big.bin")], desktop, TransferKind.Copy), c));
        window.DrawIfDirty();
        // (Simulated input runs the background copy to its end, so stop it the way the status bar's button does.)
        window.RootView.Update(cx.App, (v, c) => v.CancelTransfer(v.Transfers[0], c));
        Settle(cx, window);
        Assert.Empty(View(cx, window).Transfers);
        Assert.Equal("Copy stopped", View(cx, window).StatusMessage);
        Assert.Empty(Directory.GetFileSystemEntries(desktop));
    }

    [Fact]
    public void PathsCopiedAsTextByAnotherAppPasteAsACopy()
    {
        string outside = _dir.File("elsewhere/report.txt", "r");
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        cx.App.WriteClipboard(ClipboardKind.Standard, new ClipboardItem(outside));
        window.SimulateKeystrokes("secondary-v");
        Settle(cx, window);
        Assert.True(File.Exists(Path.Combine(Root, "Documents", "report.txt")));
        Assert.True(File.Exists(outside));
        // Text that isn't paths isn't pasted.
        cx.App.WriteClipboard(ClipboardKind.Standard, new ClipboardItem("hello world"));
        Assert.False(View(cx, window).CanPaste(cx.App));
    }

    // ---- Drag and drop ---------------------------------------------------------------------

    private static void Drag(TestWindowHandle<ExplorerView> window, Point<Pixels> from, Point<Pixels> to, Modifiers modifiers = Modifiers.None)
    {
        window.SimulateMouseMove(from);
        window.SimulateInput(new MouseDownEvent(MouseButton.Left, from, Modifiers.None));
        window.DrawIfDirty();
        Point<Pixels> mid = new(from.X + Px(20), from.Y + Px(10));
        window.SimulateInput(new MouseMoveEvent(mid, MouseButton.Left, modifiers));
        window.DrawIfDirty();
        window.SimulateInput(new MouseMoveEvent(to, MouseButton.Left, modifiers));
        window.DrawIfDirty();
        window.SimulateInput(new MouseUpEvent(MouseButton.Left, to, modifiers));
        window.DrawIfDirty();
    }

    [Fact]
    public void ClickingASelectedItemCollapsesTheSelectionButDraggingDoesNot()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        Select(cx, window, "notes.md", "budget.csv");
        // A drag that ends back on the pressed row keeps both selected.
        Drag(window, At(cx, window, "row-notes.md"), At(cx, window, "row-notes.md") + new Point<Pixels>(Px(40), Px(2)));
        Settle(cx, window);
        Assert.Equal(["budget.csv", "notes.md"], SelectedNames(View(cx, window)).Order());
        // A plain click on one of them selects just it.
        window.SimulateClick(At(cx, window, "row-notes.md"));
        Assert.Equal(["notes.md"], SelectedNames(View(cx, window)));
    }

    [Fact]
    public void DraggingItemsOntoAFolderMovesThemAndUndoMovesThemBack()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        Select(cx, window, "notes.md", "budget.csv");
        // Pressing one item of the selection keeps the whole selection for the drag.
        Drag(window, At(cx, window, "row-notes.md"), At(cx, window, "row-Projects"));
        Assert.False(cx.App.HasActiveDrag);
        Settle(cx, window);
        Assert.True(File.Exists(Path.Combine(Root, "Documents", "Projects", "notes.md")));
        Assert.True(File.Exists(Path.Combine(Root, "Documents", "Projects", "budget.csv")));
        Assert.Equal(["Projects", "photo.png"], Names(View(cx, window)));

        window.SimulateKeystrokes("secondary-z");
        Settle(cx, window);
        Assert.Equal(["Projects", "budget.csv", "notes.md", "photo.png"], Names(View(cx, window)));
    }

    [Fact]
    public void AltDragCopiesAndAFolderCantBeDroppedIntoItself()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        Select(cx, window, "notes.md");
        Drag(window, At(cx, window, "row-notes.md"), At(cx, window, "row-Projects"), Modifiers.Alt);
        Settle(cx, window);
        Assert.True(File.Exists(Path.Combine(Root, "Documents", "Projects", "notes.md")));
        Assert.True(File.Exists(Path.Combine(Root, "Documents", "notes.md")));

        Select(cx, window, "Projects");
        Drag(window, At(cx, window, "row-Projects"), At(cx, window, "row-Projects") + new Point<Pixels>(Px(0), Px(2)));
        Settle(cx, window);
        Assert.True(Directory.Exists(Path.Combine(Root, "Documents", "Projects")));
        Assert.Null(View(cx, window).ActiveSheet);
    }

    [Fact]
    public void DraggingOntoASidebarPlaceMovesThere()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        Select(cx, window, "photo.png");
        Drag(window, At(cx, window, "row-photo.png"), At(cx, window, "place-Desktop"));
        Settle(cx, window);
        Assert.True(File.Exists(Path.Combine(Root, "Desktop", "photo.png")));
        Assert.DoesNotContain("photo.png", Names(View(cx, window)));
    }

    [Fact]
    public void DraggingOntoABreadcrumbSegmentMovesUpThere()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        GoTo(cx, window, Path.Combine(Root, "Documents", "Projects"));
        Select(cx, window, "plan.md");
        Drag(window, At(cx, window, "row-plan.md"), At(cx, window, "crumb-0"));
        Settle(cx, window);
        Assert.True(File.Exists(Path.Combine(Root, "plan.md")));
    }

    private static void DropFromOutside(TestWindowHandle<ExplorerView> window, Point<Pixels> at, string[] paths, Modifiers modifiers = Modifiers.None)
    {
        window.SimulateInput(new ModifiersChangedEvent(modifiers));
        window.SimulateInput(new FileDropEvent(new Point<Pixels>(Px(5), Px(5)), paths, FileDropPhase.Entered));
        window.DrawIfDirty();
        window.SimulateInput(new FileDropEvent(at, paths, FileDropPhase.Pending));
        window.DrawIfDirty();
        window.SimulateInput(new FileDropEvent(at, paths, FileDropPhase.Submit));
        window.DrawIfDirty();
    }

    [Fact]
    public void FilesDroppedFromTheFileManagerAreCopiedAndShiftMovesThem()
    {
        string a = _dir.File("outside/a.txt", "a");
        string b = _dir.File("outside/b.txt", "b");
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();

        // Onto a folder row: copied into that folder.
        DropFromOutside(window, At(cx, window, "row-Projects"), [a]);
        Settle(cx, window);
        Assert.True(File.Exists(Path.Combine(Root, "Documents", "Projects", "a.txt")));
        Assert.True(File.Exists(a));

        // Onto a sidebar place with Shift: moved.
        DropFromOutside(window, At(cx, window, "place-Desktop"), [b], Modifiers.Shift);
        Settle(cx, window);
        Assert.True(File.Exists(Path.Combine(Root, "Desktop", "b.txt")));
        Assert.False(File.Exists(b));

        // Onto the empty part of the list: into the open folder.
        DropFromOutside(window, RowPoint(cx, window, 9), [a]);
        Settle(cx, window);
        Assert.Contains("a.txt", Names(View(cx, window)));
    }

    // ---- Tabs ------------------------------------------------------------------------------

    [Fact]
    public void TabsKeepTheirOwnFolderAndSwitchAndClose()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        window.SimulateKeystrokes("secondary-t");
        Settle(cx, window);
        ExplorerView view = View(cx, window);
        Assert.Equal(2, view.Tabs.Count);
        Assert.Equal(1, view.ActiveTabIndex);
        Assert.Equal(Path.Combine(Root, "Documents"), view.CurrentPath);

        GoTo(cx, window, Path.Combine(Root, "Desktop"));
        window.SimulateKeystrokes("ctrl-tab");
        Settle(cx, window);
        Assert.Equal(0, View(cx, window).ActiveTabIndex);
        Assert.Equal(Path.Combine(Root, "Documents"), View(cx, window).CurrentPath);
        Assert.Equal(4, View(cx, window).Folder.Visible.Count);

        // A click on the other tab switches to it.
        window.SimulateClick(At(cx, window, "tab-1"));
        Settle(cx, window);
        Assert.Equal(Path.Combine(Root, "Desktop"), View(cx, window).CurrentPath);
        Assert.True(View(cx, window).History.CanGoBack);

        window.SimulateKeystrokes("secondary-w");
        Settle(cx, window);
        Assert.Single(View(cx, window).Tabs);
        Assert.Equal(Path.Combine(Root, "Documents"), View(cx, window).CurrentPath);
    }

    [Fact]
    public void DroppingOnATabMovesIntoItsFolder()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        window.RootView.Update(cx.App, (v, c) => v.OpenTab(Path.Combine(Root, "Desktop"), c));
        Settle(cx, window);
        window.SimulateKeystrokes("ctrl-shift-tab");
        Settle(cx, window);
        Select(cx, window, "notes.md");
        Drag(window, At(cx, window, "row-notes.md"), At(cx, window, "tab-1"));
        Settle(cx, window);
        Assert.True(File.Exists(Path.Combine(Root, "Desktop", "notes.md")));
    }

    [Fact]
    public void TheAddressBarOpensATypedPath()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open();
        window.SimulateKeystrokes("secondary-l");
        window.DrawIfDirty();
        Assert.True(View(cx, window).EditingAddress);
        Assert.True(View(cx, window).AddressField.Read(cx.App).FocusHandle.IsFocused(window.Window));
        window.SimulateKeystrokes("secondary-a");
        window.SimulateInput("~/Documents/Projects");
        window.SimulateKeystrokes("enter");
        Settle(cx, window);
        Assert.False(View(cx, window).EditingAddress);
        Assert.Equal(Path.Combine(Root, "Documents", "Projects"), View(cx, window).CurrentPath);
    }

    // ---- Windows 11 style ------------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RendersTheWindows11StyleWithItsCommandBar(bool dark)
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = Open(style: UiStyle.Windows11, dark: dark);
        ExplorerView view = View(cx, window);
        Theme theme = Theme.For(window.Window);
        Assert.True(theme.IsWindows);
        // Caption buttons at the top right, tabs in the caption row, the command bar below the address row.
        Assert.Equal(WindowControlArea.Close, window.Window.WindowControlAreaAt(new Point<Pixels>(Px(Width - 23), Px(16))));
        Bounds<Pixels> tab = view.Probes["tab-0"];
        Assert.True(tab.Bottom.Value <= theme.Metrics.TitlebarHeight + 0.5f);
        Bounds<Pixels> copy = view.Probes["copy"];
        Assert.True(copy.Top.Value > theme.Metrics.TitlebarHeight + ExplorerView.AddressRowHeightFor(theme) - 1);
        Assert.True(view.Probes["row-notes.md"].Top.Value >= view.ContentTop(theme));
        Assert.Equal(ExplorerView.RowHeightFor(theme), view.Probes["row-notes.md"].Size.Height.Value);
        // The navigation pane: Home, the Quick access folders, then This PC's drives.
        Assert.True(view.Probes["place-Home"].Top < view.Probes["place-Desktop"].Top);
        Assert.True(view.Probes["place-Documents"].Top < view.Probes["place-Disk"].Top);

        // The command bar's Copy and Paste work like the keys.
        window.SimulateClick(At(cx, window, "row-notes.md"));
        window.DrawIfDirty();
        window.SimulateClick(At(cx, window, "copy"));
        window.DrawIfDirty();
        window.SimulateClick(At(cx, window, "paste"));
        Settle(cx, window);
        Assert.Contains("notes (2).md", Names(View(cx, window)));

        // Sort menu: by Type.
        window.SimulateClick(At(cx, window, "sort-button"));
        window.DrawIfDirty();
        Assert.Equal(ToolbarMenu.Sort, View(cx, window).OpenToolbarMenu);
        window.SimulateClick(At(cx, window, "sort-button"));
        window.DrawIfDirty();
        Assert.Equal(ToolbarMenu.None, View(cx, window).OpenToolbarMenu);
        Assert.True(window.Scene.Quads.Count > 0);
    }
}
