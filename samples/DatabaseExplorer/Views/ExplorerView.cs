using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Gpui.Samples.DatabaseExplorer;

public sealed record RunQuery : IAction;
public sealed record OpenDatabase : IAction;
public sealed record CloseOverlay : IAction;
public sealed record Quit : IAction;

/// <summary>What happens once a database has opened.</summary>
public enum AfterOpen : byte
{
    Nothing,
    /// <summary>Open the first table, as clicking it in the sidebar would.</summary>
    BrowseFirstTable,
    /// <summary>Put <see cref="ExplorerView.DefaultQuery"/> in the editor and run it (the demo).</summary>
    RunDefaultQuery,
}

/// <summary>Which panel the lower half shows.</summary>
public enum BottomPanel : byte
{
    Results,
    History,
}

/// <summary>A collapsible group in the schema sidebar.</summary>
public enum SidebarGroup : byte
{
    Tables,
    Views,
    Indexes,
}

/// <summary>
/// The explorer window (port of cellar's workspace shell, narrowed to one SQLite connection): the schema sidebar,
/// the query editor, the results grid or query history, and a status bar. Database work (opening, introspection,
/// queries) runs on the background executor; results come back to the foreground to update the views.
/// </summary>
public sealed class ExplorerView : IRender<ExplorerView>
{
    /// <summary>Rows a query from the editor reads at most (the grid virtualizes; this bounds memory).</summary>
    public const int MaxRows = 10_000;
    /// <summary>Rows opening a table shows (<c>SELECT * FROM t LIMIT 500</c>).</summary>
    public const int BrowseLimit = 500;
    public const float MinEditorHeight = 80;

    public const string DefaultQuery = """
        -- Latest orders and their customers (Ctrl/Cmd+Enter runs the query)
        SELECT o.id, c.first_name || ' ' || c.last_name AS customer, c.country,
               o.status, o.total, o.ordered_at, o.shipped_at, o.note
        FROM orders o
        JOIN customers c ON c.id = o.customer_id
        ORDER BY o.ordered_at DESC
        LIMIT 200;
        """;

    public ExplorerView(Entity<CodeEditor> editor, Entity<CodeEditor> pathField, Entity<ResultsGrid> grid, FocusHandle focusHandle)
    {
        Editor = editor;
        PathField = pathField;
        Grid = grid;
        FocusHandle = focusHandle;
    }

    public Entity<CodeEditor> Editor { get; }
    public Entity<CodeEditor> PathField { get; }
    public Entity<ResultsGrid> Grid { get; }
    public FocusHandle FocusHandle { get; }

    public SqliteSession? Session { get; private set; }
    public SchemaInfo? Schema { get; private set; }
    public QueryHistory History { get; } = new();
    public QueryResult? LastResult { get; private set; }
    public QueryError? LastError { get; private set; }
    /// <summary>The SQL of the last run (shown in the results header).</summary>
    public string? LastSql { get; private set; }
    public bool Running { get; private set; }
    public bool Opening { get; private set; }
    /// <summary>Why the last open failed (shown in the open popover and status bar).</summary>
    public string? OpenError { get; private set; }
    public BottomPanel Panel { get; set; } = BottomPanel.Results;
    public bool OpenPopoverVisible { get; private set; }
    public float EditorHeight { get; private set; } = 210;
    /// <summary>The table or view last opened from the sidebar.</summary>
    public string? SelectedRelation { get; private set; }

    private readonly HashSet<SidebarGroup> _collapsedGroups = [SidebarGroup.Indexes];
    private readonly HashSet<string> _expandedRelations = new(StringComparer.Ordinal);
    private bool _draggingSplitter;
    private float _splitterStartY, _splitterStartHeight;
    private int _runGeneration;
    private bool _refocusEditor;

    // ---- Opening ---------------------------------------------------------------------------------------

    /// <summary>Opens <paramref name="path"/> in the background, replacing the current database when it succeeds.</summary>
    public Task Open(string path, Context<ExplorerView> cx, AfterOpen thenRun = AfterOpen.Nothing)
    {
        Opening = true;
        OpenError = null;
        cx.Notify();
        return cx.Spawn(async (self, acx) =>
        {
            (SqliteSession? session, SchemaInfo? schema, string? error) = await acx.BackgroundExecutor.SpawnBlocking(() => OpenAndIntrospect(path));
            acx.Update(self, (view, vcx) => view.FinishOpen(session, schema, error, thenRun, vcx));
        });
    }

