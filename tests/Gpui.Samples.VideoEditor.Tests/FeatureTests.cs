using Gpui.Renderer.Software;
using Gpui.Samples.VideoEditor.Audio;
using Gpui.Samples.VideoEditor.Views;

namespace Gpui.Samples.VideoEditor.Tests;

/// <summary>A sink that records what it's given; the test sets its latency.</summary>
internal sealed class FakeSink : IAudioSink
{
    public List<float> Written { get; } = [];
    public int Flushes { get; private set; }
    public bool Disposed { get; private set; }
    public string Name => "Fake";
    public int SampleRate => AudioMixer.SampleRate;
    public double LatencySeconds { get; set; }
    public void Write(ReadOnlySpan<float> samples) => Written.AddRange(samples.ToArray());
    public void Flush() => Flushes++;
    public void Dispose() => Disposed = true;
}

internal sealed class FakeDialogs : IProjectDialogs
{
    public string? OpenPath { get; set; }
    public string? SavePath { get; set; }
    public int SaveAsked { get; private set; }
    public Task<string?> ChooseProjectToOpen(App cx) => Task.FromResult(OpenPath);

    public Task<string?> ChooseSavePath(App cx, string directory, string suggestedName)
    {
        SaveAsked++;
        return Task.FromResult(SavePath);
    }
}

internal sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("videoeditor-test-").FullName;

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

public class FeatureTests
{
    private static (TestAppContext Cx, TestWindowHandle<EditorView> Window, EditorView View) Open(EditorOptions? options = null, Project? project = null,
        UiStyle style = UiStyle.MacOS, bool dark = false)
    {
        var cx = new TestAppContext(0);
        cx.Update(SampleApp.Install);
        cx.Update(EditorView.BindKeys);
        Project demo = project ?? DemoProject.Create();
        TestWindowHandle<EditorView> window = cx.OpenWindow((w, a) =>
        {
            Theme.Override(w, style, dark);
            return EditorView.Build(w, a, demo, options);
        }, new Size<Pixels>(1320, 840));
        cx.RunUntilParked();
        window.DrawIfDirty();
        EditorView view = window.RootView.Read(cx.App);
        cx.Update(_ => window.Window.Focus(view.FocusHandle));
        window.DrawIfDirty();
        return (cx, window, view);
    }

    private static Point<Pixels> Center(Bounds<Pixels> b) => new(b.Left + (b.Size.Width / 2), b.Top + (b.Size.Height / 2));

    private static string WritePng(string path, int width = 32, int height = 18)
    {
        var frame = new Framebuffer();
        frame.Resize(width, height);
        frame.Pixels.Fill(0xFF3366CC);
        using FileStream file = File.Create(path);
        PngWriter.Write(file, frame);
        return path;
    }

    /// <summary>An edit that makes the project dirty.</summary>
    private static void Edit(TestAppContext cx, TestWindowHandle<EditorView> window)
    {
        window.RootView.Update(cx.App, (v, c) => v.Apply(p => Edits.SetCanvas(p, p.Canvas with { Padding = p.Canvas.Padding + 0.01 }), c));
        window.DrawIfDirty();
    }

    private static void Settle(TestAppContext cx, TestWindowHandle<EditorView> window, EditorView view)
    {
        if (view.PendingWork is { } work)
        {
            cx.RunUntil(work);
        }
        cx.RunUntilParked();
        window.DrawIfDirty();
    }

    // ---- Project files ---------------------------------------------------------------------------------------

