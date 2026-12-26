# Samples

Five small desktop apps built with the C# GPUI port, each a separate project, sharing one control library and theme
([`Shared/`](Shared/README.md): theme tokens in a macOS and a Windows 11 style, window chrome, the controls in
`Gpui.Samples.Ui`, launcher, the embedded Inter font), plus [Controls](Controls), a gallery of the shared controls. Each starts from an
open-source Rust GPUI app (MIT), kept as reference source in [`.references/samples`](../.references/samples).

| Sample | What it is | Started from |
|---|---|---|
| [Controls](Controls) | gallery of the shared controls in both styles | — |
| [DatabaseExplorer](DatabaseExplorer) | SQLite browser: schema tree, query editor, results grid | cellar |
| [FileExplorer](FileExplorer) | Finder-like file browser | rustyfiles |
| [DiskUsage](DiskUsage) | disk usage analyzer with a sunburst and a treemap | disk-usage-analyzer |
| [VideoEditor](VideoEditor) | timeline video editor | Cut |
| [Paint](Paint) | raster paint app | petit-paint |

```sh
dotnet run --project samples/Paint                       # a window (needs a display)
dotnet run --project samples/Paint -- --dark             # force the dark theme (default: system appearance)
dotnet run --project samples/Paint -- --style windows    # Windows 11 style (default: the host OS's; macos elsewhere)
dotnet run --project samples/Paint -- --screenshot p.png # headless: save the first frame and quit
```

`FileExplorer`, `DiskUsage` and `VideoEditor` take `--demo` to work on generated demo content (a folder tree, a
sparse-file tree, a generated project); add it for screenshots. `--state <name>` opens an app-defined state for
screenshots (the gallery's `menu`, `sheet`, …). Every app is on the shared controls and supports both
styles (`--style macos|windows`). Each sample's README lists its own options, what was
ported from its reference app and what was left out; `NOTICE.md` carries the upstream MIT notice.

| | |
|---|---|
| ![Controls, macOS](Controls/screenshot-macos-light.png) | ![Controls, Windows 11](Controls/screenshot-windows-dark.png) |
| ![DiskUsage, Windows 11](DiskUsage/screenshot-windows-light.png) | ![DiskUsage treemap, Windows 11](DiskUsage/screenshot-windows-dark.png) |
| ![DatabaseExplorer](DatabaseExplorer/screenshot-light.png) | ![DatabaseExplorer, Windows 11](DatabaseExplorer/screenshot-windows-dark.png) |
| ![FileExplorer](FileExplorer/screenshot-light.png) | ![FileExplorer, Windows 11](FileExplorer/screenshot-windows-light.png) |
| ![DiskUsage](DiskUsage/screenshot-light.png) | ![DiskUsage treemap](DiskUsage/screenshot-treemap-dark.png) |
| ![VideoEditor](VideoEditor/screenshot-light.png) | ![VideoEditor, Windows 11](VideoEditor/screenshot-windows-dark.png) |
| ![Paint](Paint/screenshot-dark.png) | ![Paint, Windows 11](Paint/screenshot-windows-light.png) |

Validated on Linux (headless tests, X11 under Xvfb). The platform-specific parts (trash, reveal in file manager,
file dialogs) have Windows and macOS code paths that have not been run yet.
