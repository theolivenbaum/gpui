using Gpui.Samples.VideoEditor.Audio;
using Gpui.Samples.VideoEditor.Media;
using Gpui.Samples.VideoEditor.Model;

namespace Gpui.Samples.VideoEditor.Views;

public sealed record PlayPause : IAction;
public sealed record SplitAtPlayhead : IAction;
public sealed record DeleteSelection : IAction;
public sealed record RippleDeleteSelection : IAction;
public sealed record UndoEdit : IAction;
public sealed record RedoEdit : IAction;
public sealed record StepBackward : IAction;
public sealed record StepForward : IAction;
public sealed record JumpToStart : IAction;
public sealed record JumpToEnd : IAction;
public sealed record ZoomIn : IAction;
public sealed record ZoomOut : IAction;
public sealed record PreviousEdit : IAction;
public sealed record NextEdit : IAction;
public sealed record NewProject : IAction;
public sealed record OpenProject : IAction;
public sealed record SaveProject : IAction;
public sealed record SaveProjectAs : IAction;
public sealed record ImportMedia : IAction;

public enum InspectorTab
{
    Clip,
    Canvas,
}

/// <summary>What a mouse drag on the timeline is doing.</summary>
public enum DragKind
{
    Move,
    TrimStart,
    TrimEnd,
    Scrub,
}

/// <summary>An in-progress drag. <paramref name="GrabOffset"/> is the mouse's distance from the clip start, in seconds.</summary>
public sealed record EditorDrag(DragKind Kind, int Gesture, ClipId? Clip = null, double GrabOffset = 0);

/// <summary>A media bin item being dragged onto the timeline.</summary>
public sealed record MediaDrag(AssetId Asset, string Name, MediaKind Kind);

/// <summary>Where a drag over the timeline would drop: the track under the pointer (if it takes the media) and the time.</summary>
public readonly record struct DropTarget(TrackId? Track, double Time);

/// <summary>What the editor uses from the outside world, replaceable in tests.</summary>
public sealed class EditorOptions
{
    /// <summary>The project file the project came from (title, relative media paths, Save).</summary>
    public string? ProjectPath { get; init; }

    /// <summary>Open/save file pickers (default: the platform's).</summary>
    public IProjectDialogs? Dialogs { get; init; }

    /// <summary>Makes the preview's sound output, or null for silent playback (the default: tests stay silent).</summary>
    public Func<App, Project, AudioPlayback?>? Audio { get; init; }
}

/// <summary>
/// The editor window: media bin, preview, inspector, transport and timeline, in the shared theme's style: macOS
/// (a unified toolbar, a framed canvas on a gradient, segmented inspector tabs) or Windows 11 (caption row, a
/// Clipchamp-like command bar, a Fluent pivot in the inspector). The editing model is Cut's: commands on an immutable
/// project with snapshot undo. Projects save as JSON (<see cref="ProjectFile"/>); the preview plays its sound through
/// <see cref="AudioPlayback"/> when the platform's output opens.
/// </summary>
public sealed partial class EditorView : IRender<EditorView>
{
    private readonly Compositor _compositor = new();
    private readonly Dictionary<string, Bounds<Pixels>> _bounds = [];
    private int _gesture;
    private int _playGeneration;
    private TimeSpan _playAnchorTime;
    private double _playAnchorPosition;

    public EditorView(Window window, Context<EditorView> cx, Project project, EditorOptions? options = null)
    {
        options ??= new EditorOptions();
        History = new EditHistory(project);
        _savedProject = project;
        ProjectPath = options.ProjectPath;
        Dialogs = options.Dialogs ?? new PlatformDialogs();
        _audioFactory = options.Audio;
        FocusHandle = cx.App.FocusHandle();
        SheetFocus = cx.App.FocusHandle();
        Media = CreateMedia(cx);
        TitleField = TextField.Create(cx.App, "Title text");
        cx.Subscribe<TextField, TextFieldChanged>(TitleField, (v, _, e, c) => v.SetSelectedText(e.Text, c)).Detach();
        PixelsPerSecond = 44;
        Audio = _audioFactory?.Invoke(cx.App, project);
        window.OnWindowShouldClose(ShouldClose(cx.WeakEntity));
        cx.OnRelease((v, _) =>
        {
            v.Media.Dispose();
            v.Audio?.Dispose();
        }).Detach();
    }

