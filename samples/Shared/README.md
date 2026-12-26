# Shared sample code

Every sample compiles `samples/Shared/**/*.cs` (see `samples/Directory.Build.props`) and embeds the Inter font. It
holds:

| File | What |
|---|---|
| `Theme.cs` | `UiStyle` (`MacOS`, `Windows11`), `ThemeMetrics`, the four token sets, shadows, `Theme.For(window)` |
| `SampleApp.cs` | the launcher: command line, fonts, key bindings, the themed prompt, screenshots |
| `WindowChrome.cs` | the window frame: traffic lights or Windows caption buttons, toolbars, the content layer |
| `Controls/*.cs` | the shared controls, namespace `Gpui.Samples.Ui` |
| `Fonts/` | Inter (OFL) |

The [Controls gallery](../Controls) shows every control in every state, in both styles, light and dark:

| | |
|---|---|
| ![macOS light](../Controls/screenshot-macos-light.png) | ![Windows 11 light](../Controls/screenshot-windows-light.png) |
| ![macOS dark](../Controls/screenshot-macos-dark.png) | ![Windows 11 dark](../Controls/screenshot-windows-dark.png) |

## Styles and themes

A theme is a **style** × **appearance**: `Theme.Light`, `Theme.Dark` (macOS), `Theme.WindowsLight`,
`Theme.WindowsDark` (Windows 11 / Fluent 2). `Theme.For(window)` picks one:

