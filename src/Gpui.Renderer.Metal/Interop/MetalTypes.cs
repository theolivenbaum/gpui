using System.Runtime.InteropServices;

namespace Gpui.Renderer.Metal.Interop;

// Metal and Core Animation constants and structs, with the values of the SDK headers (MTLPixelFormat.h, MTLTexture.h,
// MTLResource.h, MTLRenderPass.h, MTLRenderPipeline.h, MTLDepthStencil.h, MTLCommandBuffer.h, CALayer.h). Structs
// passed by value through objc_msgSend have the C layout of their declarations (NSUInteger is nuint, CGFloat double).

internal enum MTLPixelFormat : ulong
{
    Invalid = 0,
    R8Unorm = 10,
    BGRA8Unorm = 80,
    Depth32Float = 252,
}

internal enum MTLStorageMode : ulong
{
    Shared = 0,
    Managed = 1,
    Private = 2,
    Memoryless = 3,
}

[Flags]
internal enum MTLResourceOptions : ulong
{
    CpuCacheModeWriteCombined = 1,
    StorageModeShared = (ulong)MTLStorageMode.Shared << 4,
    StorageModeManaged = (ulong)MTLStorageMode.Managed << 4,
    StorageModePrivate = (ulong)MTLStorageMode.Private << 4,
}

[Flags]
internal enum MTLTextureUsage : ulong
{
    ShaderRead = 1,
    ShaderWrite = 2,
    RenderTarget = 4,
}

internal enum MTLLoadAction : ulong
{
    DontCare = 0,
    Load = 1,
    Clear = 2,
}

internal enum MTLStoreAction : ulong
{
    DontCare = 0,
    Store = 1,
}

internal enum MTLPrimitiveType : ulong
{
    Triangle = 3,
    TriangleStrip = 4,
}

internal enum MTLCompareFunction : ulong
{
    Never = 0,
    Less = 1,
    Equal = 2,
    LessEqual = 3,
    Greater = 4,
    NotEqual = 5,
    GreaterEqual = 6,
    Always = 7,
}

internal enum MTLBlendFactor : ulong
{
    Zero = 0,
    One = 1,
    SourceAlpha = 4,
    OneMinusSourceAlpha = 5,
    Source1Color = 15,
    OneMinusSource1Color = 16,
}

internal enum MTLBlendOperation : ulong
{
    Add = 0,
}

[Flags]
internal enum MTLColorWriteMask : ulong
{
    None = 0,
    Alpha = 1,
    Blue = 2,
    Green = 4,
    Red = 8,
    Rgb = Red | Green | Blue,
    All = Rgb | Alpha,
}

internal enum MTLGpuFamily : long
{
    Apple1 = 1001,
    Mac2 = 2002,
}

internal enum MTLCommandBufferStatus : ulong
{
    NotEnqueued = 0,
    Enqueued = 1,
    Committed = 2,
    Scheduled = 3,
    Completed = 4,
    Error = 5,
}

/// <summary><c>MTLMathMode</c> (macOS 15): <c>Safe</c> is IEEE 754 arithmetic, what <c>fastMathEnabled = NO</c> was.</summary>
internal enum MTLMathMode : long
{
    Safe = 0,
    Relaxed = 1,
    Fast = 2,
}

[Flags]
internal enum CAAutoresizingMask : uint
{
    WidthSizable = 1 << 1,
    HeightSizable = 1 << 4,
}

[StructLayout(LayoutKind.Sequential)]
internal struct MTLViewport
{
    public double OriginX;
    public double OriginY;
    public double Width;
    public double Height;
    public double ZNear;
    public double ZFar;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MTLClearColor(double red, double green, double blue, double alpha)
{
    public double Red = red;
    public double Green = green;
    public double Blue = blue;
    public double Alpha = alpha;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MTLOrigin(nuint x, nuint y, nuint z)
{
    public nuint X = x;
    public nuint Y = y;
    public nuint Z = z;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MTLSize(nuint width, nuint height, nuint depth)
{
    public nuint Width = width;
    public nuint Height = height;
    public nuint Depth = depth;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MTLRegion(MTLOrigin origin, MTLSize size)
{
    public MTLOrigin Origin = origin;
    public MTLSize Size = size;

    public static MTLRegion Rect(int x, int y, int width, int height) =>
        new(new MTLOrigin((nuint)x, (nuint)y, 0), new MTLSize((nuint)width, (nuint)height, 1));
}

[StructLayout(LayoutKind.Sequential)]
internal struct MTLScissorRect(nuint x, nuint y, nuint width, nuint height)
{
    public nuint X = x;
    public nuint Y = y;
    public nuint Width = width;
    public nuint Height = height;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NSRange(nuint location, nuint length)
{
    public nuint Location = location;
    public nuint Length = length;
}

[StructLayout(LayoutKind.Sequential)]
internal struct CGSize(double width, double height)
{
    public double Width = width;
    public double Height = height;
}
