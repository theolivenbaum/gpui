using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Gpui.Renderer.Metal;

/// <summary>A CPU-writable GPU buffer that holds one frame's instances (an <c>MTLBuffer</c> on macOS).</summary>
internal interface IInstanceBuffer : IDisposable
{
    /// <summary>The buffer's CPU address.</summary>
    nint Contents { get; }

    /// <summary>Its size in bytes.</summary>
    int Size { get; }

    /// <summary>The native buffer, for binding (an <c>id&lt;MTLBuffer&gt;</c>).</summary>
    nint Handle { get; }

    /// <summary>Publishes the first <paramref name="length"/> written bytes to the GPU (<c>didModifyRange:</c> for managed storage).</summary>
    void DidModify(int length);
}

/// <summary>Allocates instance buffers (the device's <c>newBufferWithLength:options:</c>).</summary>
internal interface IInstanceBufferAllocator
{
    IInstanceBuffer Allocate(int size);
}

/// <summary>
/// Rust's <c>InstanceBufferPool</c>: instance buffers of the current size (2 MiB to start), handed to one frame at a
/// time and returned once the GPU has finished with it. A frame that needs more grows the size (doubling, at most
/// <see cref="MaxBufferSize"/>), which drops the pooled buffers of the old size: only buffers of the current size come
/// back. Single-threaded: the renderer acquires and releases on its own thread (Rust's completion handler releases
/// from Metal's thread, behind a mutex; the port polls command buffer status instead).
/// </summary>
internal sealed class InstanceBufferPool(IInstanceBufferAllocator allocator) : IDisposable
{
    public const int DefaultBufferSize = 2 * 1024 * 1024;

    /// <summary>Rust's <c>MAX_INSTANCE_BUFFER_SIZE</c>.</summary>
    public const int MaxBufferSize = 256 * 1024 * 1024;

    private readonly Stack<IInstanceBuffer> _free = new();

    public int BufferSize { get; private set; } = DefaultBufferSize;

    /// <summary>Buffers waiting in the pool (tests).</summary>
    public int FreeCount => _free.Count;

    public IInstanceBuffer Acquire() => _free.TryPop(out IInstanceBuffer? buffer) ? buffer : allocator.Allocate(BufferSize);

    /// <summary>Returns a buffer the GPU is done with; one of an outgrown size is destroyed.</summary>
    public void Release(IInstanceBuffer buffer)
    {
        if (buffer.Size == BufferSize)
        {
            _free.Push(buffer);
        }
        else
        {
            buffer.Dispose();
        }
    }

    /// <summary>Switches to <paramref name="bufferSize"/>, destroying the pooled buffers of the old size.</summary>
    public void Reset(int bufferSize)
    {
        BufferSize = bufferSize;
        while (_free.TryPop(out IInstanceBuffer? buffer))
        {
            buffer.Dispose();
        }
    }

    public void Dispose() => Reset(BufferSize);
}

/// <summary>Where one array of instances landed: a buffer and the byte offset to bind it at.</summary>
internal readonly record struct InstanceBinding(IInstanceBuffer Buffer, int Offset);

/// <summary>
/// Rust's <c>InstanceBufferWriter</c>: packs one frame's instance arrays into pooled buffers, each array at a
/// 256-byte aligned offset (Metal's rule for buffer binding offsets). When an array doesn't fit, the pool's size grows
/// and the writer continues in a new buffer; the filled ones stay alive with the frame (<see cref="Finish"/>) until
/// the GPU is done with it. Reused frame to frame.
/// </summary>
internal sealed class InstanceBufferWriter
{
    /// <summary>Metal requires buffer binding offsets to be 256-byte aligned (Rust's <c>INSTANCE_BUFFER_ALIGNMENT</c>).</summary>
    public const int Alignment = 256;

    private readonly List<(IInstanceBuffer Buffer, int Written)> _filled = [];
    private InstanceBufferPool? _pool;
    private IInstanceBuffer? _current;
    private int _offset;

    /// <summary>Starts a frame with a buffer from <paramref name="pool"/>.</summary>
    public void Begin(InstanceBufferPool pool)
    {
        _pool = pool;
        _filled.Clear();
        _current = pool.Acquire();
        _offset = 0;
    }

