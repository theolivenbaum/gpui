using System.Numerics;
using Gpui.Renderer.Vulkan.Interop;

namespace Gpui.Renderer.Vulkan;

/// <summary>Per-frame-in-flight resources: a command buffer, its fence and the instance buffers it reads.</summary>
internal sealed unsafe class FrameResources : IDisposable
{
    private readonly VulkanDevice _device;

    public FrameResources(VulkanDevice device, VkCommandPool pool, VkDescriptorSet instanceSet)
    {
        _device = device;
        VkDeviceApi api = device.Api;
        var alloc = new VkCommandBufferAllocateInfo
        {
            SType = VkStructureType.CommandBufferAllocateInfo,
            CommandPool = pool,
            Level = VkConst.CommandBufferLevelPrimary,
            CommandBufferCount = 1,
        };
        VkCommandBuffer cmd;
        // SAFETY: stack locals for each call; handles are destroyed in Dispose.
        api.AllocateCommandBuffers(device.Device, &alloc, &cmd).Check("vkAllocateCommandBuffers");
        CommandBuffer = cmd;
        var fenceInfo = new VkFenceCreateInfo { SType = VkStructureType.FenceCreateInfo, Flags = VkConst.FenceCreateSignaled };
        VkFence fence;
        api.CreateFence(device.Device, &fenceInfo, null, &fence).Check("vkCreateFence");
        Fence = fence;
        var semaphoreInfo = new VkSemaphoreCreateInfo { SType = VkStructureType.SemaphoreCreateInfo };
        VkSemaphore acquired;
        api.CreateSemaphore(device.Device, &semaphoreInfo, null, &acquired).Check("vkCreateSemaphore");
        ImageAcquired = acquired;
        InstanceSet = instanceSet;
        const VkBufferUsageFlags storage = VkBufferUsageFlags.StorageBuffer;
        Buffers =
        [
            new GrowableBuffer(device, storage, 64 * GpuQuad.Size),
            new GrowableBuffer(device, storage, 16 * GpuShadow.Size),
            new GrowableBuffer(device, storage, 16 * GpuUnderline.Size),
            new GrowableBuffer(device, storage, 256 * GpuMonoSprite.Size),
            new GrowableBuffer(device, storage, 16 * GpuPolySprite.Size),
            new GrowableBuffer(device, storage, 16 * GpuPath.Size),
            new GrowableBuffer(device, storage, 256 * 16),
            new GrowableBuffer(device, storage, 64 * GpuPathBand.Size),
            new GrowableBuffer(device, storage, 16 * 2 * 16),
            new GrowableBuffer(device, storage, 256),
        ];
        Staging = new GrowableBuffer(device, VkBufferUsageFlags.TransferSrc, 64 * 1024);
        DescriptorsStale = true;
    }

    public VulkanDevice Device => _device;

    public VkCommandBuffer CommandBuffer { get; }

    public VkFence Fence { get; }

    /// <summary>Signaled by vkAcquireNextImageKHR for this frame (swapchain targets only).</summary>
    public VkSemaphore ImageAcquired { get; }

    public VkDescriptorSet InstanceSet { get; }

    /// <summary>Indexed by <see cref="InstanceBinding"/>.</summary>
    public GrowableBuffer[] Buffers { get; }

    public GrowableBuffer Staging { get; }

    public bool DescriptorsStale { get; set; }

    public void Wait()
    {
        VkFence fence = Fence;
        // SAFETY: fence is a live handle on the stack for the call.
        _device.Api.WaitForFences(_device.Device, 1, &fence, 1, ulong.MaxValue).Check("vkWaitForFences");
    }

    public void Dispose()
    {
        foreach (GrowableBuffer buffer in Buffers)
        {
            buffer.Dispose();
        }
        Staging.Dispose();
        // SAFETY: owners wait for the device to go idle first.
        _device.Api.DestroySemaphore(_device.Device, ImageAcquired, null);
        _device.Api.DestroyFence(_device.Device, Fence, null);
    }
}

/// <summary>
/// Records a <see cref="Scene"/> into a command buffer: uploads instances into the frame's
/// persistently mapped buffers, flushes atlas uploads, then draws each batch in paint order with
/// its kind's pipeline. Shared by the offscreen and swapchain targets.
/// </summary>
internal sealed unsafe partial class SceneRenderer : IDisposable
{
    public const int FramesInFlight = 2;

