| Benchmark | Rust GPUI | C# port | C# / Rust | C# alloc/op |
|---|---:|---:|---:|---:|
| `frame/boxes_1000` | 1.30 ms | 1.16 ms | 0.89× | 480 B |
| `frame/labels_200` | 852.0 µs | 860.9 µs | 1.01× | 9.6 KB |
| `frame/labels_200_cached` | 296.4 µs | 325.5 µs | 1.10× | 1.2 KB |
| `layout/flex_grid_100x10` | 617.3 µs | 717.8 µs | 1.16× | 0 B |
| `layout/nested_wrap_d5_b4` | 7.45 ms | 9.55 ms | 1.28× | 3 B |
| `port_only/software_render_labels_1280x800` | — | 988.7 µs | — | 0 B |
| `port_only/software_render_labels_1280x800_parallel` | — | 527.2 µs | — | 120 B |
| `port_only/software_render_paths_1280x800` | — | 9.09 ms | — | 0 B |
| `port_only/software_render_paths_1280x800_parallel` | — | 5.02 ms | — | 120 B |
| `port_only/vulkan_render_labels_1280x800` | — | 5.05 ms | — | 0 B |
| `port_only/vulkan_render_paths_1280x800` | — | 29.42 ms | — | 0 B |
| `text/layout_line_code_ligatures` | 59.6 µs | 46.9 µs | 0.79× | 6.0 KB |
| `text/layout_line_latin_80` | 28.5 µs | 29.2 µs | 1.03× | 7.2 KB |
| `text/rasterize_glyph_16px_2x` | 6.7 µs | 7.0 µs | 1.06× | 472 B |
