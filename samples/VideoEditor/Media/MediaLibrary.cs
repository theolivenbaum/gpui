using System.Collections.Concurrent;
using System.Threading.Channels;
using Gpui.Imaging;
using Gpui.Samples.VideoEditor.Model;
using Gpui.Scheduler;

namespace Gpui.Samples.VideoEditor.Media;

/// <summary>
/// The editor's media services on the foreground thread: decoded preview frames (streamed from ffmpeg on the background
/// executor), still images, cached timeline thumbnails and waveform peaks, and title text masks. Anything that loads
/// asynchronously calls <see cref="Changed"/> on the foreground when it arrives so the view redraws.
/// </summary>
public sealed class MediaLibrary : IMediaFrames, IDisposable
{
    public const int ThumbWidth = 128;
    public const int ThumbHeight = 72;
    /// <summary>Generated thumbnails are cached per this many seconds of source.</summary>
    public const double GeneratedThumbStep = 0.5;
    public const int PeaksPerSecond = 50;

    private readonly ForegroundExecutor _foreground;
    private readonly BackgroundExecutor _background;
    private readonly Dictionary<AssetId, FileVideoSource> _video = [];
    private readonly Dictionary<string, VideoFrame?> _images = [];
    private readonly Dictionary<(AssetId, int), RenderImage> _generatedThumbs = [];
    private readonly Dictionary<AssetId, FileThumbs> _fileThumbs = [];
    private readonly Dictionary<AssetId, float[]?> _peaks = [];
    private bool _disposed;

    public MediaLibrary(ForegroundExecutor foreground, BackgroundExecutor background, TextSystem textSystem)
    {
        _foreground = foreground;
        _background = background;
        Text = new TextMasks(textSystem);
    }

    /// <summary>Raised on the foreground when something loaded asynchronously arrived.</summary>
    public event Action? Changed;

    public TextMasks Text { get; }

    private void RaiseChanged()
    {
        if (!_disposed)
        {
            Changed?.Invoke();
        }
    }

    private void Post(Action action) => _foreground.Post(static state => ((Action)state!)(), action);

    // ---- IMediaFrames ----------------------------------------------------------------------

    public VideoFrame? FileFrame(Clip clip, MediaAsset asset, double sourceTime, int width, int height)
    {
        if (asset.Path is not { } path)
        {
            return null;
        }
        if (asset.Kind == MediaKind.Image)
        {
            return Image(path);
        }
        if (!Ffmpeg.IsAvailable)
        {
            return null;
        }
        if (!_video.TryGetValue(asset.Id, out FileVideoSource? source))
        {
            source = new FileVideoSource(path, asset.FrameRate, _background, Post, RaiseChanged);
            _video[asset.Id] = source;
        }
        return source.FrameAt(sourceTime, width, height);
    }

    public AlphaMask? TextMask(string text, float pixelSize) => Text.Get(text, pixelSize);

    private VideoFrame? Image(string path)
    {
        if (_images.TryGetValue(path, out VideoFrame? frame))
        {
            return frame;
        }
        _images[path] = null;
        _ = _background.Spawn(async () =>
        {
            VideoFrame? decoded = null;
            try
            {
                byte[] bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
                if (ImageDecoder.TryDecode(bytes) is { Frames: [ImageFrame first, ..] })
                {
                    decoded = new VideoFrame(first.Width, first.Height);
                    first.Pixels.AsSpan(0, decoded.Bytes.Length).CopyTo(decoded.Bytes);
                }
            }
            catch (IOException)
            {
            }
            Post(() =>
            {
                _images[path] = decoded;
                RaiseChanged();
            });
        });
        return null;
    }

    // ---- Thumbnails ------------------------------------------------------------------------

