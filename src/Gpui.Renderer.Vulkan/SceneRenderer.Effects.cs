using System.Numerics;
using System.Runtime.InteropServices;
using Gpui.Renderer.Vulkan.Interop;
using Gpui.Renderer.Vulkan.Shaders;

namespace Gpui.Renderer.Vulkan;

/// <summary>Push constants of the filter passes (80 bytes, matching <c>FilterPush</c> in filter_common.glsl).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuFilterPush
{
    public Vector4 DstRect;
    public Vector2 DstSize;
    public int SrcDeltaX, SrcDeltaY;
    public int SrcX0, SrcY0, SrcX1, SrcY1;
    public uint Param0, Param1, Param2, Param3;
    public Vector4 Color;
}

// Port-only: CSS filter (effect layers drawn offscreen) and backdrop-filter. The software renderer is the reference:
// the filter passes do its arithmetic (Filters.cs) on 8-bit images.
internal sealed unsafe partial class SceneRenderer
{
    /// <summary>Where an effect layer's or backdrop's filtered pixels are: the viewport rectangle and its copy in the results image.</summary>
    private readonly record struct EffectSlot(int X, int Y, int Width, int Height, int ResultX, int ResultY, int ParamOffset)
    {
        public bool IsEmpty => Width <= 0 || Height <= 0;
    }

    private bool _frameHasEffects;
    private readonly Gpui.Util.Pooling.PooledList<float> _filterParams = new();
    private readonly Gpui.Util.Pooling.PooledList<EffectSlot> _layerSlots = new();
    // Backdrop slots of every scene, scene s's from _backdropStarts[s].
    private readonly Gpui.Util.Pooling.PooledList<EffectSlot> _backdropSlots = new();
    private readonly Gpui.Util.Pooling.PooledList<int> _backdropStarts = new();
    private EffectResources? _effects;

    /// <summary>Lays out the frame's effect results and filter parameters (before uploading, which writes their sprites).</summary>
    private void PlanEffects(Scene root, uint width, uint height)
    {
        _filterParams.Clear();
        _layerSlots.Clear();
        _backdropSlots.Clear();
        _backdropStarts.Clear();
        bool any = root.EffectLayers.Count > 0 || root.Backdrops.Count > 0;
        _frameHasEffects = any;
        if (!any)
        {
            return;
        }
        _effects ??= new EffectResources(this);
        _effects.EnsureSize(width, height);
        int shelfX = 0, shelfY = 0, shelfHeight = 0;
        EffectSlot Allocate(Bounds<ScaledPixels> bounds, ElementFilter? filter, float scale)
        {
            int x0 = Math.Max(0, (int)MathF.Floor(bounds.Left.Value)), y0 = Math.Max(0, (int)MathF.Floor(bounds.Top.Value));
            int x1 = Math.Min((int)width, (int)MathF.Ceiling(bounds.Right.Value)), y1 = Math.Min((int)height, (int)MathF.Ceiling(bounds.Bottom.Value));
            if (x1 <= x0 || y1 <= y0)
            {
                return default;
            }
            int w = x1 - x0, h = y1 - y0;
            if (shelfX + w > width)
            {
                shelfY += shelfHeight;
                shelfX = 0;
                shelfHeight = 0;
            }
            var slot = new EffectSlot(x0, y0, w, h, shelfX, shelfY, _filterParams.Count);
            shelfX += w;
            shelfHeight = Math.Max(shelfHeight, h);
            if (filter is not null)
            {
                AppendFilterParams(filter, scale);
            }
            return slot;
        }
        // Indexed: enumerating the IReadOnlyList would box its enumerator every frame.
        for (int layerIndex = 0; layerIndex < root.EffectLayers.Count; layerIndex++)
        {
            EffectLayer layer = root.EffectLayers[layerIndex];
            _layerSlots.Add(layer.Bounds.IsEmpty ? default : Allocate(layer.Bounds, layer.Filter, layer.Scale));
        }
        for (int s = 0; s <= root.EffectLayers.Count; s++)
        {
            Scene scene = s == 0 ? root : root.EffectLayers[s - 1].Content;
            _backdropStarts.Add(_backdropSlots.Count);
            foreach (ref readonly BackdropFilter backdrop in scene.Backdrops.AsReadOnlySpan())
            {
                _backdropSlots.Add(Allocate(backdrop.Bounds, backdrop.Filter, backdrop.Scale));
                _frameHasEffects = true;
            }
        }
        _effects.EnsureResultHeight((uint)(shelfY + shelfHeight));
    }

