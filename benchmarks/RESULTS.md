| Benchmark | Rust GPUI | C# port | C# / Rust | C# alloc/op |
|---|---:|---:|---:|---:|
| `frame/boxes_1000` | 1.33 ms | 1.27 ms | 0.95× | 4.6 KB |
| `frame/labels_200` | 883.6 µs | 2.44 ms | 2.76× | 10.1 KB |
| `layout/flex_grid_100x10` | 621.7 µs | 912.6 µs | 1.47× | 0 B |
| `layout/nested_wrap_d5_b4` | 7.39 ms | 3.35 ms | 0.45× | 0 B |
| `port_only/software_render_labels_1280x800` | — | 838.4 µs | — | 0 B |
| `text/layout_line_code_ligatures` | 60.1 µs | 33.1 µs | 0.55× | 4.5 KB |
| `text/layout_line_latin_80` | 27.8 µs | 19.9 µs | 0.72× | 5.3 KB |
| `text/rasterize_glyph_16px_2x` | 6.5 µs | 9.2 µs | 1.41× | 472 B |