    [Fact]
    public void ProjectFilesRoundTripWithRelativeMediaPaths()
    {
        using var folder = new TempFolder();
        Directory.CreateDirectory(folder.File("media"));
        string clipPath = folder.File(Path.Combine("media", "beach.mp4"));
        Project project = DemoProject.Create();
        (project, AssetId beach) = Edits.AddAsset(project, new MediaAsset { Id = default, Name = "beach.mp4", Kind = MediaKind.Video, Duration = 12.5, Path = clipPath, HasAudio = true, Width = 1280, Height = 720 });
        (project, ClipId clip) = Edits.AddClip(project, DemoProject.OverlayTrack, beach, 20);
        project = Edits.UpdateClip(project, clip, c => c with { Volume = 0.4, X = 0.1, Opacity = 0.75 });
        project = Edits.UpdateTrack(project, DemoProject.AudioTrack, t => t with { Muted = true });
        project = Edits.SetCanvas(project, project.Canvas with { Background = BackgroundKind.Solid, ColorA = 0x1c1c1e, Width = 1080, Height = 1920 });

        string path = folder.File("trip.vproj");
        ProjectFile.Save(project, path);
        string json = File.ReadAllText(path);
        Assert.Contains("\"path\": \"media/beach.mp4\"", json, StringComparison.Ordinal);
        Assert.Contains("\"colorA\": \"#1c1c1e\"", json, StringComparison.Ordinal);
        Assert.Contains("\"kind\": \"Overlay\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain(folder.Path, json, StringComparison.Ordinal);

        Project loaded = ProjectFile.Load(path);
        Assert.Equal(ProjectFile.Serialize(project, path), ProjectFile.Serialize(loaded, path));
        Assert.Equal(clipPath, loaded.Asset(beach)!.Path);
        Assert.True(double.IsPositiveInfinity(loaded.Assets.First(a => a.Kind == MediaKind.Title).Duration));
        Assert.Equal(0.4, loaded.Clip(clip)!.Volume);
        Assert.True(loaded.Track(DemoProject.AudioTrack)!.Muted);
        Assert.Equal(project.NextId, loaded.NextId);
        Assert.Equal("Golden Hour", loaded.AllClips.First(c => c.Text is not null).Text);

        // Moving the folder keeps the media found: paths are relative to the project file.
        using var moved = new TempFolder();
        string movedPath = Path.Combine(moved.Path, "trip.vproj");
        File.Copy(path, movedPath);
        Assert.Equal(Path.Combine(moved.Path, "media", "beach.mp4"), ProjectFile.Load(movedPath).Asset(beach)!.Path);
    }

    [Fact]
    public void MediaOutsideTheProjectFolderKeepsAbsolutePaths()
    {
        string root = Path.GetPathRoot(Path.GetTempPath())!;
        string far = Path.Combine(root, "elsewhere", "deep", "song.m4a");
        Assert.Equal(far, ProjectFile.RelativePath(Path.Combine(root, "home", "me", "projects"), far));
        Assert.Equal("../clips/a.mp4", ProjectFile.RelativePath(Path.Combine(root, "p", "x"), Path.Combine(root, "p", "clips", "a.mp4")));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"format\":\"something-else\",\"version\":1}")]
    [InlineData("{\"format\":\"gpui-video-editor\",\"version\":99}")]
    [InlineData("{\"format\":\"gpui-video-editor\",\"version\":1,\"tracks\":[{\"id\":1,\"kind\":\"Video\",\"clips\":[{\"id\":2,\"asset\":9,\"start\":0,\"duration\":1}]}]}")]
    public void BadProjectFilesAreRejected(string json)
    {
        Assert.Throws<ProjectFileException>(() => ProjectFile.Deserialize(json, "/tmp/x.vproj"));
    }

    [Fact]
    public void SaveAsOpenAndNewTrackTheFileAndTheDirtyFlag()
    {
        using var folder = new TempFolder();
        var dialogs = new FakeDialogs { SavePath = folder.File("weekend") };
        (TestAppContext cx, TestWindowHandle<EditorView> window, EditorView view) = Open(new EditorOptions { Dialogs = dialogs });
        Assert.False(view.IsDirty);
        Assert.Equal("Weekend Trip", window.PlatformWindow.Title);

        Edit(cx, window);
        Assert.True(view.IsDirty);
        window.DrawIfDirty();
        Assert.Equal("Weekend Trip — Edited", window.PlatformWindow.Title);
        // Undoing back to the saved state is clean again.
        window.SimulateKeystrokes("secondary-z");
        Assert.False(view.IsDirty);
        window.SimulateKeystrokes("secondary-shift-z");

        // Save with no file asks where (and adds the extension).
        window.SimulateKeystrokes("secondary-s");
        Settle(cx, window, view);
        Assert.Equal(1, dialogs.SaveAsked);
        Assert.Equal(folder.File("weekend.vproj"), view.ProjectPath);
        Assert.False(view.IsDirty);
        Assert.Equal("weekend", window.PlatformWindow.Title);
        Assert.True(File.Exists(view.ProjectPath));

        // Save again: no question.
        Edit(cx, window);
        window.SimulateKeystrokes("secondary-s");
        Settle(cx, window, view);
        Assert.Equal(1, dialogs.SaveAsked);
        int clips = view.Project.AllClips.Count();
        Assert.Equal(clips, ProjectFile.Load(view.ProjectPath!).AllClips.Count());

        // New (clean): an empty project, no file.
        window.SimulateKeystrokes("secondary-n");
        Settle(cx, window, view);
        Assert.Null(view.ProjectPath);
        Assert.Empty(view.Project.AllClips);
        Assert.False(view.History.CanUndo);

        // Open the saved file.
        dialogs.OpenPath = folder.File("weekend.vproj");
        window.SimulateKeystrokes("secondary-o");
        Settle(cx, window, view);
        Assert.Equal(folder.File("weekend.vproj"), view.ProjectPath);
        Assert.Equal(clips, view.Project.AllClips.Count());
        Assert.False(view.IsDirty);
        Assert.True(view.PreviewFrame!.Pixels.ToArray().Distinct().Count() > 100, "the opened project's frame is shown");
    }