    /// <summary>The Gaussian weights and color matrices of <paramref name="filter"/>'s passes, in the order <see cref="RunFilters"/> reads them.</summary>
    private void AppendFilterParams(ElementFilter filter, float scale)
    {
        ReadOnlySpan<FilterFunction> functions = filter.Functions;
        for (int i = 0; i < functions.Length;)
        {
            FilterFunction f = functions[i];
            if (f.IsColorMatrix)
            {
                int end = i;
                while (end < functions.Length && functions[end].IsColorMatrix)
                {
                    end++;
                }
                for (int k = i; k < end; k++)
                {
                    _filterParams.AddRange(filter.ColorMatrix(k));
                }
                i = end;
                continue;
            }
            int radius = ElementFilter.BlurExtent(f.Amount * scale);
            if (radius > 0)
            {
                int start = _filterParams.Count;
                for (int k = 0; k < (2 * radius) + 1; k++)
                {
                    _filterParams.Add(0);
                }
                ElementFilter.GaussianWeights(f.Amount * scale, _filterParams.AsSpan(start, (2 * radius) + 1));
            }
            i++;
        }
    }

    /// <summary>Writes scene <paramref name="sceneIndex"/>'s effect and backdrop composites as image sprites over the results image.</summary>
    private void WriteEffectSprites(int sceneIndex, Span<GpuPolySprite> gpuPoly)
    {
        Scene scene = _scenes[sceneIndex];
        SceneOffsets o = _offsets[sceneIndex];
        ReadOnlySpan<EffectComposite> effects = scene.Effects.AsReadOnlySpan();
        for (int i = 0; i < effects.Length; i++)
        {
            EffectSlot slot = (uint)effects[i].Layer < (uint)_layerSlots.Count ? _layerSlots[effects[i].Layer] : default;
            gpuPoly[o.Effect + i] = SlotSprite(slot, effects[i].ContentMask, default);
        }
        ReadOnlySpan<BackdropFilter> backdrops = scene.Backdrops.AsReadOnlySpan();
        for (int i = 0; i < backdrops.Length; i++)
        {
            int index = sceneIndex < _backdropStarts.Count ? _backdropStarts[sceneIndex] + i : -1;
            EffectSlot slot = index >= 0 && index < _backdropSlots.Count ? _backdropSlots[index] : default;
            gpuPoly[o.Backdrop + i] = SlotSprite(slot, backdrops[i].ContentMask, backdrops[i].CornerRadii);
        }
    }

    private static GpuPolySprite SlotSprite(EffectSlot slot, in ContentMask<ScaledPixels> mask, Corners<ScaledPixels> radii) => slot.IsEmpty
        ? default
        : new GpuPolySprite
        {
            Bounds = new(slot.X, slot.Y, slot.Width, slot.Height),
            Clip = GpuConvert.Rect(mask.Bounds),
            Tile = new(slot.ResultX, slot.ResultY, slot.Width, slot.Height),
            Radii = GpuConvert.Radii(radii),
            Params = new(1, 0, radii != default ? 1 : 0, 0),
        };

    /// <summary>Binds the results image as set 1 of the scene pipelines (false without effect resources).</summary>
    private bool BindEffectResults(VkCommandBuffer cmd)
    {
        if (_effects is null)
        {
            return false;
        }
        VkDescriptorSet set = _effects.ResultSet;
        _device.Api.CmdBindDescriptorSets(cmd, VkConst.PipelineBindPointGraphics, Pipelines.Layout, 1, 1, &set, 0, null);
        return true;
    }

    /// <summary>Draws, filters and stores every effect layer, innermost (last) first.</summary>
    private void RecordEffectLayers(FrameResources frame, uint width, uint height)
    {
        EffectResources fx = _effects!;
        VkCommandBuffer cmd = frame.CommandBuffer;
        fx.InitializeLayouts(cmd);
        VkDeviceApi api = _device.Api;
        Scene root = _scenes[0];
        for (int i = root.EffectLayers.Count - 1; i >= 0; i--)
        {
            EffectSlot slot = _layerSlots[i];
            if (slot.IsEmpty)
            {
                continue;
            }
            var rect = new VkRect2D { Offset = new VkOffset2D { X = slot.X, Y = slot.Y }, Extent = new VkExtent2D { Width = (uint)slot.Width, Height = (uint)slot.Height } };
            BeginContentPass(cmd, rect);
            var clearAttachment = new VkClearAttachment { AspectMask = VkConst.ImageAspectColor, ColorAttachment = 0 };
            var clearRect = new VkClearRect { Rect = rect, LayerCount = 1 };
            api.CmdClearAttachments(cmd, 1, &clearAttachment, 1, &clearRect);
            BeginScenePass(cmd, frame, width, height, rect);
            RecordBatches(frame, i + 1, new PassTarget(PassTargetKind.Content, fx.ContentFramebuffer, fx.Content.Image, width, height));
            api.CmdEndRenderPass(cmd);
            FullBarrier(cmd);
            // Filter a copy (the content image may be drawn into again by an outer layer).
            FilterPass(frame, fx.Pipelines.Copy, 0, slot, slot.X, slot.Y, fx.ContentSet, default, default, default);
            int result = RunFilters(frame, slot, root.EffectLayers[i].Filter, root.EffectLayers[i].Scale, mirror: false);
            if (_maskScenes[i] >= 0)
            {
                // Port-only CSS mask-image: draw the mask into the (now free) content image and multiply by its alpha.
                BeginContentPass(cmd, rect);
                api.CmdClearAttachments(cmd, 1, &clearAttachment, 1, &clearRect);
                BeginScenePass(cmd, frame, width, height, rect);
                RecordBatches(frame, _maskScenes[i], new PassTarget(PassTargetKind.Content, fx.ContentFramebuffer, fx.Content.Image, width, height));
                api.CmdEndRenderPass(cmd);
                FullBarrier(cmd);
                int masked = (result + 1) % 3;
                FilterPass(frame, fx.Pipelines.Mask, masked, slot, slot.X, slot.Y, fx.ScratchSets[result], fx.ContentSet, default, default);
                result = masked;
            }
            StoreResult(frame, slot, result);
        }
    }

