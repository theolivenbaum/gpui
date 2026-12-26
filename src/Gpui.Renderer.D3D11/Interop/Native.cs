using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gpui.Renderer.D3D11.Interop;

/// <summary>A failed Direct3D/DXGI/DirectComposition call.</summary>
public sealed class D3D11Exception(string message, int hresult) : Exception($"{message} (HRESULT 0x{hresult:X8})")
{
    public int Code { get; } = hresult;

    /// <summary>The device was removed or reset (driver update, TDR, adapter unplugged): recreate it.</summary>
    public bool IsDeviceLost => Code is HResults.DxgiErrorDeviceRemoved or HResults.DxgiErrorDeviceReset or HResults.DxgiErrorDeviceHung;
}

internal static class HResults
{
    public const int Ok = 0;
    public const int DxgiErrorNotFound = unchecked((int)0x887A0002);
    public const int DxgiErrorDeviceRemoved = unchecked((int)0x887A0005);
    public const int DxgiErrorDeviceHung = unchecked((int)0x887A0006);
    public const int DxgiErrorDeviceReset = unchecked((int)0x887A0007);
    public const int DxgiErrorInvalidCall = unchecked((int)0x887A0001);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Check(this int hr, string what)
    {
        if (hr < 0)
        {
            throw new D3D11Exception(what, hr);
        }
    }
}

/// <summary>Interface ids (the GUIDs of d3d11.h, dxgi1_2.h, dcomp.h and d3dcommon.h).</summary>
internal static class Iid
{
    public static readonly Guid IdxgiFactory2 = new(0x50c83a1c, 0xe072, 0x4c48, 0x87, 0xb0, 0x36, 0x30, 0xfa, 0x36, 0xa6, 0xd0);
    public static readonly Guid IdxgiAdapter1 = new(0x29038f61, 0x3839, 0x4626, 0x91, 0xfd, 0x08, 0x68, 0x79, 0x01, 0x1a, 0x05);
    public static readonly Guid IdxgiDevice = new(0x54ec77fa, 0x1377, 0x44e6, 0x8c, 0x32, 0x88, 0xfd, 0x5f, 0x44, 0xc8, 0x4c);
    public static readonly Guid IdxgiInfoQueue = new(0xd67441c7, 0x672a, 0x476f, 0x9e, 0x82, 0xcd, 0x55, 0xb4, 0x49, 0x49, 0xce);
    public static readonly Guid Id3d11Texture2D = new(0x6f15aaf2, 0xd208, 0x4e89, 0x9a, 0xb4, 0x48, 0x95, 0x35, 0xd3, 0x4f, 0x9c);
    public static readonly Guid Id3d11DeviceContext1 = new(0xbb2c6faa, 0xb5fb, 0x4082, 0x8e, 0x6b, 0x38, 0x8b, 0x8c, 0xfa, 0x90, 0xe1);
    public static readonly Guid IdCompositionDevice = new(0xc37ea93a, 0xe7aa, 0x450d, 0xb1, 0x6f, 0x97, 0x46, 0xcb, 0x04, 0x07, 0xf3);
}

internal static class DxgiFormat
{
    public const uint Unknown = 0;
    public const uint R8G8B8A8Unorm = 28;
    public const uint D32Float = 40;
    public const uint R8Unorm = 61;
    public const uint B8G8R8A8Unorm = 87;
}

internal static class D3D11Const
{
    public const uint SdkVersion = 7;
    public const uint DriverTypeUnknown = 0;
    public const uint DriverTypeWarp = 5;
    public const uint CreateDeviceBgraSupport = 0x20;
    public const uint CreateDeviceDebug = 0x2;
    public const uint FeatureLevel10_1 = 0xa100;
    public const uint FeatureLevel11_0 = 0xb000;
    public const uint FeatureLevel11_1 = 0xb100;
    public const uint FeatureD3D10XHardwareOptions = 4;

