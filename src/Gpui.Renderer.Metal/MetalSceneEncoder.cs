using System.Numerics;
using System.Runtime.Versioning;
using Gpui.Renderer.Metal.Interop;
using Gpui.Renderer.Vulkan;

namespace Gpui.Renderer.Metal;

/// <summary>
/// Encodes a <see cref="Scene"/> into a command buffer that draws it into a BGRA8Unorm texture (Rust's
/// <c>render_frame</c> + <c>draw_primitives_to_texture</c>): builds the instances (<see cref="SceneInstances"/>),
/// copies them into a pooled instance buffer, clears the target and a matching Depth32Float buffer, runs the opaque
/// pass, then draws every batch in paint order with its kind's pipeline. Shared by the offscreen
/// (<see cref="MetalRenderer"/>) and window (<see cref="MetalLayerRenderer"/>) targets; callers commit the buffer.
/// <para>
/// Port-only effects, as the Vulkan renderer's: each effect layer's content is drawn into an offscreen texture before
/// the main pass (innermost first), filtered by passes over three scratch textures and stored in a results texture,
/// which the layer's composite samples as an image sprite. A backdrop filter ends the current pass, copies what's
/// drawn under it (the target must be readable: a drawable of a layer with <c>framebufferOnly = NO</c>), filters the
/// copy and resumes the pass. Metal orders the encoders of one command buffer itself (tracked resources), so there
/// are no barriers.
/// </para>
/// </summary>
[SupportedOSPlatform("macos")]
[SupportedOSPlatform("ios")]
internal sealed unsafe class MetalSceneEncoder : IDisposable
{
    private readonly MetalDevice _device;
    private readonly InstanceBufferPool _pool;
    private readonly InstanceBufferWriter _writer = new();
    private readonly SceneInstances _instances = new();
    private readonly FramesInFlight _frames;
    private nint _depthTexture;
    private int _depthWidth, _depthHeight;
    private EffectTextures? _effects;
    private Frame _frame;

    private static readonly Func<nint, bool> s_isComplete = cb => (MTLCommandBufferStatus)Objc.SendReturnUInt(cb, Sel.Status) >= MTLCommandBufferStatus.Completed;
    private static readonly Action<nint> s_wait = cb => Objc.SendVoid(cb, Sel.WaitUntilCompleted);
    private static readonly Action<nint> s_release = Objc.Release;

    /// <summary>The frame being encoded: its bindings and where its draws go.</summary>
    private struct Frame
    {
        public nint CommandBuffer;
        public nint Depth;
        public int Width, Height;
        public MetalGlobals Globals;
        public InstanceBinding Quads, Shadows, Underlines, Mono, Poly, Paths, Stops, Edges, Bands, FilterParams;
    }

    public MetalSceneEncoder(MetalDevice device)
    {
        _device = device;
        Atlas = new MetalAtlas(new MetalTextureBackend(device));
        _pool = new InstanceBufferPool(new MetalBufferAllocator(device));
        _frames = new FramesInFlight(_pool, Atlas);
    }

    public MetalAtlas Atlas { get; }

    /// <summary>Whether subpixel sprites' red and blue coverage swap (BGR panels).</summary>
    public bool SubpixelLayoutIsBgr { get; set; }

    /// <summary>How many opaque rectangles the last frame drew in its opaque pass (diagnostics and tests).</summary>
    public int OpaqueQuadsDrawn { get; private set; }

