using System.Runtime.Versioning;
using Gpui.Renderer.Metal.Interop;

namespace Gpui.Renderer.Metal;

/// <summary>
/// The shader library and one render pipeline per primitive kind, for BGRA8Unorm targets with a Depth32Float depth
/// attachment (Rust's <c>build_pipeline_state</c> calls), plus the two depth states.
/// <para>
/// The library is compiled from the embedded MSL source at run time (Rust's <c>runtime_shaders</c> feature): Rust's
/// default build precompiles a metallib with <c>xcrun metal</c> in build.rs, which needs Xcode, and the port builds on
/// any OS. Fast math is off (<c>MTLMathModeSafe</c>, or <c>fastMathEnabled = NO</c> before macOS 15), so the shaders'
/// arithmetic matches the software renderer's.
/// </para>
/// <para>
/// Blending: the port's shaders output premultiplied color (as its Vulkan shaders), so color blends ONE,
/// ONE_MINUS_SOURCE_ALPHA, where Rust's straight-alpha shaders use SOURCE_ALPHA; alpha blends as in Rust. The opaque
/// pass doesn't blend. Subpixel sprites blend each channel by the second source (SOURCE1_COLOR, ONE_MINUS_SOURCE1_COLOR)
/// and write RGB only. Depth: cleared to 0, tested GREATER; the opaque pass writes it, everything else only tests.
/// </para>
/// </summary>
[SupportedOSPlatform("macos")]
[SupportedOSPlatform("ios")]
internal sealed class MetalPipelines : IDisposable
{
    private readonly nint _library;

    public MetalPipelines(MetalDevice device)
    {
        using var pool = new AutoreleasePool();
        nint deviceHandle = device.Handle;
        nint options = Objc.Send(Objc.Class("MTLCompileOptions"), Sel.New);
        if (Objc.SendReturnBool(options, Sel.RespondsToSelector, Sel.SetMathMode))
        {
            Objc.SendLong(options, Sel.SetMathMode, (long)MTLMathMode.Safe);
        }
        else
        {
            Objc.SendBool(options, Sel.SetFastMathEnabled, false);
        }
        _library = Objc.SendWithError(deviceHandle, Sel.NewLibraryWithSource, Objc.NSString(MetalShaderSource.Read()), options, out nint error);
        Objc.Release(options);
        if (_library == 0)
        {
            throw new MetalException("compiling the Metal shaders: " + Objc.ErrorText(error, "unknown error"));
        }
        OpaqueQuad = Build(deviceHandle, "opaque_quads", "opaque_quad_vertex", "opaque_quad_fragment", Blend.None);
        Shadow = Build(deviceHandle, "shadows", "shadow_vertex", "shadow_fragment", Blend.Premultiplied);
        Quad = Build(deviceHandle, "quads", "quad_vertex", "quad_fragment", Blend.Premultiplied);
        Path = Build(deviceHandle, "paths", "path_vertex", "path_fragment", Blend.Premultiplied);
        Underline = Build(deviceHandle, "underlines", "underline_vertex", "underline_fragment", Blend.Premultiplied);
        MonochromeSprite = Build(deviceHandle, "monochrome_sprites", "monochrome_sprite_vertex", "monochrome_sprite_fragment", Blend.Premultiplied);
        SubpixelSprite = Build(deviceHandle, "subpixel_sprites", "monochrome_sprite_vertex", "subpixel_sprite_fragment", Blend.Subpixel);
        PolychromeSprite = Build(deviceHandle, "polychrome_sprites", "polychrome_sprite_vertex", "polychrome_sprite_fragment", Blend.Premultiplied);
        FilterCopy = Build(deviceHandle, "filter_copy", "filter_vertex", "filter_copy_fragment", Blend.Filter);
        FilterBlur = Build(deviceHandle, "filter_blur", "filter_vertex", "filter_blur_fragment", Blend.Filter);
        FilterMatrix = Build(deviceHandle, "filter_matrix", "filter_vertex", "filter_matrix_fragment", Blend.Filter);
        FilterShadow = Build(deviceHandle, "filter_shadow", "filter_vertex", "filter_shadow_fragment", Blend.Filter);
        FilterOver = Build(deviceHandle, "filter_over", "filter_vertex", "filter_over_fragment", Blend.Filter);
        FilterMask = Build(deviceHandle, "filter_mask", "filter_vertex", "filter_mask_fragment", Blend.Filter);
        DepthWrite = BuildDepthState(deviceHandle, write: true);
        DepthTest = BuildDepthState(deviceHandle, write: false);
    }

    public nint OpaqueQuad { get; }
    public nint Shadow { get; }
    public nint Quad { get; }
    public nint Path { get; }
    public nint Underline { get; }
    public nint MonochromeSprite { get; }
    public nint SubpixelSprite { get; }
    public nint PolychromeSprite { get; }

    // Port-only filter passes (CSS filter, backdrop-filter, mask-image): no blending, no depth attachment.
    public nint FilterCopy { get; }
    public nint FilterBlur { get; }
    public nint FilterMatrix { get; }
    public nint FilterShadow { get; }
    public nint FilterOver { get; }
    public nint FilterMask { get; }

    /// <summary>GREATER, writing depth (the opaque pass).</summary>
    public nint DepthWrite { get; }

    /// <summary>GREATER, depth read-only (every other batch).</summary>
    public nint DepthTest { get; }

