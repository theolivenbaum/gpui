using Gpui.Samples.VideoEditor.Media;

namespace Gpui.Samples.VideoEditor.Tests;

/// <summary>Pixels: raster operations, generators, the compositor, ffmpeg glue and export.</summary>
public class MediaTests
{
    private sealed class FakeMedia(AlphaMask? mask = null) : IMediaFrames
    {
        public List<string> TextRequests { get; } = [];

        public VideoFrame? FileFrame(Clip clip, MediaAsset asset, double sourceTime, int width, int height) => null;

        public AlphaMask? TextMask(string text, float pixelSize)
        {
            TextRequests.Add(text);
            return mask;
        }
    }

    private static (byte R, byte G, byte B, byte A) At(VideoFrame frame, int x, int y)
    {
        uint p = frame.Pixels[(y * frame.Width) + x];
        return ((byte)(p >> 16), (byte)(p >> 8), (byte)p, (byte)(p >> 24));
    }

    [Fact]
    public void OverBlendsPremultipliedPixels()
    {
        uint red = Raster.Argb(0xff0000), halfBlue = Raster.Argb(0x0000ff, 0.5f);
        Assert.Equal(red, Raster.Over(0xFF000000, red, 256));
        Assert.Equal(0xFF000000u, Raster.Over(0xFF000000, red, 0));
        uint mixed = Raster.Over(red, halfBlue, 256);
        Assert.InRange((mixed >> 16) & 0xFF, 125u, 130u);
        Assert.InRange(mixed & 0xFF, 125u, 130u);
        Assert.Equal(0xFFu, mixed >> 24);
    }

    [Fact]
    public void CompositeScalesIntoARoundedRect()
    {
        var target = new VideoFrame(40, 40);
        target.Clear(0xFF000000);
        var source = new VideoFrame(4, 4);
        source.Clear(Raster.Argb(0x00ff00));
        Raster.Composite(target, source, new RectF(10, 10, 20, 20), 1, 6);
        Assert.Equal((0, 255, 0, 255), At(target, 20, 20));
        Assert.Equal((0, 0, 0, 255), At(target, 5, 5));
        // The rounded corner leaves the very corner pixel uncovered.
        Assert.Equal((0, 0, 0, 255), At(target, 10, 10));
        Assert.Equal((0, 255, 0, 255), At(target, 16, 10));
        // Opacity.
        target.Clear(0xFF000000);
        Raster.Composite(target, source, new RectF(0, 0, 40, 40), 0.5f, 0);
        Assert.InRange(At(target, 20, 20).G, 126, 129);
    }

    [Fact]
    public void LinearGradientRunsFromStartToEndColor()
    {
        var frame = new VideoFrame(100, 10);
        Raster.LinearGradient(frame, 0xff0000, 0x0000ff, 90);
        Assert.True(At(frame, 0, 5).R > 240 && At(frame, 0, 5).B < 15);
        Assert.True(At(frame, 99, 5).B > 240 && At(frame, 99, 5).R < 15);
    }

    [Theory]
    [InlineData(GeneratorKind.Aurora)]
    [InlineData(GeneratorKind.Orbits)]
    [InlineData(GeneratorKind.Waves)]
    [InlineData(GeneratorKind.Sunset)]
    public void GeneratorsDrawDetailedFramesThatMove(GeneratorKind kind)
    {
        var a = new VideoFrame(160, 90);
        var b = new VideoFrame(160, 90);
        Generators.Render(kind, 1, a);
        Generators.Render(kind, 3, b);
        Assert.True(a.Pixels.ToArray().Distinct().Count() > 50, "a generated frame should have detail");
        Assert.All(a.Pixels.ToArray(), p => Assert.Equal(0xFFu, p >> 24));
        Assert.False(a.Bytes.AsSpan().SequenceEqual(b.Bytes), "frames at different times should differ");
        // Deterministic.
        var again = new VideoFrame(160, 90);
        Generators.Render(kind, 1, again);
        Assert.True(a.Bytes.AsSpan().SequenceEqual(again.Bytes));
    }

    [Fact]
    public void AudioGeneratorsHaveEnvelopesAndSignals()
    {
        Assert.InRange(Generators.Envelope(GeneratorKind.Pulse, 0), 0.9f, 1f);
        Assert.InRange(Generators.Envelope(GeneratorKind.Pulse, 0.45), 0.2f, 0.4f);
        float energy = 0;
        for (int i = 0; i < 4800; i++)
        {
            energy += MathF.Abs(Generators.Sample(GeneratorKind.Ambient, i / 48000.0));
        }
        Assert.True(energy > 100);
    }