    private MediaLibrary CreateMedia(Context<EditorView> cx)
    {
        var media = new MediaLibrary(cx.App.ForegroundExecutor, cx.App.BackgroundExecutor, cx.App.TextSystem);
        WeakEntity<EditorView> weak = cx.WeakEntity;
        App app = cx.App;
        media.Changed += () => weak.Update(app, (v, c) =>
        {
            if (v.Media == media)
            {
                v._mediaGeneration++;
                c.Notify();
            }
        });
        return media;
    }

    public EditHistory History { get; private set; }

    public Project Project => History.Project;

    public MediaLibrary Media { get; private set; }

    public FocusHandle FocusHandle { get; }

    /// <summary>Focused while the export sheet is up (Return/Escape).</summary>
    public FocusHandle SheetFocus { get; }

    /// <summary>The preview's sound output, or null (silent).</summary>
    public AudioPlayback? Audio { get; private set; }

    private readonly Func<App, Project, AudioPlayback?>? _audioFactory;

    public Entity<TextField> TitleField { get; }

    public ClipId? Selected { get; private set; }

    public double Playhead { get; private set; }

    public bool Playing { get; private set; }

    public double PixelsPerSecond { get; private set; }

    public double ScrollSeconds { get; private set; }

    public bool SnappingEnabled { get; set; } = true;

    public InspectorTab Tab { get; set; } = InspectorTab.Clip;

    public EditorDrag? Drag { get; private set; }

    /// <summary>The time a drag snapped to, drawn as a guide line.</summary>
    public double? SnapGuide { get; private set; }

    /// <summary>The last edit's message (errors and confirmations), shown in the status line.</summary>
    public string? Status { get; private set; }

    public ExportSheet? Export { get; private set; }

    private int _mediaGeneration;
    private bool _zoomFitted;
    private bool _fittedEmpty;

    public TimelineScale Scale => new(PixelsPerSecond, ScrollSeconds);

    public double FrameDuration => 1 / Project.FrameRate;

    /// <summary>Layout bounds recorded at paint time by probes (timeline lanes, sliders), for hit-testing drags.</summary>
    public IReadOnlyDictionary<string, Bounds<Pixels>> LayoutBounds => _bounds;

    public static Entity<EditorView> Build(Window window, App cx, Project project, EditorOptions? options = null) =>
        cx.New<EditorView>(c => new EditorView(window, c, project, options));

    /// <summary>Media files to open in a new project, or a project file to open, instead of the demo (from the command line).</summary>
    public static IReadOnlyList<string> StartupFiles { get; set; } = [];

    /// <summary>The window options of the editor window (shared by Launch and New Window).</summary>
    public static WindowOptions EditorWindowOptions(App cx) => SampleApp.WindowOptions(cx, "Video Editor", 1320, 840, 980, 640);

