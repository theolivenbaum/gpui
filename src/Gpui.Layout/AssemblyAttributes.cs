using System.Runtime.CompilerServices;

// The layout algorithms keep large struct locals (flex constants, items, inputs and outputs), which the runtime would
// otherwise zero in every prologue (a 576-byte loop in ComputeFlexPreliminary). C# definite assignment covers every
// local, and the library uses no stackalloc.
[module: SkipLocalsInit]