    /// <summary>A thumbnail of <paramref name="asset"/> near <paramref name="sourceTime"/>, or null while it loads.</summary>
    public RenderImage? Thumbnail(MediaAsset asset, double sourceTime)
    {
        if (asset.Generator is { } generator)
        {
            int bucket = (int)Math.Floor(Math.Max(0, sourceTime) / GeneratedThumbStep);
            if (!_generatedThumbs.TryGetValue((asset.Id, bucket), out RenderImage? image))
            {
                var frame = new VideoFrame(ThumbWidth, ThumbHeight);
                Generators.Render(generator, (bucket + 0.5) * GeneratedThumbStep, frame);
                image = RenderImage.FromBgra(frame.Width, frame.Height, frame.Bytes);
                _generatedThumbs[(asset.Id, bucket)] = image;
            }
            return image;
        }
        if (asset.Path is not { } path)
        {
            return null;
        }
        if (asset.Kind == MediaKind.Image)
        {
            if (!_fileThumbs.TryGetValue(asset.Id, out FileThumbs? still))
            {
                if (Image(path) is not { } decoded)
                {
                    return null;
                }
                var frame = new VideoFrame(ThumbWidth, ThumbHeight);
                frame.Clear(0xFF000000);
                Raster.Composite(frame, decoded, new RectF(0, 0, ThumbWidth, ThumbHeight), 1, 0);
                still = new FileThumbs(double.PositiveInfinity) { Images = [RenderImage.FromBgra(ThumbWidth, ThumbHeight, frame.Bytes)] };
                _fileThumbs[asset.Id] = still;
            }
            return still.Images is [RenderImage only, ..] ? only : null;
        }
        if (asset.Kind != MediaKind.Video || !Ffmpeg.IsAvailable)
        {
            return null;
        }
        if (!_fileThumbs.TryGetValue(asset.Id, out FileThumbs? thumbs))
        {
            double interval = Math.Clamp(asset.Duration / 120, 0.5, 10);
            thumbs = new FileThumbs(interval);
            _fileThumbs[asset.Id] = thumbs;
            FileThumbs pending = thumbs;
            _ = _background.Spawn(async () =>
            {
                List<VideoFrame> frames;
                try
                {
                    frames = await Ffmpeg.ThumbnailsAsync(path, interval, ThumbWidth, ThumbHeight).ConfigureAwait(false);
                }
                catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    frames = [];
                }
                Post(() =>
                {
                    pending.Images = [.. frames.Select(f => RenderImage.FromBgra(f.Width, f.Height, f.Bytes))];
                    RaiseChanged();
                });
            });
        }
        if (thumbs.Images is not { Count: > 0 } images)
        {
            return null;
        }
        int index = Math.Clamp((int)Math.Floor(sourceTime / thumbs.Interval), 0, images.Count - 1);
        return images[index];
    }

    private sealed class FileThumbs(double interval)
    {
        public double Interval { get; } = interval;
        public List<RenderImage>? Images { get; set; }
    }

    // ---- Waveforms -------------------------------------------------------------------------

    /// <summary>Peak amplitudes, <see cref="PeaksPerSecond"/> per second of source, or null while loading.</summary>
    public float[]? Peaks(MediaAsset asset)
    {
        if (_peaks.TryGetValue(asset.Id, out float[]? peaks))
        {
            return peaks;
        }
        if (asset.Generator is { } generator)
        {
            int count = (int)Math.Ceiling(Math.Min(asset.Duration, 3600) * PeaksPerSecond);
            peaks = new float[count];
            for (int i = 0; i < count; i++)
            {
                peaks[i] = Math.Clamp(Generators.Envelope(generator, (double)i / PeaksPerSecond), 0, 1);
            }
            _peaks[asset.Id] = peaks;
            return peaks;
        }
        _peaks[asset.Id] = null;
        if (asset.Path is { } path && Ffmpeg.IsAvailable)
        {
            AssetId id = asset.Id;
            _ = _background.Spawn(async () =>
            {
                float[] loaded;
                try
                {
                    loaded = await Ffmpeg.PeaksAsync(path, PeaksPerSecond).ConfigureAwait(false);
                }
                catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    loaded = [];
                }
                float max = loaded.Length > 0 ? Math.Max(0.05f, loaded.Max()) : 1;
                for (int i = 0; i < loaded.Length; i++)
                {
                    loaded[i] /= max;
                }
                Post(() =>
                {
                    _peaks[id] = loaded;
                    RaiseChanged();
                });
            });
        }
        return null;
    }

    // ---- Import ----------------------------------------------------------------------------

    /// <summary>Whether <paramref name="path"/> is a still image the app decodes itself (no ffmpeg needed).</summary>
    public static bool IsImagePath(string path)
    {
        string extension = System.IO.Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        return ImageDecoder.Extensions.Contains(extension) && extension != "gif";
    }

    /// <summary>Decodes a still image's header and size (null when it isn't one or can't be read).</summary>
    public static MediaAsset? ProbeImage(string path)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            return ImageDecoder.TryDecode(bytes) is { Frames: [ImageFrame first, ..] }
                ? new MediaAsset { Id = default, Name = System.IO.Path.GetFileName(path), Kind = MediaKind.Image, Duration = double.PositiveInfinity, Path = path, Width = first.Width, Height = first.Height }
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Reads what <paramref name="path"/> is: a still image (decoded here), or video/audio (probed by ffprobe).</summary>
    public static async Task<MediaAsset?> ProbeFileAsync(string path)
    {
        string name = System.IO.Path.GetFileName(path);
        string extension = System.IO.Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        if (ImageDecoder.Extensions.Contains(extension) && extension != "gif")
        {
            byte[] bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
            return ImageDecoder.TryDecode(bytes) is { Frames: [ImageFrame first, ..] }
                ? new MediaAsset { Id = default, Name = name, Kind = MediaKind.Image, Duration = double.PositiveInfinity, Path = path, Width = first.Width, Height = first.Height }
                : null;
        }
        if (!Ffmpeg.IsAvailable || await Ffmpeg.ProbeAsync(path).ConfigureAwait(false) is not { } probe)
        {
            return null;
        }
        return probe.HasVideo && probe.Width > 0
            ? new MediaAsset { Id = default, Name = name, Kind = MediaKind.Video, Duration = probe.Duration > 0 ? probe.Duration : 10, Path = path, Width = probe.Width, Height = probe.Height, FrameRate = probe.FrameRate, HasAudio = probe.HasAudio }
            : probe.HasAudio
                ? new MediaAsset { Id = default, Name = name, Kind = MediaKind.Audio, Duration = probe.Duration, Path = path }
                : null;
    }

    public void Dispose()
    {
        _disposed = true;
        foreach (FileVideoSource source in _video.Values)
        {
            source.Dispose();
        }
        _video.Clear();
    }
}