    [Fact]
    public void OpeningADamagedFileKeepsTheProjectAndSaysWhy()
    {
        using var folder = new TempFolder();
        File.WriteAllText(folder.File("bad.vproj"), "{ nope");
        var dialogs = new FakeDialogs { OpenPath = folder.File("bad.vproj") };
        (TestAppContext cx, TestWindowHandle<EditorView> window, EditorView view) = Open(new EditorOptions { Dialogs = dialogs });
        Project before = view.Project;
        window.SimulateKeystrokes("secondary-o");
        Settle(cx, window, view);
        Assert.Same(before, view.Project);
        Assert.StartsWith("Can't open bad.vproj", view.Status, StringComparison.Ordinal);
    }

    [Fact]
    public void ClosingWithUnsavedChangesAsksFirst()
    {
        using var folder = new TempFolder();
        var dialogs = new FakeDialogs { SavePath = folder.File("closing.vproj") };
        (TestAppContext cx, TestWindowHandle<EditorView> window, EditorView view) = Open(new EditorOptions { Dialogs = dialogs });
        Edit(cx, window);
        Assert.True(view.IsDirty);

        // The themed prompt sheet asks; Escape cancels and the window stays. A second request while it's up doesn't stack another.
        Assert.False(window.PlatformWindow.SimulateCloseRequest());
        cx.RunUntilParked();
        window.DrawIfDirty();
        Assert.True(window.Window.HasActivePrompt);
        Assert.False(window.PlatformWindow.SimulateCloseRequest());
        cx.RunUntilParked();
        window.SimulateKeystrokes("escape");
        cx.RunUntilParked();
        window.DrawIfDirty();
        Assert.False(window.Window.HasActivePrompt);
        Assert.Single(cx.App.Windows);

        // Return is Save: saves to the chosen file, then closes.
        Assert.False(window.PlatformWindow.SimulateCloseRequest());
        cx.RunUntilParked();
        window.DrawIfDirty();
        window.SimulateKeystrokes("enter");
        cx.RunUntilParked();
        Assert.Equal(1, dialogs.SaveAsked);
        Assert.True(File.Exists(folder.File("closing.vproj")));
        Assert.Empty(cx.App.Windows);
    }

    [Fact]
    public void DontSaveClosesAndACleanProjectClosesWithoutAsking()
    {
        (TestAppContext cx, TestWindowHandle<EditorView> window, EditorView view) = Open();
        // Native prompts this time (no themed sheet), answered by the test window.
        cx.Update(a => a.SetPromptBuilder(null));
        window.PlatformWindow.NativePrompts = true;
        Edit(cx, window);
        Assert.False(window.PlatformWindow.SimulateCloseRequest());
        cx.RunUntilParked();
        Assert.Contains("“Weekend Trip”", window.PlatformWindow.PendingPromptMessage, StringComparison.Ordinal);
        window.PlatformWindow.SimulatePromptAnswer(1);
        cx.RunUntilParked();
        Assert.Empty(cx.App.Windows);

        (cx, window, _) = Open();
        Assert.True(window.PlatformWindow.SimulateCloseRequest());
        cx.RunUntilParked();
        Assert.Empty(cx.App.Windows);
        _ = view;
    }

    [Fact]
    public void TheUnsavedPromptIsTheThemedSheet()
    {
        (TestAppContext cx, TestWindowHandle<EditorView> window, _) = Open(style: UiStyle.Windows11);
        Edit(cx, window);
        Assert.False(window.PlatformWindow.SimulateCloseRequest());
        cx.RunUntilParked();
        window.DrawIfDirty();
        Assert.True(window.Window.HasActivePrompt);
        // Escape is Cancel.
        window.SimulateKeystrokes("escape");
        cx.RunUntilParked();
        window.DrawIfDirty();
        Assert.False(window.Window.HasActivePrompt);
        Assert.Single(cx.App.Windows);
    }

