using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Gpui.Renderer.D3D11.Interop;
using Gpui.Renderer.Vulkan;

namespace Gpui.Renderer.D3D11.Tests;

/// <summary>
/// Every struct the shaders read must match shaders.hlsl byte for byte. The expected offsets are written out by hand
/// from the HLSL (structured buffers pack tightly; constant buffers pack into 16-byte registers, no member straddling
/// one), and the HLSL declarations are parsed to check they still declare those members, in that order, with those
/// types.
/// </summary>
public sealed partial class LayoutTests
{
    /// <summary>(HLSL member, HLSL type, C# field, byte offset), in declaration order.</summary>
    private readonly record struct Member(string Hlsl, string Type, string Field, int Offset);

    private static readonly Member[] Quad =
    [
        new("bounds", "float4", "Bounds", 0),
        new("content_mask", "float4", "Clip", 16),
        new("color0", "float4", "Color0", 32),
        new("color1", "float4", "Color1", 48),
        new("border_color", "float4", "BorderColor", 64),
        new("corner_radii", "float4", "CornerRadii", 80),
        new("border_widths", "float4", "BorderWidths", 96),
        new("bg_params", "float4", "BackgroundParams", 112),
        new("flags", "uint4", "Flags", 128),
        new("border_color_right", "float4", "BorderColorRight", 144),
        new("border_color_bottom", "float4", "BorderColorBottom", 160),
        new("border_color_left", "float4", "BorderColorLeft", 176),
        new("extra", "uint4", "Extra", 192),
        new("transform", "float4", "Transform", 208),
    ];

    private static readonly Member[] Shadow =
    [
        new("bounds", "float4", "Bounds", 0),
        new("content_mask", "float4", "Clip", 16),
        new("color", "float4", "Color", 32),
        new("shape_bounds", "float4", "ShapeBounds", 48),
        new("shape_radii", "float4", "ShapeRadii", 64),
        new("radii", "float4", "Radii", 80),
        new("params", "float4", "Params", 96),
        new("transform", "float4", "Transform", 112),
        new("excluded", "float4", "ExcludedBounds", 128),
    ];

    private static readonly Member[] Underline =
    [
        new("bounds", "float4", "Bounds", 0),
        new("content_mask", "float4", "Clip", 16),
        new("color", "float4", "Color", 32),
        new("params", "float4", "Params", 48),
        new("transform", "float4", "Transform", 64),
    ];

    private static readonly Member[] MonochromeSprite =
    [
        new("bounds", "float4", "Bounds", 0),
        new("content_mask", "float4", "Clip", 16),
        new("color", "float4", "Color", 32),
        new("tile", "float4", "Tile", 48),
        new("transform", "float4", "Transform", 64),
        new("translation", "float4", "Translation", 80),
    ];

    private static readonly Member[] PolychromeSprite =
    [
        new("bounds", "float4", "Bounds", 0),
        new("content_mask", "float4", "Clip", 16),
        new("tile", "float4", "Tile", 32),
        new("radii", "float4", "Radii", 48),
        new("params", "float4", "Params", 64),
        new("transform", "float4", "Transform", 80),
        new("tiling", "float4", "Tiling", 96),
        new("tiling_step", "float4", "TilingStep", 112),
    ];

    private static readonly Member[] Path =
    [
        new("bounds", "float4", "Bounds", 0),
        new("content_mask", "float4", "Clip", 16),
        new("color0", "float4", "Color0", 32),
        new("color1", "float4", "Color1", 48),
        new("bg_params", "float4", "BackgroundParams", 64),
        new("flags", "uint4", "Flags", 80),
        new("bands", "uint4", "Bands", 96),
        new("extra", "uint4", "Extra", 112),
    ];

