using System.Numerics;
using System.Runtime.InteropServices;

namespace Gpui.Renderer.Metal;

/// <summary>
/// <c>Globals</c> in shaders.metal, bound with <c>setVertexBytes</c>/<c>setFragmentBytes</c> at
/// <see cref="MetalSlots.Globals"/>. MSL aligns <c>float2</c> to 8 bytes (<c>packed_float2</c> to 4), C# aligns
/// <see cref="Vector2"/> to 4, so offsets are explicit: a <c>float2</c> after a lone <c>float</c> would sit at 8 in MSL
/// and at 4 in a sequential C# struct. The struct's size is a multiple of its 8-byte alignment (32). MetalLayoutTests
/// checks every offset against the values below and against clang's layout of the shader source.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = Size)]
internal struct MetalGlobals
{
    public const int Size = 32;

    /// <summary><c>float2 viewport</c>.</summary>
    [FieldOffset(0)] public Vector2 Viewport;

    /// <summary><c>float subpixel_bgr</c>: nonzero when the panel is BGR.</summary>
    [FieldOffset(8)] public float SubpixelBgr;

    /// <summary><c>float depth</c>: the depth of the batch being drawn (not quads, which take theirs from their index).</summary>
    [FieldOffset(12)] public float Depth;

    /// <summary><c>float depth_scale</c>: quad <c>i</c> is at depth <c>(i + 1) * DepthScale</c>.</summary>
    [FieldOffset(16)] public float DepthScale;

    /// <summary><c>uint quad_count</c>: the opaque pass walks the quads front to back.</summary>
    [FieldOffset(20)] public uint QuadCount;

    /// <summary><c>float2 pad</c>.</summary>
    [FieldOffset(24)] public Vector2 Pad;
}

/// <summary>Buffer and texture argument slots, as the <c>#define</c>s at the top of shaders.metal.</summary>
internal static class MetalSlots
{
    public const int Globals = 0;
    public const int Instances = 1;
    public const int GradientStops = 2;
    public const int PathEdges = 3;
    public const int PathBands = 4;
    public const int AtlasTexture = 0;
}
