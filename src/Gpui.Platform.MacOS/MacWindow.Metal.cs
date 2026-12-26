using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Gpui.Renderer.Metal;

namespace Gpui.Platform.MacOS;

/// <summary>
/// Metal presentation for <see cref="MacWindow"/>, the default as in Rust: the view's backing layer is a
/// <c>CAMetalLayer</c> (Rust's <c>make_backing_layer</c>) that <see cref="MetalLayerRenderer"/> draws into.
/// <c>GPUI_RENDERER=software</c> keeps the software renderer and its CGImage layer contents; so does a Mac without a
/// usable Metal device, and a window whose Metal rendering fails later switches to software and renders again.
/// UNTESTED (no macOS here; see TODO.md).
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed unsafe partial class MacWindow
{
    /// <summary>Layers that GpuiView's <c>makeBackingLayer</c> hands AppKit, by view (set before <c>setWantsLayer:</c>).</summary>
    private static readonly Dictionary<nint, nint> s_backingLayers = [];
    private static readonly nint s_msgSendSuper = NativeLibrary.GetExport(NativeLibrary.Load("/usr/lib/libobjc.A.dylib"), "objc_msgSendSuper");

    private MetalLayerRenderer? _metal;
    private bool _forceRender;

    /// <summary>Whether new windows use the software renderer (<c>GPUI_RENDERER=software</c>).</summary>
    internal static bool SoftwareRequested => string.Equals(Environment.GetEnvironmentVariable("GPUI_RENDERER"), "software", StringComparison.OrdinalIgnoreCase);

    public GpuSpecs? GpuSpecs => _metal?.GpuSpecs ?? SoftwareRendererSpecs;

    private static readonly GpuSpecs SoftwareRendererSpecs = new(true, "GPUI software renderer", "Gpui.Renderer.Software", "");

    /// <summary>Renders <paramref name="scene"/> offscreen at the window's size (Rust's <c>render_to_image</c>).</summary>
    public BgraImage RenderToImage(Scene scene)
    {
        (int width, int height) = DeviceSize();
        var size = new Size<DevicePixels>(width, height);
        return _metal is { } metal ? metal.RenderToImage(scene, size) : _renderer.RenderToImage(scene, size);
    }

    /// <summary>Creates the Metal renderer and registers its layer as <paramref name="view"/>'s backing layer (before <c>setWantsLayer:</c>).</summary>
    private void CreateMetalLayer(nint view, bool transparent)
    {
        if (SoftwareRequested)
        {
            return;
        }
        _metal = MetalLayerRenderer.TryCreate(transparent, out string? error);
        if (_metal is null)
        {
            Console.Error.WriteLine($"GPUI: Metal unavailable ({error}); using the software renderer.");
            return;
        }
        s_backingLayers[view] = _metal.Layer;
    }

    /// <summary>After <c>setWantsLayer:</c>: checks that AppKit took the Metal layer, else falls back to software.</summary>
    private void ConfirmMetalLayer(nint view)
    {
        if (_metal is null)
        {
            return;
        }
        // Asking for the layer creates it if AppKit deferred that.
        if (ObjC.Send(view, "layer") != _metal.Layer)
        {
            Console.Error.WriteLine("GPUI: the view didn't take the CAMetalLayer as its backing layer; using the software renderer.");
            DisposeMetal();
            return;
        }
        // As Rust: a frame drawn at a size the window has since left shows at the top left instead of stretched to the
        // new size (AppKit sets the layer's contents gravity from the placement).
        ObjC.SendLong(view, "setLayerContentsRedrawPolicy:", 2); // NSViewLayerContentsRedrawDuringViewResize
        ObjC.SendLong(view, "setLayerContentsPlacement:", 11); // NSViewLayerContentsPlacementTopLeft
    }

    /// <summary>Draws with Metal; false when the software path should draw this frame.</summary>
    private bool TryDrawMetal(Scene scene)
    {
        if (_metal is not { } metal)
        {
            return false;
        }
        (int width, int height) = DeviceSize();
        metal.UpdateDrawableSize(width, height, ScaleFactor);
        if (metal.Draw(scene))
        {
            return true;
        }
        // This scene's sprites live in the Metal atlas: render everything again (cached views too) with the software one.
        DisposeMetal();
        _forceRender = true;
        RequestFrame();
        return true;
    }

    private (int Width, int Height) DeviceSize()
    {
        float scale = ScaleFactor;
        Size<Pixels> size = ContentSize;
        return (Math.Max(1, (int)MathF.Round(size.Width.Value * scale)), Math.Max(1, (int)MathF.Round(size.Height.Value * scale)));
    }

    /// <summary>The next frame request's options: forced once after a fall back to software (Rust's <c>force_render</c>).</summary>
    private RequestFrameOptions NextFrameOptions()
    {
        bool force = _forceRender;
        _forceRender = false;
        return new RequestFrameOptions { ForceRender = force };
    }

    private void DisposeMetal()
    {
        if (_metal is { } metal)
        {
            _metal = null;
            metal.Dispose();
        }
    }

    private struct ObjcSuper
    {
        public nint Receiver;
        public nint SuperClass;
    }

    /// <summary>GpuiView's <c>makeBackingLayer</c>: the window's CAMetalLayer, or NSView's own layer without one.</summary>
    [UnmanagedCallersOnly]
    private static nint MakeBackingLayer(nint self, nint sel)
    {
        if (s_backingLayers.TryGetValue(self, out nint layer))
        {
            return layer;
        }
        var super = new ObjcSuper { Receiver = self, SuperClass = ObjC.Class("NSView") };
        // SAFETY: objc_msgSendSuper with a stack objc_super for NSView's implementation, which returns a layer (+0).
        return ((delegate* unmanaged<ObjcSuper*, nint, nint>)s_msgSendSuper)(&super, sel);
    }
}
