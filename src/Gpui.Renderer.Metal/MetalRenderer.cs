using System.Runtime.Versioning;
using Gpui.Renderer.Metal.Interop;
using Gpui.Renderer.Software;

namespace Gpui.Renderer.Metal;

/// <summary>
/// Renders <see cref="Scene"/>s offscreen with Metal and reads the pixels back into a <see cref="Framebuffer"/>
/// (premultiplied BGRA, the software renderer's format): Rust's headless renderer (<c>new_headless</c>,
/// <c>render_scene_to_image</c>). Used for tests, screenshots and comparing against <see cref="SoftwareRenderer"/>.
/// </summary>
[SupportedOSPlatform("macos")]
[SupportedOSPlatform("ios")]
public sealed unsafe class MetalRenderer : IDisposable
{
    private readonly MetalSceneEncoder _encoder;
    private nint _target;
    private int _targetWidth, _targetHeight;
    private bool _disposed;

    public MetalRenderer(MetalDevice device)
    {
        Device = device;
        _encoder = new MetalSceneEncoder(device);
    }

    /// <summary>Creates a renderer on the shared device; false (with a reason) when Metal is unavailable.</summary>
    public static bool TryCreate(out MetalRenderer? renderer, out string? error)
    {
        renderer = null;
        MetalDevice? device = MetalDevice.Shared(out error);
        if (device is null)
        {
            return false;
        }
        renderer = new MetalRenderer(device);
        return true;
    }

    public MetalDevice Device { get; }

    public MetalAtlas Atlas => _encoder.Atlas;

    /// <summary>Background the target is cleared to (premultiplied 0xAARRGGBB), as <see cref="SoftwareRenderer.ClearColor"/>.</summary>
    public uint ClearColor { get; set; } = 0xFFFFFFFF;

    /// <summary>Whether the panel's subpixels are blue-green-red.</summary>
    public bool SubpixelLayoutIsBgr
    {
        get => _encoder.SubpixelLayoutIsBgr;
        set => _encoder.SubpixelLayoutIsBgr = value;
    }

    /// <summary>How many opaque rectangles the last frame drew in its opaque pass.</summary>
    public int OpaqueQuadsDrawn => _encoder.OpaqueQuadsDrawn;

    /// <summary>Renders <paramref name="scene"/> at <paramref name="target"/>'s size and reads the result into it.</summary>
    public void Draw(Scene scene, Framebuffer target)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int width = target.Width, height = target.Height;
        // Headless callers have no AppKit event loop to drain autoreleased command buffers and descriptors.
        using var pool = new AutoreleasePool();
        nint texture = EnsureTarget(width, height);
        nint commandBuffer = _encoder.Encode(scene, texture, width, height, ClearColor, targetReadable: true);
        if (Device.CpuTextureStorage == MTLStorageMode.Managed)
        {
            // Managed textures need a blit synchronize before the CPU reads them (else getBytes returns stale texels).
            nint blit = Objc.Send(commandBuffer, Sel.BlitCommandEncoder);
            Objc.SendVoid(blit, Sel.SynchronizeResource, texture);
            Objc.SendVoid(blit, Sel.EndEncoding);
        }
        Objc.SendVoid(commandBuffer, Sel.Commit);
        Objc.SendVoid(commandBuffer, Sel.WaitUntilCompleted);
        if ((MTLCommandBufferStatus)Objc.SendReturnUInt(commandBuffer, Sel.Status) == MTLCommandBufferStatus.Error)
        {
            throw new MetalException("rendering failed: " + Objc.ErrorText(Objc.Send(commandBuffer, Sel.Error), "unknown error"));
        }
        fixed (uint* pixels = target.Pixels)
        {
            // SAFETY: the target holds width × height BGRA pixels, rows width * 4 bytes apart; the GPU finished.
            Objc.SendGetBytes(texture, pixels, (nuint)(width * 4), MTLRegion.Rect(0, 0, width, height));
        }
    }

    /// <summary>Renders <paramref name="scene"/> into a new straight-alpha BGRA image (Rust's <c>render_scene_to_image</c>).</summary>
    public BgraImage RenderToImage(Scene scene, Size<DevicePixels> size)
    {
        var target = new Framebuffer();
        target.Resize(size.Width.Value, size.Height.Value);
        Draw(scene, target);
        return ToBgraImage(target);
    }

    /// <summary>Premultiplied framebuffer pixels → a straight-alpha <see cref="BgraImage"/> (as <c>SoftwareRenderer.RenderToImage</c>).</summary>
    internal static BgraImage ToBgraImage(Framebuffer target)
    {
        byte[] rgba = target.ToRgbaBytes();
        for (int i = 0; i < rgba.Length; i += 4)
        {
            (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);
        }
        return new BgraImage(new Size<DevicePixels>(target.Width, target.Height), rgba);
    }

    private nint EnsureTarget(int width, int height)
    {
        if (_target != 0 && _targetWidth == width && _targetHeight == height)
        {
            return _target;
        }
        if (_target != 0)
        {
            Objc.Release(_target);
        }
        // Only Apple GPUs can create shared textures on macOS; other Macs read back through managed storage.
        _target = Device.NewTexture(MTLPixelFormat.BGRA8Unorm, width, height, MTLTextureUsage.RenderTarget | MTLTextureUsage.ShaderRead, Device.CpuTextureStorage);
        _targetWidth = width;
        _targetHeight = height;
        return _target != 0 ? _target : throw new MetalException("allocating offscreen render target");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _encoder.Dispose();
        if (_target != 0)
        {
            Objc.Release(_target);
            _target = 0;
        }
    }
}

