using System.Globalization;
using Gpui.Samples.VideoEditor.Model;

namespace Gpui.Samples.VideoEditor.Views;

public sealed partial class EditorView
{
    public const float InspectorWidth = 284;

    /// <summary>Title colors offered in the inspector.</summary>
    public static readonly uint[] TextColors = [0xffffff, 0x1d1d1f, 0xffd60a, 0xff9f0a, 0xff453a, 0x30d158, 0x64d2ff, 0xbf5af2];

    /// <summary>Canvas background presets: solid colors, and gradient pairs.</summary>
    public static readonly uint[] SolidBackgrounds = [0xffffff, 0xf2f2f7, 0x1c1c1e, 0x000000, 0x0a84ff, 0x30d158, 0xff9f0a, 0xbf5af2];

    public static readonly (uint A, uint B)[] GradientBackgrounds =
    [
        (0x4f7cff, 0xc86dd7), (0xff8a65, 0xffd54f), (0x43cea2, 0x185a9d), (0xf857a6, 0xff5858),
        (0x2c3e50, 0x4ca1af), (0xa8edea, 0xfed6e3), (0x141e30, 0x243b55), (0xfbd3e9, 0xbb377d),
    ];

    private static Action<EditorView, double, Context<EditorView>> ClipSlider(ClipId id, Func<Clip, double, Clip> set) =>
        (v, value, c) => v.Apply(p => Edits.UpdateClip(p, id, clip => set(clip, value)), c, v.SliderKey);

    private static Action<EditorView, double, Context<EditorView>> CanvasSlider(Func<CanvasSettings, double, CanvasSettings> set) =>
        (v, value, c) => v.Apply(p => Edits.SetCanvas(p, set(p.Canvas, value)), c, v.SliderKey);

    private static string Percent(double value) => string.Create(CultureInfo.InvariantCulture, $"{Math.Round(value * 100)}%");

