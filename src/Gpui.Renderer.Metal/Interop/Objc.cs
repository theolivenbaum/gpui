using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Gpui.Renderer.Metal.Interop;

/// <summary>
/// The Objective-C runtime calls the renderer makes, as Gpui.Platform.MacOS's <c>ObjC</c> does them: each message shape
/// is a function pointer cast of <c>objc_msgSend</c> (the documented way to call it from C), and selectors are
/// registered once (<see cref="Sel"/>) so frames don't hash strings. Objects returned by <c>new…</c>, <c>alloc</c> and
/// <c>copy</c> methods are owned (+1) and released with <see cref="Release"/>; the rest are autoreleased and live until
/// the enclosing <see cref="AutoreleasePool"/> drains, unless retained.
/// </summary>
[SupportedOSPlatform("macos")]
[SupportedOSPlatform("ios")]
internal static unsafe partial class Objc
{
    private const string Lib = "/usr/lib/libobjc.A.dylib";

    [LibraryImport(Lib)] private static partial nint objc_getClass(byte* name);
    [LibraryImport(Lib)] private static partial nint sel_registerName(byte* name);
    [LibraryImport(Lib)] public static partial nint objc_autoreleasePoolPush();
    [LibraryImport(Lib)] public static partial void objc_autoreleasePoolPop(nint pool);
    [LibraryImport(Lib, EntryPoint = "objc_retain")] public static partial nint Retain(nint obj);
    [LibraryImport(Lib, EntryPoint = "objc_release")] public static partial void Release(nint obj);

    private static readonly nint s_lib = NativeLibrary.Load(Lib);
    private static readonly nint s_msgSend = NativeLibrary.GetExport(s_lib, "objc_msgSend");

    public static nint MsgSend => s_msgSend;

