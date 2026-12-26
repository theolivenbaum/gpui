using System.Runtime.InteropServices;
using Gpui.Renderer.Metal.Interop;

namespace Gpui.Renderer.Metal.Tests;

/// <summary>
/// Every struct the CPU shares with shaders.metal must have the MSL layout, written out here by hand from MSL's rules
/// (Metal Shading Language Specification, "Alignment and size of vector data types"): float/uint 4 bytes aligned 4;
/// float2 8 aligned 8; float3 and float4 16 aligned 16 (a float3 has a padding lane); packed_float2 8 aligned 4; a
/// struct is aligned to its most aligned member and its size rounds up to that. C# aligns Vector2 to 4, like
/// packed_float2, which is why MetalGlobals spells its offsets out. MslSyntaxTests also asks clang (whose vector types
/// follow the same rules) for the offsets of the shader's own structs.
/// </summary>
public sealed class MetalLayoutTests
{
    [Fact]
    public void GlobalsMatchTheShaderStruct()
    {
        // struct Globals { float2 viewport; float subpixel_bgr; float depth; float depth_scale; uint quad_count; float2 pad; };
        Assert.Equal(0, Offset<MetalGlobals>(nameof(MetalGlobals.Viewport)));
        Assert.Equal(8, Offset<MetalGlobals>(nameof(MetalGlobals.SubpixelBgr)));
        Assert.Equal(12, Offset<MetalGlobals>(nameof(MetalGlobals.Depth)));
        Assert.Equal(16, Offset<MetalGlobals>(nameof(MetalGlobals.DepthScale)));
        Assert.Equal(20, Offset<MetalGlobals>(nameof(MetalGlobals.QuadCount)));
        // A float2 member must start on an 8-byte boundary.
        Assert.Equal(24, Offset<MetalGlobals>(nameof(MetalGlobals.Pad)));
        Assert.Equal(0, Offset<MetalGlobals>(nameof(MetalGlobals.Pad)) % 8);
        Assert.Equal(32, Marshal.SizeOf<MetalGlobals>());
        Assert.Equal(MetalGlobals.Size, Unsafe.SizeOf<MetalGlobals>());
        // The size is a multiple of the struct's 8-byte alignment.
        Assert.Equal(0, MetalGlobals.Size % 8);
    }

    [Fact]
    public void FilterPushMatchesTheShaderStruct()
    {
        // struct FilterPush { float4 dst_rect; float2 dst_size; int2 src_delta; int4 src_bounds; uint4 params; float4 color; };
        Assert.Equal(0, Offset<MetalFilterPush>(nameof(MetalFilterPush.DstRect)));
        Assert.Equal(16, Offset<MetalFilterPush>(nameof(MetalFilterPush.DstSize)));
        // int2 aligns to 8, like float2.
        Assert.Equal(24, Offset<MetalFilterPush>(nameof(MetalFilterPush.SrcDeltaX)));
        Assert.Equal(28, Offset<MetalFilterPush>(nameof(MetalFilterPush.SrcDeltaY)));
        // int4 and uint4 align to 16.
        Assert.Equal(32, Offset<MetalFilterPush>(nameof(MetalFilterPush.SrcX0)));
        Assert.Equal(44, Offset<MetalFilterPush>(nameof(MetalFilterPush.SrcY1)));
        Assert.Equal(48, Offset<MetalFilterPush>(nameof(MetalFilterPush.Param0)));
        Assert.Equal(64, Offset<MetalFilterPush>(nameof(MetalFilterPush.Color)));
        Assert.Equal(80, Unsafe.SizeOf<MetalFilterPush>());
    }

    // Why the explicit offsets: a sequential C# struct places a Vector2 after one float at 4 (packed_float2's rule);
    // MSL's float2 goes to 8.
    [StructLayout(LayoutKind.Sequential)]
    private struct FloatThenVector2
    {
        public float A;
        public Vector2 B;
    }

    [Fact]
    public void SequentialVector2FollowsPackedFloat2NotFloat2()
    {
        Assert.Equal(4, Offset<FloatThenVector2>(nameof(FloatThenVector2.B)));
        Assert.Equal(12, Marshal.SizeOf<FloatThenVector2>());
    }