    public static void Launch(App cx)
    {
        BindKeys(cx);
        SetAppMenus(cx);
        IReadOnlyList<string> files = StartupFiles;
        string? projectFile = files.FirstOrDefault(f => f.EndsWith(ProjectFile.Extension, StringComparison.OrdinalIgnoreCase));
        Project project = files.Count > 0 ? DemoProject.Empty("Untitled") : DemoProject.Create();
        string? loadError = null;
        if (projectFile is not null)
        {
            try
            {
                project = ProjectFile.Deserialize(File.ReadAllText(projectFile), projectFile);
            }
            catch (Exception e) when (e is ProjectFileException or IOException or UnauthorizedAccessException)
            {
                loadError = e.Message;
                projectFile = null;
            }
        }
        var options = new EditorOptions
        {
            ProjectPath = projectFile,
            Audio = (app, p) => AudioOutput.TryOpen() is { } sink
                ? new AudioPlayback(sink, new AudioMixer(new FileAudioCache(app.BackgroundExecutor)), p, AudioPumping.Threads, app.BackgroundExecutor)
                : null,
        };
        Task<WindowHandle<EditorView>> opening = cx.OpenWindow(EditorWindowOptions(cx), (w, a) => Build(w, a, project, options));
        string? state = SampleApp.State;
        _ = cx.Spawn(async acx =>
        {
            WindowHandle<EditorView> handle = await opening;
            Entity<EditorView> root = acx.Update(app => handle.RootView(app));
            if (files.Count > 0 && projectFile is null && loadError is null)
            {
                acx.Update(app => handle.Update(app, (window, a) => window.Focus(root.Read(a).FocusHandle)));
                await root.Read(acx.App).ImportFilesAsync(files, root.Downgrade(acx.App), acx, DropPlacement.AppendToTracks);
                return;
            }
            acx.Update(app => handle.Update(app, (window, a) =>
            {
                EditorView view = root.Read(a);
                window.Focus(view.FocusHandle);
                root.Update(a, (v, c) =>
                {
                    if (loadError is not null)
                    {
                        v.Status = loadError;
                        c.Notify();
                        return;
                    }
                    if (projectFile is not null)
                    {
                        return;
                    }
                    // Start on a frame with a title on screen, the title selected in the inspector.
                    v.Seek(2.2, c);
                    if (v.Project.Track(DemoProject.TitlesTrack)?.ClipAt(2.2) is { } title)
                    {
                        v.Select(title.Id, c);
                    }
                    v.ShowState(state, window, c);
                });
            }));
        });
        cx.Activate(true);
    }

    /// <summary><c>--state</c> for screenshots: <c>canvas</c> (the canvas tab), <c>export</c> (the export sheet), <c>file-menu</c>, <c>drop</c> (a file drag over the timeline), <c>unsaved</c> (the close prompt).</summary>
    private void ShowState(string? state, Window window, Context<EditorView> cx)
    {
        switch (state)
        {
            case "canvas":
                Tab = InspectorTab.Canvas;
                break;
            case "export":
                OpenExport(window, cx);
                break;
            case "file-menu":
                FileMenuOpen = true;
                break;
            case "drop":
                if (Project.Track(DemoProject.OverlayTrack) is { } overlay)
                {
                    DropHover = new DropTarget(overlay.Id, 17);
                    DropHoverLabel = "beach.mp4";
                }
                break;
            case "unsaved":
                Apply(p => Edits.SetCanvas(p, p.Canvas with { Padding = 0.08 }), cx);
                PendingWork = cx.Spawn(async (weak, acx) => await ConfirmDiscardAsync(window, weak, acx.App));
                break;
        }
        cx.Notify();
    }

    public static void BindKeys(App cx)
    {
        const string Editor = "VideoEditor && !UiTextField";
        cx.BindKeys(
            KeyBinding.Create("space", new PlayPause(), Editor),
            KeyBinding.Create("s", new SplitAtPlayhead(), Editor),
            KeyBinding.Create("secondary-b", new SplitAtPlayhead(), Editor),
            KeyBinding.Create("backspace", new DeleteSelection(), Editor),
            KeyBinding.Create("delete", new DeleteSelection(), Editor),
            KeyBinding.Create("shift-backspace", new RippleDeleteSelection(), Editor),
            KeyBinding.Create("shift-delete", new RippleDeleteSelection(), Editor),
            KeyBinding.Create("secondary-z", new UndoEdit(), "VideoEditor"),
            KeyBinding.Create("secondary-shift-z", new RedoEdit(), "VideoEditor"),
            KeyBinding.Create("ctrl-y", new RedoEdit(), "VideoEditor"),
            KeyBinding.Create("left", new StepBackward(), Editor),
            KeyBinding.Create("right", new StepForward(), Editor),
            KeyBinding.Create("up", new PreviousEdit(), Editor),
            KeyBinding.Create("down", new NextEdit(), Editor),
            KeyBinding.Create("home", new JumpToStart(), Editor),
            KeyBinding.Create("end", new JumpToEnd(), Editor),
            KeyBinding.Create("secondary-=", new ZoomIn(), "VideoEditor"),
            KeyBinding.Create("secondary--", new ZoomOut(), "VideoEditor"),
            KeyBinding.Create("secondary-n", new NewProject(), "VideoEditor"),
            KeyBinding.Create("secondary-o", new OpenProject(), "VideoEditor"),
            KeyBinding.Create("secondary-s", new SaveProject(), "VideoEditor"),
            KeyBinding.Create("secondary-shift-s", new SaveProjectAs(), "VideoEditor"),
            KeyBinding.Create("secondary-i", new ImportMedia(), "VideoEditor"));
    }

