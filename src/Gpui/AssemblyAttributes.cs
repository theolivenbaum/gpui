using System.Runtime.CompilerServices;

// Painting keeps large struct locals (scene primitives, styles, glyph cache entries), which the runtime would otherwise
// zero in every prologue: Window.InsertQuad cleared 960 bytes of stack per quad, and text frames ran ~10% slower for
// it. C# definite assignment covers every local; each stackalloc in this library is written before it is read.
[module: SkipLocalsInit]