    /// <summary>Copies <paramref name="values"/> into the frame's buffer and returns where they are.</summary>
    public unsafe InstanceBinding Write<T>(ReadOnlySpan<T> values) where T : unmanaged
    {
        int size = checked(values.Length * Unsafe.SizeOf<T>());
        InstanceBinding binding = Allocate(size);
        // SAFETY: Allocate reserved [Offset, Offset + size) inside the buffer, exclusively this frame's, and the GPU
        // doesn't read it before the frame is committed.
        values.CopyTo(new Span<T>((byte*)binding.Buffer.Contents + binding.Offset, values.Length));
        return binding;
    }

    /// <summary>Reserves <paramref name="size"/> bytes at the next aligned offset, growing into a new buffer when they don't fit.</summary>
    public InstanceBinding Allocate(int size)
    {
        IInstanceBuffer current = _current ?? throw new InvalidOperationException("Begin a frame first");
        if (size == 0)
        {
            // Nothing to read, but shaders still need a valid binding (an offset inside the buffer).
            return new InstanceBinding(current, 0);
        }
        int offset = AlignUp(_offset, Alignment);
        if ((long)offset + size > current.Size)
        {
            Grow(size);
            current = _current!;
            offset = 0;
        }
        _offset = offset + size;
        return new InstanceBinding(current, offset);
    }

    public static int AlignUp(int value, int alignment) => (value + alignment - 1) & ~(alignment - 1);

    private void Grow(int required)
    {
        InstanceBufferPool pool = _pool!;
        long size = Math.Min(Math.Max((long)pool.BufferSize * 2, (long)BitOperationsExt.NextPowerOfTwo(required)), InstanceBufferPool.MaxBufferSize);
        if (size < required)
        {
            throw new InvalidOperationException($"instance buffer needs {required} bytes, above the maximum of {InstanceBufferPool.MaxBufferSize}");
        }
        if (size <= _current!.Size)
        {
            throw new InvalidOperationException($"frame instance data exceeds the {InstanceBufferPool.MaxBufferSize}-byte maximum");
        }
        if (size != pool.BufferSize)
        {
            pool.Reset((int)size);
        }
        _filled.Add((_current, _offset));
        _current = pool.Acquire();
        _offset = 0;
    }

    /// <summary>
    /// Publishes the writes (managed storage) and hands back the frame's buffers: the last one goes back to the pool
    /// when the frame completes, the filled ones are destroyed then (<paramref name="filled"/> receives them).
    /// </summary>
    public IInstanceBuffer Finish(List<IInstanceBuffer> filled, bool unifiedMemory)
    {
        IInstanceBuffer current = _current ?? throw new InvalidOperationException("Begin a frame first");
        foreach ((IInstanceBuffer buffer, int written) in _filled)
        {
            if (!unifiedMemory && written > 0)
            {
                buffer.DidModify(written);
            }
            filled.Add(buffer);
        }
        if (!unifiedMemory && _offset > 0)
        {
            current.DidModify(_offset);
        }
        _filled.Clear();
        _current = null;
        return current;
    }

    /// <summary>Bytes written into the current buffer (tests).</summary>
    public int Offset => _offset;
}

internal static class BitOperationsExt
{
    public static long NextPowerOfTwo(int value) => value <= 1 ? 1 : (long)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)value);
}

/// <summary>An instance buffer in native memory, for tests and for checking writes without a GPU.</summary>
internal sealed unsafe class NativeInstanceBuffer(int size) : IInstanceBuffer
{
    private nint _memory = (nint)NativeMemory.AllocZeroed((nuint)size);

    public nint Contents => _memory;

    public int Size { get; } = size;

    public nint Handle => _memory;

    public int Modified { get; private set; }

    public bool Disposed => _memory == 0;

    public void DidModify(int length) => Modified = length;

    public void Dispose()
    {
        if (_memory != 0)
        {
            // SAFETY: allocated in the constructor and freed once.
            NativeMemory.Free((void*)_memory);
            _memory = 0;
        }
    }
}
