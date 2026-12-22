namespace Gpui.Samples.DiskUsage;

public sealed partial class DiskUsageView
{
    private const float SizeColumn = 78;
    private const float PercentColumn = 112;
    private const float ItemsColumn = 74;
    private const float ModifiedColumn = 96;

    public IIntoElement Render(Window window, Context<DiskUsageView> cx)
    {
        Theme theme = Theme.For(window);
        Div body = Div()
            .Flex()
            .FlexCol()
            .SizeFull()
            .Relative()
            .Child(WindowChrome.ContentLayer(theme, Div()
                .Flex()
                .FlexRow()
                .Flex1()
                .MinH0()
                .Bg(theme.Surface)
                .Child(ListPane(window, theme, cx))
                .Child(ChartPane(window, theme, cx))))
            .Child(StatusBar(theme));
        if (PendingTrash is { } pending)
        {
            body = body.Child(TrashSheet(pending, theme, cx));
        }
        return Div()
            .WithId("disk-usage")
            .KeyContext("DiskUsage")
            .SizeFull()
            .OnAction(cx.Listener<RevealSelected>((v, _, _, c) => v.RevealSelection(c)))
            .OnAction(cx.Listener<OpenSelected>((v, _, _, c) => v.OpenSelection(c)))
            .OnAction(cx.Listener<ChooseFolder>((v, _, _, c) => v.PromptForFolder(c)))
            .OnAction(cx.Listener<Rescan>((v, _, _, c) => v.StartScan(v.ScanPath, c)))
            .OnAction(cx.Listener<ShowSunburst>((v, _, _, c) => v.SetView(ChartKind.Sunburst, c)))
            .OnAction(cx.Listener<ShowTreemap>((v, _, _, c) => v.SetView(ChartKind.Treemap, c)))
            .OnAction(cx.Listener<Dismiss>((v, _, w, c) =>
            {
                if (v.PendingTrash is not null)
                {
                    v.CancelTrash(w, c);
                }
                else
                {
                    v.CancelScan(c);
                }
            }))
            .Child(WindowChrome.Frame(window, cx.App, theme, body, Toolbar(window, theme, cx)));
    }

    // ---- Toolbar ------------------------------------------------------------------------------

