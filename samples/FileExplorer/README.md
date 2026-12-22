# File Explorer

A Finder-like file browser on the C# GPUI port, started from [rustyfiles](https://github.com/gelenmedya/rustyfiles)
(Rust GPUI, MIT; see [NOTICE.md](NOTICE.md)).

| Light | Dark |
|---|---|
| ![List view, light](screenshot-light.png) | ![Icon view, dark](screenshot-dark.png) |

## What it does

- **Sidebar**: Favorites (Home, Desktop, Documents, Downloads) and Locations (mounted volumes: the root and removable
  media on Linux, `/Volumes` on macOS, drive letters on Windows).
- **Unified toolbar** in the titlebar: back/forward, a clickable breadcrumb from Home (or from the volume), a list/icons
  segmented control, New Folder, preview pane toggle and a search field that filters the open folder.
- **List view** with sortable columns (Name, Date Modified, Size, Kind; folders first, natural name order, a click on the
  sorted column flips it) and an **icon view** with image thumbnails. Both are virtualized (`UniformList`), so a
  2,000-item folder scrolls smoothly.
- **Selection** like Finder: click, Cmd/Ctrl-click toggles, Shift-click extends, arrow keys (Shift extends), Home/End,
  select all, type-to-select.
- **Preview pane**: image thumbnail and pixel size (PNG, JPEG, GIF, BMP, SVG), the first lines of text files, folder item
  counts, and Kind/Size/Created/Modified/Where; totals for a multi-selection.
- **File operations**: open (folders in place, files with the system's default app), rename in place (F2, or Return on
  macOS; the name is selected without its extension), New Folder ("untitled folder", "untitled folder 2", ... then
  renamed in place), Move to Trash (freedesktop.org trash on Linux, `~/.Trash` on macOS, the Recycle Bin on Windows),
  Delete Immediately with a confirmation sheet, Copy Path. Right-click opens a context menu.
- **Asynchronous**: folders are read, item counts and previews loaded and file operations run on the background
  executor; stale results are dropped. A `FileSystemWatcher` (debounced) refreshes the open folder when it changes.

Shortcuts ("secondary" is Cmd on macOS, Ctrl elsewhere): secondary-[ / ] back/forward, secondary-up parent,
secondary-down or Enter open (Enter renames on macOS), F2 rename, secondary-shift-N new folder, Delete or
secondary-backspace trash, shift-Delete delete immediately, secondary-alt-C copy path, secondary-F search,
secondary-1 / 2 list/icons, secondary-shift-P preview pane, secondary-shift-. hidden files, secondary-R refresh.

## Running

```sh
dotnet run --project samples/FileExplorer                          # browse your home folder
dotnet run --project samples/FileExplorer -- --root /some/folder   # start somewhere else
dotnet run --project samples/FileExplorer -- --demo                # generated demo home in a temp folder
dotnet run --project samples/FileExplorer -- --demo --screenshot shot.png --light   # headless screenshot
dotnet run --project samples/FileExplorer -- --demo --root Pictures --icons --select "Alpine Lake.png" --dark --screenshot dark.png
dotnet test --project tests/Gpui.Samples.FileExplorer.Tests
```

`--demo` writes a demo home (Desktop, Documents, Downloads with a 2,000-file folder, Pictures with generated PNG
landscapes, Music, hidden files) to `$TMPDIR/gpui-file-explorer-demo`, replacing the previous one.

## Layout

- `Model/`: pure C# and tested: `FileEntry`/`FileTypes`, `SortSpec` and `NaturalComparer`, `Formatting`,
  `NavigationHistory`, `FolderModel` (filtered, sorted rows and the selection, kept by path), `DirectoryLoader`,
  `FileOperations` (new folder, rename, trash, delete), `FolderWatcher`, `Places`, `TextPreview`, `ImageInfo`,
  `DemoTree` and a small `PngWriter` for its pictures.
- `Views/`: `ExplorerView` (state and operations; `ExplorerView.Render.cs` draws it), `TextField` (search and rename,
  adapted from `examples/Input`), `Controls`, key bindings in `Actions.cs`.
- `Icons/`: monochrome 24 × 24 SVG icons, embedded.

## Ported from rustyfiles, and left out

Ported (as a new implementation): the entry model and type classes, folders-first natural sort with the per-column
natural direction, Finder/Explorer-style size and date formatting, back/forward history, places, the freedesktop.org
trash layout, numbered new folders, inline rename selecting the stem, type-to-select, the folder watch refresh.

Left out: tabs and panes, the address bar's commands, archives, conversion, bulk rename, tags, Quick Look viewers,
thumbnail caches, disk usage, cloud and network places, copy/move with conflict dialogs, drag and drop, settings, themes
and localization.

Validated on Linux (unit and interaction tests, headless screenshots, X11 under Xvfb including double-click open via
`xdg-open` and live folder watching). macOS and Windows code paths (Return renames on macOS, `~/.Trash`, the Recycle
Bin through `Microsoft.VisualBasic.FileIO`, drive names) compile but were not run.