    private readonly VulkanDevice _device;
    private readonly VkCommandPool _pool;
    private readonly VkDescriptorPool _descriptorPool;
    private readonly FrameResources[] _frames = new FrameResources[FramesInFlight];
    private int _frameIndex;
    private readonly PathBinning _binning = new();
    private readonly Gpui.Util.Pooling.PooledList<UInt4> _pathBands = new();
    private readonly Gpui.Util.Pooling.PooledList<Vector4> _gradientStops = new();

    public SceneRenderer(VulkanDevice device, VulkanAtlas atlas, VkFormat format, VkImageLayout finalLayout)
    {
        _device = device;
        Atlas = atlas;
        Pipelines = new ScenePipelines(device, atlas, format, finalLayout);
        VkDeviceApi api = device.Api;
        var poolInfo = new VkCommandPoolCreateInfo
        {
            SType = VkStructureType.CommandPoolCreateInfo,
            Flags = VkConst.CommandPoolCreateResetCommandBuffer,
            QueueFamilyIndex = device.QueueFamily,
        };
        VkCommandPool pool;
        // SAFETY: stack locals for each call; handles are destroyed in Dispose.
        api.CreateCommandPool(device.Device, &poolInfo, null, &pool).Check("vkCreateCommandPool");
        _pool = pool;

        var size = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = FramesInFlight * ScenePipelines.InstanceBindingCount };
        var descriptorPoolInfo = new VkDescriptorPoolCreateInfo
        {
            SType = VkStructureType.DescriptorPoolCreateInfo,
            MaxSets = FramesInFlight,
            PoolSizeCount = 1,
            PPoolSizes = &size,
        };
        VkDescriptorPool descriptorPool;
        api.CreateDescriptorPool(device.Device, &descriptorPoolInfo, null, &descriptorPool).Check("vkCreateDescriptorPool");
        _descriptorPool = descriptorPool;

