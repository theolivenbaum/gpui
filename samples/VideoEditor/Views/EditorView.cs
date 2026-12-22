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

public enum InspectorTab
{
    Clip,
    Canvas,
}

/// <summary>What a mouse drag on the timeline or a slider is doing.</summary>
public enum DragKind
{
    Move,
    TrimStart,
    TrimEnd,
    Scrub,
    Slider,
}

/// <summary>An in-progress drag. <paramref name="GrabOffset"/> is the mouse's distance from the clip start, in seconds.</summary>
public sealed record EditorDrag(DragKind Kind, int Gesture, ClipId? Clip = null, double GrabOffset = 0, string? SliderId = null, double SliderMin = 0, double SliderMax = 1,
    Action<EditorView, double, Context<EditorView>>? SliderApply = null);

/// <summary>A media bin item being dragged onto the timeline.</summary>
public sealed record MediaDrag(AssetId Asset, string Name, MediaKind Kind);

/// <summary>
/// The editor window: media bin, preview, inspector, transport and timeline, in a light macOS look (inspired by modern
/// screen-recording editors: a framed canvas on a gradient, segmented inspector tabs, rounded light-blue clips, a red
/// playhead). The editing model is Cut's: commands on an immutable project with snapshot undo.
/// </summary>
public sealed partial class EditorView : IRender<EditorView>
{
    private readonly Compositor _compositor = new();
    private readonly Dictionary<string, Bounds<Pixels>> _bounds = [];
    private int _gesture;
    private int _playGeneration;
    private TimeSpan _playAnchorTime;
    private double _playAnchorPosition;

    public EditorView(Window window, Context<EditorView> cx, Project project)
    {
        History = new EditHistory(project);
        FocusHandle = cx.App.FocusHandle();
        Media = new MediaLibrary(cx.App.ForegroundExecutor, cx.App.BackgroundExecutor, cx.App.TextSystem);
        WeakEntity<EditorView> weak = cx.WeakEntity;
        App app = cx.App;
        Media.Changed += () =>
        {
            _mediaGeneration++;
            weak.Update(app, (_, c) => c.Notify());
        };
        TitleField = cx.New<TextField>(_ => new TextField { FocusHandle = cx.App.FocusHandle(), Placeholder = "Title text" });
        TitleField.Read(cx.App).Changed = (text, a) => weak.Update(a, (v, c) => v.SetSelectedText(text, c));
        PixelsPerSecond = 44;
        cx.OnRelease((v, _) => v.Media.Dispose()).Detach();
    }

    public EditHistory History { get; }

    public Project Project => History.Project;

    public MediaLibrary Media { get; }

    public FocusHandle FocusHandle { get; }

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

    public static Entity<EditorView> Build(Window window, App cx, Project project) =>
        cx.New<EditorView>(c => new EditorView(window, c, project));

    /// <summary>Media files to open in a new project instead of the demo (from the command line).</summary>
    public static IReadOnlyList<string> StartupFiles { get; set; } = [];

    public static void Launch(App cx)
    {
        BindKeys(cx);
        IReadOnlyList<string> files = StartupFiles;
        Project project = files.Count > 0 ? DemoProject.Empty("Untitled") : DemoProject.Create();
        Task<WindowHandle<EditorView>> opening = cx.OpenWindow(SampleApp.WindowOptions(cx, "Video Editor", 1320, 840, 980, 640), (w, a) => Build(w, a, project));
        _ = cx.Spawn(async acx =>
        {
            WindowHandle<EditorView> handle = await opening;
            if (files.Count > 0)
            {
                Entity<EditorView> root = acx.Update(app => handle.RootView(app));
                acx.Update(app => handle.Update(app, (window, a) => window.Focus(root.Read(a).FocusHandle)));
                await root.Read(acx.App).ImportFilesAsync(files, root.Downgrade(acx.App), acx, place: true);
                return;
            }
            acx.Update(app => handle.Update(app, (window, a) =>
            {
                EditorView view = handle.RootView(a).Read(a);
                window.Focus(view.FocusHandle);
                // Start on a frame with a title on screen, the title selected in the inspector.
                handle.RootView(a).Update(a, (v, c) =>
                {
                    v.Seek(2.2, c);
                    if (v.Project.Track(DemoProject.TitlesTrack)?.ClipAt(2.2) is { } title)
                    {
                        v.Select(title.Id, c);
                    }
                });
            }));
        });
        cx.Activate(true);
    }

