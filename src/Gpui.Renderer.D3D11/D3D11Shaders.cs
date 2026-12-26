using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Gpui.Renderer.D3D11.Interop;

namespace Gpui.Renderer.D3D11;

/// <summary>The shader programs of shaders.hlsl: a vertex and a fragment entry point each.</summary>
internal enum ShaderProgram : byte
{
    Quad,
    OpaqueQuad,
    Shadow,
    Path,
    Underline,
    MonochromeSprite,
    SubpixelSprite,
    PolychromeSprite,
    // Port-only filter passes: filter_vertex with one of these fragments.
    FilterBlur,
    FilterMatrix,
    FilterShadow,
    FilterOver,
    FilterCopy,
    FilterMask,
}

/// <summary>
/// Compiles shaders.hlsl with <c>D3DCompile</c> from <c>d3dcompiler_47.dll</c>, which every Windows since 8.1 ships.
/// </summary>
/// <remarks>
/// Rust compiles the HLSL at build time with the Windows SDK's <c>fxc.exe</c> (build.rs) and embeds the bytecode; the
/// port builds on Linux, where neither fxc nor any DXBC compiler is available, so it embeds the HLSL source and
/// compiles it once per process instead, with fxc's own compiler library and the same profiles (<c>vs_4_1</c>,
/// <c>ps_4_1</c>) and optimization level (<c>/O3</c>; <c>/Od /Zi</c> with <c>GPUI_D3D11_SHADER_DEBUG=1</c>).
/// </remarks>
internal static class D3D11Shaders
{
    public const string VertexProfile = "vs_4_1";
    public const string FragmentProfile = "ps_4_1";

    /// <summary>Every program, in <see cref="ShaderProgram"/> order.</summary>
    public static ReadOnlySpan<ShaderProgram> Programs =>
    [
        ShaderProgram.Quad, ShaderProgram.OpaqueQuad, ShaderProgram.Shadow, ShaderProgram.Path, ShaderProgram.Underline,
        ShaderProgram.MonochromeSprite, ShaderProgram.SubpixelSprite, ShaderProgram.PolychromeSprite, ShaderProgram.FilterBlur,
        ShaderProgram.FilterMatrix, ShaderProgram.FilterShadow, ShaderProgram.FilterOver, ShaderProgram.FilterCopy, ShaderProgram.FilterMask,
    ];

    /// <summary>The program's vertex entry point (the original's <c>{module}_vertex</c>).</summary>
    public static string VertexEntryPoint(ShaderProgram program) => program switch
    {
        ShaderProgram.Quad => "quad_vertex",
        ShaderProgram.OpaqueQuad => "opaque_quad_vertex",
        ShaderProgram.Shadow => "shadow_vertex",
        ShaderProgram.Path => "path_vertex",
        ShaderProgram.Underline => "underline_vertex",
        ShaderProgram.MonochromeSprite => "monochrome_sprite_vertex",
        ShaderProgram.SubpixelSprite => "subpixel_sprite_vertex",
        ShaderProgram.PolychromeSprite => "polychrome_sprite_vertex",
        ShaderProgram.FilterBlur or ShaderProgram.FilterMatrix or ShaderProgram.FilterShadow or ShaderProgram.FilterOver
            or ShaderProgram.FilterCopy or ShaderProgram.FilterMask => "filter_vertex",
    };

    /// <summary>The program's fragment entry point (the original's <c>{module}_fragment</c>).</summary>
    public static string FragmentEntryPoint(ShaderProgram program) => program switch
    {
        ShaderProgram.Quad => "quad_fragment",
        ShaderProgram.OpaqueQuad => "opaque_quad_fragment",
        ShaderProgram.Shadow => "shadow_fragment",
        ShaderProgram.Path => "path_fragment",
        ShaderProgram.Underline => "underline_fragment",
        ShaderProgram.MonochromeSprite => "monochrome_sprite_fragment",
        ShaderProgram.SubpixelSprite => "subpixel_sprite_fragment",
        ShaderProgram.PolychromeSprite => "polychrome_sprite_fragment",
        ShaderProgram.FilterBlur => "filter_blur_fragment",
        ShaderProgram.FilterMatrix => "filter_matrix_fragment",
        ShaderProgram.FilterShadow => "filter_shadow_fragment",
        ShaderProgram.FilterOver => "filter_over_fragment",
        ShaderProgram.FilterCopy => "filter_copy_fragment",
        ShaderProgram.FilterMask => "filter_mask_fragment",
    };

