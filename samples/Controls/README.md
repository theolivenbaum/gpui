# Controls

The gallery of the shared sample controls (`samples/Shared/Controls`, namespace `Gpui.Samples.Ui`): every control in
each of its states (normal, hovered, pressed, focused, disabled, selected) next to live ones, laid out like a design
system page. The toolbar switches this window between the macOS and Windows 11 styles and between light and dark.
See [the shared README](../Shared/README.md) for the API and the migration guide.

| | |
|---|---|
| ![macOS light](screenshot-macos-light.png) | ![Windows 11 light](screenshot-windows-light.png) |
| ![macOS dark](screenshot-macos-dark.png) | ![Windows 11 dark](screenshot-windows-dark.png) |

```sh
dotnet run --project samples/Controls                                  # follows the host OS style and appearance
dotnet run --project samples/Controls -- --style windows --dark
dotnet run --project samples/Controls -- --style macos --state menu --screenshot menu.png
dotnet test --project tests/Gpui.Samples.Controls.Tests
```

`--state` opens a state on launch: `menu` (a context menu), `sheet` (the confirmation sheet), `prompt`
(`window.Prompt`, drawn by the themed prompt sheet), `form` (a form dialog), `choices` (an alert with three buttons,
stacked on macOS), or a section name (`buttons`, `toggles`, `inputs`, `lists`,
`overlays`, `indicators`).
