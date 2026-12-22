using System.Buffers.Binary;
using Gpui.Imaging;
using Gpui.Renderer.Software;
using Gpui.Samples.VideoEditor.Model;

namespace Gpui.Samples.VideoEditor.Media;

public enum ExportFormat
{
    /// <summary>H.264 MP4 through ffmpeg, with the audio track mixed in.</summary>
    Mp4,
    /// <summary>A folder of numbered PNG frames: needs nothing installed.</summary>
    PngSequence,
}

public sealed record ExportSettings(string OutputPath, ExportFormat Format, int Width, int Height, double FrameRate);

public readonly record struct ExportProgress(int Frame, int TotalFrames)
{
    public double Fraction => TotalFrames == 0 ? 1 : (double)Frame / TotalFrames;
}

public sealed record ExportResult(bool Succeeded, string OutputPath, int Frames, string? Error);

/// <summary>
/// Renders a project frame by frame with the same <see cref="Compositor"/> as the preview, at the output size, on the
/// background executor, and writes the frames to ffmpeg (MP4) or to PNG files. Title text is rasterized on the
/// foreground beforehand (<see cref="PrepareTextMasks"/>) because the text system belongs to the app.
/// </summary>
public static class Exporter
{
    public const int AudioRate = 48000;

    /// <summary>The text masks every title needs at <paramref name="height"/>: call on the foreground thread.</summary>
    public static Dictionary<(string, int), AlphaMask?> PrepareTextMasks(Project project, int height, TextMasks masks)
    {
        Dictionary<(string, int), AlphaMask?> result = [];
        foreach (Track track in project.Tracks)
        {
            if (track.Kind != TrackKind.Text)
            {
                continue;
            }
            foreach (Clip clip in track.Clips)
            {
                if (!string.IsNullOrWhiteSpace(clip.Text))
                {
                    int size = TextMasks.Quantize(Compositor.TitlePixelSize(clip, height));
                    result[(clip.Text, size)] = TextMasks.Rasterize(masks.TextSystem, clip.Text, size);
                }
            }
        }
        return result;
    }

    public static int FrameCount(Project project, double frameRate) => Math.Max(1, (int)Math.Ceiling((project.Duration * frameRate) - 1e-6));