    // ---- OS file drops ----------------------------------------------------------------------------------------

    [Fact]
    public void FilesDroppedOnTheTimelineLandAtTheDropPosition()
    {
        using var folder = new TempFolder();
        string a = WritePng(folder.File("a.png")), b = WritePng(folder.File("b.png"), 18, 32);
        (TestAppContext cx, TestWindowHandle<EditorView> window, EditorView view) = Open();
        (float top, float bottom) = view.TrackRows(DemoProject.OverlayTrack)!.Value;
        var over = new Point<Pixels>(Px(view.TimeToWindowX(18.4)), Px((top + bottom) / 2));

        window.SimulateInput(new FileDropEvent(Center(view.LayoutBounds["media-bin"]), [a, b], FileDropPhase.Entered));
        window.DrawIfDirty();
        window.SimulateInput(new FileDropEvent(over, [a, b], FileDropPhase.Pending));
        window.DrawIfDirty();
        // The drop highlight: the overlay track and the time under the pointer.
        Assert.Equal(DemoProject.OverlayTrack, view.DropHover!.Value.Track);
        Assert.Equal(18.4, view.DropHover.Value.Time, 1);
        Assert.Equal("2 files", view.DropHoverLabel);

        window.SimulateInput(new FileDropEvent(over, [a, b], FileDropPhase.Submit));
        Settle(cx, window, view);
        Assert.Null(view.DropHover);

        Clip[] added = [.. view.Project.Track(DemoProject.OverlayTrack)!.Clips.Where(c => c.Name is "a.png" or "b.png").OrderBy(c => c.Start)];
        Assert.Equal(2, added.Length);
        Assert.Equal(18.4, added[0].Start, 1);
        // The second follows the first.
        Assert.Equal(added[0].End, added[1].Start, 6);
        Assert.Equal(folder.File("a.png"), view.Project.Asset(added[0].Asset)!.Path);
        Assert.Equal(18, view.Project.Asset(added[1].Asset)!.Width);
    }

    [Fact]
    public void FilesDroppedOnTheBinAreOnlyImported()
    {
        using var folder = new TempFolder();
        string a = WritePng(folder.File("still.png"));
        (TestAppContext cx, TestWindowHandle<EditorView> window, EditorView view) = Open(style: UiStyle.Windows11, dark: true);
        int clips = view.Project.AllClips.Count();
        Point<Pixels> bin = Center(view.LayoutBounds["media-bin"]);
        window.SimulateInput(new FileDropEvent(bin, [a], FileDropPhase.Entered));
        window.DrawIfDirty();
        Assert.Null(view.DropHover);
        window.SimulateInput(new FileDropEvent(bin, [a], FileDropPhase.Submit));
        Settle(cx, window, view);
        Assert.Contains(view.Project.Assets, x => x.Name == "still.png" && x.Kind == MediaKind.Image);
        Assert.Equal(clips, view.Project.AllClips.Count());
        Assert.Equal("Imported still.png", view.Status);
    }

    [Fact]
    public void ADraggedBinItemShowsWhereItWillDrop()
    {
        (TestAppContext cx, TestWindowHandle<EditorView> window, EditorView view) = Open();
        AssetId pulse = view.Project.Assets.First(a => a.Name == "Soft Pulse").Id;
        Point<Pixels> from = Center(view.LayoutBounds[$"media-{pulse.Value}"]);
        (float top, float bottom) = view.TrackRows(DemoProject.VideoTrack)!.Value;
        var to = new Point<Pixels>(Px(view.TimeToWindowX(24)), Px((top + bottom) / 2));
        window.Visual.SimulateMouseMove(from);
        window.Visual.SimulateMouseDown(from);
        window.Visual.SimulateMouseMove(new Point<Pixels>(from.X + Px(40), from.Y), MouseButton.Left);
        window.Visual.SimulateMouseMove(to, MouseButton.Left);
        window.Visual.SimulateMouseMove(to, MouseButton.Left);
        // Audio doesn't go on the video track: no track highlighted, just the time.
        Assert.Null(view.DropHover!.Value.Track);
        Assert.Equal("Soft Pulse", view.DropHoverLabel);
        window.Visual.SimulateMouseUp(to);
        Assert.Null(view.DropHover);
        Assert.Equal(DemoProject.AudioTrack, view.Project.Find(view.Selected!.Value)!.Value.Track.Id);
    }