/// <summary>
/// Draws a window's scenes into a <c>CAMetalLayer</c> and presents them (Rust's <c>MetalRenderer::new</c> with a layer,
/// <c>draw</c>). The layer is BGRA8Unorm, opaque unless the window is transparent (direct-to-display presentation),
/// three drawables, display sync left on (Core Animation's default, as in Rust), resized with its superlayer.
/// </summary>
[SupportedOSPlatform("macos")]
[SupportedOSPlatform("ios")]
public sealed unsafe class MetalLayerRenderer : IDisposable
{
    private readonly MetalSceneEncoder _encoder;
    private bool _opaque;
    private bool _showsNativeViews;
    private bool _presentsWithTransaction;
    private bool _readableDrawables;
    private int _drawableWidth, _drawableHeight;
    private bool _disposed;

    private MetalLayerRenderer(MetalDevice device, nint layer, bool transparent)
    {
        Device = device;
        Layer = layer;
        _opaque = !transparent;
        _encoder = new MetalSceneEncoder(device);
    }

    /// <summary>
    /// A renderer with a new <c>CAMetalLayer</c> on the shared device; null (with <paramref name="error"/>) without
    /// Metal, so the window can fall back to software.
    /// </summary>
    public static MetalLayerRenderer? TryCreate(bool transparent, out string? error)
    {
        MetalDevice? device = MetalDevice.Shared(out error);
        if (device is null)
        {
            return null;
        }
        try
        {
            using var pool = new AutoreleasePool();
            NativeLibraryLoader.EnsureQuartzCore();
            nint layer = Objc.Retain(Objc.Send(Objc.Class("CAMetalLayer"), Sel.Layer));
            if (layer == 0)
            {
                error = "creating CAMetalLayer";
                return null;
            }
            Configure(layer, device, transparent);
            return new MetalLayerRenderer(device, layer, transparent);
        }
        catch (MetalException e)
        {
            error = e.Message;
            return null;
        }
    }

    /// <summary>
    /// A renderer drawing into <paramref name="layer"/>, a <c>CAMetalLayer</c> the platform made (Rust's
    /// <c>MetalRenderer::from_layer</c>): on iOS a <c>UIView</c> whose <c>layerClass</c> is <c>CAMetalLayer</c> backs
    /// itself with one. The renderer retains the layer. Null (with <paramref name="error"/>) without Metal.
    /// </summary>
    public static MetalLayerRenderer? TryCreateForLayer(nint layer, bool transparent, out string? error)
    {
        MetalDevice? device = MetalDevice.Shared(out error);
        if (device is null)
        {
            return null;
        }
        if (layer == 0)
        {
            error = "no CAMetalLayer";
            return null;
        }
        try
        {
            using var pool = new AutoreleasePool();
            Configure(Objc.Retain(layer), device, transparent);
            return new MetalLayerRenderer(device, layer, transparent);
        }
        catch (MetalException e)
        {
            error = e.Message;
            return null;
        }
    }