    /// <summary>Runs the export; call from the background executor. <paramref name="progress"/> is called from that thread.</summary>
    public static async Task<ExportResult> RunAsync(Project project, ExportSettings settings, Dictionary<(string, int), AlphaMask?> textMasks,
        Action<ExportProgress> progress, CancellationToken cancellation)
    {
        int total = FrameCount(project, settings.FrameRate);
        using var media = new ExportMedia(textMasks, settings.FrameRate);
        var compositor = new Compositor();
        var frame = new VideoFrame(settings.Width, settings.Height);
        Ffmpeg.FrameWriter? writer = null;
        string? wav = null;
        try
        {
            switch (settings.Format)
            {
                case ExportFormat.Mp4:
                    if (!Ffmpeg.IsAvailable)
                    {
                        return new ExportResult(false, settings.OutputPath, 0, "ffmpeg isn't installed: export a PNG sequence instead.");
                    }
                    wav = await WriteAudioMixAsync(project, cancellation).ConfigureAwait(false);
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(settings.OutputPath))!);
                    writer = new Ffmpeg.FrameWriter(settings.OutputPath, settings.Width, settings.Height, settings.FrameRate, wav);
                    break;
                case ExportFormat.PngSequence:
                    Directory.CreateDirectory(settings.OutputPath);
                    break;
            }
            var png = new Framebuffer();
            for (int i = 0; i < total; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                double time = i / settings.FrameRate;
                await media.PrepareAsync(project, time, settings.Width, settings.Height, cancellation).ConfigureAwait(false);
                compositor.Compose(project, time, frame, media);
                switch (settings.Format)
                {
                    case ExportFormat.Mp4:
                        await writer!.WriteAsync(frame, cancellation).ConfigureAwait(false);
                        break;
                    case ExportFormat.PngSequence:
                        png.Resize(frame.Width, frame.Height);
                        frame.Pixels.CopyTo(png.Pixels);
                        await using (FileStream file = File.Create(Path.Combine(settings.OutputPath, $"frame_{i + 1:00000}.png")))
                        {
                            PngWriter.Write(file, png);
                        }
                        break;
                }
                progress(new ExportProgress(i + 1, total));
            }
            if (writer is not null && !await writer.FinishAsync().ConfigureAwait(false))
            {
                return new ExportResult(false, settings.OutputPath, total, "ffmpeg failed to encode the video.");
            }
            return new ExportResult(true, settings.OutputPath, total, null);
        }
        catch (OperationCanceledException)
        {
            return new ExportResult(false, settings.OutputPath, 0, "Export cancelled.");
        }
        catch (IOException e)
        {
            return new ExportResult(false, settings.OutputPath, 0, e.Message);
        }
        finally
        {
            writer?.Dispose();
            if (wav is not null)
            {
                File.Delete(wav);
            }
        }
    }

    /// <summary>Mixes the audio tracks (generated tones and decoded files) into a temporary 16-bit mono WAV.</summary>
    private static async Task<string?> WriteAudioMixAsync(Project project, CancellationToken cancellation)
    {
        int length = (int)Math.Ceiling(project.Duration * AudioRate);
        float[] mix = new float[length];
        bool any = false;
        foreach (Track track in project.Tracks)
        {
            if (track.Kind != TrackKind.Audio || track.Muted)
            {
                continue;
            }
            foreach (Clip clip in track.Clips)
            {
                cancellation.ThrowIfCancellationRequested();
                if (project.Asset(clip.Asset) is not { } asset)
                {
                    continue;
                }
                int start = (int)(clip.Start * AudioRate), count = Math.Min(length - start, (int)(clip.Duration * AudioRate));
                float[]? decoded = asset.Path is { } path ? await Ffmpeg.DecodeAudioAsync(path, clip.SourceIn, clip.Duration, AudioRate).ConfigureAwait(false) : null;
                for (int i = 0; i < count; i++)
                {
                    double local = (double)i / AudioRate;
                    float sample = asset.Generator is { } generator ? Generators.Sample(generator, clip.SourceIn + local)
                        : decoded is not null && i < decoded.Length ? decoded[i] : 0;
                    // Short fades at the clip's edges avoid clicks.
                    float fade = (float)Math.Clamp(Math.Min(local, clip.Duration - local) / 0.02, 0, 1);
                    mix[start + i] += sample * (float)clip.Volume * fade;
                    any = true;
                }
            }
        }
        if (!any)
        {
            return null;
        }
        string wavPath = Path.Combine(Path.GetTempPath(), $"videoeditor-{Guid.NewGuid():N}.wav");
        byte[] bytes = new byte[44 + (length * 2)];
        "RIFF"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), 36 + (length * 2));
        "WAVEfmt "u8.CopyTo(bytes.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(24), AudioRate);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), AudioRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(32), 2);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(34), 16);
        "data"u8.CopyTo(bytes.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(40), length * 2);
        for (int i = 0; i < length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(44 + (i * 2)), (short)(Math.Clamp(mix[i], -1, 1) * 32000));
        }
        await File.WriteAllBytesAsync(wavPath, bytes, cancellation).ConfigureAwait(false);
        return wavPath;
    }

    /// <summary>Export's frame source: sequential ffmpeg readers per file clip, decoded images, prepared text masks.</summary>
    private sealed class ExportMedia(Dictionary<(string, int), AlphaMask?> textMasks, double frameRate) : IMediaFrames, IDisposable
    {
        private readonly Dictionary<ClipId, (Ffmpeg.FrameReader Reader, VideoFrame Frame, bool Valid)> _readers = [];
        private readonly Dictionary<string, VideoFrame?> _images = [];

        public async Task PrepareAsync(Project project, double time, int width, int height, CancellationToken cancellation)
        {
            foreach (Track track in project.Tracks)
            {
                if (track.Hidden || track.Kind is TrackKind.Audio or TrackKind.Text || track.ClipAt(time) is not { } clip
                    || project.Asset(clip.Asset) is not { Path: { } path } asset)
                {
                    continue;
                }
                if (asset.Kind == MediaKind.Image)
                {
                    if (!_images.ContainsKey(path))
                    {
                        byte[] bytes = await File.ReadAllBytesAsync(path, cancellation).ConfigureAwait(false);
                        VideoFrame? decoded = null;
                        if (ImageDecoder.TryDecode(bytes) is { Frames: [ImageFrame first, ..] })
                        {
                            decoded = new VideoFrame(first.Width, first.Height);
                            first.Pixels.AsSpan(0, decoded.Bytes.Length).CopyTo(decoded.Bytes);
                        }
                        _images[path] = decoded;
                    }
                    continue;
                }
                if (!Ffmpeg.IsAvailable)
                {
                    continue;
                }
                RectF rect = Compositor.LayerRect(project.Canvas, asset, clip, width, height);
                int w = Math.Max(2, (int)MathF.Round(rect.Width)) & ~1, h = Math.Max(2, (int)MathF.Round(rect.Height)) & ~1;
                double sourceTime = clip.SourceTimeAt(time);
                if (!_readers.TryGetValue(clip.Id, out var entry))
                {
                    entry = (new Ffmpeg.FrameReader(path, sourceTime, frameRate, w, h), new VideoFrame(w, h), false);
                }
                // Advance to the frame for this time (readers only go forward; export time only goes forward).
                while (!entry.Valid || entry.Frame.Time < sourceTime - (0.5 / frameRate))
                {
                    if (!await entry.Reader.ReadAsync(entry.Frame, cancellation).ConfigureAwait(false))
                    {
                        break;
                    }
                    entry.Valid = true;
                }
                _readers[clip.Id] = entry;
            }
        }

        public VideoFrame? FileFrame(Clip clip, MediaAsset asset, double sourceTime, int width, int height)
        {
            if (asset.Kind == MediaKind.Image)
            {
                return asset.Path is { } path && _images.TryGetValue(path, out VideoFrame? image) ? image : null;
            }
            return _readers.TryGetValue(clip.Id, out var entry) && entry.Valid ? entry.Frame : null;
        }

        public AlphaMask? TextMask(string text, float pixelSize) =>
            textMasks.TryGetValue((text, TextMasks.Quantize(pixelSize)), out AlphaMask? mask) ? mask : null;

        public void Dispose()
        {
            foreach (var entry in _readers.Values)
            {
                entry.Reader.Dispose();
            }
        }
    }
}