    /// <summary>Whether <paramref name="scene"/> has backdrop filters, whose passes copy from the target (it must be readable).</summary>
    public static bool NeedsReadableTarget(Scene scene)
    {
        if (scene.Backdrops.Count > 0)
        {
            return true;
        }
        for (int i = 0; i < scene.EffectLayers.Count; i++)
        {
            if (scene.EffectLayers[i].Content.Backdrops.Count > 0)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Encodes <paramref name="scene"/> into a new command buffer drawing into <paramref name="target"/> (cleared to
    /// the premultiplied <paramref name="clearColor"/>, 0xAARRGGBB). <paramref name="targetReadable"/>: the target can
    /// be a blit source (backdrop filters are skipped otherwise). The buffer is retained by the frame tracker until it
    /// completes; the caller commits it. Call inside an autorelease pool.
    /// </summary>
    public nint Encode(Scene scene, nint target, int width, int height, uint clearColor, bool targetReadable)
    {
        // Frames the GPU finished give their instance buffers back; at most three stay in flight.
        _frames.RetireCompleted(s_isComplete, s_release);
        while (_frames.Count >= FramesInFlight.MaxFramesInFlight)
        {
            _frames.RetireOldest(s_wait, s_release);
        }
        ulong atlasFrame = Atlas.BeginFrame();
        SceneInstances instances = _instances;
        instances.Build(scene, (uint)width, (uint)height);

        _writer.Begin(_pool);
        ref Frame f = ref _frame;
        f = default;
        f.Width = width;
        f.Height = height;
        f.Quads = _writer.Write(instances.Quads.AsReadOnlySpan());
        f.Shadows = _writer.Write(instances.Shadows.AsReadOnlySpan());
        f.Underlines = _writer.Write(instances.Underlines.AsReadOnlySpan());
        f.Mono = _writer.Write(instances.MonoSprites.AsReadOnlySpan());
        f.Poly = _writer.Write(instances.PolySprites.AsReadOnlySpan());
        f.Paths = _writer.Write(instances.Paths.AsReadOnlySpan());
        f.Stops = _writer.Write(instances.GradientStops.AsReadOnlySpan());
        f.Edges = _writer.Write(instances.Binning.Edges.AsReadOnlySpan());
        f.Bands = _writer.Write(instances.Binning.Bands.AsReadOnlySpan());
        f.FilterParams = _writer.Write(instances.FilterParams.AsReadOnlySpan());
        f.Globals = new MetalGlobals
        {
            Viewport = new Vector2(width, height),
            SubpixelBgr = SubpixelLayoutIsBgr ? 1 : 0,
            DepthScale = instances.DepthScale,
            QuadCount = (uint)instances.RootQuads,
        };

        nint commandBuffer = Objc.Retain(Objc.Send(_device.CommandQueue, Sel.CommandBuffer));
        List<IInstanceBuffer> filled = _frames.RentList();
        try
        {
            if (commandBuffer == 0)
            {
                throw new MetalException("creating command buffer");
            }
            f.CommandBuffer = commandBuffer;
            f.Depth = DepthTextureFor(width, height);
            if (instances.HasEffects)
            {
                _effects ??= new EffectTextures(_device);
                _effects.Ensure(width, height, instances.ResultsHeight);
                EncodeEffectLayers();
            }

            nint encoder = BeginPass(target, MTLLoadAction.Clear, clearColor);
            // The opaque pass: fully covered pixels of opaque rectangles, front to back, with their depth.
            if (instances.OpaqueQuads > 0)
            {
                Objc.SendVoid(encoder, Sel.SetRenderPipelineState, _device.Pipelines.OpaqueQuad);
                Objc.SendVoid(encoder, Sel.SetDepthStencilState, _device.Pipelines.DepthWrite);
                Objc.SendBuffer(encoder, Sel.SetVertexBuffer, f.Quads.Buffer.Handle, (nuint)f.Quads.Offset, MetalSlots.Instances);
                Objc.SendDraw(encoder, Sel.DrawPrimitives, MTLPrimitiveType.TriangleStrip, 0, 4, (nuint)instances.RootQuads, 0);
                Objc.SendVoid(encoder, Sel.SetDepthStencilState, _device.Pipelines.DepthTest);
            }
            OpaqueQuadsDrawn = instances.OpaqueQuads;
            encoder = EncodeScene(encoder, 0, target, targetReadable);
            Objc.SendVoid(encoder, Sel.EndEncoding);
        }
        catch
        {
            // Nothing was committed: give everything back now.
            _pool.Release(_writer.Finish(filled, _device.HasUnifiedMemory));
            foreach (IInstanceBuffer b in filled)
            {
                b.Dispose();
            }
            filled.Clear();
            Atlas.EndFrame(atlasFrame);
            if (commandBuffer != 0)
            {
                Objc.Release(commandBuffer);
            }
            throw;
        }
        // The buffers and the atlas frame are released once the GPU has completed the command buffer.
        IInstanceBuffer buffer = _writer.Finish(filled, _device.HasUnifiedMemory);
        _frames.Add(commandBuffer, buffer, filled, atlasFrame);
        return commandBuffer;
    }

    /// <summary>Waits for every frame in flight and gives its resources back.</summary>
    public void WaitIdle()
    {
        while (_frames.Count > 0)
        {
            _frames.RetireOldest(s_wait, s_release);
        }
    }

    /// <summary>
    /// Draws scene <paramref name="sceneIndex"/>'s batches in paint order with <paramref name="encoder"/>, which draws
    /// into <paramref name="target"/>, and returns the encoder to continue with (backdrops end it and begin another).
    /// </summary>
    private nint EncodeScene(nint encoder, int sceneIndex, nint target, bool targetReadable)
    {
        ref Frame f = ref _frame;
        SceneDraws range = _instances.Scenes[sceneIndex];
        ReadOnlySpan<DrawCommand> draws = _instances.Draws.AsReadOnlySpan().Slice(range.First, range.Count);
        nint boundPipeline = 0;
        nint boundTexture = 0;
        float pushedDepth = 0;
        foreach (ref readonly DrawCommand draw in draws)
        {
            nint texture = 0;
            switch (draw.Kind)
            {
                case PrimitiveKind.MonochromeSprite:
                case PrimitiveKind.SubpixelSprite:
                case PrimitiveKind.PolychromeSprite:
                    if (!Atlas.TryGetTexture(draw.TextureId, out texture))
                    {
                        // An evicted texture (atlas cleared): skip its sprites rather than sample the wrong pixels.
                        continue;
                    }
                    break;
                case PrimitiveKind.Effect:
                    if (_effects is null)
                    {
                        continue;
                    }
                    texture = _effects.Results;
                    break;
                case PrimitiveKind.Backdrop:
                    if (_effects is null || !targetReadable)
                    {
                        continue;
                    }
                    // Port-only: end the pass, filter a copy of what's drawn, and resume it.
                    Objc.SendVoid(encoder, Sel.EndEncoding);
                    EncodeBackdrop(draw.Backdrop, target);
                    encoder = BeginPass(target, MTLLoadAction.Load, 0);
                    boundPipeline = 0;
                    boundTexture = 0;
                    pushedDepth = 0;
                    texture = _effects.Results;
                    break;
                case PrimitiveKind.Shadow:
                case PrimitiveKind.Quad:
                case PrimitiveKind.Path:
                case PrimitiveKind.Underline:
                    break;
            }
            nint pipeline = _device.Pipelines.For(draw.Kind);
            if (pipeline != boundPipeline)
            {
                Objc.SendVoid(encoder, Sel.SetRenderPipelineState, pipeline);
                boundPipeline = pipeline;
                InstanceBinding kindInstances = draw.Kind switch
                {
                    PrimitiveKind.Quad => f.Quads,
                    PrimitiveKind.Shadow => f.Shadows,
                    PrimitiveKind.Underline => f.Underlines,
                    PrimitiveKind.MonochromeSprite or PrimitiveKind.SubpixelSprite => f.Mono,
                    PrimitiveKind.PolychromeSprite or PrimitiveKind.Effect or PrimitiveKind.Backdrop => f.Poly,
                    PrimitiveKind.Path => f.Paths,
                };
                Objc.SendBuffer(encoder, Sel.SetVertexBuffer, kindInstances.Buffer.Handle, (nuint)kindInstances.Offset, MetalSlots.Instances);
                BindFragment(encoder, kindInstances, MetalSlots.Instances);
                BindFragment(encoder, f.Stops, MetalSlots.GradientStops);
                if (draw.Kind == PrimitiveKind.Path)
                {
                    BindFragment(encoder, f.Edges, MetalSlots.PathEdges);
                    BindFragment(encoder, f.Bands, MetalSlots.PathBands);
                }
            }
            if (draw.Kind != PrimitiveKind.Quad && draw.Depth != pushedDepth)
            {
                // Above the quads painted before the batch, below (or level with) the next one.
                f.Globals.Depth = draw.Depth;
                SetGlobals(encoder, ref f.Globals);
                pushedDepth = draw.Depth;
            }
            if (texture != 0 && texture != boundTexture)
            {
                Objc.SendObjectIndex(encoder, Sel.SetVertexTexture, texture, MetalSlots.AtlasTexture);
                Objc.SendObjectIndex(encoder, Sel.SetFragmentTexture, texture, MetalSlots.AtlasTexture);
                boundTexture = texture;
            }
            Objc.SendDraw(encoder, Sel.DrawPrimitives, MTLPrimitiveType.TriangleStrip, 0, 4, (nuint)draw.Count, (nuint)draw.First);
        }
        return encoder;
    }

    /// <summary>Draws, filters and stores every effect layer, innermost (last) first.</summary>
    private void EncodeEffectLayers()
    {
        EffectTextures fx = _effects!;
        SceneInstances instances = _instances;
        for (int i = instances.LayerSlots.Count - 1; i >= 0; i--)
        {
            EffectSlot slot = instances.LayerSlots[i];
            if (slot.IsEmpty)
            {
                continue;
            }
            nint encoder = BeginPass(fx.Content, MTLLoadAction.Clear, 0);
            encoder = EncodeScene(encoder, i + 1, fx.Content, targetReadable: true);
            Objc.SendVoid(encoder, Sel.EndEncoding);
            // Filter a copy (the content texture may be drawn into again by an outer layer).
            FilterPass(_device.Pipelines.FilterCopy, fx.Scratch[0], slot, slot.X, slot.Y, fx.Content, 0, default, default);
            (ElementFilter? filter, float scale) = instances.LayerFilters[i];
            int result = RunFilters(slot, filter, scale, mirror: false);
            int maskScene = instances.MaskScenes[i];
            if (maskScene >= 0)
            {
                // Port-only CSS mask-image: draw the mask into the (now free) content texture and multiply by its alpha.
                encoder = BeginPass(fx.Content, MTLLoadAction.Clear, 0);
                encoder = EncodeScene(encoder, maskScene, fx.Content, targetReadable: true);
                Objc.SendVoid(encoder, Sel.EndEncoding);
                int masked = (result + 1) % 3;
                FilterPass(_device.Pipelines.FilterMask, fx.Scratch[masked], slot, slot.X, slot.Y, fx.Scratch[result], fx.Content, default, default);
                result = masked;
            }
            StoreResult(slot, result);
        }
    }

    /// <summary>Copies what's drawn under backdrop <paramref name="index"/> into scratch 0, filters it and stores the result.</summary>
    private void EncodeBackdrop(int index, nint target)
    {
        EffectTextures fx = _effects!;
        EffectSlot slot = _instances.BackdropSlots[index];
        nint blit = Objc.Send(_frame.CommandBuffer, Sel.BlitCommandEncoder);
        var origin = new MTLOrigin((nuint)slot.X, (nuint)slot.Y, 0);
        Objc.SendCopyTexture(blit, target, origin, new MTLSize((nuint)slot.Width, (nuint)slot.Height, 1), fx.Scratch[0], origin);
        Objc.SendVoid(blit, Sel.EndEncoding);
        (ElementFilter? filter, float scale) = _instances.BackdropFilters[index];
        StoreResult(slot, RunFilters(slot, filter, scale, mirror: true));
    }

    /// <summary>
    /// Runs <paramref name="filter"/>'s passes over scratch texture 0's <paramref name="slot"/> rectangle (ping-ponging
    /// between the three scratch textures, as the Vulkan renderer) and returns the scratch texture holding the result.
    /// </summary>
    private int RunFilters(EffectSlot slot, ElementFilter? filter, float scale, bool mirror)
    {
        if (filter is null)
        {
            return 0;
        }
        EffectTextures fx = _effects!;
        MetalPipelines pipelines = _device.Pipelines;
        int current = 0;
        uint param = (uint)slot.ParamOffset;
        ReadOnlySpan<FilterFunction> functions = filter.Functions;
        for (int i = 0; i < functions.Length;)
        {
            FilterFunction fn = functions[i];
            int other = (current + 1) % 3, third = (current + 2) % 3;
            if (fn.IsColorMatrix)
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
                    FilterPass(pipelines.FilterMatrix, fx.Scratch[other], slot, slot.X, slot.Y, fx.Scratch[current], 0, new(param, count, 0, 0), default);
                    param += count * 20;
                    (current, other) = (other, current);
                }
                i = end;
                continue;
            }
            int radius = ElementFilter.BlurExtent(fn.Amount * scale);
            if (fn.Kind == FilterFunctionKind.Blur)
            {
                if (radius > 0)
                {
                    uint edge = mirror ? 2u : 0u;
                    FilterPass(pipelines.FilterBlur, fx.Scratch[other], slot, slot.X, slot.Y, fx.Scratch[current], 0, new(param, (uint)radius, 1 | edge, 0), default);
                    FilterPass(pipelines.FilterBlur, fx.Scratch[current], slot, slot.X, slot.Y, fx.Scratch[other], 0, new(param, (uint)radius, edge, 0), default);
                    param += (uint)((2 * radius) + 1);
                }
            }
            else
            {
                // Drop shadow: the colored, offset alpha into `other`, blurred through `third`, then the image over it.
                (int dx, int dy) = fn.DeviceShadowOffset(scale);
                Rgba c = fn.Color.ToRgba();
                FilterPass(pipelines.FilterShadow, fx.Scratch[other], slot, slot.X - dx, slot.Y - dy, fx.Scratch[current], 0, default, new(c.R, c.G, c.B, c.A));
                if (radius > 0)
                {
                    FilterPass(pipelines.FilterBlur, fx.Scratch[third], slot, slot.X, slot.Y, fx.Scratch[other], 0, new(param, (uint)radius, 1, 0), default);
                    FilterPass(pipelines.FilterBlur, fx.Scratch[other], slot, slot.X, slot.Y, fx.Scratch[third], 0, new(param, (uint)radius, 0, 0), default);
                    param += (uint)((2 * radius) + 1);
                }
                FilterPass(pipelines.FilterOver, fx.Scratch[third], slot, slot.X, slot.Y, fx.Scratch[current], fx.Scratch[other], default, default);
                current = third;
            }
            i++;
        }
        return current;
    }

    /// <summary>Copies scratch texture <paramref name="scratch"/>'s slot rectangle into the slot's place in the results texture.</summary>
    private void StoreResult(EffectSlot slot, int scratch) =>
        FilterPass(_device.Pipelines.FilterCopy, 0, slot, slot.X, slot.Y, _effects!.Scratch[scratch], 0, default, default);

    /// <summary>
    /// One filter pass writing <paramref name="slot"/>'s rectangle of <paramref name="destination"/> (0: the slot's place in
    /// the results texture), reading the source at the destination pixel offset so the slot's origin reads
    /// (<paramref name="sourceX"/>, <paramref name="sourceY"/>).
    /// </summary>
    private void FilterPass(nint pipeline, nint destination, EffectSlot slot, int sourceX, int sourceY, nint source, nint second, UInt4 param, Vector4 color)
    {
        EffectTextures fx = _effects!;
        bool toResults = destination == 0;
        nint target = toResults ? fx.Results : destination;
        int dx = toResults ? slot.ResultX : slot.X, dy = toResults ? slot.ResultY : slot.Y;
        int dstWidth = toResults ? fx.ResultsWidth : fx.Width, dstHeight = toResults ? fx.ResultsHeight : fx.Height;

        nint descriptor = Objc.Send(Objc.Class("MTLRenderPassDescriptor"), Sel.RenderPassDescriptor);
        nint color0 = Objc.SendIndex(Objc.Send(descriptor, Sel.ColorAttachments), Sel.ObjectAtIndexedSubscript, 0);
        Objc.SendVoid(color0, Sel.SetTexture, target);
        Objc.SendULong(color0, Sel.SetLoadAction, (ulong)MTLLoadAction.Load);
        Objc.SendULong(color0, Sel.SetStoreAction, (ulong)MTLStoreAction.Store);
        nint encoder = Objc.Send(_frame.CommandBuffer, Sel.RenderCommandEncoderWithDescriptor, descriptor);
        if (encoder == 0)
        {
            throw new MetalException("creating filter pass encoder");
        }
        Objc.SendViewport(encoder, Sel.SetViewport, new MTLViewport { Width = dstWidth, Height = dstHeight, ZNear = 0, ZFar = 1 });
        Objc.SendScissor(encoder, Sel.SetScissorRect, new MTLScissorRect((nuint)dx, (nuint)dy, (nuint)slot.Width, (nuint)slot.Height));
        Objc.SendVoid(encoder, Sel.SetRenderPipelineState, pipeline);
        var push = new MetalFilterPush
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
        // SAFETY: Metal copies the 80 bytes before returning; they match FilterPush in shaders.metal (MetalLayoutTests).
        Objc.SendBytes(encoder, Sel.SetVertexBytes, &push, MetalFilterPush.Size, MetalFilterSlots.Push);
        Objc.SendBytes(encoder, Sel.SetFragmentBytes, &push, MetalFilterPush.Size, MetalFilterSlots.Push);
        BindFragment(encoder, _frame.FilterParams, MetalFilterSlots.Params);
        Objc.SendObjectIndex(encoder, Sel.SetFragmentTexture, source, MetalFilterSlots.Source);
        Objc.SendObjectIndex(encoder, Sel.SetFragmentTexture, second != 0 ? second : source, MetalFilterSlots.Second);
        Objc.SendDraw(encoder, Sel.DrawPrimitives, MTLPrimitiveType.TriangleStrip, 0, 4, 1, 0);
        Objc.SendVoid(encoder, Sel.EndEncoding);
    }

    private static void SetGlobals(nint encoder, ref MetalGlobals globals)
    {
        fixed (MetalGlobals* g = &globals)
        {
            // SAFETY: Metal copies the 32 bytes before returning; they match `Globals` in shaders.metal (MetalLayoutTests).
            Objc.SendBytes(encoder, Sel.SetVertexBytes, g, MetalGlobals.Size, MetalSlots.Globals);
            Objc.SendBytes(encoder, Sel.SetFragmentBytes, g, MetalGlobals.Size, MetalSlots.Globals);
        }
    }

    private static void BindFragment(nint encoder, InstanceBinding binding, int slot) =>
        Objc.SendBuffer(encoder, Sel.SetFragmentBuffer, binding.Buffer.Handle, (nuint)binding.Offset, (nuint)slot);

    /// <summary>
    /// A scene pass into <paramref name="target"/> (Rust's <c>new_command_encoder_for_texture</c>): color cleared to
    /// <paramref name="clearColor"/> or loaded (a pass resumed after a backdrop), depth cleared to 0 and not stored;
    /// viewport, globals and the depth test set.
    /// </summary>
    private nint BeginPass(nint target, MTLLoadAction load, uint clearColor)
    {
        ref Frame f = ref _frame;
        nint descriptor = Objc.Send(Objc.Class("MTLRenderPassDescriptor"), Sel.RenderPassDescriptor);
        nint color = Objc.SendIndex(Objc.Send(descriptor, Sel.ColorAttachments), Sel.ObjectAtIndexedSubscript, 0);
        Objc.SendVoid(color, Sel.SetTexture, target);
        Objc.SendULong(color, Sel.SetLoadAction, (ulong)load);
        Objc.SendULong(color, Sel.SetStoreAction, (ulong)MTLStoreAction.Store);
        // clearColor is premultiplied 0xAARRGGBB, like Framebuffer pixels.
        Objc.SendClearColor(color, Sel.SetClearColor, new MTLClearColor(
            ((clearColor >> 16) & 0xFF) / 255.0, ((clearColor >> 8) & 0xFF) / 255.0, (clearColor & 0xFF) / 255.0, (clearColor >> 24) / 255.0));
        nint depthAttachment = Objc.Send(descriptor, Sel.DepthAttachment);
        Objc.SendVoid(depthAttachment, Sel.SetTexture, f.Depth);
        // Depth starts at 0: everything is in front of the cleared target (GREATER). A resumed pass has no opaque
        // pass to keep (frames with effects have none), so clearing again loses nothing.
        Objc.SendULong(depthAttachment, Sel.SetLoadAction, (ulong)MTLLoadAction.Clear);
        Objc.SendULong(depthAttachment, Sel.SetStoreAction, (ulong)MTLStoreAction.DontCare);
        Objc.SendDouble(depthAttachment, Sel.SetClearDepth, 0);
        nint encoder = Objc.Send(f.CommandBuffer, Sel.RenderCommandEncoderWithDescriptor, descriptor);
        if (encoder == 0)
        {
            throw new MetalException("creating render command encoder");
        }
        Objc.SendViewport(encoder, Sel.SetViewport, new MTLViewport { Width = f.Width, Height = f.Height, ZNear = 0, ZFar = 1 });
        Objc.SendVoid(encoder, Sel.SetDepthStencilState, _device.Pipelines.DepthTest);
        f.Globals.Depth = 0;
        SetGlobals(encoder, ref f.Globals);
        return encoder;
    }

    /// <summary>
    /// The depth buffer for a <paramref name="width"/> × <paramref name="height"/> target (Rust's
    /// <c>depth_texture_matching</c>): it never leaves its pass, so Apple GPUs keep it in tile memory (memoryless).
    /// </summary>
    private nint DepthTextureFor(int width, int height)
    {
        if (_depthTexture != 0 && _depthWidth == width && _depthHeight == height)
        {
            return _depthTexture;
        }
        if (_depthTexture != 0)
        {
            // Frames in flight retain the old one.
            Objc.Release(_depthTexture);
        }
        _depthTexture = _device.NewTexture(MTLPixelFormat.Depth32Float, width, height, MTLTextureUsage.RenderTarget,
            _device.IsAppleGpu ? MTLStorageMode.Memoryless : MTLStorageMode.Private);
        _depthWidth = width;
        _depthHeight = height;
        return _depthTexture != 0 ? _depthTexture : throw new MetalException("allocating depth texture");
    }

    public void Dispose()
    {
        WaitIdle();
        if (_depthTexture != 0)
        {
            Objc.Release(_depthTexture);
            _depthTexture = 0;
        }
        _effects?.Dispose();
        Atlas.Dispose();
        _pool.Dispose();
    }

    /// <summary>
    /// Port-only offscreen textures for effects, created on the first frame that needs them: the content texture effect
    /// layers are drawn into, three scratch textures the filter passes ping-pong between (viewport size), and the
    /// results texture composites sample (viewport width, growing in height). Private storage: only the GPU touches them.
    /// </summary>
    private sealed class EffectTextures(MetalDevice device) : IDisposable
    {
        public int Width { get; private set; }
        public int Height { get; private set; }
        public nint Content { get; private set; }
        public nint[] Scratch { get; } = new nint[3];
        public nint Results { get; private set; }
        public int ResultsWidth { get; private set; }
        public int ResultsHeight { get; private set; }

        public void Ensure(int width, int height, int resultsHeight)
        {
            if (Width != width || Height != height)
            {
                // Frames in flight retain the old textures.
                ReleaseViewportTextures();
                Width = width;
                Height = height;
                Content = New(width, height);
                for (int i = 0; i < 3; i++)
                {
                    Scratch[i] = New(width, height);
                }
            }
            resultsHeight = Math.Max(resultsHeight, 1);
            if (Results == 0 || ResultsWidth != width || ResultsHeight < resultsHeight)
            {
                int h = Math.Max(resultsHeight, ResultsWidth == width ? ResultsHeight * 2 : 0);
                if (Results != 0)
                {
                    Objc.Release(Results);
                }
                Results = New(width, h);
                ResultsWidth = width;
                ResultsHeight = h;
            }
        }

        private nint New(int width, int height)
        {
            nint texture = device.NewTexture(MTLPixelFormat.BGRA8Unorm, width, height, MTLTextureUsage.RenderTarget | MTLTextureUsage.ShaderRead, MTLStorageMode.Private);
            return texture != 0 ? texture : throw new MetalException($"allocating a {width}x{height} effect texture");
        }

        private void ReleaseViewportTextures()
        {
            if (Content != 0)
            {
                Objc.Release(Content);
                Content = 0;
            }
            for (int i = 0; i < 3; i++)
            {
                if (Scratch[i] != 0)
                {
                    Objc.Release(Scratch[i]);
                    Scratch[i] = 0;
                }
            }
        }

        public void Dispose()
        {
            ReleaseViewportTextures();
            if (Results != 0)
            {
                Objc.Release(Results);
                Results = 0;
            }
        }
    }
}