    public const uint UsageDefault = 0;
    public const uint UsageDynamic = 2;
    public const uint UsageStaging = 3;
    public const uint BindConstantBuffer = 0x4;
    public const uint BindShaderResource = 0x8;
    public const uint BindRenderTarget = 0x20;
    public const uint BindDepthStencil = 0x40;
    public const uint CpuAccessWrite = 0x10000;
    public const uint CpuAccessRead = 0x20000;
    public const uint ResourceMiscBufferStructured = 0x40;
    public const uint MapRead = 1;
    public const uint MapWriteDiscard = 4;
    public const uint ClearDepth = 1;

    public const uint PrimitiveTopologyTriangleStrip = 5;
    public const uint FillSolid = 3;
    public const uint CullNone = 1;
    public const uint FilterMinMagMipLinear = 0x15;
    public const uint TextureAddressClamp = 3;
    public const uint ComparisonNever = 1;
    public const uint ComparisonGreater = 5;
    public const uint ComparisonAlways = 8;
    public const uint DepthWriteMaskZero = 0;
    public const uint DepthWriteMaskAll = 1;
    public const uint StencilOpKeep = 1;

    public const uint BlendZero = 1;
    public const uint BlendOne = 2;
    public const uint BlendSrcAlpha = 5;
    public const uint BlendInvSrcAlpha = 6;
    public const uint BlendSrc1Color = 16;
    public const uint BlendInvSrc1Color = 17;
    public const uint BlendOpAdd = 1;
    public const byte ColorWriteEnableRgb = 0x7;
    public const byte ColorWriteEnableAll = 0xF;

    /// <summary>D3D11_REQ_TEXTURE2D_U_OR_V_DIMENSION (feature level 11; 10.1 allows 8192).</summary>
    public const int MaxTextureDimension = 16384;
}

