# Benchmarks: C# port vs. original Rust GPUI

Both sides run the **same workloads with the same harness**: at least 500 ms of warm-up, then the median of
25 timed batches of ~80 ms each. `run.sh` runs each side 3 times, interleaved, and
`Compare.cs` reports the median of the per-run medians. The C# side runs each benchmark in its own process (as
BenchmarkDotNet does; `SHARED_PROCESS=1` runs them all in one) and keeps warming up until the JIT has compiled
nothing for 250 ms: tiered PGO otherwise times a benchmark on code compiled for whatever ran before it in the
process, or before tiering has finished (see "Layout: style copies and the harness" below).

- **Rust:** `rust/` builds the original GPUI from `.references/gpui` (Cargo.lock copied from there),
  `--release` with thin LTO. It calls GPUI's own APIs: `taffy` 0.16.1 (GPUI's layout engine),
  `CosmicTextSystem` from `gpui_renderer_wgpu` (GPUI's Linux/Windows text system: cosmic-text +
  swash), and `TestAppContext` with that text system for whole frames.
- **C#:** `Gpui.Benchmarks/` calls `Gpui.Layout`, `OpenTypeTextSystem` and `TestAppContext`,
  Release build with tiered PGO.

Run with `./run.sh` (set `RUNS` to change the run count). `GPUI_BENCH_CHECK=1` makes both
binaries print layout results instead, to check they compute the same thing.

## Results