    /// <summary>The File menu in the app menu bar (macOS shows it; elsewhere the in-window File menu has the same commands).</summary>
    public static void SetAppMenus(App cx) =>
        cx.SetMenus(new Menu("Video Editor"), new Menu("File").WithItems(
            MenuItem.ForAction("New Project", new NewProject()),
            MenuItem.ForAction("Open…", new OpenProject()),
            MenuItem.Divider(),
            MenuItem.ForAction("Save", new SaveProject()),
            MenuItem.ForAction("Save As…", new SaveProjectAs()),
            MenuItem.Divider(),
            MenuItem.ForAction("Import Media…", new ImportMedia())));

    // ---- Editing ---------------------------------------------------------------------------

    /// <summary>Runs an edit through the history; on failure shows why in the status line.</summary>
    public bool Apply(Func<Project, Project> edit, Context<EditorView> cx, string? coalesceKey = null, string? done = null)
    {
        bool ok = History.TryExecute(edit, coalesceKey, out string? error);
        Status = ok ? done ?? Status : error;
        if (ok)
        {
            ValidateSelection(cx);
            Audio?.SetProject(Project);
        }
        cx.Notify();
        return ok;
    }

    public void Select(ClipId? clip, Context<EditorView> cx)
    {
        Selected = clip;
        if (clip is { } id && Project.Clip(id) is { } selected)
        {
            Tab = InspectorTab.Clip;
            if (selected.Text is { } text)
            {
                TitleField.Update(cx, (field, fc) => field.SetText(text, fc));
            }
        }
        cx.Notify();
    }

    private void ValidateSelection(Context<EditorView> cx)
    {
        if (Selected is { } id && Project.Clip(id) is null)
        {
            Selected = null;
        }
    }

    private void SetSelectedText(string text, Context<EditorView> cx)
    {
        if (Selected is not { } id || Project.Clip(id) is not { Text: not null })
        {
            return;
        }
        Apply(p => Edits.UpdateClip(p, id, c => c with { Text = text, Name = text.Length == 0 ? "Title" : text }), cx, $"text:{id.Value}");
    }

    public void Undo(Context<EditorView> cx)
    {
        Status = History.Undo() ? "Undo" : "Nothing to undo";
        ValidateSelection(cx);
        Audio?.SetProject(Project);
        SyncTitleField(cx);
        cx.Notify();
    }

    public void Redo(Context<EditorView> cx)
    {
        Status = History.Redo() ? "Redo" : "Nothing to redo";
        ValidateSelection(cx);
        Audio?.SetProject(Project);
        SyncTitleField(cx);
        cx.Notify();
    }

    private void SyncTitleField(Context<EditorView> cx)
    {
        if (Selected is { } id && Project.Clip(id) is { Text: { } text })
        {
            TitleField.Update(cx, (field, fc) => field.SetText(text, fc));
        }
    }

    /// <summary>Splits the selected clip at the playhead, or every clip under it when nothing (or nothing there) is selected.</summary>
    public void Split(Context<EditorView> cx)
    {
        ClipId? only = Selected is { } id && Project.Clip(id) is { } clip && clip.Contains(Playhead) ? id : null;
        Apply(p => Edits.SplitAt(p, Playhead, only), cx, done: "Split at " + Timecode.Format(Playhead, Project.FrameRate));
    }

