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
    /// <summary>Nonzero when the panel is BGR: subpixel sprites swap their red and blue coverage (<c>globals.pad.x</c>).</summary>
    public float SubpixelBgr;
    private readonly float _pad1;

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
}

/// <summary>
/// The render pass, descriptor layouts, pipeline layout and one pipeline per primitive kind, for
/// one color format. Every pipeline draws an instanced 4-vertex triangle strip with
/// premultiplied-alpha blending (ONE, ONE_MINUS_SRC_ALPHA), and reads its instances from storage
/// buffers indexed by <c>gl_InstanceIndex</c>.
/// </summary>
internal sealed unsafe class ScenePipelines : IDisposable
{
    public const int InstanceBindingCount = 8;

    private readonly VulkanDevice _device;

    public ScenePipelines(VulkanDevice device, VulkanAtlas atlas, VkFormat format, VkImageLayout finalLayout)
    {
        _device = device;
        Format = format;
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

        RenderPass = CreateRenderPass(format, finalLayout);
        Quad = Create(Spirv.QuadVert, Spirv.QuadFrag);
        Shadow = Create(Spirv.ShadowVert, Spirv.ShadowFrag);
        Underline = Create(Spirv.UnderlineVert, Spirv.UnderlineFrag);
        MonoSprite = Create(Spirv.MonoSpriteVert, Spirv.MonoSpriteFrag);
        PolySprite = Create(Spirv.PolySpriteVert, Spirv.PolySpriteFrag);
        Path = Create(Spirv.PathVert, Spirv.PathFrag);
        // Subpixel text blends each channel with its own coverage (GPUI's subpixel_sprites pipeline: SRC1 and
        // ONE_MINUS_SRC1 for color, alpha left as is), which needs dualSrcBlend.
        if (device.SupportsDualSourceBlending)
        {
            SubpixelSprite = Create(Spirv.MonoSpriteVert, Spirv.SubpixelSpriteFrag, subpixel: true);
        }
    }

    public VkFormat Format { get; }

    public VkDescriptorSetLayout InstanceSetLayout { get; }

    public VkPipelineLayout Layout { get; }

    public VkRenderPass RenderPass { get; }

    public VkPipeline Quad { get; }

    public VkPipeline Shadow { get; }

    public VkPipeline Underline { get; }

    public VkPipeline MonoSprite { get; }

    public VkPipeline PolySprite { get; }

    public VkPipeline Path { get; }

    /// <summary>The dual-source-blended subpixel sprite pipeline; null when the device lacks <c>dualSrcBlend</c>.</summary>
    public VkPipeline? SubpixelSprite { get; }

    private VkRenderPass CreateRenderPass(VkFormat format, VkImageLayout finalLayout)
    {
        var attachment = new VkAttachmentDescription
        {
            Format = format,
            Samples = VkConst.SampleCount1,
            LoadOp = VkConst.AttachmentLoadOpClear,
            StoreOp = VkConst.AttachmentStoreOpStore,
            StencilLoadOp = VkConst.AttachmentLoadOpDontCare,
            StencilStoreOp = VkConst.AttachmentStoreOpDontCare,
            InitialLayout = VkImageLayout.Undefined,
            FinalLayout = finalLayout,
        };
        var colorRef = new VkAttachmentReference { Attachment = 0, Layout = VkImageLayout.ColorAttachmentOptimal };
        var subpass = new VkSubpassDescription
        {
            PipelineBindPoint = VkConst.PipelineBindPointGraphics,
            ColorAttachmentCount = 1,
            PColorAttachments = &colorRef,
        };
        VkSubpassDependency* dependencies = stackalloc VkSubpassDependency[2]
        {
            // Earlier transfers (atlas uploads) and the previous use of the image (presentation or
            // readback) happen before this pass writes color.
            new VkSubpassDependency
            {
                SrcSubpass = VkConst.SubpassExternal,
                DstSubpass = 0,
                SrcStageMask = VkPipelineStageFlags.ColorAttachmentOutput | VkPipelineStageFlags.Transfer,
                DstStageMask = VkPipelineStageFlags.ColorAttachmentOutput | VkPipelineStageFlags.VertexShader | VkPipelineStageFlags.FragmentShader,
                SrcAccessMask = VkAccessFlags.TransferWrite,
                DstAccessMask = VkAccessFlags.ColorAttachmentWrite | VkAccessFlags.ColorAttachmentRead | VkAccessFlags.ShaderRead,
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
            AttachmentCount = 1,
            PAttachments = &attachment,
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

    private VkPipeline Create(ReadOnlySpan<byte> vertex, ReadOnlySpan<byte> fragment, bool subpixel = false)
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
            var blendAttachment = new VkPipelineColorBlendAttachmentState
            {
                BlendEnable = 1,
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
                PColorBlendState = &blend,
                PDynamicState = &dynamic,
                Layout = Layout,
                RenderPass = RenderPass,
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
        foreach (VkPipeline p in (ReadOnlySpan<VkPipeline>)[Quad, Shadow, Underline, MonoSprite, PolySprite, Path])
        {
            api.DestroyPipeline(_device.Device, p, null);
        }
        if (SubpixelSprite is { } subpixelSprite)
        {
            api.DestroyPipeline(_device.Device, subpixelSprite, null);
        }
        api.DestroyRenderPass(_device.Device, RenderPass, null);
        api.DestroyPipelineLayout(_device.Device, Layout, null);
        api.DestroyDescriptorSetLayout(_device.Device, InstanceSetLayout, null);
    }
}
