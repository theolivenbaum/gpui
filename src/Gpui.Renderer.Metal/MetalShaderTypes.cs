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

/// <summary>
/// <c>FilterPush</c> in shaders.metal (80 bytes, as the Vulkan renderer's push constants): <c>float2 dst_size</c> and
/// <c>int2 src_delta</c> align to 8, <c>int4 src_bounds</c> to 16.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = Size)]
internal struct MetalFilterPush
{
    public const int Size = 80;

    [FieldOffset(0)] public Vector4 DstRect;
    [FieldOffset(16)] public Vector2 DstSize;
    [FieldOffset(24)] public int SrcDeltaX;
    [FieldOffset(28)] public int SrcDeltaY;
    [FieldOffset(32)] public int SrcX0;
    [FieldOffset(36)] public int SrcY0;
    [FieldOffset(40)] public int SrcX1;
    [FieldOffset(44)] public int SrcY1;
    [FieldOffset(48)] public uint Param0;
    [FieldOffset(52)] public uint Param1;
    [FieldOffset(56)] public uint Param2;
    [FieldOffset(60)] public uint Param3;
    [FieldOffset(64)] public Vector4 Color;
}

/// <summary>The filter passes' argument slots (the <c>FILTER_*</c> defines in shaders.metal).</summary>
internal static class MetalFilterSlots
{
    public const int Push = 0;
    public const int Params = 1;
    public const int Source = 0;
    public const int Second = 1;
}