    private static string Signed(double value) => value.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture);

    private Div RenderInspector(Window window, Context<EditorView> cx, Theme theme)
    {
        Div panel = Div()
            .WithId("inspector")
            .Flex()
            .FlexCol()
            .W(Px(InspectorWidth))
            .FlexShrink0()
            .Bg(theme.Surface)
            .BorderL1()
            .BorderColor(theme.Separator)
            .Child(theme.IsWindows ? Pivot(theme, cx) : Div().P(Px(12)).Pb(Px(4)).Child(Controls.Segmented<InspectorTab>("inspector-tabs", theme,
                [new(InspectorTab.Clip, "Clip"), new(InspectorTab.Canvas, "Canvas")], Tab,
                (tab, _, app) => cx.Entity.Update(app, (v, c) => v.SetTab(tab, c)), SegmentedWidth.Fill)));
        Div content = Div()
            .WithId("inspector-content")
            .Flex()
            .FlexCol()
            .Gap(Px(theme.IsWindows ? 18 : 14))
            .P(Px(16))
            .Pt(Px(theme.IsWindows ? 14 : 10))
            .Flex1()
            .MinH0()
            .OverflowYScroll();
        content = Tab switch
        {
            InspectorTab.Clip => Selected is { } id && Project.Find(id) is { } found && Project.Asset(found.Clip.Asset) is { } asset
                ? ClipInspector(found.Clip, found.Track, asset, theme, cx, content)
                : EmptyInspector(theme, content),
            InspectorTab.Canvas => CanvasInspector(theme, cx, content),
        };
        return panel.Child(content);
    }

    public void SetTab(InspectorTab tab, Context<EditorView> cx)
    {
        Tab = tab;
        cx.Notify();
    }

    /// <summary>A Fluent Pivot (the header of a TabView-less page): text tabs, the selected one semibold over an accent pill.</summary>
    private Div Pivot(Theme theme, Context<EditorView> cx)
    {
        Div row = Div().WithId("inspector-tabs").Flex().FlexRow().ItemsEnd().Gap(Px(4)).Px(Px(12)).H(Px(44)).FlexShrink0();
        foreach ((InspectorTab tab, string label) in (ReadOnlySpan<(InspectorTab, string)>)[(InspectorTab.Clip, "Clip"), (InspectorTab.Canvas, "Canvas")])
        {
            bool on = Tab == tab;
            row = row.Child(Div()
                .WithId(ElementId.Named("pivot", (ulong)tab))
                .Relative()
                .Flex()
                .ItemsCenter()
                .H(Px(36))
                .Px(Px(8))
                .Rounded(Px(theme.Metrics.SmallRadius))
                .TextSize(Px(theme.Metrics.BodyText))
                .TextColor(on ? theme.Text : theme.SecondaryText)
                .When(on, d => d.FontWeight(FontWeight.Semibold))
                .When(!on, d => d.Interactive(ControlState.Normal, s => s.TextColor(theme.Text), s => s.TextColor(theme.TertiaryText))
                    .OnClick(cx.Listener<ClickEvent>((v, _, _, c) => v.SetTab(tab, c))))
                .Child(label)
                .When(on, d => d.Child(Div().Absolute().Bottom(Px(0)).Left(Px(0)).Right(Px(0)).Flex().JustifyCenter()
                    .Child(Div().W(Px(16)).H(Px(3)).RoundedFull().Bg(theme.Accent)))));
        }
        return row;
    }

    private static Div Row(Theme theme, string label, IIntoElement control, string? value = null) =>
        Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(10))
            .H(Px(theme.IsWindows ? 32 : 24))
            .Child(Div().W(Px(theme.IsWindows ? 72 : 64)).FlexShrink0().TextSize(Px(theme.IsWindows ? theme.Metrics.BodyText : 12)).TextColor(theme.SecondaryText).Child(label))
            .Child(Div().Flex1().MinW0().Child(control))
            .When(value is not null, d => d.Child(Div().W(Px(44)).FlexShrink0().TextRight().TextSize(Px(theme.IsWindows ? theme.Metrics.BodyText : 12)).TextColor(theme.Text).Child(value!)));

    private static Div Section(Theme theme, string title, params IIntoElement[] rows)
    {
        Div section = Div().Flex().FlexCol().Gap(Px(theme.IsWindows ? 6 : 8)).Child(Controls.SectionHeader(theme, title, LetterCase.Upper));
        foreach (IIntoElement row in rows)
        {
            section = section.Child(row);
        }
        return section;
    }

    private Div EmptyInspector(Theme theme, Div content)
    {
        (string Keys, string What)[] shortcuts =
        [
            ("Space", "Play / pause"),
            ("S", "Split at playhead"),
            ("⌫", "Delete clip"),
            ("⇧⌫", "Ripple delete"),
            (Controls.Shortcut("Ctrl+Z"), "Undo"),
            (Controls.Shortcut("Ctrl+S"), "Save project"),
            ("← →", "Step one frame"),
            ("↑ ↓", "Previous / next edit"),
            ("⇧ drag", "Move without snapping"),
        ];
        Div list = Div().Flex().FlexCol().Gap(Px(6));
        foreach ((string keys, string what) in shortcuts)
        {
            list = list.Child(Div().Flex().FlexRow().ItemsCenter().Gap(Px(10))
                .Child(Div().MinW(Px(52)).Flex().JustifyCenter().Px(Px(6)).H(Px(20)).Rounded(Px(theme.Metrics.SmallRadius)).Bg(theme.Recess).Border1().BorderColor(theme.Separator)
                    .TextSize(Px(11)).TextColor(theme.SecondaryText).Child(keys))
                .Child(Div().TextSize(Px(theme.Metrics.CaptionText)).TextColor(theme.SecondaryText).Child(what)));
        }
        return content
            .Child(Div().Flex().FlexCol().ItemsCenter().Gap(Px(6)).Py(Px(18))
                .Child(Icons.Of(Icon.Film, theme.TertiaryText, 28))
                .Child(Div().FontWeight(FontWeight.Medium).TextColor(theme.SecondaryText).Child("No clip selected"))
                .Child(Div().TextSize(Px(theme.Metrics.CaptionText)).TextColor(theme.TertiaryText).Child("Click a clip on the timeline to edit it.")))
            .Child(Controls.Separator(theme))
            .Child(Section(theme, "Shortcuts", list));
    }

    private Div ClipInspector(Clip clip, Track track, MediaAsset asset, Theme theme, Context<EditorView> cx, Div content)
    {
        ClipId id = clip.Id;
        string kind = track.Kind switch
        {
            TrackKind.Video => asset.Generator is null ? "Video" : "Generated video",
            TrackKind.Overlay => "Overlay",
            TrackKind.Text => "Title",
            TrackKind.Audio => "Audio",
        };
        Div header = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(10))
            .Child(asset.IsVisual && Media.Thumbnail(asset, clip.SourceIn + (clip.Duration / 2)) is { } thumb
                ? Div().W(Px(64)).H(Px(36)).Rounded(Px(theme.Metrics.SmallRadius)).OverflowHidden().Border1().BorderColor(theme.Separator).Child(Img(thumb).SizeFull())
                : Div().Flex().ItemsCenter().JustifyCenter().Size(Px(36)).Rounded(Px(theme.Metrics.SmallRadius)).Bg(ClipColor(theme, track.Kind).Opacity(0.15f))
                    .Child(Icons.Of(track.Kind == TrackKind.Audio ? Icon.Music : Icon.Text, ClipColor(theme, track.Kind), 18)))
            .Child(Div().Flex().FlexCol().MinW0().Flex1()
                .Child(Div().FontWeight(FontWeight.Semibold).Truncate().Child(clip.Name))
                .Child(Div().TextSize(Px(theme.Metrics.CaptionText)).TextColor(theme.SecondaryText).Child($"{kind} · {Timecode.Format(clip.Duration, Project.FrameRate)}")));
        content = content.Child(header);

        if (track.Kind == TrackKind.Text)
        {
            Div swatches = Div().Flex().FlexRow().FlexWrap().Gap(Px(6));
            for (int i = 0; i < TextColors.Length; i++)
            {
                uint color = TextColors[i];
                swatches = swatches.Child(Controls.Swatch(ElementId.Named("text-color", (ulong)i), theme, Theme.FromHex(color), clip.TextColor == color,
                    cx.Listener<ClickEvent>((v, _, _, c) => v.Apply(p => Edits.UpdateClip(p, id, cl => cl with { TextColor = color }), c)), SwatchShape(theme)));
            }
            content = content.Child(Section(theme, "Text",
                TitleField.AsView(),
                Row(theme, "Size", Slider("text-size", theme, clip.TextSize, 0.03, 0.25, ClipSlider(id, (c, v) => c with { TextSize = v }), cx), Percent(clip.TextSize)),
                swatches));
        }
        if (track.Kind != TrackKind.Audio)
        {
            if (asset.HasAudio)
            {
                content = content.Child(Section(theme, "Audio",
                    Row(theme, "Volume", Slider("volume", theme, clip.Volume, 0, 2, ClipSlider(id, (c, v) => c with { Volume = Math.Round(v, 3) }), cx), Percent(clip.Volume))));
            }
            content = content.Child(Section(theme, "Transform",
                Row(theme, "Position X", Slider("pos-x", theme, clip.X, -0.5, 0.5, ClipSlider(id, (c, v) => c with { X = Math.Round(v, 3) }), cx), Signed(clip.X)),
                Row(theme, "Position Y", Slider("pos-y", theme, clip.Y, -0.5, 0.5, ClipSlider(id, (c, v) => c with { Y = Math.Round(v, 3) }), cx), Signed(clip.Y)),
                Row(theme, "Scale", Slider("scale", theme, clip.Scale, 0.1, 2, ClipSlider(id, (c, v) => c with { Scale = Math.Round(v, 3) }), cx), Percent(clip.Scale)),
                Row(theme, "Opacity", Slider("opacity", theme, clip.Opacity, 0, 1, ClipSlider(id, (c, v) => c with { Opacity = Math.Round(v, 3) }), cx), Percent(clip.Opacity))));
        }
        else
        {
            content = content.Child(Section(theme, "Audio",
                Row(theme, "Volume", Slider("volume", theme, clip.Volume, 0, 2, ClipSlider(id, (c, v) => c with { Volume = Math.Round(v, 3) }), cx), Percent(clip.Volume))));
        }
        content = content.Child(Section(theme, "Timing",
            Row(theme, "Start", Div().Child(Timecode.Format(clip.Start, Project.FrameRate))),
            Row(theme, "Duration", Div().Child(Timecode.Format(clip.Duration, Project.FrameRate))),
            Row(theme, "Source in", Div().Child(Timecode.Format(clip.SourceIn, Project.FrameRate)))));
        bool canSplit = clip.Contains(Playhead) && Playhead > clip.Start + Edits.MinDuration && Playhead < clip.End - Edits.MinDuration;
        return content.Child(Div().Flex().FlexRow().Gap(Px(8)).Pt(Px(4))
            .Child(Controls.Button("inspector-split", theme, "Split", cx.Listener<ClickEvent>((v, _, _, c) => v.Split(c)), Icons.Source(Icon.Split),
                state: canSplit ? ControlState.Normal : ControlState.Disabled).Flex1())
            .Child(Controls.Button("inspector-delete", theme, "Delete", cx.Listener<ClickEvent>((v, _, _, c) => v.DeleteSelected(false, c)), Symbol.Trash, ButtonKind.Destructive).Flex1()));
    }

    /// <summary>Swatches: round on macOS, Fluent's rounded squares (a ColorPicker's palette) on Windows.</summary>
    private static SwatchShape SwatchShape(Theme theme) => theme.IsWindows ? Ui.SwatchShape.Square : Ui.SwatchShape.Circle;

    private Div CanvasInspector(Theme theme, Context<EditorView> cx, Div content)
    {
        CanvasSettings canvas = Project.Canvas;
        Div swatches = Div().Flex().FlexRow().FlexWrap().Gap(Px(6));
        if (canvas.Background == BackgroundKind.Gradient)
        {
            for (int i = 0; i < GradientBackgrounds.Length; i++)
            {
                (uint a, uint b) = GradientBackgrounds[i];
                swatches = swatches.Child(Controls.Swatch(ElementId.Named("bg-gradient", (ulong)i), theme,
                    LinearGradient(135, LinearColorStop(Theme.FromHex(a), 0), LinearColorStop(Theme.FromHex(b), 1)), canvas.ColorA == a && canvas.ColorB == b,
                    cx.Listener<ClickEvent>((v, _, _, c) => v.Apply(p => Edits.SetCanvas(p, p.Canvas with { ColorA = a, ColorB = b }), c)), SwatchShape(theme)));
            }
        }
        else
        {
            for (int i = 0; i < SolidBackgrounds.Length; i++)
            {
                uint color = SolidBackgrounds[i];
                swatches = swatches.Child(Controls.Swatch(ElementId.Named("bg-solid", (ulong)i), theme, Theme.FromHex(color), canvas.ColorA == color,
                    cx.Listener<ClickEvent>((v, _, _, c) => v.Apply(p => Edits.SetCanvas(p, p.Canvas with { ColorA = color }), c)), SwatchShape(theme)));
            }
        }
        Div background = Section(theme, "Background",
            Controls.Segmented<BackgroundKind>("bg-kind", theme, [new(BackgroundKind.Solid, "Solid"), new(BackgroundKind.Gradient, "Gradient")], canvas.Background,
                (kind, _, app) => cx.Entity.Update(app, (v, c) => v.Apply(p => Edits.SetCanvas(p, p.Canvas with
                {
                    Background = kind,
                    ColorA = kind == BackgroundKind.Solid ? SolidBackgrounds[1] : GradientBackgrounds[0].A,
                    ColorB = GradientBackgrounds[0].B,
                }), c)), SegmentedWidth.Fill),
            swatches);
        if (canvas.Background == BackgroundKind.Gradient)
        {
            background = background.Child(Row(theme, "Angle", Slider("bg-angle", theme, canvas.GradientAngle, 0, 360, CanvasSlider((c, v) => c with { GradientAngle = Math.Round(v) }), cx),
                string.Create(CultureInfo.InvariantCulture, $"{canvas.GradientAngle:0}°")));
        }
        (int W, int H, string Label)[] aspects = [(1920, 1080, "16:9"), (1440, 1080, "4:3"), (1080, 1080, "1:1"), (1080, 1920, "9:16")];
        string current = aspects.FirstOrDefault(a => a.W == canvas.Width && a.H == canvas.Height).Label ?? "16:9";
        return content
            .Child(background)
            .Child(Section(theme, "Frame",
                Row(theme, "Padding", Slider("padding", theme, canvas.Padding, 0, 0.2, CanvasSlider((c, v) => c with { Padding = Math.Round(v, 3) }), cx), Percent(canvas.Padding)),
                Row(theme, "Corners", Slider("rounding", theme, canvas.Rounding, 0, 0.15, CanvasSlider((c, v) => c with { Rounding = Math.Round(v, 3) }), cx), Percent(canvas.Rounding))))
            .Child(Section(theme, "Aspect ratio",
                Controls.Segmented<string>("aspect", theme, [.. aspects.Select(a => new Segment<string>(a.Label, a.Label))], current,
                    (label, _, app) => cx.Entity.Update(app, (v, c) =>
                    {
                        var aspect = aspects.First(a => a.Label == label);
                        v.Apply(p => Edits.SetCanvas(p, p.Canvas with { Width = aspect.W, Height = aspect.H }), c, done: $"Canvas {label}");
                    }), SegmentedWidth.Fill)))
            .Child(Div().TextSize(Px(theme.Metrics.CaptionText)).TextColor(theme.TertiaryText)
                .Child($"{canvas.Width} × {canvas.Height} · {Project.FrameRate:0} fps"));
    }
}
