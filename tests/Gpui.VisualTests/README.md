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
```

After updating, look at the changed PNGs (each scene's description in `Scenes/` says what correct
output looks like) before committing them. References cover 1x and 1.5x of each scene's variants.

Differences from Rust: no Noto CJK font (16 MB download) and no tofu font (HarfBuzz.Net's fallback
would prefer it over the Noto fonts), so uncovered characters draw as `.notdef` boxes; SVG `<text>`
isn't rendered; the cached-view cell is a plain view; `paint_quad` clamps radii; there is no
`MiterClip` join and no font-feature toggling; the scrolled content-mask cell offsets its rows.