    public void DeleteSelected(bool ripple, Context<EditorView> cx)
    {
        if (Selected is not { } id || Project.Clip(id) is not { } clip)
        {
            return;
        }
        if (Apply(p => ripple ? Edits.RippleDelete(p, id) : Edits.DeleteClip(p, id), cx, done: $"Deleted {clip.Name}"))
        {
            Selected = null;
        }
    }

    /// <summary>Adds <paramref name="asset"/> at <paramref name="time"/> on <paramref name="track"/> (or the first track that takes it).</summary>
    public bool AddToTimeline(AssetId asset, double time, TrackId? track, Context<EditorView> cx)
    {
        if (Project.Asset(asset) is not { } media)
        {
            return false;
        }
        TrackId? target = track is { } t && Project.Track(t)?.Accepts(media.Kind) == true ? t
            : Project.Tracks.FirstOrDefault(tr => tr.Accepts(media.Kind) && tr.Kind != TrackKind.Overlay)?.Id ?? Project.Tracks.FirstOrDefault(tr => tr.Accepts(media.Kind))?.Id;
        if (target is not { } targetId)
        {
            Status = $"No track takes {media.Kind.ToString().ToLowerInvariant()} media";
            cx.Notify();
            return false;
        }
        ClipId added = default;
        bool ok = Apply(p =>
        {
            (Project next, ClipId id) = Edits.AddClip(p, targetId, asset, Math.Max(0, time));
            added = id;
            return next;
        }, cx, done: $"Added {media.Name}");
        if (ok)
        {
            Select(added, cx);
        }
        return ok;
    }

    public AssetId AddAsset(MediaAsset asset, Context<EditorView> cx)
    {
        AssetId id = default;
        Apply(p =>
        {
            (Project next, AssetId added) = Edits.AddAsset(p, asset);
            id = added;
            return next;
        }, cx, done: $"Imported {asset.Name}");
        return id;
    }

    /// <summary>
    /// Probes <paramref name="paths"/> on the background executor and adds them to the bin, in order; with
    /// <paramref name="placement"/>, also puts them on the timeline: appended to the end of their tracks, or one after
    /// another from <paramref name="at"/> (a drop on the timeline: the track under the pointer when it takes the
    /// media, else the first track that does). Folders are skipped; unreadable files are reported in the status line.
    /// </summary>
    public async Task ImportFilesAsync(IReadOnlyList<string> paths, WeakEntity<EditorView> weak, AsyncApp acx,
        DropPlacement placement = DropPlacement.BinOnly, DropTarget at = default)
    {
        double time = at.Time;
        int imported = 0;
        foreach (string path in paths)
        {
            if (Directory.Exists(path))
            {
                continue;
            }
            // Stills are decoded here (synchronously, on the background executor); video and audio are probed by ffprobe.
            MediaAsset? asset = MediaLibrary.IsImagePath(path)
                ? await acx.BackgroundExecutor.Run(() => MediaLibrary.ProbeImage(path))
                : await acx.BackgroundExecutor.Spawn(() => MediaLibrary.ProbeFileAsync(path));
            weak.Update(acx.App, (v, c) =>
            {
                if (asset is null)
                {
                    v.Status = Ffmpeg.IsAvailable || MediaLibrary.IsImagePath(path) ? $"Can't read {Path.GetFileName(path)}" : $"Install ffmpeg to import {Path.GetFileName(path)}";
                    c.Notify();
                    return;
                }
                AssetId id = v.AddAsset(asset, c);
                imported++;
                switch (placement)
                {
                    case DropPlacement.BinOnly:
                        break;
                    case DropPlacement.AppendToTracks:
                        if (v.Project.Tracks.FirstOrDefault(t => t.Accepts(asset.Kind) && t.Kind != TrackKind.Overlay) is { } track)
                        {
                            v.AddToTimeline(id, track.Clips.Length > 0 ? track.Clips[^1].End : 0, track.Id, c);
                        }
                        break;
                    case DropPlacement.AtTime:
                        if (v.AddToTimeline(id, time, at.Track, c) && v.Selected is { } added && v.Project.Clip(added) is { } clip)
                        {
                            time = clip.End;
                        }
                        break;
                }
            });
        }
        if (imported > 1)
        {
            weak.Update(acx.App, (v, c) =>
            {
                v.Status = $"Imported {imported} files";
                c.Notify();
            });
        }
    }

