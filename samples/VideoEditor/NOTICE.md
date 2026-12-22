# Notice

The Video Editor sample ports a focused part of **Cut** (https://github.com/yakushevhk/Cut, commit `a1c8921be994`),
a clean-room Rust GPUI video editor: its project model (canvas, tracks, clips, media pool), its editing commands
(move, trim, split, delete, ripple delete, add to media pool) with validation, its whole-snapshot undo/redo with
gesture coalescing, and its ffmpeg command-line pipeline idea (raw frames piped in and out). The reference source is
kept in `.references/samples/cut`.

Cut is distributed under the MIT License:

```
MIT License

Copyright (c) 2026 Hermann Yakushev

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

The layout (a framed canvas on a gradient background, a right-hand inspector with segmented tabs, a bottom timeline
with rounded clips and a red playhead) takes only the general idea of modern screen-recording editors; no code from
them was read or used.