    /// <summary>Rust's <c>configure_layer</c>.</summary>
    private static void Configure(nint layer, MetalDevice device, bool transparent)
    {
        Objc.SendVoid(layer, Sel.SetDevice, device.Handle);
        Objc.SendULong(layer, Sel.SetPixelFormat, (ulong)MTLPixelFormat.BGRA8Unorm);
        // Direct-to-display presentation needs an opaque layer.
        Objc.SendBool(layer, Sel.SetOpaque, !transparent);
        Objc.SendULong(layer, Sel.SetMaximumDrawableCount, 3);
        Objc.SendBool(layer, Sel.SetNeedsDisplayOnBoundsChange, true);
        // UIKit sizes a view's backing layer itself (and CALayer has no autoresizingMask there); only AppKit-hosted
        // layers track their superlayer's bounds.
        if (OperatingSystem.IsMacOS())
        {
            Objc.SendULong(layer, Sel.SetAutoresizingMask, (ulong)(CAAutoresizingMask.WidthSizable | CAAutoresizingMask.HeightSizable));
        }
    }

    public MetalDevice Device { get; }

    /// <summary>The <c>CAMetalLayer</c> (retained by the renderer): the window's view uses it as its backing layer.</summary>
    public nint Layer { get; }

    public IPlatformAtlas Atlas => _encoder.Atlas;

    public GpuSpecs GpuSpecs => Device.GpuSpecs;

    /// <summary>
    /// Presents with the window's Core Animation transaction (Rust sets this while AppKit asks for a frame
    /// synchronously, e.g. during live resize): the frame first waits for those already committed.
    /// </summary>
    public bool PresentsWithTransaction
    {
        get => _presentsWithTransaction;
        set
        {
            _presentsWithTransaction = value;
            Objc.SendBool(Layer, Sel.SetPresentsWithTransaction, value);
        }
    }

    /// <summary>The window's background became (non-)transparent (Rust's <c>update_transparency</c>).</summary>
    public void SetTransparent(bool transparent)
    {
        _opaque = !transparent;
        Objc.SendBool(Layer, Sel.SetOpaque, _opaque && !_showsNativeViews);
    }

    /// <summary>Sets the layer's drawable size and contents scale when they changed (Rust's <c>update_drawable_size</c>).</summary>
    public void UpdateDrawableSize(int width, int height, double scale)
    {
        if (width == _drawableWidth && height == _drawableHeight)
        {
            return;
        }
        _drawableWidth = width;
        _drawableHeight = height;
        Objc.SendDouble(Layer, Sel.SetContentsScale, scale);
        Objc.SendSize(Layer, Sel.SetDrawableSize, new CGSize(width, height));
    }