    // Constant buffers: a float2 after a float4 starts a new register; scalars fill the rest of it.
    private static readonly Member[] GlobalParams =
    [
        new("gamma_ratios", "float4", "GammaRatios", 0),
        new("global_viewport_size", "float2", "ViewportSize", 16),
        new("grayscale_enhanced_contrast", "float", "GrayscaleEnhancedContrast", 24),
        new("subpixel_enhanced_contrast", "float", "SubpixelEnhancedContrast", 28),
        new("is_bgr", "uint", "IsBgr", 32),
        new("depth_scale", "float", "DepthScale", 36),
        new("quad_count", "uint", "QuadCount", 40),
        new("global_pad", "uint", "Pad", 44),
    ];

    private static readonly Member[] BatchParams =
    [
        new("batch_start_index", "uint", "StartIndex", 0),
        new("batch_depth", "float", "Depth", 4),
        new("batch_pad", "uint2", "Pad0", 8),
    ];

    private static readonly Member[] FilterParams =
    [
        new("filter_dst_rect", "float4", "DstRect", 0),
        new("filter_dst_size", "float2", "DstSize", 16),
        new("filter_src_delta", "int2", "SrcDeltaX", 24),
        new("filter_src_bounds", "int4", "SrcX0", 32),
        new("filter_pass", "uint4", "Param0", 48),
        new("filter_color", "float4", "Color", 64),
    ];

    public static TheoryData<string> StructuredBufferStructs => ["Quad", "Shadow", "Underline", "MonochromeSprite", "PolychromeSprite", "Path"];

