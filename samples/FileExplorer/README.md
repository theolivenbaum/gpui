# File Explorer

A Finder-like file browser on the C# GPUI port, started from [rustyfiles](https://github.com/gelenmedya/rustyfiles)
(Rust GPUI, MIT; see [NOTICE.md](NOTICE.md)).

| | Light | Dark |
|---|---|---|
| macOS | ![List view, light](screenshot-light.png) | ![Icon view, dark](screenshot-dark.png) |
| Windows 11 | ![Tabs and Details view, light](screenshot-windows-light.png) | ![Large icons, dark](screenshot-windows-dark.png) |

Two styles (`--style macos|windows`, default the host OS's), each light or dark (`--light` / `--dark`), built on the
shared controls and theme in [`samples/Shared`](../Shared/README.md):

- **macOS** (Finder): a unified toolbar (back/forward, breadcrumb, list/icons segmented control, sort menu, New Folder,
  preview toggle, search), Favorites and Locations in the source-list sidebar, a solid accent selection, striped list
  rows, a tab bar under the toolbar when there are two or more tabs, alerts with stacked buttons.
- **Windows 11** (File Explorer): tabs in the caption row next to the caption buttons, an address row (back, forward,
  up, refresh, the breadcrumb address bar, "Search <folder>"), the command bar (New ▾, cut, copy, paste, rename, share,
  delete, Sort ▾, View ▾, ⋯, Details), the navigation pane (Home; Desktop, Documents, Downloads, Pictures, Music pinned
  under it; This PC with its drives) with the accent pill, the Details view (Name, Date modified, Type, Size; US dates,
  whole kilobytes), manila folders, a details pane, the status bar with view toggles, Windows 11's context menu with its
  icon row, and ContentDialogs.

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
  renamed in place), New Text Document (Windows' New menu), Move to Trash (freedesktop.org trash on Linux, `~/.Trash` on
  macOS, the Recycle Bin on Windows), Delete Immediately with a confirmation sheet, Copy Path. Right-click opens a
  context menu.
