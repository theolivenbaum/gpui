using System.Runtime.InteropServices;
using Gpui.Renderer.Vulkan.Interop;
using Gpui.Renderer.Vulkan.Shaders;

namespace Gpui.Renderer.Vulkan;

/// <summary>Push constants shared by every pipeline (16 bytes, matching <c>Globals</c> in common.glsl).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuGlobals
{
    public float ViewportWidth;
    public float ViewportHeight;
    /// <summary>Nonzero when the panel is BGR: subpixel sprites swap their red and blue coverage (<c>globals.subpixel_bgr</c>).</summary>
    public float SubpixelBgr;
    /// <summary>The depth of the batch being drawn (every kind but quads, which take theirs from their index).</summary>
    public float Depth;
    /// <summary>Quad <c>i</c> is at depth <c>(i + 1) * DepthScale</c> (Rust's <c>quad_depth</c>).</summary>
    public float DepthScale;
    /// <summary>How many quads the scene has (the opaque pass walks them front to back).</summary>
    public uint QuadCount;
    private readonly float _pad0;
    private readonly float _pad1;

    /// <summary>The byte offset of <see cref="Depth"/>, pushed alone before each batch.</summary>
    public const uint DepthOffset = 12;

    public GpuGlobals(float width, float height, bool subpixelBgr = false)
    {
        ViewportWidth = width;
        ViewportHeight = height;
        SubpixelBgr = subpixelBgr ? 1 : 0;
    }
}

/// <summary>Instance buffer bindings of descriptor set 0, matching common.glsl.</summary>
internal enum InstanceBinding : uint
{
    Quads = 0,
    Shadows = 1,
    Underlines = 2,
    MonoSprites = 3,
    PolySprites = 4,
    Paths = 5,
    PathEdges = 6,
    PathBands = 7,
    /// <summary>Port-only: CSS gradient stop tables.</summary>
    GradientStops = 8,
    /// <summary>Port-only: Gaussian weights and color matrices of the filter passes (CSS filter, backdrop-filter).</summary>
    FilterParams = 9,
}

/// <summary>
/// The render pass, descriptor layouts, pipeline layout and one pipeline per primitive kind, for
/// one color format. Every pipeline draws an instanced 4-vertex triangle strip with
/// premultiplied-alpha blending (ONE, ONE_MINUS_SRC_ALPHA), and reads its instances from storage
/// buffers indexed by <c>gl_InstanceIndex</c>.
/// <para>
/// Overdraw reduction (Rust's wgpu <c>opaque_quads</c> pipeline): the pass has a depth buffer cleared to 0. Every
/// primitive is at a depth that grows with paint order (quad <c>i</c> at <c>(i + 1) * scale</c>, other batches at the
/// depth of the next quad), tested GREATER and not written. First, <see cref="OpaqueQuad"/> writes, without blending,
/// the color and depth of the pixels that opaque rectangles (solid, alpha 1, no corners or border) cover fully, front
/// to back; everything painted before such a rectangle is then rejected there before it is shaded (the quad itself
/// too, at an equal depth), and the pixels it covers come out as the full pipeline would draw them.
/// </para>
/// </summary>
internal sealed unsafe class ScenePipelines : IDisposable
{
    public const int InstanceBindingCount = 10;

    /// <summary>The depth buffer's format: D32_SFLOAT can be a depth attachment on every Vulkan implementation that matters.</summary>
    public const VkFormat DepthFormat = VkFormat.D32Sfloat;

    private readonly VulkanDevice _device;

