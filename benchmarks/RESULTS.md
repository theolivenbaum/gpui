| Benchmark | Rust GPUI | C# port | C# / Rust | C# alloc/op |
|---|---:|---:|---:|---:|
| `frame/boxes_1000` | 1.22 ms | 873.9 µs | 0.71× | 312 B |
| `frame/labels_200` | 831.0 µs | 829.9 µs | 1.00× | 9.1 KB |
| `frame/labels_200_cached` | 291.7 µs | 270.7 µs | 0.93× | 1.3 KB |
| `layout/flex_grid_100x10` | 600.0 µs | 543.9 µs | 0.91× | 0 B |
| `layout/nested_wrap_d5_b4` | 7.22 ms | 6.91 ms | 0.96× | 0 B |
| `port_only/software_render_labels_1280x800` | — | 896.6 µs | — | 0 B |
| `port_only/software_render_labels_1280x800_parallel` | — | 443.2 µs | — | 120 B |
| `port_only/software_render_paths_1280x800` | — | 8.98 ms | — | 0 B |
| `port_only/software_render_paths_1280x800_parallel` | — | 2.57 ms | — | 120 B |
| `port_only/vulkan_render_labels_1280x800` | — | 2.56 ms | — | 0 B |
| `port_only/vulkan_render_paths_1280x800` | — | 26.37 ms | — | 0 B |
| `text/layout_line_code_ligatures` | 59.2 µs | 32.0 µs | 0.54× | 6.0 KB |
| `text/layout_line_latin_80` | 27.6 µs | 12.0 µs | 0.43× | 7.2 KB |
| `text/rasterize_glyph_16px_2x` | 6.4 µs | 5.9 µs | 0.92× | 456 B |