    [Theory]
    [MemberData(nameof(StructuredBufferStructs))]
    public void InstanceStructsMatchTheHlsl(string name)
    {
        (Member[] members, Type type, int size) = name switch
        {
            "Quad" => (Quad, typeof(GpuQuad), GpuQuad.Size),
            "Shadow" => (Shadow, typeof(GpuShadow), GpuShadow.Size),
            "Underline" => (Underline, typeof(GpuUnderline), GpuUnderline.Size),
            "MonochromeSprite" => (MonochromeSprite, typeof(GpuMonoSprite), GpuMonoSprite.Size),
            "PolychromeSprite" => (PolychromeSprite, typeof(GpuPolySprite), GpuPolySprite.Size),
            "Path" => (Path, typeof(GpuPath), GpuPath.Size),
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
        AssertHlslDeclares(HlslStruct("struct", name), members);
        AssertOffsets(type, members);
        // Structured buffer strides: the last member's end, and the C# size the renderer creates buffers with.
        Assert.Equal(members[^1].Offset + 16, size);
        Assert.Equal(size, Marshal.SizeOf(type));
    }

    [Fact]
    public void PathBandsAreUint2()
    {
        Assert.Contains("StructuredBuffer<uint2> path_bands : register(t3);", Source);
        Assert.Equal(8, Unsafe.SizeOf<GpuPathBand>());
        Assert.Equal(GpuPathBand.Size, Unsafe.SizeOf<GpuPathBand>());
        Assert.Equal(4, (int)Marshal.OffsetOf<GpuPathBand>("<EdgeCount>k__BackingField"));
    }

    [Fact]
    public void ConstantBuffersMatchTheHlsl()
    {
        AssertHlslDeclares(HlslStruct("cbuffer", "GlobalParams"), GlobalParams);
        AssertOffsets(typeof(GlobalParams), GlobalParams);
        Assert.Equal(48, Unsafe.SizeOf<GlobalParams>());

        AssertHlslDeclares(HlslStruct("cbuffer", "BatchParams"), BatchParams);
        AssertOffsets(typeof(BatchParams), BatchParams);
        Assert.Equal(16, Unsafe.SizeOf<BatchParams>());

        AssertHlslDeclares(HlslStruct("cbuffer", "FilterParams"), FilterParams);
        AssertOffsets(typeof(FilterPassParams), FilterParams);
        Assert.Equal(80, Unsafe.SizeOf<FilterPassParams>());
        // The vectors spelled as scalars in C# follow their first component.
        Assert.Equal(28, (int)Marshal.OffsetOf<FilterPassParams>(nameof(FilterPassParams.SrcDeltaY)));
        Assert.Equal(44, (int)Marshal.OffsetOf<FilterPassParams>(nameof(FilterPassParams.SrcY1)));
        Assert.Equal(60, (int)Marshal.OffsetOf<FilterPassParams>(nameof(FilterPassParams.Param3)));
    }

    [Fact]
    public void ConstantBufferOffsetsFollowHlslPackingRules()
    {
        // An independent check of the hand-written cbuffer offsets: each member is aligned to its component size and
        // moves to the next 16-byte register when it would straddle one.
        foreach (Member[] cbuffer in (Member[][])[GlobalParams, BatchParams, FilterParams])
        {
            int offset = 0;
            foreach (Member m in cbuffer)
            {
                int size = m.Type switch
                {
                    "float" or "uint" or "int" => 4,
                    "float2" or "uint2" or "int2" => 8,
                    "float4" or "uint4" or "int4" => 16,
                    _ => throw new InvalidOperationException(m.Type),
                };
                if ((offset % 16) + size > 16)
                {
                    offset = (offset + 15) & ~15;
                }
                Assert.Equal(offset, m.Offset);
                offset += size;
            }
        }
    }

    [Fact]
    public void RegistersMatchTheOriginal()
    {
        // The original's bindings (shaders.hlsl in gpui_renderer_d3d11), which D3D11SceneRenderer binds.
        Assert.Contains("cbuffer GlobalParams : register(b0)", Source);
        Assert.Contains("cbuffer BatchParams : register(b1)", Source);
        Assert.Contains("Texture2D<float4> t_sprite : register(t0);", Source);
        Assert.Contains("SamplerState s_sprite : register(s0);", Source);
        foreach (string buffer in (string[])["Quad> quads", "Shadow> shadows", "Path> paths", "Underline> underlines", "MonochromeSprite> mono_sprites", "PolychromeSprite> poly_sprites"])
        {
            Assert.Contains($"StructuredBuffer<{buffer} : register(t1);", Source);
        }
        // Port-only shared buffers and the filter passes' resources.
        Assert.Contains("StructuredBuffer<float4> path_edges : register(t2);", Source);
        Assert.Contains("StructuredBuffer<float4> gradient_stops : register(t4);", Source);
        Assert.Contains("cbuffer FilterParams : register(b2)", Source);
        Assert.Contains("Texture2D<float4> t_filter_second : register(t5);", Source);
        Assert.Contains("StructuredBuffer<float> filter_params : register(t6);", Source);
    }

    [Fact]
    public void NativeStructsMatchTheWindowsSdk()
    {
        // Sizes and offsets from d3d11.h / dxgi1_2.h / dxgi.h for 64-bit Windows.
        Assert.Equal(8, Unsafe.SizeOf<DXGI_SAMPLE_DESC>());
        Assert.Equal(44, Unsafe.SizeOf<D3D11_TEXTURE2D_DESC>());
        Assert.Equal(28, (int)Marshal.OffsetOf<D3D11_TEXTURE2D_DESC>(nameof(D3D11_TEXTURE2D_DESC.Usage)));
        Assert.Equal(24, Unsafe.SizeOf<D3D11_BUFFER_DESC>());
        Assert.Equal(16, Unsafe.SizeOf<D3D11_SUBRESOURCE_DATA>());
        Assert.Equal(16, Unsafe.SizeOf<D3D11_MAPPED_SUBRESOURCE>());
        Assert.Equal(24, Unsafe.SizeOf<D3D11_VIEWPORT>());
        Assert.Equal(16, Unsafe.SizeOf<D3D11_RECT>());
        Assert.Equal(24, Unsafe.SizeOf<D3D11_BOX>());
        Assert.Equal(32, Unsafe.SizeOf<D3D11_RENDER_TARGET_BLEND_DESC>());
        Assert.Equal(28, (int)Marshal.OffsetOf<D3D11_RENDER_TARGET_BLEND_DESC>(nameof(D3D11_RENDER_TARGET_BLEND_DESC.RenderTargetWriteMask)));
        Assert.Equal(8 + (8 * 32), Unsafe.SizeOf<D3D11_BLEND_DESC>());
        Assert.Equal(16, Unsafe.SizeOf<D3D11_DEPTH_STENCILOP_DESC>());
        Assert.Equal(52, Unsafe.SizeOf<D3D11_DEPTH_STENCIL_DESC>());
        Assert.Equal(16, (int)Marshal.OffsetOf<D3D11_DEPTH_STENCIL_DESC>(nameof(D3D11_DEPTH_STENCIL_DESC.StencilReadMask)));
        Assert.Equal(20, (int)Marshal.OffsetOf<D3D11_DEPTH_STENCIL_DESC>(nameof(D3D11_DEPTH_STENCIL_DESC.FrontFace)));
        Assert.Equal(40, Unsafe.SizeOf<D3D11_RASTERIZER_DESC>());
        Assert.Equal(52, Unsafe.SizeOf<D3D11_SAMPLER_DESC>());
        Assert.Equal(44, (int)Marshal.OffsetOf<D3D11_SAMPLER_DESC>(nameof(D3D11_SAMPLER_DESC.MinLOD)));
        Assert.Equal(48, Unsafe.SizeOf<DXGI_SWAP_CHAIN_DESC1>());
        Assert.Equal(40, (int)Marshal.OffsetOf<DXGI_SWAP_CHAIN_DESC1>(nameof(DXGI_SWAP_CHAIN_DESC1.AlphaMode)));
        Assert.Equal(4, Unsafe.SizeOf<D3D11_FEATURE_DATA_D3D10_X_HARDWARE_OPTIONS>());
        if (IntPtr.Size == 8)
        {
            Assert.Equal(312, Unsafe.SizeOf<DXGI_ADAPTER_DESC1>());
            Assert.Equal(256, (int)Marshal.OffsetOf<DXGI_ADAPTER_DESC1>(nameof(DXGI_ADAPTER_DESC1.VendorId)));
            Assert.Equal(272, (int)Marshal.OffsetOf<DXGI_ADAPTER_DESC1>(nameof(DXGI_ADAPTER_DESC1.DedicatedVideoMemory)));
            Assert.Equal(296, (int)Marshal.OffsetOf<DXGI_ADAPTER_DESC1>(nameof(DXGI_ADAPTER_DESC1.AdapterLuidLow)));
            Assert.Equal(304, (int)Marshal.OffsetOf<DXGI_ADAPTER_DESC1>(nameof(DXGI_ADAPTER_DESC1.Flags)));
        }
    }

    private static void AssertOffsets(Type type, Member[] members)
    {
        foreach (Member m in members)
        {
            Assert.True((int)Marshal.OffsetOf(type, m.Field) == m.Offset, $"{type.Name}.{m.Field}: offset {(int)Marshal.OffsetOf(type, m.Field)}, the HLSL's {m.Hlsl} is at {m.Offset}");
        }
    }

    private static void AssertHlslDeclares(List<(string Type, string Name)> declared, Member[] members) =>
        Assert.Equal(members.Select(m => (m.Type, m.Hlsl)), declared);

    internal static string Source { get; } = System.Text.Encoding.UTF8.GetString(D3D11Shaders.Source);

    /// <summary>The (type, name) members of <c>struct Name { ... };</c> or <c>cbuffer Name : register(..) { ... };</c> in shaders.hlsl.</summary>
    private static List<(string Type, string Name)> HlslStruct(string keyword, string name)
    {
        Match block = Regex.Match(Source, $@"{keyword} {name}\b[^{{]*\{{(?<body>[^}}]*)\}};");
        Assert.True(block.Success, $"no {keyword} {name} in shaders.hlsl");
        var members = new List<(string, string)>();
        foreach (Match m in MemberPattern().Matches(block.Groups["body"].Value))
        {
            members.Add((m.Groups["type"].Value, m.Groups["name"].Value));
        }
        return members;
    }

    [GeneratedRegex(@"^\s*(?<type>float4|uint4|int4|float2|uint2|int2|float|uint|int)\s+(?<name>\w+)\s*;", RegexOptions.Multiline)]
    private static partial Regex MemberPattern();
}
