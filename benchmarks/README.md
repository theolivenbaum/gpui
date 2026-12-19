# Benchmarks: C# port vs. original Rust GPUI

Both sides run the **same workloads with the same harness**: 500 ms warm-up, then the median of
25 timed batches of ~80 ms each. `run.sh` runs each side 3 times, interleaved, and
`Compare.cs` reports the median of the per-run medians.

- **Rust:** `rust/` builds the original GPUI from `.references/gpui` (Cargo.lock copied from there),
  `--release` with thin LTO. It calls GPUI's own APIs: `taffy` 0.16.1 (GPUI's layout engine),
  `CosmicTextSystem` from `gpui_renderer_wgpu` (GPUI's Linux/Windows text system: cosmic-text +
  swash), and `TestAppContext` with that text system for whole frames.
- **C#:** `Gpui.Benchmarks/` calls `Gpui.Layout`, `OpenTypeTextSystem` and `TestAppContext`,
  Release build with tiered PGO.

Run with `./run.sh` (set `RUNS` to change the run count). `GPUI_BENCH_CHECK=1` makes both
binaries print layout results instead, to check they compute the same thing.

## Results

Linux container, 4 vCPU Intel Xeon @ 2.10 GHz, rustc 1.100.0, .NET 11.0.100-rc.3. Lower is better;
**C# / Rust < 1 means the port is faster.**

| Benchmark | Rust GPUI | C# port | C# / Rust | C# alloc/op |
|---|---:|---:|---:|---:|
| `frame/boxes_1000` | 1.33 ms | 2.28 ms | 1.71× | 5.0 KB |
| `frame/labels_200` | 883.6 µs | 3.30 ms | 3.74× | 10.8 KB |
| `frame/labels_200_cached` | 307.9 µs | 843.0 µs | 2.74× | 2.1 KB |
| `layout/flex_grid_100x10` | 621.7 µs | 912.6 µs | 1.47× | 0 B |
| `layout/nested_wrap_d5_b4` | 7.39 ms | 3.35 ms | 0.45× | 0 B |
| `port_only/software_render_labels_1280x800` | — | 727.6 µs | — | 0 B |
| `port_only/software_render_labels_1280x800_parallel` | — | 389.9 µs | — | 120 B |
| `port_only/software_render_paths_1280x800` | — | 8.88 ms | — | 0 B |
| `port_only/software_render_paths_1280x800_parallel` | — | 2.60 ms | — | 120 B |
| `port_only/vulkan_render_labels_1280x800` (lavapipe) | — | 2.69 ms | — | 0 B |
| `port_only/vulkan_render_paths_1280x800` (lavapipe) | — | 26.5 ms | — | 0 B |
| `text/layout_line_code_ligatures` | 58.7 µs | 43.5 µs | 0.74× | 6.0 KB |
| `text/layout_line_latin_80` | 27.2 µs | 30.1 µs | 1.11× | 7.2 KB |
| `text/rasterize_glyph_16px_2x` | 6.6 µs | 8.7 µs | 1.32× | 472 B |

The `text/*` rows were re-measured with HarfBuzz.Net 0.1.0-preview.2 (the full managed HarfBuzz
port, plus bidi and script itemization per line); the other rows predate it. With 0.1.0-preview.3
(pre/post context across font runs, color glyph detection per run, logical-order wrapping) an
interleaved A/B against preview.2 on a busy container (5 runs each, median of medians) showed no
difference beyond noise: `layout_line_code_ligatures` 46.6 vs 47.1 µs, `layout_line_latin_80`
36.6 vs 34.1 µs, `rasterize_glyph_16px_2x` 9.2 vs 9.1 µs (minimums 42.0 vs 42.0, 24.4 vs 24.5,
8.4 vs 8.2 µs), so the table keeps the quieter preview.2 numbers.

### What each benchmark measures

| Benchmark | Workload |
|---|---|
| `layout/flex_grid_100x10` | Build and lay out a 1,111-node flex tree (100 rows × 10 cells with grow, margins, gap, padding) |
| `layout/nested_wrap_d5_b4` | Build and lay out a 1,365-node tree, 5 levels of alternating row/column `flex-wrap` with `space-between` |
| `text/layout_line_latin_80` | Shape an 81-character Latin line in IBM Plex Sans at 16 px (platform `layout_line`, uncached) |
| `text/layout_line_code_ligatures` | Shape a 69-character code line in Lilex (heavy `calt` ligatures) at 14 px |
| `text/rasterize_glyph_16px_2x` | Raster bounds + rasterize 'g' at 16 px, 2× scale |
| `frame/boxes_1000` | Re-render a view of 1,000 bordered, rounded divs: render + layout + prepaint + paint into a Scene |
| `frame/labels_200` | Re-render a view of 200 flex rows with two text labels each (~10k glyphs) |
| `frame/labels_200_cached` | The same rows, each a cached view (`Entity.Cached` / `Entity::cached`, 23 px tall): the root re-renders and lays out 200 empty boxes, every row replays last frame's prepaint/paint output |
| `port_only/software_render_labels_1280x800` | C# only: CPU-rasterize a 60-row label scene to a 1280×800 framebuffer. GPUI has no CPU renderer to compare with. |
| `port_only/vulkan_render_labels_1280x800` | C# only: the same scene on the Vulkan renderer, including submit, wait and readback of the 1280×800 target. Skipped without a Vulkan device. In this container the device is lavapipe (Vulkan on the CPU), so the number measures llvmpipe, not a GPU. |
| `port_only/software_render_labels_1280x800_parallel` | C# only: the label scene with the software renderer's bands shared between the caller and background-executor workers (4 vCPU); the 120 B are the thread pool's work items |
| `port_only/software_render_paths_1280x800` | C# only: a path-heavy frame, a filled 2,000-point area chart across the frame plus 300 even-odd icon rings (24-gons, two contours), CPU-rasterized |
| `port_only/software_render_paths_1280x800_parallel` | C# only: the same path frame with parallel bands |
| `port_only/vulkan_render_paths_1280x800` | C# only: the same path frame on the Vulkan renderer (lavapipe here), including readback |

