# Disk Usage

A disk usage analyzer in the spirit of DaisyDisk and WinDirStat, built with the C# GPUI port.

![Sunburst, light](screenshot-light.png)
![Treemap, dark](screenshot-treemap-dark.png)
![Windows 11 style, light](screenshot-windows-light.png)
![Windows 11 style, dark](screenshot-windows-dark.png)

## What it does

- **Choose a folder**: pass it on the command line, type it in the toolbar's path field and press Return, or use
  the folder button (the system folder picker, `cx.PromptForPaths`).
- **Scans on the background executor** with live progress (files, folders, bytes, files per second and the folder
  being read) and a Stop button (or Escape). The first two levels of folders are scanned as concurrent background
  tasks. Symlinks are listed but never followed; unreadable folders are marked with a warning and the scan goes on;
  `/proc`, `/sys`, `/dev` and `/run` are skipped.
- **Tree list**: name, size, a percentage-of-folder bar, item count and modification date; click a column header to
  sort (again to reverse), disclosure chevrons or ←/→ to expand and collapse, ↑/↓ to move.
- **Sunburst**: the zoomed folder in the center, six rings of descendants colored by top-level branch. Hover
  highlights a segment and shows a tooltip; clicking a folder zooms into it, clicking the center (or the back button,
  the breadcrumbs, ⌘↑) goes back up.
- **Treemap**: a squarified treemap of every file, WinDirStat-style, with cushion-like diagonal shading and colors by
  file type; the legend lists the ten largest extensions and their totals. Click selects a file, double-click zooms to
  its folder.
- **Sunburst / Treemap** segmented control (⌘1 / ⌘2). The selection is shared: selecting in the list highlights the
  segment or cell, and clicking the chart selects, expands and scrolls the list to the item.
- **Show in file manager** (⌘⇧R), **Open** (⌘↓) and **Move to Trash** (⌘⌫ or Delete) with a confirmation sheet.
  The trash is the freedesktop.org home trash on Linux (restorable from file managers), Finder on macOS and the
  Recycle Bin on Windows. The tree, totals and legend update without rescanning.

Chart geometry (ring paths, treemap cells and their gradient fills) is built once per zoom level, size, tree change
and theme and replayed every frame; hover and selection only add overlays, and hit testing allocates nothing
(see `ChartTests.ChartsReuseGeometryUntilTheViewChanges`). The sunburst's selection outline is a 2 px stroke with round
joins (`PathBuilder.Stroke` + `StrokeOptions(2, LineJoin.Round)`), tessellated once per selection with
`StrokeOutline()` and painted with `window.PaintPath` without allocating
(`ChartTests.TheSelectionOutlineIsAStrokeBuiltOnceAndPaintedWithoutAllocating`). The list's disclosure triangles are the
shared `Controls.Disclosure` (the list is a tree table, so its rows stay `ListRow`s with columns).

## Running

```sh
dotnet run --project samples/DiskUsage -- ~/Projects        # scan a folder
dotnet run --project samples/DiskUsage -- --demo            # generate and scan a demo tree (sparse files, ~1,700 items)
dotnet run --project samples/DiskUsage -- --demo --view treemap --dark --screenshot out.png
dotnet run --project samples/DiskUsage -- --demo --style windows       # the Windows 11 style (default: the host OS's)
dotnet test --project tests/Gpui.Samples.DiskUsage.Tests
```

`--demo` creates a home-folder-like hierarchy under the temp directory (movies, photo libraries, music, documents,
downloads, a developer folder with many small files, caches, virtual machine images) using sparse files, so it takes
a moment and almost no disk space.

## Ported from the reference

From [disk-usage-analyzer](https://github.com/muthuspark/disk-usage-analyzer) (see [NOTICE.md](NOTICE.md)): the
scanner's structure (`scan.rs`: no symlink following, unreadable folders reported as partial results, cancellation,
concurrent subfolder scans), the node model, the tree list with percentage bars and size sorting, the ring chart
layout with its slivers cut-off, colors per top-level branch and polar hit testing, the drawing cache keyed on the
node and bounds, the breadcrumbs, back button and chart switcher, and the tests' shape (hit tests against the
layout, geometry reuse).

Added here: files in the tree and charts (the reference lists folders only), a squarified treemap colored by file
type with a legend (the reference's treemap is slice-and-dice by folder), hover tooltips, selection shared between
list and chart, sortable columns, keyboard navigation, the path field and folder picker, live progress with files per
second and the current path, reveal/open/trash, and the light and dark styling in the macOS and Windows 11 styles,
built from the shared controls (`samples/Shared/Controls`): on Windows a caption row and command bar, Fluent controls
and list selection with the accent pill. Screenshots wait until the scan finished (`SampleApp.ScreenshotWhen`).

Left out: allocated-size accounting (`st_blocks`), hard-link de-duplication and skipping other mounts (the reference
reads them from `stat`; .NET exposes neither block counts nor device ids, so sizes are logical file lengths); the
reference's `--scan-only` mode.