    public static nint Class(string name)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(name + "\0");
        fixed (byte* p = bytes)
        {
            return objc_getClass(p);
        }
    }

    public static nint Register(string selector)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(selector + "\0");
        fixed (byte* p = bytes)
        {
            return sel_registerName(p);
        }
    }

    public static nint NSString(string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value + "\0");
        fixed (byte* p = bytes)
        {
            // SAFETY: stringWithUTF8String: copies the NUL-terminated bytes; the result is autoreleased.
            return ((delegate* unmanaged<nint, nint, byte*, nint>)s_msgSend)(Class("NSString"), Sel.StringWithUtf8String, p);
        }
    }

    public static string? ToManagedString(nint nsString)
    {
        if (nsString == 0)
        {
            return null;
        }
        nint utf8 = Send(nsString, Sel.Utf8String);
        return utf8 == 0 ? null : Marshal.PtrToStringUTF8(utf8);
    }

    /// <summary>An <c>NSError</c>'s <c>localizedDescription</c>, or <paramref name="fallback"/> without one.</summary>
    public static string ErrorText(nint error, string fallback) =>
        error == 0 ? fallback : ToManagedString(Send(error, Sel.LocalizedDescription)) ?? fallback;

    // ---- Message shapes ------------------------------------------------------------------------

    public static nint Send(nint receiver, nint sel) =>
        ((delegate* unmanaged<nint, nint, nint>)s_msgSend)(receiver, sel);

    public static nint Send(nint receiver, nint sel, nint a) =>
        ((delegate* unmanaged<nint, nint, nint, nint>)s_msgSend)(receiver, sel, a);

    public static nint Send(nint receiver, nint sel, nint a, nint b) =>
        ((delegate* unmanaged<nint, nint, nint, nint, nint>)s_msgSend)(receiver, sel, a, b);

    public static nint SendIndex(nint receiver, nint sel, nuint index) =>
        ((delegate* unmanaged<nint, nint, nuint, nint>)s_msgSend)(receiver, sel, index);

    public static nint SendWithError(nint receiver, nint sel, nint a, out nint error)
    {
        nint e = 0;
        // SAFETY: e is a stack local the callee writes an autoreleased NSError into.
        nint result = ((delegate* unmanaged<nint, nint, nint, nint*, nint>)s_msgSend)(receiver, sel, a, &e);
        error = e;
        return result;
    }

    public static nint SendWithError(nint receiver, nint sel, nint a, nint b, out nint error)
    {
        nint e = 0;
        // SAFETY: as above.
        nint result = ((delegate* unmanaged<nint, nint, nint, nint, nint*, nint>)s_msgSend)(receiver, sel, a, b, &e);
        error = e;
        return result;
    }

    public static void SendVoid(nint receiver, nint sel) =>
        ((delegate* unmanaged<nint, nint, void>)s_msgSend)(receiver, sel);

    public static void SendVoid(nint receiver, nint sel, nint a) =>
        ((delegate* unmanaged<nint, nint, nint, void>)s_msgSend)(receiver, sel, a);

    public static void SendULong(nint receiver, nint sel, ulong value) =>
        ((delegate* unmanaged<nint, nint, ulong, void>)s_msgSend)(receiver, sel, value);

    public static void SendLong(nint receiver, nint sel, long value) =>
        ((delegate* unmanaged<nint, nint, long, void>)s_msgSend)(receiver, sel, value);

    public static void SendBool(nint receiver, nint sel, bool value) =>
        ((delegate* unmanaged<nint, nint, byte, void>)s_msgSend)(receiver, sel, value ? (byte)1 : (byte)0);

    public static void SendDouble(nint receiver, nint sel, double value) =>
        ((delegate* unmanaged<nint, nint, double, void>)s_msgSend)(receiver, sel, value);

    public static void SendSize(nint receiver, nint sel, CGSize value) =>
        ((delegate* unmanaged<nint, nint, CGSize, void>)s_msgSend)(receiver, sel, value);

    public static void SendRange(nint receiver, nint sel, NSRange value) =>
        ((delegate* unmanaged<nint, nint, NSRange, void>)s_msgSend)(receiver, sel, value);

    public static void SendViewport(nint receiver, nint sel, MTLViewport value) =>
        ((delegate* unmanaged<nint, nint, MTLViewport, void>)s_msgSend)(receiver, sel, value);

    public static void SendScissor(nint receiver, nint sel, MTLScissorRect value) =>
        ((delegate* unmanaged<nint, nint, MTLScissorRect, void>)s_msgSend)(receiver, sel, value);

    public static void SendClearColor(nint receiver, nint sel, MTLClearColor value) =>
        ((delegate* unmanaged<nint, nint, MTLClearColor, void>)s_msgSend)(receiver, sel, value);

    public static bool SendReturnBool(nint receiver, nint sel) =>
        ((delegate* unmanaged<nint, nint, byte>)s_msgSend)(receiver, sel) != 0;

    public static bool SendReturnBool(nint receiver, nint sel, nint a) =>
        ((delegate* unmanaged<nint, nint, nint, byte>)s_msgSend)(receiver, sel, a) != 0;

    public static bool SendReturnBool(nint receiver, nint sel, long a) =>
        ((delegate* unmanaged<nint, nint, long, byte>)s_msgSend)(receiver, sel, a) != 0;

    public static nuint SendReturnUInt(nint receiver, nint sel) =>
        ((delegate* unmanaged<nint, nint, nuint>)s_msgSend)(receiver, sel);

    /// <summary>CGSize is two doubles: returned in registers on arm64 (HFA) and x86-64 (SSE class), never via stret.</summary>
    public static CGSize SendReturnSize(nint receiver, nint sel) =>
        ((delegate* unmanaged<nint, nint, CGSize>)s_msgSend)(receiver, sel);

    // setVertexBuffer:offset:atIndex: / setFragmentBuffer:offset:atIndex:
    public static void SendBuffer(nint encoder, nint sel, nint buffer, nuint offset, nuint index) =>
        ((delegate* unmanaged<nint, nint, nint, nuint, nuint, void>)s_msgSend)(encoder, sel, buffer, offset, index);

    // setVertexBytes:length:atIndex: / setFragmentBytes:length:atIndex:
    public static void SendBytes(nint encoder, nint sel, void* bytes, nuint length, nuint index) =>
        ((delegate* unmanaged<nint, nint, void*, nuint, nuint, void>)s_msgSend)(encoder, sel, bytes, length, index);

    // setVertexTexture:atIndex: / setFragmentTexture:atIndex: / objectAtIndexedSubscript-style (id, NSUInteger)
    public static void SendObjectIndex(nint encoder, nint sel, nint obj, nuint index) =>
        ((delegate* unmanaged<nint, nint, nint, nuint, void>)s_msgSend)(encoder, sel, obj, index);

    // drawPrimitives:vertexStart:vertexCount:instanceCount:baseInstance:
    public static void SendDraw(nint encoder, nint sel, MTLPrimitiveType type, nuint vertexStart, nuint vertexCount, nuint instanceCount, nuint baseInstance) =>
        ((delegate* unmanaged<nint, nint, ulong, nuint, nuint, nuint, nuint, void>)s_msgSend)(encoder, sel, (ulong)type, vertexStart, vertexCount, instanceCount, baseInstance);

    // copyFromTexture:sourceSlice:sourceLevel:sourceOrigin:sourceSize:toTexture:destinationSlice:destinationLevel:destinationOrigin:
    public static void SendCopyTexture(nint blit, nint source, MTLOrigin sourceOrigin, MTLSize size, nint destination, MTLOrigin destinationOrigin) =>
        ((delegate* unmanaged<nint, nint, nint, nuint, nuint, MTLOrigin, MTLSize, nint, nuint, nuint, MTLOrigin, void>)s_msgSend)(
            blit, Sel.CopyFromTexture, source, 0, 0, sourceOrigin, size, destination, 0, 0, destinationOrigin);

    // newBufferWithLength:options:
    public static nint SendNewBuffer(nint device, nuint length, MTLResourceOptions options) =>
        ((delegate* unmanaged<nint, nint, nuint, ulong, nint>)s_msgSend)(device, Sel.NewBufferWithLengthOptions, length, (ulong)options);

    // texture2DDescriptorWithPixelFormat:width:height:mipmapped:
    public static nint SendTextureDescriptor(MTLPixelFormat format, nuint width, nuint height) =>
        ((delegate* unmanaged<nint, nint, ulong, nuint, nuint, byte, nint>)s_msgSend)(Class("MTLTextureDescriptor"), Sel.Texture2DDescriptor, (ulong)format, width, height, 0);

    // replaceRegion:mipmapLevel:withBytes:bytesPerRow:
    public static void SendReplaceRegion(nint texture, MTLRegion region, void* bytes, nuint bytesPerRow) =>
        ((delegate* unmanaged<nint, nint, MTLRegion, nuint, void*, nuint, void>)s_msgSend)(texture, Sel.ReplaceRegion, region, 0, bytes, bytesPerRow);

    // getBytes:bytesPerRow:fromRegion:mipmapLevel:
    public static void SendGetBytes(nint texture, void* bytes, nuint bytesPerRow, MTLRegion region) =>
        ((delegate* unmanaged<nint, nint, void*, nuint, MTLRegion, nuint, void>)s_msgSend)(texture, Sel.GetBytes, bytes, bytesPerRow, region, 0);
}