    public ScenePipelines(VulkanDevice device, VulkanAtlas atlas, VkFormat format, VkImageLayout finalLayout)
    {
        _device = device;
        Format = format;
        FinalLayout = finalLayout;
        VkDeviceApi api = device.Api;

        // Set 0: instance storage buffers.
        VkDescriptorSetLayoutBinding* bindings = stackalloc VkDescriptorSetLayoutBinding[InstanceBindingCount];
        for (int i = 0; i < InstanceBindingCount; i++)
        {
            bindings[i] = new VkDescriptorSetLayoutBinding
            {
                Binding = (uint)i,
                DescriptorType = VkDescriptorType.StorageBuffer,
                DescriptorCount = 1,
                StageFlags = VkShaderStageFlags.Vertex | VkShaderStageFlags.Fragment,
            };
        }
        var setInfo = new VkDescriptorSetLayoutCreateInfo
        {
            SType = VkStructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = InstanceBindingCount,
            PBindings = bindings,
        };
        VkDescriptorSetLayout instanceLayout;
        // SAFETY: every create-info below points at stack memory alive for its call.
        api.CreateDescriptorSetLayout(device.Device, &setInfo, null, &instanceLayout).Check("vkCreateDescriptorSetLayout");
        InstanceSetLayout = instanceLayout;

        VkDescriptorSetLayout* setLayouts = stackalloc VkDescriptorSetLayout[2] { instanceLayout, atlas.TextureSetLayout };
        var pushRange = new VkPushConstantRange
        {
            StageFlags = VkShaderStageFlags.Vertex | VkShaderStageFlags.Fragment,
            Size = (uint)sizeof(GpuGlobals),
        };
        var layoutInfo = new VkPipelineLayoutCreateInfo
        {
            SType = VkStructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 2,
            PSetLayouts = setLayouts,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &pushRange,
        };
        VkPipelineLayout layout;
        api.CreatePipelineLayout(device.Device, &layoutInfo, null, &layout).Check("vkCreatePipelineLayout");
        Layout = layout;

        RenderPass = CreateRenderPass(format, finalLayout, clearDepth: true);
        RenderPassWithoutDepth = CreateRenderPass(format, finalLayout, clearDepth: false);
        Occludable = CreateKinds(device, DepthTest.Greater);
        Unoccluded = CreateKinds(device, DepthTest.Off);
        OpaqueQuad = Create(Spirv.OpaqueQuadVert, Spirv.OpaqueQuadFrag, PipelineBlend.Opaque, DepthTest.GreaterWrite);
    }

    private KindPipelines CreateKinds(VulkanDevice device, DepthTest depth) => new(
        Shadow: Create(Spirv.ShadowVert, Spirv.ShadowFrag, PipelineBlend.Premultiplied, depth),
        Quad: Create(Spirv.QuadVert, Spirv.QuadFrag, PipelineBlend.Premultiplied, depth),
        Path: Create(Spirv.PathVert, Spirv.PathFrag, PipelineBlend.Premultiplied, depth),
        Underline: Create(Spirv.UnderlineVert, Spirv.UnderlineFrag, PipelineBlend.Premultiplied, depth),
        MonoSprite: Create(Spirv.MonoSpriteVert, Spirv.MonoSpriteFrag, PipelineBlend.Premultiplied, depth),
        // Subpixel text blends each channel with its own coverage (GPUI's subpixel_sprites pipeline: SRC1 and
        // ONE_MINUS_SRC1 for color, alpha left as is), which needs dualSrcBlend.
        SubpixelSprite: device.SupportsDualSourceBlending ? Create(Spirv.MonoSpriteVert, Spirv.SubpixelSpriteFrag, PipelineBlend.Subpixel, depth) : null,
        PolySprite: Create(Spirv.PolySpriteVert, Spirv.PolySpriteFrag, PipelineBlend.Premultiplied, depth));

    public VkFormat Format { get; }

    /// <summary>The layout the main pass leaves the target in.</summary>
    public VkImageLayout FinalLayout { get; }

    public VkDescriptorSetLayout InstanceSetLayout { get; }

    public VkPipelineLayout Layout { get; }

    public VkRenderPass RenderPass { get; }

    /// <summary>
    /// <see cref="RenderPass"/> without clearing depth (compatible with it, so the same framebuffers and pipelines
    /// work): for frames without opaque rectangles, which only use <see cref="Unoccluded"/> pipelines and never touch
    /// depth, so a CPU rasterizer doesn't clear a depth buffer for nothing.
    /// </summary>
    public VkRenderPass RenderPassWithoutDepth { get; }

    /// <summary>
    /// Pipelines for batches an opaque rectangle painted later may cover: depth-tested (GREATER), so the covered
    /// fragments are rejected before they are shaded.
    /// </summary>
    public KindPipelines Occludable { get; }

    /// <summary>
    /// Pipelines for batches that nothing opaque is painted after: no depth test, which a CPU rasterizer (lavapipe)
    /// would otherwise run for every fragment of, say, a text-only frame.
    /// </summary>
    public KindPipelines Unoccluded { get; }

    /// <summary>Writes the fully covered pixels of opaque rectangles, with their depth (see the class summary).</summary>
    public VkPipeline OpaqueQuad { get; }

    private VkRenderPass CreateRenderPass(VkFormat format, VkImageLayout finalLayout, bool clearDepth) =>
        CreateRenderPass(format, VkImageLayout.Undefined, finalLayout, VkConst.AttachmentLoadOpClear, clearDepth);

