using System.Globalization;
using Gpui.Samples.VideoEditor.Media;
using Gpui.Samples.VideoEditor.Model;

namespace Gpui.Samples.VideoEditor.Views;

/// <summary>The card that follows the mouse while a bin item is dragged to the timeline.</summary>
public sealed class MediaDragGhost(MediaDrag drag) : IRender<MediaDragGhost>
{
    public IIntoElement Render(Window window, Context<MediaDragGhost> cx)
    {
        Theme theme = Theme.For(window);
        return Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(6))
            .H(Px(28))
            .Px(Px(10))
            .Rounded(Px(Theme.RadiusMedium))
            .Bg(theme.Surface)
            .Shadow(theme.PopoverShadow)
            .TextSize(Px(12))
            .TextColor(theme.Text)
            .FontFamily(Theme.FontFamily)
            .Child(Icons.Of(EditorView.KindIcon(drag.Kind), theme.Accent, 14))
            .Child(drag.Name);
    }
}

public sealed partial class EditorView
{
    private int _generatedCount;

    public static Icon KindIcon(MediaKind kind) => kind switch
    {
        MediaKind.Video => Icon.Film,
        MediaKind.Image => Icon.Image,
        MediaKind.Audio => Icon.Music,
        MediaKind.Title => Icon.Text,
    };

    private Div RenderMediaBin(Window window, Context<EditorView> cx, Theme theme)
    {
        Div list = Div()
            .WithId("media-list")
            .Flex()
            .FlexCol()
            .Flex1()
            .MinH0()
            .OverflowYScroll()
            .Px(Px(8))
            .Pb(Px(8));
        (string Title, Func<MediaAsset, bool> Filter)[] groups =
        [
            ("Video", a => a.IsVisual),
            ("Titles", a => a.Kind == MediaKind.Title),
            ("Audio", a => a.Kind == MediaKind.Audio),
        ];
        foreach ((string title, Func<MediaAsset, bool> filter) in groups)
        {
            List<MediaAsset> assets = [.. Project.Assets.Where(filter)];
            if (assets.Count == 0)
            {
                continue;
            }
            list = list.Child(Div().Px(Px(8)).Pt(Px(12)).Pb(Px(4)).Child(Controls.SectionHeader(theme, title)));
            foreach (MediaAsset asset in assets)
            {
                list = list.Child(MediaRow(asset, theme, cx));
            }
        }

        Div actions = Div()
            .Flex()
            .FlexRow()
            .Gap(Px(6))
            .Px(Px(12))
            .Pt(Px(10))
            .Child(Controls.Button("new-title", theme, "Title", cx.Listener<ClickEvent>((v, _, _, c) => v.AddAsset(new MediaAsset
            {
                Id = default,
                Name = "Title",
                Kind = MediaKind.Title,
                Duration = double.PositiveInfinity,
            }, c)), Icon.Plus).Flex1())
            .Child(Controls.Button("generate", theme, "Generate", cx.Listener<ClickEvent>((v, _, _, c) => v.AddGenerated(c)), Icon.Sparkles).Flex1());

        bool ffmpeg = Ffmpeg.IsAvailable;
        Div footer = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(6))
            .Px(Px(16))
            .H(Px(32))
            .FlexShrink0()
            .BorderT1()
            .BorderColor(theme.Separator)
            .Child(Div().Size(Px(7)).RoundedFull().Bg(ffmpeg ? theme.Green : theme.Orange))
            .Child(Div().TextSize(Px(Theme.TextSmall)).TextColor(theme.SecondaryText).Truncate()
                .Child(ffmpeg ? "FFmpeg ready" : "No FFmpeg: generated media"));