    // ---- Playback --------------------------------------------------------------------------

    public void Seek(double time, Context<EditorView> cx)
    {
        Playhead = Timecode.ToFrame(Math.Clamp(time, 0, Math.Max(Project.Duration, 0)), Project.FrameRate);
        if (Playing)
        {
            _playAnchorTime = cx.App.ForegroundExecutor.Now;
            _playAnchorPosition = Playhead;
            // The sound restarts at the new position (what was queued is dropped).
            Audio?.Start(Project, Playhead);
        }
        cx.Notify();
    }

    public void TogglePlayback(Context<EditorView> cx)
    {
        if (Playing)
        {
            Pause(cx);
        }
        else
        {
            Play(cx);
        }
    }

    public void Pause(Context<EditorView> cx)
    {
        Playing = false;
        _playGeneration++;
        Audio?.Stop();
        cx.Notify();
    }

    /// <summary>
    /// Plays from the playhead on a real clock: a foreground timer ticks once per frame and the playhead is set from the
    /// audio clock (what's being heard) while the sound plays, else from the executor's clock, so a slow frame drops
    /// frames instead of slowing playback down and the picture stays in sync with the sound.
    /// </summary>
    public void Play(Context<EditorView> cx)
    {
        if (Project.Duration <= 0)
        {
            return;
        }
        if (Playhead >= Project.Duration - FrameDuration)
        {
            Playhead = 0;
        }
        Playing = true;
        int generation = ++_playGeneration;
        _playAnchorTime = cx.App.ForegroundExecutor.Now;
        _playAnchorPosition = Playhead;
        Audio?.Start(Project, Playhead);
        cx.Notify();
        _ = cx.Spawn(async (weak, acx) =>
        {
            TimeSpan tick = TimeSpan.FromSeconds(1 / Math.Max(1, Project.FrameRate));
            bool running = true;
            while (running)
            {
                await acx.Timer(tick);
                running = false;
                weak.Update(acx.App, (v, c) =>
                {
                    if (!v.Playing || v._playGeneration != generation)
                    {
                        return;
                    }
                    double time = v.PlaybackClock(acx.ForegroundExecutor.Now);
                    if (time >= v.Project.Duration)
                    {
                        v.Playhead = v.Project.Duration;
                        v.Playing = false;
                        v.Audio?.Stop();
                    }
                    else
                    {
                        v.Playhead = time;
                        running = true;
                    }
                    v.FollowPlayhead();
                    c.Notify();
                });
            }
        });
    }

    /// <summary>
    /// The playing position at <paramref name="now"/>: the audio clock once sound is coming out (the executor anchor is
    /// moved along with it, so falling back is seamless), else the time elapsed on the executor since play.
    /// </summary>
    private double PlaybackClock(TimeSpan now)
    {
        if (Audio?.Position is { } heard)
        {
            _playAnchorTime = now;
            _playAnchorPosition = heard;
            return heard;
        }
        return _playAnchorPosition + (now - _playAnchorTime).TotalSeconds;
    }

    /// <summary>Keeps the playhead in view while playing (pages the timeline like an NLE).</summary>
    private void FollowPlayhead()
    {
        if (!_bounds.TryGetValue("lanes", out Bounds<Pixels> lanes))
        {
            return;
        }
        double visible = lanes.Size.Width.Value / PixelsPerSecond;
        if (Playhead > ScrollSeconds + (visible * 0.92) || Playhead < ScrollSeconds)
        {
            ScrollSeconds = Math.Max(0, Playhead - (visible * 0.1));
        }
    }

    private void Step(int frames, Context<EditorView> cx) => Seek(Playhead + (frames * FrameDuration), cx);

