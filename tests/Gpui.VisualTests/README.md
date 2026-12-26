# Gpui.VisualTests

Port of `.references/gpui/crates/gpui_visual_tests`: the same catalog of labelled scenes, rendered
on the deterministic test platform (only the bundled fonts, test clock, simulated input) and
rasterized by the software renderer, then compared with the PNGs in `References/` (at most 2 levels
of difference per channel). When a Vulkan device exists (lavapipe in the container), every scene is
also rendered by the Vulkan renderer and compared with the same references (±3, at most 0.2% of
pixels beyond that; `patterns` has a known slash-pattern difference).

```sh
dotnet test --project tests/Gpui.VisualTests                                  # compare
GPUI_UPDATE_VISUAL_REFERENCES=1 dotnet test --project tests/Gpui.VisualTests  # rewrite References/
GPUI_VISUAL_ALL_VARIANTS=1 ...   # also 1.25x and 2x, like Rust (no committed references for those)
GPUI_VISUAL_OUTPUT=dir ...       # where failures write <stem>.actual.png and <stem>.diff.png
GPUI_VISUAL_TEXT_SYSTEM=native ...  # Windows/macOS: lay out and rasterize text with DirectWrite/CoreText
```

`port_extensions` to `port_extensions_5` (`Scenes/PortExtensionScenes.cs`) are port-only: they cover features GPUI for .NET adds (TODO.md,
"Port-only extensions") and have no `Original/` render.

After updating, look at the changed PNGs (each scene's description in `Scenes/` says what correct
output looks like) before committing them. References cover 1x and 1.5x of each scene's variants.

`Original/` holds the original Rust GPUI's renders of the same scenes (1x, light backdrop; wgpu on
lavapipe), written by `scripts/render-original-scenes.sh` (builds and runs Rust's `render_scenes` with
`CARGO_TARGET_DIR` outside the repository, then imports the PNGs through
`GPUI_IMPORT_ORIGINAL_RENDERS`). `OriginalParityTests` compares the port's software renders with them
using upstream's cross-platform metric, the share of pixels in which some channel differs by more than
32, and fails when a scene's share grows more than 0.1% (upstream's margin) beyond its entry in
`OriginalBudgets.cs`. Lower an entry when a change brings the port closer to the original.

Fonts are Rust's: the bundled IBM Plex Sans, Lilex, Noto Arabic/Hebrew/Devanagari, the test fonts,
`GpuiVisualTofu` (ending every fallback list) and Noto Sans CJK SC, a 16 MB download kept out of git
(`bash .references/gpui/crates/gpui_visual_tests/fonts/fetch-cjk-font.sh`, which CI runs). Without it,
scenes with CJK text (`text_scripts`) are skipped.

Differences from Rust: no font-feature toggling. Glyphs are rasterized by HarfBuzz.Net instead of swash; HarfBuzz.Net hints them like swash (TrueType instructions, CFF/CFF2 hints, the autohinter and variation instances give the same outlines; color glyphs are placed and blended like swash's, with antialiasing within a few levels).

With `GPUI_VISUAL_TEXT_SYSTEM=native` (Windows and macOS only) scenes use DirectWrite or CoreText, with the bundled
fonts added, instead of HarfBuzz.Net. The references are HarfBuzz.Net's, so text scenes differ in antialiasing and
hinting by design; compare them with `GPUI_VISUAL_OUTPUT` and with `Original/` (Rust's renders) by eye: glyph placement,
baselines, fallback faces, bidi order and color emoji should agree.