    /// <summary>The HLSL source (an embedded resource).</summary>
    public static byte[] Source { get; } = LoadSource();

    private static byte[] LoadSource()
    {
        using Stream stream = typeof(D3D11Shaders).Assembly.GetManifestResourceStream("Gpui.Renderer.D3D11.shaders.hlsl")
            ?? throw new InvalidOperationException("shaders.hlsl is not embedded in Gpui.Renderer.D3D11.");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static readonly Lock s_lock = new();
    private static CompiledShaders? s_compiled;

    /// <summary>The bytecode of every entry point, compiled on first use and kept for the process (devices are recreated after loss; the bytecode isn't device specific).</summary>
    [SupportedOSPlatform("windows")]
    public static CompiledShaders Compiled()
    {
        lock (s_lock)
        {
            return s_compiled ??= CompileAll();
        }
    }

    [SupportedOSPlatform("windows")]
    private static CompiledShaders CompileAll()
    {
        bool debug = Environment.GetEnvironmentVariable("GPUI_D3D11_SHADER_DEBUG") == "1";
        var vertex = new byte[Programs.Length][];
        var fragment = new byte[Programs.Length][];
        byte[]? filterVertex = null;
        foreach (ShaderProgram program in Programs)
        {
            string vertexEntry = VertexEntryPoint(program);
            vertex[(int)program] = vertexEntry == "filter_vertex"
                ? filterVertex ??= Compile(vertexEntry, VertexProfile, debug)
                : Compile(vertexEntry, VertexProfile, debug);
            fragment[(int)program] = Compile(FragmentEntryPoint(program), FragmentProfile, debug);
        }
        return new CompiledShaders(vertex, fragment);
    }

    [SupportedOSPlatform("windows")]
    private static unsafe byte[] Compile(string entryPoint, string profile, bool debug)
    {
        byte[] source = Source;
        Span<byte> entry = stackalloc byte[64];
        Span<byte> target = stackalloc byte[16];
        entry[Encoding.ASCII.GetBytes(entryPoint, entry)] = 0;
        target[Encoding.ASCII.GetBytes(profile, target)] = 0;
        ReadOnlySpan<byte> name = "shaders.hlsl\0"u8;
        uint flags = debug ? D3D11Api.D3DCompileDebug | D3D11Api.D3DCompileSkipOptimization : D3D11Api.D3DCompileOptimizationLevel3;
        ID3DBlob* code = null;
        ID3DBlob* errors = null;
        int hr;
        fixed (byte* src = source)
        fixed (byte* namePtr = name)
        fixed (byte* entryPtr = entry)
        fixed (byte* targetPtr = target)
        {
            // SAFETY: every pointer is pinned for the call; the blobs it returns are released below.
            hr = D3D11Api.D3DCompile(src, (nuint)source.Length, namePtr, null, null, entryPtr, targetPtr, flags, 0, (void**)&code, (void**)&errors);
        }
        try
        {
            if (hr < 0 || code is null)
            {
                string message = errors is null
                    ? ""
                    : Marshal.PtrToStringAnsi((nint)Blob.GetBufferPointer(errors), (int)Blob.GetBufferSize(errors)) ?? "";
                throw new D3D11Exception($"Compiling {entryPoint} ({profile}) failed: {message.TrimEnd('\0', '\n')}", hr);
            }
            // SAFETY: the blob holds GetBufferSize bytes at GetBufferPointer until released.
            return new ReadOnlySpan<byte>(Blob.GetBufferPointer(code), (int)Blob.GetBufferSize(code)).ToArray();
        }
        finally
        {
            Com.Release(ref code);
            Com.Release(ref errors);
        }
    }
}

/// <summary>DXBC bytecode by <see cref="ShaderProgram"/>.</summary>
internal sealed class CompiledShaders(byte[][] vertex, byte[][] fragment)
{
    public byte[] Vertex(ShaderProgram program) => vertex[(int)program];

    public byte[] Fragment(ShaderProgram program) => fragment[(int)program];
}
