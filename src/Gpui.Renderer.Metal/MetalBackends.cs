using System.Runtime.Versioning;
using Gpui.Renderer.Metal.Interop;

namespace Gpui.Renderer.Metal;

/// <summary>Atlas textures as Metal textures written from the CPU (shared storage on Apple GPUs, managed elsewhere).</summary>
[SupportedOSPlatform("macos")]
[SupportedOSPlatform("ios")]
internal sealed unsafe class MetalTextureBackend(MetalDevice device) : IAtlasTextureBackend
{
    private byte[] _zeros = [];

    public nint CreateTexture(AtlasTextureKind kind, int size)
    {
        MTLPixelFormat format = kind switch
        {
            AtlasTextureKind.Monochrome => MTLPixelFormat.R8Unorm,
            AtlasTextureKind.Polychrome or AtlasTextureKind.Subpixel => MTLPixelFormat.BGRA8Unorm,
        };
        nint texture = device.NewTexture(format, size, size, MTLTextureUsage.ShaderRead, device.CpuTextureStorage);
        if (texture == 0)
        {
            throw new MetalException($"allocating a {size}x{size} atlas texture");
        }
        // A new texture's contents are undefined: clear it, so tiles' padding samples as transparent. One row of zeros
        // per call keeps the scratch small.
        int rowBytes = size * MetalAtlas.BytesPerPixel(kind);
        if (_zeros.Length < rowBytes)
        {
            _zeros = new byte[rowBytes];
        }
        fixed (byte* zeros = _zeros)
        {
            for (int y = 0; y < size; y++)
            {
                // SAFETY: the row of zeros holds rowBytes bytes; Metal copies them before returning.
                Objc.SendReplaceRegion(texture, MTLRegion.Rect(0, y, size, 1), zeros, (nuint)rowBytes);
            }
        }
        return texture;
    }

    public void Upload(nint texture, AtlasTextureKind kind, int x, int y, int width, int height, ReadOnlySpan<byte> pixels, int stride)
    {
        fixed (byte* p = pixels)
        {
            // SAFETY: the caller checked that the rows (stride apart) lie inside pixels; Metal copies them before
            // returning (managed textures are synchronized to the GPU by Metal).
            Objc.SendReplaceRegion(texture, MTLRegion.Rect(x, y, width, height), p, (nuint)stride);
        }
    }

    public void Destroy(nint texture) =>
        // Command buffers already committed retain the textures they use, so releasing ours is safe mid-flight.
        Objc.Release(texture);
}

/// <summary>Instance buffers as <c>MTLBuffer</c>s: shared and write-combined with unified memory, managed otherwise (Rust's <c>acquire</c>).</summary>
[SupportedOSPlatform("macos")]
[SupportedOSPlatform("ios")]
internal sealed class MetalBufferAllocator(MetalDevice device) : IInstanceBufferAllocator
{
    public IInstanceBuffer Allocate(int size)
    {
        MTLResourceOptions options = device.HasUnifiedMemory
            // Buffers are written, never read, by the CPU: the write-combined cache suits them.
            ? MTLResourceOptions.StorageModeShared | MTLResourceOptions.CpuCacheModeWriteCombined
            : MTLResourceOptions.StorageModeManaged;
        nint buffer = Objc.SendNewBuffer(device.Handle, (nuint)size, options);
        if (buffer == 0)
        {
            throw new MetalException($"allocating a {size}-byte instance buffer");
        }
        return new MetalInstanceBuffer(buffer, size);
    }
}

[SupportedOSPlatform("macos")]

[SupportedOSPlatform("ios")]
internal sealed class MetalInstanceBuffer(nint buffer, int size) : IInstanceBuffer
{
    private nint _buffer = buffer;

    public nint Contents { get; } = Objc.Send(buffer, Sel.Contents);

    public int Size { get; } = size;

    public nint Handle => _buffer;

    public void DidModify(int length) => Objc.SendRange(_buffer, Sel.DidModifyRange, new NSRange(0, (nuint)length));

    public void Dispose()
    {
        if (_buffer != 0)
        {
            // Command buffers already committed retain the buffers they bind.
            Objc.Release(_buffer);
            _buffer = 0;
        }
    }
}
