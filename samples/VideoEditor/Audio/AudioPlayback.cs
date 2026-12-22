using Gpui.Samples.VideoEditor.Model;

namespace Gpui.Samples.VideoEditor.Audio;

/// <summary>
/// A sound output device. <see cref="Write"/> blocks while the device's buffer is full, which paces the audio thread.
/// Only the audio thread calls <see cref="Write"/> and <see cref="Flush"/>; <see cref="Dispose"/> runs after it stopped.
/// </summary>
public interface IAudioSink : IDisposable
{
    /// <summary>A short name for the status line ("PulseAudio").</summary>
    string Name { get; }

    int SampleRate { get; }

    /// <summary>Queues mono float samples (−1..1) for playback, blocking while the device buffer is full.</summary>
    void Write(ReadOnlySpan<float> samples);

    /// <summary>Drops whatever is queued but not yet heard (pause, seek).</summary>
    void Flush();

    /// <summary>How long until a sample written now is heard (what's queued in the device and the OS).</summary>
    double LatencySeconds { get; }
}

/// <summary>How an <see cref="AudioPlayback"/> runs its producer and consumer.</summary>
public enum AudioPumping
{
    /// <summary>The mixer runs on the background executor and a dedicated audio thread feeds the sink.</summary>
    Threads,
    /// <summary>Nothing runs by itself: the caller (tests) calls <see cref="AudioPlayback.FillRing"/> and <see cref="AudioPlayback.WriteToSink"/>.</summary>
    Manual,
}

/// <summary>
/// Plays the project's sound from a position: the <see cref="AudioMixer"/> renders ahead into an
/// <see cref="AudioRingBuffer"/> (≈ 200 ms) on the background executor, and a dedicated audio thread moves it into the
/// <see cref="IAudioSink"/>, whose blocking writes pace everything. <see cref="Position"/> is the project time being
/// heard now (samples handed to the sink minus the sink's latency): the editor's playhead follows it while playing, so
/// the picture stays in sync with the sound. <see cref="Stop"/> (pause, seek) flushes what's queued.
/// </summary>
public sealed class AudioPlayback : IDisposable
{
    /// <summary>Samples mixed and written per step (≈ 21 ms).</summary>
    public const int BlockSize = 1024;

    private readonly IAudioSink _sink;
    private readonly AudioMixer _mixer;
    private readonly AudioRingBuffer _ring;
    private readonly AudioPumping _pumping;
    private readonly Gpui.Scheduler.BackgroundExecutor? _background;
    private readonly float[] _mixBlock = new float[BlockSize];
    private readonly float[] _sinkBlock = new float[BlockSize];
    private readonly object _gate = new();
    // Serializes the sink's Write/Flush/Dispose (an old run's audio thread can still be finishing a write).
    private readonly object _sinkGate = new();
    private bool _sinkDisposed;
    private Project _project;
    // Where the mixer is (next project sample to render), and the start of this run.
    private long _mixCursor;
    private long _startSample;
    // Samples handed to the sink in this run.
    private long _written;
    private int _generation;
    private bool _running;
    private bool _flushPending;
    private SemaphoreSlim _spaceFreed = new(0);
    private SemaphoreSlim _dataReady = new(0);

    public AudioPlayback(IAudioSink sink, AudioMixer mixer, Project project, AudioPumping pumping, Gpui.Scheduler.BackgroundExecutor? background = null,
        double ringSeconds = 0.2)
    {
        _sink = sink;
        _mixer = mixer;
        _project = project;
        _pumping = pumping;
        _background = background;
        _ring = new AudioRingBuffer((int)(sink.SampleRate * ringSeconds));
        if (pumping == AudioPumping.Threads && background is null)
        {
            throw new ArgumentException("Threaded playback needs the background executor.", nameof(background));
        }
    }

    public IAudioSink Sink => _sink;

    public bool IsRunning => Volatile.Read(ref _running);

    public int SampleRate => _sink.SampleRate;

    /// <summary>Samples waiting in the ring.</summary>
    public int Buffered => _ring.Available;

    /// <summary>How many times the sink was flushed (tests).</summary>
    public int Flushes { get; private set; }

    /// <summary>
    /// The project time being heard, or null when stopped or before anything reached the sink. It starts at the play
    /// position once the first samples have gone through the sink's latency.
    /// </summary>
    public double? Position
    {
        get
        {
            lock (_gate)
            {
                if (!_running || _written == 0)
                {
                    return null;
                }
                double heard = _written - (_sink.LatencySeconds * _sink.SampleRate);
                return (_startSample + Math.Max(0, heard)) / (double)_sink.SampleRate;
            }
        }
    }

    /// <summary>The project to mix (edits while playing — volume, mute — are heard within the ring's length).</summary>
    public void SetProject(Project project) => Volatile.Write(ref _project, project);