        VkDescriptorSetLayout* layouts = stackalloc VkDescriptorSetLayout[FramesInFlight];
        for (int i = 0; i < FramesInFlight; i++)
        {
            layouts[i] = Pipelines.InstanceSetLayout;
        }
        var setAlloc = new VkDescriptorSetAllocateInfo
        {
            SType = VkStructureType.DescriptorSetAllocateInfo,
            DescriptorPool = descriptorPool,
            DescriptorSetCount = FramesInFlight,
            PSetLayouts = layouts,
        };
        VkDescriptorSet* sets = stackalloc VkDescriptorSet[FramesInFlight];
        api.AllocateDescriptorSets(device.Device, &setAlloc, sets).Check("vkAllocateDescriptorSets");
        for (int i = 0; i < FramesInFlight; i++)
        {
            _frames[i] = new FrameResources(device, pool, sets[i]);
        }
    }

    public VulkanAtlas Atlas { get; }

    public ScenePipelines Pipelines { get; }

    /// <summary>How many opaque rectangles the last recorded frame drew in its opaque pass (diagnostics and tests).</summary>
    public int OpaqueQuadsDrawn { get; private set; }

    // Opaque rectangles in the scene being recorded (counted while uploading; the pass is skipped without any), and
    // the index of the last one (-1 without any).
    private int _opaqueQuads;
    private int _lastOpaqueQuad = -1;

    /// <summary>
    /// Quad <c>i</c>'s depth is <c>(i + 1) * scale</c> (Rust's <c>quad_depth_scale</c>): a power of two, so every depth
    /// is exact and the same in every shader that computes it.
    /// </summary>
    internal static float DepthScale(int quadCount) => 1f / BitOperations.RoundUpToPowerOf2((uint)Math.Min(quadCount, (1 << 24) - 1) + 1);

    /// <summary>
    /// Whether the opaque pass draws <paramref name="quad"/> (opaque_quad.vert's <c>is_opaque_rectangle</c>, and a
    /// non-empty fully covered pixel rectangle).
    /// </summary>
    internal static bool IsOpaqueRectangle(in GpuQuad quad, uint width, uint height)
    {
        if (quad.Flags.X != 0 || quad.Extra.W != 0 || quad.Color0.W < 1 || quad.CornerRadii != Vector4.Zero || quad.BorderWidths != Vector4.Zero)
        {
            return false;
        }
        float x0 = MathF.Max(MathF.Max(MathF.Ceiling(quad.Bounds.X), MathF.Ceiling(quad.Clip.X)), 0);
        float y0 = MathF.Max(MathF.Max(MathF.Ceiling(quad.Bounds.Y), MathF.Ceiling(quad.Clip.Y)), 0);
        float x1 = MathF.Min(MathF.Min(MathF.Floor(quad.Bounds.X + quad.Bounds.Z), MathF.Floor(quad.Clip.X + quad.Clip.Z)), width);
        float y1 = MathF.Min(MathF.Min(MathF.Floor(quad.Bounds.Y + quad.Bounds.W), MathF.Floor(quad.Clip.Y + quad.Clip.W)), height);
        return x1 > x0 && y1 > y0;
    }

    /// <summary>Whether the panel is BGR (Rust's <c>set_subpixel_layout</c>).</summary>
    public bool SubpixelLayoutIsBgr { get; set; }

    /// <summary>Waits for the next frame's previous submission and returns its resources.</summary>
    public FrameResources BeginFrame()
    {
        FrameResources frame = _frames[_frameIndex];
        _frameIndex = (_frameIndex + 1) % FramesInFlight;
        frame.Wait();
        return frame;
    }
    /// <summary>
    /// Uploads <paramref name="scene"/> and records the whole pass into the frame's command buffer
    /// (begun here, left open so the caller can append readback or presentation barriers).
    /// <paramref name="targetImage"/> is the image behind <paramref name="framebuffer"/>, which port-only backdrop
    /// filters copy from (they are skipped without it; the image needs TRANSFER_SRC usage).
    /// </summary>
    public void Record(FrameResources frame, Scene scene, VkFramebuffer framebuffer, uint width, uint height, uint clearColor, VkImage targetImage = default)
    {
        PlanEffects(scene, width, height);
        Upload(frame, scene, width, height);
        VkDeviceApi api = _device.Api;
        VkCommandBuffer cmd = frame.CommandBuffer;
        // SAFETY: the frame's fence was waited on, so the command buffer is not pending.
        api.ResetCommandBuffer(cmd, 0).Check("vkResetCommandBuffer");
        var begin = new VkCommandBufferBeginInfo { SType = VkStructureType.CommandBufferBeginInfo, Flags = VkConst.CommandBufferUsageOneTimeSubmit };
        api.BeginCommandBuffer(cmd, &begin).Check("vkBeginCommandBuffer");

        Atlas.FlushUploads(cmd, frame.Staging);
        if (_frameHasEffects)
        {
            RecordEffectLayers(frame, width, height);
        }

        // clearColor is premultiplied 0xAARRGGBB, like Framebuffer pixels.
        VkClearValue* clear = stackalloc VkClearValue[2];
        clear[0].Color = new VkClearColorValue
        {
            R = ((clearColor >> 16) & 0xFF) / 255f,
            G = ((clearColor >> 8) & 0xFF) / 255f,
            B = (clearColor & 0xFF) / 255f,
            A = (clearColor >> 24) / 255f,
        };
        // Depth starts at 0: everything is in front of the cleared target (see ScenePipelines).
        clear[1].Depth = 0;
        var passBegin = new VkRenderPassBeginInfo
        {
            SType = VkStructureType.RenderPassBeginInfo,
            // Without opaque rectangles nothing reads or writes depth: don't clear it.
            RenderPass = _opaqueQuads > 0 ? Pipelines.RenderPass : Pipelines.RenderPassWithoutDepth,
            Framebuffer = framebuffer,
            RenderArea = new VkRect2D { Extent = new VkExtent2D { Width = width, Height = height } },
            ClearValueCount = 2,
            PClearValues = clear,
        };
        api.CmdBeginRenderPass(cmd, &passBegin, VkConst.SubpassContentsInline);
        BeginScenePass(cmd, frame, width, height, new VkRect2D { Extent = new VkExtent2D { Width = width, Height = height } });

        // The opaque pass: fully covered pixels of opaque rectangles, front to back, with their depth.
        if (_opaqueQuads > 0)
        {
            api.CmdBindPipeline(cmd, VkConst.PipelineBindPointGraphics, Pipelines.OpaqueQuad);
            api.CmdDraw(cmd, 4, (uint)scene.Quads.Count, 0, 0);
        }
        OpaqueQuadsDrawn = _opaqueQuads;
        var target = new PassTarget(PassTargetKind.Main, framebuffer, targetImage, width, height);
        RecordBatches(frame, 0, target, startBound: _opaqueQuads > 0 ? Pipelines.OpaqueQuad : default);
        api.CmdEndRenderPass(cmd);
    }

    /// <summary>Sets the viewport, scissor, globals and instance set every scene pipeline expects.</summary>
    private void BeginScenePass(VkCommandBuffer cmd, FrameResources frame, uint width, uint height, VkRect2D scissor)
    {
        VkDeviceApi api = _device.Api;
        var viewport = new VkViewport { Width = width, Height = height, MaxDepth = 1 };
        api.CmdSetViewport(cmd, 0, 1, &viewport);
        api.CmdSetScissor(cmd, 0, 1, &scissor);
        // Quads of every scene share the buffer (and so the depth range): the scale covers them all.
        int quadCount = _totalQuads;
        var globals = new GpuGlobals(width, height, SubpixelLayoutIsBgr) { DepthScale = DepthScale(quadCount), QuadCount = (uint)quadCount };
        const VkShaderStageFlags stages = VkShaderStageFlags.Vertex | VkShaderStageFlags.Fragment;
        api.CmdPushConstants(cmd, Pipelines.Layout, stages, 0, (uint)sizeof(GpuGlobals), &globals);
        VkDescriptorSet instanceSet = frame.InstanceSet;
        api.CmdBindDescriptorSets(cmd, VkConst.PipelineBindPointGraphics, Pipelines.Layout, 0, 1, &instanceSet, 0, null);
    }

    private enum PassTargetKind : byte
    {
        /// <summary>The frame's target (the window or the offscreen image).</summary>
        Main,
        /// <summary>Port-only: an effect layer's content image.</summary>
        Content,
    }

    /// <summary>Where a scene's batches are being drawn: what a backdrop filter must end, copy from and resume.</summary>
    private readonly record struct PassTarget(PassTargetKind Kind, VkFramebuffer Framebuffer, VkImage Image, uint Width, uint Height);

    /// <summary>Draws scene <paramref name="sceneIndex"/>'s batches in paint order inside the current render pass.</summary>
    private void RecordBatches(FrameResources frame, int sceneIndex, PassTarget target, VkPipeline startBound = default)
    {
        VkDeviceApi api = _device.Api;
        VkCommandBuffer cmd = frame.CommandBuffer;
        Scene scene = _scenes[sceneIndex];
        SceneOffsets offsets = _offsets[sceneIndex];
        const VkShaderStageFlags stages = VkShaderStageFlags.Vertex | VkShaderStageFlags.Fragment;
        // Only the root scene draws with the opaque pass's depth.
        int lastOpaque = sceneIndex == 0 ? _lastOpaqueQuad : -1;
        float depthScale = DepthScale(_totalQuads);
        VkPipeline bound = startBound;
        int quadCursor = 0;
        float pushedDepth = 0;
        AtlasTextureId? boundTexture = null;
        foreach (PrimitiveBatch batch in scene.Batches())
        {
            // Only an opaque rectangle painted later (index ≥ the quads painted before the batch) can cover a batch.
            int cursor = batch.Kind == PrimitiveKind.Quad ? batch.Start : quadCursor;
            VkPipeline pipeline = (cursor <= lastOpaque ? Pipelines.Occludable : Pipelines.Unoccluded).For(batch.Kind);
            uint first = (uint)batch.Start;
            switch (batch.Kind)
            {
                case PrimitiveKind.MonochromeSprite:
                case PrimitiveKind.SubpixelSprite:
                case PrimitiveKind.PolychromeSprite:
                    // An evicted texture (atlas cleared, device lost) misses: skip its sprites.
                    if (!Atlas.TryGetTexture(batch.TextureId, out VulkanAtlasTexture? texture) || texture!.Image.Layout != VkImageLayout.ShaderReadOnlyOptimal)
                    {
                        continue;
                    }
                    if (boundTexture != batch.TextureId)
                    {
                        VkDescriptorSet set = texture.DescriptorSet;
                        api.CmdBindDescriptorSets(cmd, VkConst.PipelineBindPointGraphics, Pipelines.Layout, 1, 1, &set, 0, null);
                        boundTexture = batch.TextureId;
                    }
                    first += batch.Kind switch
                    {
                        PrimitiveKind.MonochromeSprite => (uint)offsets.Mono,
                        PrimitiveKind.SubpixelSprite => (uint)offsets.Subpixel,
                        _ => (uint)offsets.Poly,
                    };
                    break;
                case PrimitiveKind.Effect:
                {
                    if (!BindEffectResults(cmd))
                    {
                        continue;
                    }
                    boundTexture = null;
                    first += (uint)offsets.Effect;
                    break;
                }
                case PrimitiveKind.Backdrop:
                {
                    // Port-only: each backdrop ends the pass, filters a copy of what's drawn, and resumes.
                    for (int i = batch.Start; i < batch.Start + batch.Count; i++)
                    {
                        if (!RecordBackdrop(frame, sceneIndex, i, target))
                        {
                            continue;
                        }
                        bound = default;
                        pushedDepth = 0;
                        BindEffectResults(cmd);
                        api.CmdBindPipeline(cmd, VkConst.PipelineBindPointGraphics, Pipelines.Unoccluded.PolySprite);
                        bound = Pipelines.Unoccluded.PolySprite;
                        api.CmdDraw(cmd, 4, 1, 0, (uint)(offsets.Backdrop + i));
                    }
                    boundTexture = null;
                    continue;
                }
                case PrimitiveKind.Shadow:
                case PrimitiveKind.Quad:
                case PrimitiveKind.Path:
                case PrimitiveKind.Underline:
                    first += batch.Kind switch
                    {
                        PrimitiveKind.Quad => (uint)offsets.Quad,
                        PrimitiveKind.Shadow => (uint)offsets.Shadow,
                        PrimitiveKind.Path => (uint)offsets.Path,
                        _ => (uint)offsets.Underline,
                    };
                    break;
            }
            if (pipeline != bound)
            {
                api.CmdBindPipeline(cmd, VkConst.PipelineBindPointGraphics, pipeline);
                bound = pipeline;
            }
            if (batch.Kind == PrimitiveKind.Quad)
            {
                // Quads take their depth from their index.
                quadCursor = batch.Start + batch.Count;
            }
            else
            {
                // Above the quads painted before the batch, below (or level with) the next one.
                float depth = (quadCursor + 1) * depthScale;
                if (depth != pushedDepth)
                {
                    api.CmdPushConstants(cmd, Pipelines.Layout, stages, GpuGlobals.DepthOffset, sizeof(float), &depth);
                    pushedDepth = depth;
                }
            }
            api.CmdDraw(cmd, 4, (uint)batch.Count, 0, first);
        }
    }

    /// <summary>Where each scene's instances start in the frame's buffers (scene 0 is the root, then effect layers).</summary>
    private struct SceneOffsets
    {
        public int Quad, Shadow, Underline, Mono, Subpixel, Poly, Effect, Backdrop, Path;
    }

    // The scenes of the frame being recorded: the root, then each effect layer's content (layer i is scene i + 1).
    private readonly List<Scene> _scenes = [];
    private SceneOffsets[] _offsets = new SceneOffsets[1];
    private int _totalQuads;
    private readonly Gpui.Util.Pooling.PooledList<int> _maskScenes = new();

    private void Upload(FrameResources frame, Scene root, uint viewportWidth, uint viewportHeight)
    {
        _scenes.Clear();
        _scenes.Add(root);
        // Indexed: enumerating the IReadOnlyList would box its enumerator every frame.
        for (int layerIndex = 0; layerIndex < root.EffectLayers.Count; layerIndex++)
        {
            EffectLayer layer = root.EffectLayers[layerIndex];
            _scenes.Add(layer.Content);
        }
        // Port-only masks follow the contents (scene _maskScenes[i] for layer i, -1 without one).
        _maskScenes.Clear();
        // Indexed: enumerating the IReadOnlyList would box its enumerator every frame.
        for (int layerIndex = 0; layerIndex < root.EffectLayers.Count; layerIndex++)
        {
            EffectLayer layer = root.EffectLayers[layerIndex];
            _maskScenes.Add(layer.HasMask ? _scenes.Count : -1);
            if (layer.HasMask)
            {
                _scenes.Add(layer.Mask!);
            }
        }
        if (_offsets.Length < _scenes.Count)
        {
            _offsets = new SceneOffsets[Math.Max(_scenes.Count, _offsets.Length * 2)];
        }
        int quads = 0, shadows = 0, underlines = 0, mono = 0, poly = 0, paths = 0;
        for (int s = 0; s < _scenes.Count; s++)
        {
            Scene scene = _scenes[s];
            ref SceneOffsets o = ref _offsets[s];
            o.Quad = quads;
            o.Shadow = shadows;
            o.Underline = underlines;
            o.Mono = mono;
            o.Subpixel = mono + scene.MonochromeSprites.Count;
            o.Poly = poly;
            o.Effect = poly + scene.PolychromeSprites.Count;
            o.Backdrop = o.Effect + scene.Effects.Count;
            o.Path = paths;
            quads += scene.Quads.Count;
            shadows += scene.Shadows.Count;
            underlines += scene.Underlines.Count;
            mono += scene.MonochromeSprites.Count + scene.SubpixelSprites.Count;
            poly += scene.PolychromeSprites.Count + scene.Effects.Count + scene.Backdrops.Count;
            paths += scene.Paths.Count;
        }

        _totalQuads = quads;
        GrowableBuffer[] buffers = frame.Buffers;
        // Paths: edges (x0, y0, x1, y1) binned into row bands, closing every contour.
        _binning.Clear();
        _pathBands.Clear();
        _pathBands.EnsureCapacity(paths);
        foreach (Scene scene in _scenes)
        {
            ReadOnlySpan<Vector2> allVertices = scene.PathVertices.AsReadOnlySpan();
            ReadOnlySpan<int> allContours = scene.PathContourEnds.AsReadOnlySpan();
            foreach (ref readonly PaintedPath path in scene.Paths.AsReadOnlySpan())
            {
                (int row0, int rowCount) = PathBinning.Rows(path.Bounds, path.ContentMask, viewportHeight);
                (int firstBand, int bandCount, int bandHeight) = _binning.Bin(allVertices.Slice(path.VertexStart, path.VertexCount), allContours.Slice(path.ContourStart, path.ContourCount), row0, rowCount);
                _pathBands.Add(new((uint)firstBand, (uint)bandCount, (uint)row0, (uint)bandHeight));
            }
        }

        bool replaced = false;
        replaced |= buffers[(int)InstanceBinding.Quads].Ensure((ulong)quads * GpuQuad.Size);
        replaced |= buffers[(int)InstanceBinding.Shadows].Ensure((ulong)shadows * GpuShadow.Size);
        replaced |= buffers[(int)InstanceBinding.Underlines].Ensure((ulong)underlines * GpuUnderline.Size);
        replaced |= buffers[(int)InstanceBinding.MonoSprites].Ensure((ulong)mono * GpuMonoSprite.Size);
        replaced |= buffers[(int)InstanceBinding.PolySprites].Ensure((ulong)poly * GpuPolySprite.Size);
        replaced |= buffers[(int)InstanceBinding.Paths].Ensure((ulong)paths * GpuPath.Size);
        replaced |= buffers[(int)InstanceBinding.PathEdges].Ensure((ulong)_binning.Edges.Count * 16);
        replaced |= buffers[(int)InstanceBinding.PathBands].Ensure((ulong)_binning.Bands.Count * GpuPathBand.Size);
        replaced |= buffers[(int)InstanceBinding.FilterParams].Ensure((ulong)_filterParams.Count * sizeof(float));
        // Port-only gradient stop tables: two vectors per stop, collected while the quads and paths convert.
        int stopCount = 0;
        foreach (Scene scene in _scenes)
        {
            foreach (ref readonly Quad q in scene.Quads.AsReadOnlySpan())
            {
                stopCount += GpuConvert.GradientStopCount(q.Background);
            }
            foreach (ref readonly PaintedPath p in scene.Paths.AsReadOnlySpan())
            {
                stopCount += GpuConvert.GradientStopCount(p.Color);
            }
            // Port-only sprite fills (text with background-clip: text): one record per run of sprites sharing a fill.
            SpriteFill? lastFill = null;
            foreach (ref readonly MonochromeSprite m in scene.MonochromeSprites.AsReadOnlySpan())
            {
                if (scene.SpriteFillOf(m.Fill) is { } fill && !ReferenceEquals(fill, lastFill))
                {
                    stopCount += GpuConvert.SpriteFillVectors(fill) / 2;
                    lastFill = fill;
                }
            }
        }
        _gradientStops.Clear();
        _gradientStops.EnsureCapacity(stopCount * 2);
        replaced |= buffers[(int)InstanceBinding.GradientStops].Ensure((ulong)stopCount * 2 * 16);
        if (replaced || frame.DescriptorsStale)
        {
            frame.DescriptorsStale = false;
            WriteDescriptors(frame);
        }

        Span<GpuQuad> gpuQuads = buffers[(int)InstanceBinding.Quads].Current.AsSpan<GpuQuad>(quads);
        Span<GpuShadow> gpuShadows = buffers[(int)InstanceBinding.Shadows].Current.AsSpan<GpuShadow>(shadows);
        Span<GpuUnderline> gpuUnderlines = buffers[(int)InstanceBinding.Underlines].Current.AsSpan<GpuUnderline>(underlines);
        Span<GpuMonoSprite> gpuMono = buffers[(int)InstanceBinding.MonoSprites].Current.AsSpan<GpuMonoSprite>(mono);
        Span<GpuPolySprite> gpuPoly = buffers[(int)InstanceBinding.PolySprites].Current.AsSpan<GpuPolySprite>(poly);
        Span<GpuPath> gpuPaths = buffers[(int)InstanceBinding.Paths].Current.AsSpan<GpuPath>(paths);
        int opaque = 0, lastOpaque = -1;
        for (int s = 0; s < _scenes.Count; s++)
        {
            Scene scene = _scenes[s];
            SceneOffsets o = _offsets[s];
            ReadOnlySpan<Quad> sceneQuads = scene.Quads.AsReadOnlySpan();
            for (int i = 0; i < sceneQuads.Length; i++)
            {
                // Converted on the stack: the instance buffer may be write-combined, too slow to read back.
                GpuQuad quad = default;
                GpuConvert.Write(sceneQuads[i], ref quad, _gradientStops);
                // Only the root scene has an opaque pass, and none when effects reorder what's drawn.
                if (s == 0 && !_frameHasEffects && IsOpaqueRectangle(quad, viewportWidth, viewportHeight))
                {
                    opaque++;
                    lastOpaque = i;
                }
                gpuQuads[o.Quad + i] = quad;
            }
            ReadOnlySpan<Shadow> sceneShadows = scene.Shadows.AsReadOnlySpan();
            for (int i = 0; i < sceneShadows.Length; i++)
            {
                GpuConvert.Write(sceneShadows[i], ref gpuShadows[o.Shadow + i]);
            }
            ReadOnlySpan<Underline> sceneUnderlines = scene.Underlines.AsReadOnlySpan();
            for (int i = 0; i < sceneUnderlines.Length; i++)
            {
                GpuConvert.Write(sceneUnderlines[i], ref gpuUnderlines[o.Underline + i]);
            }
            ReadOnlySpan<MonochromeSprite> sceneMono = scene.MonochromeSprites.AsReadOnlySpan();
            SpriteFill? writtenFill = null;
            float fillRecord = 0;
            for (int i = 0; i < sceneMono.Length; i++)
            {
                ref readonly MonochromeSprite m = ref sceneMono[i];
                ref GpuMonoSprite g = ref gpuMono[o.Mono + i];
                GpuConvert.Write(m.Bounds, m.ContentMask, m.Color, m.Tile, m.Transformation, ref g);
                if (scene.SpriteFillOf(m.Fill) is { } fill)
                {
                    if (!ReferenceEquals(fill, writtenFill))
                    {
                        fillRecord = GpuConvert.AppendSpriteFill(fill, _gradientStops);
                        writtenFill = fill;
                    }
                    g.Translation.W = fillRecord;
                }
            }
            // Subpixel sprites follow the monochrome ones in the same buffer and draw with the same
            // pipeline: like the software renderer, coverage is grayscale until LCD AA lands.
            ReadOnlySpan<SubpixelSprite> sceneSubpixel = scene.SubpixelSprites.AsReadOnlySpan();
            for (int i = 0; i < sceneSubpixel.Length; i++)
            {
                ref readonly SubpixelSprite m = ref sceneSubpixel[i];
                GpuConvert.Write(m.Bounds, m.ContentMask, m.Color, m.Tile, m.Transformation, ref gpuMono[o.Subpixel + i]);
            }
            ReadOnlySpan<PolychromeSprite> scenePoly = scene.PolychromeSprites.AsReadOnlySpan();
            for (int i = 0; i < scenePoly.Length; i++)
            {
                GpuConvert.Write(scenePoly[i], ref gpuPoly[o.Poly + i]);
            }
            WriteEffectSprites(s, gpuPoly);
            ReadOnlySpan<PaintedPath> scenePaths = scene.Paths.AsReadOnlySpan();
            for (int p = 0; p < scenePaths.Length; p++)
            {
                GpuConvert.Write(scenePaths[p], _pathBands[o.Path + p], ref gpuPaths[o.Path + p], _gradientStops);
            }
        }
        _opaqueQuads = opaque;
        _lastOpaqueQuad = lastOpaque;
        _gradientStops.AsReadOnlySpan().CopyTo(buffers[(int)InstanceBinding.GradientStops].Current.AsSpan<Vector4>(_gradientStops.Count));
        _filterParams.AsReadOnlySpan().CopyTo(buffers[(int)InstanceBinding.FilterParams].Current.AsSpan<float>(_filterParams.Count));
        _binning.Edges.AsReadOnlySpan().CopyTo(buffers[(int)InstanceBinding.PathEdges].Current.AsSpan<Vector4>(_binning.Edges.Count));
        _binning.Bands.AsReadOnlySpan().CopyTo(buffers[(int)InstanceBinding.PathBands].Current.AsSpan<GpuPathBand>(_binning.Bands.Count));
    }

    /// <summary>Ends the command buffer and submits it with the frame's fence.</summary>
    public void Submit(FrameResources frame, VkSemaphore wait, VkPipelineStageFlags waitStage, VkSemaphore signal)
    {
        VkDeviceApi api = _device.Api;
        VkCommandBuffer cmd = frame.CommandBuffer;
        api.EndCommandBuffer(cmd).Check("vkEndCommandBuffer");
        VkFence fence = frame.Fence;
        // SAFETY: the fence is signaled (waited in BeginFrame) and not in use by another submission.
        api.ResetFences(_device.Device, 1, &fence).Check("vkResetFences");
        var info = new VkSubmitInfo
        {
            SType = VkStructureType.SubmitInfo,
            WaitSemaphoreCount = wait.IsNull ? 0u : 1u,
            PWaitSemaphores = &wait,
            PWaitDstStageMask = &waitStage,
            CommandBufferCount = 1,
            PCommandBuffers = &cmd,
            SignalSemaphoreCount = signal.IsNull ? 0u : 1u,
            PSignalSemaphores = &signal,
        };
        _device.Submit(info, fence);
    }

    private static void WriteDescriptors(FrameResources frame)
    {
        VulkanDevice device = frame.Device;
        VkDescriptorBufferInfo* infos = stackalloc VkDescriptorBufferInfo[ScenePipelines.InstanceBindingCount];
        VkWriteDescriptorSet* writes = stackalloc VkWriteDescriptorSet[ScenePipelines.InstanceBindingCount];
        for (int i = 0; i < ScenePipelines.InstanceBindingCount; i++)
        {
            infos[i] = new VkDescriptorBufferInfo { Buffer = frame.Buffers[i].Current.Buffer, Offset = 0, Range = VkConst.WholeSize };
            writes[i] = new VkWriteDescriptorSet
            {
                SType = VkStructureType.WriteDescriptorSet,
                DstSet = frame.InstanceSet,
                DstBinding = (uint)i,
                DescriptorCount = 1,
                DescriptorType = VkDescriptorType.StorageBuffer,
                PBufferInfo = &infos[i],
            };
        }
        // SAFETY: the frame's fence was waited on, so no pending command buffer uses the set.
        device.Api.UpdateDescriptorSets(device.Device, ScenePipelines.InstanceBindingCount, writes, 0, null);
    }

    public void WaitIdle()
    {
        foreach (FrameResources frame in _frames)
        {
            frame.Wait();
        }
    }

    public void Dispose()
    {
        _device.WaitIdle();
        _effects?.Dispose();
        foreach (FrameResources frame in _frames)
        {
            frame.Dispose();
        }
        // SAFETY: device idle; command buffers and sets are freed with their pools.
        _device.Api.DestroyCommandPool(_device.Device, _pool, null);
        _device.Api.DestroyDescriptorPool(_device.Device, _descriptorPool, null);
        Pipelines.Dispose();
    }
}