    /// <summary>
    /// A render pass compatible with <see cref="RenderPass"/> (same attachments and dependencies), with its own color
    /// layouts and load op: port-only effect passes draw scene pipelines into other images and resume the main pass.
    /// </summary>
    internal VkRenderPass CreateRenderPass(VkFormat format, VkImageLayout initialLayout, VkImageLayout finalLayout, uint colorLoadOp, bool clearDepth)
    {
        VkAttachmentDescription* attachments = stackalloc VkAttachmentDescription[2]
        {
            new VkAttachmentDescription
            {
                Format = format,
                Samples = VkConst.SampleCount1,
                LoadOp = colorLoadOp,
                StoreOp = VkConst.AttachmentStoreOpStore,
                StencilLoadOp = VkConst.AttachmentLoadOpDontCare,
                StencilStoreOp = VkConst.AttachmentStoreOpDontCare,
                InitialLayout = initialLayout,
                FinalLayout = finalLayout,
            },
            // Depth only lives for the pass: cleared at the start, never stored.
            new VkAttachmentDescription
            {
                Format = DepthFormat,
                Samples = VkConst.SampleCount1,
                LoadOp = clearDepth ? VkConst.AttachmentLoadOpClear : VkConst.AttachmentLoadOpDontCare,
                StoreOp = VkConst.AttachmentStoreOpDontCare,
                StencilLoadOp = VkConst.AttachmentLoadOpDontCare,
                StencilStoreOp = VkConst.AttachmentStoreOpDontCare,
                InitialLayout = VkImageLayout.Undefined,
                FinalLayout = VkImageLayout.DepthStencilAttachmentOptimal,
            },
        };
        var colorRef = new VkAttachmentReference { Attachment = 0, Layout = VkImageLayout.ColorAttachmentOptimal };
        var depthRef = new VkAttachmentReference { Attachment = 1, Layout = VkImageLayout.DepthStencilAttachmentOptimal };
        var subpass = new VkSubpassDescription
        {
            PipelineBindPoint = VkConst.PipelineBindPointGraphics,
            ColorAttachmentCount = 1,
            PColorAttachments = &colorRef,
            PDepthStencilAttachment = &depthRef,
        };
        VkSubpassDependency* dependencies = stackalloc VkSubpassDependency[2]
        {
            // Earlier transfers (atlas uploads) and the previous use of the image (presentation or
            // readback) happen before this pass writes color; the previous frame's depth tests (the depth
            // buffer is shared by a swapchain's images) finish before this one clears and writes depth.
            new VkSubpassDependency
            {
                SrcSubpass = VkConst.SubpassExternal,
                DstSubpass = 0,
                SrcStageMask = VkPipelineStageFlags.ColorAttachmentOutput | VkPipelineStageFlags.Transfer | VkPipelineStageFlags.LateFragmentTests,
                DstStageMask = VkPipelineStageFlags.ColorAttachmentOutput | VkPipelineStageFlags.VertexShader | VkPipelineStageFlags.FragmentShader
                    | VkPipelineStageFlags.EarlyFragmentTests | VkPipelineStageFlags.LateFragmentTests,
                SrcAccessMask = VkAccessFlags.TransferWrite | VkAccessFlags.DepthStencilAttachmentWrite,
                DstAccessMask = VkAccessFlags.ColorAttachmentWrite | VkAccessFlags.ColorAttachmentRead | VkAccessFlags.ShaderRead
                    | VkAccessFlags.DepthStencilAttachmentRead | VkAccessFlags.DepthStencilAttachmentWrite,
            },
            // Color writes finish before readback copies or presentation.
            new VkSubpassDependency
            {
                SrcSubpass = 0,
                DstSubpass = VkConst.SubpassExternal,
                SrcStageMask = VkPipelineStageFlags.ColorAttachmentOutput,
                DstStageMask = VkPipelineStageFlags.Transfer | VkPipelineStageFlags.BottomOfPipe,
                SrcAccessMask = VkAccessFlags.ColorAttachmentWrite,
                DstAccessMask = VkAccessFlags.TransferRead,
            },
        };
        var info = new VkRenderPassCreateInfo
        {
            SType = VkStructureType.RenderPassCreateInfo,
            AttachmentCount = 2,
            PAttachments = attachments,
            SubpassCount = 1,
            PSubpasses = &subpass,
            DependencyCount = 2,
            PDependencies = dependencies,
        };
        VkRenderPass pass;
        // SAFETY: stack locals for the call.
        _device.Api.CreateRenderPass(_device.Device, &info, null, &pass).Check("vkCreateRenderPass");
        return pass;
    }

