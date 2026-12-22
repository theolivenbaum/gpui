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
            .Child(Div()
                .Flex()
                .FlexRow()
                .Flex1()
                .MinH0()
                .Bg(theme.Surface)
                .Child(ListPane(theme, cx))
                .Child(ChartPane(window, theme, cx)))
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
        bool canAct = Selected is not null && !scanning;
        Div center = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(6))
            .Flex1()
            .MinW0()
            .MaxW(Px(560))
            .Child(Div().Flex1().MinW0().Child(_pathField.AsView()))
            .Child(Controls.ToolbarButton("choose", theme, "choose", null, true, cx.Listener<ClickEvent>((v, _, _, c) => v.PromptForFolder(c)), "Choose a folder…"))
            .Child(scanning
                ? Controls.ToolbarButton("stop", theme, "stop", "Stop", true, cx.Listener<ClickEvent>((v, _, _, c) => v.CancelScan(c)))
                : Controls.ToolbarButton("scan", theme, "rescan", "Scan", true, cx.Listener<ClickEvent>((v, _, _, c) =>
                    v.StartScan(v._pathField.Read(c.App).Content.Trim() is { Length: > 0 } typed ? typed : v.ScanPath, c))));
        Div trailing = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(6))
            .Child(Controls.Segmented("view", theme,
                [("view-sunburst", "sunburst", "Sunburst"), ("view-treemap", "treemap", "Treemap")],
                View == ChartKind.Sunburst ? 0 : 1,
                (index, _, app) => cx.Entity.Update(app, (v, c) => v.SetView(index == 0 ? ChartKind.Sunburst : ChartKind.Treemap, c))))
            .Child(Div().W(Px(1)).H(Px(16)).Mx(Px(2)).Bg(theme.Separator))
            .Child(Controls.ToolbarButton("reveal", theme, "reveal", null, canAct, cx.Listener<ClickEvent>((v, _, _, c) => v.RevealSelection(c)), "Show in file manager"))
            .Child(Controls.ToolbarButton("open", theme, "open", null, canAct, cx.Listener<ClickEvent>((v, _, _, c) => v.OpenSelection(c)), "Open"))
            .Child(Controls.ToolbarButton("trash", theme, "trash", null, canAct && Selected?.Parent is not null, cx.Listener<ClickEvent>((v, _, w, c) => v.RequestTrash(w, c)), "Move to Trash"));
        return WindowChrome.Titlebar(window, cx.App, theme, center, trailing).H(Px(46));
    }

    // ---- Tree list ----------------------------------------------------------------------------

    private Div ListPane(Theme theme, Context<DiskUsageView> cx)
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
                        items.Add(Row(rows[i], i, theme, cx));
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
                .When(active, d => d.Child(Icons.Icon(List.SortDirection == SortDirection.Ascending ? "chevron-up" : "chevron-down", theme.SecondaryText, 10)));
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
            .TextSize(Px(Theme.TextSmall))
            .Child(Column("sort-name", "Name", SortColumn.Name, null, false).Pl(Px(28)))
            .Child(Column("sort-size", "Size", SortColumn.Size, SizeColumn, true))
            .Child(Div().W(Px(PercentColumn)).FlexShrink0().Px(Px(8)).TextColor(theme.SecondaryText).Child("% of Folder"))
            .Child(Column("sort-items", "Items", SortColumn.Items, ItemsColumn, true))
            .Child(Column("sort-modified", "Modified", SortColumn.Modified, ModifiedColumn, true));
    }

    private Div Row(TreeRow row, int index, Theme theme, Context<DiskUsageView> cx)
    {
        FileNode node = row.Node;
        bool selected = ReferenceEquals(node, Selected);
        bool expandable = node.HasChildren;
        bool expanded = expandable && List.IsExpanded(node);
        Hsla text = selected ? theme.SelectionText : node.Unreadable ? theme.Red : theme.Text;
        Hsla secondary = selected ? theme.SelectionText.WithAlpha(0.85f) : theme.SecondaryText;
        string icon = node.Kind switch
        {
            NodeKind.Directory => "folder",
            NodeKind.File => "doc",
            NodeKind.Symlink => "link",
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
                .Child(Icons.Icon(expanded ? "chevron-down" : "chevron-right", secondary, 10))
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
                .H(Px(6))
                .RoundedFull()
                .Bg(selected ? theme.SelectionText.WithAlpha(0.3f) : theme.IsDark ? Theme.FromHex(0xffffff, 0.1f) : Theme.FromHex(0x000000, 0.08f))
                .Child(Div()
                    .HFull()
                    .RoundedFull()
                    .W(Relative((float)Math.Clamp(fraction, 0, 1)))
                    .MinW(Px(fraction > 0 ? 2 : 0))
                    .Bg(selected ? theme.SelectionText : theme.Accent.WithAlpha(0.8f))))
            .Child(Div().W(Px(34)).TextRight().TextSize(Px(Theme.TextSmall)).TextColor(secondary).Child(isRoot ? "" : Format.Percent(fraction)));

        return Div()
            .WithId(ElementId.Named("row", (ulong)index))
            .H(Px(RowHeight))
            .Px(Px(6))
            .Child(Div()
                .Flex()
                .FlexRow()
                .ItemsCenter()
                .SizeFull()
                .Rounded(Px(Theme.RadiusSmall))
                .WhitespaceNowrap()
                .When(selected, d => d.Bg(theme.Selection))
                .When(!selected, d => d.Hover(s => s.Bg(theme.RowHover)))
                .When(!selected && index % 2 == 1, d => d.Bg(theme.IsDark ? Theme.FromHex(0xffffff, 0.025f) : Theme.FromHex(0x000000, 0.018f)))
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
                    .Child(Icons.Icon(icon, selected ? theme.SelectionText : node.Kind == NodeKind.Directory ? theme.Accent : theme.SecondaryText, 15))
                    .Child(Div()
                        .Flex1()
                        .MinW0()
                        .Ml(Px(2))
                        .Truncate()
                        .TextColor(text)
                        .When(isRoot, d => d.FontWeight(FontWeight.Semibold))
                        .Child(node.Name))
                    .When(node.Unreadable, d => d.Child(Icons.Icon("warning", selected ? theme.SelectionText : theme.Orange, 13).Mr(Px(4)))))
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
                crumbs = crumbs.Child(Icons.Icon("chevron-right", theme.TertiaryText, 10));
            }
            crumbs = crumbs.Child(Div()
                .WithId(ElementId.Named("crumb", (ulong)i))
                .Flex()
                .FlexRow()
                .ItemsCenter()
                .Gap(Px(5))
                .H(Px(22))
                .Px(Px(6))
                .Rounded(Px(Theme.RadiusSmall))
                .MinW0()
                .When(!last, d => d.FlexShrink())
                .When(last, d => d.FlexShrink0().FontWeight(FontWeight.Semibold))
                .TextColor(last ? theme.Text : theme.SecondaryText)
                .Hover(s => s.Bg(theme.RowHover))
                .OnClick(cx.Listener<ClickEvent>((v, _, _, c) => v.ZoomTo(node, c)))
                .When(i == 0, d => d.Child(Icons.Icon("disk", last ? theme.Text : theme.SecondaryText, 14)))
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
            .Child(Controls.ToolbarButton("zoom-out", theme, "chevron-left", null, zoom.Parent is not null, cx.Listener<ClickEvent>((v, _, _, c) => v.ZoomOutOne(c)), "Enclosing folder"))
            .Child(crumbs)
            .Child(Div().FlexShrink0().TextSize(Px(Theme.TextSmall)).TextColor(theme.SecondaryText)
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
                    .Child(Div().TextSize(Px(Theme.TextSmall)).TextColor(theme.SecondaryText).Child(Format.Size(zoom.Size)))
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
        return Div()
            .Absolute()
            .Left(Px(x))
            .Top(Px(y))
            .W(Px(width))
            .Flex()
            .FlexCol()
            .Gap(Px(2))
            .Px(Px(10))
            .Py(Px(8))
            .RoundedLg()
            .Bg(theme.Surface)
            .Border1()
            .BorderColor(theme.Border)
            .Shadow(theme.PopoverShadow)
            .Child(Div().Flex().FlexRow().ItemsCenter().Gap(Px(6))
                .Child(Icons.Icon(node.IsDirectory ? "folder" : node.Kind == NodeKind.Symlink ? "link" : "doc", node.IsDirectory ? theme.Accent : theme.SecondaryText, 14))
                .Child(Div().Flex1().MinW0().Truncate().FontWeight(FontWeight.Semibold).Child(node.Name)))
            .Child(Div().TextSize(Px(Theme.TextSmall)).TextColor(theme.SecondaryText).Child(detail))
            .Child(Div().TextSize(Px(Theme.TextSmall)).TextColor(theme.SecondaryText).Child($"{Format.Percent(share)} of {zoom.Name}"));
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
            .TextSize(Px(Theme.TextSmall));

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
                .Child(Div().TextSize(Px(Theme.TextHeadline)).FontWeight(FontWeight.Semibold).Child(value))
                .Child(Div().TextSize(Px(Theme.TextSmall)).TextColor(theme.SecondaryText).Child(label));
        return Div()
            .Flex()
            .FlexCol()
            .ItemsCenter()
            .JustifyCenter()
            .Gap(Px(18))
            .Flex1()
            .Px(Px(32))
            .Child(Div().TextSize(Px(Theme.TextHeadline)).FontWeight(FontWeight.Semibold).Child($"Scanning “{Path.GetFileName(Path.TrimEndingDirectorySeparator(ScanPath))}”…"))
            .Child(Div().Flex().FlexRow().Gap(Px(8))
                .Child(Stat(Format.Count(p.Files), "files"))
                .Child(Stat(Format.Count(p.Directories), "folders"))
                .Child(Stat(Format.Size(p.Bytes), "found"))
                .Child(Stat(Format.Rate(FilesPerSecond), "files per second")))
            .Child(Div().WFull().MaxW(Px(420)).H(Px(4)).RoundedFull().Bg(theme.Separator).OverflowHidden()
                .Child(Div().HFull().W(Relative(0.35f)).RoundedFull().Bg(theme.Accent)
                    .Ml(Relative((float)((_scanClock.Elapsed.TotalSeconds * 0.6) % 1.0) * 0.65f))))
            .Child(Div().WFull().MaxW(Px(420)).TextCenter().TextSize(Px(Theme.TextSmall)).TextColor(theme.SecondaryText).TextEllipsisStart().WhitespaceNowrap().OverflowHidden()
                .Child(p.CurrentPath is { Length: > 0 } current ? current : ScanPath))
            .Child(Controls.ToolbarButton("cancel-scan", theme, "stop", "Stop Scan", true, cx.Listener<ClickEvent>((v, _, _, c) => v.CancelScan(c))));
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
            .Child(Icons.Icon("disk", theme.TertiaryText, 44))
            .Child(Div().TextSize(Px(Theme.TextHeadline)).FontWeight(FontWeight.Semibold).Child(
                State == ScanState.Failed ? "Couldn’t scan this folder" : "Choose a folder to analyze"))
            .Child(Div().MaxW(Px(360)).TextCenter().TextColor(theme.SecondaryText).Child(
                State == ScanState.Failed && Error is not null ? Error : "Type a path above and press Return, or pick a folder."))
            .Child(Div().Mt(Px(6)).Child(Controls.ToolbarButton("choose-empty", theme, "choose", "Choose Folder…", true, cx.Listener<ClickEvent>((v, _, _, c) => v.PromptForFolder(c)))));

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
            .H(Px(26))
            .FlexShrink0()
            .Px(Px(12))
            .BorderT1()
            .BorderColor(theme.Separator)
            .Bg(theme.WindowBackground)
            .TextSize(Px(Theme.TextSmall))
            .TextColor(Error is not null ? theme.Red : theme.SecondaryText)
            .Child(Div().Flex1().MinW0().Truncate().Child(left))
            .Child(Div().FlexShrink().MinW0().MaxW(Px(420)).TextColor(theme.SecondaryText).TextEllipsisStart().WhitespaceNowrap().OverflowHidden().Child(right));
    }

    private Div TrashSheet(FileNode node, Theme theme, Context<DiskUsageView> cx)
    {
        string what = node.IsDirectory ? $"the folder “{node.Name}”" : $"“{node.Name}”";
        string detail = node.IsDirectory
            ? $"{Format.Size(node.Size)} in {Format.Items(node.Items)}. You can restore it from the Trash."
            : $"{Format.Size(node.Size)}. You can restore it from the Trash.";
        Div Button(string id, string label, bool primary, Action<DiskUsageView, Window, Context<DiskUsageView>> action) =>
            Div()
                .WithId(id)
                .Flex()
                .ItemsCenter()
                .JustifyCenter()
                .Flex1()
                .H(Px(28))
                .RoundedMd()
                .Bg(primary ? theme.Red : theme.Control)
                .TextColor(primary ? theme.OnAccent : theme.Text)
                .When(primary, d => d.FontWeight(FontWeight.Medium))
                .When(!primary, d => d.Border1().BorderColor(theme.Border).Shadow(theme.ControlShadow))
                .Hover(s => s.Opacity(0.9f))
                .OnClick(cx.Listener<ClickEvent>((v, _, w, c) => action(v, w, c)))
                .Child(label);
        return Div()
            .WithId("trash-sheet")
            .KeyContext("TrashSheet")
            .TrackFocus(_sheetFocus)
            .OnAction(cx.Listener<ConfirmSheet>((v, _, w, c) => v.ConfirmTrash(w, c)))
            .OnAction(cx.Listener<Dismiss>((v, _, w, c) => v.CancelTrash(w, c)))
            .Absolute()
            .Inset(Px(0))
            .Flex()
            .FlexCol()
            .ItemsCenter()
            .Bg(Theme.FromHex(0x000000, theme.IsDark ? 0.35f : 0.12f))
            .OnMouseDown(MouseButton.Left, (_, w, _) => w.StopPropagation())
            .Child(Div()
                .Mt(Px(60))
                .W(Px(300))
                .Flex()
                .FlexCol()
                .ItemsCenter()
                .Gap(Px(8))
                .P(Px(18))
                .RoundedLg()
                .Bg(theme.IsDark ? Theme.FromHex(0x2c2c2e) : theme.Surface)
                .Border1()
                .BorderColor(theme.Border)
                .Shadow(theme.PopoverShadow)
                .Child(Icons.Icon("trash", theme.SecondaryText, 32))
                .Child(Div().TextCenter().FontWeight(FontWeight.Semibold).Child($"Move {what} to the Trash?"))
                .Child(Div().TextCenter().TextSize(Px(Theme.TextSmall)).TextColor(theme.SecondaryText).Child(detail))
                .Child(Div().Flex().FlexRow().Gap(Px(8)).WFull().Mt(Px(8))
                    .Child(Button("sheet-cancel", "Cancel", false, (v, w, c) => v.CancelTrash(w, c)))
                    .Child(Button("sheet-confirm", "Move to Trash", true, (v, w, c) => v.ConfirmTrash(w, c)))));
    }
}