internal static class DxgiConst
{
    public const uint UsageRenderTargetOutput = 0x20;
    public const uint ScalingStretch = 0;
    public const uint ScalingNone = 1;
    public const uint SwapEffectFlipSequential = 3;
    public const uint AlphaModeUnspecified = 0;
    public const uint AlphaModePremultiplied = 1;
    public const uint AlphaModeIgnore = 3;
    public const uint MwaNoAltEnter = 0x2;
    public const uint AdapterFlagSoftware = 0x2;
    public const uint CreateFactoryDebug = 0x1;
    public const int BufferCount = 3;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DXGI_SAMPLE_DESC
{
    public uint Count;
    public uint Quality;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11_TEXTURE2D_DESC
{
    public uint Width;
    public uint Height;
    public uint MipLevels;
    public uint ArraySize;
    public uint Format;
    public DXGI_SAMPLE_DESC SampleDesc;
    public uint Usage;
    public uint BindFlags;
    public uint CPUAccessFlags;
    public uint MiscFlags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11_BUFFER_DESC
{
    public uint ByteWidth;
    public uint Usage;
    public uint BindFlags;
    public uint CPUAccessFlags;
    public uint MiscFlags;
    public uint StructureByteStride;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct D3D11_SUBRESOURCE_DATA
{
    public void* pSysMem;
    public uint SysMemPitch;
    public uint SysMemSlicePitch;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct D3D11_MAPPED_SUBRESOURCE
{
    public void* pData;
    public uint RowPitch;
    public uint DepthPitch;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11_VIEWPORT
{
    public float TopLeftX;
    public float TopLeftY;
    public float Width;
    public float Height;
    public float MinDepth;
    public float MaxDepth;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11_RECT
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11_BOX
{
    public uint Left;
    public uint Top;
    public uint Front;
    public uint Right;
    public uint Bottom;
    public uint Back;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11_RENDER_TARGET_BLEND_DESC
{
    public int BlendEnable;
    public uint SrcBlend;
    public uint DestBlend;
    public uint BlendOp;
    public uint SrcBlendAlpha;
    public uint DestBlendAlpha;
    public uint BlendOpAlpha;
    public byte RenderTargetWriteMask;
}

[InlineArray(8)]
internal struct RenderTargetBlendDescs
{
    private D3D11_RENDER_TARGET_BLEND_DESC _element;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11_BLEND_DESC
{
    public int AlphaToCoverageEnable;
    public int IndependentBlendEnable;
    public RenderTargetBlendDescs RenderTarget;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11_DEPTH_STENCILOP_DESC
{
    public uint StencilFailOp;
    public uint StencilDepthFailOp;
    public uint StencilPassOp;
    public uint StencilFunc;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11_DEPTH_STENCIL_DESC
{
    public int DepthEnable;
    public uint DepthWriteMask;
    public uint DepthFunc;
    public int StencilEnable;
    public byte StencilReadMask;
    public byte StencilWriteMask;
    public D3D11_DEPTH_STENCILOP_DESC FrontFace;
    public D3D11_DEPTH_STENCILOP_DESC BackFace;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11_RASTERIZER_DESC
{
    public uint FillMode;
    public uint CullMode;
    public int FrontCounterClockwise;
    public int DepthBias;
    public float DepthBiasClamp;
    public float SlopeScaledDepthBias;
    public int DepthClipEnable;
    public int ScissorEnable;
    public int MultisampleEnable;
    public int AntialiasedLineEnable;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct D3D11_SAMPLER_DESC
{
    public uint Filter;
    public uint AddressU;
    public uint AddressV;
    public uint AddressW;
    public float MipLODBias;
    public uint MaxAnisotropy;
    public uint ComparisonFunc;
    public fixed float BorderColor[4];
    public float MinLOD;
    public float MaxLOD;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DXGI_SWAP_CHAIN_DESC1
{
    public uint Width;
    public uint Height;
    public uint Format;
    public int Stereo;
    public DXGI_SAMPLE_DESC SampleDesc;
    public uint BufferUsage;
    public uint BufferCount;
    public uint Scaling;
    public uint SwapEffect;
    public uint AlphaMode;
    public uint Flags;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct DXGI_ADAPTER_DESC1
{
    public fixed char Description[128];
    public uint VendorId;
    public uint DeviceId;
    public uint SubSysId;
    public uint Revision;
    public nuint DedicatedVideoMemory;
    public nuint DedicatedSystemMemory;
    public nuint SharedSystemMemory;
    public uint AdapterLuidLow;
    public int AdapterLuidHigh;
    public uint Flags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11_FEATURE_DATA_D3D10_X_HARDWARE_OPTIONS
{
    public int ComputeShadersPlusRawAndStructuredBuffersViaShader4x;
}

[SupportedOSPlatform("windows")]
internal static unsafe partial class D3D11Api
{
    [LibraryImport("d3d11.dll")]
    public static partial int D3D11CreateDevice(void* adapter, uint driverType, nint software, uint flags, uint* featureLevels, uint featureLevelCount,
        uint sdkVersion, void** device, uint* featureLevel, void** immediateContext);

    [LibraryImport("dxgi.dll")]
    public static partial int CreateDXGIFactory2(uint flags, Guid* riid, void** factory);

    [LibraryImport("dxgi.dll")]
    public static partial int DXGIGetDebugInterface1(uint flags, Guid* riid, void** debug);

    [LibraryImport("dcomp.dll")]
    public static partial int DCompositionCreateDevice(void* dxgiDevice, Guid* iid, void** device);

    /// <summary>The HLSL compiler that ships with Windows (since 8.1).</summary>
    [LibraryImport("d3dcompiler_47.dll")]
    public static partial int D3DCompile(void* source, nuint sourceSize, byte* sourceName, void* defines, void* include, byte* entryPoint,
        byte* target, uint flags1, uint flags2, void** code, void** errors);

    public const uint D3DCompileOptimizationLevel3 = 1 << 15;
    public const uint D3DCompileDebug = 1 << 0;
    public const uint D3DCompileSkipOptimization = 1 << 2;
}