    public nint For(PrimitiveKind kind) => kind switch
    {
        PrimitiveKind.Shadow => Shadow,
        PrimitiveKind.Quad => Quad,
        PrimitiveKind.Path => Path,
        PrimitiveKind.Underline => Underline,
        PrimitiveKind.MonochromeSprite => MonochromeSprite,
        PrimitiveKind.SubpixelSprite => SubpixelSprite,
        PrimitiveKind.PolychromeSprite or PrimitiveKind.Effect or PrimitiveKind.Backdrop => PolychromeSprite,
    };

    private enum Blend : byte
    {
        None,
        Premultiplied,
        Subpixel,
        /// <summary>No blending and no depth attachment (filter passes into offscreen textures).</summary>
        Filter,
    }

    private nint Build(nint device, string label, string vertexName, string fragmentName, Blend blend)
    {
        nint vertexFn = Objc.Send(_library, Sel.NewFunctionWithName, Objc.NSString(vertexName));
        nint fragmentFn = Objc.Send(_library, Sel.NewFunctionWithName, Objc.NSString(fragmentName));
        if (vertexFn == 0 || fragmentFn == 0)
        {
            Release(vertexFn, fragmentFn);
            throw new MetalException($"locating shader functions {vertexName}/{fragmentName}");
        }
        nint descriptor = Objc.Send(Objc.Class("MTLRenderPipelineDescriptor"), Sel.New);
        Objc.SendVoid(descriptor, Sel.SetLabel, Objc.NSString(label));
        Objc.SendVoid(descriptor, Sel.SetVertexFunction, vertexFn);
        Objc.SendVoid(descriptor, Sel.SetFragmentFunction, fragmentFn);
        nint attachment = Objc.SendIndex(Objc.Send(descriptor, Sel.ColorAttachments), Sel.ObjectAtIndexedSubscript, 0);
        Objc.SendULong(attachment, Sel.SetPixelFormat, (ulong)MTLPixelFormat.BGRA8Unorm);
        Objc.SendBool(attachment, Sel.SetBlendingEnabled, blend is Blend.Premultiplied or Blend.Subpixel);
        Objc.SendULong(attachment, Sel.SetRgbBlendOperation, (ulong)MTLBlendOperation.Add);
        Objc.SendULong(attachment, Sel.SetAlphaBlendOperation, (ulong)MTLBlendOperation.Add);
        bool subpixel = blend == Blend.Subpixel;
        Objc.SendULong(attachment, Sel.SetSourceRgbBlendFactor, (ulong)(subpixel ? MTLBlendFactor.Source1Color : MTLBlendFactor.One));
        Objc.SendULong(attachment, Sel.SetDestinationRgbBlendFactor, (ulong)(subpixel ? MTLBlendFactor.OneMinusSource1Color : MTLBlendFactor.OneMinusSourceAlpha));
        Objc.SendULong(attachment, Sel.SetSourceAlphaBlendFactor, (ulong)MTLBlendFactor.One);
        Objc.SendULong(attachment, Sel.SetDestinationAlphaBlendFactor, (ulong)MTLBlendFactor.OneMinusSourceAlpha);
        Objc.SendULong(attachment, Sel.SetWriteMask, (ulong)(subpixel ? MTLColorWriteMask.Rgb : MTLColorWriteMask.All));
        if (blend != Blend.Filter)
        {
            Objc.SendULong(descriptor, Sel.SetDepthAttachmentPixelFormat, (ulong)MTLPixelFormat.Depth32Float);
        }
        nint state = Objc.SendWithError(device, Sel.NewRenderPipelineState, descriptor, out nint error);
        Objc.Release(descriptor);
        Release(vertexFn, fragmentFn);
        if (state == 0)
        {
            throw new MetalException($"creating the {label} render pipeline: " + Objc.ErrorText(error, "unknown error"));
        }
        return state;
    }

    private static nint BuildDepthState(nint device, bool write)
    {
        nint descriptor = Objc.Send(Objc.Class("MTLDepthStencilDescriptor"), Sel.New);
        Objc.SendULong(descriptor, Sel.SetDepthCompareFunction, (ulong)MTLCompareFunction.Greater);
        Objc.SendBool(descriptor, Sel.SetDepthWriteEnabled, write);
        nint state = Objc.Send(device, Sel.NewDepthStencilState, descriptor);
        Objc.Release(descriptor);
        return state != 0 ? state : throw new MetalException("creating depth stencil state");
    }

    private static void Release(nint a, nint b)
    {
        if (a != 0)
        {
            Objc.Release(a);
        }
        if (b != 0)
        {
            Objc.Release(b);
        }
    }

    public void Dispose()
    {
        foreach (nint state in (ReadOnlySpan<nint>)[OpaqueQuad, Shadow, Quad, Path, Underline, MonochromeSprite, SubpixelSprite, PolychromeSprite,
            FilterCopy, FilterBlur, FilterMatrix, FilterShadow, FilterOver, FilterMask, DepthWrite, DepthTest])
        {
            if (state != 0)
            {
                Objc.Release(state);
            }
        }
        Objc.Release(_library);
    }
}

/// <summary>The MSL source embedded in the assembly (Shaders/shaders.metal; MslSyntaxTests checks it).</summary>
internal static class MetalShaderSource
{
    public const string ResourceName = "Gpui.Renderer.Metal.shaders.metal";

    public static string Read()
    {
        using Stream stream = typeof(MetalShaderSource).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new MetalException("the Metal shader source is not embedded");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