    [Fact]
    public void CompositorDrawsBackgroundInsetVideoAndTitles()
    {
        Project p = DemoProject.Create();
        p = Edits.SetCanvas(p, p.Canvas with { Background = BackgroundKind.Solid, ColorA = 0x00ff00, Padding = 0.1, Rounding = 0 });
        var frame = new VideoFrame(320, 180);
        var media = new FakeMedia(new AlphaMask(20, 10, Enumerable.Repeat((byte)255, 200).ToArray(), 8));
        new Compositor().Compose(p, 1.0, frame, media);
        // The padding shows the solid background; the center shows the generated video.
        Assert.Equal((0, 255, 0, 255), At(frame, 3, 3));
        Assert.NotEqual((0, 255, 0, 255), At(frame, 160, 140));
        Assert.Contains("Golden Hour", media.TextRequests);
        // The title mask is drawn white at the canvas center.
        Assert.Equal((255, 255, 255, 255), At(frame, 160, 90));

        // Hiding the video track leaves just the background (no title at t=13.8: between titles, no overlay).
        Project hidden = Edits.UpdateTrack(p, DemoProject.VideoTrack, t => t with { Hidden = true });
        new Compositor().Compose(hidden, 13.8, frame, media);
        Assert.Equal((0, 255, 0, 255), At(frame, 160, 90));
    }

    [Fact]
    public void LayerRectFitsScalesAndOffsets()
    {
        var canvas = new CanvasSettings { Padding = 0 };
        var asset = DemoProject.Generated("x", GeneratorKind.Waves, 5) with { Width = 1080, Height = 1080 };
        var clip = new Clip { Id = new(1), Asset = new(1), Name = "x", Start = 0, Duration = 1 };
        Assert.Equal(new RectF(70, 0, 180, 180), Compositor.LayerRect(canvas, asset, clip, 320, 180));
        RectF moved = Compositor.LayerRect(canvas, asset, clip with { Scale = 0.5, X = 0.25 }, 320, 180);
        Assert.Equal(new RectF(195, 45, 90, 90), moved);
        Assert.Equal(0.5, Compositor.TitleOpacity(clip with { Opacity = 1, Duration = 2 }, 0.15), 6);
    }

    [Fact]
    public void ParsesFfprobeOutput()
    {
        MediaProbe? probe = Ffmpeg.ParseProbe("codec_type=video\nwidth=1280\nheight=720\navg_frame_rate=30000/1001\ncodec_type=audio\nwidth=N/A\nduration=12.5\n");
        Assert.NotNull(probe);
        Assert.Equal((12.5, true, true, 1280, 720), (probe.Duration, probe.HasVideo, probe.HasAudio, probe.Width, probe.Height));
        Assert.Equal(29.97, probe.FrameRate, 2);
        Assert.Null(Ffmpeg.ParseProbe("garbage"));
    }

    private static Project ShortProject()
    {
        Project p = DemoProject.Empty("Short");
        (p, AssetId video) = Edits.AddAsset(p, DemoProject.Generated("Waves", GeneratorKind.Waves, 5));
        (p, AssetId tone) = Edits.AddAsset(p, new MediaAsset { Id = default, Name = "Tone", Kind = MediaKind.Audio, Duration = 5, Generator = GeneratorKind.Pulse });
        (p, _) = Edits.AddClip(p, DemoProject.VideoTrack, video, 0, 0.2);
        (p, _) = Edits.AddClip(p, DemoProject.AudioTrack, tone, 0, 0.2);
        return p;
    }

