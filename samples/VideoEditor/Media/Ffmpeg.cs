using System.Diagnostics;
using System.Globalization;

namespace Gpui.Samples.VideoEditor.Media;

/// <summary>What ffprobe reports about a media file.</summary>
public sealed record MediaProbe(double Duration, bool HasVideo, bool HasAudio, int Width, int Height, double FrameRate);

/// <summary>
/// Thin wrappers over the <c>ffmpeg</c>/<c>ffprobe</c> command-line tools (as Cut's render pipeline uses them): probing,
/// decoding raw BGRA frames from a pipe, thumbnails, waveform peaks, and encoding frames written to a pipe. Everything is
/// optional: <see cref="IsAvailable"/> is false when the tools aren't on PATH, and the editor falls back to generated media.
/// </summary>
public static class Ffmpeg
{
    private static bool? s_available;

    /// <summary>Set by <c>--no-ffmpeg</c> (or <c>VIDEOEDITOR_NO_FFMPEG=1</c>) to exercise the fallback paths.</summary>
    public static bool Disabled { get; set; } = Environment.GetEnvironmentVariable("VIDEOEDITOR_NO_FFMPEG") == "1";

    /// <summary>Whether both tools run (checked once).</summary>
    public static bool IsAvailable => !Disabled && (s_available ??= Runs("ffmpeg") && Runs("ffprobe"));

    private static bool Runs(string tool)
    {
        try
        {
            using Process? process = Process.Start(new ProcessStartInfo(tool, "-version")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            });
            if (process is null)
            {
                return false;
            }
            process.StandardOutput.ReadToEnd();
            process.WaitForExit(5000);
            return process.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static Process Start(string tool, IEnumerable<string> args, bool stdin = false, bool stdout = true)
    {
        var info = new ProcessStartInfo(tool)
        {
            RedirectStandardOutput = stdout,
            RedirectStandardInput = stdin,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string arg in args)
        {
            info.ArgumentList.Add(arg);
        }
        Process process = Process.Start(info) ?? throw new InvalidOperationException($"{tool} didn't start");
        // Drain stderr so a chatty tool never blocks on a full pipe.
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        return process;
    }

    private static string F(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    public static async Task<MediaProbe?> ProbeAsync(string path)
    {
        using Process process = Start("ffprobe",
        [
            "-v", "error", "-show_entries", "format=duration:stream=codec_type,width,height,avg_frame_rate",
            "-of", "default=noprint_wrappers=1", path,
        ]);
        string output = await process.StandardOutput.ReadToEndAsync().ConfigureAwait(false);
        await process.WaitForExitAsync().ConfigureAwait(false);
        return process.ExitCode == 0 ? ParseProbe(output) : null;
    }

    /// <summary>Parses ffprobe's <c>key=value</c> output.</summary>
    public static MediaProbe? ParseProbe(string output)
    {
        double duration = 0, fps = 30;
        int width = 0, height = 0;
        bool video = false, audio = false;
        foreach (string raw in output.Split('\n'))
        {
            string line = raw.Trim();
            int eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq < 0)
            {
                continue;
            }
            string key = line[..eq], value = line[(eq + 1)..];
            switch (key)
            {
                case "codec_type":
                    video |= value == "video";
                    audio |= value == "audio";
                    break;
                case "width" when width == 0 && int.TryParse(value, CultureInfo.InvariantCulture, out int w):
                    width = w;
                    break;
                case "height" when height == 0 && int.TryParse(value, CultureInfo.InvariantCulture, out int h):
                    height = h;
                    break;
                case "duration" when double.TryParse(value, CultureInfo.InvariantCulture, out double d):
                    duration = d;
                    break;
                case "avg_frame_rate" when value.Split('/') is [string n, string m]
                    && double.TryParse(n, CultureInfo.InvariantCulture, out double num)
                    && double.TryParse(m, CultureInfo.InvariantCulture, out double den) && den > 0 && num > 0:
                    fps = num / den;
                    break;
            }
        }
        return duration > 0 || video ? new MediaProbe(duration, video, audio, width, height, fps) : null;
    }

    /// <summary>
    /// A running decoder that yields <paramref name="width"/>×<paramref name="height"/> BGRA frames of
    /// <paramref name="path"/> from <paramref name="start"/> seconds at <paramref name="fps"/>.
    /// </summary>
    public sealed class FrameReader : IDisposable
    {
        private readonly Process _process;
        private readonly Stream _stdout;

        public FrameReader(string path, double start, double fps, int width, int height, double? duration = null)
        {
            Width = width;
            Height = height;
            Fps = fps;
            List<string> args = ["-v", "error", "-ss", F(Math.Max(0, start)), "-i", path];
            if (duration is { } d)
            {
                args.AddRange(["-t", F(d)]);
            }
            args.AddRange(["-an", "-vf", $"fps={F(fps)},scale={width}:{height}:flags=bilinear", "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1"]);
            _process = Start("ffmpeg", args);
            _stdout = _process.StandardOutput.BaseStream;
            Position = start;
        }

        public int Width { get; }
        public int Height { get; }
        public double Fps { get; }

        /// <summary>Source time of the next frame.</summary>
        public double Position { get; private set; }

        /// <summary>Reads the next frame into <paramref name="frame"/>; false at the end of the media.</summary>
        public async Task<bool> ReadAsync(VideoFrame frame, CancellationToken cancellation = default)
        {
            try
            {
                await _stdout.ReadExactlyAsync(frame.Bytes, cancellation).ConfigureAwait(false);
            }
            catch (EndOfStreamException)
            {
                return false;
            }
            frame.Time = Position;
            Position += 1 / Fps;
            // ffmpeg's bgra has straight alpha; video is opaque, so force alpha for safety.
            Span<uint> pixels = frame.Pixels;
            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i] |= 0xFF000000;
            }
            return true;
        }