    // ---- Audio ---------------------------------------------------------------------------------------------------

    [Fact]
    public void RingBufferWrapsAndNeverOverfills()
    {
        var ring = new AudioRingBuffer(5);
        Assert.Equal(3, ring.Write([1, 2, 3]));
        Span<float> out2 = stackalloc float[2];
        Assert.Equal(2, ring.Read(out2));
        Assert.Equal([1f, 2f], out2.ToArray());
        Assert.Equal(4, ring.Write([4, 5, 6, 7, 8]));
        Assert.Equal(0, ring.Free);
        Span<float> all = stackalloc float[8];
        Assert.Equal(5, ring.Read(all));
        Assert.Equal([3f, 4f, 5f, 6f, 7f], all[..5].ToArray());
        Assert.Equal(0, ring.Read(all));
        ring.Write([9]);
        ring.Clear();
        Assert.Equal(0, ring.Available);
    }

    [Fact]
    public void TheMixerFollowsMuteVolumeAndClipEdges()
    {
        Project project = DemoProject.Create();
        var mixer = new AudioMixer(null);
        float[] block = new float[4800];
        mixer.Mix(project, 2 * AudioMixer.SampleRate, block);
        float loud = block.Max(Math.Abs);
        Assert.True(loud > 0.05f, "the ambient pad plays");

        ClipId pad = project.Track(DemoProject.AudioTrack)!.Clips[0].Id;
        mixer.Mix(Edits.UpdateClip(project, pad, c => c with { Volume = 0.5 }), 2 * AudioMixer.SampleRate, block);
        Assert.Equal(loud / 2, block.Max(Math.Abs), 3);

        mixer.Mix(Edits.UpdateTrack(project, DemoProject.AudioTrack, t => t with { Muted = true }), 2 * AudioMixer.SampleRate, block);
        Assert.All(block, s => Assert.Equal(0, s));

        // Fades in from silence at the clip's start; nothing past the project's end.
        mixer.Mix(project, 0, block);
        Assert.Equal(0, block[0]);
        mixer.Mix(project, 60L * AudioMixer.SampleRate, block);
        Assert.All(block, s => Assert.Equal(0, s));
    }

    [Fact]
    public void PlaybackPositionIsWhatTheSinkHasPlayedAndStopFlushes()
    {
        var sink = new FakeSink { LatencySeconds = 0.05 };
        using var playback = new AudioPlayback(sink, new AudioMixer(null), DemoProject.Create(), AudioPumping.Manual);
        Assert.Null(playback.Position);
        playback.Start(DemoProject.Create(), 3);
        Assert.Null(playback.Position);
        Assert.True(playback.FillRing() > 0);
        Assert.True(playback.Buffered <= (int)(0.2 * AudioMixer.SampleRate));
        int written = 0;
        while (written < 9600 && playback.WriteToSink() is var n and > 0)
        {
            written += n;
            playback.FillRing();
        }
        // 3 s + what was written − the sink's latency.
        Assert.Equal(3 + ((double)written / AudioMixer.SampleRate) - 0.05, playback.Position!.Value, 6);
        Assert.Equal(written, sink.Written.Count);
        Assert.Contains(sink.Written, s => s != 0);

        playback.Stop();
        Assert.Null(playback.Position);
        Assert.Equal(1, sink.Flushes);
        Assert.Equal(0, playback.WriteToSink());

        // Restarting elsewhere starts from an empty ring at the new position.
        playback.Start(DemoProject.Create(), 10);
        playback.FillRing();
        playback.WriteToSink();
        // Less than the latency written so far: still at the start.
        Assert.Equal(10, playback.Position!.Value, 6);
    }

    [Fact]
    public void WhileSoundPlaysTheAudioClockDrivesThePlayhead()
    {
        var sink = new FakeSink();
        (TestAppContext cx, TestWindowHandle<EditorView> window, EditorView view) = Open(new EditorOptions
        {
            Audio = (_, p) => new AudioPlayback(sink, new AudioMixer(null), p, AudioPumping.Manual),
        });
        AudioPlayback audio = view.Audio!;
        window.SimulateKeystrokes("home space");
        Assert.True(audio.IsRunning);
        // Before any sound came out, the executor clock runs the picture.
        cx.AdvanceClock(TimeSpan.FromSeconds(0.1));
        cx.RunUntilParked();
        Assert.InRange(view.Playhead, 0.05, 0.15);

        // The device has played 0.5 s although 1 s more passed on the clock (a slow device): the picture follows the sound.
        for (int i = 0; i < 24; i++)
        {
            audio.FillRing();
            audio.WriteToSink();
        }
        cx.AdvanceClock(TimeSpan.FromSeconds(1));
        cx.RunUntilParked();
        Assert.Equal(24 * 1024.0 / AudioMixer.SampleRate, view.Playhead, 2);

        // Seeking while playing restarts the sound there (dropping what was queued); pausing stops and flushes it.
        int flushes = sink.Flushes;
        window.SimulateKeystrokes("right");
        Assert.True(audio.IsRunning);
        Assert.Equal(flushes + 1, sink.Flushes);
        Assert.Null(audio.Position);
        window.SimulateKeystrokes("space");
        Assert.False(audio.IsRunning);
        Assert.Equal(flushes + 2, sink.Flushes);
    }