    /// <summary>Orders every earlier color, sampling and copy access before every later one (around scene passes on effect images).</summary>
    private void FullBarrier(VkCommandBuffer cmd)
    {
        var barrier = new VkMemoryBarrier
        {
            SType = VkStructureType.MemoryBarrier,
            SrcAccessMask = VkAccessFlags.ColorAttachmentWrite | VkAccessFlags.TransferWrite,
            DstAccessMask = VkAccessFlags.ColorAttachmentRead | VkAccessFlags.ColorAttachmentWrite | VkAccessFlags.ShaderRead | VkAccessFlags.TransferRead | VkAccessFlags.TransferWrite,
        };
        const VkPipelineStageFlags stages = VkPipelineStageFlags.ColorAttachmentOutput | VkPipelineStageFlags.FragmentShader | VkPipelineStageFlags.Transfer;
        // SAFETY: a stack local; cmd is recording outside a render pass.
        _device.Api.CmdPipelineBarrier(cmd, stages, stages, 0, 1, &barrier, 0, null, 0, null);
    }

    private void BeginContentPass(VkCommandBuffer cmd, VkRect2D area)
    {
        EffectResources fx = _effects!;
        FullBarrier(cmd);
        var begin = new VkRenderPassBeginInfo
        {
            SType = VkStructureType.RenderPassBeginInfo,
            RenderPass = fx.ContentPass,
            Framebuffer = fx.ContentFramebuffer,
            RenderArea = area,
        };
        _device.Api.CmdBeginRenderPass(cmd, &begin, VkConst.SubpassContentsInline);
    }