    private Div Toolbar(Window window, Theme theme, Context<DiskUsageView> cx)
    {
        bool scanning = State == ScanState.Scanning;
        ControlState act = Selected is not null && !scanning ? ControlState.Normal : ControlState.Disabled;
        ControlState trash = act == ControlState.Normal && Selected?.Parent is not null ? ControlState.Normal : ControlState.Disabled;
        Div path = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(6))
            .Flex1()
            .MinW0()
            .MaxW(Px(560))
            .Child(Div().Flex1().MinW0().Child(_pathField.AsView()))
            .Child(Controls.Button("choose", theme, null, cx.Listener<ClickEvent>((v, _, _, c) => v.PromptForFolder(c)), Symbol.FolderPlus,
                ButtonKind.Toolbar, tooltip: "Choose a folder…"))
            .Child(scanning
                ? Controls.Button("stop", theme, "Stop", cx.Listener<ClickEvent>((v, _, _, c) => v.CancelScan(c)), Symbol.Stop, ButtonKind.Toolbar)
                : Controls.Button("scan", theme, "Scan", cx.Listener<ClickEvent>((v, _, _, c) =>
                    v.StartScan(v._pathField.Read(c.App).Content.Trim() is { Length: > 0 } typed ? typed : v.ScanPath, c)), Symbol.Refresh, ButtonKind.Toolbar));
        Div trailing = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(theme.IsWindows ? 4 : 6))
            .Child(Controls.Segmented<ChartKind>("view", theme,
                [new(ChartKind.Sunburst, "Sunburst", Symbol.Sunburst), new(ChartKind.Treemap, "Treemap", Symbol.Treemap)], View,
                (kind, _, app) => cx.Entity.Update(app, (v, c) => v.SetView(kind, c))))
            .Child(Controls.Separator(theme, Orientation.Vertical, 16).Mx(Px(theme.IsWindows ? 6 : 2)))
            .Child(Controls.IconButton("reveal", theme, Symbol.Search, cx.Listener<ClickEvent>((v, _, _, c) => v.RevealSelection(c)), state: act, tooltip: "Show in file manager"))
            .Child(Controls.IconButton("open", theme, Symbol.Open, cx.Listener<ClickEvent>((v, _, _, c) => v.OpenSelection(c)), state: act, tooltip: "Open"))
            .Child(Controls.IconButton("trash", theme, Symbol.Trash, cx.Listener<ClickEvent>((v, _, w, c) => v.RequestTrash(w, c)), state: trash, tooltip: "Move to Trash"));
        return WindowChrome.Toolbar(window, cx.App, theme, "Disk Usage", center: path, trailing: trailing, appIcon: Symbol.Sunburst);
    }

    // ---- Tree list ----------------------------------------------------------------------------

    /// <summary>The list's row height in <paramref name="theme"/>'s style.</summary>
    public static float RowHeightFor(Theme theme) => theme.IsWindows ? theme.Metrics.RowHeight : RowHeight;

    private Div ListPane(Window window, Theme theme, Context<DiskUsageView> cx)
    {
        IReadOnlyList<TreeRow> rows = List.Rows;
        return Div()
            .WithId("list-pane")
            .KeyContext("DiskList")
            .TrackFocus(_listFocus)
            .OnAction(cx.Listener<SelectPrevious>((v, _, _, c) => v.MoveSelection(-1, c)))
            .OnAction(cx.Listener<SelectNext>((v, _, _, c) => v.MoveSelection(1, c)))
            .OnAction(cx.Listener<ExpandSelected>((v, _, _, c) => v.ExpandOrCollapse(true, c)))
            .OnAction(cx.Listener<CollapseSelected>((v, _, _, c) => v.ExpandOrCollapse(false, c)))
            .OnAction(cx.Listener<ZoomIntoSelected>((v, _, _, c) =>
            {
                if (v.Selected is { } s)
                {
                    v.ZoomTo(s.IsDirectory ? s : s.Parent ?? s, c);
                }
            }))
            .OnAction(cx.Listener<ZoomOut>((v, _, _, c) => v.ZoomOutOne(c)))
            .OnAction(cx.Listener<TrashSelected>((v, _, w, c) => v.RequestTrash(w, c)))
            .Flex()
            .FlexCol()
            .W(Relative(0.48f))
            .MinW(Px(470))
            .FlexShrink0()
            .HFull()
            .BorderR1()
            .BorderColor(theme.Separator)
            .Child(ListHeader(theme, cx))
            .Child(rows.Count == 0
                ? Div().Flex1()
                : Elements.UniformList("rows", rows.Count, (range, _, _) =>
                {
                    var items = new List<IIntoElement>(range.End.Value - range.Start.Value);
                    for (int i = range.Start.Value; i < range.End.Value; i++)
                    {
                        items.Add(Row(window, rows[i], i, theme, cx));
                    }
                    return items;
                })
                .TrackScroll(_listScroll)
                .Flex1()
                .MinH0()
                .WFull()
                .Py(Px(4)));
    }

    private Div ListHeader(Theme theme, Context<DiskUsageView> cx)
    {
        Div Column(string id, string label, SortColumn column, float? width, bool right)
        {
            bool active = List.SortColumn == column;
            Div cell = Div()
                .WithId(id)
                .Flex()
                .FlexRow()
                .ItemsCenter()
                .Gap(Px(3))
                .HFull()
                .Px(Px(8))
                .When(right, d => d.JustifyEnd())
                .TextColor(active ? theme.Text : theme.SecondaryText)
                .When(active, d => d.FontWeight(FontWeight.Medium))
                .Hover(s => s.Bg(theme.RowHover))
                .OnClick(cx.Listener<ClickEvent>((v, _, _, c) =>
                {
                    v.List.SortBy(column);
                    c.Notify();
                }))
                .Child(label)
                .When(active, d => d.Child(Controls.Icon(List.SortDirection == SortDirection.Ascending ? Symbol.ChevronUp : Symbol.ChevronDown, theme.SecondaryText, 10)));
            return width is { } w ? cell.W(Px(w)).FlexShrink0() : cell.Flex1().MinW0();
        }

        return Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .H(Px(28))
            .FlexShrink0()
            .Px(Px(6))
            .BorderB1()
            .BorderColor(theme.Separator)
            .TextSize(Px(theme.Metrics.CaptionText))
            .Child(Column("sort-name", "Name", SortColumn.Name, null, false).Pl(Px(28)))
            .Child(Column("sort-size", "Size", SortColumn.Size, SizeColumn, true))
            .Child(Div().W(Px(PercentColumn)).FlexShrink0().Px(Px(8)).TextColor(theme.SecondaryText).Child("% of Folder"))
            .Child(Column("sort-items", "Items", SortColumn.Items, ItemsColumn, true))
            .Child(Column("sort-modified", "Modified", SortColumn.Modified, ModifiedColumn, true));
    }

    private Div Row(Window window, TreeRow row, int index, Theme theme, Context<DiskUsageView> cx)
    {
        FileNode node = row.Node;
        RowSelection selection = Controls.Selection(ReferenceEquals(node, Selected), window, _listFocus);
        bool solid = selection == RowSelection.Selected && !theme.IsWindows;
        bool expandable = node.HasChildren;
        bool expanded = expandable && List.IsExpanded(node);
        Hsla text = node.Unreadable && !solid ? theme.Red : Controls.RowText(theme, selection);
        Hsla secondary = Controls.RowSecondaryText(theme, selection);
        Symbol icon = node.Kind switch
        {
            NodeKind.Directory => Symbol.Folder,
            NodeKind.File => Symbol.Document,
            NodeKind.Symlink => Symbol.Link,
        };
        double fraction = node.FractionOfParent;
        bool isRoot = node.Parent is null;

        Div disclosure = Div()
            .WithId(ElementId.Named("disclosure", (ulong)index))
            .Flex()
            .ItemsCenter()
            .JustifyCenter()
            .Size(Px(16))
            .FlexShrink0()
            .When(expandable && !isRoot, d => d
                .Child(Controls.Icon(expanded ? Symbol.ChevronDown : Symbol.ChevronRight, secondary, 10))
                .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((v, _, w, c) =>
                {
                    w.StopPropagation();
                    v.List.Toggle(node);
                    c.Notify();
                })));

        Div bar = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(8))
            .W(Px(PercentColumn))
            .FlexShrink0()
            .Px(Px(8))
            .Child(Div()
                .Flex1()
                .H(Px(theme.IsWindows ? 4 : 6))
                .RoundedFull()
                .Bg(solid ? theme.SelectionText.WithAlpha(0.3f) : theme.IsWindows ? theme.Separator.Opacity(1) : theme.Separator)
                .Child(Div()
                    .HFull()
                    .RoundedFull()
                    .W(Relative((float)Math.Clamp(fraction, 0, 1)))
                    .MinW(Px(fraction > 0 ? 2 : 0))
                    .Bg(solid ? theme.SelectionText : theme.Accent.WithAlpha(0.8f))))
            .Child(Div().W(Px(34)).TextRight().TextSize(Px(theme.Metrics.CaptionText)).TextColor(secondary).Child(isRoot ? "" : Format.Percent(fraction)));

        return Div()
            .WithId(ElementId.Named("row", (ulong)index))
            .H(Px(RowHeightFor(theme)))
            .Px(Px(theme.IsWindows ? 4 : 6))
            .Py(Px(theme.IsWindows ? 2 : 0))
            .Child(Controls.ListRow("cells", theme, selection, index % 2 == 1 ? RowStripe.Alternate : RowStripe.None, height: RowHeightFor(theme) - (theme.IsWindows ? 4 : 0))
                .Px(Px(0))
                .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((v, e, w, c) =>
                {
                    w.Focus(v._listFocus);
                    v.Select(node, c);
                    if (e.ClickCount == 2 && node.IsDirectory)
                    {
                        v.ZoomTo(node, c);
                    }
                }))
                .Child(Div()
                    .Flex()
                    .FlexRow()
                    .ItemsCenter()
                    .Flex1()
                    .MinW0()
                    .Gap(Px(4))
                    .Pl(Px(4 + (row.Depth * 16)))
                    .Child(disclosure)
                    .Child(Controls.Icon(icon, solid ? theme.SelectionText : node.Kind == NodeKind.Directory ? theme.Accent : theme.SecondaryText, 15))
                    .Child(Div()
                        .Flex1()
                        .MinW0()
                        .Ml(Px(2))
                        .Truncate()
                        .TextColor(text)
                        .When(isRoot, d => d.FontWeight(FontWeight.Semibold))
                        .Child(node.Name))
                    .When(node.Unreadable, d => d.Child(Controls.Icon(Symbol.Warning, solid ? theme.SelectionText : theme.Orange, 13).Mr(Px(4)))))
                .Child(Div().W(Px(SizeColumn)).FlexShrink0().Px(Px(8)).TextRight().TextColor(text).Child(Format.Size(node.Size)))
                .Child(bar)
                .Child(Div().W(Px(ItemsColumn)).FlexShrink0().Px(Px(8)).TextRight().TextColor(secondary)
                    .Child(node.IsDirectory ? Format.Count(node.Items) : "—"))
                .Child(Div().W(Px(ModifiedColumn)).FlexShrink0().Px(Px(8)).TextRight().TextColor(secondary)
                    .Child(Format.Date(node.Modified, DateTime.UtcNow))));
    }

    // ---- Chart pane -------------------------------------------------------------------------

    private Div ChartPane(Window window, Theme theme, Context<DiskUsageView> cx)
    {
        Div pane = Div().Flex().FlexCol().Flex1().MinW0().HFull().Bg(theme.Surface);
        if (State == ScanState.Scanning)
        {
            return pane.Child(ScanningPanel(theme, cx));
        }
        if (Root is null || Zoom is null)
        {
            return pane.Child(EmptyPanel(theme, cx));
        }
        return pane
            .Child(Breadcrumbs(theme, cx))
            .Child(Chart(window, theme, cx))
            .Child(Legend(theme));
    }

    private Div Breadcrumbs(Theme theme, Context<DiskUsageView> cx)
    {
        FileNode zoom = Zoom!;
        Div crumbs = Div().Flex().FlexRow().ItemsCenter().Gap(Px(2)).Flex1().MinW0().OverflowHidden();
        List<FileNode> path = zoom.PathFromRoot();
        for (int i = 0; i < path.Count; i++)
        {
            FileNode node = path[i];
            bool last = i == path.Count - 1;
            if (i > 0)
            {
                crumbs = crumbs.Child(Controls.Icon(Symbol.ChevronRight, theme.TertiaryText, 10));
            }
            crumbs = crumbs.Child(Div()
                .WithId(ElementId.Named("crumb", (ulong)i))
                .Flex()
                .FlexRow()
                .ItemsCenter()
                .Gap(Px(5))
                .H(Px(theme.IsWindows ? 28 : 22))
                .Px(Px(6))
                .Rounded(Px(theme.Metrics.SmallRadius))
                .MinW0()
                .When(!last, d => d.FlexShrink())
                .When(last, d => d.FlexShrink0().FontWeight(FontWeight.Semibold))
                .TextColor(last ? theme.Text : theme.SecondaryText)
                .Hover(s => s.Bg(theme.RowHover))
                .OnClick(cx.Listener<ClickEvent>((v, _, _, c) => v.ZoomTo(node, c)))
                .When(i == 0, d => d.Child(Controls.Icon(Symbol.Disk, last ? theme.Text : theme.SecondaryText, 14)))
                .Child(Div().Truncate().Child(node.Name)));
        }
        return Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(6))
            .H(Px(40))
            .FlexShrink0()
            .Px(Px(10))
            .Child(Controls.IconButton("zoom-out", theme, Symbol.ChevronLeft, cx.Listener<ClickEvent>((v, _, _, c) => v.ZoomOutOne(c)), ControlSize.Small,
                zoom.Parent is not null ? ControlState.Normal : ControlState.Disabled, tooltip: "Enclosing folder"))
            .Child(crumbs)
            .Child(Div().FlexShrink0().TextSize(Px(theme.Metrics.CaptionText)).TextColor(theme.SecondaryText)
                .Child($"{Format.Size(zoom.Size)} · {Format.Items(zoom.Items)}"));
    }

    private Div Chart(Window window, Theme theme, Context<DiskUsageView> cx)
    {
        FileNode zoom = Zoom!;
        ChartPalette palette = ChartPalette.For(theme);
        ChartKind view = View;
        int version = TreeVersion;
        ExtensionStats extensions = Extensions;
        FileNode? hovered = Hovered, selected = Selected;
        Hsla selectionColor = theme.Text;
        Div chart = Div()
            .WithId("chart")
            .Relative()
            .Flex1()
            .MinH0()
            .Mx(Px(12))
            .OnMouseMove(cx.Listener<MouseMoveEvent>((v, e, _, c) => v.ChartHover(e.Position, c)))
            .OnHover(cx.Listener<bool>((v, hovering, _, c) =>
            {
                if (!hovering && v.Hovered is not null)
                {
                    v.Hovered = null;
                    c.Notify();
                }
            }))
            .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((v, e, w, c) =>
            {
                w.Focus(v._listFocus);
                v.ChartClick(e.Position, e.ClickCount, c);
            }))
            .Child(Canvas((bounds, w, _) =>
            {
                if (view == ChartKind.Sunburst)
                {
                    _sunburst.Prepare(zoom, bounds, version, palette);
                    _sunburst.Paint(w, palette, hovered is null ? -1 : _sunburst.Layout.IndexOf(hovered), selected is null ? -1 : _sunburst.Layout.IndexOf(selected), selectionColor);
                }
                else
                {
                    _treemap.Prepare(zoom, bounds, version, palette, extensions);
                    _treemap.Paint(w, palette, hovered is null ? -1 : _treemap.Layout.IndexOf(hovered), selected is null ? -1 : _treemap.Layout.IndexOf(selected), selectionColor);
                }
            }).SizeFull());

        if (view == ChartKind.Sunburst)
        {
            // The zoomed folder's name and size in the center hole; clicking it goes up a level.
            float hole = Math.Max(60, _sunburst.Layout.HoleRadius * 2 - 16);
            chart = chart.Child(Div()
                .Absolute()
                .Inset(Px(0))
                .Flex()
                .ItemsCenter()
                .JustifyCenter()
                .Child(Div()
                    .Flex()
                    .FlexCol()
                    .ItemsCenter()
                    .W(Px(hole))
                    .Child(Div().MaxW(Px(hole)).Truncate().FontWeight(FontWeight.Semibold).TextColor(theme.Text).Child(zoom.Name))
                    .Child(Div().TextSize(Px(theme.Metrics.CaptionText)).TextColor(theme.SecondaryText).Child(Format.Size(zoom.Size)))
                    .When(zoom.Parent is not null, d => d.Child(Div().Mt(Px(2)).TextSize(Px(10)).TextColor(theme.TertiaryText).Child("Click to go up")))));
        }

        if (hovered is not null)
        {
            chart = chart.Child(HoverTooltip(hovered, zoom, theme));
        }
        return chart;
    }

    private Div HoverTooltip(FileNode node, FileNode zoom, Theme theme)
    {
        // Positioned next to the pointer, inside the chart (whose bounds the last frame recorded).
        Bounds<Pixels> bounds = View == ChartKind.Sunburst ? SunburstBounds() : TreemapBounds();
        float x = _hoverPosition.X.Value - bounds.Origin.X.Value + 14;
        float y = _hoverPosition.Y.Value - bounds.Origin.Y.Value + 16;
        const float width = 230;
        if (x + width > bounds.Size.Width.Value)
        {
            x = Math.Max(0, x - width - 28);
        }
        if (y + 70 > bounds.Size.Height.Value)
        {
            y = Math.Max(0, y - 90);
        }
        string detail = node.IsDirectory
            ? $"{Format.Size(node.Size)} · {Format.Items(node.Items)}"
            : node.Kind == NodeKind.Symlink ? "Symbolic link (not followed)" : Format.Size(node.Size);
        double share = zoom.Size > 0 ? (double)node.Size / zoom.Size : 0;
        return Controls.Popover(theme)
            .Absolute()
            .Left(Px(x))
            .Top(Px(y))
            .W(Px(width))
            .Gap(Px(2))
            .Px(Px(10))
            .Py(Px(8))
            .Child(Div().Flex().FlexRow().ItemsCenter().Gap(Px(6))
                .Child(Controls.Icon(node.IsDirectory ? Symbol.Folder : node.Kind == NodeKind.Symlink ? Symbol.Link : Symbol.Document, node.IsDirectory ? theme.Accent : theme.SecondaryText, 14))
                .Child(Div().Flex1().MinW0().Truncate().FontWeight(FontWeight.Semibold).Child(node.Name)))
            .Child(Div().TextSize(Px(theme.Metrics.CaptionText)).TextColor(theme.SecondaryText).Child(detail))
            .Child(Div().TextSize(Px(theme.Metrics.CaptionText)).TextColor(theme.SecondaryText).Child($"{Format.Percent(share)} of {zoom.Name}"));
    }

    private Bounds<Pixels> SunburstBounds()
    {
        SunburstLayout layout = _sunburst.Layout;
        float r = layout.Radius + 8;
        return new Bounds<Pixels>(new Point<Pixels>(layout.Center.X - r, layout.Center.Y - r), new Size<Pixels>(Px(2 * r), Px(2 * r)));
    }

    private Bounds<Pixels> TreemapBounds() =>
        _treemap.Layout.Cells.Count > 0 ? _treemap.Layout.Cells[0].Bounds : default;

    private Div Legend(Theme theme)
    {
        ChartPalette palette = ChartPalette.For(theme);
        Div legend = Div()
            .Flex()
            .FlexRow()
            .FlexWrap()
            .ItemsCenter()
            .GapX(Px(14))
            .GapY(Px(4))
            .Px(Px(16))
            .Py(Px(10))
            .FlexShrink0()
            .BorderT1()
            .BorderColor(theme.Separator)
            .TextSize(Px(theme.Metrics.CaptionText));

        Div Chip(Hsla color, string label, string value) =>
            Div().Flex().FlexRow().ItemsCenter().Gap(Px(5)).WhitespaceNowrap()
                .Child(Div().Size(Px(9)).Rounded(Px(2.5f)).Bg(color))
                .Child(Div().TextColor(theme.Text).Child(label))
                .Child(Div().TextColor(theme.SecondaryText).Child(value));

        if (View == ChartKind.Treemap)
        {
            int i = 0;
            foreach (ExtensionTotal total in Extensions.Colored)
            {
                legend = legend.Child(Chip(palette.Extension(i++), total.Label, Format.Size(total.Bytes)));
            }
            if (Extensions.Other.Files > 0)
            {
                legend = legend.Child(Chip(palette.Other, "Other", Format.Size(Extensions.Other.Bytes)));
            }
        }
        else
        {
            // The sunburst's branches: the zoomed folder's largest entries with their first-ring color.
            IReadOnlyList<FileNode> children = Zoom!.Children;
            for (int i = 0; i < Math.Min(8, children.Count); i++)
            {
                FileNode child = children[i];
                if (Zoom.Size <= 0 || (double)child.Size / Zoom.Size * MathF.Tau < SunburstLayout.MinSweep)
                {
                    break;
                }
                Hsla color = palette.Ring(palette.Branches[i % palette.Branches.Length], 0, child.Kind != NodeKind.Directory);
                legend = legend.Child(Chip(color, child.Name, Format.Size(child.Size)));
            }
        }
        return legend;
    }

    private Div ScanningPanel(Theme theme, Context<DiskUsageView> cx)
    {
        ScanSnapshot p = Progress;
        Div Stat(string value, string label) =>
            Div().Flex().FlexCol().ItemsCenter().Gap(Px(2)).W(Px(120))
                .Child(Div().TextSize(Px(theme.Metrics.SubtitleText)).FontWeight(FontWeight.Semibold).Child(value))
                .Child(Div().TextSize(Px(theme.Metrics.CaptionText)).TextColor(theme.SecondaryText).Child(label));
        return Div()
            .Flex()
            .FlexCol()
            .ItemsCenter()
            .JustifyCenter()
            .Gap(Px(18))
            .Flex1()
            .Px(Px(32))
            .Child(Div().TextSize(Px(theme.Metrics.SubtitleText)).FontWeight(FontWeight.Semibold).Child($"Scanning “{Scanner.DisplayName(ScanPath)}”…"))
            .Child(Div().Flex().FlexRow().Gap(Px(8))
                .Child(Stat(Format.Count(p.Files), "files"))
                .Child(Stat(Format.Count(p.Directories), "folders"))
                .Child(Stat(Format.Size(p.Bytes), "found"))
                .Child(Stat(Format.Rate(FilesPerSecond), "files per second")))
            .Child(Div().WFull().MaxW(Px(420)).Child(Controls.ProgressBar(theme, null, _scanClock.Elapsed.TotalSeconds * 0.6)))
            .Child(Div().WFull().MaxW(Px(420)).TextCenter().TextSize(Px(theme.Metrics.CaptionText)).TextColor(theme.SecondaryText).TextEllipsisStart().WhitespaceNowrap().OverflowHidden()
                .Child(p.CurrentPath is { Length: > 0 } current ? current : ScanPath))
            .Child(Controls.Button("cancel-scan", theme, "Stop Scan", cx.Listener<ClickEvent>((v, _, _, c) => v.CancelScan(c)), Symbol.Stop));
    }

    private Div EmptyPanel(Theme theme, Context<DiskUsageView> cx) =>
        Div()
            .Flex()
            .FlexCol()
            .ItemsCenter()
            .JustifyCenter()
            .Gap(Px(10))
            .Flex1()
            .Px(Px(32))
            .Child(Controls.Icon(Symbol.Disk, theme.TertiaryText, 44))
            .Child(Div().TextSize(Px(theme.Metrics.SubtitleText)).FontWeight(FontWeight.Semibold).Child(
                State == ScanState.Failed ? "Couldn’t scan this folder" : "Choose a folder to analyze"))
            .Child(Div().MaxW(Px(360)).TextCenter().TextColor(theme.SecondaryText).Child(
                State == ScanState.Failed && Error is not null ? Error : "Type a path above and press Return, or pick a folder."))
            .Child(Div().Mt(Px(6)).Child(Controls.Button("choose-empty", theme, "Choose Folder…", cx.Listener<ClickEvent>((v, _, _, c) => v.PromptForFolder(c)),
                Symbol.FolderPlus, ButtonKind.Primary)));

    private Div StatusBar(Theme theme)
    {
        string left = State == ScanState.Scanning
            ? $"Scanning · {Format.Items(Progress.Entries)} · {Format.Size(Progress.Bytes)} · {Format.Rate(FilesPerSecond)}"
            : Status;
        string right = Root is { } root && State != ScanState.Scanning
            ? $"{root.FullPath} · {Format.Size(root.Size)}"
            : "";
        return Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(12))
            .H(Px(theme.IsWindows ? 28 : 26))
            .FlexShrink0()
            .Px(Px(theme.IsWindows ? 16 : 12))
            .When(!theme.IsWindows, d => d.BorderT1().BorderColor(theme.Separator))
            .Bg(theme.WindowBackground)
            .TextSize(Px(theme.Metrics.CaptionText))
            .TextColor(Error is not null ? theme.Red : theme.SecondaryText)
            .Child(Div().Flex1().MinW0().Truncate().Child(left))
            .Child(Div().FlexShrink().MinW0().MaxW(Px(420)).TextColor(theme.SecondaryText).TextEllipsisStart().WhitespaceNowrap().OverflowHidden().Child(right));
    }

    private IIntoElement TrashSheet(FileNode node, Theme theme, Context<DiskUsageView> cx)
    {
        string what = node.IsDirectory ? $"the folder “{node.Name}”" : $"“{node.Name}”";
        string detail = node.IsDirectory
            ? $"{Format.Size(node.Size)} in {Format.Items(node.Items)}. You can restore it from the Trash."
            : $"{Format.Size(node.Size)}. You can restore it from the Trash.";
        return Controls.Sheet("trash-sheet", theme, _sheetFocus,
            new SheetSpec($"Move {what} to the Trash?", "Move to Trash") { Message = detail, Icon = Symbol.Trash, Tone = SheetTone.Destructive },
            (w, app) => cx.Entity.Update(app, (v, c) => v.ConfirmTrash(w, c)),
            (w, app) => cx.Entity.Update(app, (v, c) => v.CancelTrash(w, c)));
    }
}
