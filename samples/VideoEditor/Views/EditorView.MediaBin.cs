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
            .Rounded(Px(theme.Metrics.ControlRadius))
            .Bg(theme.Popover)
            .Shadow(theme.PopoverShadow)
            .TextSize(Px(theme.Metrics.CaptionText + 1))
            .TextColor(theme.Text)
            .FontFamily(theme.Font)
            .Child(Controls.Icon(EditorView.KindIcon(drag.Kind), theme.Accent, 14))
            .Child(drag.Name);
    }
}

public sealed partial class EditorView
{
    private int _generatedCount;

    public static IconSource KindIcon(MediaKind kind) => kind switch
    {
        MediaKind.Video => Icons.Source(Icon.Film),
        MediaKind.Image => Symbol.Image,
        MediaKind.Audio => Icons.Source(Icon.Music),
        MediaKind.Title => Icons.Source(Icon.Text),
    };

    /// <summary>The media pane's width: the style's sidebar width.</summary>
    public static float MediaBinWidth(Theme theme) => theme.Metrics.SidebarWidth;

    private Div RenderMediaBin(Window window, Context<EditorView> cx, Theme theme)
    {
        bool win = theme.IsWindows;
        Div list = Div()
            .WithId("media-list")
            .Flex()
            .FlexCol()
            .Flex1()
            .MinH0()
            .OverflowYScroll()
            .Px(Px(win ? 4 : 8))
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
            list = list.Child(Div().Px(Px(win ? 12 : 8)).Pt(Px(win ? 14 : 12)).Pb(Px(win ? 6 : 4)).Child(win
                ? Div().TextSize(Px(theme.Metrics.CaptionText)).FontWeight(FontWeight.Semibold).TextColor(theme.SecondaryText).Child(title)
                : Controls.SectionHeader(theme, title, LetterCase.Upper)));
            foreach (MediaAsset asset in assets)
            {
                list = list.Child(MediaRow(asset, theme, cx));
            }
        }
        if (Project.Assets.IsEmpty)
        {
            list = list.Child(Div().Flex().FlexCol().ItemsCenter().Gap(Px(6)).Pt(Px(36)).Px(Px(16))
                .Child(Controls.Icon(Symbol.Import, theme.TertiaryText, 28))
                .Child(Div().TextColor(theme.SecondaryText).Child("No media yet"))
                .Child(Div().TextCenter().TextSize(Px(theme.Metrics.CaptionText)).TextColor(theme.TertiaryText).Child("Drop files here or import them.")));
        }