/// <summary>An autorelease pool scope (<c>@autoreleasepool</c>): frames encoded outside AppKit's event loop need one.</summary>
[SupportedOSPlatform("macos")]
[SupportedOSPlatform("ios")]
internal readonly ref struct AutoreleasePool
{
    private readonly nint _pool;

    public AutoreleasePool() => _pool = Objc.objc_autoreleasePoolPush();

    public void Dispose() => Objc.objc_autoreleasePoolPop(_pool);
}

/// <summary>The selectors the renderer sends, registered once.</summary>
[SupportedOSPlatform("macos")]
[SupportedOSPlatform("ios")]
internal static class Sel
{
    public static readonly nint Alloc = Objc.Register("alloc");
    public static readonly nint Init = Objc.Register("init");
    public static readonly nint New = Objc.Register("new");
    public static readonly nint Count = Objc.Register("count");
    public static readonly nint ObjectAtIndex = Objc.Register("objectAtIndex:");
    public static readonly nint ObjectAtIndexedSubscript = Objc.Register("objectAtIndexedSubscript:");
    public static readonly nint RespondsToSelector = Objc.Register("respondsToSelector:");
    public static readonly nint StringWithUtf8String = Objc.Register("stringWithUTF8String:");
    public static readonly nint Utf8String = Objc.Register("UTF8String");
    public static readonly nint LocalizedDescription = Objc.Register("localizedDescription");
    public static readonly nint ProcessInfo = Objc.Register("processInfo");
    public static readonly nint OperatingSystemVersionString = Objc.Register("operatingSystemVersionString");

