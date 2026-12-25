| Benchmark | Rust GPUI | C# port | C# / Rust | C# alloc/op |
|---|---:|---:|---:|---:|
| `frame/boxes_1000` | 1.01 ms | 879.9 µs | 0.88× | 312 B |
| `frame/labels_200` | 668.7 µs | 785.6 µs | 1.17× | 9.7 KB |
| `frame/labels_200_cached` | 237.3 µs | 263.7 µs | 1.11× | 1.9 KB |
| `layout/flex_grid_100x10` | 465.5 µs | 425.1 µs | 0.91× | 0 B |
| `layout/nested_wrap_d5_b4` | 5.66 ms | 5.60 ms | 0.99× | 0 B |
| `port_only/software_render_labels_1280x800` | — | 690.5 µs | — | 0 B |
| `port_only/software_render_labels_1280x800_parallel` | — | 385.9 µs | — | 120 B |
| `port_only/software_render_paths_1280x800` | — | 7.59 ms | — | 0 B |
| `port_only/software_render_paths_1280x800_parallel` | — | 2.05 ms | — | 120 B |
| `port_only/vulkan_render_labels_1280x800` | — | 2.40 ms | — | 0 B |
| `port_only/vulkan_render_panels_1280x800` | — | 5.62 ms | — | 0 B |
| `port_only/vulkan_render_paths_1280x800` | — | 22.42 ms | — | 0 B |
| `text/layout_line_code_ligatures` | 46.3 µs | 48.6 µs | 1.05× | 8.1 KB |
| `text/layout_line_latin_80` | 21.1 µs | 19.1 µs | 0.90× | 7.2 KB |
| `text/rasterize_glyph_16px_2x` | 5.3 µs | 4.6 µs | 0.87× | 456 B |
