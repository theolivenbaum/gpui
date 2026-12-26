# Paint

A raster paint app on the C# GPUI port: draw with a pencil, a soft or hard brush and an eraser, drag out lines,
rectangles and ellipses, flood-fill, pick colors, select and move pixels, type text, resize the canvas, and open and save
PNG files, with undo and redo for every step.

| | |
|---|---|
| ![macOS style, light](screenshot-light.png) | ![Windows 11 style, light](screenshot-windows-light.png) |
| ![macOS style, dark](screenshot-dark.png) | ![Windows 11 style, dark](screenshot-windows-dark.png) |

```sh
dotnet run --project samples/Paint                          # a blank canvas
dotnet run --project samples/Paint -- --demo                # starts with a landscape drawn by the app's own tools
dotnet run --project samples/Paint -- picture.png           # opens an image (PNG, JPEG, GIF, BMP, WebP)
dotnet run --project samples/Paint -- --demo --zoom 800     # starts zoomed in (percent), e.g. to see the pixel grid
dotnet run --project samples/Paint -- --screenshot shot.png # headless: the demo drawing, saved as a PNG
dotnet run --project samples/Paint -- --style windows --dark # Windows 11 style (default on Windows), dark
dotnet run --project samples/Paint -- --state picker --screenshot shot.png   # also size, menu, rotate, close
dotnet test --project tests/Gpui.Samples.Paint.Tests
```

## Using it

