| Benchmark | Rust GPUI | C# port | C# / Rust | C# alloc/op |
|---|---:|---:|---:|---:|
| `frame/boxes_1000` | 1.25 ms | 884.3 µs | 0.70× | 312 B |
| `frame/labels_200` | 828.1 µs | 854.0 µs | 1.03× | 9.1 KB |
| `frame/labels_200_cached` | 294.4 µs | 276.6 µs | 0.94× | 1.3 KB |
| `layout/flex_grid_100x10` | 579.4 µs | 542.9 µs | 0.94× | 0 B |
| `layout/nested_wrap_d5_b4` | 7.18 ms | 7.05 ms | 0.98× | 0 B |
| `port_only/software_render_labels_1280x800` | — | 900.4 µs | — | 0 B |
| `port_only/software_render_labels_1280x800_parallel` | — | 452.7 µs | — | 120 B |
| `port_only/software_render_paths_1280x800` | — | 9.21 ms | — | 0 B |
| `port_only/software_render_paths_1280x800_parallel` | — | 2.67 ms | — | 120 B |
| `port_only/vulkan_render_labels_1280x800` | — | 2.85 ms | — | 0 B |
| `port_only/vulkan_render_paths_1280x800` | — | 26.12 ms | — | 0 B |
| `text/layout_line_code_ligatures` | 60.1 µs | 66.2 µs | 1.10× | 8.1 KB |
| `text/layout_line_latin_80` | 27.4 µs | 25.3 µs | 0.92× | 7.2 KB |
| `text/rasterize_glyph_16px_2x` | 6.5 µs | 5.8 µs | 0.89× | 456 B |