    /// <summary>
    /// Port-only backdrop filter <paramref name="index"/> of scene <paramref name="sceneIndex"/>: ends the current pass,
    /// copies what's drawn under it, filters the copy into the results image and resumes the pass (the caller then draws
    /// the result). False when it can't run (off screen, or a target that can't be copied).
    /// </summary>
    private bool RecordBackdrop(FrameResources frame, int sceneIndex, int index, PassTarget target)
    {
        if (sceneIndex >= _backdropStarts.Count)
        {
            return false;
        }
        EffectSlot slot = _backdropSlots[_backdropStarts[sceneIndex] + index];
        if (slot.IsEmpty || _effects is not { } fx || target.Image.IsNull)
        {
            return false;
        }
        VkDeviceApi api = _device.Api;
        VkCommandBuffer cmd = frame.CommandBuffer;
        api.CmdEndRenderPass(cmd);
        FullBarrier(cmd);
        VkImageLayout targetLayout = target.Kind == PassTargetKind.Main ? Pipelines.FinalLayout : VkImageLayout.ShaderReadOnlyOptimal;
        if (targetLayout != VkImageLayout.TransferSrcOptimal)
        {
            Barriers.Image(_device, cmd, target.Image, targetLayout, VkImageLayout.TransferSrcOptimal, VkAccessFlags.ColorAttachmentWrite | VkAccessFlags.ShaderRead,
                VkAccessFlags.TransferRead, VkPipelineStageFlags.ColorAttachmentOutput | VkPipelineStageFlags.FragmentShader, VkPipelineStageFlags.Transfer);
        }
        else
        {
            Barriers.Image(_device, cmd, target.Image, targetLayout, targetLayout, VkAccessFlags.ColorAttachmentWrite, VkAccessFlags.TransferRead,
                VkPipelineStageFlags.ColorAttachmentOutput, VkPipelineStageFlags.Transfer);
        }
        GpuImage scratch = fx.Scratch[0];
        Barriers.Image(_device, cmd, scratch.Image, VkImageLayout.ShaderReadOnlyOptimal, VkImageLayout.TransferDstOptimal, VkAccessFlags.ShaderRead | VkAccessFlags.ColorAttachmentWrite,
            VkAccessFlags.TransferWrite, VkPipelineStageFlags.FragmentShader | VkPipelineStageFlags.ColorAttachmentOutput, VkPipelineStageFlags.Transfer);
        var region = new VkImageCopy
        {
            SrcSubresource = VkImageSubresourceLayers.Color,
            SrcOffset = new VkOffset3D { X = slot.X, Y = slot.Y },
            DstSubresource = VkImageSubresourceLayers.Color,
            DstOffset = new VkOffset3D { X = slot.X, Y = slot.Y },
            Extent = new VkExtent3D { Width = (uint)slot.Width, Height = (uint)slot.Height, Depth = 1 },
        };
        // SAFETY: both images are in the layouts named, the region is inside both.
        api.CmdCopyImage(cmd, target.Image, VkImageLayout.TransferSrcOptimal, scratch.Image, VkImageLayout.TransferDstOptimal, 1, &region);
        Barriers.Image(_device, cmd, scratch.Image, VkImageLayout.TransferDstOptimal, VkImageLayout.ShaderReadOnlyOptimal, VkAccessFlags.TransferWrite,
            VkAccessFlags.ShaderRead | VkAccessFlags.ColorAttachmentWrite, VkPipelineStageFlags.Transfer, VkPipelineStageFlags.FragmentShader | VkPipelineStageFlags.ColorAttachmentOutput);
        Scene scene = _scenes[sceneIndex];
        BackdropFilter backdrop = scene.Backdrops[index];
        int result = RunFilters(frame, slot, backdrop.Filter, backdrop.Scale, mirror: true);
        StoreResult(frame, slot, result);

        var full = new VkRect2D { Extent = new VkExtent2D { Width = target.Width, Height = target.Height } };
        if (target.Kind == PassTargetKind.Main)
        {
            FullBarrier(cmd);
            var begin = new VkRenderPassBeginInfo
            {
                SType = VkStructureType.RenderPassBeginInfo,
                RenderPass = fx.ResumePass,
                Framebuffer = target.Framebuffer,
                RenderArea = full,
            };
            api.CmdBeginRenderPass(cmd, &begin, VkConst.SubpassContentsInline);
        }
        else
        {
            Barriers.Image(_device, cmd, target.Image, VkImageLayout.TransferSrcOptimal, VkImageLayout.ShaderReadOnlyOptimal, VkAccessFlags.TransferRead,
                VkAccessFlags.ColorAttachmentRead | VkAccessFlags.ColorAttachmentWrite, VkPipelineStageFlags.Transfer, VkPipelineStageFlags.ColorAttachmentOutput);
            BeginContentPass(cmd, full);
        }
        BeginScenePass(cmd, frame, target.Width, target.Height, full);
        return true;
    }

    /// <summary>
    /// Runs <paramref name="filter"/>'s passes over scratch image 0's <paramref name="slot"/> rectangle (the passes ping-pong
    /// between the three scratch images) and returns the scratch image holding the result.
    /// </summary>
    private int RunFilters(FrameResources frame, EffectSlot slot, ElementFilter? filter, float scale, bool mirror)
    {
        if (filter is null)
        {
            return 0;
        }
        EffectResources fx = _effects!;
        int current = 0;
        uint param = (uint)slot.ParamOffset;
        ReadOnlySpan<FilterFunction> functions = filter.Functions;
        for (int i = 0; i < functions.Length;)
        {
            FilterFunction f = functions[i];
            int other = (current + 1) % 3, third = (current + 2) % 3;
            if (f.IsColorMatrix)
            {
                int end = i;
                while (end < functions.Length && functions[end].IsColorMatrix)
                {
                    end++;
                }
                // Eight matrices per pass, rounded to 8 bits between passes like Filters.ColorMatrices.
                for (int k = i; k < end; k += 8)
                {
                    uint count = (uint)Math.Min(8, end - k);
                    FilterPass(frame, fx.Pipelines.Matrix, other, slot, slot.X, slot.Y, fx.ScratchSets[current], default, new(param, count, 0, 0), default);
                    param += count * 20;
                    (current, other) = (other, current);
                }
                i = end;
                continue;
            }
            int radius = ElementFilter.BlurExtent(f.Amount * scale);
            if (f.Kind == FilterFunctionKind.Blur)
            {
                if (radius > 0)
                {
                    uint edge = mirror ? 2u : 0u;
                    FilterPass(frame, fx.Pipelines.Blur, other, slot, slot.X, slot.Y, fx.ScratchSets[current], default, new(param, (uint)radius, 1 | edge, 0), default);
                    FilterPass(frame, fx.Pipelines.Blur, current, slot, slot.X, slot.Y, fx.ScratchSets[other], default, new(param, (uint)radius, edge, 0), default);
                    param += (uint)((2 * radius) + 1);
                }
            }
            else
            {
                // Drop shadow: the colored, offset alpha into `other`, blurred through `third`, then the image over it.
                (int dx, int dy) = f.DeviceShadowOffset(scale);
                Rgba c = f.Color.ToRgba();
                FilterPass(frame, fx.Pipelines.Shadow, other, slot, slot.X - dx, slot.Y - dy, fx.ScratchSets[current], default, default, new(c.R, c.G, c.B, c.A));
                if (radius > 0)
                {
                    FilterPass(frame, fx.Pipelines.Blur, third, slot, slot.X, slot.Y, fx.ScratchSets[other], default, new(param, (uint)radius, 1, 0), default);
                    FilterPass(frame, fx.Pipelines.Blur, other, slot, slot.X, slot.Y, fx.ScratchSets[third], default, new(param, (uint)radius, 0, 0), default);
                    param += (uint)((2 * radius) + 1);
                }
                FilterPass(frame, fx.Pipelines.Over, third, slot, slot.X, slot.Y, fx.ScratchSets[current], fx.ScratchSets[other], default, default);
                current = third;
            }
            i++;
        }
        return current;
    }