    /// <summary>Jumps to the previous/next clip edge on any track (transport skip buttons, up/down keys).</summary>
    public void JumpToEdit(int direction, Context<EditorView> cx)
    {
        double best = direction < 0 ? 0 : Project.Duration;
        foreach (Clip clip in Project.AllClips)
        {
            foreach (double edge in (ReadOnlySpan<double>)[clip.Start, clip.End])
            {
                if (direction < 0 && edge < Playhead - 1e-6 && edge > best)
                {
                    best = edge;
                }
                else if (direction > 0 && edge > Playhead + 1e-6 && edge < best)
                {
                    best = edge;
                }
            }
        }
        Seek(best, cx);
        FollowPlayhead();
    }

    public void SetZoom(double pixelsPerSecond, Context<EditorView> cx, double? anchorTime = null)
    {
        double anchor = anchorTime ?? Playhead;
        double anchorX = (anchor - ScrollSeconds) * PixelsPerSecond;
        PixelsPerSecond = Math.Clamp(pixelsPerSecond, TimelineScale.MinZoom, TimelineScale.MaxZoom);
        ScrollSeconds = Math.Max(0, anchor - (anchorX / PixelsPerSecond));
        cx.Notify();
    }

    // ---- Render ----------------------------------------------------------------------------

    public IIntoElement Render(Window window, Context<EditorView> cx)
    {
        Theme theme = Theme.For(window);
        Entity<EditorView> entity = cx.Entity;
        UpdateWindowTitle(window, theme);
        if (Export is null && SheetFocus.IsFocused(window))
        {
            // The export sheet closed: keys go back to the editor.
            window.Focus(FocusHandle);
        }
        if ((!_zoomFitted || (_fittedEmpty && Project.Duration > 0)) && window.ViewportSize.Width.Value > 0)
        {
            // Open with the whole project in view (and refit once media lands in an empty project).
            _zoomFitted = true;
            _fittedEmpty = Project.Duration <= 0;
            double lanes = window.ViewportSize.Width.Value - MediaBinWidth(theme) - TimelineLayout.HeaderWidth - 24;
            PixelsPerSecond = Math.Clamp(lanes / Math.Max(5, Project.Duration), TimelineScale.MinZoom, TimelineScale.MaxZoom);
        }
        if (!cx.App.HasActiveDrag && DropHover is not null && SampleApp.State != "drop")
        {
            DropHover = null;
        }
        Div editor = Div()
            .Flex()
            .FlexCol()
            .Flex1()
            .MinW0()
            .MinH0()
            .Child(Div().Flex().FlexRow().Flex1().MinH0()
                .Child(RenderPreview(window, cx, theme))
                .Child(RenderInspector(window, cx, theme)))
            .Child(RenderTransport(window, cx, theme))
            .Child(RenderTimeline(window, cx, theme));
        Div body = Div()
            .Flex()
            .FlexRow()
            .SizeFull()
            .Child(RenderMediaBin(window, cx, theme))
            .Child(theme.IsWindows ? WindowChrome.ContentLayer(theme, editor, ContentCorner.RoundedTopLeft) : editor);
        Div root = WindowChrome.Frame(window, cx.App, theme, body, RenderToolbar(window, cx, theme))
            .KeyContext("VideoEditor")
            .TrackFocus(FocusHandle)
            .OnAction(cx.Listener<PlayPause>((v, _, _, c) => v.TogglePlayback(c)))
            .OnAction(cx.Listener<SplitAtPlayhead>((v, _, _, c) => v.Split(c)))
            .OnAction(cx.Listener<DeleteSelection>((v, _, _, c) => v.DeleteSelected(false, c)))
            .OnAction(cx.Listener<RippleDeleteSelection>((v, _, _, c) => v.DeleteSelected(true, c)))
            .OnAction(cx.Listener<UndoEdit>((v, _, _, c) => v.Undo(c)))
            .OnAction(cx.Listener<RedoEdit>((v, _, _, c) => v.Redo(c)))
            .OnAction(cx.Listener<StepBackward>((v, _, _, c) => v.Step(-1, c)))
            .OnAction(cx.Listener<StepForward>((v, _, _, c) => v.Step(1, c)))
            .OnAction(cx.Listener<PreviousEdit>((v, _, _, c) => v.JumpToEdit(-1, c)))
            .OnAction(cx.Listener<NextEdit>((v, _, _, c) => v.JumpToEdit(1, c)))
            .OnAction(cx.Listener<JumpToStart>((v, _, _, c) => v.Seek(0, c)))
            .OnAction(cx.Listener<JumpToEnd>((v, _, _, c) => v.Seek(v.Project.Duration, c)))
            .OnAction(cx.Listener<ZoomIn>((v, _, _, c) => v.SetZoom(v.PixelsPerSecond * 1.25, c)))
            .OnAction(cx.Listener<ZoomOut>((v, _, _, c) => v.SetZoom(v.PixelsPerSecond / 1.25, c)))
            .OnAction(cx.Listener<NewProject>((v, _, w, c) => v.NewDocument(w, c)))
            .OnAction(cx.Listener<OpenProject>((v, _, w, c) => v.OpenDocument(w, c)))
            .OnAction(cx.Listener<SaveProject>((v, _, w, c) => v.SaveDocument(SaveMode.Save, w, c)))
            .OnAction(cx.Listener<SaveProjectAs>((v, _, w, c) => v.SaveDocument(SaveMode.SaveAs, w, c)))
            .OnAction(cx.Listener<ImportMedia>((v, _, _, c) => v.PromptImport(c)))
            .Child(DragTracker(entity));
        if (FileMenuOpen)
        {
            root = root.Child(RenderFileMenu(window, cx, theme));
        }
        if (Export is { } export)
        {
            root = root.Child(RenderExportSheet(window, cx, theme, export));
        }
        return root;
    }

