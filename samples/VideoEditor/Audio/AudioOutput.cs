namespace Gpui.Samples.VideoEditor.Audio;

/// <summary>
/// GPUI has no audio output, so the editor brings its own: PulseAudio on Linux, waveOut on Windows, an AudioQueue on
/// macOS. Returns null when the platform's output can't be opened (no library or server); the editor then previews
/// silently and the video follows the executor's clock.
/// </summary>
public static class AudioOutput
{
    /// <summary>Set by <c>--no-audio</c> (and in screenshots).</summary>
    public static bool Disabled { get; set; }

    public static IAudioSink? TryOpen(int sampleRate = AudioMixer.SampleRate)
    {
        if (Disabled)
        {
            return null;
        }
        try
        {
            if (OperatingSystem.IsLinux())
            {
                return PulseAudioSink.TryOpen("Video Editor", sampleRate);
            }
            if (OperatingSystem.IsWindows())
            {
                return WaveOutSink.TryOpen(sampleRate);
            }
            if (OperatingSystem.IsMacOS())
            {
                return AudioQueueSink.TryOpen(sampleRate);
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return null;
        }
        return null;
    }
}
