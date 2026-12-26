using System.Globalization;

namespace Gpui.Samples.DatabaseExplorer.Tests;

public partial class ExplorerViewTests
{
    private static void Settle(TestAppContext cx, TestWindowHandle<ExplorerView> window)
    {
        cx.RunUntilParked();
        window.DrawIfDirty();
    }

    private static Point<Pixels> CellPoint(ExplorerView view, ResultsGrid grid, Theme theme, int displayRow, int column) =>
        new(Px(ExplorerView.ContentLeft(theme) + grid.GutterWidth + grid.Sizing.Left(column) + 20 - grid.ScrollX),
            Px(view.GridTop(theme) + grid.HeaderHeight + (displayRow * grid.RowHeight) + (grid.RowHeight / 2) - grid.ScrollY));

    private static void DoubleClick(TestWindowHandle<ExplorerView> window, Point<Pixels> point)
    {
        window.SimulateClick(point);
        window.Visual.SimulateEvent(new MouseDownEvent(MouseButton.Left, point, Modifiers.None, 2));
        window.Visual.SimulateMouseUp(point);
    }

    private (TestAppContext Cx, TestWindowHandle<ExplorerView> Window, ExplorerView View, ResultsGrid Grid) OpenTable(string table,
        UiStyle style = UiStyle.MacOS, bool dark = false)
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window, ExplorerView view) = OpenDemo(AfterOpen.Nothing, style, dark);
        window.RootView.Update(cx.App, (v, c) => v.OpenRelation(table, c));
        Settle(cx, window);
        return (cx, window, view, view.Grid.Read(cx.App));
    }

    private static int Column(ResultsGrid grid, string name) => grid.Result!.Columns.ToList().FindIndex(c => c.Name == name);

    /// <summary>Edits the cell at display row 0 of <paramref name="column"/>: double-click, type, Return.</summary>
    private static void EditCell(TestWindowHandle<ExplorerView> window, ExplorerView view, ResultsGrid grid, int row, int column, string text)
    {
        DoubleClick(window, CellPoint(view, grid, Theme.For(window.Window), row, column));
        window.SimulateInput(text);
        window.SimulateKeystrokes("enter");
        window.DrawIfDirty();
    }

    [Fact]
    public void EditingCellsAndCommittingWritesThemToTheTable()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window, ExplorerView view, ResultsGrid grid) = OpenTable("products");
        Assert.NotNull(grid.Result!.EditTarget);
        int price = Column(grid, "price"), name = Column(grid, "name");
        string id = grid.RowAt(0)[0].Display;

        // Double-click edits the cell: the field takes focus with the value selected.
        DoubleClick(window, CellPoint(view, grid, Theme.For(window.Window), 0, price));
        window.DrawIfDirty();
        Assert.Equal(new CellRef(0, price), grid.EditingCell);
        Assert.True(grid.CellEditor.Read(cx.App).FocusHandle.IsFocused(window.Window));
        Assert.Equal(grid.RowAt(0)[price].Text, grid.CellEditor.Read(cx.App).Content);
        // The row stays drawn as the active selection while its cell editor (inside the grid) has focus (from the
        // frame after the one that showed the editor).
        Settle(cx, window);
        Assert.Equal(RowSelection.Selected, grid.RenderedSelection);
        window.SimulateInput("19.99");
        window.SimulateKeystrokes("enter");
        window.DrawIfDirty();
        Assert.Null(grid.EditingCell);
        Assert.True(grid.FocusHandle.IsFocused(window.Window));
        Assert.Equal("19.99", grid.ShownValue(0, price).Display);

        // Return edits the selected cell; arrows move between cells.
        window.SimulateKeystrokes(string.Join(' ', Enumerable.Repeat("left", price - name)));
        Assert.Equal(name, grid.SelectedColumn);
        window.SimulateKeystrokes("enter");
        window.SimulateInput("Renamed product");
        window.SimulateKeystrokes("enter");
        window.DrawIfDirty();
        Assert.Equal(2, view.PendingEdits(cx.App));

        window.SimulateKeystrokes("secondary-s");
        Settle(cx, window);
        Assert.Equal(0, view.PendingEdits(cx.App));
        Assert.Null(view.CommitError);
        Assert.Equal("Saved 2 changes to products", view.Notice);
        Assert.Equal(new CellValue(CellKind.Real, "19.99"), grid.RowAt(0)[price]);

        window.RootView.Update(cx.App, (v, c) => v.Run($"SELECT name, price FROM products WHERE id = {id}", c));
        cx.RunUntilParked();
        Assert.Equal(["Renamed product", "19.99"], view.LastResult!.Rows[0].Select(c => c.Display));
    }

    [Fact]
    public void AFailedCommitKeepsTheEditsMarksTheRowAndWritesNothing()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window, ExplorerView view, ResultsGrid grid) = OpenTable("products");
        int name = Column(grid, "name"), stock = Column(grid, "stock");
        string original = grid.RowAt(1)[name].Display;
        EditCell(window, view, grid, 0, stock, "5");
        // Ctrl/Cmd+Backspace sets the selected cell to NULL (name is NOT NULL).
        window.SimulateClick(CellPoint(view, grid, Theme.For(window.Window), 1, name));
        window.SimulateKeystrokes("secondary-backspace");
        Assert.True(grid.ShownValue(grid.SourceRow(1), name).IsNull);

        window.RootView.Update(cx.App, (v, c) => v.Commit(c));
        Settle(cx, window);
        Assert.Contains("NOT NULL", view.CommitError, StringComparison.Ordinal);
        Assert.Equal(2, view.PendingEdits(cx.App));
        Assert.Equal(grid.SourceRow(1), grid.Edits.FailedRow);

        window.RootView.Update(cx.App, (v, c) => v.Run($"SELECT stock, name FROM products WHERE id IN ({grid.RowAt(0)[0].Display}, {grid.RowAt(1)[0].Display}) ORDER BY id", c));
        cx.RunUntilParked();
        Assert.Equal(original, view.LastResult!.Rows[1][1].Display);
        Assert.NotEqual("5", view.LastResult.Rows[0][0].Display);
    }

    [Fact]
    public void RevertAndEscapeDropEditsAndJoinsAreReadOnly()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window, ExplorerView view, ResultsGrid grid) = OpenTable("customers");
        int city = Column(grid, "city");
        EditCell(window, view, grid, 2, city, "Lisbon");
        Assert.Equal(1, view.PendingEdits(cx.App));
        window.RootView.Update(cx.App, (v, c) => v.Revert(c));
        Assert.Equal(0, view.PendingEdits(cx.App));

        // Escape cancels an edit in progress.
        DoubleClick(window, CellPoint(view, grid, Theme.For(window.Window), 2, city));
        window.SimulateInput("Porto");
        window.SimulateKeystrokes("escape");
        Assert.Null(grid.EditingCell);
        Assert.Equal(0, view.PendingEdits(cx.App));

        // The demo query joins two tables: its cells can't be edited.
        window.RootView.Update(cx.App, (v, c) => v.Run(ExplorerView.DefaultQuery, c));
        Settle(cx, window);
        Assert.Null(view.LastResult!.EditTarget);
        DoubleClick(window, CellPoint(view, grid, Theme.For(window.Window), 0, 1));
        window.SimulateKeystrokes("enter");
        Assert.Null(grid.EditingCell);
    }

    [Fact]
    public void ReplacingResultsWithPendingEditsAsksFirst()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window, ExplorerView view, ResultsGrid grid) = OpenTable("categories");
        EditCell(window, view, grid, 0, Column(grid, "description"), "Changed");
        Assert.Equal(1, view.PendingEdits(cx.App));

        window.SimulateKeystrokes("secondary-enter");
        Settle(cx, window);
        Assert.True(window.Window.HasActivePrompt);
        window.SimulateKeystrokes("escape");
        Settle(cx, window);
        Assert.False(window.Window.HasActivePrompt);
        Assert.Equal(1, view.PendingEdits(cx.App));

        window.RootView.Update(cx.App, (v, c) => window.Visual.Update((w, _) => v.RequestOpenRelation("orders", w, c)));
        Settle(cx, window);
        Assert.True(window.Window.HasActivePrompt);
        window.SimulateKeystrokes("enter");
        Settle(cx, window);
        Assert.Equal("orders", view.SelectedRelation);
        Assert.Equal(0, view.PendingEdits(cx.App));
        Assert.Equal(DemoDatabase.OrderCount > ExplorerView.BrowseLimit ? ExplorerView.BrowseLimit : DemoDatabase.OrderCount, grid.TotalRows);
    }

    [Fact]
    public void ClosingTheWindowWithPendingEditsAsks()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window, ExplorerView view, ResultsGrid grid) = OpenTable("categories");
        EditCell(window, view, grid, 0, Column(grid, "name"), "Stationery & Paper");

        Assert.False(window.PlatformWindow.SimulateCloseRequest());
        Settle(cx, window);
        Assert.True(window.Window.HasActivePrompt);
        WindowId id = window.Window.Id;
        window.SimulateKeystrokes("enter");
        Settle(cx, window);
        Assert.Null(cx.App.GetWindow(id));
    }

    [Fact]
    public void TheFilterFieldNarrowsTheRows()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window, ExplorerView view, ResultsGrid grid) = OpenTable("customers");
        int country = Column(grid, "country");
        string needle = grid.RowAt(0)[country].Display;
        int expected = grid.Result!.Rows.Count(r => r.Any(c => c.Display.Contains(needle, StringComparison.OrdinalIgnoreCase)));
        Assert.True(expected < grid.TotalRows);

        window.SimulateKeystrokes("secondary-f");
        Assert.True(view.FilterField.Read(cx.App).FocusHandle.IsFocused(window.Window));
        window.SimulateInput(needle);
        window.DrawIfDirty();
        Assert.Equal(expected, grid.RowCount);
        Assert.All(Enumerable.Range(0, grid.RowCount), i => Assert.Contains(grid.RowAt(i), c => c.Display.Contains(needle, StringComparison.OrdinalIgnoreCase)));

        // Sorting keeps the filter; Escape clears it.
        grid.ToggleSort(country);
        Assert.Equal(expected, grid.RowCount);
        window.SimulateKeystrokes("escape");
        window.DrawIfDirty();
        Assert.Equal(grid.TotalRows, grid.RowCount);
    }

    [Fact]
    public void ExportWritesTheShownRowsAsCsv()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window, ExplorerView view, ResultsGrid grid) = OpenTable("categories");
        view.FilterField.Update(cx.App, (f, fc) => f.SetText("o", fc));
        grid.SetFilter("o");
        EditCell(window, view, grid, 0, Column(grid, "description"), "Pending, \"quoted\"");
        string path = Path.Combine(demo.Directory, Guid.NewGuid().ToString("N") + ".csv");
        window.RootView.Update(cx.App, (v, c) => v.ExportCsv(path, c));
        Settle(cx, window);

        string[] lines = File.ReadAllText(path).Split("\r\n");
        Assert.Equal("id,name,description", lines[0]);
        Assert.Equal(grid.RowCount + 2, lines.Length); // header, rows, and the empty string after the last CRLF
        Assert.EndsWith(",\"Pending, \"\"quoted\"\"\"", lines[1], StringComparison.Ordinal);
        Assert.Equal($"Exported {grid.RowCount} rows to {Path.GetFileName(path)}", view.Notice);
    }

    [Fact]
    public void HistoryIsSavedAndRestoredBetweenRuns()
    {
        string path = Path.Combine(demo.Directory, Guid.NewGuid().ToString("N"), "history.json");
        var store = new HistoryStore(path);
        string db = demo.Copy();
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = OpenWindow(store: store);
        window.RootView.Update(cx.App, (v, c) => v.Open(db, c, AfterOpen.BrowseFirstTable));
        Settle(cx, window);
        window.RootView.Update(cx.App, (v, c) => v.Run("SELECT 42 AS answer", c));
        Settle(cx, window);
        Assert.True(File.Exists(path));

        (TestAppContext cx2, TestWindowHandle<ExplorerView> window2) = OpenWindow(store: new HistoryStore(path));
        ExplorerView restored = window2.RootView.Read(cx2.App);
        Assert.True(restored.HistoryLoaded);
        Assert.Equal(["SELECT 42 AS answer", "SELECT * FROM categories LIMIT 500;"], restored.History.Entries.Select(e => e.Sql));
        Assert.Equal(Path.GetFileName(db), restored.History.Entries[0].Database);

        window2.RootView.Update(cx2.App, (v, c) => v.ClearHistory(c));
        cx2.RunUntilParked();
        Assert.Empty(new HistoryStore(path).Load());
    }

    [Fact]
    public void DroppingADatabaseFileOnTheWindowOpensIt()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window, ExplorerView view) = OpenDemo(AfterOpen.Nothing);
        string other = demo.Copy();
        var point = new Point<Pixels>(Px(600), Px(300));
        window.SimulateInput(new FileDropEvent(point, [other], FileDropPhase.Entered));
        window.SimulateInput(new FileDropEvent(point, [other], FileDropPhase.Pending));
        window.SimulateInput(new FileDropEvent(point, [other], FileDropPhase.Submit));
        Settle(cx, window);
        Assert.Equal(other, view.Session!.Path);
        Assert.Equal("categories", view.SelectedRelation);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WorksInTheWindows11Style(bool dark)
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window, ExplorerView view) = OpenDemo(AfterOpen.Nothing, UiStyle.Windows11, dark);
        Theme theme = Theme.For(window.Window);
        Assert.True(theme.IsWindows);
        Assert.Equal(dark, theme.IsDark);

        // The caption row carries the caption buttons; the command bar sits below it.
        Assert.Equal(WindowControlArea.Close, window.Window.WindowControlAreaAt(new Point<Pixels>(Px(Width - 23), Px(16))));
        Assert.Equal(WindowControlArea.Max, window.Window.WindowControlAreaAt(new Point<Pixels>(Px(Width - 46 - 23), Px(16))));
        Assert.Equal(80, ExplorerView.ChromeHeight(theme));

        // The navigation pane's tree rows are 32 px.
        window.SimulateClick(new Point<Pixels>(Px(120), Px(ExplorerView.ChromeHeight(theme) + Sidebar.TableRowTop(theme, 1) + 16)));
        Settle(cx, window);
        Assert.Equal("customers", view.SelectedRelation);
        ResultsGrid grid = view.Grid.Read(cx.App);
        Assert.Equal(32, grid.RowHeight);

        // Grid rows and cells hit where the Windows metrics put them; editing works the same.
        int city = Column(grid, "city");
        window.SimulateClick(CellPoint(view, grid, theme, 3, city));
        Assert.Equal(3, grid.SelectedRow);
        Assert.Equal(city, grid.SelectedColumn);
        EditCell(window, view, grid, 3, city, "Oslo");
        Assert.Equal("Oslo", grid.ShownValue(grid.SourceRow(3), city).Display);

        // The context menu and the open flyout render in the Fluent style.
        window.RootView.Update(cx.App, (v, c) => window.Visual.Update((w, _) =>
            v.Grid.Update(c, (g, gc) => g.OpenMenuAt(3, city, new Point<Pixels>(Px(500), Px(500)), w, gc))));
        window.DrawIfDirty();
        Assert.NotNull(grid.Menu);
        window.SimulateKeystrokes("secondary-o");
        window.DrawIfDirty();
        Assert.True(view.OpenPopoverVisible);
        Assert.True(window.Scene.Quads.Count > 0);
    }
}
