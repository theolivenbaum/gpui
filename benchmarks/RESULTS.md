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
