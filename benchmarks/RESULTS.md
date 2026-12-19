| Benchmark | Rust GPUI | C# port | C# / Rust | C# alloc/op |
|---|---:|---:|---:|---:|
| `frame/boxes_1000` | 1.29 ms | 870.0 µs | 0.68× | 312 B |
| `frame/labels_200` | 865.6 µs | 1.24 ms | 1.43× | 9.1 KB |
| `frame/labels_200_cached` | 307.5 µs | 266.8 µs | 0.87× | 1.3 KB |
| `layout/flex_grid_100x10` | 621.2 µs | 554.8 µs | 0.89× | 0 B |
| `layout/nested_wrap_d5_b4` | 7.22 ms | 7.13 ms | 0.99× | 0 B |
| `port_only/software_render_labels_1280x800` | — | 956.5 µs | — | 0 B |
| `port_only/software_render_labels_1280x800_parallel` | — | 488.2 µs | — | 120 B |
| `port_only/software_render_paths_1280x800` | — | 9.15 ms | — | 0 B |
| `port_only/software_render_paths_1280x800_parallel` | — | 2.63 ms | — | 120 B |
| `port_only/vulkan_render_labels_1280x800` | — | 2.77 ms | — | 0 B |
| `port_only/vulkan_render_paths_1280x800` | — | 26.40 ms | — | 0 B |
| `text/layout_line_code_ligatures` | 59.6 µs | 44.2 µs | 0.74× | 6.0 KB |
| `text/layout_line_latin_80` | 28.0 µs | 24.2 µs | 0.86× | 7.2 KB |
| `text/rasterize_glyph_16px_2x` | 6.6 µs | 7.1 µs | 1.08× | 472 B |
