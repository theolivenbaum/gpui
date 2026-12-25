namespace Gpui.Samples.DatabaseExplorer.Tests;

public partial class ExplorerViewTests(DemoFixture demo) : IClassFixture<DemoFixture>
{
    private const float Width = 1180, Height = 760;

    internal static (TestAppContext Cx, TestWindowHandle<ExplorerView> Window) OpenWindow(UiStyle style = UiStyle.MacOS, bool dark = false,
        HistoryStore? store = null)
    {
        var cx = new TestAppContext(0);
        cx.Update(app =>
        {
            SampleApp.Install(app);
            ExplorerView.BindKeys(app);
        });
        TestWindowHandle<ExplorerView> window = cx.OpenWindow((w, app) =>
        {
            Theme.Override(w, style, dark);
            return ExplorerView.Build(w, app, store);
        }, new Size<Pixels>(Width, Height));
        cx.RunUntilParked();
        window.DrawIfDirty();
        return (cx, window);
    }

    private (TestAppContext Cx, TestWindowHandle<ExplorerView> Window, ExplorerView View) OpenDemo(AfterOpen after = AfterOpen.BrowseFirstTable,
        UiStyle style = UiStyle.MacOS, bool dark = false)
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window) = OpenWindow(style, dark);
        string path = demo.Copy();
        window.RootView.Update(cx.App, (v, c) => v.Open(path, c, after));
        cx.RunUntilParked();
        window.DrawIfDirty();
        return (cx, window, window.RootView.Read(cx.App));
    }

    private static string EditorText(TestAppContext cx, ExplorerView view) => view.Editor.Read(cx.App).Text;

    [Fact]
    public void OpeningADatabaseLoadsTheSchemaAndBrowsesTheFirstTable()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window, ExplorerView view) = OpenDemo();
        Assert.NotNull(view.Session);
        Assert.Equal(5, view.Schema!.Tables.Count);
        Assert.Equal("categories", view.SelectedRelation);
        Assert.Equal("SELECT * FROM categories LIMIT 500;", EditorText(cx, view));
        Assert.Equal(8, view.LastResult!.Rows.Count);
        Assert.Single(view.History.Entries);
        // The grid shows the rows it has room for.
        ResultsGrid grid = view.Grid.Read(cx.App);
        Assert.True(grid.Viewport.Height.Value > 0);
        Assert.Equal(8, grid.RowCount);
        Assert.True(window.Scene.Quads.Count > 0);
    }

    [Fact]
    public void TypingAQueryAndPressingTheShortcutRunsIt()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window, ExplorerView view) = OpenDemo(AfterOpen.Nothing);
        Assert.True(view.Editor.Read(cx.App).FocusHandle.IsFocused(window.Window));
        window.SimulateInput("select id, email, phone");
        window.SimulateKeystrokes("enter");
        window.SimulateInput("from customers where phone is null order by id");
        Assert.Equal("select id, email, phone\nfrom customers where phone is null order by id", EditorText(cx, view));
        window.SimulateKeystrokes("secondary-enter");
        cx.RunUntilParked();
        window.DrawIfDirty();

        QueryResult result = view.LastResult!;
        Assert.Equal(["id", "email", "phone"], result.Columns.Select(c => c.Name));
        Assert.Equal(["integer", "text", "text"], result.Columns.Select(c => c.DataType));
        Assert.NotEmpty(result.Rows);
        Assert.All(result.Rows, row => Assert.True(row[2].IsNull));
        Assert.Equal(EditorText(cx, view), view.History.Entries[0].Sql);
        Assert.True(view.History.Entries[0].Success);
    }

    [Fact]
    public void RunningASelectionRunsOnlyThatText()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window, ExplorerView view) = OpenDemo(AfterOpen.Nothing);
        window.SimulateInput("SELECT 1 AS a;\nSELECT 2 AS b;");
        window.SimulateKeystrokes("shift-home");
        window.SimulateKeystrokes("secondary-enter");
        cx.RunUntilParked();
        Assert.Equal("SELECT 2 AS b;", view.LastSql);
        Assert.Equal("b", view.LastResult!.Columns[0].Name);
    }

    [Fact]
    public void FailingQueriesShowTheErrorAndAreKeptInHistory()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window, ExplorerView view) = OpenDemo(AfterOpen.Nothing);
        window.SimulateInput("SELECT nope FROM customers");
        window.SimulateKeystrokes("secondary-enter");
        cx.RunUntilParked();
        window.DrawIfDirty();
        Assert.Equal("no such column: nope", view.LastError!.Message);
        Assert.False(view.History.Entries[0].Success);
        Assert.Equal("no such column: nope", view.History.Entries[0].Error);
    }

    [Fact]
    public void ChangesRefreshTheSidebarRowCounts()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window, ExplorerView view) = OpenDemo(AfterOpen.Nothing);
        window.RootView.Update(cx.App, (v, c) => v.Run("DELETE FROM order_items WHERE order_id > 100", c));
        cx.RunUntilParked();
        Assert.False(view.LastResult!.HasRows);
        Assert.True(view.LastResult.RowsAffected > 0);
        long remaining = view.Schema!.Tables.Single(t => t.Name == "order_items").RowCount!.Value;
        window.RootView.Update(cx.App, (v, c) => v.Run("SELECT count(*) FROM order_items", c));
        cx.RunUntilParked();
        Assert.Equal(remaining.ToString(System.Globalization.CultureInfo.InvariantCulture), view.LastResult!.Rows[0][0].Display);
    }

    [Fact]
    public void ClickingATableInTheSidebarOpensIt()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window, ExplorerView view) = OpenDemo(AfterOpen.Nothing);
        Theme theme = Theme.For(window.Window);
        float secondTable = ExplorerView.ChromeHeight(theme) + Sidebar.TableRowTop(theme, 1);
        window.SimulateClick(new Point<Pixels>(Px(120), Px(secondTable + (Sidebar.RowHeight(theme) / 2))));
        cx.RunUntilParked();
        Assert.Equal("customers", view.SelectedRelation);
        Assert.Equal("SELECT * FROM customers LIMIT 500;", EditorText(cx, view));
        Assert.Equal(DemoDatabase.CustomerCount, view.LastResult!.Rows.Count);

        // Running other SQL from the editor deselects the table. (As in GPUI, the click focused the explorer, the
        // nearest focusable ancestor of the row, so the editor is focused again first, as a click into it would.)
        Assert.True(view.FocusHandle.IsFocused(window.Window));
        window.Visual.Update((w, _) => w.Focus(view.Editor.Read(cx.App).FocusHandle));
        window.SimulateKeystrokes("secondary-a");
        window.SimulateInput("SELECT 1");
        window.SimulateKeystrokes("secondary-enter");
        cx.RunUntilParked();
        Assert.Null(view.SelectedRelation);
    }

    [Fact]
    public void GridSortsByHeaderClickAndMovesTheSelectionWithKeys()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window, ExplorerView view) = OpenDemo();
        window.RootView.Update(cx.App, (v, c) => v.OpenRelation("products", c));
        cx.RunUntilParked();
        window.DrawIfDirty();
        ResultsGrid grid = view.Grid.Read(cx.App);
        int price = view.LastResult!.Columns.ToList().FindIndex(c => c.Name == "price");
        Theme theme = Theme.For(window.Window);
        float headerY = view.GridTop(theme) + (grid.HeaderHeight / 2);
        float headerX = ExplorerView.ContentLeft(theme) + grid.GutterWidth + grid.Sizing.Left(price) + 12;

        window.SimulateClick(new Point<Pixels>(Px(headerX), Px(headerY)));
        window.DrawIfDirty();
        Assert.Equal(price, grid.SortColumn);
        Assert.Equal(SortDirection.Ascending, grid.SortDirection);
        double[] prices = [.. Enumerable.Range(0, grid.RowCount).Select(i => double.Parse(grid.RowAt(i)[price].Display, System.Globalization.CultureInfo.InvariantCulture))];
        Assert.Equal(prices.Order(), prices);

        window.SimulateClick(new Point<Pixels>(Px(headerX), Px(headerY)));
        Assert.Equal(SortDirection.Descending, grid.SortDirection);

        // Click the first row, then move down with the keyboard and copy it.
        window.SimulateClick(new Point<Pixels>(Px(headerX), Px(headerY + (grid.HeaderHeight / 2) + (grid.RowHeight / 2))));
        Assert.Equal(0, grid.SelectedRow);
        Assert.True(grid.FocusHandle.IsFocused(window.Window));
        window.SimulateKeystrokes("down down");
        Assert.Equal(2, grid.SelectedRow);
        window.SimulateKeystrokes("secondary-c");
        Assert.Equal(grid.SelectedRowText(), cx.App.ReadClipboard(ClipboardKind.Standard)?.Text);
        Assert.Contains('\t', grid.SelectedRowText()!);
    }

    [Fact]
    public void DraggingAHeaderEdgeResizesWithoutSortingAndDoubleClickRefits()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window, ExplorerView view) = OpenDemo();
        ResultsGrid grid = view.Grid.Read(cx.App);
        float fitted = grid.Sizing.Widths[1];
        Theme theme = Theme.For(window.Window);
        float edgeX = ExplorerView.ContentLeft(theme) + grid.GutterWidth + grid.Sizing.Left(2) + 2;
        float headerY = view.GridTop(theme) + (grid.HeaderHeight / 2);

        window.Visual.SimulateMouseDown(new Point<Pixels>(Px(edgeX), Px(headerY)));
        window.Visual.SimulateMouseMove(new Point<Pixels>(Px(edgeX + 30), Px(headerY)), MouseButton.Left);
        window.Visual.SimulateMouseMove(new Point<Pixels>(Px(edgeX + 60), Px(headerY)), MouseButton.Left);
        window.Visual.SimulateMouseUp(new Point<Pixels>(Px(edgeX + 60), Px(headerY)));
        window.DrawIfDirty();
        Assert.Equal(fitted + 60, grid.Sizing.Widths[1], 0.5f);
        Assert.True(grid.Sizing.IsUserSet(1));
        Assert.Equal(-1, grid.SortColumn);

        float newEdge = ExplorerView.ContentLeft(theme) + grid.GutterWidth + grid.Sizing.Left(2) - 2;
        window.Visual.SimulateMouseDown(new Point<Pixels>(Px(newEdge), Px(headerY)));
        window.Visual.SimulateMouseUp(new Point<Pixels>(Px(newEdge), Px(headerY)));
        window.Visual.SimulateEvent(new MouseDownEvent(MouseButton.Left, new Point<Pixels>(Px(newEdge), Px(headerY)), Modifiers.None, 2));
        window.Visual.SimulateMouseUp(new Point<Pixels>(Px(newEdge), Px(headerY)));
        Assert.False(grid.Sizing.IsUserSet(1));
        Assert.Equal(fitted, grid.Sizing.Widths[1], 0.5f);
        Assert.Equal(-1, grid.SortColumn);
    }

    [Fact]
    public void GridVirtualizesRowsAndScrolls()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window, ExplorerView view) = OpenDemo();
        window.RootView.Update(cx.App, (v, c) => v.OpenRelation("order_items", c));
        cx.RunUntilParked();
        window.DrawIfDirty();
        ResultsGrid grid = view.Grid.Read(cx.App);
        Assert.Equal(ExplorerView.BrowseLimit, grid.RowCount);
        Range visible = grid.VisibleRows();
        Assert.Equal(0, visible.Start.Value);
        Assert.InRange(visible.End.Value, 5, 30);

        float y = view.GridTop(Theme.For(window.Window)) + grid.HeaderHeight + 100;
        window.SimulateScroll(new Point<Pixels>(Px(600), Px(y)), new Point<Pixels>(Px(0), Px(-grid.RowHeight * 10)));
        window.DrawIfDirty();
        Assert.Equal(grid.RowHeight * 10, grid.ScrollY);
        Assert.Equal(10, grid.VisibleRows().Start.Value);
    }

    [Fact]
    public void OpenPopoverOpensATypedPathAndReportsErrors()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window, ExplorerView view) = OpenDemo(AfterOpen.Nothing);
        window.SimulateKeystrokes("secondary-o");
        window.DrawIfDirty();
        Assert.True(view.OpenPopoverVisible);
        TextField field = view.PathField.Read(cx.App);
        Assert.True(field.FocusHandle.IsFocused(window.Window));
        Assert.Equal(view.Session!.Path, field.Content);

        string missing = Path.Combine(demo.Directory, "missing.sqlite");
        window.SimulateInput(missing);
        window.SimulateKeystrokes("enter");
        cx.RunUntilParked();
        Assert.Contains("No such file", view.OpenError, StringComparison.Ordinal);
        Assert.True(view.OpenPopoverVisible);

        string other = demo.Copy();
        window.SimulateKeystrokes("secondary-a");
        window.SimulateInput(other);
        window.SimulateKeystrokes("enter");
        cx.RunUntilParked();
        Assert.False(view.OpenPopoverVisible);
        Assert.Null(view.OpenError);
        Assert.Equal(other, view.Session.Path);
        Assert.Equal("categories", view.SelectedRelation);

        window.SimulateKeystrokes("secondary-o");
        Assert.True(view.OpenPopoverVisible);
        window.SimulateKeystrokes("escape");
        Assert.False(view.OpenPopoverVisible);
    }

    [Fact]
    public void HistoryEntriesReloadIntoTheEditor()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window, ExplorerView view) = OpenDemo();
        window.RootView.Update(cx.App, (v, c) => v.OpenRelation("orders", c));
        cx.RunUntilParked();
        Assert.Equal(2, view.History.Count);
        window.RootView.Update(cx.App, (v, c) =>
        {
            v.Panel = BottomPanel.History;
            c.Notify();
        });
        window.DrawIfDirty();
        window.RootView.Update(cx.App, (v, c) => v.LoadHistory(v.History.Entries[1], run: true, c));
        cx.RunUntilParked();
        Assert.Equal("SELECT * FROM categories LIMIT 500;", EditorText(cx, view));
        Assert.Equal(BottomPanel.Results, view.Panel);
        Assert.Equal("SELECT * FROM categories LIMIT 500;", view.History.Entries[0].Sql);
    }

    [Fact]
    public void EditorUndoAndWordMovesThroughKeyBindings()
    {
        (TestAppContext cx, TestWindowHandle<ExplorerView> window, ExplorerView view) = OpenDemo(AfterOpen.Nothing);
        window.SimulateInput("SELECT 1");
        window.SimulateKeystrokes("secondary-z");
        Assert.Equal("SELECT ", EditorText(cx, view));
        window.SimulateKeystrokes("secondary-shift-z");
        Assert.Equal("SELECT 1", EditorText(cx, view));
        window.SimulateKeystrokes(OperatingSystem.IsMacOS() ? "alt-shift-left" : "ctrl-shift-left");
        window.SimulateInput("42");
        Assert.Equal("SELECT 42", EditorText(cx, view));
    }

    [Fact]
    public void PathArgumentSkipsOptions()
    {
        Assert.Null(ExplorerView.PathArgument(["--dark", "--screenshot", "out.png"]));
        Assert.Equal("db.sqlite", ExplorerView.PathArgument(["--screenshot", "out.png", "db.sqlite"]));
        Assert.Equal("db.sqlite", ExplorerView.PathArgument(["--style", "windows", "--state", "edit", "db.sqlite"]));
        Assert.Null(ExplorerView.PathArgument(["--style", "windows", "--state", "edit"]));
    }
}