    /// <summary>Creates the demo database if needed, then opens it.</summary>
    public Task OpenDemo(Context<ExplorerView> cx, AfterOpen thenRun = AfterOpen.RunDefaultQuery)
    {
        Opening = true;
        cx.Notify();
        return cx.Spawn(async (self, acx) =>
        {
            (SqliteSession? session, SchemaInfo? schema, string? error) = await acx.BackgroundExecutor.SpawnBlocking(() =>
            {
                try
                {
                    return OpenAndIntrospect(DemoDatabase.EnsureCreated(DemoDatabase.DefaultPath));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException)
                {
                    return (null, null, e.Message);
                }
            });
            acx.Update(self, (view, vcx) => view.FinishOpen(session, schema, error, thenRun, vcx));
        });
    }

    private static (SqliteSession?, SchemaInfo?, string?) OpenAndIntrospect(string path)
    {
        try
        {
            SqliteSession session = SqliteSession.Open(path.Trim().Trim('"'));
            try
            {
                return (session, session.LoadSchema(), null);
            }
            catch
            {
                session.Dispose();
                throw;
            }
        }
        catch (FileNotFoundException e)
        {
            return (null, null, e.Message);
        }
        catch (SqliteException e)
        {
            return (null, null, e.SqliteErrorCode == 26 ? $"Not a SQLite database: {path}" : SqliteSession.CleanMessage(e));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return (null, null, e.Message);
        }
    }

    private void FinishOpen(SqliteSession? session, SchemaInfo? schema, string? error, AfterOpen thenRun, Context<ExplorerView> cx)
    {
        Opening = false;
        if (session is null || schema is null)
        {
            OpenError = error ?? "Could not open the database.";
            cx.Notify();
            return;
        }
        Session?.Dispose();
        Session = session;
        Schema = schema;
        OpenError = null;
        if (OpenPopoverVisible)
        {
            // The popover's field had focus; give it back to the editor on the next render (no window here).
            OpenPopoverVisible = false;
            _refocusEditor = true;
        }
        LastResult = null;
        LastError = null;
        SelectedRelation = null;
        _expandedRelations.Clear();
        Grid.Update(cx, (grid, _) => grid.Clear());
        switch (thenRun)
        {
            case AfterOpen.RunDefaultQuery:
                _expandedRelations.Add("orders");
                Editor.Update(cx, (editor, ecx) => editor.SetText(DefaultQuery, ecx));
                Run(DefaultQuery, cx);
                break;
            case AfterOpen.BrowseFirstTable when schema.Tables.Count > 0:
                OpenRelation(schema.Tables[0].Name, cx);
                break;
            case AfterOpen.BrowseFirstTable:
            case AfterOpen.Nothing:
                break;
        }
        cx.Notify();
    }

    /// <summary>Re-reads the schema (after DDL or DML changed objects or row counts).</summary>
    public Task RefreshSchema(Context<ExplorerView> cx)
    {
        if (Session is not { } session)
        {
            return Task.CompletedTask;
        }
        return cx.Spawn(async (self, acx) =>
        {
            SchemaInfo? schema = await acx.BackgroundExecutor.SpawnBlocking<SchemaInfo?>(() =>
            {
                try
                {
                    return session.LoadSchema();
                }
                catch (SqliteException)
                {
                    return null;
                }
            });
            acx.Update(self, (view, vcx) =>
            {
                if (schema is not null && ReferenceEquals(view.Session, session))
                {
                    view.Schema = schema;
                    vcx.Notify();
                }
            });
        });
    }

    /// <summary>Shows the system open dialog and opens the chosen file.</summary>
    public void Browse(Context<ExplorerView> cx)
    {
        Task<IReadOnlyList<string>?> prompt = cx.App.PromptForPaths(new PathPromptOptions { Files = true, Directories = false, Multiple = false, Prompt = "Open" });
        _ = cx.Spawn(async (self, acx) =>
        {
            IReadOnlyList<string>? paths = await prompt;
            if (paths is [{ } path, ..])
            {
                acx.Update(self, (view, vcx) =>
                {
                    view.PathField.Update(vcx, (field, fcx) => field.SetText(path, fcx));
                    _ = view.Open(path, vcx, AfterOpen.BrowseFirstTable);
                });
            }
        });
    }

    // ---- Running -------------------------------------------------------------------------------------

