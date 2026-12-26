using System.Collections.Concurrent;
using Gpui.Samples.VideoEditor.Media;
using Gpui.Samples.VideoEditor.Model;

namespace Gpui.Samples.VideoEditor.Audio;

/// <summary>Decoded sound of file-backed assets, for the preview mixer.</summary>
public interface IAudioSources
{
    /// <summary>The whole asset's mono samples at <see cref="AudioMixer.SampleRate"/>, or null (none, or still decoding).</summary>
    float[]? Samples(MediaAsset asset);
}

/// <summary>
/// The project's sound, mixed the same way for preview playback and export: audio tracks that aren't muted, and the
/// sound of video files on visible, unmuted video and overlay tracks, each clip at its volume with 20 ms fades at its
/// edges (no clicks). Generated assets are synthesized (<see cref="Generators.Sample"/>); files come from
/// <see cref="IAudioSources"/>. Mono at <see cref="SampleRate"/>. Thread-safe: it only reads the immutable project.
/// </summary>
public sealed class AudioMixer(IAudioSources? sources)
{
    public const int SampleRate = Exporter.AudioRate;

    /// <summary>Seconds of fade at a clip's ends.</summary>
    public const double EdgeFade = 0.02;

    /// <summary>Whether <paramref name="track"/> contributes sound.</summary>
    public static bool Sounds(Track track) => track.Kind switch
    {
        TrackKind.Audio => !track.Muted,
        TrackKind.Video or TrackKind.Overlay => !track.Hidden && !track.Muted,
        TrackKind.Text => false,
    };

    /// <summary>Whether <paramref name="asset"/> on <paramref name="track"/> makes sound.</summary>
    public static bool HasSound(Track track, MediaAsset asset) =>
        track.Kind == TrackKind.Audio || (asset.HasAudio && asset.Path is not null);

    /// <summary>A clip's gain <paramref name="local"/> seconds into it: its volume, faded at the edges.</summary>
    public static float Gain(Clip clip, double local) =>
        (float)(clip.Volume * Math.Clamp(Math.Min(local, clip.Duration - local) / EdgeFade, 0, 1));

    /// <summary>
    /// Mixes <paramref name="output"/>.Length samples of <paramref name="project"/> starting at project sample
    /// <paramref name="startSample"/> (time × <see cref="SampleRate"/>), overwriting <paramref name="output"/>. Clipped to ±1.
    /// </summary>
    public void Mix(Project project, long startSample, Span<float> output)
    {
        output.Clear();
        long endSample = startSample + output.Length;
        foreach (Track track in project.Tracks)
        {
            if (!Sounds(track))
            {
                continue;
            }
            foreach (Clip clip in track.Clips)
            {
                long clipStart = (long)Math.Round(clip.Start * SampleRate), clipEnd = (long)Math.Round(clip.End * SampleRate);
                if (clipEnd <= startSample || clipStart >= endSample || project.Asset(clip.Asset) is not { } asset || !HasSound(track, asset))
                {
                    continue;
                }
                long from = Math.Max(clipStart, startSample), to = Math.Min(clipEnd, endSample);
                float[]? decoded = asset.Generator is null ? sources?.Samples(asset) : null;
                if (asset.Generator is null && decoded is null)
                {
                    continue;
                }
                long sourceOffset = (long)Math.Round(clip.SourceIn * SampleRate) - clipStart;
                for (long s = from; s < to; s++)
                {
                    double local = (double)(s - clipStart) / SampleRate;
                    float sample;
                    if (asset.Generator is { } generator)
                    {
                        sample = Generators.Sample(generator, clip.SourceIn + local);
                    }
                    else
                    {
                        long index = s + sourceOffset;
                        sample = (ulong)index < (ulong)decoded!.Length ? decoded[index] : 0;
                    }
                    output[(int)(s - startSample)] += sample * Gain(clip, local);
                }
            }
        }
        foreach (ref float sample in output)
        {
            sample = Math.Clamp(sample, -1, 1);
        }
    }
}

/// <summary>
/// Decodes each file asset's whole soundtrack once with ffmpeg on the background executor (requested by the first
/// <see cref="Samples"/> call; silence until it lands), keyed by path.
/// </summary>
public sealed class FileAudioCache(Gpui.Scheduler.BackgroundExecutor background) : IAudioSources
{
    private readonly ConcurrentDictionary<string, float[]?> _decoded = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _pending = new(StringComparer.Ordinal);

    public float[]? Samples(MediaAsset asset)
    {
        if (asset.Path is not { } path || !Ffmpeg.IsAvailable)
        {
            return null;
        }
        if (_decoded.TryGetValue(path, out float[]? samples))
        {
            return samples;
        }
        if (_pending.TryAdd(path, 0))
        {
            double duration = asset.HasFiniteDuration ? asset.Duration : 3600;
            _ = background.Spawn(async () =>
            {
                float[]? result = null;
                try
                {
                    result = await Ffmpeg.DecodeAudioAsync(path, 0, duration, AudioMixer.SampleRate).ConfigureAwait(false);
                }
                catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    result = null;
                }
                _decoded[path] = result;
            });
        }
        return null;
    }
}