/// <summary>
/// Preview frames of one video file: an ffmpeg process decodes forward from a start time at the preview size on the
/// background executor into a small bounded channel; the foreground takes the frame for the time it shows. Seeking
/// outside what's decoding restarts the stream there (throttled while scrubbing). Frames are recycled through a pool.
/// </summary>
internal sealed class FileVideoSource(string path, double fps, BackgroundExecutor background, Action<Action> post, Action changed) : IDisposable
{
    private readonly ConcurrentBag<VideoFrame> _pool = [];
    private VideoFrame? _current;
    private Channel<VideoFrame>? _frames;
    private CancellationTokenSource? _cancel;
    private int _width, _height;
    private double _streamStart;
    private long _lastProducedBits = BitConverter.DoubleToInt64Bits(double.NegativeInfinity);
    private int _restarts;
    private volatile bool _wantNotify;

    private double Half => 0.5 / fps;

    private double LastProduced => BitConverter.Int64BitsToDouble(Interlocked.Read(ref _lastProducedBits));

    public VideoFrame? FrameAt(double time, int width, int height)
    {
        if (_frames is { } channel)
        {
            while (channel.Reader.TryPeek(out VideoFrame? next) && next.Time <= time + Half)
            {
                channel.Reader.TryRead(out _);
                Recycle(_current);
                _current = next;
            }
        }
        bool sizeMatches = _width == width && _height == height;
        if (_current is { } current && sizeMatches && Math.Abs(current.Time - time) <= Half * 1.01)
        {
            return current;
        }
        bool covered = _frames is not null && sizeMatches && time >= _streamStart - Half && time <= Math.Max(LastProduced, _streamStart) + 1.0;
        if (!covered)
        {
            Restart(time, width, height);
        }
        _wantNotify = true;
        return _current;
    }

    private void Restart(double time, int width, int height)
    {
        _cancel?.Cancel();
        _cancel?.Dispose();
        if (_width != width || _height != height)
        {
            _pool.Clear();
        }
        _width = width;
        _height = height;
        _streamStart = Math.Max(0, time);
        Interlocked.Exchange(ref _lastProducedBits, BitConverter.DoubleToInt64Bits(double.NegativeInfinity));
        var cancel = new CancellationTokenSource();
        var channel = Channel.CreateBounded<VideoFrame>(new BoundedChannelOptions(3) { SingleReader = true, SingleWriter = true });
        _cancel = cancel;
        _frames = channel;
        int generation = ++_restarts;
        double start = _streamStart;
        _ = background.Spawn(() => Pump(start, width, height, channel.Writer, generation, cancel.Token));
    }

    private async Task Pump(double start, int width, int height, ChannelWriter<VideoFrame> writer, int generation, CancellationToken cancellation)
    {
        Ffmpeg.FrameReader? reader = null;
        try
        {
            reader = new Ffmpeg.FrameReader(path, start, fps, width, height);
            while (!cancellation.IsCancellationRequested)
            {
                if (!_pool.TryTake(out VideoFrame? frame) || frame.Width != width || frame.Height != height)
                {
                    frame = new VideoFrame(width, height);
                }
                if (!await reader.ReadAsync(frame, cancellation).ConfigureAwait(false))
                {
                    break;
                }
                await writer.WriteAsync(frame, cancellation).ConfigureAwait(false);
                Interlocked.Exchange(ref _lastProducedBits, BitConverter.DoubleToInt64Bits(frame.Time));
                if (_wantNotify && generation == Volatile.Read(ref _restarts))
                {
                    _wantNotify = false;
                    post(changed);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
        finally
        {
            reader?.Dispose();
            writer.TryComplete();
        }
    }

    private void Recycle(VideoFrame? frame)
    {
        if (frame is not null && frame.Width == _width && frame.Height == _height && _pool.Count < 8)
        {
            _pool.Add(frame);
        }
    }

    public void Dispose()
    {
        _cancel?.Cancel();
        _cancel?.Dispose();
        _cancel = null;
    }
}