    /// <summary>Copies scratch image <paramref name="scratch"/>'s slot rectangle into the slot's place in the results image.</summary>
    private void StoreResult(FrameResources frame, EffectSlot slot, int scratch) =>
        FilterPass(frame, _effects!.Pipelines.Copy, -1, slot, slot.X, slot.Y, _effects.ScratchSets[scratch], default, default, default);

    /// <summary>
    /// One filter pass writing <paramref name="slot"/>'s rectangle of scratch image <paramref name="destination"/> (-1: the
    /// slot's place in the results image), reading the source at the destination pixel's viewport position offset so the
    /// slot's origin reads (<paramref name="sourceX"/>, <paramref name="sourceY"/>).
    /// </summary>
    private void FilterPass(FrameResources frame, VkPipeline pipeline, int destination, EffectSlot slot, int sourceX, int sourceY, VkDescriptorSet source,
        VkDescriptorSet below, UInt4 param, Vector4 color)
    {
        EffectResources fx = _effects!;
        VkDeviceApi api = _device.Api;
        VkCommandBuffer cmd = frame.CommandBuffer;
        bool toResults = destination < 0;
        int dx = toResults ? slot.ResultX : slot.X, dy = toResults ? slot.ResultY : slot.Y;
        uint dstWidth = toResults ? fx.Results!.Width : fx.Width, dstHeight = toResults ? fx.Results!.Height : fx.Height;
        var area = new VkRect2D { Offset = new VkOffset2D { X = dx, Y = dy }, Extent = new VkExtent2D { Width = (uint)slot.Width, Height = (uint)slot.Height } };
        var begin = new VkRenderPassBeginInfo
        {
            SType = VkStructureType.RenderPassBeginInfo,
            RenderPass = fx.FilterPass,
            Framebuffer = toResults ? fx.ResultFramebuffer : fx.ScratchFramebuffers[destination],
            RenderArea = area,
        };
        api.CmdBeginRenderPass(cmd, &begin, VkConst.SubpassContentsInline);
        var viewport = new VkViewport { Width = dstWidth, Height = dstHeight, MaxDepth = 1 };
        api.CmdSetViewport(cmd, 0, 1, &viewport);
        api.CmdSetScissor(cmd, 0, 1, &area);
        api.CmdBindPipeline(cmd, VkConst.PipelineBindPointGraphics, pipeline);
        VkDescriptorSet* sets = stackalloc VkDescriptorSet[3] { frame.InstanceSet, source, below.IsNull ? source : below };
        api.CmdBindDescriptorSets(cmd, VkConst.PipelineBindPointGraphics, fx.Pipelines.Layout, 0, 3, sets, 0, null);
        var push = new GpuFilterPush
        {
            DstRect = new(dx, dy, slot.Width, slot.Height),
            DstSize = new(dstWidth, dstHeight),
            SrcDeltaX = sourceX - dx,
            SrcDeltaY = sourceY - dy,
            SrcX0 = slot.X,
            SrcY0 = slot.Y,
            SrcX1 = slot.X + slot.Width,
            SrcY1 = slot.Y + slot.Height,
            Param0 = param.X,
            Param1 = param.Y,
            Param2 = param.Z,
            Param3 = param.W,
            Color = color,
        };
        api.CmdPushConstants(cmd, fx.Pipelines.Layout, VkShaderStageFlags.Vertex | VkShaderStageFlags.Fragment, 0, (uint)sizeof(GpuFilterPush), &push);
        api.CmdDraw(cmd, 4, 1, 0, 0);
        api.CmdEndRenderPass(cmd);
    }

    /// <summary>The filter passes' pipelines and their layout.</summary>
    private sealed record FilterPipelines(VkPipelineLayout Layout, VkPipeline Blur, VkPipeline Matrix, VkPipeline Shadow, VkPipeline Over, VkPipeline Copy, VkPipeline Mask);