        bool ffmpeg = Ffmpeg.IsAvailable;
        Div footer = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(6))
            .Px(Px(16))
            .H(Px(32))
            .FlexShrink0()
            .When(!win, d => d.BorderT1().BorderColor(theme.Separator))
            .Child(Div().Size(Px(7)).RoundedFull().Bg(ffmpeg ? theme.Green : theme.Orange))
            .Child(Div().TextSize(Px(theme.Metrics.CaptionText)).TextColor(theme.SecondaryText).Truncate()
                .Child((ffmpeg ? "FFmpeg ready" : "No FFmpeg: generated media") + (Audio is { } audio ? " · " + audio.Sink.Name : "")));

        Div header = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .JustifyBetween()
            .Pl(Px(16))
            .Pr(Px(8))
            .H(Px(win ? 44 : 40))
            .FlexShrink0()
            .Child(Div().FontWeight(FontWeight.Semibold).TextSize(Px(win ? theme.Metrics.BodyText : theme.Metrics.BodyText)).Child(win ? "Your media" : "Media"))
            .When(!win, d => d.Child(Controls.IconButton("import", theme, Symbol.Import, cx.Listener<ClickEvent>((v, _, _, c) => v.PromptImport(c)), tooltip: "Import media")));

        // OS file drops: onto the bin imports; the bin lights up while files are dragged over the window.
        bool externalDrag = cx.App.ActiveDragValue<ExternalPaths>() is not null;
        Div bin = Div()
            .WithId("media-bin")
            .Relative()
            .Flex()
            .FlexCol()
            .W(Px(MediaBinWidth(theme)))
            .FlexShrink0()
            .Bg(theme.Sidebar)
            .When(!win, d => d.BorderR1().BorderColor(theme.Separator))
            .OnDrop(cx.Listener<ExternalPaths>((v, paths, _, c) => v.DropFiles(paths.Paths, DropPlacement.BinOnly, default, c)))
            .Child(Probe("media-bin"))
            .Child(header)
            .Child(list);
        if (!win)
        {
            Div actions = Div()
                .Flex()
                .FlexRow()
                .Gap(Px(6))
                .Px(Px(12))
                .Pt(Px(10))
                .Pb(Px(12))
                .Child(Controls.Button("new-title", theme, "Title", cx.Listener<ClickEvent>((v, _, _, c) => v.AddTitleAsset(c)), Symbol.Plus).Flex1())
                .Child(Controls.Button("generate", theme, "Generate", cx.Listener<ClickEvent>((v, _, _, c) => v.AddGenerated(c)), Icons.Source(Icon.Sparkles)).Flex1());
            bin = bin.Child(actions);
        }
        bin = bin.Child(footer);
        if (externalDrag)
        {
            bin = bin.Child(Div()
                .Absolute()
                .Inset(Px(6))
                .Flex()
                .FlexCol()
                .ItemsCenter()
                .JustifyCenter()
                .Gap(Px(8))
                .Rounded(Px(theme.Metrics.CardRadius))
                .Border2()
                .BorderColor(theme.Accent.Opacity(0.55f))
                .Bg(theme.Accent.Opacity(theme.IsDark ? 0.12f : 0.07f))
                .Child(Controls.Icon(Symbol.Import, theme.Accent, 28))
                .Child(Div().FontWeight(FontWeight.Semibold).TextColor(theme.Accent).Child("Drop to import")));
        }
        return bin.DragOver<ExternalPaths>(s => s.Bg(theme.Accent.Opacity(theme.IsDark ? 0.10f : 0.06f)));
    }

    private void AddTitleAsset(Context<EditorView> cx) => AddAsset(new MediaAsset
    {
        Id = default,
        Name = "Title",
        Kind = MediaKind.Title,
        Duration = double.PositiveInfinity,
    }, cx);

    /// <summary>Imports dropped files (from the OS file manager): into the bin, or onto the timeline at the drop position.</summary>
    public void DropFiles(IReadOnlyList<string> paths, DropPlacement placement, DropTarget at, Context<EditorView> cx)
    {
        DropHover = null;
        DropHoverLabel = null;
        cx.Notify();
        if (paths.Count == 0)
        {
            return;
        }
        Status = paths.Count == 1 ? $"Importing {Path.GetFileName(paths[0])}…" : $"Importing {paths.Count} files…";
        List<string> files = [.. paths];
        PendingWork = cx.Spawn(async (weak, acx) =>
        {
            EditorView? view = null;
            weak.Update(acx.App, (v, _) => view = v);
            if (view is not null)
            {
                await view.ImportFilesAsync(files, weak, acx, placement, at);
            }
        });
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
            ? Div().W(Px(48)).H(Px(27)).FlexShrink0().Rounded(Px(theme.Metrics.SmallRadius - 1)).OverflowHidden().Border1().BorderColor(theme.Separator).Child(Img(thumb).SizeFull())
            : Div().Flex().ItemsCenter().JustifyCenter().W(Px(48)).H(Px(27)).FlexShrink0().Rounded(Px(theme.Metrics.SmallRadius - 1))
                .Bg(ClipColor(theme, asset.Kind == MediaKind.Audio ? TrackKind.Audio : TrackKind.Text).Opacity(theme.IsDark ? 0.25f : 0.14f))
                .Child(Controls.Icon(KindIcon(asset.Kind), ClipColor(theme, asset.Kind == MediaKind.Audio ? TrackKind.Audio : TrackKind.Text), 14));
        var drag = new MediaDrag(id, asset.Name, asset.Kind);
        return Div()
            .WithId(ElementId.Named("media", (ulong)id.Value))
            .Group($"media-{id.Value}")
            .Relative()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(10))
            .H(Px(theme.IsWindows ? 48 : 42))
            .Px(Px(theme.IsWindows ? 12 : 8))
            .Rounded(Px(theme.IsWindows ? theme.Metrics.SmallRadius : theme.Metrics.ControlRadius))
            .CursorPointer()
            .Interactive(ControlState.Normal, s => s.Bg(theme.RowHover), s => s.Bg(theme.IsWindows ? theme.RowHover.Opacity(0.65f) : theme.ControlPressed))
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
                .Child(Div().TextSize(Px(theme.IsWindows ? theme.Metrics.BodyText : 12)).FontWeight(theme.IsWindows ? FontWeight.Normal : FontWeight.Medium).Truncate().Child(asset.Name))
                .Child(Div().TextSize(Px(theme.Metrics.CaptionText)).TextColor(theme.SecondaryText).Truncate().Child(detail)))
            .Child(Div()
                .WithId(ElementId.Named("media-add", (ulong)id.Value))
                .Flex()
                .ItemsCenter()
                .JustifyCenter()
                .Size(Px(22))
                .Rounded(Px(theme.Metrics.SmallRadius))
                .Invisible()
                .GroupHover($"media-{id.Value}", s => s.Visible())
                .Hover(s => s.Bg(theme.ControlHover))
                .OnClick(cx.Listener<ClickEvent>((v, _, _, c) => v.AddToTimeline(id, v.Playhead, null, c)))
                .Child(Controls.Icon(Symbol.Plus, used ? theme.SecondaryText : theme.Accent, 13)));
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
        FileMenuOpen = false;
        Task<IReadOnlyList<string>?> prompt = cx.App.PromptForPaths(new PathPromptOptions(Files: true, Directories: false, Multiple: true, Prompt: "Import"));
        PendingWork = cx.Spawn(async (weak, acx) =>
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
