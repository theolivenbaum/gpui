# Database Explorer

A small SQLite explorer built with the C# GPUI port, in the samples' shared macOS-like style.

![Database Explorer, light](screenshot-light.png)
![Database Explorer, dark](screenshot-dark.png)

## What it does

- **Schema sidebar**: the open database, then collapsible Tables, Views and Indexes groups. Tables and views show their
  row counts and expand (chevron) to their columns with types and primary keys; index rows show a tooltip with their
  definition. Click a table or view to open it: the editor gets `SELECT * FROM t LIMIT 500;` and it runs.
- **Query editor**: multi-line SQL with syntax highlighting (keywords, functions, strings, numbers, comments,
  parameters), line numbers, selection with mouse and keyboard, undo/redo, clipboard, word moves, auto-indent.
  **Run** with the titlebar button or Ctrl+Enter (Cmd+Enter on macOS); with a selection, only the selection runs.
  Several statements can run at once: the grid shows the last one that returned rows.
- **Results grid**: virtualized rows and columns (only what's visible is built), sticky header with each column's
  name and type, columns auto-sized to their content, drag a header edge to resize (double-click to refit), click a
  header to sort (ascending, descending, off), NULL dimmed and italic, numbers right-aligned, row numbers, row
  selection with the mouse or ↑/↓/Page Up/Page Down, Ctrl/Cmd+C copies the row as tab-separated values, overlay
  scrollbars (draggable; Shift+wheel scrolls sideways). Up to 10,000 rows are read per query.
- **Status bar**: database, SQLite version, object counts; the last run's row count (or rows affected) and time.
  Failed queries show SQLite's message in the results area.
- **History**: every run, newest first, with status, rows, duration and time. Click to load it into the editor,
  double-click to run it again.
- **Opening files**: pass a path on the command line, or use **Open…** (Ctrl/Cmd+O): type a path and press Return,
  **Browse…** for the system file dialog (`PromptForPaths`), or go back to the demo database.
- **Demo database**: on first start the app writes a small store database (categories, products, customers,
  orders, order items: about 2,500 rows, two views, five indexes, some NULLs) from a fixed seed to
  `<LocalApplicationData>/gpui-samples/DatabaseExplorer/store-demo.sqlite` (the temp folder if there's none), and
  runs a query on it.

## Running

```sh
dotnet run --project samples/DatabaseExplorer                          # demo database
dotnet run --project samples/DatabaseExplorer -- path/to/file.sqlite   # another database
dotnet run --project samples/DatabaseExplorer -- --dark                # force the dark theme
dotnet run --project samples/DatabaseExplorer -- --screenshot out.png  # headless: save the first frame and quit
dotnet test --project tests/Gpui.Samples.DatabaseExplorer.Tests
```

## SQLite

The app uses `Microsoft.Data.Sqlite` (which brings `SQLitePCLRaw.bundle_e_sqlite3`, SQLite compiled as the native
`e_sqlite3` library). The package ships that library for Windows (x86/x64/arm64), macOS (x64/arm64) and Linux (glibc and
musl; x64, arm, arm64 and more) under `runtimes/<rid>/native`, and picks the right one at run time, so nothing needs
installing on any of the three desktop platforms. A Native AOT or self-contained publish for one RID copies that RID's
`e_sqlite3` (`.dll`/`.dylib`/`.so`) next to the executable; ship it with the app. The sample's own code builds without
trim or AOT analyzer warnings.

## Code

- `Model/`: plain C#, no UI. `SqliteSession` (open, introspect with row counts, run SQL and decode values by storage
  class), `DemoDatabase`, `SqlTokenizer` (highlighting and statement counting), `TextBuffer` (the editor's text,
  selection, moves, undo), `ColumnSizing` (auto-fit, resize, horizontal virtualization), `ResultSorter`,
  `QueryHistory`, `CellValue`.
- `Views/`: `ExplorerView` (window, titlebar, toolbar, status bar, open popover; runs database work on the background
  executor), `Sidebar`, `CodeEditor` + `CodeEditorElement` (a custom element that shapes only visible lines and caches
  them per text version), `ResultsGrid` (built inside `ViewportElement`, which knows its size at prepaint, so
  virtualization is right on the first frame), `HistoryPanel`, `Controls`, `Icons`.

## Ported from Cellar, and left out

Ported (as C#, simplified to one SQLite file): the SQLite driver's introspection (`sqlite_master`,
`pragma_table_info`, index lists) and value decoding by storage class, the schema tree, the grid's content-fitted column
widths with min/max bounds and sampled rows, header resize with double-click refit, sort toggling with the
resize-suppresses-sort rule, horizontal column virtualization, and query history with status, rows and timing.

Left out: other engines (Postgres, MySQL, SQL Server, …), connection management and secrets, SSH tunnels, cell
editing and pending-change commits, paging, filters, the ER diagram, schema diff, AI assistant, command palette,
CSV import/export and persistent history.
