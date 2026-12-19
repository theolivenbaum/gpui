| Benchmark | Rust GPUI | C# port | C# / Rust | C# alloc/op |
|---|---:|---:|---:|---:|
| `frame/boxes_1000` | 1.29 ms | 891.5 µs | 0.69× | 312 B |
| `frame/labels_200` | 873.9 µs | 852.9 µs | 0.98× | 9.1 KB |
| `frame/labels_200_cached` | 301.6 µs | 276.0 µs | 0.91× | 1.3 KB |
| `layout/flex_grid_100x10` | 605.2 µs | 547.7 µs | 0.91× | 0 B |
| `layout/nested_wrap_d5_b4` | 7.32 ms | 7.18 ms | 0.98× | 0 B |
| `port_only/software_render_labels_1280x800` | — | 981.5 µs | — | 0 B |
| `port_only/software_render_labels_1280x800_parallel` | — | 521.3 µs | — | 120 B |
| `port_only/software_render_paths_1280x800` | — | 9.19 ms | — | 0 B |
| `port_only/software_render_paths_1280x800_parallel` | — | 2.99 ms | — | 120 B |
| `port_only/vulkan_render_labels_1280x800` | — | 3.12 ms | — | 0 B |
| `port_only/vulkan_render_paths_1280x800` | — | 27.54 ms | — | 0 B |
| `text/layout_line_code_ligatures` | 61.8 µs | 44.2 µs | 0.72× | 6.0 KB |
| `text/layout_line_latin_80` | 28.0 µs | 23.6 µs | 0.84× | 7.2 KB |
| `text/rasterize_glyph_16px_2x` | 6.6 µs | 7.3 µs | 1.10× | 472 B |