        return Div()
            .Flex()
            .FlexCol()
            .W(Px(Theme.SidebarWidth))
            .FlexShrink0()
            .Bg(theme.Sidebar)
            .BorderR1()
            .BorderColor(theme.Separator)
            .Child(Div()
                .Flex()
                .FlexRow()
                .ItemsCenter()
                .JustifyBetween()
                .Pl(Px(16))
                .Pr(Px(8))
                .H(Px(40))
                .FlexShrink0()
                .Child(Div().FontWeight(FontWeight.Semibold).Child("Media"))
                .Child(Controls.IconButton("import", theme, Icon.Import, cx.Listener<ClickEvent>((v, _, _, c) => v.PromptImport(c)))))
            .Child(list)
            .Child(Div().Pb(Px(12)).Child(actions))
            .Child(footer);
    }

    private Div MediaRow(MediaAsset asset, Theme theme, Context<EditorView> cx)
    {
        AssetId id = asset.Id;
        bool used = Project.AllClips.Any(c => c.Asset == id);
        string detail = asset.Kind switch
        {
            MediaKind.Title => "Title",
            MediaKind.Image => $"Image · {asset.Width}×{asset.Height}",
            MediaKind.Video or MediaKind.Audio => (asset.Generator is null ? "" : "Generated · ") + FormatDuration(asset.Duration),
        };
        IIntoElement preview = asset.IsVisual && Media.Thumbnail(asset, Math.Min(asset.HasFiniteDuration ? asset.Duration / 2 : 0, 4)) is { } thumb
            ? Div().W(Px(48)).H(Px(27)).FlexShrink0().Rounded(Px(4)).OverflowHidden().Border1().BorderColor(theme.Separator).Child(Img(thumb).SizeFull())
            : Div().Flex().ItemsCenter().JustifyCenter().W(Px(48)).H(Px(27)).FlexShrink0().Rounded(Px(4))
                .Bg(ClipColor(theme, asset.Kind == MediaKind.Audio ? TrackKind.Audio : TrackKind.Text).Opacity(theme.IsDark ? 0.25f : 0.14f))
                .Child(Icons.Of(KindIcon(asset.Kind), ClipColor(theme, asset.Kind == MediaKind.Audio ? TrackKind.Audio : TrackKind.Text), 14));
        var drag = new MediaDrag(id, asset.Name, asset.Kind);
        return Div()
            .WithId(ElementId.Named("media", (ulong)id.Value))
            .Group($"media-{id.Value}")
            .Relative()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(10))
            .H(Px(42))
            .Px(Px(8))
            .Rounded(Px(Theme.RadiusMedium))
            .CursorPointer()
            .Hover(s => s.Bg(theme.RowHover))
            .OnDrag(drag, (d, _, _, app) => app.New(() => new MediaDragGhost(d)).AsView())
            .OnClick(cx.Listener<ClickEvent>((v, e, _, c) =>
            {
                if (e.ClickCount >= 2)
                {
                    v.AddToTimeline(id, v.Playhead, null, c);
                }
            }))
            .Child(Probe($"media-{id.Value}"))
            .Child(preview)
            .Child(Div().Flex().FlexCol().Flex1().MinW0()
                .Child(Div().TextSize(Px(12)).FontWeight(FontWeight.Medium).Truncate().Child(asset.Name))
                .Child(Div().TextSize(Px(Theme.TextSmall)).TextColor(theme.SecondaryText).Truncate().Child(detail)))
            .Child(Div()
                .WithId(ElementId.Named("media-add", (ulong)id.Value))
                .Flex()
                .ItemsCenter()
                .JustifyCenter()
                .Size(Px(22))
                .Rounded(Px(Theme.RadiusSmall))
                .Invisible()
                .GroupHover($"media-{id.Value}", s => s.Visible())
                .Hover(s => s.Bg(theme.ControlHover))
                .OnClick(cx.Listener<ClickEvent>((v, _, _, c) => v.AddToTimeline(id, v.Playhead, null, c)))
                .Child(Icons.Of(Icon.Plus, used ? theme.SecondaryText : theme.Accent, 13)));
    }

    private static string FormatDuration(double seconds)
    {
        if (!double.IsFinite(seconds))
        {
            return "Still";
        }
        int s = (int)Math.Round(seconds);
        return string.Create(CultureInfo.InvariantCulture, $"{s / 60}:{s % 60:00}");
    }

    private void AddGenerated(Context<EditorView> cx)
    {
        MediaAsset template = DemoProject.Generators[_generatedCount % DemoProject.Generators.Length];
        _generatedCount++;
        AddAsset(template with { Name = $"{template.Name} {(_generatedCount + 3) / 4}" }, cx);
    }

    private void PromptImport(Context<EditorView> cx)
    {
        Task<IReadOnlyList<string>?> prompt = cx.App.PromptForPaths(new PathPromptOptions(Files: true, Directories: false, Multiple: true, Prompt: "Import"));
        _ = cx.Spawn(async (weak, acx) =>
        {
            if (await prompt is { Count: > 0 } paths)
            {
                EditorView? view = null;
                weak.Update(acx.App, (v, _) => view = v);
                if (view is not null)
                {
                    await view.ImportFilesAsync(paths, weak, acx);
                }
            }
        });
    }
}