    public static void BindKeys(App cx)
    {
        const string Editor = "VideoEditor && !TextField";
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
            KeyBinding.Create("backspace", new Backspace(), "TextField"),
            KeyBinding.Create("delete", new Delete(), "TextField"),
            KeyBinding.Create("left", new Left(), "TextField"),
            KeyBinding.Create("right", new Right(), "TextField"),
            KeyBinding.Create("shift-left", new SelectLeft(), "TextField"),
            KeyBinding.Create("shift-right", new SelectRight(), "TextField"),
            KeyBinding.Create("secondary-a", new SelectAll(), "TextField"),
            KeyBinding.Create("secondary-v", new Paste(), "TextField"),
            KeyBinding.Create("secondary-c", new Copy(), "TextField"),
            KeyBinding.Create("secondary-x", new Cut(), "TextField"),
            KeyBinding.Create("home", new Home(), "TextField"),
            KeyBinding.Create("end", new End(), "TextField"));
    }

    // ---- Editing ---------------------------------------------------------------------------

    /// <summary>Runs an edit through the history; on failure shows why in the status line.</summary>
    public bool Apply(Func<Project, Project> edit, Context<EditorView> cx, string? coalesceKey = null, string? done = null)
    {
        bool ok = History.TryExecute(edit, coalesceKey, out string? error);
        Status = ok ? done ?? Status : error;
        if (ok)
        {
            ValidateSelection(cx);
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
                TitleField.Update(cx, (field, fc) => field.SetContent(text, fc));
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
        SyncTitleField(cx);
        cx.Notify();
    }

    public void Redo(Context<EditorView> cx)
    {
        Status = History.Redo() ? "Redo" : "Nothing to redo";
        ValidateSelection(cx);
        SyncTitleField(cx);
        cx.Notify();
    }

    private void SyncTitleField(Context<EditorView> cx)
    {
        if (Selected is { } id && Project.Clip(id) is { Text: { } text })
        {
            TitleField.Update(cx, (field, fc) => field.SetContent(text, fc));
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

    /// <summary>Probes and adds files to the bin; with <paramref name="place"/>, also appends each to the end of its track.</summary>
    public async Task ImportFilesAsync(IReadOnlyList<string> paths, WeakEntity<EditorView> weak, AsyncApp acx, bool place = false)
    {
        foreach (string path in paths)
        {
            MediaAsset? asset = await acx.BackgroundExecutor.Spawn(() => MediaLibrary.ProbeFileAsync(path));
            weak.Update(acx.App, (v, c) =>
            {
                if (asset is null)
                {
                    v.Status = Ffmpeg.IsAvailable ? $"Can't read {Path.GetFileName(path)}" : $"Install ffmpeg to import {Path.GetFileName(path)}";
                    c.Notify();
                }
                else
                {
                    AssetId id = v.AddAsset(asset, c);
                    if (place && v.Project.Tracks.FirstOrDefault(t => t.Accepts(asset.Kind) && t.Kind != TrackKind.Overlay) is { } track)
                    {
                        v.AddToTimeline(id, track.Clips.Length > 0 ? track.Clips[^1].End : 0, track.Id, c);
                    }
                }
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
        cx.Notify();
    }

    /// <summary>
    /// Plays from the playhead on a real clock: a foreground timer ticks once per frame and the playhead is set from the
    /// executor's clock (so a slow frame drops frames instead of slowing playback down).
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
                    double time = v._playAnchorPosition + (acx.ForegroundExecutor.Now - v._playAnchorTime).TotalSeconds;
                    if (time >= v.Project.Duration)
                    {
                        v.Playhead = v.Project.Duration;
                        v.Playing = false;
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
        if ((!_zoomFitted || (_fittedEmpty && Project.Duration > 0)) && window.ViewportSize.Width.Value > 0)
        {
            // Open with the whole project in view (and refit once media lands in an empty project).
            _zoomFitted = true;
            _fittedEmpty = Project.Duration <= 0;
            double lanes = window.ViewportSize.Width.Value - Theme.SidebarWidth - TimelineLayout.HeaderWidth - 24;
            PixelsPerSecond = Math.Clamp(lanes / Math.Max(5, Project.Duration), TimelineScale.MinZoom, TimelineScale.MaxZoom);
        }
        Div body = Div()
            .Flex()
            .FlexRow()
            .SizeFull()
            .Child(RenderMediaBin(window, cx, theme))
            .Child(Div().Flex().FlexCol().Flex1().MinW0()
                .Child(Div().Flex().FlexRow().Flex1().MinH0()
                    .Child(RenderPreview(window, cx, theme))
                    .Child(RenderInspector(window, cx, theme)))
                .Child(RenderTransport(window, cx, theme))
                .Child(RenderTimeline(window, cx, theme)));
        Div root = WindowChrome.Frame(window, cx.App, theme, body, RenderTitlebar(window, cx, theme))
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
            .Child(DragTracker(entity));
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
            case DragKind.Slider:
                if (drag.SliderId is { } id && _bounds.TryGetValue(id, out Bounds<Pixels> track) && drag.SliderApply is { } apply)
                {
                    double fraction = Math.Clamp((position.X.Value - track.Left.Value) / Math.Max(1, track.Size.Width.Value), 0, 1);
                    apply(this, drag.SliderMin + (fraction * (drag.SliderMax - drag.SliderMin)), cx);
                }
                break;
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
