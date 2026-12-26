using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gpui.Samples.VideoEditor.Audio;

/// <summary>
/// Linux output through PulseAudio's simple API (<c>libpulse-simple.so.0</c>; PipeWire's pulse server speaks it too):
/// a blocking playback stream of mono float32 with a ≈ 60 ms target buffer. Loaded with
/// <see cref="NativeLibrary.TryLoad(string, out IntPtr)"/> first, so the editor runs silently without it.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed partial class PulseAudioSink : IAudioSink
{
    private const string Library = "libpulse-simple.so.0";
    private const int PaStreamPlayback = 1;
    private const int PaSampleFloat32Le = 5;

    private static bool? s_available;
    private IntPtr _stream;

    private PulseAudioSink(IntPtr stream, int sampleRate)
    {
        _stream = stream;
        SampleRate = sampleRate;
    }

    public string Name => "PulseAudio";

    public int SampleRate { get; }

    public double LatencySeconds
    {
        get
        {
            if (_stream == IntPtr.Zero)
            {
                return 0;
            }
            // SAFETY: the stream is open (checked above); the error out-parameter is a local.
            ulong usec = pa_simple_get_latency(_stream, out int error);
            return error != 0 || usec == ulong.MaxValue ? 0 : usec / 1e6;
        }
    }

    /// <summary>Opens a playback stream on the default device, or returns null (no library, no server).</summary>
    public static PulseAudioSink? TryOpen(string appName, int sampleRate)
    {
        s_available ??= NativeLibrary.TryLoad(Library, out _);
        if (s_available != true)
        {
            return null;
        }
        var spec = new SampleSpec { Format = PaSampleFloat32Le, Rate = (uint)sampleRate, Channels = 1 };
        uint target = (uint)(sampleRate * 0.06) * sizeof(float);
        var attributes = new BufferAttributes { MaxLength = uint.MaxValue, TargetLength = target, Prebuffer = uint.MaxValue, MinimumRequest = uint.MaxValue, FragmentSize = uint.MaxValue };
        IntPtr stream;
        unsafe
        {
            // SAFETY: spec and attributes are locals that outlive the call; pa_simple_new copies them. Null server,
            // device and channel map pick the defaults.
            stream = pa_simple_new(null, appName, PaStreamPlayback, null, "Preview", &spec, IntPtr.Zero, &attributes, out _);
        }
        return stream == IntPtr.Zero ? null : new PulseAudioSink(stream, sampleRate);
    }

    public void Write(ReadOnlySpan<float> samples)
    {
        if (_stream == IntPtr.Zero || samples.IsEmpty)
        {
            return;
        }
        unsafe
        {
            fixed (float* data = samples)
            {
                // SAFETY: the samples are pinned for the call, which copies them before returning.
                _ = pa_simple_write(_stream, data, (nuint)(samples.Length * sizeof(float)), out _);
            }
        }
    }

    public void Flush()
    {
        if (_stream != IntPtr.Zero)
        {
            _ = pa_simple_flush(_stream, out _);
        }
    }

    public void Dispose()
    {
        if (_stream != IntPtr.Zero)
        {
            pa_simple_free(_stream);
            _stream = IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SampleSpec
    {
        public int Format;
        public uint Rate;
        public byte Channels;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BufferAttributes
    {
        public uint MaxLength;
        public uint TargetLength;
        public uint Prebuffer;
        public uint MinimumRequest;
        public uint FragmentSize;
    }

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    private static unsafe partial IntPtr pa_simple_new(string? server, string name, int direction, string? device, string streamName,
        SampleSpec* spec, IntPtr channelMap, BufferAttributes* attributes, out int error);

    [LibraryImport(Library)]
    private static unsafe partial int pa_simple_write(IntPtr stream, void* data, nuint bytes, out int error);

    [LibraryImport(Library)]
    private static partial int pa_simple_flush(IntPtr stream, out int error);

    [LibraryImport(Library)]
    private static partial ulong pa_simple_get_latency(IntPtr stream, out int error);

    [LibraryImport(Library)]
    private static partial void pa_simple_free(IntPtr stream);
}
