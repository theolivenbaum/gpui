using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gpui.Samples.VideoEditor.Audio;

/// <summary>
/// Windows output through the classic waveOut API (winmm): mono 16-bit PCM in a few ≈ 20 ms buffers in native memory,
/// written round-robin; <see cref="Write"/> waits on the device's event until the next buffer is done.
/// Compiled everywhere, untested on Windows so far.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe partial class WaveOutSink : IAudioSink
{
    private const uint WaveMapper = uint.MaxValue;
    private const uint CallbackEvent = 0x00050000;
    private const uint WhdrDone = 0x00000001;
    private const int BufferCount = 4;

    private readonly IntPtr _device;
    private readonly IntPtr _event;
    private readonly WaveHeader* _headers;
    private readonly short*[] _buffers = new short*[BufferCount];
    private readonly int _bufferSamples;
    private int _next;
    private bool _disposed;

    private WaveOutSink(IntPtr device, IntPtr evt, int sampleRate)
    {
        _device = device;
        _event = evt;
        SampleRate = sampleRate;
        _bufferSamples = sampleRate / 50;
        // SAFETY: the headers and sample buffers live in native memory until Dispose, after waveOutReset returned
        // every buffer, so they outlive the device's use of them.
        _headers = (WaveHeader*)NativeMemory.AllocZeroed((nuint)(sizeof(WaveHeader) * BufferCount));
        for (int i = 0; i < BufferCount; i++)
        {
            _buffers[i] = (short*)NativeMemory.AllocZeroed((nuint)(_bufferSamples * sizeof(short)));
            _headers[i].Data = (IntPtr)_buffers[i];
            _headers[i].Flags = WhdrDone;
        }
    }

    public string Name => "waveOut";

    public int SampleRate { get; }

    public double LatencySeconds
    {
        get
        {
            int queued = 0;
            for (int i = 0; i < BufferCount; i++)
            {
                // SAFETY: the headers stay allocated until Dispose.
                if ((Volatile.Read(ref _headers[i].Flags) & WhdrDone) == 0)
                {
                    queued += (int)_headers[i].BufferLength / sizeof(short);
                }
            }
            return (double)queued / SampleRate;
        }
    }

    public static WaveOutSink? TryOpen(int sampleRate)
    {
        var format = new WaveFormat
        {
            FormatTag = 1,
            Channels = 1,
            SamplesPerSecond = (uint)sampleRate,
            AverageBytesPerSecond = (uint)(sampleRate * 2),
            BlockAlign = 2,
            BitsPerSample = 16,
        };
        IntPtr evt = CreateEventW(IntPtr.Zero, 0, 0, IntPtr.Zero);
        if (evt == IntPtr.Zero)
        {
            return null;
        }
        if (waveOutOpen(out IntPtr device, WaveMapper, &format, evt, IntPtr.Zero, CallbackEvent) != 0)
        {
            _ = CloseHandle(evt);
            return null;
        }
        return new WaveOutSink(device, evt, sampleRate);
    }

    public void Write(ReadOnlySpan<float> samples)
    {
        while (!samples.IsEmpty && !_disposed)
        {
            WaveHeader* header = &_headers[_next];
            // Wait for the device to hand this buffer back.
            while ((Volatile.Read(ref header->Flags) & WhdrDone) == 0)
            {
                _ = WaitForSingleObject(_event, 100);
            }
            if ((header->Flags & 0x2) != 0)
            {
                _ = waveOutUnprepareHeader(_device, header, (uint)sizeof(WaveHeader));
            }
            int count = Math.Min(samples.Length, _bufferSamples);
            short* target = _buffers[_next];
            for (int i = 0; i < count; i++)
            {
                target[i] = (short)(Math.Clamp(samples[i], -1f, 1f) * 32767);
            }
            header->BufferLength = (uint)(count * sizeof(short));
            header->Flags = 0;
            // SAFETY: the header and its buffer are native memory owned by this sink until Dispose.
            _ = waveOutPrepareHeader(_device, header, (uint)sizeof(WaveHeader));
            _ = waveOutWrite(_device, header, (uint)sizeof(WaveHeader));
            _next = (_next + 1) % BufferCount;
            samples = samples[count..];
        }
    }

    public void Flush() => _ = waveOutReset(_device);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _ = waveOutReset(_device);
        for (int i = 0; i < BufferCount; i++)
        {
            // SAFETY: after waveOutReset every buffer is done; unprepare and free them before closing.
            _ = waveOutUnprepareHeader(_device, &_headers[i], (uint)sizeof(WaveHeader));
            NativeMemory.Free(_buffers[i]);
        }
        NativeMemory.Free(_headers);
        _ = waveOutClose(_device);
        _ = CloseHandle(_event);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSecond;
        public uint AverageBytesPerSecond;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort ExtraSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        public IntPtr Data;
        public uint BufferLength;
        public uint BytesRecorded;
        public IntPtr User;
        public uint Flags;
        public uint Loops;
        public IntPtr Next;
        public IntPtr Reserved;
    }

    [LibraryImport("winmm.dll")]
    private static partial uint waveOutOpen(out IntPtr device, uint deviceId, WaveFormat* format, IntPtr callback, IntPtr instance, uint flags);

    [LibraryImport("winmm.dll")]
    private static partial uint waveOutPrepareHeader(IntPtr device, WaveHeader* header, uint size);

    [LibraryImport("winmm.dll")]
    private static partial uint waveOutUnprepareHeader(IntPtr device, WaveHeader* header, uint size);

    [LibraryImport("winmm.dll")]
    private static partial uint waveOutWrite(IntPtr device, WaveHeader* header, uint size);

    [LibraryImport("winmm.dll")]
    private static partial uint waveOutReset(IntPtr device);

    [LibraryImport("winmm.dll")]
    private static partial uint waveOutClose(IntPtr device);

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr CreateEventW(IntPtr attributes, int manualReset, int initialState, IntPtr name);

    [LibraryImport("kernel32.dll")]
    private static partial uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);
}