    [Fact]
    public async Task ExportsAPngSequenceWithoutFfmpeg()
    {
        string folder = Path.Combine(Path.GetTempPath(), "videoeditor-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            Project p = ShortProject();
            List<ExportProgress> progress = [];
            ExportResult result = await Exporter.RunAsync(p, new ExportSettings(folder, ExportFormat.PngSequence, 64, 36, 30), [], progress.Add, CancellationToken.None);
            Assert.True(result.Succeeded, result.Error);
            Assert.Equal(6, result.Frames);
            Assert.Equal(6, Directory.GetFiles(folder, "frame_*.png").Length);
            Assert.Equal(new ExportProgress(6, 6), progress[^1]);
            byte[] png = await File.ReadAllBytesAsync(Path.Combine(folder, "frame_00001.png"), TestContext.Current.CancellationToken);
            Assert.Equal(0x89, png[0]);
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }
        }
    }

    [Fact]
    public async Task ParallelExportMatchesSequentialExport()
    {
        string a = Path.Combine(Path.GetTempPath(), "videoeditor-test-" + Guid.NewGuid().ToString("N"));
        string b = Path.Combine(Path.GetTempPath(), "videoeditor-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            Project p = DemoProject.Create();
            var settings = new ExportSettings(a, ExportFormat.PngSequence, 96, 54, 30);
            var executor = new Gpui.Scheduler.BackgroundExecutor(new Gpui.Scheduler.MainThreadDispatcher());
            // Only the first 0.4 s, to keep the test quick.
            Project shortened = p with { Tracks = [.. p.Tracks.Select(t => t with { Clips = [.. t.Clips.Where(c => c.Start < 0.4).Select(c => c with { Duration = 0.4 - c.Start })] })] };
            ExportResult parallel = await Exporter.RunAsync(shortened, settings, [], _ => { }, CancellationToken.None, executor);
            ExportResult sequential = await Exporter.RunAsync(shortened, settings with { OutputPath = b }, [], _ => { }, CancellationToken.None);
            Assert.True(parallel.Succeeded && sequential.Succeeded);
            Assert.Equal(12, parallel.Frames);
            foreach (string file in Directory.GetFiles(a))
            {
                Assert.Equal(await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken),
                    await File.ReadAllBytesAsync(Path.Combine(b, Path.GetFileName(file)), TestContext.Current.CancellationToken));
            }
        }
        finally
        {
            foreach (string folder in (string[])[a, b])
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, true);
                }
            }
        }
    }

    [Fact]
    public async Task ExportCanBeCancelled()
    {
        string folder = Path.Combine(Path.GetTempPath(), "videoeditor-test-" + Guid.NewGuid().ToString("N"));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        ExportResult result = await Exporter.RunAsync(ShortProject(), new ExportSettings(folder, ExportFormat.PngSequence, 64, 36, 30), [], _ => { }, cancellation.Token);
        Assert.False(result.Succeeded);
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task ExportsMp4AndDecodesItBackWhenFfmpegIsInstalled()
    {
        Assert.SkipUnless(Ffmpeg.IsAvailable, "ffmpeg isn't installed");
        string file = Path.Combine(Path.GetTempPath(), "videoeditor-test-" + Guid.NewGuid().ToString("N") + ".mp4");
        try
        {
            ExportResult result = await Exporter.RunAsync(ShortProject(), new ExportSettings(file, ExportFormat.Mp4, 128, 72, 30), [], _ => { }, CancellationToken.None);
            Assert.True(result.Succeeded, result.Error);
            MediaProbe? probe = await Ffmpeg.ProbeAsync(file);
            Assert.NotNull(probe);
            Assert.True(probe.HasVideo && probe.HasAudio);
            Assert.Equal((128, 72), (probe.Width, probe.Height));
            // Decode a frame back through the same reader the preview uses.
            using var reader = new Ffmpeg.FrameReader(file, 0.05, 30, 32, 18);
            var frame = new VideoFrame(32, 18);
            Assert.True(await reader.ReadAsync(frame, TestContext.Current.CancellationToken));
            Assert.True(frame.Pixels.ToArray().Distinct().Count() > 4);
            // Thumbnails and peaks.
            List<VideoFrame> thumbs = await Ffmpeg.ThumbnailsAsync(file, 0.1, 16, 9);
            Assert.InRange(thumbs.Count, 1, 3);
            float[] peaks = await Ffmpeg.PeaksAsync(file);
            Assert.Contains(peaks, x => x > 0.05f);
            MediaAsset? asset = await MediaLibrary.ProbeFileAsync(file);
            Assert.Equal(MediaKind.Video, asset?.Kind);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void TextMasksComeFromTheTextSystem()
    {
        var cx = new TestAppContext(0, new Gpui.Text.OpenTypeTextSystem());
        SampleApp.LoadFonts(cx.App);
        AlphaMask? mask = TextMasks.Rasterize(cx.App.TextSystem, "Hello", 40);
        Assert.NotNull(mask);
        Assert.InRange(mask.Width, 80, 160);
        Assert.True(mask.Coverage.Count(c => c > 128) > 200, "glyphs should be filled in");
        Assert.Null(TextMasks.Rasterize(cx.App.TextSystem, "", 40));
    }
}
