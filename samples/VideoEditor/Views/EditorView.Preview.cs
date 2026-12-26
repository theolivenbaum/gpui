using Gpui.Samples.VideoEditor.Media;
using Gpui.Samples.VideoEditor.Model;

namespace Gpui.Samples.VideoEditor.Views;

public sealed partial class EditorView
{
    private RenderImage? _previewImage;
    private VideoFrame? _previewFrame;
    private (int Version, double Time, int Width, int Height, int Media) _previewKey;
    private readonly Dictionary<string, SliderDrag> _sliderDrags = [];
    private int _sliderGesture;

    /// <summary>How many preview frames were composited (tests check caching).</summary>
    public int PreviewRenders { get; private set; }

    /// <summary>How many preview images were created (one per preview size: frames are composited into it in place).</summary>
    public int PreviewImagesCreated { get; private set; }

    /// <summary>The last composited preview frame.</summary>
    public VideoFrame? PreviewFrame => _previewFrame;

    /// <summary>The image the preview paints (its pixels are rewritten in place for each new frame).</summary>
    public RenderImage? PreviewImage => _previewImage;

    // ---- Toolbar ----------------------------------------------------------------------------------------------

    private Div RenderToolbar(Window window, Context<EditorView> cx, Theme theme)
    {
        ControlState undo = History.CanUndo ? ControlState.Normal : ControlState.Disabled;
        ControlState redo = History.CanRedo ? ControlState.Normal : ControlState.Disabled;
        ControlState export = Project.Duration > 0 ? ControlState.Normal : ControlState.Disabled;
        Div fileButton = theme.IsWindows
            ? Controls.Button("file-menu-button", theme, "File", cx.Listener<ClickEvent>((v, _, _, c) => v.ToggleFileMenu(c)), Symbol.Document, ButtonKind.Toolbar)
                .Child(Controls.Icon(Symbol.ChevronDown, theme.SecondaryText, 12))
            : Controls.IconButton("file-menu-button", theme, Symbol.Document, cx.Listener<ClickEvent>((v, _, _, c) => v.ToggleFileMenu(c)),
                toggled: FileMenuOpen, tooltip: "File");
        fileButton = fileButton.Relative().Child(Probe("file-menu-button"));
        Div exportButton = Controls.Button("export", theme, "Export", cx.Listener<ClickEvent>((v, _, w, c) => v.OpenExport(w, c)), Symbol.Export,
            ButtonKind.Primary, state: export);
        if (theme.IsWindows)
        {
            // A Clipchamp-like command bar: File, the media commands, undo/redo; the project name; Export.
            Div leading = Div()
                .Flex()
                .FlexRow()
                .ItemsCenter()
                .Gap(Px(4))
                .Child(fileButton)
                .Child(Controls.Separator(theme, Orientation.Vertical, 20).Mx(Px(4)))
                .Child(Controls.Button("import", theme, "Import media", cx.Listener<ClickEvent>((v, _, _, c) => v.PromptImport(c)), Symbol.Import, ButtonKind.Toolbar))
                .Child(Controls.Button("new-title", theme, "Title", cx.Listener<ClickEvent>((v, _, _, c) => v.AddTitleAsset(c)), Icons.Source(Icon.Text), ButtonKind.Toolbar))
                .Child(Controls.Button("generate", theme, "Generate", cx.Listener<ClickEvent>((v, _, _, c) => v.AddGenerated(c)), Icons.Source(Icon.Sparkles), ButtonKind.Toolbar))
                .Child(Controls.Separator(theme, Orientation.Vertical, 20).Mx(Px(4)))
                .Child(Controls.IconButton("undo", theme, Symbol.Undo, cx.Listener<ClickEvent>((v, _, _, c) => v.Undo(c)), state: undo, tooltip: "Undo", color: theme.Text))
                .Child(Controls.IconButton("redo", theme, Symbol.Redo, cx.Listener<ClickEvent>((v, _, _, c) => v.Redo(c)), state: redo, tooltip: "Redo", color: theme.Text));
            Div center = Div()
                .Flex()
                .FlexRow()
                .ItemsCenter()
                .JustifyCenter()
                .Flex1()
                .MinW0()
                .Gap(Px(8))
                .Child(Div().Truncate().FontWeight(FontWeight.Semibold).Child(DocumentName))
                .When(IsDirty, d => d.Child(Controls.Badge(theme, "Edited")))
                .Child(Div().TextColor(theme.SecondaryText).Child(Timecode.Format(Project.Duration, Project.FrameRate)));
            return WindowChrome.Toolbar(window, cx.App, theme, WindowTitle(theme), leading: leading, center: center, trailing: exportButton,
                appIcon: Icons.Source(Icon.Film));
        }
        Div title = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .MinW0()
            .Gap(Px(6))
            .Child(Div().Truncate().FontWeight(FontWeight.Semibold).TextColor(window.IsActive ? theme.Text : theme.TertiaryText).Child(DocumentName))
            .When(IsDirty, d => d.Child(Div().TextColor(theme.TertiaryText).Child("— Edited")))
            .Child(Div().TextColor(theme.SecondaryText).Child("· " + Timecode.Format(Project.Duration, Project.FrameRate)));
        Div trailing = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(2))
            .Child(Controls.IconButton("undo", theme, Symbol.Undo, cx.Listener<ClickEvent>((v, _, _, c) => v.Undo(c)), state: undo, tooltip: "Undo"))
            .Child(Controls.IconButton("redo", theme, Symbol.Redo, cx.Listener<ClickEvent>((v, _, _, c) => v.Redo(c)), state: redo, tooltip: "Redo"))
            .Child(Div().W(Px(8)))
            .Child(exportButton);
        Div leadingMac = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(2))
            .Child(fileButton)
            .Child(Controls.IconButton("import-toolbar", theme, Symbol.Import, cx.Listener<ClickEvent>((v, _, _, c) => v.PromptImport(c)), tooltip: "Import media"));
        return WindowChrome.Toolbar(window, cx.App, theme, DocumentName, leading: leadingMac, center: title, trailing: trailing);
    }

    private void ToggleFileMenu(Context<EditorView> cx)
    {
        FileMenuOpen = !FileMenuOpen;
        cx.Notify();
    }

    // ---- Preview ----------------------------------------------------------------------------------------------

    private Div RenderPreview(Window window, Context<EditorView> cx, Theme theme)
    {
        double aspect = Project.Canvas.Aspect;
        float radius = theme.Metrics.CardRadius;
        return Div()
            .Flex1()
            .MinW0()
            .Relative()
            .Bg(theme.Canvas)
            .Child(ContainerQuery((size, _, _) =>
            {
                const float Margin = 28;
                float availW = Math.Max(40, size.Width.Value - (2 * Margin)), availH = Math.Max(40, size.Height.Value - (2 * Margin));
                float w = availW, h = (float)(availW / aspect);
                if (h > availH)
                {
                    h = availH;
                    w = (float)(availH * aspect);
                }
                w = MathF.Floor(w);
                h = MathF.Floor(h);
                return Div()
                    .SizeFull()
                    .Flex()
                    .ItemsCenter()
                    .JustifyCenter()
                    .Child(Div()
                        .W(Px(w))
                        .H(Px(h))
                        .Rounded(Px(radius))
                        .Shadow(theme.CardShadow)
                        .Child(Canvas((bounds, win, _) => PaintPreview(bounds, win, radius)).SizeFull())
                        .Child(Div().Absolute().Inset(Px(0)).Rounded(Px(radius)).Border1().BorderColor(theme.Border)));
            }))
            .When(Status is not null, d => d.Child(Div().Absolute().Left(Px(14)).Bottom(Px(8)).TextSize(Px(theme.Metrics.CaptionText)).TextColor(theme.SecondaryText).Child(Status!)));
    }

    /// <summary>Composites the frame at the playhead at the preview's device-pixel size (cached until something changes).</summary>
    private void PaintPreview(Bounds<Pixels> bounds, Window window, float radius)
    {
        float scale = window.ScaleFactor;
        int w = Math.Max(2, (int)MathF.Round(bounds.Size.Width.Value * scale)), h = Math.Max(2, (int)MathF.Round(bounds.Size.Height.Value * scale));
        RenderImage image = UpdatePreviewImage(w, h, window);
        window.PaintImage(bounds, bounds, Corners<Pixels>.All(Px(radius)), image, 0, false);
    }

    /// <summary>
    /// The preview image at <paramref name="width"/> × <paramref name="height"/> showing the playhead's frame. One image
    /// per size: a new frame is composited straight into its pixels and marked changed, so the window re-uploads it into
    /// the atlas tile it already has (no new image, no allocation per frame). A new size replaces the image.
    /// </summary>
    internal RenderImage UpdatePreviewImage(int width, int height, Window? window)
    {
        var key = (History.Version, Playhead, width, height, _mediaGeneration);
        if (_previewImage is null || _previewFrame is null || _previewFrame.Width != width || _previewFrame.Height != height)
        {
            if (_previewImage is not null)
            {
                window?.DropImage(_previewImage);
            }
            _previewFrame = new VideoFrame(width, height);
            _compositor.Compose(Project, Playhead, _previewFrame, Media);
            _previewImage = RenderImage.FromBgra(width, height, _previewFrame.Bytes);
            PreviewImagesCreated++;
            PreviewRenders++;
            _previewKey = key;
        }
        else if (key != _previewKey)
        {
            _compositor.Compose(Project, Playhead, _previewFrame, Media);
            _previewImage.MarkPixelsChanged(0);
            PreviewRenders++;
            _previewKey = key;
        }
        return _previewImage;
    }

    // ---- Transport --------------------------------------------------------------------------------------------

    private Div RenderTransport(Window window, Context<EditorView> cx, Theme theme)
    {
        bool win = theme.IsWindows;
        bool canSplit = Project.AllClips.Any(c => Playhead > c.Start + Edits.MinDuration && Playhead < c.End - Edits.MinDuration);
        Div left = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(6))
            .Flex1()
            .Child(Div().FontWeight(FontWeight.Medium).Child(Timecode.Format(Playhead, Project.FrameRate)))
            .Child(Div().TextColor(theme.TertiaryText).Child("/"))
            .Child(Div().TextColor(theme.SecondaryText).Child(Timecode.Format(Project.Duration, Project.FrameRate)))
            .When(Audio is not null && Playing, d => d.Child(Icons.Of(Icon.Speaker, theme.TertiaryText, 14).Ml(Px(4))));
        float playSize = win ? 36 : 32;
        Div play = Div()
            .WithId("play")
            .Flex()
            .ItemsCenter()
            .JustifyCenter()
            .Size(Px(playSize))
            .RoundedFull()
            .CursorPointer()
            .OnClick(cx.Listener<ClickEvent>((v, _, w, c) =>
            {
                w.Focus(v.FocusHandle);
                v.TogglePlayback(c);
            }));
        // Fluent media transport: an accent-filled play button; macOS: a bordered round button.
        play = win
            ? play.Bg(theme.Accent).Shadow(theme.AccentControlShadow).Interactive(ControlState.Normal, s => s.Bg(theme.AccentHover), s => s.Bg(theme.AccentPressed))
                .Child(Controls.Icon(Playing ? Symbol.Pause : Symbol.Play, theme.OnAccent, 16))
            : play.Bg(theme.Control).Border1().BorderColor(theme.Border).Shadow(theme.ControlShadow)
                .Interactive(ControlState.Normal, s => s.Bg(theme.ControlHover), s => s.Bg(theme.ControlPressed))
                .Child(Controls.Icon(Playing ? Symbol.Pause : Symbol.Play, theme.Text, 15));
        Div center = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(6))
            .Child(Controls.IconButton("prev-edit", theme, Icons.Source(Icon.SkipBack), cx.Listener<ClickEvent>((v, _, _, c) => v.JumpToEdit(-1, c)),
                tooltip: "Previous edit", color: theme.Text))
            .Child(play)
            .Child(Controls.IconButton("next-edit", theme, Icons.Source(Icon.SkipForward), cx.Listener<ClickEvent>((v, _, _, c) => v.JumpToEdit(1, c)),
                tooltip: "Next edit", color: theme.Text));
        Div right = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .JustifyEnd()
            .Gap(Px(win ? 4 : 6))
            .Flex1()
            .Child(Controls.IconButton("snapping", theme, Icons.Source(Icon.Magnet), cx.Listener<ClickEvent>((v, _, _, c) =>
            {
                v.SnappingEnabled = !v.SnappingEnabled;
                v.Status = v.SnappingEnabled ? "Snapping on" : "Snapping off";
                c.Notify();
            }), toggled: SnappingEnabled, tooltip: "Snapping"))
            .Child(Controls.Button("split", theme, "Split", cx.Listener<ClickEvent>((v, _, _, c) => v.Split(c)), Icons.Source(Icon.Split),
                win ? ButtonKind.Toolbar : ButtonKind.Bordered, state: canSplit ? ControlState.Normal : ControlState.Disabled))
            .Child(Controls.IconButton("delete", theme, Symbol.Trash, cx.Listener<ClickEvent>((v, _, _, c) => v.DeleteSelected(false, c)),
                state: Selected is null ? ControlState.Disabled : ControlState.Normal, tooltip: "Delete"))
            .Child(Div().W(Px(8)))
            .Child(Controls.IconButton("zoom-out", theme, Symbol.Minus, cx.Listener<ClickEvent>((v, _, _, c) => v.SetZoom(v.PixelsPerSecond / 1.4, c)),
                ControlSize.Small, tooltip: "Zoom out"))
            .Child(Div().W(Px(110)).Child(Slider("zoom", theme, TimelineScale.ZoomToSlider(PixelsPerSecond), 0, 1,
                (v, value, c) => v.SetZoom(TimelineScale.SliderToZoom(value), c), cx, SliderHistory.NotAnEdit)))
            .Child(Controls.IconButton("zoom-in", theme, Symbol.Plus, cx.Listener<ClickEvent>((v, _, _, c) => v.SetZoom(v.PixelsPerSecond * 1.4, c)),
                ControlSize.Small, tooltip: "Zoom in"));
        return Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .H(Px(win ? 56 : 48))
            .FlexShrink0()
            .Px(Px(16))
            .Gap(Px(12))
            .BorderT1()
            .BorderColor(theme.Separator)
            .Child(left)
            .Child(center)
            .Child(right);
    }

    /// <summary>Whether a slider's values are edits (one undo step per drag) or view state.</summary>
    private enum SliderHistory
    {
        Edit,
        NotAnEdit,
    }

    /// <summary>
    /// The shared slider bound to the view: every value goes through <paramref name="apply"/>; for an edit, the whole
    /// drag coalesces into one undo step (it ends on release). Records its bounds under <paramref name="id"/> for tests.
    /// </summary>
    private Div Slider(string id, Theme theme, double value, double min, double max, Action<EditorView, double, Context<EditorView>> apply,
        Context<EditorView> cx, SliderHistory history = SliderHistory.Edit)
    {
        if (!_sliderDrags.TryGetValue(id, out SliderDrag? drag))
        {
            drag = new SliderDrag();
            _sliderDrags[id] = drag;
        }
        Entity<EditorView> entity = cx.Entity;
        return Div()
            .Relative()
            .WFull()
            .Child(Controls.Slider(id, theme, drag, value, min, max,
                (v, _, app) => entity.Update(app, (view, c) => apply(view, v, c)),
                (_, w, app) => entity.Update(app, (view, c) =>
                {
                    if (history == SliderHistory.Edit)
                    {
                        view.History.EndGesture();
                        view._sliderGesture++;
                    }
                    w.Focus(view.FocusHandle);
                    c.Notify();
                })))
            .Child(Probe(id));
    }

    /// <summary>The coalescing key of the slider drag in progress.</summary>
    private string SliderKey => $"slider:{_sliderGesture}";
}