    // MTLDevice
    public static readonly nint Name = Objc.Register("name");
    public static readonly nint IsLowPower = Objc.Register("isLowPower");
    public static readonly nint IsRemovable = Objc.Register("isRemovable");
    public static readonly nint HasUnifiedMemory = Objc.Register("hasUnifiedMemory");
    public static readonly nint SupportsFamily = Objc.Register("supportsFamily:");
    public static readonly nint NewCommandQueue = Objc.Register("newCommandQueue");
    public static readonly nint NewLibraryWithSource = Objc.Register("newLibraryWithSource:options:error:");
    public static readonly nint NewFunctionWithName = Objc.Register("newFunctionWithName:");
    public static readonly nint NewRenderPipelineState = Objc.Register("newRenderPipelineStateWithDescriptor:error:");
    public static readonly nint NewDepthStencilState = Objc.Register("newDepthStencilStateWithDescriptor:");
    public static readonly nint NewBufferWithLengthOptions = Objc.Register("newBufferWithLength:options:");
    public static readonly nint NewTextureWithDescriptor = Objc.Register("newTextureWithDescriptor:");

    // MTLCompileOptions
    public static readonly nint SetMathMode = Objc.Register("setMathMode:");
    public static readonly nint SetFastMathEnabled = Objc.Register("setFastMathEnabled:");

    // Pipeline and depth descriptors
    public static readonly nint SetLabel = Objc.Register("setLabel:");
    public static readonly nint SetVertexFunction = Objc.Register("setVertexFunction:");
    public static readonly nint SetFragmentFunction = Objc.Register("setFragmentFunction:");
    public static readonly nint ColorAttachments = Objc.Register("colorAttachments");
    public static readonly nint SetPixelFormat = Objc.Register("setPixelFormat:");
    public static readonly nint SetBlendingEnabled = Objc.Register("setBlendingEnabled:");
    public static readonly nint SetRgbBlendOperation = Objc.Register("setRgbBlendOperation:");
    public static readonly nint SetAlphaBlendOperation = Objc.Register("setAlphaBlendOperation:");
    public static readonly nint SetSourceRgbBlendFactor = Objc.Register("setSourceRGBBlendFactor:");
    public static readonly nint SetSourceAlphaBlendFactor = Objc.Register("setSourceAlphaBlendFactor:");
    public static readonly nint SetDestinationRgbBlendFactor = Objc.Register("setDestinationRGBBlendFactor:");
    public static readonly nint SetDestinationAlphaBlendFactor = Objc.Register("setDestinationAlphaBlendFactor:");
    public static readonly nint SetWriteMask = Objc.Register("setWriteMask:");
    public static readonly nint SetDepthAttachmentPixelFormat = Objc.Register("setDepthAttachmentPixelFormat:");
    public static readonly nint SetDepthCompareFunction = Objc.Register("setDepthCompareFunction:");
    public static readonly nint SetDepthWriteEnabled = Objc.Register("setDepthWriteEnabled:");

    // Buffers and textures
    public static readonly nint Contents = Objc.Register("contents");
    public static readonly nint Length = Objc.Register("length");
    public static readonly nint DidModifyRange = Objc.Register("didModifyRange:");
    public static readonly nint Texture2DDescriptor = Objc.Register("texture2DDescriptorWithPixelFormat:width:height:mipmapped:");
    public static readonly nint SetUsage = Objc.Register("setUsage:");
    public static readonly nint SetStorageMode = Objc.Register("setStorageMode:");
    public static readonly nint ReplaceRegion = Objc.Register("replaceRegion:mipmapLevel:withBytes:bytesPerRow:");
    public static readonly nint GetBytes = Objc.Register("getBytes:bytesPerRow:fromRegion:mipmapLevel:");
    public static readonly nint Width = Objc.Register("width");
    public static readonly nint Height = Objc.Register("height");