    /// <summary>
    /// Port-only offscreen images and passes for effects, created on the first frame that needs them: the content image
    /// effect layers are drawn into (with a depth image, so the scene pipelines' render pass is compatible), three
    /// scratch images the filter passes ping-pong between, and the results image composites sample, all in
    /// SHADER_READ_ONLY between passes.
    /// </summary>
    private sealed class EffectResources : IDisposable
    {
        private const VkImageUsageFlags ImageUsage = VkImageUsageFlags.ColorAttachment | VkImageUsageFlags.Sampled | VkImageUsageFlags.TransferSrc | VkImageUsageFlags.TransferDst;
        private readonly SceneRenderer _owner;
        private readonly VulkanDevice _device;
        private readonly VkDescriptorPool _pool;
        private readonly VkDescriptorSet[] _sets = new VkDescriptorSet[5];
        private bool _layoutsPending;

        public EffectResources(SceneRenderer owner)
        {
            _owner = owner;
            _device = owner._device;
            VkDeviceApi api = _device.Api;
            ScenePipelines scene = owner.Pipelines;
            // Compatible with the main pass (scene pipelines draw in them); FullBarrier orders them against the filter passes.
            ContentPass = scene.CreateRenderPass(scene.Format, VkImageLayout.ShaderReadOnlyOptimal, VkImageLayout.ShaderReadOnlyOptimal, VkConst.AttachmentLoadOpLoad, clearDepth: false);
            ResumePass = scene.CreateRenderPass(scene.Format, VkImageLayout.TransferSrcOptimal, scene.FinalLayout, VkConst.AttachmentLoadOpLoad, clearDepth: false);
            FilterPass = CreatePass(scene.Format, withDepth: false, VkImageLayout.ShaderReadOnlyOptimal, VkImageLayout.ShaderReadOnlyOptimal);

            VkDescriptorSetLayout* setLayouts = stackalloc VkDescriptorSetLayout[3] { scene.InstanceSetLayout, owner.Atlas.TextureSetLayout, owner.Atlas.TextureSetLayout };
            var pushRange = new VkPushConstantRange { StageFlags = VkShaderStageFlags.Vertex | VkShaderStageFlags.Fragment, Size = (uint)sizeof(GpuFilterPush) };
            var layoutInfo = new VkPipelineLayoutCreateInfo
            {
                SType = VkStructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 3,
                PSetLayouts = setLayouts,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &pushRange,
            };
            VkPipelineLayout layout;
            // SAFETY: stack locals for each create call; handles are destroyed in Dispose.
            api.CreatePipelineLayout(_device.Device, &layoutInfo, null, &layout).Check("vkCreatePipelineLayout");
            VkPipelineLayout filterLayout = layout;
            VkRenderPass filterPass = FilterPass;
            VkPipeline Create(ReadOnlySpan<byte> fragment) => scene.Create(Spirv.FilterVert, fragment, PipelineBlend.Opaque, DepthTest.Off, filterLayout, filterPass);
            Pipelines = new FilterPipelines(filterLayout, Create(Spirv.FilterBlurFrag), Create(Spirv.FilterMatrixFrag), Create(Spirv.FilterShadowFrag),
                Create(Spirv.FilterOverFrag), Create(Spirv.FilterCopyFrag), Create(Spirv.FilterMaskFrag));

            var size = new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 5 };
            var poolInfo = new VkDescriptorPoolCreateInfo { SType = VkStructureType.DescriptorPoolCreateInfo, MaxSets = 5, PoolSizeCount = 1, PPoolSizes = &size };
            VkDescriptorPool pool;
            api.CreateDescriptorPool(_device.Device, &poolInfo, null, &pool).Check("vkCreateDescriptorPool");
            _pool = pool;
            VkDescriptorSetLayout* layouts = stackalloc VkDescriptorSetLayout[5];
            for (int i = 0; i < 5; i++)
            {
                layouts[i] = owner.Atlas.TextureSetLayout;
            }
            var alloc = new VkDescriptorSetAllocateInfo { SType = VkStructureType.DescriptorSetAllocateInfo, DescriptorPool = pool, DescriptorSetCount = 5, PSetLayouts = layouts };
            fixed (VkDescriptorSet* sets = _sets)
            {
                api.AllocateDescriptorSets(_device.Device, &alloc, sets).Check("vkAllocateDescriptorSets");
            }
        }

        public VkRenderPass ContentPass { get; }

        public VkRenderPass FilterPass { get; }

        /// <summary>The main pass again after a backdrop: color loaded from TRANSFER_SRC, ending in the frame's final layout.</summary>
        public VkRenderPass ResumePass { get; }

        public FilterPipelines Pipelines { get; }

        public uint Width { get; private set; }

        public uint Height { get; private set; }

        public GpuImage Content { get; private set; } = null!;

        public GpuImage[] Scratch { get; } = new GpuImage[3];

        public GpuImage? Results { get; private set; }

        public VkFramebuffer ContentFramebuffer { get; private set; }

        public VkFramebuffer[] ScratchFramebuffers { get; } = new VkFramebuffer[3];

