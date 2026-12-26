using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gpui.Platform.Linux.Wayland;

/// <summary>wl_shm pixel formats used by the backend.</summary>
internal enum ShmFormat : uint
{
    /// <summary>Premultiplied 32-bit ARGB, little-endian: B, G, R, A in memory — the software renderer's layout.</summary>
    Argb8888 = 0,
    /// <summary>As <see cref="Argb8888"/> with the alpha byte ignored, for opaque windows.</summary>
    Xrgb8888 = 1,
}

/// <summary>
/// One wl_buffer backed by its own memfd mapping. The compositor reads it after a commit until it
/// sends <c>wl_buffer.release</c>; until then <see cref="Busy"/> stays set and we don't write to it.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed unsafe class ShmBuffer : IDisposable
{
    private GCHandle _self;

    private ShmBuffer(nint proxy, void* data, int width, int height, ShmFormat format)
    {
        Proxy = proxy;
        Data = data;
        Width = width;
        Height = height;
        Format = format;
    }

    public nint Proxy { get; private set; }

    /// <summary>Our mapping of the pixels. The compositor maps the same memfd separately.</summary>
    public void* Data { get; private set; }

    public int Width { get; }

    public int Height { get; }

    public int Stride => Width * 4;

    public ShmFormat Format { get; }

    public bool Busy { get; set; }

    public Span<uint> Pixels => new(Data, Width * Height);

    public static ShmBuffer Create(nint shm, int width, int height, ShmFormat format)
    {
        int stride = width * 4;
        long size = (long)stride * height;
        int fd;
        fixed (byte* name = "gpui-wayland-shm\0"u8)
        {
            // SAFETY: name is a NUL-terminated literal.
            fd = Posix.memfd_create(name, Posix.MFD_CLOEXEC | Posix.MFD_ALLOW_SEALING);
        }
        if (fd < 0)
        {
            throw new InvalidOperationException($"memfd_create failed (errno {Marshal.GetLastPInvokeError()}).");
        }
        try
        {
            if (Posix.ftruncate(fd, size) != 0)
            {
                throw new InvalidOperationException($"ftruncate failed (errno {Marshal.GetLastPInvokeError()}).");
            }
            // SAFETY: maps size bytes of our own memfd; unmapped in Dispose, never touched afterwards.
            void* data = Posix.mmap(null, (nuint)size, Posix.PROT_READ | Posix.PROT_WRITE, Posix.MAP_SHARED, fd, 0);
            if (data == Posix.MAP_FAILED)
            {
                throw new InvalidOperationException($"mmap failed (errno {Marshal.GetLastPInvokeError()}).");
            }
            // wl_shm dups the fd while marshalling, so ours can be closed right after.
            nint pool = Wayland.Proxy.Create(shm, Op.ShmCreatePool, Protocol.ShmPool,
                WlArgument.NewId, WlArgument.Int(fd), WlArgument.Int((int)size));
            nint proxy = Wayland.Proxy.Create(pool, Op.ShmPoolCreateBuffer, Protocol.Buffer,
                WlArgument.NewId, WlArgument.Int(0), WlArgument.Int(width), WlArgument.Int(height), WlArgument.Int(stride), WlArgument.UInt((uint)format));
            // The buffer keeps the pool's memory alive on the server side.
            Wayland.Proxy.Destroy(pool, Op.ShmPoolDestroy);
            var buffer = new ShmBuffer(proxy, data, width, height, format);
            buffer._self = GCHandle.Alloc(buffer);
            Wayland.Proxy.AddListener(proxy, Listeners.Buffer, buffer._self);
            return buffer;
        }
        finally
        {
            Posix.close(fd);
        }
    }

    public void Dispose()
    {
        if (Proxy != 0)
        {
            // The compositor holds its own mapping, so destroying while busy is allowed and our
            // mapping can go right away.
            Wayland.Proxy.Destroy(Proxy, Op.BufferDestroy);
            Proxy = 0;
        }
        if (Data != null)
        {
            // SAFETY: Data was returned by mmap with this length and nothing references it after this.
            Posix.munmap(Data, (nuint)((long)Stride * Height));
            Data = null;
        }
        if (_self.IsAllocated)
        {
            _self.Free();
        }
    }
}