    /// <summary>Starts playing at <paramref name="time"/> seconds (stopping and flushing a run in progress).</summary>
    public void Start(Project project, double time)
    {
        Stop();
        int generation;
        lock (_gate)
        {
            _project = project;
            _startSample = (long)Math.Round(Math.Max(0, time) * _sink.SampleRate);
            _mixCursor = _startSample;
            _written = 0;
            _ring.Clear();
            _running = true;
            generation = ++_generation;
            _spaceFreed = new SemaphoreSlim(0);
            _dataReady = new SemaphoreSlim(0);
        }
        if (_pumping == AudioPumping.Threads)
        {
            SemaphoreSlim spaceFreed = _spaceFreed, dataReady = _dataReady;
            _ = _background!.Spawn(() => ProduceAsync(generation, spaceFreed, dataReady));
            _ = _background.SpawnDedicatedWithPriority(Gpui.Scheduler.ThreadPriority.High, _ =>
            {
                Consume(generation, spaceFreed, dataReady);
                return Task.CompletedTask;
            });
        }
    }

    /// <summary>Stops: the loops wind down and the audio thread flushes the sink (or it's flushed here when manual).</summary>
    public void Stop()
    {
        lock (_gate)
        {
            if (!_running)
            {
                return;
            }
            _running = false;
            _generation++;
            _flushPending = true;
            // Wake both loops so they see the new generation.
            _spaceFreed.Release();
            _dataReady.Release();
        }
        if (_pumping == AudioPumping.Manual)
        {
            FlushIfPending();
        }
    }

    /// <summary>Producer step: mixes blocks into the ring while it has room. Returns the samples mixed.</summary>
    public int FillRing()
    {
        int total = 0;
        while (_ring.Free >= BlockSize)
        {
            long cursor;
            lock (_gate)
            {
                if (!_running)
                {
                    break;
                }
                cursor = _mixCursor;
            }
            _mixer.Mix(Volatile.Read(ref _project), cursor, _mixBlock);
            lock (_gate)
            {
                if (!_running || cursor != _mixCursor)
                {
                    break;
                }
                _ring.Write(_mixBlock);
                _mixCursor += BlockSize;
            }
            total += BlockSize;
        }
        return total;
    }

    /// <summary>
    /// Consumer step: moves up to <paramref name="maxSamples"/> from the ring into the sink (blocking in the sink).
    /// Returns the samples written; 0 when the ring is empty or playback stopped.
    /// </summary>
    public int WriteToSink(int maxSamples = BlockSize)
    {
        FlushIfPending();
        int count;
        lock (_gate)
        {
            if (!_running)
            {
                return 0;
            }
            count = _ring.Read(_sinkBlock.AsSpan(0, Math.Min(maxSamples, BlockSize)));
        }
        if (count == 0)
        {
            return 0;
        }
        lock (_sinkGate)
        {
            if (_sinkDisposed)
            {
                return 0;
            }
            _sink.Write(_sinkBlock.AsSpan(0, count));
        }
        lock (_gate)
        {
            if (_running)
            {
                _written += count;
            }
        }
        return count;
    }

    private void FlushIfPending()
    {
        bool flush;
        lock (_gate)
        {
            flush = _flushPending;
            _flushPending = false;
        }
        if (flush)
        {
            lock (_sinkGate)
            {
                if (!_sinkDisposed)
                {
                    _sink.Flush();
                    Flushes++;
                }
            }
        }
    }

    private bool Current(int generation)
    {
        lock (_gate)
        {
            return _running && _generation == generation;
        }
    }

    private async Task ProduceAsync(int generation, SemaphoreSlim spaceFreed, SemaphoreSlim dataReady)
    {
        while (Current(generation))
        {
            if (FillRing() > 0)
            {
                dataReady.Release();
            }
            await spaceFreed.WaitAsync().ConfigureAwait(false);
        }
    }

    private void Consume(int generation, SemaphoreSlim spaceFreed, SemaphoreSlim dataReady)
    {
        while (Current(generation))
        {
            if (WriteToSink() == 0)
            {
                // Underrun: wait for the mixer (it's woken by every read below too).
                dataReady.Wait(TimeSpan.FromMilliseconds(50));
                continue;
            }
            spaceFreed.Release();
        }
        FlushIfPending();
    }

    public void Dispose()
    {
        Stop();
        if (_pumping == AudioPumping.Manual)
        {
            DisposeSink();
            return;
        }
        // Off the foreground thread: waits for an audio thread's last write before the device goes away.
        _ = _background!.Run(() =>
        {
            DisposeSink();
            return true;
        });
    }

    private void DisposeSink()
    {
        lock (_sinkGate)
        {
            if (!_sinkDisposed)
            {
                _sinkDisposed = true;
                _sink.Dispose();
            }
        }
    }
}