        public VkFramebuffer ResultFramebuffer { get; private set; }

        public VkDescriptorSet ContentSet => _sets[0];

        public ReadOnlySpan<VkDescriptorSet> ScratchSets => _sets.AsSpan(1, 3);

        public VkDescriptorSet ResultSet => _sets[4];

        private GpuImage? _depth;

        /// <summary>(Re)creates the viewport-size images (waiting for the GPU first).</summary>
        public void EnsureSize(uint width, uint height)
        {
            if (Width == width && Height == height)
            {
                return;
            }
            _owner.WaitIdle();
            DestroyViewportImages();
            Width = width;
            Height = height;
            Content = new GpuImage(_device, width, height, _owner.Pipelines.Format, ImageUsage);
            _depth = new GpuImage(_device, width, height, ScenePipelines.DepthFormat, VkImageUsageFlags.DepthStencilAttachment);
            ContentFramebuffer = CreateFramebuffer(ContentPass, Content, _depth, width, height);
            WriteSet(_sets[0], Content);
            for (int i = 0; i < 3; i++)
            {
                Scratch[i] = new GpuImage(_device, width, height, _owner.Pipelines.Format, ImageUsage);
                ScratchFramebuffers[i] = CreateFramebuffer(FilterPass, Scratch[i], null, width, height);
                WriteSet(_sets[1 + i], Scratch[i]);
            }
            _layoutsPending = true;
            if (Results is { } results && results.Width != width)
            {
                DestroyResults();
            }
            EnsureResultHeight(height);
        }

        /// <summary>Grows the results image to at least <paramref name="height"/> rows (waiting for the GPU first).</summary>
        public void EnsureResultHeight(uint height)
        {
            height = Math.Max(height, 1);
            if (Results is { } results && results.Height >= height)
            {
                return;
            }
            uint size = Math.Max(height, (Results?.Height ?? 0) * 2);
            if (Results is not null)
            {
                _owner.WaitIdle();
                DestroyResults();
            }
            Results = new GpuImage(_device, Width, size, _owner.Pipelines.Format, ImageUsage);
            ResultFramebuffer = CreateFramebuffer(FilterPass, Results, null, Width, size);
            WriteSet(_sets[4], Results);
            _layoutsPending = true;
        }

        /// <summary>Moves new images to SHADER_READ_ONLY, the layout every effect pass starts and ends in.</summary>
        public void InitializeLayouts(VkCommandBuffer cmd)
        {
            if (!_layoutsPending)
            {
                return;
            }
            _layoutsPending = false;
            foreach (GpuImage image in (ReadOnlySpan<GpuImage>)[Content, Scratch[0], Scratch[1], Scratch[2], Results!])
            {
                if (image.Layout == VkImageLayout.Undefined)
                {
                    Barriers.Image(_device, cmd, image.Image, VkImageLayout.Undefined, VkImageLayout.ShaderReadOnlyOptimal, 0, VkAccessFlags.ShaderRead | VkAccessFlags.ColorAttachmentWrite,
                        VkPipelineStageFlags.TopOfPipe, VkPipelineStageFlags.FragmentShader | VkPipelineStageFlags.ColorAttachmentOutput);
                    image.Layout = VkImageLayout.ShaderReadOnlyOptimal;
                }
            }
        }

        private void WriteSet(VkDescriptorSet set, GpuImage image)
        {
            var imageInfo = new VkDescriptorImageInfo { Sampler = _owner.Atlas.Sampler, ImageView = image.View, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal };
            var write = new VkWriteDescriptorSet
            {
                SType = VkStructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = VkDescriptorType.CombinedImageSampler,
                PImageInfo = &imageInfo,
            };
            // SAFETY: callers waited for the GPU, so no pending command buffer uses the set.
            _device.Api.UpdateDescriptorSets(_device.Device, 1, &write, 0, null);
        }

        private VkFramebuffer CreateFramebuffer(VkRenderPass pass, GpuImage color, GpuImage? depth, uint width, uint height)
        {
            VkImageView* views = stackalloc VkImageView[2] { color.View, depth?.View ?? default };
            var info = new VkFramebufferCreateInfo
            {
                SType = VkStructureType.FramebufferCreateInfo,
                RenderPass = pass,
                AttachmentCount = depth is null ? 1u : 2u,
                PAttachments = views,
                Width = width,
                Height = height,
                Layers = 1,
            };
            VkFramebuffer framebuffer;
            // SAFETY: stack locals for the call.
            _device.Api.CreateFramebuffer(_device.Device, &info, null, &framebuffer).Check("vkCreateFramebuffer");
            return framebuffer;
        }