    private VkShaderModule CreateModule(ReadOnlySpan<byte> spirv)
    {
        // SPIR-V must be 4-byte aligned; static data spans need not be.
        void* code = NativeMemory.AlignedAlloc((nuint)spirv.Length, 4);
        try
        {
            spirv.CopyTo(new Span<byte>(code, spirv.Length));
            var info = new VkShaderModuleCreateInfo
            {
                SType = VkStructureType.ShaderModuleCreateInfo,
                CodeSize = (nuint)spirv.Length,
                PCode = (uint*)code,
            };
            VkShaderModule module;
            // SAFETY: code holds the whole module for the call; Vulkan copies it.
            _device.Api.CreateShaderModule(_device.Device, &info, null, &module).Check("vkCreateShaderModule");
            return module;
        }
        finally
        {
            NativeMemory.AlignedFree(code);
        }
    }

    /// <summary>
    /// Creates a pipeline drawing an instanced 4-vertex strip, for <see cref="RenderPass"/> and <see cref="Layout"/> unless
    /// others are given (port-only filter passes).
    /// </summary>
    internal VkPipeline Create(ReadOnlySpan<byte> vertex, ReadOnlySpan<byte> fragment, PipelineBlend blendMode, DepthTest depth,
        VkPipelineLayout layout = default, VkRenderPass renderPass = default)
    {
        VkDeviceApi api = _device.Api;
        VkShaderModule vs = CreateModule(vertex);
        VkShaderModule fs = CreateModule(fragment);
        try
        {
            byte* main = stackalloc byte[] { (byte)'m', (byte)'a', (byte)'i', (byte)'n', 0 };
            VkPipelineShaderStageCreateInfo* stages = stackalloc VkPipelineShaderStageCreateInfo[2]
            {
                new() { SType = VkStructureType.PipelineShaderStageCreateInfo, Stage = VkShaderStageFlags.Vertex, Module = vs, PName = main },
                new() { SType = VkStructureType.PipelineShaderStageCreateInfo, Stage = VkShaderStageFlags.Fragment, Module = fs, PName = main },
            };
            var vertexInput = new VkPipelineVertexInputStateCreateInfo { SType = VkStructureType.PipelineVertexInputStateCreateInfo };
            var inputAssembly = new VkPipelineInputAssemblyStateCreateInfo
            {
                SType = VkStructureType.PipelineInputAssemblyStateCreateInfo,
                Topology = VkConst.PrimitiveTopologyTriangleStrip,
            };
            var viewport = new VkPipelineViewportStateCreateInfo
            {
                SType = VkStructureType.PipelineViewportStateCreateInfo,
                ViewportCount = 1,
                ScissorCount = 1,
            };
            var raster = new VkPipelineRasterizationStateCreateInfo
            {
                SType = VkStructureType.PipelineRasterizationStateCreateInfo,
                PolygonMode = VkConst.PolygonModeFill,
                CullMode = VkConst.CullModeNone,
                FrontFace = VkConst.FrontFaceCounterClockwise,
                LineWidth = 1,
            };
            var multisample = new VkPipelineMultisampleStateCreateInfo
            {
                SType = VkStructureType.PipelineMultisampleStateCreateInfo,
                RasterizationSamples = VkConst.SampleCount1,
            };
            bool subpixel = blendMode == PipelineBlend.Subpixel;
            var depthStencil = new VkPipelineDepthStencilStateCreateInfo
            {
                SType = VkStructureType.PipelineDepthStencilStateCreateInfo,
                DepthTestEnable = depth switch { DepthTest.Off => 0u, DepthTest.Greater or DepthTest.GreaterWrite => 1u },
                DepthWriteEnable = depth switch { DepthTest.GreaterWrite => 1u, DepthTest.Off or DepthTest.Greater => 0u },
                DepthCompareOp = VkConst.CompareOpGreater,
                MaxDepthBounds = 1,
            };
            var blendAttachment = new VkPipelineColorBlendAttachmentState
            {
                // Opaque rectangles replace what's below (ONE, ONE_MINUS_SRC_ALPHA with alpha 1 does the same).
                BlendEnable = blendMode switch { PipelineBlend.Opaque => 0u, PipelineBlend.Premultiplied or PipelineBlend.Subpixel => 1u },
                SrcColorBlendFactor = subpixel ? VkConst.BlendFactorSrc1Color : VkConst.BlendFactorOne,
                DstColorBlendFactor = subpixel ? VkConst.BlendFactorOneMinusSrc1Color : VkConst.BlendFactorOneMinusSrcAlpha,
                ColorBlendOp = VkConst.BlendOpAdd,
                SrcAlphaBlendFactor = VkConst.BlendFactorOne,
                DstAlphaBlendFactor = VkConst.BlendFactorOneMinusSrcAlpha,
                AlphaBlendOp = VkConst.BlendOpAdd,
                ColorWriteMask = subpixel ? VkConst.ColorComponentRgb : VkConst.ColorComponentRgba,
            };
            var blend = new VkPipelineColorBlendStateCreateInfo
            {
                SType = VkStructureType.PipelineColorBlendStateCreateInfo,
                AttachmentCount = 1,
                PAttachments = &blendAttachment,
            };
            uint* dynamicStates = stackalloc uint[2] { VkConst.DynamicStateViewport, VkConst.DynamicStateScissor };
            var dynamic = new VkPipelineDynamicStateCreateInfo
            {
                SType = VkStructureType.PipelineDynamicStateCreateInfo,
                DynamicStateCount = 2,
                PDynamicStates = dynamicStates,
            };
            var info = new VkGraphicsPipelineCreateInfo
            {
                SType = VkStructureType.GraphicsPipelineCreateInfo,
                StageCount = 2,
                PStages = stages,
                PVertexInputState = &vertexInput,
                PInputAssemblyState = &inputAssembly,
                PViewportState = &viewport,
                PRasterizationState = &raster,
                PMultisampleState = &multisample,
                PDepthStencilState = &depthStencil,
                PColorBlendState = &blend,
                PDynamicState = &dynamic,
                Layout = layout.IsNull ? Layout : layout,
                RenderPass = renderPass.IsNull ? RenderPass : renderPass,
                BasePipelineIndex = -1,
            };
            VkPipeline pipeline;
            // SAFETY: every pointer in info refers to stack memory alive for the call.
            api.CreateGraphicsPipelines(_device.Device, 0, 1, &info, null, &pipeline).Check("vkCreateGraphicsPipelines");
            return pipeline;
        }
        finally
        {
            // SAFETY: modules are no longer needed once the pipeline exists (or failed).
            api.DestroyShaderModule(_device.Device, vs, null);
            api.DestroyShaderModule(_device.Device, fs, null);
        }
    }