Linux container, 4 vCPU Intel Xeon @ 2.30 GHz, rustc 1.100.0, .NET 11.0.100-rc.3. Lower is better;
**C# / Rust < 1 means the port is faster.** Full run (`RUNS=5 ./run.sh`) against upstream GPUI 9b5c8f9 with
HarfBuzz.Net 26.12.9903, on a container shared with other jobs (load average 3–5: per-run medians spread widely, e.g. `frame/labels_200`
586–915 µs in C# and 660–773 µs in Rust; the table has the medians of medians, as `Compare.cs` reports). Both sides' `frame/*`
benchmarks deliver the frame after the notify (`RunFrame()` / `run_frame()`): since the upstream sync, test apps draw
only on display ticks. Text frames had fallen to 1.1–1.2× Rust; the port-only extensions had made the scene's
primitives and styles larger and given them object references (see "Frames after the port-only extensions" below).
Lines are shaped word by word between UAX #14 break opportunities, as GPUI's cosmic-text path does
(`ShapeSpan::build`).

| Benchmark | Rust GPUI | C# port | C# / Rust | C# alloc/op |
|---|---:|---:|---:|---:|
| `frame/boxes_1000` | 1.03 ms | 821.3 µs | 0.80× | 312 B |
| `frame/labels_200` | 670.0 µs | 632.2 µs | 0.94× | 9.5 KB |
| `frame/labels_200_cached` | 247.5 µs | 219.1 µs | 0.89× | 1.7 KB |
| `layout/flex_grid_100x10` | 477.3 µs | 442.6 µs | 0.93× | 0 B |
| `layout/nested_wrap_d5_b4` | 6.85 ms | 5.74 ms | 0.84× | 0 B |
| `port_only/software_render_labels_1280x800` | — | 700.8 µs | — | 0 B |
| `port_only/software_render_labels_1280x800_parallel` | — | 312.2 µs | — | 120 B |
| `port_only/software_render_paths_1280x800` | — | 7.43 ms | — | 0 B |
| `port_only/software_render_paths_1280x800_parallel` | — | 2.49 ms | — | 120 B |
| `port_only/vulkan_render_labels_1280x800` | — | 2.38 ms | — | 0 B |
| `port_only/vulkan_render_panels_1280x800` | — | 5.50 ms | — | 0 B |
| `port_only/vulkan_render_paths_1280x800` | — | 27.66 ms | — | 0 B |
| `text/layout_line_code_ligatures` | 47.4 µs | 48.6 µs | 1.03× | 8.1 KB |
| `text/layout_line_latin_80` | 22.0 µs | 19.8 µs | 0.90× | 7.2 KB |
| `text/rasterize_glyph_16px_2x` | 6.5 µs | 4.8 µs | 0.74× | 456 B |

### What each benchmark measures

| Benchmark | Workload |
|---|---|
| `layout/flex_grid_100x10` | Build and lay out a 1,111-node flex tree (100 rows × 10 cells with grow, margins, gap, padding) |
| `layout/nested_wrap_d5_b4` | Build and lay out a 1,365-node tree, 5 levels of alternating row/column `flex-wrap` with `space-between` |
| `text/layout_line_latin_80` | Shape an 81-character Latin line in IBM Plex Sans at 16 px (platform `layout_line`, uncached) |
| `text/layout_line_code_ligatures` | Shape a 69-character code line in Lilex (heavy `calt` ligatures) at 14 px |
| `text/rasterize_glyph_16px_2x` | Raster bounds + rasterize 'g' at 16 px, 2× scale, hinted on both sides (the port reuses the hinted outline between bounds and rasterization, as Rust reuses the rendered image; hinting itself costs ~1 µs per glyph) |
| `frame/boxes_1000` | Re-render a view of 1,000 bordered, rounded divs: render + layout + prepaint + paint into a Scene |
| `frame/labels_200` | Re-render a view of 200 flex rows with two text labels each (~10k glyphs) |
| `frame/labels_200_cached` | The same rows, each a cached view (`Entity.Cached` / `Entity::cached`, 23 px tall): the root re-renders and lays out 200 empty boxes, every row replays last frame's prepaint/paint output |
| `port_only/software_render_labels_1280x800` | C# only: CPU-rasterize a 60-row label scene to a 1280×800 framebuffer. GPUI has no CPU renderer to compare with. |
| `port_only/vulkan_render_labels_1280x800` | C# only: the same scene on the Vulkan renderer, including submit, wait and readback of the 1280×800 target. Skipped without a Vulkan device. In this container the device is lavapipe (Vulkan on the CPU), so the number measures llvmpipe, not a GPU. |
| `port_only/software_render_labels_1280x800_parallel` | C# only: the label scene with the software renderer's bands shared between the caller and background-executor workers (4 vCPU); the 120 B are the thread pool's work items |
| `port_only/software_render_paths_1280x800` | C# only: a path-heavy frame, a filled 2,000-point area chart across the frame plus 300 even-odd icon rings (24-gons, two contours), CPU-rasterized |
| `port_only/software_render_paths_1280x800_parallel` | C# only: the same path frame with parallel bands |
| `port_only/vulkan_render_paths_1280x800` | C# only: the same path frame on the Vulkan renderer (lavapipe here), including readback |
| `port_only/vulkan_render_panels_1280x800` | C# only: three nested full-window panels and 1,500 opaque 60×18 rows on the Vulkan renderer (lavapipe here), including readback: overdraw of opaque rectangles |

## Frames after the port-only extensions

The previous table (before the upstream sync, frames drawn synchronously on notify) had `frame/labels_200` at 1.03×
and `labels_200_cached` at 0.94× Rust; after the sync and the frame-delivery fix they read 1.17× and 1.11×. Between
the two runs the container got ~20% faster: Rust's frames moved by exactly that (`labels_200` 828 → 669 µs,
`boxes_1000` 1.25 → 1.01 ms, like layout 579 → 466 µs and shaping 27 → 21 µs), the port's frames hardly at all
(`labels_200` 854 → 786 µs, `boxes_1000` 884 → 880 µs). Upstream edf25d5..9b5c8f9 has no change on the paint or
text path (test-infrastructure commits, #928 and #930, which the port has).

Bisecting the C# side over the commits between the two tables, interleaved on one machine (`frame/labels_200` /
`frame/boxes_1000`, µs; the median over 3 processes of each one's fastest batch):

| Commit | labels | boxes | |
|---|---:|---:|---|
| 9463df0 (before the extensions) | 705 | 691 | |
| 712efbe per-side border colors | 713 | 744 | `Quad` +72 bytes, `Style` +80 |
| 31f1bc5 multi-stop gradients | 718 | 815 | `Background` holds a stop-table reference (in every quad and style) |
| 54f6872 letter-spacing, text shadow | 743 | 832 | larger glyph keys and text styles |
| 4763d69 background-clip: text | 771 | 927 | `MonochromeSprite` holds a fill reference |
| 382fbc8 → aaeabf7 (frames on display ticks) | 778 → 768 | 868 → 875 | frame delivery: no difference |
| 7465af1 | 789 | 863 | |

What it cost, and the fixes (output unchanged: visual references, pixel parity and the full suite):

- **Prologue zeroing.** Methods holding large primitive locals cleared them on every call (`Window.InsertQuad`
  zeroed 960 bytes of stack per quad). `Gpui` now has `[module: SkipLocalsInit]`, as `Gpui.Layout` does. The
  largest single gain: `labels_200` ~785 → ~680 µs.
- **Clearing scene lists.** `PooledList.Clear` clears the buffer when the element type holds references, and every
  primitive is in three lists (operation log, layer staging, sorted output): megabytes per frame with 10k glyphs.
  `Scene.Clear` now only resets the counts (`ClearRetainingReferences`); what stays reachable until overwritten are
  small immutable gradient tables and filters.
- **References in sprites.** `MonochromeSprite.Fill` is a `SpriteFillId` into the root scene's fills
  (`Scene.AddSpriteFill`/`SpriteFillOf`; a replayed sprite registers its fill again), so copying a sprite takes no
  write barrier. `Style.Refine` stores reference-holding fields only when the refinement sets them (a dozen write
  barriers per element and phase), and `TextStyle` boxes its `TextFill` (a ~100-byte background in every resolved
  text style).
- **Smaller things on the glyph path:** the foreground pass skips the decoration-span walk when no run has an
  underline or strikethrough, the subpixel-mode check inlines its cached case, glyph variants use native float
  conversions (the values are in range; NaN maps to 0 either way), and cached views replay unfilled sprites by
  reference.
- **Profiler clock.** The window profiler reads the dispatcher clock twice per view phase (GPUI's
  `begin_view`/`end_view`, compiled out of the Rust benchmark, which doesn't enable the `profiler` feature); the test
  dispatcher took a lock for each read, ~4% of a frame of 200 cached views. It reads with a volatile load now.

Interleaved, 7465af1 against the final commit (fastest batch of 3–5 processes): `labels_200` 785 → ~600 µs,
`labels_200_cached` 262 → 213 µs, `boxes_1000` 880 → 795 µs. Still above 9463df0 in `boxes_1000`: `Quad` is 256
bytes (160 before the extensions) and `Style` 888 bytes with a dozen references (664 and two before);
moving the port-only fields out of line would recover more, at the cost of an API change. Ruled out by measurement:
the display-tick frame delivery (`RunFrame`), today's text opt-ins (CSS line breaking, font variations, CSS
baselines: no time difference, +80 B/frame from the larger `TextStyle`), and any upstream speed-up.

## calc() lengths and aspect-ratio transfer (0.1.0-local.4)

The layout engine's `Dimension`/`LengthPercentage`/`LengthPercentageAuto` gained a port-only calc variant, and flex
and grid nodes check a port-only aspect-ratio option. C# side only, the commit before (65635a5) against after,
interleaved per benchmark (6-8 processes each) on a loaded container (load average ~9 on 4 vCPU, so absolute numbers
are above the table's), best batch median:

| Benchmark | Before | After | |
|---|---:|---:|---|
| `layout/flex_grid_100x10` | 415.9 µs | 426.1 µs | 1.02× |
| `layout/nested_wrap_d5_b4` | 5.51 ms | 5.58 ms | 1.01× |
| `frame/boxes_1000` | 839.3 µs | 859.8 µs | 1.02× |
| `frame/labels_200` | 762.7 µs | 773.3 µs | 1.01× |

Medians of medians were within noise both ways (e.g. `flex_grid` 610 → 607 µs, `boxes_1000` 1.23 → 1.13 ms). The
first version stored the calc offset as a third field (12-byte values): ~10% slower on `flex_grid`'s best batch;
packing the fraction into the padding bytes (five fields, no struct promotion) was worse still. The kept layout has two
fields: the kind in the low byte of an int whose upper 24 bits hold the offset, and the fraction in the float a
percentage uses, so percentages and calc values share one switch arm. The aspect-ratio check alone measured no
difference. Text shaping benchmarks don't touch the changed code (wrapping is cached per paragraph).

## Text frames: glyph painting inlined deterministically

`frame/labels_200` had moved to ~1.3 ms after subpixel text was merged. Profiles of fast and slow processes
showed the cause: tiered PGO sometimes inlined `Window.PaintGlyph` into its only caller,
`TextPainter.PaintRange`, and sometimes did not. The subpixel branch made the method larger and the "not
inlined" outcome more common, and out of line every glyph paid for passing its structs through the stack.
`PaintGlyph`, its cache-hit lookup and `ScaledContentMask` are now `AggressiveInlining`. The cache miss and the
subpixel sprite are `NoInlining`. Twelve processes in a row read 832–883 µs, against a mix of ~0.85 and ~1.35 ms
before.

## Layout: style copies and the harness

Interleaved runs of the commit before this round (4268d03) and after it, 4 runs each, median of medians; layouts
unchanged (layout fixtures, incremental-layout fuzz, `GPUI_BENCH_CHECK=1` digests equal to Rust's):

| Benchmark | Before | After | Rust | |
|---|---:|---:|---:|---|
| `layout/flex_grid_100x10`, own process | 718 µs | 535 µs | 621 µs | 1.16× → 0.86× Rust |
| `layout/nested_wrap_d5_b4`, own process | 7.26 ms | 7.16 ms | 7.22 ms | 1.01× → 0.99× Rust |
| `layout/nested_wrap_d5_b4`, after `flex_grid` in one process | 9.13 ms | 9.00 ms | 7.22 ms | 1.26× → 1.25× Rust |

- **Style copies.** A quarter of `flex_grid` was building the tree, nearly all of it in
  `Buffer.BulkMoveWithWriteBarrier`: the JIT copies structs holding four or more object references through the bulk
  write-barrier helper, even into stack locals, and `LayoutStyle` held four (the grid template and auto track
  lists), so `var style = LayoutStyle.Default; ...` and storing the style in its node each cost ~170 ns instead of
  ~25 ns (a micro-benchmark of the same shapes: 3 references 27 ns, 4 references 170 ns). The two auto track lists
  now share one field (null, the rows' array, or a holder once columns are set), so GPUI's styles and a grid rebuilt
  every frame with only auto rows still allocate nothing. Building the `flex_grid` tree went from 230 to 70 µs,
  the `nested_wrap` tree from 306 to 107 µs.
- **Harness.** Most of `nested_wrap`'s 1.28× was the order of the benchmarks: in one process it ran after
  `flex_grid`, and tiered PGO had already compiled the flexbox code with the grid's profile (no wrapping, definite
  sizes), 9.1 ms against 7.3 ms in a process of its own. `run.sh` now gives each C# benchmark its own process, and
  the C# harness warms up until the JIT has compiled nothing for 250 ms, since in a fresh process tiering went on
  past the 500 ms warm-up (`frame/boxes_1000` read 1.17 ms instead of 0.88 ms). The shared-process number is what
  an application whose layouts look like `flex_grid` would see on a `nested_wrap`-like tree; it is left as is.
- **Tried and dropped:** a NaN-sentinel `OptionF32` (one float, NaN = none) instead of `float?` throughout
  `Gpui.Layout` (all tests and digests pass with it, and a debug build that throws on any read of a
  default-constructed value found no use of one): no faster on `nested_wrap` and ~4% slower on `flex_grid`.
  `Size<float?>` travels in two integer registers and is unpacked with shifts, while `Size<OptionF32>` travels in
  one SSE register that RyuJIT assembles through two 4-byte stores and an 8-byte reload, a store-forwarding stall
  at every non-inlined call. `TieredPGO=0`, `TieredCompilation=0` (both ~30% slower) and a larger inlining budget
  (no change) were measured too.

## Layout and glyph rasterization

Interleaved runs of the commit before this round (aaaa4a3) and after it, 3 runs each on the same container at the
same time; results unchanged (layout fixtures, incremental-layout fuzz, `GPUI_BENCH_CHECK=1` digests equal to
Rust's, visual and original-parity tests, HarfBuzz.Net's golden masks and native comparisons):

| Benchmark | Before | After | Rust | |
|---|---:|---:|---:|---|
| `layout/flex_grid_100x10` | 1.12 ms | 702 µs | 617 µs | 1.83× → 1.16× Rust |
| `layout/nested_wrap_d5_b4` | 13.90 ms | 9.79 ms | 7.45 ms | 1.86× → 1.28× Rust |
| `text/rasterize_glyph_16px_2x` | 8.7 µs | 6.9 µs | 6.6 µs | 1.38× → 1.06× Rust |

- **Layout.** Both sides make exactly the same layout calls (57,681 per `nested_wrap` iteration, 42,080 of them
  cache hits, counted with an instrumented copy of Taffy 0.16.1), so the gap was per-call cost. `perf` showed most
  of it in store-forwarding stalls: small structs (`Size<float>`, `Rect<float?>`, `LayoutOutput`) written field by
  field to the stack and reloaded whole when passed to or returned from helpers that were not inlined, and
  `FlexItem`s (228 bytes) and `Node`s (944 bytes) built in a temporary and bulk-copied into their arrays (the latter
  with a write barrier, as styles hold references). The axis and maybe-math helpers are now `AggressiveInlining`,
  `IsRow`/`IsReverse` are bit tests, items and nodes are written in place, the relative inset resolves from the
  style in place, layout outputs are constructed directly, locals are not zeroed (`[module: SkipLocalsInit]`, a
  576-byte prologue loop in `ComputeFlexPreliminary`), cache keys compare inline, flex children are iterated
  through a span, and flex/block item buffers come from per-tree LIFO scratch stacks instead of
  `ArrayPool.Shared` (whose nested same-size rentals went through its locked per-core stacks). Tried and dropped
  as no better than noise: a struct-of-arrays measure cache, a size-only cache-hit path, if-chains instead of
  dimension-kind switches, reordering node fields, hoisting the node array, `NoInlining` on measurements.
  What is left is spread thinly over the flexbox passes (no function above ~15% self time): RyuJIT keeps far more
  of the nullable-float state in stack slots than LLVM does once Taffy is inlined into one function.
- **Glyphs** (HarfBuzz.Net 0.1.0-preview.5, byte-identical masks): the flattened segments of an outline reached
  `CoverageRasterizer.AddLine` through interface dispatch (`FlatteningSink<CoverageRasterizer>` is shared generic
  code over a class) and now go through a struct forwarder; `AddLine` uses native min/max and float → int
  conversions where values are provably in range (the saturating conversions and NaN-aware `MathF.Min/Max` cost
  fix-up instructions on the critical path) plus a single-row fast path; curve points are computed four at a time
  with the same per-lane operations; the canvas is no longer cleared twice. 'g' at 32 px is ~250 segments, and
  `AddLine` is still half of the time.

## Taffy 0.16.1 and text layers

Two changes, measured against the previous full run (same container, 3 interleaved runs each, median of medians):

| Benchmark | Before | After | Rust | |
|---|---:|---:|---:|---|
| `frame/boxes_1000` | 1.50 ms | 1.05 ms | 1.25 ms | by-reference primitive clipping/insertion |
| `frame/labels_200` | 1.62 ms | 792 µs | 804 µs | text lines paint in layers, glyph cache read in place |
| `frame/labels_200_cached` | 747 µs | 300 µs | 287 µs | one bounds-tree insert per replayed line |
| `layout/flex_grid_100x10` | 1.15 ms | 1.07 ms | 582 µs | Taffy 0.16.1 algorithms |
| `layout/nested_wrap_d5_b4` | 15.81 ms | 13.37 ms | 7.17 ms | Taffy 0.16.1 algorithms, now the same layout as Rust |

- **Layout:** `Gpui.Layout` now ports Taffy 0.16.1 (flexbox, block with deferred child layout, grid, leaf,
  root/hidden layout, rounding, cache), the version GPUI ships, instead of 0.9.2 with backports. The exact 0.16
  cache now sits on the algorithms it was written for. `GPUI_BENCH_CHECK=1` prints an FNV-1a digest of every
  node's (unrounded) layout on both sides; they are identical for `flex_grid`, `nested_wrap` unsized and
  `nested_wrap` sized 800×600 (root 212×818 unsized; children 399×204 at y = 1 and y = 395 sized), so every
  layout row now times the same work.
- **Frames:** the port painted each glyph as its own bounds-tree entry, while Rust's `paint_line` wraps a line
  in `paint_layer` (one entry per line, and one per line for its run backgrounds when it has any). Painting
  lines in layers as Rust does removes ~2–8k tree inserts per frame; draw orders now match Rust's and rendered
  pixels are unchanged (visual and original-parity tests). The remaining hot spots were struct copies that the
  JIT spilled in pieces, stalling store forwarding: `Scene` now clips (`TryClipUntransformed`, bit-identical to
  `Bounds.Intersect`) and inserts primitives by reference, and `Window.PaintGlyph` reads its glyph-cache entry
  in place. Interleaved A/B of just the frame commit (2 runs, `GPUI_BENCH_SAMPLES=300`): `boxes_1000` 946 → 925
  µs, `labels_200` 1.54 → 0.86 ms, `labels_200_cached` 765 → 321 µs, allocations unchanged. Profiling used
  `perf` with `DOTNET_PerfMapEnabled=1`, `DOTNET_EnableWriteXorExecute=0` and `perf inject --jit` (the
  EventPipe sampler attributes time to the next GC poll, which pointed at the wrong code here).

## Cross-frame layout reuse

GPUI keeps its Taffy nodes from frame to frame (`taffy.rs` `LayoutCache`), so an unchanged subtree is not laid
out again and unchanged text is not measured again. The port now does the same (TODO.md, Layout). Interleaved
runs of the commit before (359c88b) and after on the same container, 3 runs each, median of medians:

| Benchmark | Before | After | Alloc before → after |
|---|---:|---:|---:|
| `frame/boxes_1000` | 2.53 ms | 1.32 ms | 4.4 KB → 480 B |
| `frame/labels_200` | 3.27 ms | 1.91 ms (1.62 ms in the full run) | 10.7 → 10.1 KB |
| `frame/labels_200_cached` | 914 µs | 777 µs | 2.0 → 1.2 KB |
| `layout/flex_grid_100x10` | 1.09 ms | 1.23 ms | 0 B |
| `layout/nested_wrap_d5_b4` | 3.58 ms | 16.8 ms | 0 → 8 B |

The layout rows build a fresh tree every iteration, so they only see the cost: the node cache is now Taffy
0.16's exact-key cache (the one GPUI ships), which a kept tree needs to lay out like a fresh one, and the 0.9.2
algorithms issue many slightly different probes that 0.9.2's approximate cache used to collapse
(`nested_wrap` was not yet comparable with Rust then: the port computed a different layout; its 8 B are a
one-time scratch allocation).
Also in this round: `Style.Default` is built once and `Div` computes its style in place (a 700-byte struct
copied per div per frame). What remains in `labels_200` is glyph painting (per-glyph cache lookup, sprite
insertion into the bounds tree); in `labels_200_cached`, replaying ~2k sprites into the bounds tree (both
fixed since by painting lines in layers, see above).

`GPUI_BENCH_SAMPLES=150` lengthens runs for a profiler, and a filter ending in `$` must match a whole name
(`frame/labels_200$`). CI runs the C# side on every push (`benchmarks` job, results in the job summary).

## Reading the results

- **Whole frames:** all three are faster than Rust (0.80–0.94× in the run above). Both sides assign draw orders through
  the same bounds tree and paint text lines as layers; both frame benchmarks are allocation-light in C#
  (≈0.4–10 KB per frame) thanks to per-frame element pooling, which mirrors Rust's element arena.
- **Text shaping** is now like for like: both sides run bidi analysis (UAX #9), script
  itemization (UAX #24) and HarfBuzz shaping (rustybuzz in cosmic-text, the managed HarfBuzz.Net
  port here) per line. The port is on par on plain Latin and 0.79× (faster) on
  ligature-heavy code; HarfBuzz.Net itself is still 2–5× slower than native HarfBuzz (see its
  TODO.md), so there is headroom. Rasterization is within 1.1× of swash although the port flattens
  curves at 0.01 px for FreeType-matching coverage.
- **Layout:** both rows compute bit-identical layouts on both sides and run 1.16× (`flex_grid`) and 1.28×
  (`nested_wrap`) slower in C#; see "Layout and glyph rasterization" for what is left.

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

Opaque pass with depth (Rust's wgpu `opaque_quads`, see `ScenePipelines`), interleaved with the commit before, 3
fresh processes each, lavapipe:

| Benchmark | Before | After | |
|---|---:|---:|---|
| `vulkan_render_panels_1280x800` | 9.01 ms | 6.12 ms | opaque rectangles' covered pixels drawn flat first; what they cover is depth-rejected before shading |
| `vulkan_render_labels_1280x800` | 2.42 ms | 2.46 ms | no quads: no depth clear, no depth test (the depth-tested pipelines alone cost 8%) |
| `vulkan_render_paths_1280x800` | 21.95 ms | 22.07 ms | nothing opaque is painted after the paths: untested pipelines |

The port-only rows of the results table come from the "after" runs (they used to read 838 µs and 6.70 ms,
measured on an older build). `RESULTS.md` is regenerated by `run.sh`.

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