## Reading the results

- **Whole frames:** see the note in [RESULTS.md](RESULTS.md) on the bounds-tree port, which made both
  frame benchmarks slower (tree work and non-monotonic sprite sorting) in exchange for GPUI's batching.
  Before it, `boxes_1000` was on par with Rust and `labels_200` was 2.8× slower: per-glyph paint
  work (cache lookups, sprite emission) and text measurement during layout are the remaining gaps.
  Both frame benchmarks are allocation-light in C# (≈5–10 KB per frame) thanks to per-frame element
  pooling, which mirrors Rust's element arena.
- **Text shaping** is now like for like: both sides run bidi analysis (UAX #9), script
  itemization (UAX #24) and HarfBuzz shaping (rustybuzz in cosmic-text, the managed HarfBuzz.Net
  port here) per line. The port is 1.1× slower on plain Latin and 0.74× (faster) on
  ligature-heavy code; HarfBuzz.Net itself is still 2–5× slower than native HarfBuzz (see its
  TODO.md), so there is headroom. Rasterization is 1.3× slower, mostly because the port flattens
  curves at 0.01 px for FreeType-matching coverage.
- **Layout:** `flex_grid` (identical results on both sides) is 1.5× slower in C#, mostly in the
  flexbox algorithm's large per-item structs and nullable-float arithmetic.
- ⚠️ **`nested_wrap` is not comparable.** The port is a translation of Taffy **0.9.2**; GPUI uses
  Taffy **0.16.1**, and they **compute different layouts** for this tree (with no size on the root:
  Rust 212×818, C# 422×598). With the root sized 800×600, the port matches Chromium exactly (children
  399×180 at y = 1 and y = 210), while Taffy 0.16.1 gives 399×204 at y = 1 and y = 395. So this row
  times different amounts of work. The divergence is tracked in [TODO.md](../TODO.md).

## Renderer work (port-only rows)

Interleaved runs of the commit before and after the renderer work (3 runs each, median of medians, same
container, load from other jobs present):

| Benchmark | Before | After | |
|---|---:|---:|---|
| `software_render_labels_1280x800` | 835 µs | 728 µs | SIMD coverage blending (bit-identical to the scalar loop) |
| `software_render_labels_1280x800_parallel` | — | 390 µs | row bands on the background executor, byte-identical output |
| `software_render_paths_1280x800` | 18.1 ms | 8.88 ms | SIMD blending of solid path rows, band-sized accumulation buffers, per-band edge bins |
| `software_render_paths_1280x800_parallel` | — | 2.60 ms | |
| `vulkan_render_labels_1280x800` | 2.75 ms | 2.69 ms | unchanged (no paths) |
| `vulkan_render_paths_1280x800` | 477 ms | 26.5 ms | path edges binned into row bands; each pixel sums only its row's edges |

The port-only rows of the results table come from the "after" runs (they used to read 838 µs and 6.70 ms,
measured on an older build). `RESULTS.md` is regenerated by `run.sh` and still holds the older full run.

## Optimizations these benchmarks drove

Before tuning, `frame/labels_200` took **12.7 ms** (14× Rust) and `frame/boxes_1000` allocated
2.5 MB per frame. Fixes, in order of impact:

1. Cache glyph raster bounds instead of decoding each outline every frame (12.7 → 4.1 ms).
2. Cache shaped paragraphs across frames and layout probes, and cache the resolved inherited
   `TextStyle` per stack level (4.1 → 3.6 ms).
3. Replace closures on the paint path with push/pop stacks, and pool elements per frame the way
   Rust's element arena does (boxes: 2.5 MB → 4.6 KB allocated per frame).
4. A per-window glyph cache like Rust's, so one lookup with a hand-written hash resolves a glyph's
   bounds and atlas tile, and a memoized device-pixel content mask (3.2 → 2.4 ms).
5. Exact curve-extrema glyph bounds instead of flattening the outline (bounds 3.5 µs → 0.9 µs).