    [Fact]
    public void InstanceStructsAreWholeFloat4s()
    {
        // MSL: struct Quad { float4 × 8; uint4 flags; float4 × 3; uint4 extra; float4 transform; } = 14 × 16 bytes.
        AssertFloat4Fields<GpuQuad>(14,
            nameof(GpuQuad.Bounds), nameof(GpuQuad.Clip), nameof(GpuQuad.Color0), nameof(GpuQuad.Color1), nameof(GpuQuad.BorderColor),
            nameof(GpuQuad.CornerRadii), nameof(GpuQuad.BorderWidths), nameof(GpuQuad.BackgroundParams), nameof(GpuQuad.Flags),
            nameof(GpuQuad.BorderColorRight), nameof(GpuQuad.BorderColorBottom), nameof(GpuQuad.BorderColorLeft), nameof(GpuQuad.Extra), nameof(GpuQuad.Transform));
        AssertFloat4Fields<GpuShadow>(9,
            nameof(GpuShadow.Bounds), nameof(GpuShadow.Clip), nameof(GpuShadow.Color), nameof(GpuShadow.ShapeBounds), nameof(GpuShadow.ShapeRadii),
            nameof(GpuShadow.Radii), nameof(GpuShadow.Params), nameof(GpuShadow.Transform), nameof(GpuShadow.ExcludedBounds));
        AssertFloat4Fields<GpuUnderline>(5,
            nameof(GpuUnderline.Bounds), nameof(GpuUnderline.Clip), nameof(GpuUnderline.Color), nameof(GpuUnderline.Params), nameof(GpuUnderline.Transform));
        AssertFloat4Fields<GpuMonoSprite>(6,
            nameof(GpuMonoSprite.Bounds), nameof(GpuMonoSprite.Clip), nameof(GpuMonoSprite.Color), nameof(GpuMonoSprite.Tile),
            nameof(GpuMonoSprite.Transform), nameof(GpuMonoSprite.Translation));
        AssertFloat4Fields<GpuPolySprite>(8,
            nameof(GpuPolySprite.Bounds), nameof(GpuPolySprite.Clip), nameof(GpuPolySprite.Tile), nameof(GpuPolySprite.Radii),
            nameof(GpuPolySprite.Params), nameof(GpuPolySprite.Transform), nameof(GpuPolySprite.Tiling), nameof(GpuPolySprite.TilingStep));
        AssertFloat4Fields<GpuPath>(8,
            nameof(GpuPath.Bounds), nameof(GpuPath.Clip), nameof(GpuPath.Color0), nameof(GpuPath.Color1), nameof(GpuPath.BackgroundParams),
            nameof(GpuPath.Flags), nameof(GpuPath.Bands), nameof(GpuPath.Extra));
        // const device uint2* path_bands: 8 bytes, aligned 8.
        Assert.Equal(8, Unsafe.SizeOf<GpuPathBand>());
        Assert.Equal(4, Offset<GpuPathBand>("<EdgeCount>k__BackingField"));
        Assert.Equal(16, Unsafe.SizeOf<UInt4>());
    }

    /// <summary>Each named field is the next float4/uint4: offsets 0, 16, 32, …, and the size is <paramref name="count"/> × 16.</summary>
    private static void AssertFloat4Fields<T>(int count, params string[] fields) where T : unmanaged
    {
        Assert.Equal(count, fields.Length);
        for (int i = 0; i < fields.Length; i++)
        {
            Assert.Equal(i * 16, Offset<T>(fields[i]));
        }
        Assert.Equal(count * 16, Unsafe.SizeOf<T>());
        Assert.Equal(count * 16, Marshal.SizeOf<T>());
    }

    [Fact]
    public void StructsPassedToMetalHaveTheirCLayout()
    {
        // NSUInteger and CGFloat are 64-bit on every Mac.
        Assert.Equal(48, Unsafe.SizeOf<MTLViewport>());
        Assert.Equal(32, Unsafe.SizeOf<MTLClearColor>());
        Assert.Equal(48, Unsafe.SizeOf<MTLRegion>());
        Assert.Equal(24, Offset<MTLRegion>(nameof(MTLRegion.Size)));
        Assert.Equal(16, Unsafe.SizeOf<NSRange>());
        Assert.Equal(32, Unsafe.SizeOf<MTLScissorRect>());
        Assert.Equal(16, Unsafe.SizeOf<Interop.CGSize>());
    }

    [Fact]
    public void EnumValuesAreTheSdkHeaders()
    {
        Assert.Equal(80ul, (ulong)MTLPixelFormat.BGRA8Unorm);
        Assert.Equal(10ul, (ulong)MTLPixelFormat.R8Unorm);
        Assert.Equal(252ul, (ulong)MTLPixelFormat.Depth32Float);
        Assert.Equal(0x10ul, (ulong)MTLResourceOptions.StorageModeManaged);
        Assert.Equal(4ul, (ulong)MTLPrimitiveType.TriangleStrip);
        Assert.Equal(4ul, (ulong)MTLCompareFunction.Greater);
        Assert.Equal(15ul, (ulong)MTLBlendFactor.Source1Color);
        Assert.Equal(14ul, (ulong)MTLColorWriteMask.Rgb);
        Assert.Equal(1001L, (long)MTLGpuFamily.Apple1);
        Assert.Equal(4ul, (ulong)MTLCommandBufferStatus.Completed);
        Assert.Equal(18u, (uint)(CAAutoresizingMask.WidthSizable | CAAutoresizingMask.HeightSizable));
    }

    private static int Offset<T>(string field) => (int)Marshal.OffsetOf<T>(field);
}