    public void Dispose()
    {
        VkDeviceApi api = _device.Api;
        // SAFETY: owners wait for the device to go idle first.
        Occludable.Destroy(_device);
        Unoccluded.Destroy(_device);
        api.DestroyPipeline(_device.Device, OpaqueQuad, null);
        api.DestroyRenderPass(_device.Device, RenderPass, null);
        api.DestroyRenderPass(_device.Device, RenderPassWithoutDepth, null);
        api.DestroyPipelineLayout(_device.Device, Layout, null);
        api.DestroyDescriptorSetLayout(_device.Device, InstanceSetLayout, null);
    }
}

internal enum PipelineBlend : byte
{
    /// <summary>ONE, ONE_MINUS_SRC_ALPHA.</summary>
    Premultiplied,
    /// <summary>Per-channel coverage with dual-source blending, RGB written.</summary>
    Subpixel,
    /// <summary>No blending: the output replaces the target.</summary>
    Opaque,
}

internal enum DepthTest : byte
{
    Off,
    /// <summary>Tested GREATER against the opaque pass's depth, not written.</summary>
    Greater,
    /// <summary>Tested GREATER and written (the opaque pass).</summary>
    GreaterWrite,
}

/// <summary>One pipeline per primitive kind, for one depth mode.</summary>
internal sealed record KindPipelines(VkPipeline Shadow, VkPipeline Quad, VkPipeline Path, VkPipeline Underline, VkPipeline MonoSprite,
    VkPipeline? SubpixelSprite, VkPipeline PolySprite)
{
    public VkPipeline For(PrimitiveKind kind) => kind switch
    {
        PrimitiveKind.Shadow => Shadow,
        PrimitiveKind.Quad => Quad,
        PrimitiveKind.Path => Path,
        PrimitiveKind.Underline => Underline,
        PrimitiveKind.MonochromeSprite => MonoSprite,
        PrimitiveKind.SubpixelSprite => SubpixelSprite ?? MonoSprite,
        // Port-only: effect and backdrop results are composited as image sprites.
        PrimitiveKind.PolychromeSprite or PrimitiveKind.Effect or PrimitiveKind.Backdrop => PolySprite,
    };

    public unsafe void Destroy(VulkanDevice device)
    {
        // SAFETY: owners wait for the device to go idle first.
        foreach (VkPipeline pipeline in (ReadOnlySpan<VkPipeline>)[Shadow, Quad, Path, Underline, MonoSprite, PolySprite])
        {
            device.Api.DestroyPipeline(device.Device, pipeline, null);
        }
        if (SubpixelSprite is { } subpixel)
        {
            device.Api.DestroyPipeline(device.Device, subpixel, null);
        }
    }
}
