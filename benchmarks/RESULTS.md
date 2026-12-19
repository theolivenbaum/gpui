| Benchmark | Rust GPUI | C# port | C# / Rust | C# alloc/op |
|---|---:|---:|---:|---:|
| `frame/boxes_1000` | 1.25 ms | 1.05 ms | 0.84× | 432 B |
| `frame/labels_200` | 804.4 µs | 792.1 µs | 0.98× | 9.2 KB |
| `frame/labels_200_cached` | 287.0 µs | 299.6 µs | 1.04× | 1.2 KB |
| `layout/flex_grid_100x10` | 582.2 µs | 1.07 ms | 1.83× | 0 B |
| `layout/nested_wrap_d5_b4` | 7.17 ms | 13.37 ms | 1.86× | 6 B |
| `port_only/software_render_labels_1280x800` | — | 947.8 µs | — | 0 B |
| `port_only/software_render_labels_1280x800_parallel` | — | 474.8 µs | — | 120 B |
| `port_only/software_render_paths_1280x800` | — | 9.09 ms | — | 0 B |
| `port_only/software_render_paths_1280x800_parallel` | — | 2.53 ms | — | 120 B |
| `port_only/vulkan_render_labels_1280x800` | — | 2.71 ms | — | 0 B |
| `port_only/vulkan_render_paths_1280x800` | — | 25.93 ms | — | 0 B |
| `text/layout_line_code_ligatures` | 58.8 µs | 43.3 µs | 0.74× | 6.0 KB |
| `text/layout_line_latin_80` | 26.9 µs | 27.5 µs | 1.02× | 7.2 KB |
| `text/rasterize_glyph_16px_2x` | 6.3 µs | 8.7 µs | 1.38× | 472 B |

Full run after the Taffy 0.16.1 port of `Gpui.Layout` and painting text lines in layers (3 interleaved runs,
median of medians, quiet container). The sections below are earlier measurements, kept for their notes.

## Earlier runs

### After cross-frame layout reuse

| Benchmark | Rust GPUI | C# port | C# / Rust | C# alloc/op |
|---|---:|---:|---:|---:|
| `frame/boxes_1000` | 1.38 ms | 1.50 ms | 1.08× | 480 B |
| `frame/labels_200` | 848.6 µs | 1.62 ms | 1.91× | 9.3 KB |
| `frame/labels_200_cached` | 303.9 µs | 747.4 µs | 2.46× | 1.2 KB |
| `layout/flex_grid_100x10` | 606.4 µs | 1.15 ms | 1.89× | 0 B |
| `layout/nested_wrap_d5_b4` | 7.59 ms | 15.81 ms | 2.08× | 7 B |
| `port_only/software_render_labels_1280x800` | — | 986.7 µs | — | 0 B |
| `port_only/software_render_labels_1280x800_parallel` | — | 527.4 µs | — | 120 B |
| `port_only/software_render_paths_1280x800` | — | 9.14 ms | — | 0 B |
| `port_only/software_render_paths_1280x800_parallel` | — | 2.63 ms | — | 120 B |
| `port_only/vulkan_render_labels_1280x800` | — | 3.11 ms | — | 0 B |
| `port_only/vulkan_render_paths_1280x800` | — | 28.49 ms | — | 0 B |
| `text/layout_line_code_ligatures` | 61.5 µs | 45.2 µs | 0.74× | 6.0 KB |
| `text/layout_line_latin_80` | 29.1 µs | 27.9 µs | 0.96× | 7.2 KB |
| `text/rasterize_glyph_16px_2x` | 6.6 µs | 8.9 µs | 1.35× | 472 B |

### Earlier full run

| Benchmark | Rust GPUI | C# port | C# / Rust | C# alloc/op |
|---|---:|---:|---:|---:|
| `frame/boxes_1000` | 1.33 ms | 2.28 ms | 1.71× | 5.0 KB |
| `frame/labels_200` | 883.6 µs | 3.30 ms | 3.74× | 10.8 KB |
| `layout/flex_grid_100x10` | 621.7 µs | 912.6 µs | 1.47× | 0 B |
| `layout/nested_wrap_d5_b4` | 7.39 ms | 3.35 ms | 0.45× | 0 B |
| `port_only/software_render_labels_1280x800` | — | 838.4 µs | — | 0 B |
| `text/layout_line_code_ligatures` | 60.1 µs | 33.1 µs | 0.55× | 4.5 KB |
| `text/layout_line_latin_80` | 27.8 µs | 19.9 µs | 0.72× | 5.3 KB |
| `text/rasterize_glyph_16px_2x` | 6.5 µs | 9.2 µs | 1.41× | 472 B |

### Cached views (`frame/labels_200_cached`)

Added with the cached view port; 3 interleaved runs on the shared container (load average ≈ 6 on
4 vCPUs, so the uncached C# row read 4.0–4.6 ms in the same runs, against 3.30 ms above):

| Benchmark | Rust GPUI | C# port | C# / Rust | C# alloc/op |
|---|---:|---:|---:|---:|
| `frame/labels_200_cached` | 307.9 µs | 843.0 µs | 2.74× | 2.1 KB |

- A reused row costs one `Scene` replay of its paint operations (re-inserting each sprite into the
  bounds tree, ≈ 0.4 ms for the ~2k visible glyphs) plus copying its hitboxes, listeners, dispatch
  nodes and element states; layout and text shaping are skipped. Rust's `Scene::replay` does the same.
- The steady-state frame allocates ≈ 2 KB: the reuse path writes into reused buffers, and view
  elements come from the frame arena. Both text frames briefly allocated far more (≈ 200 KB uncached,
  11 KB cached): a one-element runs array per text shape and a delegate per draw phase, now reused
  (`TextRenderingTests.RedrawingTextAllocatesLittlePerFrame` guards it). Uncached `labels_200` is back
  at ≈ 10.9 KB.

### Bounds tree draw orders (frame rows re-measured)

The two `frame/*` rows were re-measured after porting GPUI's `BoundsTree` (draw orders from a paged
R-tree instead of a counter); the other rows and the Rust column are from the earlier full run.
C# only, 8 interleaved runs of the build before and after the change on the same (shared, noisy)
container; median of the per-run medians:

| Benchmark | Before | After | Change | Tiered PGO off: before → after |
|---|---:|---:|---:|---:|
| `frame/boxes_1000` | 1.49 ms | 2.28 ms | +0.79 ms | 2.15 → 2.30 ms (+7%) |
| `frame/labels_200` | 2.45 ms | 3.30 ms | +0.85 ms | 4.46 → 5.00 ms (+12%) |

- `labels_200` pays for ~8k glyph sprites going through the tree (search + insert, ≈ 0.2 µs each;
  neighbouring glyph bounds overlap, so orders climb along each row) and for sorting sprites whose
  orders are no longer monotonic (a stable radix sort keeps that at ≈ 0.1 ms per 10k sprites).
- `boxes_1000` barely uses the tree (every box lies inside the root's background quad, so it is
  answered by the max-leaf shortcut and dropped): a scene-only microbenchmark of its 2,001 quads
  costs 20 → 50 µs. Most of the PGO-on gap is profile-guided-optimization variance in code the
  change didn't touch (layout); with PGO off the difference is 0.15 ms.
- In exchange, non-overlapping primitives share draw orders, so renderers get fewer, larger batches:
  a 40-card test scene (shadows, translucent bordered quads, text) goes from 161 to 45 batches with
  byte-identical software-renderer output.
