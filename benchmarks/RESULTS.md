| Benchmark | Rust GPUI | C# port | C# / Rust | C# alloc/op |
|---|---:|---:|---:|---:|
| `frame/boxes_1000` | 1.28 ms | 1.12 ms | 0.87× | 451 B |
| `frame/labels_200` | 846.2 µs | 838.0 µs | 0.99× | 9.7 KB |
| `frame/labels_200_cached` | 298.7 µs | 318.6 µs | 1.07× | 1.2 KB |
| `layout/flex_grid_100x10` | 607.1 µs | 704.8 µs | 1.16× | 0 B |
| `layout/nested_wrap_d5_b4` | 7.32 ms | 9.46 ms | 1.29× | 3 B |
| `port_only/software_render_labels_1280x800` | — | 973.8 µs | — | 0 B |
| `port_only/software_render_labels_1280x800_parallel` | — | 493.8 µs | — | 120 B |
| `port_only/software_render_paths_1280x800` | — | 9.04 ms | — | 0 B |
| `port_only/software_render_paths_1280x800_parallel` | — | 2.58 ms | — | 120 B |
| `port_only/vulkan_render_labels_1280x800` | — | 2.75 ms | — | 0 B |
| `port_only/vulkan_render_paths_1280x800` | — | 26.24 ms | — | 0 B |
| `text/layout_line_code_ligatures` | 59.1 µs | 46.6 µs | 0.79× | 6.0 KB |
| `text/layout_line_latin_80` | 28.4 µs | 27.9 µs | 0.98× | 7.2 KB |
| `text/rasterize_glyph_16px_2x` | 6.6 µs | 7.1 µs | 1.08× | 472 B |