        private VkRenderPass CreatePass(VkFormat format, bool withDepth, VkImageLayout initial, VkImageLayout final)
        {
            VkAttachmentDescription* attachments = stackalloc VkAttachmentDescription[2]
            {
                new VkAttachmentDescription
                {
                    Format = format,
                    Samples = VkConst.SampleCount1,
                    LoadOp = VkConst.AttachmentLoadOpLoad,
                    StoreOp = VkConst.AttachmentStoreOpStore,
                    StencilLoadOp = VkConst.AttachmentLoadOpDontCare,
                    StencilStoreOp = VkConst.AttachmentStoreOpDontCare,
                    InitialLayout = initial,
                    FinalLayout = final,
                },
                new VkAttachmentDescription
                {
                    Format = ScenePipelines.DepthFormat,
                    Samples = VkConst.SampleCount1,
                    LoadOp = VkConst.AttachmentLoadOpDontCare,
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
                PDepthStencilAttachment = withDepth ? &depthRef : null,
            };
            VkSubpassDependency* dependencies = stackalloc VkSubpassDependency[2]
            {
                // Earlier passes' writes and reads of these images (as attachments, sampled or copied) finish first.
                new VkSubpassDependency
                {
                    SrcSubpass = VkConst.SubpassExternal,
                    DstSubpass = 0,
                    SrcStageMask = VkPipelineStageFlags.ColorAttachmentOutput | VkPipelineStageFlags.FragmentShader | VkPipelineStageFlags.Transfer
                        | VkPipelineStageFlags.LateFragmentTests,
                    DstStageMask = VkPipelineStageFlags.ColorAttachmentOutput | VkPipelineStageFlags.FragmentShader | VkPipelineStageFlags.EarlyFragmentTests
                        | VkPipelineStageFlags.LateFragmentTests,
                    SrcAccessMask = VkAccessFlags.ColorAttachmentWrite | VkAccessFlags.TransferWrite | VkAccessFlags.DepthStencilAttachmentWrite,
                    DstAccessMask = VkAccessFlags.ColorAttachmentRead | VkAccessFlags.ColorAttachmentWrite | VkAccessFlags.ShaderRead
                        | VkAccessFlags.DepthStencilAttachmentRead | VkAccessFlags.DepthStencilAttachmentWrite,
                },
                // This pass's writes finish before later passes sample, copy or present them.
                new VkSubpassDependency
                {
                    SrcSubpass = 0,
                    DstSubpass = VkConst.SubpassExternal,
                    SrcStageMask = VkPipelineStageFlags.ColorAttachmentOutput,
                    DstStageMask = VkPipelineStageFlags.FragmentShader | VkPipelineStageFlags.Transfer | VkPipelineStageFlags.ColorAttachmentOutput | VkPipelineStageFlags.BottomOfPipe,
                    SrcAccessMask = VkAccessFlags.ColorAttachmentWrite,
                    DstAccessMask = VkAccessFlags.ShaderRead | VkAccessFlags.TransferRead | VkAccessFlags.ColorAttachmentRead | VkAccessFlags.ColorAttachmentWrite,
                },
            };
            var info = new VkRenderPassCreateInfo
            {
                SType = VkStructureType.RenderPassCreateInfo,
                AttachmentCount = withDepth ? 2u : 1u,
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

        private void DestroyViewportImages()
        {
            VkDeviceApi api = _device.Api;
            // SAFETY: callers waited for the GPU.
            if (!ContentFramebuffer.IsNull)
            {
                api.DestroyFramebuffer(_device.Device, ContentFramebuffer, null);
                ContentFramebuffer = default;
            }
            for (int i = 0; i < 3; i++)
            {
                if (!ScratchFramebuffers[i].IsNull)
                {
                    api.DestroyFramebuffer(_device.Device, ScratchFramebuffers[i], null);
                    ScratchFramebuffers[i] = default;
                }
                Scratch[i]?.Dispose();
            }
            Content?.Dispose();
            _depth?.Dispose();
        }

        private void DestroyResults()
        {
            if (!ResultFramebuffer.IsNull)
            {
                // SAFETY: callers waited for the GPU.
                _device.Api.DestroyFramebuffer(_device.Device, ResultFramebuffer, null);
                ResultFramebuffer = default;
            }
            Results?.Dispose();
            Results = null;
        }

        public void Dispose()
        {
            DestroyViewportImages();
            DestroyResults();
            VkDeviceApi api = _device.Api;
            // SAFETY: owners wait for the device to go idle first.
            foreach (VkPipeline pipeline in (ReadOnlySpan<VkPipeline>)[Pipelines.Blur, Pipelines.Matrix, Pipelines.Shadow, Pipelines.Over, Pipelines.Copy, Pipelines.Mask])
            {
                api.DestroyPipeline(_device.Device, pipeline, null);
            }
            api.DestroyPipelineLayout(_device.Device, Pipelines.Layout, null);
            api.DestroyDescriptorPool(_device.Device, _pool, null);
            api.DestroyRenderPass(_device.Device, ContentPass, null);
            api.DestroyRenderPass(_device.Device, FilterPass, null);
            api.DestroyRenderPass(_device.Device, ResumePass, null);
        }
    }
}