        public void Dispose()
        {
            try
            {
                if (!_process.HasExited)
                {
                    _process.Kill();
                }
            }
            catch (InvalidOperationException)
            {
            }
            _process.Dispose();
        }
    }

    /// <summary>One frame every <paramref name="interval"/> seconds, at thumbnail size.</summary>
    public static async Task<List<VideoFrame>> ThumbnailsAsync(string path, double interval, int width, int height, int maxCount = 240)
    {
        List<VideoFrame> frames = [];
        using var reader = new FrameReader(path, 0, 1 / interval, width, height);
        while (frames.Count < maxCount)
        {
            var frame = new VideoFrame(width, height);
            if (!await reader.ReadAsync(frame).ConfigureAwait(false))
            {
                break;
            }
            frames.Add(frame);
        }
        return frames;
    }

    /// <summary>Peak amplitude (0..1) per 1/<paramref name="bucketsPerSecond"/> seconds of the file's audio.</summary>
    public static async Task<float[]> PeaksAsync(string path, int bucketsPerSecond = 50)
    {
        const int Rate = 8000;
        using Process process = Start("ffmpeg", ["-v", "error", "-i", path, "-vn", "-ac", "1", "-ar", Rate.ToString(CultureInfo.InvariantCulture), "-f", "f32le", "pipe:1"]);
        using var memory = new MemoryStream();
        await process.StandardOutput.BaseStream.CopyToAsync(memory).ConfigureAwait(false);
        await process.WaitForExitAsync().ConfigureAwait(false);
        ReadOnlySpan<float> samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(memory.GetBuffer().AsSpan(0, (int)memory.Length & ~3));
        int per = Rate / bucketsPerSecond;
        float[] peaks = new float[(samples.Length + per - 1) / per];
        for (int i = 0; i < samples.Length; i++)
        {
            peaks[i / per] = Math.Max(peaks[i / per], Math.Abs(samples[i]));
        }
        return peaks;
    }

    /// <summary>Mono 16-bit PCM of a file's audio from <paramref name="start"/> for <paramref name="duration"/> seconds.</summary>
    public static async Task<float[]> DecodeAudioAsync(string path, double start, double duration, int rate)
    {
        using Process process = Start("ffmpeg",
            ["-v", "error", "-ss", F(start), "-t", F(duration), "-i", path, "-vn", "-ac", "1", "-ar", rate.ToString(CultureInfo.InvariantCulture), "-f", "f32le", "pipe:1"]);
        using var memory = new MemoryStream();
        await process.StandardOutput.BaseStream.CopyToAsync(memory).ConfigureAwait(false);
        await process.WaitForExitAsync().ConfigureAwait(false);
        return System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(memory.GetBuffer().AsSpan(0, (int)memory.Length & ~3)).ToArray();
    }

    /// <summary>An H.264 encoder fed raw BGRA frames on stdin, optionally muxing a WAV soundtrack.</summary>
    public sealed class FrameWriter : IDisposable
    {
        private readonly Process _process;
        private readonly Stream _stdin;

        public FrameWriter(string output, int width, int height, double fps, string? audioWav)
        {
            List<string> args =
            [
                "-v", "error", "-y", "-f", "rawvideo", "-pix_fmt", "bgra", "-s", $"{width}x{height}", "-r", F(fps), "-i", "pipe:0",
            ];
            if (audioWav is not null)
            {
                args.AddRange(["-i", audioWav]);
            }
            args.AddRange(["-c:v", "libx264", "-preset", "veryfast", "-crf", "20", "-pix_fmt", "yuv420p", "-movflags", "+faststart"]);
            if (audioWav is not null)
            {
                args.AddRange(["-c:a", "aac", "-b:a", "160k", "-shortest"]);
            }
            args.Add(output);
            _process = Start("ffmpeg", args, stdin: true, stdout: false);
            _stdin = _process.StandardInput.BaseStream;
        }

        public Task WriteAsync(VideoFrame frame, CancellationToken cancellation) => _stdin.WriteAsync(frame.Bytes, cancellation).AsTask();

        /// <summary>Closes the input and waits for the encoder; true when it succeeded.</summary>
        public async Task<bool> FinishAsync()
        {
            await _stdin.FlushAsync().ConfigureAwait(false);
            _stdin.Close();
            await _process.WaitForExitAsync().ConfigureAwait(false);
            return _process.ExitCode == 0;
        }

        public void Dispose()
        {
            try
            {
                if (!_process.HasExited)
                {
                    _process.Kill();
                }
            }
            catch (InvalidOperationException)
            {
            }
            _process.Dispose();
        }
    }
}
