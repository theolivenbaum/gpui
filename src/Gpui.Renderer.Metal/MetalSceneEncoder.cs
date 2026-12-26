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
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed unsafe class MetalSceneEncoder : IDisposable
{
    private readonly MetalDevice _device;
    private readonly InstanceBufferPool _pool;
    private readonly InstanceBufferWriter _writer = new();
    private readonly SceneInstances _instances = new();
    private readonly FramesInFlight _frames;
    private nint _depthTexture;
    private int _depthWidth, _depthHeight;
    private bool _warnedEffects;

    private static readonly Func<nint, bool> s_isComplete = cb => (MTLCommandBufferStatus)Objc.SendReturnUInt(cb, Sel.Status) >= MTLCommandBufferStatus.Completed;
    private static readonly Action<nint> s_wait = cb => Objc.SendVoid(cb, Sel.WaitUntilCompleted);
    private static readonly Action<nint> s_release = Objc.Release;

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

    /// <summary>
    /// Encodes <paramref name="scene"/> into a new command buffer drawing into <paramref name="target"/> (cleared to
    /// the premultiplied <paramref name="clearColor"/>, 0xAARRGGBB). The buffer is retained by the frame tracker until
    /// it completes; the caller commits it. Call inside an autorelease pool.
    /// </summary>
    public nint Encode(Scene scene, nint target, int width, int height, uint clearColor)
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
        if (instances.SkippedEffectBatches > 0 && !_warnedEffects)
        {
            _warnedEffects = true;
            Console.Error.WriteLine("GPUI: the Metal renderer doesn't draw CSS filters and backdrop filters yet; they are skipped.");
        }

        _writer.Begin(_pool);
        InstanceBinding quads = _writer.Write(instances.Quads.AsReadOnlySpan());
        InstanceBinding shadows = _writer.Write(instances.Shadows.AsReadOnlySpan());
        InstanceBinding underlines = _writer.Write(instances.Underlines.AsReadOnlySpan());
        InstanceBinding mono = _writer.Write(instances.MonoSprites.AsReadOnlySpan());
        InstanceBinding poly = _writer.Write(instances.PolySprites.AsReadOnlySpan());
        InstanceBinding paths = _writer.Write(instances.Paths.AsReadOnlySpan());
        InstanceBinding stops = _writer.Write(instances.GradientStops.AsReadOnlySpan());
        InstanceBinding edges = _writer.Write(instances.Binning.Edges.AsReadOnlySpan());
        InstanceBinding bands = _writer.Write(instances.Binning.Bands.AsReadOnlySpan());

        nint commandBuffer = Objc.Retain(Objc.Send(_device.CommandQueue, Sel.CommandBuffer));
        List<IInstanceBuffer> filled = _frames.RentList();
        try
        {
            if (commandBuffer == 0)
            {
                throw new MetalException("creating command buffer");
            }
            nint depth = DepthTextureFor(width, height);
            nint encoder = BeginPass(commandBuffer, target, depth, width, height, clearColor);

            var globals = new MetalGlobals
            {
                Viewport = new Vector2(width, height),
                SubpixelBgr = SubpixelLayoutIsBgr ? 1 : 0,
                DepthScale = instances.DepthScale,
                QuadCount = (uint)instances.Quads.Count,
            };
            SetGlobals(encoder, ref globals);

            // The opaque pass: fully covered pixels of opaque rectangles, front to back, with their depth.
            if (instances.OpaqueQuads > 0)
            {
                Objc.SendVoid(encoder, Sel.SetRenderPipelineState, _device.Pipelines.OpaqueQuad);
                Objc.SendVoid(encoder, Sel.SetDepthStencilState, _device.Pipelines.DepthWrite);
                Bind(encoder, quads, vertex: true, fragment: false);
                Objc.SendDraw(encoder, Sel.DrawPrimitives, MTLPrimitiveType.TriangleStrip, 0, 4, (nuint)instances.Quads.Count, 0);
            }
            OpaqueQuadsDrawn = instances.OpaqueQuads;
            Objc.SendVoid(encoder, Sel.SetDepthStencilState, _device.Pipelines.DepthTest);

            nint boundPipeline = 0;
            nint boundTexture = 0;
            float pushedDepth = 0;
            foreach (ref readonly DrawCommand draw in instances.Draws.AsReadOnlySpan())
            {
                nint texture = 0;
                if (draw.Kind is PrimitiveKind.MonochromeSprite or PrimitiveKind.SubpixelSprite or PrimitiveKind.PolychromeSprite
                    && !Atlas.TryGetTexture(draw.TextureId, out texture))
                {
                    // An evicted texture (atlas cleared): skip its sprites rather than sample the wrong pixels.
                    continue;
                }
                nint pipeline = _device.Pipelines.For(draw.Kind);
                if (pipeline != boundPipeline)
                {
                    Objc.SendVoid(encoder, Sel.SetRenderPipelineState, pipeline);
                    boundPipeline = pipeline;
                    InstanceBinding kindInstances = draw.Kind switch
                    {
                        PrimitiveKind.Quad => quads,
                        PrimitiveKind.Shadow => shadows,
                        PrimitiveKind.Underline => underlines,
                        PrimitiveKind.MonochromeSprite or PrimitiveKind.SubpixelSprite => mono,
                        PrimitiveKind.PolychromeSprite or PrimitiveKind.Effect or PrimitiveKind.Backdrop => poly,
                        PrimitiveKind.Path => paths,
                    };
                    Bind(encoder, kindInstances, vertex: true, fragment: true);
                    BindFragment(encoder, stops, MetalSlots.GradientStops);
                    if (draw.Kind == PrimitiveKind.Path)
                    {
                        BindFragment(encoder, edges, MetalSlots.PathEdges);
                        BindFragment(encoder, bands, MetalSlots.PathBands);
                    }
                }
                if (draw.Kind != PrimitiveKind.Quad && draw.Depth != pushedDepth)
                {
                    // Above the quads painted before the batch, below (or level with) the next one.
                    globals.Depth = draw.Depth;
                    SetGlobals(encoder, ref globals);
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

    private static void SetGlobals(nint encoder, ref MetalGlobals globals)
    {
        fixed (MetalGlobals* g = &globals)
        {
            // SAFETY: Metal copies the 32 bytes before returning; they match `Globals` in shaders.metal (MetalLayoutTests).
            Objc.SendBytes(encoder, Sel.SetVertexBytes, g, MetalGlobals.Size, MetalSlots.Globals);
            Objc.SendBytes(encoder, Sel.SetFragmentBytes, g, MetalGlobals.Size, MetalSlots.Globals);
        }
    }

    private static void Bind(nint encoder, InstanceBinding binding, bool vertex, bool fragment)
    {
        if (vertex)
        {
            Objc.SendBuffer(encoder, Sel.SetVertexBuffer, binding.Buffer.Handle, (nuint)binding.Offset, MetalSlots.Instances);
        }
        if (fragment)
        {
            BindFragment(encoder, binding, MetalSlots.Instances);
        }
    }

    private static void BindFragment(nint encoder, InstanceBinding binding, int slot) =>
        Objc.SendBuffer(encoder, Sel.SetFragmentBuffer, binding.Buffer.Handle, (nuint)binding.Offset, (nuint)slot);

    /// <summary>Rust's <c>new_command_encoder_for_texture</c>: clear color and depth (to 0), store color only.</summary>
    private static nint BeginPass(nint commandBuffer, nint target, nint depth, int width, int height, uint clearColor)
    {
        nint descriptor = Objc.Send(Objc.Class("MTLRenderPassDescriptor"), Sel.RenderPassDescriptor);
        nint color = Objc.SendIndex(Objc.Send(descriptor, Sel.ColorAttachments), Sel.ObjectAtIndexedSubscript, 0);
        Objc.SendVoid(color, Sel.SetTexture, target);
        Objc.SendULong(color, Sel.SetLoadAction, (ulong)MTLLoadAction.Clear);
        Objc.SendULong(color, Sel.SetStoreAction, (ulong)MTLStoreAction.Store);
        // clearColor is premultiplied 0xAARRGGBB, like Framebuffer pixels.
        Objc.SendClearColor(color, Sel.SetClearColor, new MTLClearColor(
            ((clearColor >> 16) & 0xFF) / 255.0, ((clearColor >> 8) & 0xFF) / 255.0, (clearColor & 0xFF) / 255.0, (clearColor >> 24) / 255.0));
        nint depthAttachment = Objc.Send(descriptor, Sel.DepthAttachment);
        Objc.SendVoid(depthAttachment, Sel.SetTexture, depth);
        Objc.SendULong(depthAttachment, Sel.SetLoadAction, (ulong)MTLLoadAction.Clear);
        Objc.SendULong(depthAttachment, Sel.SetStoreAction, (ulong)MTLStoreAction.DontCare);
        // Depth starts at 0: everything is in front of the cleared target (GREATER).
        Objc.SendDouble(depthAttachment, Sel.SetClearDepth, 0);
        nint encoder = Objc.Send(commandBuffer, Sel.RenderCommandEncoderWithDescriptor, descriptor);
        if (encoder == 0)
        {
            throw new MetalException("creating render command encoder");
        }
        Objc.SendViewport(encoder, Sel.SetViewport, new MTLViewport { Width = width, Height = height, ZNear = 0, ZFar = 1 });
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
        Atlas.Dispose();
        _pool.Dispose();
    }
}