    /// <summary>Records an element's bounds at paint time under <paramref name="key"/> (absolutely fills its parent).</summary>
    private Canvas Probe(string key) => (Canvas)Canvas((bounds, _, _) => _bounds[key] = bounds).Absolute().Inset(Px(0));

    /// <summary>
    /// While a drag is active, follows the mouse anywhere in the window (element listeners only fire over their element)
    /// and ends the drag on mouse up.
    /// </summary>
    private Canvas DragTracker(Entity<EditorView> entity)
    {
        bool dragging = Drag is not null;
        return (Canvas)Canvas((_, window, app) =>
        {
            if (!dragging)
            {
                return;
            }
            window.OnMouseEvent<MouseMoveEvent>((e, phase, w, a) =>
            {
                if (phase == DispatchPhase.Bubble)
                {
                    entity.Update(a, (v, c) => v.DragTo(e.Position, e.Modifiers, c));
                }
            });
            window.OnMouseEvent<MouseUpEvent>((e, phase, w, a) =>
            {
                if (phase == DispatchPhase.Bubble && e.Button == MouseButton.Left)
                {
                    entity.Update(a, (v, c) => v.EndDrag(c));
                }
            });
        }).Absolute().Size(Px(0));
    }

    private void BeginDrag(EditorDrag drag, Context<EditorView> cx)
    {
        Drag = drag;
        if (drag.Kind == DragKind.Scrub && Playing)
        {
            Pause(cx);
        }
        cx.Notify();
    }

    public void EndDrag(Context<EditorView> cx)
    {
        Drag = null;
        SnapGuide = null;
        History.EndGesture();
        cx.Notify();
    }

    public void DragTo(Point<Pixels> position, Modifiers modifiers, Context<EditorView> cx)
    {
        if (Drag is not { } drag)
        {
            return;
        }
        switch (drag.Kind)
        {
            case DragKind.Scrub:
            case DragKind.Move:
            case DragKind.TrimStart:
            case DragKind.TrimEnd:
                TimelineDragTo(drag, position, modifiers, cx);
                break;
        }
        cx.Notify();
    }

    private int NextGesture() => ++_gesture;
}
