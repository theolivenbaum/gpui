# Samples

Five small desktop apps built with the C# GPUI port, each a separate project, in a shared macOS-like style
(`Shared/`: theme tokens, window chrome with traffic lights, launcher, the embedded Inter font). Each starts from an
open-source Rust GPUI app (MIT), kept as reference source in [`.references/samples`](../.references/samples).

| Sample | What it is | Started from |
|---|---|---|
| [DatabaseExplorer](DatabaseExplorer) | SQLite browser: schema tree, query editor, results grid | cellar |
| [FileExplorer](FileExplorer) | Finder-like file browser | rustyfiles |
| [DiskUsage](DiskUsage) | disk usage analyzer with a sunburst and a treemap | disk-usage-analyzer |
| [VideoEditor](VideoEditor) | timeline video editor | Cut |
| [Paint](Paint) | raster paint app | petit-paint |

```sh
dotnet run --project samples/Paint                       # a window (needs a display)
dotnet run --project samples/Paint -- --dark             # force the dark theme (default: system appearance)
dotnet run --project samples/Paint -- --screenshot p.png # headless: save the first frame and quit
```

`FileExplorer`, `DiskUsage` and `VideoEditor` take `--demo` to work on generated demo content (a folder tree, a
sparse-file tree, a generated project); add it for screenshots. Each sample's README lists its own options, what was
ported from its reference app and what was left out; `NOTICE.md` carries the upstream MIT notice.

| | |
|---|---|
| ![DatabaseExplorer](DatabaseExplorer/screenshot-light.png) | ![FileExplorer](FileExplorer/screenshot-light.png) |
| ![DiskUsage](DiskUsage/screenshot-light.png) | ![DiskUsage treemap](DiskUsage/screenshot-treemap-dark.png) |
| ![VideoEditor](VideoEditor/screenshot-light.png) | ![Paint](Paint/screenshot-dark.png) |

Validated on Linux (headless tests, X11 under Xvfb). The platform-specific parts (trash, reveal in file manager,
file dialogs) have Windows and macOS code paths that have not been run yet.
