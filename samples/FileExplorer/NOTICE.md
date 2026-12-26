# Notice

FileExplorer is a C# port of a focused subset of **rustyfiles**, a file manager built with GPUI (Rust):

- Upstream: https://github.com/gelenmedya/rustyfiles
- Commit: `6f2021e28f08`
- License: MIT (below)

Parts of its design that this sample follows: the directory entry model and type classification (`rf-core/src/entry.rs`),
sort specs with folders first and natural name order (`rf-core/src/sort.rs`), size and date formatting
(`rf-core/src/format.rs`), back/forward history (`rf-core/src/history.rs`), sidebar places, the freedesktop.org trash
layout, new-folder numbering, inline rename and type-to-select from `rf-app`. The code here is a new C# implementation
on this repository's GPUI port, restyled with the shared macOS-like theme.

The icons in `Icons/` were drawn for this sample.

```
MIT License

Copyright (c) 2026 Özer Güzel (gelenmedya)

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```
