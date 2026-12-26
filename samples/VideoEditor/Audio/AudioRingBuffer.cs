namespace Gpui.Samples.VideoEditor.Audio;

/// <summary>
/// A single-producer, single-consumer ring of float samples: the mixer writes ahead on one thread, the audio thread
/// reads into the sink on another. Lock-free (the two indices are published with volatile writes); <see cref="Clear"/>
/// may only run while neither side is active.
/// </summary>
public sealed class AudioRingBuffer(int capacity)
{
    private readonly float[] _samples = new float[Math.Max(1, capacity)];
    // Total samples ever written / read; their difference is the fill level.
    private long _written;
    private long _read;

    public int Capacity => _samples.Length;

    public int Available => (int)(Volatile.Read(ref _written) - Volatile.Read(ref _read));

    public int Free => Capacity - Available;

    /// <summary>Copies as much of <paramref name="source"/> as fits; returns how many samples were written.</summary>
    public int Write(ReadOnlySpan<float> source)
    {
        long written = _written;
        int count = Math.Min(source.Length, Capacity - (int)(written - Volatile.Read(ref _read)));
        if (count <= 0)
        {
            return 0;
        }
        int start = (int)(written % Capacity);
        int first = Math.Min(count, Capacity - start);
        source[..first].CopyTo(_samples.AsSpan(start));
        source[first..count].CopyTo(_samples);
        Volatile.Write(ref _written, written + count);
        return count;
    }

    /// <summary>Moves up to <paramref name="destination"/>'s length of samples out; returns how many were read.</summary>
    public int Read(Span<float> destination)
    {
        long read = _read;
        int count = Math.Min(destination.Length, (int)(Volatile.Read(ref _written) - read));
        if (count <= 0)
        {
            return 0;
        }
        int start = (int)(read % Capacity);
        int first = Math.Min(count, Capacity - start);
        _samples.AsSpan(start, first).CopyTo(destination);
        _samples.AsSpan(0, count - first).CopyTo(destination[first..]);
        Volatile.Write(ref _read, read + count);
        return count;
    }

    /// <summary>Empties the ring (a seek). Only while neither the producer nor the consumer is running.</summary>
    public void Clear() => Volatile.Write(ref _read, Volatile.Read(ref _written));
}
