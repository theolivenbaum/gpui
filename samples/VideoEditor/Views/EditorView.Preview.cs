using Gpui.Samples.VideoEditor.Media;
using Gpui.Samples.VideoEditor.Model;

namespace Gpui.Samples.VideoEditor.Views;

public sealed partial class EditorView
{
    private RenderImage? _previewImage;
    private VideoFrame? _previewFrame;
    private (int Version, double Time, int Width, int Height, int Media) _previewKey;
    private readonly Queue<(RenderImage Image, VideoFrame Frame)> _retired = new();
    private readonly List<VideoFrame> _framePool = [];

    /// <summary>How many preview frames were composited (tests check caching).</summary>
    public int PreviewRenders { get; private set; }

    /// <summary>The last composited preview frame.</summary>
    public VideoFrame? PreviewFrame => _previewFrame;

    private Div RenderTitlebar(Window window, Context<EditorView> cx, Theme theme)
    {
        Div center = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(6))
            .Child(Div().FontWeight(FontWeight.Semibold).Child(Project.Name))
            .Child(Div().TextColor(theme.SecondaryText).Child("— " + Timecode.Format(Project.Duration, Project.FrameRate)));
        Div trailing = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(2))
            .Child(Controls.IconButton("undo", theme, Icon.Undo, cx.Listener<ClickEvent>((v, _, _, c) => v.Undo(c)), disabled: !History.CanUndo))
            .Child(Controls.IconButton("redo", theme, Icon.Redo, cx.Listener<ClickEvent>((v, _, _, c) => v.Redo(c)), disabled: !History.CanRedo))
            .Child(Div().W(Px(8)))
            .Child(Controls.Button("export", theme, "Export", cx.Listener<ClickEvent>((v, _, w, c) => v.OpenExport(w, c)), Icon.Export, ButtonKind.Primary,
                disabled: Project.Duration <= 0));
        return WindowChrome.Titlebar(window, cx.App, theme, center, trailing);
    }

    private Div RenderPreview(Window window, Context<EditorView> cx, Theme theme)
    {
        double aspect = Project.Canvas.Aspect;
        return Div()
            .Flex1()
            .MinW0()
            .Relative()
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
                        .Rounded(Px(Theme.RadiusLarge))
                        .Shadow(theme.PopoverShadow)
                        .Child(Canvas((bounds, win, _) => PaintPreview(bounds, win)).SizeFull())
                        .Child(Div().Absolute().Inset(Px(0)).Rounded(Px(Theme.RadiusLarge)).Border1().BorderColor(theme.Border)));
            }))
            .When(Status is not null, d => d.Child(Div().Absolute().Left(Px(14)).Bottom(Px(8)).TextSize(Px(Theme.TextSmall)).TextColor(theme.SecondaryText).Child(Status!)));
    }

    /// <summary>Composites the frame at the playhead at the preview's device-pixel size (cached until something changes).</summary>
    private void PaintPreview(Bounds<Pixels> bounds, Window window)
    {
        float scale = window.ScaleFactor;
        int w = Math.Max(2, (int)MathF.Round(bounds.Size.Width.Value * scale)), h = Math.Max(2, (int)MathF.Round(bounds.Size.Height.Value * scale));
        var key = (History.Version, Playhead, w, h, _mediaGeneration);
        if (_previewImage is null || key != _previewKey)
        {
            VideoFrame frame = RentFrame(w, h);
            _compositor.Compose(Project, Playhead, frame, Media);
            PreviewRenders++;
            var image = RenderImage.FromBgra(w, h, frame.Bytes);
            if (_previewImage is not null && _previewFrame is not null)
            {
                _retired.Enqueue((_previewImage, _previewFrame));
            }
            // Retired frames stay in the atlas a couple of frames, then their pixels are reused.
            while (_retired.Count > 2)
            {
                (RenderImage old, VideoFrame oldFrame) = _retired.Dequeue();
                window.DropImage(old);
                if (oldFrame.Width == w && oldFrame.Height == h && _framePool.Count < 3)
                {
                    _framePool.Add(oldFrame);
                }
            }
            _previewImage = image;
            _previewFrame = frame;
            _previewKey = key;
        }
        window.PaintImage(bounds, bounds, Corners<Pixels>.All(Px(Theme.RadiusLarge)), _previewImage, 0, false);
    }

    private VideoFrame RentFrame(int width, int height)
    {
        for (int i = _framePool.Count - 1; i >= 0; i--)
        {
            VideoFrame frame = _framePool[i];
            _framePool.RemoveAt(i);
            if (frame.Width == width && frame.Height == height)
            {
                return frame;
            }
        }
        return new VideoFrame(width, height);
    }

    private Div RenderTransport(Window window, Context<EditorView> cx, Theme theme)
    {
        bool canSplit = Project.AllClips.Any(c => Playhead > c.Start + Edits.MinDuration && Playhead < c.End - Edits.MinDuration);
        Div left = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(6))
            .Flex1()
            .Child(Div().FontWeight(FontWeight.Medium).Child(Timecode.Format(Playhead, Project.FrameRate)))
            .Child(Div().TextColor(theme.TertiaryText).Child("/"))
            .Child(Div().TextColor(theme.SecondaryText).Child(Timecode.Format(Project.Duration, Project.FrameRate)));
        Div center = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(6))
            .Child(Controls.IconButton("prev-edit", theme, Icon.SkipBack, cx.Listener<ClickEvent>((v, _, _, c) => v.JumpToEdit(-1, c)), iconSize: 15, color: theme.Text))
            .Child(Div()
                .WithId("play")
                .Flex()
                .ItemsCenter()
                .JustifyCenter()
                .Size(Px(32))
                .RoundedFull()
                .Bg(theme.Control)
                .Border1()
                .BorderColor(theme.Border)
                .Shadow(theme.ControlShadow)
                .CursorPointer()
                .Hover(s => s.Bg(theme.ControlHover))
                .Active(s => s.Bg(theme.ControlPressed))
                .OnClick(cx.Listener<ClickEvent>((v, _, w, c) =>
                {
                    w.Focus(v.FocusHandle);
                    v.TogglePlayback(c);
                }))
                .Child(Icons.Of(Playing ? Icon.Pause : Icon.Play, theme.Text, 15)))
            .Child(Controls.IconButton("next-edit", theme, Icon.SkipForward, cx.Listener<ClickEvent>((v, _, _, c) => v.JumpToEdit(1, c)), iconSize: 15, color: theme.Text));
        Div right = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .JustifyEnd()
            .Gap(Px(6))
            .Flex1()
            .Child(Controls.IconButton("snapping", theme, Icon.Magnet, cx.Listener<ClickEvent>((v, _, _, c) =>
            {
                v.SnappingEnabled = !v.SnappingEnabled;
                v.Status = v.SnappingEnabled ? "Snapping on" : "Snapping off";
                c.Notify();
            }), active: SnappingEnabled))
            .Child(Controls.Button("split", theme, "Split", cx.Listener<ClickEvent>((v, _, _, c) => v.Split(c)), Icon.Split, disabled: !canSplit))
            .Child(Controls.IconButton("delete", theme, Icon.Trash, cx.Listener<ClickEvent>((v, _, _, c) => v.DeleteSelected(false, c)), disabled: Selected is null))
            .Child(Div().W(Px(8)))
            .Child(Controls.IconButton("zoom-out", theme, Icon.Minus, cx.Listener<ClickEvent>((v, _, _, c) => v.SetZoom(v.PixelsPerSecond / 1.4, c)), size: 22, iconSize: 13))
            .Child(Div().W(Px(110)).Child(Slider("zoom", theme, TimelineScale.ZoomToSlider(PixelsPerSecond), 0, 1, (v, value, c) => v.SetZoom(TimelineScale.SliderToZoom(value), c), cx)))
            .Child(Controls.IconButton("zoom-in", theme, Icon.Plus, cx.Listener<ClickEvent>((v, _, _, c) => v.SetZoom(v.PixelsPerSecond * 1.4, c)), size: 22, iconSize: 13));
        return Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .H(Px(48))
            .FlexShrink0()
            .Px(Px(16))
            .Gap(Px(12))
            .BorderT1()
            .BorderColor(theme.Separator)
            .Child(left)
            .Child(center)
            .Child(right);
    }

    /// <summary>A slider bound to the drag machinery: press or drag anywhere on it to set the value.</summary>
    private Div Slider(string id, Theme theme, double value, double min, double max, Action<EditorView, double, Context<EditorView>> apply, Context<EditorView> cx) =>
        Div()
            .WithId(id)
            .Relative()
            .WFull()
            .H(Px(18))
            .CursorPointer()
            .Child(Controls.SliderTrack(theme, (value - min) / (max - min), Drag?.SliderId == id))
            .Child(Probe(id))
            .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((v, e, w, c) =>
            {
                w.Focus(v.FocusHandle);
                v.BeginDrag(new EditorDrag(DragKind.Slider, v.NextGesture(), SliderId: id, SliderMin: min, SliderMax: max, SliderApply: apply), c);
                v.DragTo(e.Position, e.Modifiers, c);
            }));
}