    /// <summary>Runs the editor's selection, or all of its text.</summary>
    public void RunEditor(Context<ExplorerView> cx)
    {
        TextBuffer buffer = Editor.Read(cx.App).Buffer;
        string sql = buffer.HasSelection ? buffer.SelectedText : buffer.Text;
        if (SelectedRelation is { } relation && sql.Trim() != SqliteSession.BrowseQuery(relation, BrowseLimit))
        {
            // The editor no longer shows the opened table: drop its highlight in the sidebar and titlebar.
            SelectedRelation = null;
        }
        Run(sql, cx);
    }

    /// <summary>Runs <paramref name="sql"/> in the background and shows its result.</summary>
    public Task Run(string sql, Context<ExplorerView> cx, int maxRows = MaxRows)
    {
        if (Session is not { } session || string.IsNullOrWhiteSpace(sql))
        {
            return Task.CompletedTask;
        }
        int generation = ++_runGeneration;
        Running = true;
        Panel = BottomPanel.Results;
        cx.Notify();
        return cx.Spawn(async (self, acx) =>
        {
            SqliteSession.Result result = await acx.BackgroundExecutor.SpawnBlocking(() => session.Execute(sql, maxRows));
            acx.Update(self, (view, vcx) =>
            {
                if (generation == view._runGeneration && ReferenceEquals(view.Session, session))
                {
                    view.FinishRun(sql, result, vcx);
                }
            });
        });
    }

    private void FinishRun(string sql, SqliteSession.Result result, Context<ExplorerView> cx)
    {
        Running = false;
        LastSql = sql;
        if (result.Value is { } value)
        {
            LastResult = value;
            LastError = null;
            Grid.Update(cx, (grid, gcx) => grid.SetResult(value, gcx.App));
            History.Add(new QueryHistoryEntry(sql, DateTimeOffset.Now, value.Elapsed, true, value.HasRows ? value.Rows.Count : Math.Max(0, value.RowsAffected), null));
            if (!value.HasRows || value.Statements > 1)
            {
                _ = RefreshSchema(cx);
            }
        }
        else if (result.Error is { } error)
        {
            LastError = error;
            History.Add(new QueryHistoryEntry(sql, DateTimeOffset.Now, error.Elapsed, false, null, error.Message));
        }
        cx.Notify();
    }

    /// <summary>Opens a table or view: puts its browse query in the editor and runs it (cellar's table tab).</summary>
    public void OpenRelation(string name, Context<ExplorerView> cx)
    {
        SelectedRelation = name;
        string sql = SqliteSession.BrowseQuery(name, BrowseLimit);
        Editor.Update(cx, (editor, ecx) => editor.SetText(sql, ecx));
        Run(sql, cx);
    }

    /// <summary>Loads a history entry into the editor; <paramref name="run"/> also runs it.</summary>
    public void LoadHistory(QueryHistoryEntry entry, bool run, Context<ExplorerView> cx)
    {
        Editor.Update(cx, (editor, ecx) => editor.SetText(entry.Sql, ecx));
        if (run)
        {
            Run(entry.Sql, cx);
        }
        cx.Notify();
    }

    public void ToggleGroup(SidebarGroup group)
    {
        if (!_collapsedGroups.Remove(group))
        {
            _collapsedGroups.Add(group);
        }
    }

    public bool IsGroupExpanded(SidebarGroup group) => !_collapsedGroups.Contains(group);

    public void ToggleRelation(string name)
    {
        if (!_expandedRelations.Remove(name))
        {
            _expandedRelations.Add(name);
        }
    }

    public bool IsRelationExpanded(string name) => _expandedRelations.Contains(name);

    public void ShowOpenPopover(bool visible, Window window, Context<ExplorerView> cx)
    {
        OpenPopoverVisible = visible;
        if (visible)
        {
            if (Session is { } session && PathField.Read(cx.App).Text.Length == 0)
            {
                PathField.Update(cx, (field, fcx) => field.SetText(session.Path, fcx));
            }
            window.Focus(PathField.Read(cx.App).FocusHandle);
            PathField.Update(cx, (field, _) => field.Buffer.SelectAll());
        }
        else
        {
            window.Focus(Editor.Read(cx.App).FocusHandle);
        }
        cx.Notify();
    }

    // ---- Render --------------------------------------------------------------------------------------

