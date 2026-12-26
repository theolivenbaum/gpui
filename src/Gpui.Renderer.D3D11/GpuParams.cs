using System.Numerics;
using System.Runtime.InteropServices;

namespace Gpui.Renderer.D3D11;

/// <summary>
/// Text rendering preferences of the glyph shaders (Rust's <c>FontRenderingParams</c>): the gamma correction ratios
/// and enhanced contrasts of <c>apply_contrast_and_gamma_correction</c>, and whether the panel is BGR.
/// </summary>
public readonly record struct FontRenderingParams(Vector4 GammaRatios, float GrayscaleEnhancedContrast, float SubpixelEnhancedContrast, bool IsBgr)
{
    /// <summary>
    /// What the software and Vulkan renderers use (and Rust's headless renderer): gamma 1.8, grayscale contrast 1,
    /// subpixel contrast 0.5, RGB.
    /// </summary>
    public static FontRenderingParams Default { get; } = new(GammaCorrectionRatios(1.8f), 1f, 0.5f, false);

    /// <summary>Rust's <c>get_gamma_correction_ratios</c>, normalized as the shaders read them.</summary>
    public static Vector4 GammaCorrectionRatios(float gamma)
    {
        ReadOnlySpan<float> table =
        [
            0.0000f / 4f, 0.0000f / 4f, 0.0000f / 4f, 0.0000f / 4f, // gamma 1.0
            0.0166f / 4f, -0.0807f / 4f, 0.2227f / 4f, -0.0751f / 4f,
            0.0350f / 4f, -0.1760f / 4f, 0.4325f / 4f, -0.1370f / 4f,
            0.0543f / 4f, -0.2821f / 4f, 0.6302f / 4f, -0.1876f / 4f,
            0.0739f / 4f, -0.3963f / 4f, 0.8167f / 4f, -0.2287f / 4f,
            0.0933f / 4f, -0.5161f / 4f, 0.9926f / 4f, -0.2616f / 4f,
            0.1121f / 4f, -0.6395f / 4f, 1.1588f / 4f, -0.2877f / 4f,
            0.1300f / 4f, -0.7649f / 4f, 1.3159f / 4f, -0.3080f / 4f,
            0.1469f / 4f, -0.8911f / 4f, 1.4644f / 4f, -0.3234f / 4f, // gamma 1.8
            0.1627f / 4f, -1.0170f / 4f, 1.6051f / 4f, -0.3347f / 4f,
            0.1773f / 4f, -1.1420f / 4f, 1.7385f / 4f, -0.3426f / 4f,
            0.1908f / 4f, -1.2652f / 4f, 1.8650f / 4f, -0.3476f / 4f,
            0.2031f / 4f, -1.3864f / 4f, 1.9851f / 4f, -0.3501f / 4f, // gamma 2.2
        ];
        const float Norm13 = (float)(0x10000 / (255.0 * 255.0) * 4.0);
        const float Norm24 = (float)(0x100 / 255.0 * 4.0);
        int index = Math.Clamp((int)MathF.Round(gamma * 10f, MidpointRounding.AwayFromZero), 10, 22) - 10;
        ReadOnlySpan<float> r = table.Slice(index * 4, 4);
        return new(r[0] * Norm13, r[1] * Norm24, r[2] * Norm13, r[3] * Norm24);
    }
}

/// <summary><c>cbuffer GlobalParams : register(b0)</c> in shaders.hlsl (48 bytes; the original's layout, with its pad's first word holding the quad count).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GlobalParams
{
    public Vector4 GammaRatios;
    public Vector2 ViewportSize;
    public float GrayscaleEnhancedContrast;
    public float SubpixelEnhancedContrast;
    public uint IsBgr;
    public float DepthScale;
    public uint QuadCount;
    public uint Pad;
}

/// <summary><c>cbuffer BatchParams : register(b1)</c> in shaders.hlsl (16 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct BatchParams
{
    /// <summary>Added to <c>SV_InstanceID</c>, which doesn't include the draw's start instance.</summary>
    public uint StartIndex;
    /// <summary>The depth of a non-quad batch (port: the original collapses the viewport's depth range instead).</summary>
    public float Depth;
    public uint Pad0;
    public uint Pad1;
}

/// <summary>Port-only <c>cbuffer FilterParams : register(b2)</c> in shaders.hlsl (80 bytes, the Vulkan filter passes' push constants).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct FilterPassParams
{
    public Vector4 DstRect;
    public Vector2 DstSize;
    public int SrcDeltaX, SrcDeltaY;
    public int SrcX0, SrcY0, SrcX1, SrcY1;
    public uint Param0, Param1, Param2, Param3;
    public Vector4 Color;
}