    // Command buffers and encoders
    public static readonly nint CommandBuffer = Objc.Register("commandBuffer");
    public static readonly nint RenderCommandEncoderWithDescriptor = Objc.Register("renderCommandEncoderWithDescriptor:");
    public static readonly nint BlitCommandEncoder = Objc.Register("blitCommandEncoder");
    public static readonly nint CopyFromTexture = Objc.Register("copyFromTexture:sourceSlice:sourceLevel:sourceOrigin:sourceSize:toTexture:destinationSlice:destinationLevel:destinationOrigin:");
    public static readonly nint SetScissorRect = Objc.Register("setScissorRect:");
    public static readonly nint SynchronizeResource = Objc.Register("synchronizeResource:");
    public static readonly nint EndEncoding = Objc.Register("endEncoding");
    public static readonly nint PresentDrawable = Objc.Register("presentDrawable:");
    public static readonly nint Commit = Objc.Register("commit");
    public static readonly nint WaitUntilCompleted = Objc.Register("waitUntilCompleted");
    public static readonly nint WaitUntilScheduled = Objc.Register("waitUntilScheduled");
    public static readonly nint Status = Objc.Register("status");
    public static readonly nint Error = Objc.Register("error");
    public static readonly nint RenderPassDescriptor = Objc.Register("renderPassDescriptor");
    public static readonly nint DepthAttachment = Objc.Register("depthAttachment");
    public static readonly nint SetTexture = Objc.Register("setTexture:");
    public static readonly nint SetLoadAction = Objc.Register("setLoadAction:");
    public static readonly nint SetStoreAction = Objc.Register("setStoreAction:");
    public static readonly nint SetClearColor = Objc.Register("setClearColor:");
    public static readonly nint SetClearDepth = Objc.Register("setClearDepth:");
    public static readonly nint SetRenderPipelineState = Objc.Register("setRenderPipelineState:");
    public static readonly nint SetDepthStencilState = Objc.Register("setDepthStencilState:");
    public static readonly nint SetViewport = Objc.Register("setViewport:");
    public static readonly nint SetVertexBuffer = Objc.Register("setVertexBuffer:offset:atIndex:");
    public static readonly nint SetFragmentBuffer = Objc.Register("setFragmentBuffer:offset:atIndex:");
    public static readonly nint SetVertexBytes = Objc.Register("setVertexBytes:length:atIndex:");
    public static readonly nint SetFragmentBytes = Objc.Register("setFragmentBytes:length:atIndex:");
    public static readonly nint SetVertexTexture = Objc.Register("setVertexTexture:atIndex:");
    public static readonly nint SetFragmentTexture = Objc.Register("setFragmentTexture:atIndex:");
    public static readonly nint DrawPrimitives = Objc.Register("drawPrimitives:vertexStart:vertexCount:instanceCount:baseInstance:");

    // CAMetalLayer and drawables
    public static readonly nint Layer = Objc.Register("layer");
    public static readonly nint SetDevice = Objc.Register("setDevice:");
    public static readonly nint SetOpaque = Objc.Register("setOpaque:");
    public static readonly nint SetMaximumDrawableCount = Objc.Register("setMaximumDrawableCount:");
    public static readonly nint SetNeedsDisplayOnBoundsChange = Objc.Register("setNeedsDisplayOnBoundsChange:");
    public static readonly nint SetAutoresizingMask = Objc.Register("setAutoresizingMask:");
    public static readonly nint SetDrawableSize = Objc.Register("setDrawableSize:");
    public static readonly nint DrawableSize = Objc.Register("drawableSize");
    public static readonly nint SetPresentsWithTransaction = Objc.Register("setPresentsWithTransaction:");
    public static readonly nint SetDisplaySyncEnabled = Objc.Register("setDisplaySyncEnabled:");
    public static readonly nint SetFramebufferOnly = Objc.Register("setFramebufferOnly:");
    public static readonly nint SetContentsScale = Objc.Register("setContentsScale:");
    public static readonly nint NextDrawable = Objc.Register("nextDrawable");
    public static readonly nint Present = Objc.Register("present");
    public static readonly nint Texture = Objc.Register("texture");
}
