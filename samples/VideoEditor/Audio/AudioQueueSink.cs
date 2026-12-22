using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gpui.Samples.VideoEditor.Audio;

/// <summary>
/// macOS output through an AudioToolbox AudioQueue: mono float32 in a few ≈ 20 ms queue buffers. The queue calls back
/// on its own thread when a buffer has played; <see cref="Write"/> waits for a free buffer, fills and enqueues it.
/// Compiled everywhere, untested on macOS so far.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed unsafe partial class AudioQueueSink : IAudioSink
{
    private const string Toolbox = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
    private const uint LinearPcm = 0x6C70636D; // 'lpcm'
    private const uint FloatPacked = 0x1 | 0x8; // kAudioFormatFlagIsFloat | kAudioFormatFlagIsPacked
    private const int BufferCount = 4;

    private readonly IntPtr _queue;
    private readonly GCHandle _self;
    private readonly ConcurrentQueue<IntPtr> _free = new();
    private readonly SemaphoreSlim _freed = new(0);
    private readonly IntPtr[] _buffers = new IntPtr[BufferCount];
    private readonly int _bufferSamples;
    private int _inFlight;
    private bool _started;
    private bool _disposed;

    private AudioQueueSink(int sampleRate, out bool ok)
    {
        SampleRate = sampleRate;
        _bufferSamples = sampleRate / 50;
        _self = GCHandle.Alloc(this);
        var format = new StreamDescription
        {
            SampleRate = sampleRate,
            FormatId = LinearPcm,
            FormatFlags = FloatPacked,
            BytesPerPacket = 4,
            FramesPerPacket = 1,
            BytesPerFrame = 4,
            ChannelsPerFrame = 1,
            BitsPerChannel = 32,
        };
        IntPtr queue;
        // SAFETY: the format is a local the call copies; the callback is a static UnmanagedCallersOnly method and the
        // user data a GCHandle that stays allocated until Dispose has disposed the queue. A null run loop makes the
        // queue call back on its own thread.
        ok = AudioQueueNewOutput(&format, &OnBufferDone, GCHandle.ToIntPtr(_self), IntPtr.Zero, IntPtr.Zero, 0, &queue) == 0;
        _queue = queue;
        for (int i = 0; ok && i < BufferCount; i++)
        {
            IntPtr buffer;
            ok = AudioQueueAllocateBuffer(_queue, (uint)(_bufferSamples * sizeof(float)), &buffer) == 0;
            _buffers[i] = buffer;
            _free.Enqueue(buffer);
            _freed.Release();
        }
    }

    public string Name => "AudioQueue";

    public int SampleRate { get; }

    public double LatencySeconds => (double)Volatile.Read(ref _inFlight) * _bufferSamples / SampleRate;

    public static AudioQueueSink? TryOpen(int sampleRate)
    {
        var sink = new AudioQueueSink(sampleRate, out bool ok);
        if (!ok)
        {
            sink.Dispose();
            return null;
        }
        return sink;
    }

    public void Write(ReadOnlySpan<float> samples)
    {
        while (!samples.IsEmpty && !_disposed)
        {
            if (!_freed.Wait(TimeSpan.FromMilliseconds(500)))
            {
                // The queue didn't hand buffers back (e.g. reset without callbacks): take them all back.
                Reclaim();
                continue;
            }
            if (!_free.TryDequeue(out IntPtr buffer))
            {
                continue;
            }
            int count = Math.Min(samples.Length, _bufferSamples);
            QueueBuffer* header = (QueueBuffer*)buffer;
            // SAFETY: the buffer was allocated by the queue with room for _bufferSamples floats and isn't enqueued.
            samples[..count].CopyTo(new Span<float>((void*)header->AudioData, count));
            header->AudioDataByteSize = (uint)(count * sizeof(float));
            Interlocked.Increment(ref _inFlight);
            _ = AudioQueueEnqueueBuffer(_queue, buffer, 0, IntPtr.Zero);
            if (!_started)
            {
                _started = AudioQueueStart(_queue, IntPtr.Zero) == 0;
            }
            samples = samples[count..];
        }
    }

    public void Flush()
    {
        _ = AudioQueueStop(_queue, 1);
        _started = false;
        Reclaim();
    }

    private void Reclaim()
    {
        while (_freed.CurrentCount > 0 && _freed.Wait(0))
        {
        }
        while (_free.TryDequeue(out _))
        {
        }
        foreach (IntPtr buffer in _buffers)
        {
            if (buffer != IntPtr.Zero)
            {
                _free.Enqueue(buffer);
                _freed.Release();
            }
        }
        Volatile.Write(ref _inFlight, 0);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnBufferDone(IntPtr userData, IntPtr queue, IntPtr buffer)
    {
        if (GCHandle.FromIntPtr(userData).Target is AudioQueueSink sink)
        {
            Interlocked.Decrement(ref sink._inFlight);
            sink._free.Enqueue(buffer);
            sink._freed.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        if (_queue != IntPtr.Zero)
        {
            // Disposing the queue frees its buffers.
            _ = AudioQueueDispose(_queue, 1);
        }
        _self.Free();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StreamDescription
    {
        public double SampleRate;
        public uint FormatId;
        public uint FormatFlags;
        public uint BytesPerPacket;
        public uint FramesPerPacket;
        public uint BytesPerFrame;
        public uint ChannelsPerFrame;
        public uint BitsPerChannel;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct QueueBuffer
    {
        public uint AudioDataBytesCapacity;
        public IntPtr AudioData;
        public uint AudioDataByteSize;
        public IntPtr UserData;
    }

    [LibraryImport(Toolbox)]
    private static partial int AudioQueueNewOutput(StreamDescription* format, delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void> callback,
        IntPtr userData, IntPtr runLoop, IntPtr runLoopMode, uint flags, IntPtr* queue);

    [LibraryImport(Toolbox)]
    private static partial int AudioQueueAllocateBuffer(IntPtr queue, uint size, IntPtr* buffer);

    [LibraryImport(Toolbox)]
    private static partial int AudioQueueEnqueueBuffer(IntPtr queue, IntPtr buffer, uint packetDescriptions, IntPtr descriptions);

    [LibraryImport(Toolbox)]
    private static partial int AudioQueueStart(IntPtr queue, IntPtr startTime);

    [LibraryImport(Toolbox)]
    private static partial int AudioQueueStop(IntPtr queue, byte immediate);

    [LibraryImport(Toolbox)]
    private static partial int AudioQueueDispose(IntPtr queue, byte immediate);
}
