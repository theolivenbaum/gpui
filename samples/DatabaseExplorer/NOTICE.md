# Notice

DatabaseExplorer is a C# port of a focused part of **Cellar**, a GPUI (Rust) database client:

- Upstream: https://github.com/MRL-00/cellar
- Commit: `5a585c70e4bb`
- License: MIT (below)

The port follows Cellar's SQLite driver (introspection, value decoding), its schema tree, its results grid (column
auto-fit and resizing, sort toggles) and its query history. The code here is new C# written against this repository's
GPUI port; the reference sources are kept unmodified in `.references/samples/cellar`.

```
MIT License

Copyright (c) 2026 Cellar contributors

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