    /// <summary>Draws <paramref name="scene"/> into the layer's next drawable and presents it; false when Metal failed (the window falls back to software).</summary>
    public bool Draw(Scene scene)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var pool = new AutoreleasePool();
        // Native views sit beneath the layer, so it can only be opaque while none are showing.
        bool showsNativeViews = scene.NativeViews.Count > 0;
        if (showsNativeViews != _showsNativeViews)
        {
            _showsNativeViews = showsNativeViews;
            Objc.SendBool(Layer, Sel.SetOpaque, _opaque && !showsNativeViews);
        }
        if (_presentsWithTransaction)
        {
            // A frame presented with the window's transaction first waits for the frames already committed, so none
            // drawn at an older size is presented after it.
            nint flush = Objc.Send(Device.CommandQueue, Sel.CommandBuffer);
            if (flush != 0)
            {
                Objc.SendVoid(flush, Sel.Commit);
                Objc.SendVoid(flush, Sel.WaitUntilCompleted);
            }
        }
        // Port-only backdrop filters copy from the drawable, which a framebuffer-only layer forbids: drawables stay
        // readable from the first frame that has one on (Core Animation's default, YES, is faster).
        bool readable = _readableDrawables;
        if (!readable && MetalSceneEncoder.NeedsReadableTarget(scene))
        {
            Objc.SendBool(Layer, Sel.SetFramebufferOnly, false);
            _readableDrawables = readable = true;
        }
        nint drawable = Objc.Send(Layer, Sel.NextDrawable);
        if (drawable == 0)
        {
            CGSize size = Objc.SendReturnSize(Layer, Sel.DrawableSize);
            Console.Error.WriteLine($"GPUI: failed to retrieve the next drawable (drawable size {size.Width}x{size.Height}).");
            return true;
        }
        // The drawable was sized when the layer handed it out, which can be before a resize it has since taken.
        nint texture = Objc.Send(drawable, Sel.Texture);
        int width = (int)Objc.SendReturnUInt(texture, Sel.Width);
        int height = (int)Objc.SendReturnUInt(texture, Sel.Height);
        nint commandBuffer;
        try
        {
            // Rust clears to transparent black, opaque when the window is.
            commandBuffer = _encoder.Encode(scene, texture, width, height, _opaque ? 0xFF000000u : 0u, readable);
        }
        catch (MetalException e)
        {
            Console.Error.WriteLine($"GPUI: Metal rendering failed ({e.Message}).");
            return false;
        }
        if (_presentsWithTransaction)
        {
            Objc.SendVoid(commandBuffer, Sel.Commit);
            Objc.SendVoid(commandBuffer, Sel.WaitUntilScheduled);
            Objc.SendVoid(drawable, Sel.Present);
        }
        else
        {
            Objc.SendVoid(commandBuffer, Sel.PresentDrawable, drawable);
            Objc.SendVoid(commandBuffer, Sel.Commit);
        }
        return true;
    }

    /// <summary>
    /// Renders <paramref name="scene"/> offscreen at <paramref name="size"/> with this window's atlas (Rust's
    /// <c>render_to_image</c>: taking a drawable would cost the window one of its few, so it renders into a texture).
    /// </summary>
    public BgraImage RenderToImage(Scene scene, Size<DevicePixels> size)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var target = new Framebuffer();
        target.Resize(size.Width.Value, size.Height.Value);
        using var pool = new AutoreleasePool();
        nint texture = Device.NewTexture(MTLPixelFormat.BGRA8Unorm, target.Width, target.Height, MTLTextureUsage.RenderTarget | MTLTextureUsage.ShaderRead, Device.CpuTextureStorage);
        if (texture == 0)
        {
            throw new MetalException("allocating offscreen render target");
        }
        try
        {
            nint commandBuffer = _encoder.Encode(scene, texture, target.Width, target.Height, _opaque ? 0xFF000000u : 0u, targetReadable: true);
            if (Device.CpuTextureStorage == MTLStorageMode.Managed)
            {
                nint blit = Objc.Send(commandBuffer, Sel.BlitCommandEncoder);
                Objc.SendVoid(blit, Sel.SynchronizeResource, texture);
                Objc.SendVoid(blit, Sel.EndEncoding);
            }
            Objc.SendVoid(commandBuffer, Sel.Commit);
            Objc.SendVoid(commandBuffer, Sel.WaitUntilCompleted);
            fixed (uint* pixels = target.Pixels)
            {
                // SAFETY: as MetalRenderer.Draw.
                Objc.SendGetBytes(texture, pixels, (nuint)(target.Width * 4), MTLRegion.Rect(0, 0, target.Width, target.Height));
            }
        }
        finally
        {
            Objc.Release(texture);
        }
        return MetalRenderer.ToBgraImage(target);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _encoder.Dispose();
        Objc.Release(Layer);
    }
}

[SupportedOSPlatform("macos")]

[SupportedOSPlatform("ios")]
internal static class NativeLibraryLoader
{
    private static bool s_quartzCoreLoaded;

    /// <summary>CAMetalLayer lives in QuartzCore, which AppKit loads; headless processes load it here.</summary>
    public static void EnsureQuartzCore()
    {
        if (!s_quartzCoreLoaded)
        {
            System.Runtime.InteropServices.NativeLibrary.Load("/System/Library/Frameworks/QuartzCore.framework/QuartzCore");
            s_quartzCoreLoaded = true;
        }
    }
}