1. a per-window override, `Theme.Override(window, style, dark)` (the gallery's switchers; tests);
2. else `Theme.CurrentStyle` (from `--style macos|windows`, default `Theme.HostStyle`: Windows 11 on Windows, macOS
   elsewhere) and `Theme.ForcedDark` (`--dark` / `--light`, default the window's appearance).

Get the theme once per render (`Theme theme = Theme.For(window);`) and pass it down. Never compare against
`Theme.Light`/`Theme.Dark` to decide light or dark: use `theme.IsDark`; for the style use `theme.IsWindows` /
`theme.Style`.

### Tokens

Colors (all `Hsla`):

| Token | Use |
|---|---|
| `WindowBackground`, `Sidebar` | window (Windows: Mica #F3F3F3 / #202020), sidebar / navigation pane |
| `Surface` | content surfaces: lists, editors (Windows: the layer over Mica, flattened) |
| `Card`, `Popover`, `Canvas` | cards; menus, popovers, tooltips, dialogs; the backdrop behind a document or canvas |
| `Control`, `ControlHover`, `ControlPressed` | button and segment fills |
| `Input`, `InputFocused` | text field fill at rest / focused |
| `Recess`, `Track`, `Knob` | wells and the segmented track; slider/progress track; slider thumb, switch knob |
| `Text`, `SecondaryText`, `TertiaryText`, `DisabledText` | text |
| `Separator`, `Border`, `StrongBorder` | hairlines; control borders; unchecked checkbox / radio / off-switch outline |
| `Accent`, `AccentHover`, `AccentPressed`, `OnAccent` | accent fills and the text on them (black in Windows dark) |
| `Selection`, `SelectionText` | selected row while the list is focused (macOS: solid accent; Windows: subtle fill + pill) |
| `SelectionInactive`, `SelectionInactiveText` | selected row while the list isn't focused / the window isn't key |
| `RowHover`, `AlternateRow` | hovered row; every other row |
| `FocusRing`, `Scrim` | keyboard focus ring; the dimming layer behind sheets |
| `Folder` | folder icons: Finder's blue (macOS), File Explorer's manila (Windows; `Yellow` turns lemon in dark) |
| `Red` … `Pink` | the system palette of the style |

Shadows (cached arrays, no per-frame allocation): `PopoverShadow`, `ControlShadow` (Fluent: the elevation stroke),
`AccentControlShadow`, `CardShadow`, `DialogShadow`, `TooltipShadow`, `KnobShadow`.

Metrics, `theme.Metrics.*`: `ControlHeight` (26 / 32), `SmallControlHeight`, `LargeControlHeight`, `ControlRadius`
(7 / 4), `SmallRadius` (5 / 4), `CardRadius` (10 / 8), `TitlebarHeight` (38 / 32), `ToolbarHeight` (46 / 48 command
bar), `RowHeight` (26 / 32), `NavItemHeight` (28 / 36), `SidebarWidth`, and the type ramp `BodyText` (13 / 14),
`CaptionText` (11 / 12), `HeadlineText`, `SubtitleText` (15 / 20), `TitleText` (22 / 28).

Font: `theme.Font` — Inter for macOS; for Windows 11, Segoe UI Variable when the system has it (on Windows), else
Inter. Segoe is not redistributable and is never bundled. `WindowChrome.Frame` sets it on the window; overlays
(`Popover`, `Tooltip`, `Dialog`) set it themselves since deferred content doesn't inherit.

The old constants (`Theme.RadiusSmall`, `Theme.TextBody`, `Theme.TitlebarHeight`, `Theme.FontFamily`, …) are the macOS
values, kept so unmigrated code compiles. Migrated code uses `theme.Metrics.*` and `theme.Font`.

## Controls (`using Gpui.Samples.Ui;`)

All builders are static methods of `Controls` returning a `Div` (style it further, e.g. `.Flex1()`). State lives in
your view; callbacks take `(…, Window, App)`. Wrap view methods with `cx.Listener<ClickEvent>((v, _, w, c) => …)` or
`(…, app) => cx.Entity.Update(app, (v, c) => …)`.

`ControlState` forces a look: `Normal` (live hover/press), `Hovered`, `Pressed`, `Focused` (draws the focus ring),
`Disabled` (no callbacks). Use `Disabled` instead of an `enabled` bool.

| Control | Signature (abridged) |
|---|---|
| Button | `Button(id, theme, label?, onClick?, icon?, ButtonKind kind = Bordered, ControlSize size = Regular, state, shortcut?, tooltip?)` — kinds `Bordered`, `Primary`, `Plain`, `Destructive` (red label), `DestructivePrimary` (red fill), `Toolbar` (bordered on macOS, a subtle AppBarButton on Windows) |
| IconButton | `IconButton(id, theme, icon, onClick?, size, state, toggled, tooltip?, color?)` |
| Segmented | `Segmented<T>(id, theme, IReadOnlyList<Segment<T>>, selected, onSelect?, SegmentedWidth.Hug/Fill, state, size)`; `Segment<T>(Value, Label?, Icon?, Enabled)` |
| Pivot | `Pivot<T>(id, theme, tabs, selected, onSelect?, SegmentedWidth, state)` — text tabs over a page: Fluent Pivot/SelectorBar (semibold selection over the 16 × 3 accent pill) on Windows, `Segmented` on macOS |
| Toggle | `Toggle(id, theme, on, Action<bool, Window, App>? onChange, label?, state)` — macOS switch / Fluent ToggleSwitch |
| Checkbox | `Checkbox(id, theme, CheckState, label?, onToggle?, state)` — `Unchecked`, `Checked`, `Mixed` |
| RadioButton | `RadioButton(id, theme, selected, label, onSelect?, state)` |
| Slider | `Slider(id, theme, SliderDrag drag, value, min, max, onChange, onCommit?, width?, state, step)` — keep one `SliderDrag` per slider in the view; the drag is tracked at the window level, so it continues outside the slider until release; `onCommit` gets the final value (one undo step) |
| DragArea | `DragArea(id, width, height, SliderDrag, paint, onChange(x, y, …), cursor)` — a 2D drag surface (color fields, scrubbers) with the same tracking |
| ProgressBar | `ProgressBar(theme, double? value, phase, state)` — null value = indeterminate, `phase` (0–1, advance with a timer) places the moving segment |
| TextField | entity: `TextField.Create(cx, placeholder, text, TextFieldChrome.Box/Search/Bare)`; render with `field.AsView()`; `CharacterFilter` (`Func<char, bool>`, e.g. `TextField.Digits`, `TextField.HexColor`) and `MaxLength` constrain typing, pasting and IME input |
| Menu | `Menu(id, theme, IReadOnlyList<MenuEntry>, dismiss, minWidth, highlighted, header?)` — `header` goes above the rows with a full-width separator; `MenuIconRow(id, theme, commands, dismiss)` is Windows 11's cut/copy/rename/share/delete icon strip for it (icon + label tooltip, dismisses, then runs). `ContextMenu(position, menu)` places a menu at a window point above everything; `Attached(popover, anchor, gap)` as the last child of a `.Relative()` trigger hangs it below the trigger (`TopLeft`: left edges aligned, `TopRight`: right edges, `TopCenter`: centered; bottom anchors: above it) |
| MenuEntry | `new MenuEntry(id, label, action) { Icon, Shortcut, Enabled, Checked, Kind = Normal/Destructive }`, `MenuEntry.Separator`, `MenuEntry.Header("…")` |
| Popover, Tooltip | `Popover(theme)` (a flyout surface: add children); `Tooltip(theme, text, shortcut?)`; `div.WithTooltip(theme, text, shortcut?)` |
| Sheet | `Sheet(id, theme, FocusHandle, SheetSpec, onConfirm, onCancel?, extra?)` — scrim + macOS sheet / Fluent ContentDialog; Return confirms, Escape cancels; `new SheetSpec(title, confirmLabel) { Message, Icon, CancelLabel, Tone = Destructive }` |
| Dialog | `Dialog(id, theme, focus, title, message?, icon?, buttons, onConfirm?, onCancel?, extra?, width?, DialogLayout.Alert/Form)` — the un-deferred frame (wrap in `Deferred(...).WithPriority(2)`). Buttons in the style's reading order (Windows: primary first; macOS: default last); the dialog sizes them: shared footer width (Windows), side by side (macOS alert, ≤ 2), stacked full width with the default on top (macOS alert, > 2), right-aligned at their own width (macOS form). `Form`: left-aligned title, `message` as the description, `extra` as the form |
| ListRow | `ListRow(id, theme, RowSelection, RowStripe, height?, state)` + `Selection(selected, window, listFocus)`, `RowText`, `RowSecondaryText`, `RowFill`, `SelectionPill` |
| TreeRow | `TreeRow(id, theme, RowSelection, depth, icon?, label, TreeExpansion.Leaf/Collapsed/Expanded, onToggle?, iconColor?, trailing?, TrailingVisibility.Always/OnHover, height?, indent?, state)` — an outline / TreeView row with the `ListRow` selection rules; add `.OnClick`/`.OnMouseDown` to select. `Disclosure(id, theme, expansion, onToggle?, color?, size)` is its chevron alone (for a tree table's name cell); it toggles on mouse down and stops the press |
| NavItem, Sidebar | `NavItem(id, theme, icon?, label, selected, onClick?, trailing?, state)`; `Sidebar(theme, width?, SidebarPadding.Padded/None)` (the pane; `None` leaves padding and gaps to the content) |
| Card, SectionHeader, Separator | `Card(theme)`; `SectionHeader(theme, text, LetterCase)`; `Separator(theme, Orientation.Horizontal/Vertical, length)` |
| Badge, Swatch | `Badge(theme, text, BadgeTone)`; `Swatch(id, theme, Hsla or Background, selected, onClick?, SwatchShape, size, SwatchStyle.Ringed/Flat, onSecondaryClick?, tooltip?, tooltipDetail?)` — `Flat` fills the swatch (palettes, color wells; accent edge and focus glow when selected); `onSecondaryClick` answers a right-click |
| Icons | `Controls.Icon(IconSource, color, size)`; `IconSource` converts from a `Symbol`, SVG bytes or an asset path |
| Focus | `FocusRing(theme, radius)`, `div.WithFocusRing(theme, state, radius)`, `Interactive(div, state, hover, pressed)` for your own controls |
| Shortcut | `Controls.Shortcut("Ctrl+Shift+S")` → `⇧⌘S` on macOS |

`Symbol` is the shared line icon set (16-unit grid, 1.3 px strokes): chevrons, check, close, plus/minus, search,
trash, folder, folder-plus, document, link, disk, home, open, refresh, stop, warning, info, copy, pencil, play, pause,
undo, redo, import, export, gear, grid, list, sidebar, eye, image, sun, moon, more, filter, sort, star, clock, sunburst,
treemap, palette and the window caption glyphs. Keep app-specific icons in the app (as `byte[]` or assets); they work
everywhere an `IconSource` is taken.

### TextField

```csharp
Entity<TextField> field = TextField.Create(cx.App, "Search", chrome: TextFieldChrome.Search);
cx.Subscribe<TextField, TextFieldChanged>(field, (v, _, e, c) => v.Filter(e.Text, c)).Detach();
cx.Subscribe<TextField, TextFieldSubmitted>(field, (v, _, e, c) => v.Run(e.Text, c)).Detach();
cx.Subscribe<TextField, TextFieldCancelled>(field, (v, _, _, c) => v.CloseSearch(c)).Detach();
field.Update(cx.App, (f, fc) => f.SetText("initial", fc));      // no Changed event; f.Clear(fc) emits one
field.Update(cx.App, (f, _) => f.ClaimedKeys = TextFieldKeys.Enter); // let Escape reach your own bindings
```

Placeholder, focus ring (macOS) / accent underline (Windows), horizontal scrolling, mouse and Shift-arrow selection,
word movement, double-click select-all, ⌘A/C/X/V, IME via the platform input handler. Properties: `Content`,
`SelectedRange`, `SelectedText`, `Placeholder`, `Chrome`, `FontSize`, `IsEnabled`, `FocusHandle`. Its key context is
`UiTextField`; `Controls.BindKeys` (called by `SampleApp.Install`) binds its keys.

### Window chrome

```csharp
Div toolbar = WindowChrome.Toolbar(window, cx.App, theme, "Disk Usage",
    leading: …, center: pathFieldAndScanButton, trailing: segmentedAndActions, appIcon: Symbol.Sunburst);
return WindowChrome.Frame(window, cx.App, theme,
    WindowChrome.ContentLayer(theme, body /*, ContentCorner.RoundedTopLeft beside a navigation pane */), toolbar);
```

- macOS: one 46 px unified strip: traffic lights, `leading`, `center` (centered; the title when null), `trailing`.
- Windows 11: a 32 px caption row (app icon and title left; minimize, maximize/restore and close 46 × 32 at the right,
  close hovers #C42B1C), then a 48 px command bar (`leading`, `center` flexible and left-aligned, `trailing`). Use
  `ButtonKind.Toolbar` / `IconButton` there. `ContentLayer` puts the content on the layer surface with its hairline.
- `WindowChrome.CaptionBar(window, theme, title, icon, leading?, trailing?, height?)`: a Windows 11 caption row with
  app content (Paint's menus and quick-access buttons before the title), for apps that put commands in the caption.
- **Buttons on a drag strip.** `Window.WindowControlAreaAt` returns the area of the frontmost hitbox that has one, and
  ordinary buttons don't stop that search, so a button drawn on the caption row reports `Drag` (on Windows the OS
  would start a window drag on press). `Titlebar`, `Toolbar` and `CaptionBar` pass their slots through
  `WindowChrome.CaptionContent(content)`, which makes a `Div` `.Occlude()` in place (other elements are wrapped); the
  strip still drags around the slots. Wrap a non-interactive title in `WindowChrome.Draggable(...)` so it keeps dragging,
  and use `CaptionContent` for buttons on a strip you build yourself.
- In the Windows style `Frame` hides the native titlebar (`window.SetNativeTitlebarVisibility(false)`, AppKit's traffic
  lights on macOS) and shows it again for the macOS style.
- `WindowChrome.Titlebar(window, cx, theme, center, trailing)` still works for unmigrated apps (in Windows style it
  renders the caption row with the content before the caption buttons).
- The caption buttons and drag strip carry `WindowControlArea`s. On a native Win32 window (the samples request
  `WindowDecorations.Client`), the backend maps them in `WM_NCHITTEST`, so they act as the real caption buttons
  (untested on Windows so far; see TODO.md).

## SampleApp

- `SampleApp.Run(args, launch)`: parses `--dark|--light`, `--style macos|windows`, `--state <name>`,
  `--screenshot out.png`; calls `Install(cx)` (fonts, `Theme.ResolveFonts`, `Controls.BindKeys`,
  `cx.SetPromptBuilder(PromptSheet.Build)` so `window.Prompt(...)` shows the themed sheet); then `launch(cx)`.
- Tests: call `SampleApp.Install(cx.App)` (or at least `Controls.BindKeys`) and use `Theme.Override(window, style,
  dark)` in the window builder rather than the statics, so tests can run in parallel.
- `SampleApp.State`: the `--state` value; show that state on launch (open a menu, a sheet, a section) for screenshots.
- `SampleApp.ScreenshotWhen(app => settled)`: the screenshot waits (polling, up to 20 s) until every registered
  condition holds, then 250 ms, instead of a fixed delay. Register it in your launch when the first frame isn't final.
- `SampleApp.PositionalArguments(args, "--view")`: positional arguments without the shared options' values (don't
  take `windows` from `--style windows` for a file name).
- `SampleApp.WindowOptions(cx, title, w, h, minW, minH)`: client decorations; on macOS a transparent titlebar with the
  traffic lights placed for the 46 px toolbar.

## Migrating an app (phase 2)

1. `samples/<App>/<App>.csproj`: add `<ItemGroup><Using Include="Gpui.Samples.Ui" /></ItemGroup>`. In the test project's
   `Usings.cs`, add `global using Gpui.Samples.Ui;` (and `global using Gpui.Samples;`).
2. Delete `Views/Controls.cs` and the `TextField.cs`/`PathField.cs` copy; fix the compile errors with the table below.
   Keep app-specific pieces (Paint's tool rail, VideoEditor's timeline) in the app, built from tokens and
   `Controls.Interactive`/`WithFocusRing`.
3. Replace hard-coded metrics: `Theme.TextBody` → `theme.Metrics.BodyText`, `Theme.TextSmall` →
   `theme.Metrics.CaptionText`, `Theme.RadiusMedium` → `theme.Metrics.ControlRadius`, `Theme.RadiusSmall` →
   `theme.Metrics.SmallRadius`, `Theme.RadiusLarge` → `theme.Metrics.CardRadius`, `Theme.TitlebarHeight` →
   `theme.Metrics.TitlebarHeight` / `ToolbarHeight`, `Theme.FontFamily` → `theme.Font`; ad-hoc colors → tokens
   (scrim → `theme.Scrim`, alternate rows → `theme.AlternateRow`, canvas backdrop → `theme.Canvas`, inactive selection →
   `theme.SelectionInactive`, tracks → `theme.Track`/`theme.Recess`, popovers → `Controls.Popover(theme)`).
4. Build the toolbar with `WindowChrome.Toolbar` and wrap the body in `WindowChrome.ContentLayer`; sidebars with
   `Controls.Sidebar` + `NavItem` (`ContentCorner.RoundedTopLeft` next to it on Windows).
5. Lists: `Controls.ListRow` with `Controls.Selection(selected, window, listFocus)`; text colors from `RowText`.
6. Sheets: `Controls.Sheet(...)` with a `FocusHandle` you focus when showing it; drop your own Return/Escape bindings
   for the sheet (the `UiSheet` context has them). Native prompts already use `PromptSheet`.
7. Positional arguments: skip `--style`/`--state` values (`SampleApp.PositionalArguments`).
8. Screenshots: `SampleApp.ScreenshotWhen(...)` for async startup; regenerate `screenshot-*.png` (keep names) and add
   `screenshot-windows-light.png` / `screenshot-windows-dark.png`; add a test that opens the app with
   `Theme.Override(w, UiStyle.Windows11, dark)`.
9. Check every combination: `--style macos|windows` × `--light|--dark`.

Before → after:

```csharp
// before (VideoEditor)
Controls.Button("split", theme, "Split", onClick, Icon.Split, disabled: !canSplit)
Controls.Segmented("aspect", theme, [("16:9", "16:9"), ("4:3", "4:3")], current, onSelect)
Controls.SliderTrack(theme, fraction, dragging)            // plus the view's own drag handling
// after
Controls.Button("split", theme, "Split", onClick, Icons.Data(Icon.Split), state: canSplit ? ControlState.Normal : ControlState.Disabled)
Controls.Segmented<string>("aspect", theme, [new("16:9", "16:9"), new("4:3", "4:3")], current, onSelect)
Controls.Slider("volume", theme, _volumeDrag, clip.Volume, 0, 2, onChange, onCommit)

// before (DatabaseExplorer)
Controls.Button("run", theme, "Run", Icons.Play, ButtonStyle.Primary, onClick, enabled: !running, shortcut: "⌘↩")
Controls.Field(theme, focused, editor)
// after
Controls.Button("run", theme, "Run", onClick, Icons.Play, ButtonKind.Primary, state: running ? ControlState.Disabled : ControlState.Normal, shortcut: Controls.Shortcut("Ctrl+Enter"))
// a CodeEditor in single-line mode can stay; frame it like a field or switch to TextField

// before (FileExplorer / Paint)
Controls.ToolbarButton("back", Icons.ChevronLeft, theme, canGoBack, onClick, "Back")
Controls.PushButton("ok", "Delete", theme, ButtonStyle.Destructive, onClick)
Controls.Checkbox("fill", theme, "Fill", on, onToggle)
// after
Controls.IconButton("back", theme, Symbol.ChevronLeft, onClick, state: canGoBack ? ControlState.Normal : ControlState.Disabled, tooltip: "Back")
Controls.Button("ok", theme, "Delete", onClick, kind: ButtonKind.DestructivePrimary)
Controls.Checkbox("fill", theme, on ? CheckState.Checked : CheckState.Unchecked, "Fill", onToggle)

// before (a hand-made sheet)
Div().Absolute().Inset0().Bg(Hsla.Black.WithAlpha(0.12f)).Child(card with two buttons and key bindings)
// after
Controls.Sheet("trash-sheet", theme, _sheetFocus, new SheetSpec("Move “x” to the Trash?", "Move to Trash")
    { Message = detail, Icon = Symbol.Trash, Tone = SheetTone.Destructive }, onConfirm, onCancel)
```

Names to watch: the shared types live in `Gpui.Samples.Ui`; types in the `Gpui` namespace win over `using`s inside
`Gpui.Samples.*` namespaces, which is why the menu row type is `MenuEntry` (`Gpui.MenuItem` is the app menu) and
`Separator` takes `Gpui.Orientation`. A namespace named `Gpui.Samples.Controls` would shadow the `Controls` class (the
gallery project is `Gpui.Samples.Gallery` for that reason). Delete your local `Controls`/`ButtonKind`/`TextField`
before adding the `using`, or the local ones win.

Phase 2 also adds app features: Paint's unsaved-changes prompt on close (`Window.OnWindowShouldClose` +
`window.Prompt`, which shows the themed sheet), VideoEditor project save/load, OS file drop and audio playback. A
separate framework change adds in-place image updates and a public `PathBuilder` stroke API in `src/`; use those
rather than working around them in the apps.