    public IIntoElement Render(Window window, Context<ExplorerView> cx)
    {
        Theme theme = Theme.For(window);
        if (_refocusEditor)
        {
            _refocusEditor = false;
            window.Focus(Editor.Read(cx.App).FocusHandle);
        }
        Div body = Div()
            .Flex()
            .FlexCol()
            .SizeFull()
            .Child(Div()
                .Flex()
                .FlexRow()
                .Flex1()
                .MinH0()
                .Child(Sidebar.Render(this, theme, cx))
                .Child(Content(window, theme, cx)))
            .Child(StatusBar(theme));

        return Div()
            .WithId("explorer")
            .KeyContext("Explorer")
            .TrackFocus(FocusHandle)
            .SizeFull()
            .OnAction(cx.Listener<RunQuery>((v, _, _, c) => v.RunEditor(c)))
            .OnAction(cx.Listener<OpenDatabase>((v, _, w, c) => v.ShowOpenPopover(!v.OpenPopoverVisible, w, c)))
            .OnAction(cx.Listener<CloseOverlay>((v, _, w, c) =>
            {
                if (v.OpenPopoverVisible)
                {
                    v.ShowOpenPopover(false, w, c);
                }
            }))
            .OnMouseMove(cx.Listener<MouseMoveEvent>((v, e, _, c) =>
            {
                if (v._draggingSplitter && e.Dragging)
                {
                    v.EditorHeight = Math.Max(MinEditorHeight, v._splitterStartHeight + (e.Position.Y.Value - v._splitterStartY));
                    c.Notify();
                }
                else
                {
                    v._draggingSplitter = false;
                }
            }))
            .OnMouseUp(MouseButton.Left, cx.Listener<MouseUpEvent>((v, _, _, _) => v._draggingSplitter = false))
            .Child(WindowChrome.Frame(window, cx.App, theme, body, Titlebar(window, theme, cx)))
            .When(OpenPopoverVisible, d => d.Child(OpenPopover(window, theme, cx)));
    }