    // ---- Preview image ------------------------------------------------------------------------------------------

    [Fact]
    public void PreviewFramesAreWrittenIntoOneImageWithoutAllocating()
    {
        (TestAppContext cx, TestWindowHandle<EditorView> window, EditorView view) = Open();
        RenderImage image = view.PreviewImage!;
        int created = view.PreviewImagesCreated;
        int version = image.PixelVersion(0);
        // One sequence per key: keystroke helpers present once after the whole sequence.
        window.SimulateKeystrokes("right");
        window.SimulateKeystrokes("right");
        window.SimulateKeystrokes("right");
        Assert.Same(image, view.PreviewImage);
        Assert.Equal(created, view.PreviewImagesCreated);
        Assert.Equal(version + 3, image.PixelVersion(0));

        // Steady state: compositing a new frame into the image allocates nothing worth mentioning.
        int w = view.PreviewFrame!.Width, h = view.PreviewFrame.Height;
        long allocated = 0;
        for (int i = 0; i < 12; i++)
        {
            window.RootView.Update(cx.App, (v, c) => v.Seek(v.Playhead + 0.1, c));
            cx.RunFrame();
            long before = GC.GetAllocatedBytesForCurrentThread();
            view.UpdatePreviewImage(w, h, null);
            if (i >= 2)
            {
                allocated += GC.GetAllocatedBytesForCurrentThread() - before;
            }
        }
        Assert.True(allocated < 2048, $"{allocated} bytes allocated for 10 preview frames");
        Assert.Same(image, view.PreviewImage);
    }

    // ---- Windows 11 style ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WorksInTheWindows11Style(bool dark)
    {
        (TestAppContext cx, TestWindowHandle<EditorView> window, EditorView view) = Open(style: UiStyle.Windows11, dark: dark);
        Assert.True(Theme.For(window.Window).IsWindows);
        Assert.Equal("Weekend Trip - Video Editor", window.PlatformWindow.Title);
        // The caption row's buttons are the window's.
        Assert.Equal(WindowControlArea.Close, window.Window.WindowControlAreaAt(new Point<Pixels>(Px(1320 - 23), Px(16))));
        // Every track is on screen under the caption row and the command bar.
        (_, float audioBottom) = view.TrackRows(DemoProject.AudioTrack)!.Value;
        Assert.True(audioBottom <= 840, $"audio track ends at {audioBottom}");
        Assert.True(view.TrackRows(DemoProject.TitlesTrack)!.Value.Top > 32 + 48);

        // The dirty marker is Windows-style.
        Edit(cx, window);
        window.DrawIfDirty();
        Assert.Equal("*Weekend Trip - Video Editor", window.PlatformWindow.Title);

        // The pivot switches the inspector to the canvas.
        window.RootView.Update(cx.App, (v, c) => v.SetTab(InspectorTab.Canvas, c));
        window.DrawIfDirty();
        Assert.True(view.LayoutBounds.ContainsKey("padding"));

        // The File menu opens from the command bar and its Export opens the dialog; Escape closes it.
        window.SimulateClick(Center(view.LayoutBounds["file-menu-button"]));
        window.DrawIfDirty();
        Assert.True(view.FileMenuOpen);
        window.RootView.Update(cx.App, (v, c) => v.OpenExport(window.Window, c));
        window.DrawIfDirty();
        Assert.False(view.FileMenuOpen);
        Assert.NotNull(view.Export);
        window.SimulateKeystrokes("escape");
        window.DrawIfDirty();
        Assert.Null(view.Export);
        // Keys reach the editor again.
        window.SimulateKeystrokes("home");
        Assert.Equal(0, view.Playhead);
    }
}