- **Copy, cut and paste** (secondary-C / X / V; Finder's secondary-alt-V moves what was copied): the items go on the
  app's file clipboard (shared by all tabs) and, as paths, on the system clipboard; cut items are dimmed until pasted.
  Paths copied as text by another app paste as a copy. Pasting into the same folder makes "name (2).ext". Names already
  taken at the destination ask **Keep Both** (the default), **Replace**, **Skip** or Stop/Cancel. Copies run on the
  background executor in 1 MiB chunks into a hidden part file; the status bar shows the item, a progress bar, bytes done
  and a Stop button. A move within a volume is a rename; across volumes, a copy then a delete.
- **Undo** (secondary-Z, also in the ⋯ and background menus): moves go back, copies go to the Trash, renames are
  reverted, trashed items are put back (from the freedesktop/macOS trash), new folders go to the Trash.
- **Drag and drop** (GPUI's drag API): drag rows or tiles (the whole selection) onto a folder, a sidebar place, a
  breadcrumb segment, a tab or the empty part of another folder. Within a volume that moves, across volumes it copies;
  Alt (Option), or Ctrl off macOS, forces a copy and Shift a move. Folders can't be dropped into themselves. Files
  dragged in from the OS file manager are copied (Shift moves them); items dragged out of the window are offered to
  other apps as a file drag where the platform supports it.
- **Tabs** (secondary-T new tab on the current folder, secondary-W close, ctrl-Tab / ctrl-shift-Tab or
  secondary-shift-] / [ switch, "Open in new tab" on folders): each has its own history, listing, selection, view mode,
  search and scroll position. Closing the last tab closes the window.
- **Address bar** (secondary-L, or a click on the Windows address bar): type a path (`~` is home) and press Return.
- **Asynchronous**: folders are read, item counts and previews loaded and file operations run on the background
  executor; stale results are dropped. A `FileSystemWatcher` (debounced) refreshes the open folder when it changes.

Shortcuts ("secondary" is Cmd on macOS, Ctrl elsewhere): secondary-[ / ] back/forward, secondary-up parent,
secondary-down or Enter open (Enter renames on macOS), F2 rename, secondary-shift-N new folder, Delete or
secondary-backspace trash, shift-Delete delete immediately, secondary-alt-C copy path, secondary-F search,
secondary-1 / 2 list/icons, secondary-shift-P preview pane, secondary-shift-. hidden files, secondary-R or F5 refresh,
secondary-C / X / V copy, cut, paste, secondary-alt-V move here, secondary-Z undo, secondary-T / W new / close tab,
ctrl-Tab / ctrl-shift-Tab next / previous tab, secondary-L (or alt-D) address bar.

## Running

```sh
dotnet run --project samples/FileExplorer                          # browse your home folder
dotnet run --project samples/FileExplorer -- --root /some/folder   # start somewhere else
dotnet run --project samples/FileExplorer -- --demo                # generated demo home in a temp folder
dotnet run --project samples/FileExplorer -- --demo --screenshot shot.png --light   # headless screenshot
dotnet run --project samples/FileExplorer -- --demo --root Pictures --icons --select "Alpine Lake.png" --dark --screenshot dark.png
dotnet run --project samples/FileExplorer -- --demo --style windows --state tabs --screenshot tabs.png   # also menu, sort-menu, conflict, progress
dotnet test --project tests/Gpui.Samples.FileExplorer.Tests
```

`--demo` writes a demo home (Desktop, Documents, Downloads with a 2,000-file folder, Pictures with generated PNG
landscapes, Music, hidden files) to `$TMPDIR/gpui-file-explorer-demo`, replacing the previous one.

## Layout

- `Model/`: pure C# and tested: `FileEntry`/`FileTypes`, `SortSpec` and `NaturalComparer`, `Formatting` (Finder and
  Explorer formats), `NavigationHistory`, `FolderModel` (filtered, sorted rows and the selection, kept by path),
  `DirectoryLoader`, `FileOperations` (new folder, rename, trash and put back, delete), `Transfer` (copy/move with
  conflicts, progress and cancellation), `UndoStack`, `FolderWatcher`, `Places`, `TextPreview`, `ImageInfo`, `DemoTree`
  and a small `PngWriter` for its pictures.
- `Views/`: `ExplorerView` (tabs, navigation, selection), `ExplorerView.Files.cs` (file operations, clipboard,
  transfers, drops, undo), `ExplorerView.Render.cs` (frame, macOS toolbar and tab bar, Windows tabs, address row and
  command bar, menus), `ExplorerView.Content.cs` (sidebar, list and icon views, preview, status bar, context menu,
  conflict dialog); key bindings in `Actions.cs`. Buttons, text fields, menus, sheets, dialogs, rows and the sidebar
  are the shared controls — the navigation pane's items are `Controls.TreeRow`s (indent, chevron, colored icons, the
  pin on hover), the Windows context menu's icon row is `Menu`'s header (`Controls.MenuIconRow`), the conflict alert
  is `Controls.Dialog` (stacked on macOS) and folders take `theme.Folder`; the list, grid and tabs are this app's,
  styled from the theme.
- `Icons/`: monochrome 24 × 24 SVG icons for file types, places and the command bar (cut, paste, share, sort, view,
  pin, …), embedded; the rest are the shared `Symbol`s.

## Ported from rustyfiles, and left out

Ported (as a new implementation): the entry model and type classes, folders-first natural sort with the per-column
natural direction, Finder/Explorer-style size and date formatting, back/forward history, places, the freedesktop.org
trash layout, numbered new folders, inline rename selecting the stem, type-to-select, the folder watch refresh.

Also ported: tabs, copy/move with the "keep both" naming ("name (2).ext"), the conflict question, chunked copies through
a part file, undo of moves, copies, renames and trashing.

Left out: split panes, the address bar's commands, "Choose for each file" in the conflict dialog, pause/resume and
speed of transfers, archives, conversion, bulk rename, tags, Quick Look viewers, thumbnail caches, disk usage, cloud and
network places, settings, themes beyond the two styles, and localization.

Validated on Linux (unit and interaction tests, headless screenshots in both styles, X11 under Xvfb including
double-click open via `xdg-open` and live folder watching). Copies don't carry permissions, owners or ACLs (only the
modification time); undo can't restore what Replace overwrote or what went to the Windows Recycle Bin. macOS and Windows code paths (Return renames on macOS, `~/.Trash`, the Recycle
Bin through `Microsoft.VisualBasic.FileIO`, drive names) compile but were not run.