| | |
|---|---|
| Tools | Select `M`, Pencil `P`, Brush `B`, Eraser `E`, Line `L`, Rectangle `R`, Ellipse `O`, Fill `G`, Eyedropper `I`, Text `T` |
| Colors | Left button paints the primary color, right button the secondary. Click a palette or recent swatch (right-click for the secondary); click a color well to edit it (saturation/brightness, hue, hex). `X` swaps, `D` resets |
| Size | The options bar's slider, or `[` / `]`. The brush and eraser have a soft or hard edge; rectangles and ellipses are outlined or filled; the fill has a tolerance |
| Shapes | `Shift` makes squares and circles, snaps lines to 45°, and draws a freehand stroke straight from where it started |
| Selection | Drag to select, drag inside to move, `Alt`/`⌥`-drag to duplicate, arrows nudge (`Shift`: 10 px). `Ctrl+C`/`X`/`V` copy, cut and paste (as PNG on the system clipboard), `Delete` clears, `Ctrl+A` selects all, `Ctrl+D`/`Return` drops the selection, `Ctrl+Shift+X` crops to it |
| Text | Click the canvas, type in the field under it (the text previews on the canvas), `Return` places it, `Esc` cancels |
| Canvas | Drag the handles on the right and bottom edges, or use the size button in the toolbar (Windows: Image ▸ Resize) |
| Rotate, flip | The rotate menu (toolbar; Windows: Image ▸ Rotate): 90° right `Ctrl+Shift+R`, left `Ctrl+Shift+L`, 180°, flip horizontal `Ctrl+Shift+H`, vertical `Ctrl+Shift+J`. With a selection only the selected pixels turn (around their center, floating until dropped); otherwise the canvas. One undo step |
| View | `Ctrl+=`/`Ctrl+-` zoom, `Ctrl+0` fits, `Ctrl+1` is 100%; `Ctrl`+wheel or pinch zooms at the pointer; wheel scrolls; `Space`-drag or the middle button pans. The pixel grid shows from 800% (`Ctrl+'` toggles it) |
| Files | `Ctrl+N` new, `Ctrl+O` open (or drop an image on the canvas: it's framed in the accent while over it), `Ctrl+S` / `Ctrl+Shift+S` save as PNG. Closing the window with unsaved changes asks Save / Don't Save / Cancel; Save saves (asking where for an untitled image) and then closes |

On macOS, `Ctrl` is `⌘`.

## Styles

The window is built from the shared controls (`samples/Shared`) in either style, light or dark (`--style
macos|windows`, `--light|--dark`):

- **macOS**: a unified toolbar (file and undo buttons, the title with "Edited", rotate, crop and the canvas size), a tool
  rail with the color wells at its foot, an options bar with the tool's settings and the palette, and a status bar.
- **Windows 11**, after Windows 11 Paint: a 48 px caption row with the app icon, the File / Edit / View menus, Save, Undo,
  Redo and the title (`*Untitled - Paint`) before the caption buttons; then a command bar of labelled groups —
  Selection, Image (crop, resize, rotate menu), Tools (pencil, fill, text, eraser, color picker, magnifier), Brushes,
  Shapes (line, rectangle, ellipse; outline or fill), Size (a Fluent slider, soft/hard edge), Colors (Color 1 ringed,
  Color 2, the palette and recent colors as circles, Edit colors opening the picker flyout) — the canvas on its layer,
  and a status bar with the pointer position, selection and canvas size, and a zoom slider. Menus, flyouts and the
  close prompt are the shared Fluent menu, popover and ContentDialog; the caption row is the shared
  `WindowChrome.CaptionBar` (its menus and buttons don't drag the window).

Shared pieces used where the app had local workarounds: menus and flyouts hang below their buttons with
`Controls.Attached`; the canvas size and hex color fields use `TextField.CharacterFilter` / `MaxLength` (digits, 4;
hex and `#`, 9) and the text tool's field `MaxLength`; the palette, recent colors and color wells are flat
`Controls.Swatch`es (click: primary color, right-click: secondary).

## How it works

- **Model** (`Model/`, no UI): `Document` holds the canvas, a premultiplied BGRA `Bitmap` edited in place, and its
  `History`. Every edit runs in a session that keeps the canvas as it was and a coverage mask: tools raise coverage
  (`Raster`: capsule strokes with hard, soft or aliased tips, antialiased rectangles and ellipses, scanline flood fill,
  text masks) and only the touched pixels are recomputed from the saved canvas, so a stroke never darkens where it
  crosses itself and a shape being dragged is simply redrawn. Committing records the changed rectangle (before and after)
  as one undo step. `PixelOps` composites rows four pixels at a time with `Vector128` (scalar fallback). `PaintState`
  is the app's state and pointer logic (tools, colors, selection, text); `Viewport` handles zoom and scrolling;
  `ImageCodec` decodes with `Gpui.Imaging` and has a small PNG encoder (GPUI only decodes).
- **View** (`Views/`): `CanvasRenderer` cuts the canvas, as shown at the current zoom, into 256-pixel device tiles,
  renders each on the CPU (nearest neighbor from 100% up, plus the pixel grid; a box filter below 100%; over a
  checkerboard) and paints it as an image at one texel per device pixel. Each tile keeps one `RenderImage` for its
  lifetime: when the document's dirty region reaches it, only that rectangle is rendered again, into the image's own
  pixels, and marked changed (`RenderImage.MarkPixelsChanged`), so the window uploads just those pixels into the atlas
  tile it already has. Drawing a stroke allocates nothing per frame (`RendererTests`); tiles that scroll away give their
  image back to a pool for the next tile. Overlays (selection,
  text box, brush footprint, resize handles) are quads. `GpuiTextRasterizer` lays text out with GPUI's text system and
  rasterizes its glyphs into the mask the text tool paints.

## Ported from petit-paint, and left out

Ported: the tool set and single-key shortcuts, primary/secondary colors with a 20-color palette and recent colors,
the width slider, undo steps as changed rectangles, the canvas resize handles, zoom levels with wheel and pinch zoom
around the pointer, nearest-neighbor display with a checkerboard and a pixel grid at high zoom, rectangular selection
with lift/move/drop, copy/cut/paste and crop, the text tool's live preview, opening by path or drop and saving PNG.

Left out: the natural-media brushes (crayon, marker, airbrush, calligraphy, oil, watercolor, smudge), patterns,
free-form (lasso) selection and polygons, filters, the tile grid, the font chooser, saving formats
other than PNG and the MCP server. Added here: the soft/hard brush edge, the color picker popover, selection nudging and
Alt-drag duplication. Ported later: flip and rotate (of the canvas or the selection).
