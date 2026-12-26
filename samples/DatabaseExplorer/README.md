# Database Explorer

A small SQLite explorer built with the C# GPUI port on the samples' shared controls, in both shared styles: macOS
and Windows 11 (`--style windows`), light and dark.

| macOS | Windows 11 |
|---|---|
| ![macOS, light](screenshot-light.png) | ![Windows 11, light](screenshot-windows-light.png) |
| ![macOS, dark](screenshot-dark.png) | ![Windows 11, dark](screenshot-windows-dark.png) |
| ![Editing cells, macOS](screenshot-edit-light.png) | ![Editing cells, Windows 11](screenshot-windows-edit-light.png) |

In the Windows 11 style the window has the caption row (icon, "file - Database Explorer", caption buttons), a command
bar (Run, Open, Refresh, the location), the schema in a navigation pane on Mica with TreeView rows and the accent pill,
the content on the rounded layer, Fluent selection in the grid and Fluent menus, flyouts and dialogs.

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
- **Editing cells**: when the rows come from one table and include its primary key (or `rowid` for a table without
  one; SQLite's column metadata tells table columns from expressions), double-click a cell or select it and press
  Return to edit it; Return keeps the value as a pending edit (tinted cell, a dot on the row), Escape cancels, ←/→
  move between cells, Ctrl/Cmd+Backspace or the cell's context menu sets NULL (the menu also reverts a cell and copies
  the value or row). The results bar counts the changes; **Commit** (Ctrl/Cmd+S) writes them in one transaction (one
  `UPDATE … WHERE key IS …` per row, values bound so column affinity stores numbers as numbers) and shows the stored
  values; if a statement fails, the whole transaction is rolled back, the failing row turns red and the error shows
  above the grid. **Revert** drops them. Running other SQL, opening a table or database, or closing the window with
  pending edits asks first (the themed prompt). Joins, expressions and results without the key are read-only (a lock
  in the results bar says so).
- **Filter**: the search field in the results bar (Ctrl/Cmd+F) shows only rows where any cell contains the text
  (ignoring case); Escape clears it. Sorting keeps the filter; the bar shows "n of m rows".
- **CSV export**: the export button (Ctrl/Cmd+Shift+E) asks where to save (`PromptForNewPath`) and writes the shown
  rows (sorted, filtered, with pending edits) as RFC 4180 CSV with the full values, on the background executor.
- **Status bar**: database, SQLite version, object counts; the last run's row count (or rows affected) and time.
  Failed queries show SQLite's message in the results area.
- **History**: every run, newest first, with status, database, rows, duration and time. Click to load it into the
  editor, double-click to run it again. It is kept between runs in
  `<LocalApplicationData>/gpui-samples/DatabaseExplorer/history.json` (System.Text.Json with a source-generated
  context, so it works with Native AOT); screenshots don't read or write it.
- **Opening files**: pass a path on the command line, drop a file from the file manager on the window, or use
  **Open…** (Ctrl/Cmd+O): type a path and press Return, **Browse…** for the system file dialog (`PromptForPaths`),
  or go back to the demo database.
- **Demo database**: on first start the app writes a small store database (categories, products, customers,
  orders, order items: about 2,500 rows, two views, five indexes, some NULLs) from a fixed seed to
  `<LocalApplicationData>/gpui-samples/DatabaseExplorer/store-demo.sqlite` (the temp folder if there's none), and
  runs a query on it.

## Running

```sh
dotnet run --project samples/DatabaseExplorer                          # demo database
dotnet run --project samples/DatabaseExplorer -- path/to/file.sqlite   # another database
dotnet run --project samples/DatabaseExplorer -- --dark                # force the dark theme
dotnet run --project samples/DatabaseExplorer -- --style windows       # the Windows 11 style (default: the host's)
dotnet run --project samples/DatabaseExplorer -- --screenshot out.png  # headless: save the settled frame and quit
dotnet run --project samples/DatabaseExplorer -- --state edit --screenshot out.png  # also: history, filter, menu, open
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
  class, resolve a result's `EditTarget`, apply edits in a transaction), `DemoDatabase`, `SqlTokenizer` (highlighting
  and statement counting), `TextBuffer` (the editor's text, selection, moves, undo), `ColumnSizing` (auto-fit, resize,
  horizontal virtualization), `ResultSorter`, `ResultFilter`, `CellEdits` (pending edits → row updates), `CsvWriter`,
  `QueryHistory` + `HistoryStore`, `CellValue` (display text, plus the exact value when the display shortens it).
- `Views/`: `ExplorerView` (window chrome and toolbar, results bar, status bar, open flyout, prompts; runs database
  and file work on the background executor), `Sidebar` (an unpadded `Controls.Sidebar` of `Controls.TreeRow`s),
  `CodeEditor` + `CodeEditorElement` (a custom element that
  shapes only visible lines and caches them per text version), `ResultsGrid` (built inside `ViewportElement`, which
  knows its size at prepaint, so virtualization is right on the first frame; the cell editor is a shared bare
  `TextField`; the grid re-renders when it takes focus, so its row stays drawn as the active selection while the editor
  is focused), `HistoryPanel`, `Icons` (the schema icons; the rest come from the shared `Symbol` set). Buttons,
  segmented control, text fields, menus, badges, list rows and the window frame are the shared controls
  (`samples/Shared`), sized from `theme.Metrics`.

## Ported from Cellar, and left out

Ported (as C#, simplified to one SQLite file): the SQLite driver's introspection (`sqlite_master`,
`pragma_table_info`, index lists) and value decoding by storage class, the schema tree, the grid's content-fitted column
widths with min/max bounds and sampled rows, header resize with double-click refit, sort toggling with the
resize-suppresses-sort rule, horizontal column virtualization, and query history with status, rows and timing.

Also ported, since: cell editing with pending changes and commit/revert, a quick filter, CSV export and persistent
history (as above).

Left out: other engines (Postgres, MySQL, SQL Server, …), connection management and secrets, SSH tunnels, inserting
and deleting rows, editing blobs, paging, server-side filters, the ER diagram, schema diff, AI assistant, command
palette and CSV import.
