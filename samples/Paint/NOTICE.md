# Notice

This sample started from **petit-paint**, a paint app written in Rust with GPUI:

- Upstream: https://github.com/sakihet/petit-paint
- Commit: `f5df73fb0091`
- License: MIT (below)

Its structure, data model and interactions (tools and their shortcuts, the palette and recent colors, undo steps that
store changed pixels, canvas resize handles, zoom levels, nearest-neighbor display with a checkerboard and pixel grid,
selection lift/move/drop, the text tool's live preview) were ported to C# and restyled; the code here was written for
this repository. The icons were drawn for this sample.

```
MIT License

Copyright (c) 2026 saki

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