    private Div Titlebar(Window window, Theme theme, Context<ExplorerView> cx)
    {
        string title = Session?.DisplayName ?? (Opening ? "Opening…" : "No database");
        Div center = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(6))
            .Child(Icons.Icon(Icons.Database, theme.SecondaryText, 14))
            .Child(Div().FontWeight(FontWeight.Semibold).Child(title))
            .When(SelectedRelation is not null, d => d
                .Child(Icons.Icon(Icons.ChevronRight, theme.TertiaryText, 12))
                .Child(Div().TextColor(theme.SecondaryText).Child(SelectedRelation!)));
        string shortcut = OperatingSystem.IsMacOS() ? "⌘↩" : "Ctrl+↩";
        Div trailing = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(8))
            .Child(Controls.Button("open-button", theme, "Open…", Icons.Folder, ButtonStyle.Plain,
                cx.Listener<ClickEvent>((v, _, w, c) => v.ShowOpenPopover(!v.OpenPopoverVisible, w, c))))
            .Child(Controls.Button("run-button", theme, Running ? "Running…" : "Run", Icons.Play, ButtonStyle.Primary,
                cx.Listener<ClickEvent>((v, _, _, c) => v.RunEditor(c)), enabled: Session is not null && !Running, shortcut: shortcut));
        return WindowChrome.Titlebar(window, cx.App, theme, center, trailing);
    }

    private Div Content(Window window, Theme theme, Context<ExplorerView> cx)
    {
        return Div()
            .Flex()
            .FlexCol()
            .Flex1()
            .MinW0()
            .Bg(theme.Surface)
            .Child(Div()
                .WithId("editor-pane")
                .Flex()
                .FlexCol()
                .H(Px(EditorHeight))
                .FlexShrink0()
                .Bg(theme.Surface)
                .Child(Editor.AsView()))
            .Child(Div()
                .WithId("splitter")
                .Relative()
                .H(Px(1))
                .FlexShrink0()
                .Bg(theme.Separator)
                .Child(Div()
                    .WithId("splitter-handle")
                    .Absolute()
                    .Left(Px(0))
                    .Right(Px(0))
                    .Top(Px(-3))
                    .H(Px(7))
                    .Cursor(CursorStyle.ResizeUpDown)
                    .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((v, e, _, _) =>
                    {
                        v._draggingSplitter = true;
                        v._splitterStartY = e.Position.Y.Value;
                        v._splitterStartHeight = v.EditorHeight;
                    }))))
            .Child(ResultsToolbar(theme, cx))
            .Child(Div()
                .Flex()
                .FlexCol()
                .Flex1()
                .MinH0()
                .Child(Panel switch
                {
                    BottomPanel.Results => ResultsPanel(theme),
                    BottomPanel.History => HistoryPanel.Render(this, theme, cx),
                }));
    }

    private Div ResultsToolbar(Theme theme, Context<ExplorerView> cx)
    {
        string historyLabel = History.Count > 0 ? $"History  {History.Count}" : "History";
        Div toolbar = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(10))
            .H(Px(36))
            .FlexShrink0()
            .Px(Px(10))
            .Bg(theme.WindowBackground)
            .BorderB1()
            .BorderColor(theme.Separator)
            .Child(Controls.Segmented("panel-tabs", theme, ["Results", historyLabel], (int)Panel,
                (index, _, app) => cx.WeakEntity.Update(app, (v, c) =>
                {
                    v.Panel = (BottomPanel)index;
                    c.Notify();
                })))
            .Child(Div().Flex1());
        if (Panel == BottomPanel.Results && LastResult is { HasRows: true } result)
        {
            toolbar = toolbar.Child(Div()
                .TextSize(Px(Theme.TextSmall))
                .TextColor(theme.SecondaryText)
                .Child($"{result.Columns.Count} columns · {RowsText(result)}"));
        }
        else if (Panel == BottomPanel.History && History.Count > 0)
        {
            toolbar = toolbar.Child(Div()
                .WithId("clear-history")
                .TextSize(Px(Theme.TextSmall))
                .TextColor(theme.Accent)
                .CursorPointer()
                .OnClick(cx.Listener<ClickEvent>((v, _, _, c) =>
                {
                    v.History.Clear();
                    c.Notify();
                }))
                .Child("Clear"));
        }
        return toolbar;
    }

    internal static string RowsText(QueryResult result)
    {
        string rows = result.Rows.Count == 1 ? "1 row" : $"{result.Rows.Count.ToString("N0", CultureInfo.InvariantCulture)} rows";
        return result.Truncated ? $"first {rows}" : rows;
    }

    private IIntoElement ResultsPanel(Theme theme)
    {
        if (LastError is { } error)
        {
            return Div()
                .Flex()
                .FlexCol()
                .SizeFull()
                .P(Px(16))
                .Child(Div()
                    .Flex()
                    .FlexRow()
                    .Gap(Px(10))
                    .P(Px(12))
                    .Rounded(Px(Theme.RadiusLarge))
                    .Bg(theme.Red with { A = theme.IsDark ? 0.14f : 0.08f })
                    .Border1()
                    .BorderColor(theme.Red with { A = 0.3f })
                    .Child(Div().Pt(Px(1)).Child(Icons.Icon(Icons.Warning, theme.Red, 16)))
                    .Child(Div()
                        .Flex()
                        .FlexCol()
                        .Gap(Px(2))
                        .Flex1()
                        .MinW0()
                        .Child(Div().FontWeight(FontWeight.Semibold).Child("Query failed"))
                        .Child(Div().TextColor(theme.SecondaryText).Child(error.Message))));
        }
        if (LastResult is { } result && !result.HasRows)
        {
            string message = result.RowsAffected > 0
                ? $"{result.RowsAffected.ToString("N0", CultureInfo.InvariantCulture)} {(result.RowsAffected == 1 ? "row" : "rows")} affected"
                : "Statement executed";
            return Placeholder(theme, Icons.Check, theme.Green, message, $"{result.Statements} {(result.Statements == 1 ? "statement" : "statements")} in {FormatElapsed(result.Elapsed)}");
        }
        if (LastResult is null)
        {
            return Running
                ? Placeholder(theme, Icons.Clock, theme.TertiaryText, "Running…", "")
                : Placeholder(theme, Icons.Grid, theme.TertiaryText, "No results yet", "Click a table in the sidebar, or write a query and press Run.");
        }
        return Grid.AsView();
    }

    private static Div Placeholder(Theme theme, byte[] icon, Hsla iconColor, string title, string detail) =>
        Div()
            .Flex()
            .FlexCol()
            .ItemsCenter()
            .JustifyCenter()
            .Gap(Px(6))
            .SizeFull()
            .Child(Icons.Icon(icon, iconColor, 28))
            .Child(Div().Mt(Px(4)).TextSize(Px(Theme.TextHeadline)).FontWeight(FontWeight.Semibold).Child(title))
            .When(detail.Length > 0, d => d.Child(Div().TextColor(theme.SecondaryText).Child(detail)));

    public static string FormatElapsed(TimeSpan elapsed) =>
        elapsed.TotalMilliseconds < 10
            ? $"{elapsed.TotalMilliseconds.ToString("0.0", CultureInfo.InvariantCulture)} ms"
            : elapsed.TotalSeconds < 10
                ? $"{elapsed.TotalMilliseconds.ToString("N0", CultureInfo.InvariantCulture)} ms"
                : $"{elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s";

    private Div StatusBar(Theme theme)
    {
        Div left = Div().Flex().FlexRow().ItemsCenter().Gap(Px(6)).MinW0();
        if (Session is { } session)
        {
            left = left
                .Child(Div().Size(Px(7)).RoundedFull().Bg(theme.Green))
                .Child(Div().TextColor(theme.Text).Child(session.DisplayName))
                .Child(Div().TextColor(theme.TertiaryText).Child("·"))
                .Child(Div().Child($"SQLite {session.SqliteVersion}"))
                .When(Schema is not null, d => d
                    .Child(Div().TextColor(theme.TertiaryText).Child("·"))
                    .Child(Div().Child($"{Schema!.Tables.Count} tables, {Schema.Views.Count} views")));
        }
        else
        {
            left = left.Child(Div().Size(Px(7)).RoundedFull().Bg(OpenError is null ? theme.TertiaryText : theme.Red))
                .Child(Div().Truncate().Child(OpenError ?? (Opening ? "Opening…" : "No database")));
        }

        Div right = Div().Flex().FlexRow().ItemsCenter().Gap(Px(6)).FlexShrink0();
        if (Running)
        {
            right = right.Child("Running…");
        }
        else if (LastError is { } error)
        {
            right = right.Child(Icons.Icon(Icons.Warning, theme.Red, 12)).Child(Div().TextColor(theme.Red).Child("Error"))
                .Child(Div().TextColor(theme.TertiaryText).Child("·")).Child(FormatElapsed(error.Elapsed));
        }
        else if (LastResult is { } result)
        {
            right = right
                .Child(Icons.Icon(Icons.Check, theme.Green, 12))
                .Child(result.HasRows ? RowsText(result) : $"{Math.Max(0, result.RowsAffected).ToString("N0", CultureInfo.InvariantCulture)} affected")
                .Child(Div().TextColor(theme.TertiaryText).Child("·"))
                .Child(FormatElapsed(result.Elapsed));
        }

        return Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .JustifyBetween()
            .Gap(Px(12))
            .H(Px(24))
            .FlexShrink0()
            .Px(Px(12))
            .BorderT1()
            .BorderColor(theme.Separator)
            .Bg(theme.WindowBackground)
            .TextSize(Px(Theme.TextSmall))
            .TextColor(theme.SecondaryText)
            .Child(left)
            .Child(right);
    }

    private IIntoElement OpenPopover(Window window, Theme theme, Context<ExplorerView> cx)
    {
        bool fieldFocused = PathField.Read(cx.App).FocusHandle.IsFocused(window);
        Div popover = Div()
            .WithId("open-popover")
            .Flex()
            .FlexCol()
            .Gap(Px(10))
            .W(Px(420))
            .P(Px(14))
            .Rounded(Px(Theme.RadiusLarge))
            .Bg(theme.Surface)
            .Border1()
            .BorderColor(theme.Border)
            .Shadow(theme.PopoverShadow)
            .TextColor(theme.Text)
            .FontFamily(Theme.FontFamily)
            .TextSize(Px(Theme.TextBody))
            .Occlude()
            .OnMouseDownOut(cx.Listener<MouseDownEvent>((v, _, w, c) => v.ShowOpenPopover(false, w, c)))
            .Child(Div().TextSize(Px(Theme.TextHeadline)).FontWeight(FontWeight.Semibold).Child("Open Database"))
            .Child(Div().TextColor(theme.SecondaryText).TextSize(Px(12)).Child("Path to a SQLite file (.sqlite, .db). Press Return to open."))
            .Child(Controls.Field(theme, fieldFocused, PathField.AsView()))
            .When(OpenError is not null, d => d.Child(Div()
                .Flex()
                .FlexRow()
                .ItemsCenter()
                .Gap(Px(6))
                .TextSize(Px(12))
                .TextColor(theme.Red)
                .Child(Icons.Icon(Icons.Warning, theme.Red, 12))
                .Child(Div().MinW0().Truncate().Child(OpenError!))))
            .Child(Div()
                .Flex()
                .FlexRow()
                .ItemsCenter()
                .Gap(Px(8))
                .Child(Controls.Button("demo-button", theme, "Demo Database", Icons.Database, ButtonStyle.Plain,
                    cx.Listener<ClickEvent>((v, _, _, c) => v.OpenDemo(c))))
                .Child(Div().Flex1())
                .Child(Controls.Button("browse-button", theme, "Browse…", null, ButtonStyle.Plain,
                    cx.Listener<ClickEvent>((v, _, _, c) => v.Browse(c))))
                .Child(Controls.Button("open-confirm", theme, Opening ? "Opening…" : "Open", null, ButtonStyle.Primary,
                    cx.Listener<ClickEvent>((v, _, _, c) => v.OpenFromField(c)), enabled: !Opening)));
        return Deferred(Anchored()
                .PositionMode(AnchoredPositionMode.Window)
                .Position(new Point<Pixels>(window.ViewportSize.Width - Px(10), Px(Theme.TitlebarHeight + 4)))
                .WithAnchor(Gpui.Anchor.TopRight)
                .SnapToWindowWithMargin(Edges<Pixels>.All(Px(8)))
                .Child(popover))
            .WithPriority(1);
    }

    /// <summary>Opens the path typed in the open popover's field.</summary>
    public void OpenFromField(Context<ExplorerView> cx)
    {
        string path = PathField.Read(cx.App).Text.Trim();
        if (path.Length == 0)
        {
            OpenError = "Type the path of a SQLite file.";
            cx.Notify();
            return;
        }
        _ = Open(path, cx, AfterOpen.BrowseFirstTable);
    }

    // ---- Startup -------------------------------------------------------------------------------------

    public static void BindKeys(App cx)
    {
        CodeEditor.BindKeys(cx);
        ResultsGrid.BindKeys(cx);
        cx.BindKeys(
            KeyBinding.Create("secondary-enter", new RunQuery()),
            KeyBinding.Create("secondary-o", new OpenDatabase()),
            KeyBinding.Create("escape", new CloseOverlay()),
            KeyBinding.Create("secondary-q", new Quit()));
        cx.OnAction<Quit>((_, app) => app.Quit());
    }

    public static Entity<ExplorerView> Build(Window window, App cx)
    {
        Entity<CodeEditor> editor = cx.New(() => new CodeEditor(cx.FocusHandle(), EditorMode.Sql, "", "Write SQL here…"));
        Entity<CodeEditor> pathField = cx.New(() => new CodeEditor(cx.FocusHandle(), EditorMode.SingleLine, "", "/path/to/database.sqlite"));
        Entity<ResultsGrid> grid = cx.New(() => new ResultsGrid(cx.FocusHandle()));
        Entity<ExplorerView> view = cx.New(() => new ExplorerView(editor, pathField, grid, cx.FocusHandle()));
        cx.Subscribe<CodeEditor, EditorSubmitted>(pathField, (_, _, app) => view.Update(app, (v, c) => v.OpenFromField(c))).Detach();
        window.Focus(editor.Read(cx).FocusHandle);
        return view;
    }

    /// <summary>The database path given on the command line (the first argument that isn't an option).</summary>
    public static string? PathArgument(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--screenshot")
            {
                i++;
                continue;
            }
            if (!args[i].StartsWith("--", StringComparison.Ordinal))
            {
                return args[i];
            }
        }
        return null;
    }

    public static void Launch(App cx, string[] args)
    {
        BindKeys(cx);
        string? path = PathArgument(args);
        Task<WindowHandle<ExplorerView>> opening = cx.OpenWindow(SampleApp.WindowOptions(cx, "Database Explorer", 1180, 760, 720, 460), Build);
        _ = cx.Spawn(async acx =>
        {
            WindowHandle<ExplorerView> window = await opening;
            acx.Update(app =>
            {
                Entity<ExplorerView> view = window.RootView(app);
                view.Update(app, (v, c) =>
                {
                    if (path is null)
                    {
                        _ = v.OpenDemo(c);
                    }
                    else
                    {
                        _ = v.Open(path, c, AfterOpen.BrowseFirstTable);
                    }
                });
                app.Activate(true);
            });
        });
    }
}
