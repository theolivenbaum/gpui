using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Gpui.Samples.DatabaseExplorer;

public sealed record RunQuery : IAction;
public sealed record OpenDatabase : IAction;
public sealed record CloseOverlay : IAction;
public sealed record CommitEdits : IAction;
public sealed record ExportResults : IAction;
public sealed record FocusFilter : IAction;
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
/// the query editor, the results grid (filter, cell editing with commit/revert, CSV export) or the saved query
/// history, and a status bar, in the shared window chrome (a macOS unified toolbar, or the Windows 11 caption row and
/// command bar). Database and file work (opening, introspection, queries, commits, exports, history saves) runs on
/// the background executor; results come back to the foreground to update the views.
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

    public ExplorerView(Entity<CodeEditor> editor, Entity<TextField> pathField, Entity<TextField> filterField, Entity<ResultsGrid> grid,
        FocusHandle focusHandle, HistoryStore? historyStore)
    {
        Editor = editor;
        PathField = pathField;
        FilterField = filterField;
        Grid = grid;
        FocusHandle = focusHandle;
        HistoryStore = historyStore;
    }

    public Entity<CodeEditor> Editor { get; }
    public Entity<TextField> PathField { get; }
    public Entity<TextField> FilterField { get; }
    public Entity<ResultsGrid> Grid { get; }
    public FocusHandle FocusHandle { get; }
    /// <summary>Where the history is saved between runs (none in screenshots).</summary>
    public HistoryStore? HistoryStore { get; }

    public SqliteSession? Session { get; private set; }
    public SchemaInfo? Schema { get; private set; }
    public QueryHistory History { get; } = new();
    /// <summary>Whether the saved history has been read (or there is no store).</summary>
    public bool HistoryLoaded { get; private set; }
    public QueryResult? LastResult { get; private set; }
    public QueryError? LastError { get; private set; }
    /// <summary>The SQL of the last run (shown in the results header).</summary>
    public string? LastSql { get; private set; }
    public bool Running { get; private set; }
    public bool Opening { get; private set; }
    /// <summary>Whether pending edits are being written.</summary>
    public bool Committing { get; private set; }
    /// <summary>Why the last commit failed (shown above the grid until the edits change or are reverted).</summary>
    public string? CommitError { get; private set; }
    /// <summary>The outcome of the last commit or export, for the status bar.</summary>
    public string? Notice { get; private set; }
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
    private long _historyGeneration;
    private bool _refocusEditor;
    private bool _closeConfirmed;

    /// <summary>Uncommitted cell edits in the grid.</summary>
    public int PendingEdits(App cx) => Grid.Read(cx).Edits.Count;

    // ---- Layout (for tests and hit testing) ----------------------------------------------------------

    /// <summary>The window chrome's height: the macOS unified toolbar, or the Windows caption row and command bar.</summary>
    public static float ChromeHeight(Theme theme) => theme.IsWindows ? theme.Metrics.TitlebarHeight + theme.Metrics.ToolbarHeight : theme.Metrics.ToolbarHeight;
    /// <summary>The results/history bar's height.</summary>
    public static float ResultsBarHeight(Theme theme) => theme.IsWindows ? 44 : 36;
    /// <summary>Where the content (editor, grid) starts horizontally: after the sidebar (and the Windows layer's edge).</summary>
    public static float ContentLeft(Theme theme) => theme.Metrics.SidebarWidth + (theme.IsWindows ? 1 : 0);
    /// <summary>Where the editor starts vertically (below the Windows layer's top edge).</summary>
    public static float ContentTop(Theme theme) => ChromeHeight(theme) + (theme.IsWindows ? 1 : 0);
    /// <summary>Where the grid's header starts vertically.</summary>
    public float GridTop(Theme theme) => ContentTop(theme) + EditorHeight + 1 + ResultsBarHeight(theme);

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
        Notice = null;
        CommitError = null;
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
    public void Browse(Window window, Context<ExplorerView> cx)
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
                    view.ConfirmDiscardEdits(window, vcx, (v, c) => v.Open(path, c, AfterOpen.BrowseFirstTable));
                });
            }
        });
    }

    /// <summary>Files dropped from the OS file manager: opens the first one (SQLite checks it's a database).</summary>
    public void OpenDropped(IReadOnlyList<string> paths, Window window, Context<ExplorerView> cx)
    {
        if (paths.FirstOrDefault(File.Exists) is not { } path)
        {
            return;
        }
        PathField.Update(cx, (field, fcx) => field.SetText(path, fcx));
        ConfirmDiscardEdits(window, cx, (v, c) => v.Open(path, c, AfterOpen.BrowseFirstTable));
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

    /// <summary>Runs the editor, first asking whether to discard uncommitted edits.</summary>
    public void RequestRun(Window window, Context<ExplorerView> cx) => ConfirmDiscardEdits(window, cx, (v, c) => v.RunEditor(c));

    /// <summary>Opens a table from the sidebar, first asking whether to discard uncommitted edits.</summary>
    public void RequestOpenRelation(string name, Window window, Context<ExplorerView> cx) => ConfirmDiscardEdits(window, cx, (v, c) => v.OpenRelation(name, c));

    /// <summary>
    /// Runs <paramref name="then"/> now when there are no uncommitted edits; otherwise asks (the themed prompt sheet)
    /// and runs it only if the user discards them.
    /// </summary>
    public void ConfirmDiscardEdits(Window window, Context<ExplorerView> cx, Action<ExplorerView, Context<ExplorerView>> then)
    {
        int pending = PendingEdits(cx.App);
        if (pending == 0)
        {
            then(this, cx);
            return;
        }
        Task<int> answer = window.Prompt(PromptLevel.Warning, $"Discard {Plural(pending, "uncommitted change")}?",
            "The results will be replaced, and the changes you haven't committed will be lost.",
            [PromptButton.Ok("Discard Changes"), PromptButton.Cancel()]);
        _ = cx.Spawn(async (self, acx) =>
        {
            if (await answer == 0)
            {
                acx.Update(self, (view, vcx) =>
                {
                    view.Grid.Update(vcx, (grid, gcx) => grid.RevertAll(gcx));
                    then(view, vcx);
                });
            }
        });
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
        Notice = null;
        CommitError = null;
        string? database = Session?.DisplayName;
        if (result.Value is { } value)
        {
            LastResult = value;
            LastError = null;
            Grid.Update(cx, (grid, gcx) => grid.SetResult(value, gcx.App));
            History.Add(new QueryHistoryEntry(sql, DateTimeOffset.Now, value.Elapsed, true, value.HasRows ? value.Rows.Count : Math.Max(0, value.RowsAffected), null, database));
            if (!value.HasRows || value.Statements > 1)
            {
                _ = RefreshSchema(cx);
            }
        }
        else if (result.Error is { } error)
        {
            LastError = error;
            History.Add(new QueryHistoryEntry(sql, DateTimeOffset.Now, error.Elapsed, false, null, error.Message, database));
        }
        SaveHistory(cx);
        cx.Notify();
    }

    /// <summary>Opens a table or view: puts its browse query in the editor and runs it (cellar's table tab).</summary>
    public Task OpenRelation(string name, Context<ExplorerView> cx)
    {
        SelectedRelation = name;
        string sql = SqliteSession.BrowseQuery(name, BrowseLimit);
        Editor.Update(cx, (editor, ecx) => editor.SetText(sql, ecx));
        return Run(sql, cx);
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

    // ---- History persistence -------------------------------------------------------------------------

    /// <summary>Reads the saved history in the background; runs made meanwhile stay on top.</summary>
    public Task LoadSavedHistory(Context<ExplorerView> cx)
    {
        if (HistoryStore is not { } store)
        {
            HistoryLoaded = true;
            return Task.CompletedTask;
        }
        return cx.Spawn(async (self, acx) =>
        {
            List<QueryHistoryEntry> saved = await acx.BackgroundExecutor.SpawnBlocking(store.Load);
            acx.Update(self, (view, vcx) =>
            {
                List<QueryHistoryEntry> recent = [.. view.History.Entries];
                view.History.Load(saved);
                for (int i = recent.Count - 1; i >= 0; i--)
                {
                    view.History.Add(recent[i]);
                }
                view.HistoryLoaded = true;
                if (recent.Count > 0)
                {
                    view.SaveHistory(vcx);
                }
                vcx.Notify();
            });
        });
    }

    /// <summary>Saves the history in the background (the newest save wins).</summary>
    public Task SaveHistory(Context<ExplorerView> cx)
    {
        if (HistoryStore is not { } store || !HistoryLoaded)
        {
            return Task.CompletedTask; // before the saved history is read, a save would drop it; LoadSavedHistory saves after merging
        }
        QueryHistoryEntry[] snapshot = [.. History.Entries];
        long generation = ++_historyGeneration;
        return cx.App.BackgroundExecutor.SpawnBlocking(() => store.Save(snapshot, generation));
    }

    public void ClearHistory(Context<ExplorerView> cx)
    {
        History.Clear();
        SaveHistory(cx);
        cx.Notify();
    }

    // ---- Edits ---------------------------------------------------------------------------------------

    /// <summary>
    /// Writes the grid's pending edits in one transaction (one UPDATE per row, keyed by the table's primary key or
    /// rowid). On success the grid shows the stored values; on failure nothing is written, the edits stay, the row
    /// that failed is marked and the error shows above the grid.
    /// </summary>
    public Task Commit(Context<ExplorerView> cx)
    {
        ResultsGrid grid = Grid.Read(cx.App);
        if (Session is not { } session || grid.Result is not { EditTarget: { } target } result || grid.Edits.Count == 0 || Committing)
        {
            return Task.CompletedTask;
        }
        if (grid.EditingCell is not null)
        {
            Grid.Update(cx, (g, gcx) => g.CommitEdit(gcx));
        }
        List<SqliteSession.RowUpdate>? updates = grid.Edits.Updates(result, target);
        if (updates is null)
        {
            CommitError = "A row's key can't be matched (it is a blob).";
            cx.Notify();
            return Task.CompletedTask;
        }
        int changes = grid.Edits.Count;
        Committing = true;
        CommitError = null;
        cx.Notify();
        return cx.Spawn(async (self, acx) =>
        {
            SqliteSession.EditOutcome outcome = await acx.BackgroundExecutor.SpawnBlocking(() => session.ApplyEdits(target, updates));
            acx.Update(self, (view, vcx) =>
            {
                view.Committing = false;
                if (!ReferenceEquals(view.Grid.Read(vcx.App).Result, result))
                {
                    vcx.Notify();
                    return; // the results were replaced meanwhile
                }
                if (outcome.Stored is { } stored)
                {
                    view.Grid.Update(vcx, (g, gcx) => g.ApplyCommitted(updates, stored, gcx));
                    view.Notice = $"Saved {Plural(changes, "change")} to {target.Table}";
                }
                else
                {
                    view.Grid.Update(vcx, (g, gcx) =>
                    {
                        g.Edits.FailedRow = outcome.FailedRow;
                        gcx.Notify();
                    });
                    view.CommitError = outcome.Error;
                }
                vcx.Notify();
            });
        });
    }

    /// <summary>Drops the grid's pending edits.</summary>
    public void Revert(Context<ExplorerView> cx)
    {
        Grid.Update(cx, (grid, gcx) => grid.RevertAll(gcx));
        CommitError = null;
        cx.Notify();
    }

    // ---- Export --------------------------------------------------------------------------------------

    /// <summary>Asks where to save (the system save dialog) and exports the shown rows there as CSV.</summary>
    public void PromptExport(Context<ExplorerView> cx)
    {
        if (Grid.Read(cx.App).Result is not { HasRows: true })
        {
            return;
        }
        string directory = Session is { } session ? Path.GetDirectoryName(session.Path) ?? "" : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        string name = (SelectedRelation ?? "results") + ".csv";
        Task<string?> prompt = cx.App.PromptForNewPath(directory, name);
        _ = cx.Spawn(async (self, acx) =>
        {
            if (await prompt is { } path)
            {
                acx.Update(self, (view, vcx) => view.ExportCsv(path, vcx));
            }
        });
    }

    /// <summary>
    /// Writes the rows the grid shows (sorted and filtered, with pending edits) to <paramref name="path"/> as CSV, in
    /// the background. The rows are copied first, so the grid can change while the file is written.
    /// </summary>
    public Task ExportCsv(string path, Context<ExplorerView> cx)
    {
        ResultsGrid grid = Grid.Read(cx.App);
        if (grid.Result is not { HasRows: true } result)
        {
            return Task.CompletedTask;
        }
        var rows = new List<CellValue[]>(grid.RowCount);
        foreach (int source in grid.DisplayOrder)
        {
            var row = new CellValue[result.Columns.Count];
            for (int c = 0; c < row.Length; c++)
            {
                row[c] = grid.ShownValue(source, c);
            }
            rows.Add(row);
        }
        IReadOnlyList<ColumnInfo> columns = result.Columns;
        return cx.Spawn(async (self, acx) =>
        {
            string? error = await acx.BackgroundExecutor.SpawnBlocking<string?>(() =>
            {
                try
                {
                    using var writer = new StreamWriter(path, append: false, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                    CsvWriter.Write(writer, columns, rows);
                    return null;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    return e.Message;
                }
            });
            acx.Update(self, (view, vcx) =>
            {
                view.Notice = error is null ? $"Exported {Plural(rows.Count, "row")} to {Path.GetFileName(path)}" : $"Export failed: {error}";
                vcx.Notify();
            });
        });
    }

    // ---- Sidebar state --------------------------------------------------------------------------------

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
            string text = PathField.Read(cx.App).Content;
            if (Session is { } session && text.Length == 0)
            {
                text = session.Path;
            }
            PathField.Update(cx, (field, fcx) => field.SetText(text, null, fcx));
            window.Focus(PathField.Read(cx.App).FocusHandle);
        }
        else
        {
            window.Focus(Editor.Read(cx.App).FocusHandle);
        }
        cx.Notify();
    }

    /// <summary>Opens the path typed in the open popover's field.</summary>
    public void OpenFromField(Window window, Context<ExplorerView> cx)
    {
        string path = PathField.Read(cx.App).Content.Trim();
        if (path.Length == 0)
        {
            OpenError = "Type the path of a SQLite file.";
            cx.Notify();
            return;
        }
        ConfirmDiscardEdits(window, cx, (v, c) => v.Open(path, c, AfterOpen.BrowseFirstTable));
    }

    /// <summary>
    /// The window asks before closing: with uncommitted edits, the prompt offers to discard them (and close) or to
    /// stay. Returns whether the window may close now.
    /// </summary>
    public bool ShouldClose(Window window, Context<ExplorerView> cx)
    {
        int pending = PendingEdits(cx.App);
        if (pending == 0 || _closeConfirmed)
        {
            return true;
        }
        Task<int> answer = window.Prompt(PromptLevel.Warning, $"Close with {Plural(pending, "uncommitted change")}?",
            "The changes you haven't committed will be lost.", [PromptButton.Ok("Discard and Close"), PromptButton.Cancel("Keep Editing")]);
        _ = cx.Spawn(async (self, acx) =>
        {
            if (await answer == 0)
            {
                acx.Update(self, (view, _) => view._closeConfirmed = true);
                acx.Update(app => window.Close());
            }
        });
        return false;
    }

    internal static string Plural(int count, string noun) =>
        $"{count.ToString("N0", CultureInfo.InvariantCulture)} {noun}{(count == 1 ? "" : "s")}";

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
                .Child(Sidebar.Render(this, window, theme, cx))
                .Child(WindowChrome.ContentLayer(theme, Content(window, theme, cx), theme.IsWindows ? ContentCorner.RoundedTopLeft : ContentCorner.Square)))
            .Child(StatusBar(theme));

        return Div()
            .WithId("explorer")
            .KeyContext("Explorer")
            .TrackFocus(FocusHandle)
            .SizeFull()
            .OnAction(cx.Listener<RunQuery>((v, _, w, c) => v.RequestRun(w, c)))
            .OnAction(cx.Listener<OpenDatabase>((v, _, w, c) => v.ShowOpenPopover(!v.OpenPopoverVisible, w, c)))
            .OnAction(cx.Listener<CommitEdits>((v, _, _, c) => v.Commit(c)))
            .OnAction(cx.Listener<ExportResults>((v, _, _, c) => v.PromptExport(c)))
            .OnAction(cx.Listener<FocusFilter>((v, _, w, c) =>
            {
                v.Panel = BottomPanel.Results;
                w.Focus(v.FilterField.Read(c.App).FocusHandle);
                c.Notify();
            }))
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
            .OnDrop<ExternalPaths>((paths, w, app) => cx.WeakEntity.Update(app, (v, c) => v.OpenDropped(paths.Paths, w, c)))
            .DragOver<ExternalPaths>(s => s.Border2().BorderColor(theme.Accent))
            .Child(WindowChrome.Frame(window, cx.App, theme, body, Toolbar(window, theme, cx)))
            .When(OpenPopoverVisible, d => d.Child(OpenPopover(window, theme, cx)));
    }

    private Div Toolbar(Window window, Theme theme, Context<ExplorerView> cx)
    {
        string title = Session?.DisplayName ?? (Opening ? "Opening…" : "No database");
        Div breadcrumb = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(6))
            .MinW0()
            .Child(Controls.Icon(Icons.Database, theme.IsWindows ? theme.Accent : theme.SecondaryText, theme.IsWindows ? 16 : 14))
            .Child(Div().FontWeight(FontWeight.Semibold).Truncate().TextColor(window.IsActive ? theme.Text : theme.TertiaryText).Child(title))
            .When(SelectedRelation is not null, d => d
                .Child(Controls.Icon(Symbol.ChevronRight, theme.TertiaryText, 12))
                .Child(Div().TextColor(theme.SecondaryText).Truncate().Child(SelectedRelation!)));
        ControlState run = Session is not null && !Running ? ControlState.Normal : ControlState.Disabled;
        Div runButton = Controls.Button("run-button", theme, Running ? "Running…" : "Run", cx.Listener<ClickEvent>((v, _, w, c) => v.RequestRun(w, c)),
            Symbol.Play, ButtonKind.Primary, state: run, shortcut: Controls.Shortcut("Ctrl+Enter"), size: theme.IsWindows ? ControlSize.Regular : ControlSize.Small);
        Div openButton = Controls.Button("open-button", theme, "Open…", cx.Listener<ClickEvent>((v, _, w, c) => v.ShowOpenPopover(!v.OpenPopoverVisible, w, c)),
            Symbol.Folder, ButtonKind.Toolbar, tooltip: theme.IsWindows ? null : "Open a database");
        if (theme.IsWindows)
        {
            // Caption row: icon and "file - app"; command bar: the commands left, then the location.
            Div leading = Div().Flex().FlexRow().ItemsCenter().Gap(Px(4))
                .Child(runButton)
                .Child(Div().W(Px(4)))
                .Child(openButton)
                .Child(Controls.Button("refresh-button", theme, "Refresh", cx.Listener<ClickEvent>((v, _, _, c) => v.RefreshSchema(c)), Symbol.Refresh,
                    ButtonKind.Toolbar, state: Session is null ? ControlState.Disabled : ControlState.Normal))
                .Child(Controls.Separator(theme, Orientation.Vertical, 20).Mx(Px(6)));
            string caption = Session is { } s ? $"{s.DisplayName} - Database Explorer" : "Database Explorer";
            return WindowChrome.Toolbar(window, cx.App, theme, caption, leading: leading, center: breadcrumb, appIcon: Icons.Database);
        }
        Div trailing = Div().Flex().FlexRow().ItemsCenter().Gap(Px(8)).Child(openButton).Child(runButton);
        return WindowChrome.Toolbar(window, cx.App, theme, "Database Explorer", center: breadcrumb, trailing: trailing);
    }

    private Div Content(Window window, Theme theme, Context<ExplorerView> cx)
    {
        return Div()
            .Flex()
            .FlexCol()
            .Flex1()
            .MinW0()
            .MinH0()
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
            .Child(ResultsBar(window, theme, cx))
            .When(CommitError is not null && Panel == BottomPanel.Results, d => d.Child(ErrorBar(theme, cx)))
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

    private Div ResultsBar(Window window, Theme theme, Context<ExplorerView> cx)
    {
        Segment<BottomPanel>[] segments =
        [
            new(BottomPanel.Results, "Results", Symbol.Grid),
            new(BottomPanel.History, History.Count > 0 ? $"History  {History.Count.ToString(CultureInfo.InvariantCulture)}" : "History", Symbol.Clock),
        ];
        Div bar = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(theme.IsWindows ? 8 : 10))
            .H(Px(ResultsBarHeight(theme)))
            .FlexShrink0()
            .Px(Px(theme.IsWindows ? 12 : 10))
            .Bg(theme.IsWindows ? theme.Surface : theme.WindowBackground)
            .BorderB1()
            .BorderColor(theme.Separator)
            .Child(Controls.Segmented<BottomPanel>("panel-tabs", theme, segments, Panel,
                (panel, _, app) => cx.WeakEntity.Update(app, (v, c) =>
                {
                    v.Panel = panel;
                    c.Notify();
                }), size: ControlSize.Small));
        ResultsGrid grid = Grid.Read(cx.App);
        if (Panel == BottomPanel.Results && LastResult is { HasRows: true } result)
        {
            bar = bar.Child(Div().W(Px(220)).FlexShrink().MinW(Px(120)).Child(FilterField.AsView()));
            bar = bar.Child(Div().Flex1());
            int pending = grid.Edits.Count;
            if (pending > 0 || Committing)
            {
                bar = bar
                    .Child(Controls.Badge(theme, Plural(pending, "change"), CommitError is null ? BadgeTone.Warning : BadgeTone.Critical))
                    .Child(Controls.Button("revert-edits", theme, "Revert", cx.Listener<ClickEvent>((v, _, _, c) => v.Revert(c)), Symbol.Undo,
                        size: ControlSize.Small, state: Committing ? ControlState.Disabled : ControlState.Normal, tooltip: "Discard the pending changes"))
                    .Child(Controls.Button("commit-edits", theme, Committing ? "Committing…" : "Commit", cx.Listener<ClickEvent>((v, _, _, c) => v.Commit(c)), Symbol.Check,
                        ButtonKind.Primary, ControlSize.Small, Committing ? ControlState.Disabled : ControlState.Normal, tooltip: "Write the changes to the database"))
                    .Child(Controls.Separator(theme, Orientation.Vertical, 16));
            }
            else if (result.EditTarget is null)
            {
                bar = bar.Child(Div()
                    .WithId("read-only")
                    .Flex()
                    .FlexRow()
                    .ItemsCenter()
                    .Gap(Px(4))
                    .TextSize(Px(theme.Metrics.CaptionText))
                    .TextColor(theme.TertiaryText)
                    .Child(Controls.Icon(Icons.Lock, theme.TertiaryText, 12))
                    .Child("Read-only")
                    .WithTooltip(theme, "Rows can be edited when they come from one table and include its primary key (or rowid)."));
            }
            string rows = grid.RowCount == grid.TotalRows ? RowsText(result) : $"{grid.RowCount.ToString("N0", CultureInfo.InvariantCulture)} of {RowsText(result)}";
            bar = bar
                .Child(Div()
                    .FlexShrink0()
                    .TextSize(Px(theme.Metrics.CaptionText))
                    .TextColor(theme.SecondaryText)
                    .Child($"{result.Columns.Count} columns · {rows}"))
                .Child(Controls.IconButton("export-csv", theme, Symbol.Export, cx.Listener<ClickEvent>((v, _, _, c) => v.PromptExport(c)), ControlSize.Small,
                    tooltip: "Export as CSV…"));
        }
        else if (Panel == BottomPanel.History && History.Count > 0)
        {
            bar = bar
                .Child(Div().Flex1())
                .Child(Div().TextSize(Px(theme.Metrics.CaptionText)).TextColor(theme.TertiaryText).Child("Saved between runs"))
                .Child(Controls.Button("clear-history", theme, "Clear", cx.Listener<ClickEvent>((v, _, _, c) => v.ClearHistory(c)), Symbol.Trash,
                    ButtonKind.Plain, ControlSize.Small));
        }
        return bar;
    }

    /// <summary>The commit failure: a red strip (Fluent InfoBar, error severity) with the message and a dismiss button.</summary>
    private Div ErrorBar(Theme theme, Context<ExplorerView> cx) =>
        Div()
            .WithId("commit-error")
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(8))
            .Mx(Px(theme.IsWindows ? 12 : 10))
            .Mt(Px(8))
            .Px(Px(12))
            .Py(Px(theme.IsWindows ? 10 : 7))
            .Rounded(Px(theme.Metrics.ControlRadius))
            .Bg(theme.Red.Opacity(theme.IsDark ? 0.16f : 0.09f))
            .Border1()
            .BorderColor(theme.Red.Opacity(0.3f))
            .FlexShrink0()
            .Child(Controls.Icon(Symbol.Warning, theme.Red, 16))
            .Child(Div().FontWeight(FontWeight.Semibold).FlexShrink0().Child("Changes not saved"))
            .Child(Div().Flex1().MinW0().Truncate().TextColor(theme.SecondaryText).Child(CommitError!))
            .Child(Controls.IconButton("dismiss-error", theme, Symbol.Close, cx.Listener<ClickEvent>((v, _, _, c) =>
            {
                v.CommitError = null;
                c.Notify();
            }), ControlSize.Small, tooltip: "Dismiss"));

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
                    .Rounded(Px(theme.Metrics.CardRadius))
                    .Bg(theme.Red.Opacity(theme.IsDark ? 0.14f : 0.08f))
                    .Border1()
                    .BorderColor(theme.Red.Opacity(0.3f))
                    .Child(Div().Pt(Px(1)).Child(Controls.Icon(Symbol.Warning, theme.Red, 16)))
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
            return Placeholder(theme, Icons.Success, theme.Green, message, $"{Plural(result.Statements, "statement")} in {FormatElapsed(result.Elapsed)}");
        }
        if (LastResult is null)
        {
            return Running
                ? Placeholder(theme, Symbol.Clock, theme.TertiaryText, "Running…", "")
                : Placeholder(theme, Symbol.Grid, theme.TertiaryText, "No results yet", "Click a table in the sidebar, or write a query and press Run.");
        }
        return Grid.AsView();
    }

    internal static Div Placeholder(Theme theme, IconSource icon, Hsla iconColor, string title, string detail) =>
        Div()
            .Flex()
            .FlexCol()
            .ItemsCenter()
            .JustifyCenter()
            .Gap(Px(6))
            .SizeFull()
            .Child(Controls.Icon(icon, iconColor, 28))
            .Child(Div().Mt(Px(4)).TextSize(Px(theme.IsWindows ? theme.Metrics.SubtitleText : theme.Metrics.HeadlineText)).FontWeight(FontWeight.Semibold).Child(title))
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
                    .Child(Div().Child($"{Plural(Schema!.Tables.Count, "table")}, {Plural(Schema.Views.Count, "view")}")));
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
        else if (Notice is { } notice)
        {
            bool failed = notice.StartsWith("Export failed", StringComparison.Ordinal);
            right = right.Child(Controls.Icon(failed ? Symbol.Warning : Icons.Success, failed ? theme.Red : theme.Green, 12))
                .Child(Div().TextColor(failed ? theme.Red : theme.SecondaryText).Child(notice));
        }
        else if (LastError is { } error)
        {
            right = right.Child(Controls.Icon(Symbol.Warning, theme.Red, 12)).Child(Div().TextColor(theme.Red).Child("Error"))
                .Child(Div().TextColor(theme.TertiaryText).Child("·")).Child(FormatElapsed(error.Elapsed));
        }
        else if (LastResult is { } result)
        {
            right = right
                .Child(Controls.Icon(Icons.Success, theme.Green, 12))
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
            .H(Px(theme.IsWindows ? 28 : 24))
            .FlexShrink0()
            .Px(Px(12))
            .BorderT1()
            .BorderColor(theme.Separator)
            .Bg(theme.WindowBackground)
            .TextSize(Px(theme.Metrics.CaptionText))
            .TextColor(theme.SecondaryText)
            .Child(left)
            .Child(right);
    }

    private IIntoElement OpenPopover(Window window, Theme theme, Context<ExplorerView> cx)
    {
        Div popover = Controls.Popover(theme)
            .WithId("open-popover")
            .Gap(Px(10))
            .W(Px(440))
            .P(Px(theme.IsWindows ? 16 : 14))
            .Occlude()
            .OnMouseDownOut(cx.Listener<MouseDownEvent>((v, _, w, c) => v.ShowOpenPopover(false, w, c)))
            .Child(Div().TextSize(Px(theme.IsWindows ? theme.Metrics.SubtitleText : theme.Metrics.HeadlineText)).FontWeight(FontWeight.Semibold).Child("Open Database"))
            .Child(Div().TextColor(theme.SecondaryText).TextSize(Px(theme.Metrics.CaptionText + 1))
                .Child("Path to a SQLite file (.sqlite, .db). Press Return to open, or drop a file on the window."))
            .Child(PathField.AsView())
            .When(OpenError is not null, d => d.Child(Div()
                .Flex()
                .FlexRow()
                .ItemsCenter()
                .Gap(Px(6))
                .TextSize(Px(theme.Metrics.CaptionText + 1))
                .TextColor(theme.Red)
                .Child(Controls.Icon(Symbol.Warning, theme.Red, 12))
                .Child(Div().MinW0().Truncate().Child(OpenError!))))
            .Child(Div()
                .Flex()
                .FlexRow()
                .ItemsCenter()
                .Gap(Px(8))
                .Mt(Px(theme.IsWindows ? 6 : 2))
                .Child(Controls.Button("demo-button", theme, "Demo Database", cx.Listener<ClickEvent>((v, _, w, c) =>
                    v.ConfirmDiscardEdits(w, c, (view, vc) => view.OpenDemo(vc))), Icons.Database))
                .Child(Div().Flex1())
                .Child(Controls.Button("browse-button", theme, "Browse…", cx.Listener<ClickEvent>((v, _, w, c) => v.Browse(w, c))))
                .Child(Controls.Button("open-confirm", theme, Opening ? "Opening…" : "Open", cx.Listener<ClickEvent>((v, _, w, c) => v.OpenFromField(w, c)),
                    kind: ButtonKind.Primary, state: Opening ? ControlState.Disabled : ControlState.Normal)));
        return Deferred(Anchored()
                .PositionMode(AnchoredPositionMode.Window)
                .Position(new Point<Pixels>(theme.IsWindows ? Px(ContentLeft(theme) - 240) : window.ViewportSize.Width - Px(10), Px(ChromeHeight(theme) + 4)))
                .WithAnchor(theme.IsWindows ? Gpui.Anchor.TopLeft : Gpui.Anchor.TopRight)
                .SnapToWindowWithMargin(Edges<Pixels>.All(Px(8)))
                .Child(popover))
            .WithPriority(1);
    }

    // ---- Startup -------------------------------------------------------------------------------------

    public static void BindKeys(App cx)
    {
        CodeEditor.BindKeys(cx);
        ResultsGrid.BindKeys(cx);
        cx.BindKeys(
            KeyBinding.Create("secondary-enter", new RunQuery()),
            KeyBinding.Create("secondary-o", new OpenDatabase()),
            KeyBinding.Create("secondary-s", new CommitEdits()),
            KeyBinding.Create("secondary-shift-e", new ExportResults()),
            KeyBinding.Create("secondary-f", new FocusFilter()),
            KeyBinding.Create("escape", new CloseOverlay()),
            KeyBinding.Create("secondary-q", new Quit()));
        cx.OnAction<Quit>((_, app) => app.Quit());
    }

    /// <summary>Builds the window's view; <paramref name="historyStore"/> keeps the history between runs (null: in memory only).</summary>
    public static Entity<ExplorerView> Build(Window window, App cx, HistoryStore? historyStore)
    {
        Theme theme = Theme.For(window);
        Entity<CodeEditor> editor = cx.New(() => new CodeEditor(cx.FocusHandle(), EditorMode.Sql, "", "Write SQL here…"));
        Entity<TextField> pathField = TextField.Create(cx, "/path/to/database.sqlite");
        Entity<TextField> filterField = TextField.Create(cx, "Filter rows", chrome: TextFieldChrome.Search);
        Entity<TextField> cellEditor = TextField.Create(cx, "", chrome: TextFieldChrome.Bare);
        Entity<ResultsGrid> grid = cx.New(() => new ResultsGrid(cx.FocusHandle(), cellEditor, theme));
        Entity<ExplorerView> view = cx.New(() => new ExplorerView(editor, pathField, filterField, grid, cx.FocusHandle(), historyStore));

        cx.Subscribe<TextField, TextFieldSubmitted>(pathField, (_, _, app) => InWindow(app, window.Id, (w, a) => view.Update(a, (v, c) => v.OpenFromField(w, c)))).Detach();
        cx.Subscribe<TextField, TextFieldCancelled>(pathField, (_, _, app) => InWindow(app, window.Id, (w, a) => view.Update(a, (v, c) => v.ShowOpenPopover(false, w, c)))).Detach();
        cx.Subscribe<TextField, TextFieldChanged>(filterField, (_, e, app) => view.Update(app, (v, c) =>
        {
            v.Grid.Update(c, (g, gc) =>
            {
                g.SetFilter(e.Text);
                gc.Notify();
            });
            c.Notify();
        })).Detach();
        cx.Subscribe<TextField, TextFieldCancelled>(filterField, (_, _, app) => InWindow(app, window.Id, (w, a) =>
            view.Update(a, (v, c) => w.Focus(v.Grid.Read(c.App).FocusHandle)))).Detach();
        cx.Subscribe<TextField, TextFieldSubmitted>(cellEditor, (_, _, app) => grid.Update(app, (g, c) => g.CommitEdit(c))).Detach();
        cx.Subscribe<TextField, TextFieldCancelled>(cellEditor, (_, _, app) => grid.Update(app, (g, c) => g.CancelEdit(c))).Detach();
        view.Update(cx, (v, c) =>
        {
            // The toolbar shows the grid's pending edits.
            c.Observe(grid, (_, _, vc) => vc.Notify()).Detach();
            _ = v.LoadSavedHistory(c);
        });
        // The cell editor is shown and focused in one update, so it joins the grid's focus path (ContainsFocused) only
        // after that frame, as in GPUI: re-render the grid once it has focus, so its selection stays drawn as active.
        window.OnFocusIn(cellEditor.Read(cx).FocusHandle, (_, app) => grid.Update(app, (_, c) => c.Notify())).Detach();
        window.OnWindowShouldClose((w, app) => view.Update(app, (v, c) => v.ShouldClose(w, c)));
        window.Focus(editor.Read(cx).FocusHandle);
        return view;
    }

    private static void InWindow(App app, WindowId id, Action<Window, App> update) => app.UpdateWindow(id, (w, a) =>
    {
        update(w, a);
        return 0;
    });

    /// <summary>The database path given on the command line (the first positional argument).</summary>
    public static string? PathArgument(string[] args) => SampleApp.PositionalArguments(args) is [{ } path, ..] ? path : null;

    public static void Launch(App cx, string[] args)
    {
        BindKeys(cx);
        string? path = PathArgument(args);
        string? state = SampleApp.State;
        HistoryStore? store = SampleApp.IsScreenshot ? null : new HistoryStore(HistoryStore.DefaultPath);
        Task<WindowHandle<ExplorerView>> opening = cx.OpenWindow(SampleApp.WindowOptions(cx, "Database Explorer", 1180, 760, 720, 460),
            (w, app) => Build(w, app, store));
        bool settled = false;
        SampleApp.ScreenshotWhen(_ => settled);
        _ = cx.Spawn(async acx =>
        {
            WindowHandle<ExplorerView> window = await opening;
            Task? opened = null;
            acx.Update(app =>
            {
                Entity<ExplorerView> view = window.RootView(app);
                view.Update(app, (v, c) => opened = path is null ? v.OpenDemo(c) : v.Open(path, c, AfterOpen.BrowseFirstTable));
                app.Activate(true);
            });
            await opened!;
            // Let the first query (the demo's, or the first table) finish.
            while (acx.Update(app => window.RootView(app).Read(app) is { Running: true } or { Opening: true }))
            {
                await acx.Timer(TimeSpan.FromMilliseconds(20));
            }
            if (state is not null)
            {
                await ShowState(state, window, acx);
            }
            await acx.Timer(TimeSpan.FromMilliseconds(100));
            settled = true;
        });
    }

    /// <summary>The <c>--state</c> screenshots: <c>edit</c> (pending edits and a cell being edited), <c>history</c>, <c>filter</c>, <c>menu</c>, <c>open</c>.</summary>
    private static async Task ShowState(string state, WindowHandle<ExplorerView> window, AsyncApp acx)
    {
        Task Update(Func<ExplorerView, Window, Context<ExplorerView>, Task?> f)
        {
            Task? task = null;
            acx.Update(app => InWindow(app, window.Id, (w, a) => window.RootView(a).Update(a, (v, c) => task = f(v, w, c))));
            return task ?? Task.CompletedTask;
        }
        await acx.Timer(TimeSpan.FromMilliseconds(50)); // a frame, so the grid knows its viewport
        switch (state)
        {
            case "edit":
                await Update((v, _, c) => v.OpenRelation("products", c));
                await acx.Timer(TimeSpan.FromMilliseconds(50));
                await Update((v, w, c) =>
                {
                    v.Grid.Update(c, (g, gc) =>
                    {
                        QueryResult result = g.Result!;
                        int name = result.Columns.ToList().FindIndex(col => col.Name == "name");
                        int price = result.Columns.ToList().FindIndex(col => col.Name == "price");
                        g.Edits.Set(new CellRef(1, price), "24.5", result.Rows[1][price]);
                        g.Edits.Set(new CellRef(1, name), result.Rows[1][name].Text + " (2nd edition)", result.Rows[1][name]);
                        g.Edits.Set(new CellRef(4, price), "9.99", result.Rows[4][price]);
                        g.SelectCell(6, name);
                        g.BeginEdit(w, gc);
                        g.CellEditor.Update(gc, (f, fc) => f.SetText("Field notebook, dot grid", fc));
                    });
                    return null;
                });
                break;
            case "history":
                foreach (string sql in new[] { "SELECT * FROM products WHERE price > 40 ORDER BY price DESC;", "SELECT country, count(*) FROM customers GROUP BY country;", "SELECT nope FROM orders;", "UPDATE orders SET status = 'shipped' WHERE id = 3;" })
                {
                    await Update((v, _, c) => v.Run(sql, c));
                }
                await Update((v, _, c) => { v.Panel = BottomPanel.History; c.Notify(); return null; });
                break;
            case "filter":
                await Update((v, w, c) =>
                {
                    v.FilterField.Update(c, (f, fc) => f.SetText("Brazil", fc));
                    v.Grid.Update(c, (g, gc) => g.SetFilter("Brazil"));
                    w.Focus(v.FilterField.Read(c.App).FocusHandle);
                    c.Notify();
                    return null;
                });
                break;
            case "menu":
                await Update((v, _, c) => v.OpenRelation("customers", c));
                await acx.Timer(TimeSpan.FromMilliseconds(50));
                await Update((v, w, c) =>
                {
                    Theme theme = Theme.For(w);
                    v.Grid.Update(c, (g, gc) => g.OpenMenuAt(3, 2, new Point<Pixels>(Px(ContentLeft(theme) + 260), Px(v.GridTop(theme) + g.HeaderHeight + (3.5f * g.RowHeight))), w, gc));
                    return null;
                });
                break;
            case "open":
                await Update((v, w, c) => { v.ShowOpenPopover(true, w, c); return null; });
                break;
        }
    }
}
