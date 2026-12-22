using Gpui.Samples.FileExplorer.Model;
using static Gpui.Samples.FileExplorer.Controls;

namespace Gpui.Samples.FileExplorer;

public sealed partial class ExplorerView
{
    private const float DateWidth = 172;
    private const float SizeWidth = 76;
    private const float KindWidth = 140;

    /// <summary>Which optional list columns fit the content width.</summary>
    private readonly record struct Columns(bool Date, bool Size, bool Kind);

    public IIntoElement Render(Window window, Context<ExplorerView> cx)
    {
        Theme theme = Theme.For(window);
        if (ActiveSheet is not null && !DialogFocus.IsFocused(window))
        {
            window.Focus(DialogFocus);
        }
        float contentWidth = window.ViewportSize.Width.Value - Theme.SidebarWidth - (ShowPreview ? PreviewWidth : 0);
        _gridColumns = Math.Max(1, (int)((contentWidth - 16) / TileWidth));
        Columns columns = new(Date: contentWidth >= 520, Size: contentWidth >= 400, Kind: contentWidth >= 660);

        Div body = Div()
            .Flex()
            .FlexRow()
            .SizeFull()
            .MinH0()
            .Child(RenderSidebar(theme, cx))
            .Child(
                Div()
                    .Flex()
                    .FlexCol()
                    .Flex1()
                    .MinW0()
                    .Bg(theme.Surface)
                    .Child(
                        Div()
                            .Flex()
                            .FlexRow()
                            .Flex1()
                            .MinH0()
                            .Child(RenderContent(window, theme, columns, cx))
                            .When(ShowPreview, d => d.Child(RenderPreview(theme))))
                    .Child(RenderStatusBar(theme)));

        Div frame = WindowChrome.Frame(window, cx.App, theme, body,
                WindowChrome.Titlebar(window, cx.App, theme, RenderToolbar(window, theme, cx), RenderToolbarTrailing(window, theme, cx)))
            .KeyContext(ExplorerKeys.RootContext)
            .OnAction(cx.Listener<GoBack>((v, _, _, c) => v.GoBack(c)))
            .OnAction(cx.Listener<GoForward>((v, _, _, c) => v.GoForward(c)))
            .OnAction(cx.Listener<GoUp>((v, _, _, c) => v.GoUp(c)))
            .OnAction(cx.Listener<NewFolder>((v, _, w, c) => v.CreateFolder(w, c)))
            .OnAction(cx.Listener<FocusSearch>((v, _, w, c) =>
            {
                w.Focus(v.Search.Read(c.App).FocusHandle);
                v.Search.Update(c, (f, fc) => f.SetText(f.Content, null, fc));
            }))
            .OnAction(cx.Listener<ShowAsList>((v, _, _, c) => v.SetMode(ViewMode.List, c)))
            .OnAction(cx.Listener<ShowAsIcons>((v, _, _, c) => v.SetMode(ViewMode.Icons, c)))
            .OnAction(cx.Listener<TogglePreview>((v, _, _, c) => v.SetShowPreview(!v.ShowPreview, c)))
            .OnAction(cx.Listener<ToggleHiddenFiles>((v, _, _, c) =>
            {
                v.Folder.SetShowHidden(!v.Folder.ShowHidden);
                v.Flash(v.Folder.ShowHidden ? "Showing hidden files" : "Hiding hidden files", c);
                v.AfterSelectionChange(c);
            }))
            .OnAction(cx.Listener<RefreshFolder>((v, _, _, c) => v.Refresh(c)))
            .OnAction(cx.Listener<CloseWindow>((_, _, w, _) => w.Close()));

        if (Menu is { } menu)
        {
            frame = frame.Child(RenderMenu(menu, theme, cx));
        }
        if (ActiveSheet is { } sheet)
        {
            frame = frame.Child(RenderSheet(sheet, theme, cx));
        }
        return frame;
    }

    // ---- Toolbar --------------------------------------------------------------------------

    private Div RenderToolbar(Window window, Theme theme, Context<ExplorerView> cx)
    {
        // Line the navigation buttons up with the content, past the sidebar, as Finder's unified toolbar does.
        float lead = Theme.SidebarWidth - 12 - (WindowChrome.TrafficLightsWidth - 12) - 8 - 4;
        return Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Flex1()
            .MinW0()
            .Gap(Px(2))
            .Child(Div().W(Px(lead)).FlexShrink0())
            .Child(ToolbarButton("back", Icons.ChevronLeft, theme, History.CanGoBack, cx.Listener<ClickEvent>((v, _, _, c) => v.GoBack(c)), "Back"))
            .Child(ToolbarButton("forward", Icons.ChevronRight, theme, History.CanGoForward, cx.Listener<ClickEvent>((v, _, _, c) => v.GoForward(c)), "Forward"))
            .Child(RenderBreadcrumb(theme, cx));
    }

    /// <summary>The path as clickable segments: from Home when inside it, else from the volume.</summary>
    internal IReadOnlyList<(string Name, string Path)> BreadcrumbSegments()
    {
        List<(string Name, string Path)> segments = [];
        string path = Path.TrimEndingDirectorySeparator(CurrentPath);
        string home = Path.TrimEndingDirectorySeparator(Home);
        string? cursor = path;
        while (cursor is not null)
        {
            if (NavigationHistory.PathsEqual(cursor, home))
            {
                segments.Add(("Home", cursor));
                break;
            }
            string? parent = Path.GetDirectoryName(cursor);
            string name = parent is null ? (Locations.FirstOrDefault(l => NavigationHistory.PathsEqual(l.Path, cursor))?.Name ?? cursor) : Path.GetFileName(cursor);
            segments.Add((name, cursor));
            cursor = parent;
        }
        segments.Reverse();
        return segments;
    }

    private Div RenderBreadcrumb(Theme theme, Context<ExplorerView> cx)
    {
        IReadOnlyList<(string Name, string Path)> segments = BreadcrumbSegments();
        const int MaxShown = 4;
        int first = Math.Max(0, segments.Count - MaxShown);
        Div crumb = Div().WithId("breadcrumb").Flex().FlexRow().ItemsCenter().MinW0().Ml(Px(6)).Gap(Px(1)).OverflowHidden();
        if (first > 0)
        {
            crumb = crumb.Child(Div().Px(Px(4)).TextColor(theme.TertiaryText).Child("…")).Child(Icon(Icons.ChevronRight, 10, theme.TertiaryText));
        }
        for (int i = first; i < segments.Count; i++)
        {
            (string name, string path) = segments[i];
            bool last = i == segments.Count - 1;
            bool isHome = NavigationHistory.PathsEqual(path, Home);
            if (i > first)
            {
                crumb = crumb.Child(Icon(Icons.ChevronRight, 10, theme.TertiaryText));
            }
            crumb = crumb.Child(
                Div()
                    .WithId(i)
                    .Flex()
                    .FlexRow()
                    .ItemsCenter()
                    .Gap(Px(5))
                    .H(Px(24))
                    .Px(Px(6))
                    .MinW0()
                    .When(!last, d => d.FlexShrink())
                    .FlexShrink0()
                    .Rounded(Px(Theme.RadiusSmall))
                    .Hover(s => s.Bg(theme.RowHover))
                    .OnClick(cx.Listener<ClickEvent>((v, _, _, c) =>
                    {
                        if (!NavigationHistory.PathsEqual(path, v.CurrentPath))
                        {
                            v.Navigate(path, HistoryStep.Record, ChildOf(path, v.CurrentPath), c);
                        }
                    }))
                    .When(isHome, d => d.Child(Icon(Icons.Home, 14, last ? theme.Text : theme.SecondaryText)))
                    .Child(
                        Div()
                            .Truncate()
                            .TextColor(last ? theme.Text : theme.SecondaryText)
                            .When(last, d => d.FontWeight(FontWeight.Semibold))
                            .Child(name)));
        }
        return crumb;
    }

    private Div RenderToolbarTrailing(Window window, Theme theme, Context<ExplorerView> cx) =>
        Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(6))
            .Child(RenderSegmented(theme, cx))
            .Child(ToolbarButton("new-folder", Icons.FolderPlus, theme, LoadError is null, cx.Listener<ClickEvent>((v, _, w, c) => v.CreateFolder(w, c)), "New Folder"))
            .Child(ToolbarButton("toggle-preview", Icons.SidebarRight, theme, true, cx.Listener<ClickEvent>((v, _, _, c) => v.SetShowPreview(!v.ShowPreview, c)), ShowPreview ? "Hide Preview" : "Show Preview"))
            .Child(RenderSearchField(window, theme, cx));

    private Div RenderSegmented(Theme theme, Context<ExplorerView> cx)
    {
        Div Segment(string id, string icon, ViewMode mode, string tooltip)
        {
            bool selected = Mode == mode;
            return Div()
                .WithId(id)
                .Flex()
                .ItemsCenter()
                .JustifyCenter()
                .W(Px(32))
                .H(Px(22))
                .Rounded(Px(Theme.RadiusSmall))
                .When(selected, d => d.Bg(theme.Control).Shadow(theme.ControlShadow))
                .When(!selected, d => d.Hover(s => s.Bg(theme.RowHover)))
                .OnClick(cx.Listener<ClickEvent>((v, _, _, c) => v.SetMode(mode, c)))
                .Tooltip((_, _) => TooltipView(tooltip, theme))
                .Child(Icon(icon, 15, selected ? theme.Text : theme.SecondaryText));
        }

        return Div()
            .WithId("view-mode")
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(2))
            .P(Px(2))
            .Rounded(Px(Theme.RadiusMedium))
            .Bg(theme.Text.Opacity(theme.IsDark ? 0.08f : 0.06f))
            .Child(Segment("as-list", Icons.List, ViewMode.List, "as List"))
            .Child(Segment("as-icons", Icons.Grid, ViewMode.Icons, "as Icons"));
    }

    private Div RenderSearchField(Window window, Theme theme, Context<ExplorerView> cx)
    {
        TextField field = Search.Read(cx.App);
        bool focused = field.FocusHandle.IsFocused(window);
        return Div()
            .WithId("search")
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(6))
            .W(Px(196))
            .H(Px(28))
            .Px(Px(8))
            .Rounded(Px(Theme.RadiusMedium))
            .Bg(theme.Control)
            .Border1()
            .BorderColor(focused ? theme.Accent : theme.Border)
            .Shadow(focused ? [new BoxShadow(theme.FocusRing, default, Px(0), Px(3))] : theme.ControlShadow)
            .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((v, _, w, c) => w.Focus(v.Search.Read(c.App).FocusHandle)))
            .Child(Icon(Icons.Search, 14, theme.TertiaryText))
            .Child(Div().Flex1().MinW0().Child(Search.AsView()))
            .When(field.Content.Length > 0, d => d.Child(
                Div()
                    .WithId("clear-search")
                    .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((v, _, w, c) =>
                    {
                        w.StopPropagation();
                        v.Search.Update(c, (f, fc) => f.Clear(fc));
                    }))
                    .Child(Icon(Icons.Clear, 14, theme.TertiaryText))));
    }

    // ---- Sidebar --------------------------------------------------------------------------

    private Div RenderSidebar(Theme theme, Context<ExplorerView> cx)
    {
        Div SectionHeader(string title) =>
            Div().Px(Px(8)).Pt(Px(12)).Pb(Px(4)).TextSize(Px(Theme.TextSmall)).FontWeight(FontWeight.Semibold).TextColor(theme.TertiaryText).Child(title);

        IIntoElement Item(Place place, string group, int index)
        {
            bool selected = NavigationHistory.PathsEqual(place.Path, CurrentPath);
            return Div()
                .WithId($"{group}-{index}")
                .Flex()
                .FlexRow()
                .ItemsCenter()
                .Gap(Px(8))
                .H(Px(28))
                .Px(Px(8))
                .Rounded(Px(6))
                .When(selected, d => d.Bg(theme.Selection))
                .When(!selected, d => d.Hover(s => s.Bg(theme.RowHover)))
                .OnClick(cx.Listener<ClickEvent>((v, _, w, c) =>
                {
                    v.Navigate(place.Path, HistoryStep.Record, null, c);
                    v.FocusList(w, c);
                }))
                .Child(Icon(place.Icon, 16, selected ? theme.SelectionText : theme.Accent))
                .Child(Div().Truncate().TextColor(selected ? theme.SelectionText : theme.Text).Child(place.Name));
        }

        return Div()
            .WithId("sidebar")
            .Flex()
            .FlexCol()
            .W(Px(Theme.SidebarWidth))
            .FlexShrink0()
            .HFull()
            .Bg(theme.Sidebar)
            .BorderR1()
            .BorderColor(theme.Separator)
            .Px(Px(10))
            .Pt(Px(2))
            .OverflowYScroll()
            .Child(SectionHeader("Favorites"))
            .Children(Favorites.Select((p, i) => Item(p, "fav", i)))
            .Child(SectionHeader("Locations"))
            .Children(Locations.Select((p, i) => Item(p, "loc", i)));
    }

    // ---- Content --------------------------------------------------------------------------

    private Div RenderContent(Window window, Theme theme, Columns columns, Context<ExplorerView> cx)
    {
        bool focused = ListFocus.IsFocused(window) || Menu is not null;
        Div content = Div()
            .WithId("content")
            .Flex()
            .FlexCol()
            .Flex1()
            .MinW0()
            .KeyContext(ExplorerKeys.ListContext)
            .TrackFocus(ListFocus)
            .OnAction(cx.Listener<SelectNext>((v, _, _, c) => v.MoveCursor(v.Mode == ViewMode.Icons ? v._gridColumns : 1, CursorMove.Move, c)))
            .OnAction(cx.Listener<SelectPrevious>((v, _, _, c) => v.MoveCursor(v.Mode == ViewMode.Icons ? -v._gridColumns : -1, CursorMove.Move, c)))
            .OnAction(cx.Listener<ExtendNext>((v, _, _, c) => v.MoveCursor(v.Mode == ViewMode.Icons ? v._gridColumns : 1, CursorMove.Extend, c)))
            .OnAction(cx.Listener<ExtendPrevious>((v, _, _, c) => v.MoveCursor(v.Mode == ViewMode.Icons ? -v._gridColumns : -1, CursorMove.Extend, c)))
            .OnAction(cx.Listener<SelectLeft>((v, _, _, c) =>
            {
                if (v.Mode == ViewMode.Icons)
                {
                    v.MoveCursor(-1, CursorMove.Move, c);
                }
            }))
            .OnAction(cx.Listener<SelectRight>((v, _, _, c) =>
            {
                if (v.Mode == ViewMode.Icons)
                {
                    v.MoveCursor(1, CursorMove.Move, c);
                }
            }))
            .OnAction(cx.Listener<SelectFirst>((v, _, _, c) =>
            {
                v.Folder.MoveCursorTo(0, CursorMove.Move);
                v.AfterSelectionChange(c);
            }))
            .OnAction(cx.Listener<SelectLast>((v, _, _, c) =>
            {
                v.Folder.MoveCursorTo(v.Folder.Visible.Count - 1, CursorMove.Move);
                v.AfterSelectionChange(c);
            }))
            .OnAction(cx.Listener<SelectAllItems>((v, _, _, c) =>
            {
                v.Folder.SelectAll();
                v.AfterSelectionChange(c);
            }))
            .OnAction(cx.Listener<ClearSelection>((v, _, _, c) =>
            {
                if (v.Menu is not null)
                {
                    v.CloseMenu(c);
                    return;
                }
                v.Folder.ClearSelection();
                v.AfterSelectionChange(c);
            }))
            .OnAction(cx.Listener<OpenSelection>((v, _, _, c) => v.OpenSelection(c)))
            .OnAction(cx.Listener<RenameSelection>((v, _, w, c) => v.StartRename(w, c)))
            .OnAction(cx.Listener<MoveToTrash>((v, _, _, c) => v.TrashSelection(c)))
            .OnAction(cx.Listener<DeletePermanently>((v, _, _, c) => v.ConfirmDeleteSelection(c)))
            .OnAction(cx.Listener<CopyPath>((v, _, _, c) => v.CopySelectedPaths(c)))
            .OnKeyDown(cx.Listener<KeyDownEvent>((v, e, w, c) => v.TypeSelect(e, w, c)))
            .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((v, e, w, c) => v.PressBackground(e, w, c)))
            .OnMouseDown(MouseButton.Right, cx.Listener<MouseDownEvent>((v, e, w, c) => v.PressBackground(e, w, c)));

        if (Mode == ViewMode.List)
        {
            content = content.Child(RenderHeader(theme, columns, cx));
        }

        Div area = Div().Relative().Flex1().MinH0().Flex().FlexCol();
        if (LoadError is not null || Folder.Visible.Count == 0)
        {
            string message = LoadError
                ?? (IsLoading ? "Loading…"
                : Folder.Query.Length > 0 ? $"No items match “{Folder.Query}”."
                : "This folder is empty.");
            return content.Child(area.ItemsCenter().JustifyCenter().TextColor(theme.TertiaryText).Px(Px(24)).TextCenter().Child(message));
        }

        WeakEntity<ExplorerView> weak = cx.WeakEntity;
        if (Mode == ViewMode.List)
        {
            area = area.Child(
                Elements.UniformList("rows", Folder.Visible.Count, (range, _, app) => BuildRows(weak, range, theme, columns, focused, app))
                    .Flex1()
                    .WFull()
                    .Pt(Px(4))
                    .TrackScroll(ListScroll))
                .Child(ScrollThumb(ListScroll, theme));
        }
        else
        {
            int columnsPerRow = _gridColumns;
            int rows = (Folder.Visible.Count + columnsPerRow - 1) / columnsPerRow;
            area = area.Child(
                Elements.UniformList("tiles", rows, (range, _, app) => BuildTileRows(weak, range, columnsPerRow, theme, focused, app))
                    .Flex1()
                    .WFull()
                    .Pt(Px(8))
                    .TrackScroll(GridScroll))
                .Child(ScrollThumb(GridScroll, theme));
        }
        return content.Child(area);
    }

    /// <summary>A thin overlay scroll indicator (macOS overlay scrollers) when the list is taller than its viewport.</summary>
    private static Div ScrollThumb(UniformListScrollHandle handle, Theme theme)
    {
        float viewport = handle.Bounds.Size.Height.Value;
        float content = handle.ContentHeight.Value;
        if (viewport <= 0 || content <= viewport + 1)
        {
            return Div();
        }
        float track = viewport - 8;
        float thumb = MathF.Max(28, track * viewport / content);
        float progress = Math.Clamp(-handle.Offset.Y.Value / (content - viewport), 0, 1);
        return Div()
            .Absolute()
            .Right(Px(3))
            .Top(Px(4 + ((track - thumb) * progress)))
            .W(Px(6))
            .H(Px(thumb))
            .RoundedFull()
            .Bg(theme.Text.Opacity(theme.IsDark ? 0.3f : 0.25f));
    }

    private Div RenderHeader(Theme theme, Columns columns, Context<ExplorerView> cx)
    {
        Div Cell(SortColumn column, string title, float? width, bool alignRight, bool separator)
        {
            bool sorted = Folder.Sort.Column == column;
            Div cell = Div()
                .WithId($"header-{column}")
                .Flex()
                .FlexRow()
                .ItemsCenter()
                .Gap(Px(4))
                .HFull()
                .MinW0()
                .When(separator, d => d.BorderL1().BorderColor(theme.Separator).Pl(Px(8)))
                .When(alignRight, d => d.JustifyEnd().Pr(Px(4)))
                .Hover(s => s.TextColor(theme.Text))
                .OnClick(cx.Listener<ClickEvent>((v, _, _, c) =>
                {
                    v.Folder.ToggleSort(column);
                    v.AfterSelectionChange(c);
                }))
                .TextColor(sorted ? theme.Text : theme.SecondaryText)
                .When(sorted, d => d.FontWeight(FontWeight.Medium))
                .Child(Div().Truncate().Child(title))
                .When(sorted, d => d.Child(Icon(Folder.Sort.Direction == SortDirection.Ascending ? Icons.ChevronUp : Icons.ChevronDown, 10, theme.SecondaryText)));
            return width is { } w ? cell.W(Px(w)).FlexShrink0() : cell.Flex1();
        }

        return Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .H(Px(HeaderHeight))
            .FlexShrink0()
            .Mx(Px(8))
            .Px(Px(8))
            .BorderB1()
            .BorderColor(theme.Separator)
            .TextSize(Px(Theme.TextSmall))
            .Child(Cell(SortColumn.Name, "Name", null, false, false).Pl(Px(22)))
            .When(columns.Date, d => d.Child(Cell(SortColumn.DateModified, "Date Modified", DateWidth, false, true)))
            .When(columns.Size, d => d.Child(Cell(SortColumn.Size, "Size", SizeWidth, true, true)))
            .When(columns.Kind, d => d.Child(Cell(SortColumn.Kind, "Kind", KindWidth, false, true)));
    }

    private static Hsla TypeColor(FileType type, Theme theme) => type switch
    {
        FileType.Folder => theme.Blue,
        FileType.Document => theme.Blue,
        FileType.Image => theme.Teal,
        FileType.Video => theme.Purple,
        FileType.Audio => theme.Pink,
        FileType.Code => theme.Orange,
        FileType.Presentation => theme.Orange,
        FileType.Pdf => theme.Red,
        FileType.Spreadsheet => theme.Green,
        FileType.Application => theme.Accent,
        FileType.Text or FileType.Archive or FileType.Other => theme.SecondaryText,
    };

    /// <summary>Selection fill: the accent when the list has focus, a neutral grey otherwise (as on macOS).</summary>
    private static Hsla SelectionFill(Theme theme, bool focused) => focused ? theme.Selection : theme.Text.Opacity(theme.IsDark ? 0.16f : 0.1f);

    private static Action<TEvent, Window, App> On<TEvent>(WeakEntity<ExplorerView> weak, Action<ExplorerView, TEvent, Window, Context<ExplorerView>> handler) =>
        (e, w, app) => weak.Update(app, (v, c) => handler(v, e, w, c));

    private static List<IIntoElement> BuildRows(WeakEntity<ExplorerView> weak, Range range, Theme theme, Columns columns, bool focused, App app)
    {
        List<IIntoElement> rows = new(range.End.Value - range.Start.Value);
        if (weak.Upgrade() is not { } entity)
        {
            return rows;
        }
        ExplorerView view = entity.Read(app);
        DateTime now = DateTime.Now;
        for (int i = range.Start.Value; i < range.End.Value && i < view.Folder.Visible.Count; i++)
        {
            rows.Add(view.RenderRow(weak, i, view.Folder.Visible[i], theme, columns, focused, now));
        }
        return rows;
    }

    private Div RenderRow(WeakEntity<ExplorerView> weak, int index, FileEntry entry, Theme theme, Columns columns, bool focused, DateTime now)
    {
        bool selected = Folder.IsSelected(entry);
        bool renaming = RenamingPath == entry.FullPath;
        bool emphasized = selected && focused;
        Hsla text = emphasized ? theme.SelectionText : theme.Text;
        Hsla secondary = emphasized ? theme.SelectionText.Opacity(0.85f) : theme.SecondaryText;
        int i = index;
        Div row = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Flex1()
            .MinW0()
            .HFull()
            .Px(Px(8))
            .Rounded(Px(Theme.RadiusSmall))
            .When(selected, d => d.Bg(SelectionFill(theme, focused)))
            .When(!selected, d => d.Hover(s => s.Bg(theme.RowHover)))
            .OnMouseDown(MouseButton.Left, On<MouseDownEvent>(weak, (v, e, w, c) =>
            {
                w.StopPropagation();
                v.PressItem(i, e, w, c);
            }))
            .OnMouseDown(MouseButton.Right, On<MouseDownEvent>(weak, (v, e, w, c) =>
            {
                w.StopPropagation();
                v.PressItem(i, e, w, c);
            }))
            .Child(
                Div()
                    .Flex()
                    .FlexRow()
                    .ItemsCenter()
                    .Gap(Px(6))
                    .Flex1()
                    .MinW0()
                    .Child(Icon(FileTypes.IconPath(entry.Type), 16, emphasized ? theme.SelectionText : TypeColor(entry.Type, theme)).When(entry.IsHidden, s => s.Opacity(0.5f)))
                    .Child(renaming
                        ? RenameBox(theme)
                        : Div().Truncate().TextColor(text).When(entry.IsHidden, d => d.Opacity(0.6f)).Child(entry.Name)))
            .When(columns.Date, d => d.Child(Div().W(Px(DateWidth)).FlexShrink0().Pl(Px(9)).Truncate().TextColor(secondary).Child(Formatting.Date(entry.Modified, now))))
            .When(columns.Size, d => d.Child(Div().W(Px(SizeWidth)).FlexShrink0().Pr(Px(4)).TextRight().Truncate().TextColor(secondary).Child(entry.IsFolder ? "--" : Formatting.Size(entry.Size))))
            .When(columns.Kind, d => d.Child(Div().W(Px(KindWidth)).FlexShrink0().Pl(Px(9)).Truncate().TextColor(secondary).Child(FileTypes.Describe(entry))));
        return Div().WithId(index).Flex().FlexRow().WFull().H(Px(RowHeight)).Px(Px(8)).Child(row);
    }

    /// <summary>The inline rename field (Finder's edit box: a surface with an accent outline).</summary>
    private Div RenameBox(Theme theme) =>
        Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Flex1()
            .MinW0()
            .H(Px(20))
            .Px(Px(4))
            .Bg(theme.Surface)
            .Rounded(Px(3))
            .Border1()
            .BorderColor(theme.Accent)
            .Shadow([new BoxShadow(theme.FocusRing, default, Px(0), Px(2))])
            .OnMouseDown(MouseButton.Left, (_, w, _) => w.StopPropagation())
            .Child(RenameField.AsView());

    private static List<IIntoElement> BuildTileRows(WeakEntity<ExplorerView> weak, Range range, int columnsPerRow, Theme theme, bool focused, App app)
    {
        List<IIntoElement> rows = new(range.End.Value - range.Start.Value);
        if (weak.Upgrade() is not { } entity)
        {
            return rows;
        }
        ExplorerView view = entity.Read(app);
        IReadOnlyList<FileEntry> visible = view.Folder.Visible;
        for (int row = range.Start.Value; row < range.End.Value; row++)
        {
            Div line = Div().WithId(row).Flex().FlexRow().WFull().H(Px(TileHeight)).Px(Px(8));
            for (int column = 0; column < columnsPerRow; column++)
            {
                int index = (row * columnsPerRow) + column;
                if (index >= visible.Count)
                {
                    break;
                }
                line = line.Child(view.RenderTile(weak, index, visible[index], theme, focused));
            }
            rows.Add(line);
        }
        return rows;
    }

    private Div RenderTile(WeakEntity<ExplorerView> weak, int index, FileEntry entry, Theme theme, bool focused)
    {
        bool selected = Folder.IsSelected(entry);
        bool renaming = RenamingPath == entry.FullPath;
        int i = index;
        IIntoElement icon = FileTypes.HasImagePreview(entry)
            ? Img(ImageSource.File(entry.FullPath)).MaxW(Px(70)).MaxH(Px(64)).ObjectFit(ObjectFit.Contain).Rounded(Px(3))
            : entry.IsFolder
                ? Icon(Icons.Folder, 64, TypeColor(FileType.Folder, theme))
                : DocumentTile(entry, theme);
        return Div()
            .WithId(index)
            .Flex()
            .FlexCol()
            .ItemsCenter()
            .W(Px(TileWidth))
            .HFull()
            .Pt(Px(4))
            .Gap(Px(4))
            .OnMouseDown(MouseButton.Left, On<MouseDownEvent>(weak, (v, e, w, c) =>
            {
                w.StopPropagation();
                v.PressItem(i, e, w, c);
            }))
            .OnMouseDown(MouseButton.Right, On<MouseDownEvent>(weak, (v, e, w, c) =>
            {
                w.StopPropagation();
                v.PressItem(i, e, w, c);
            }))
            .Child(
                Div()
                    .Flex()
                    .ItemsCenter()
                    .JustifyCenter()
                    .Size(Px(78))
                    .Rounded(Px(Theme.RadiusMedium))
                    .When(selected, d => d.Bg(theme.Text.Opacity(theme.IsDark ? 0.14f : 0.08f)))
                    .Child(icon))
            .Child(renaming
                ? Div().W(Px(TileWidth - 8)).Child(RenameBox(theme))
                : Div()
                    .MaxW(Px(TileWidth - 8))
                    .Px(Px(5))
                    .Py(Px(1))
                    .Rounded(Px(4))
                    .TextSize(Px(12))
                    .LineHeight(Px(15))
                    .TextCenter()
                    .LineClamp(2)
                    .When(selected, d => d.Bg(SelectionFill(theme, focused)))
                    .TextColor(selected && focused ? theme.SelectionText : theme.Text)
                    .When(entry.IsHidden, d => d.Opacity(0.6f))
                    .Child(entry.Name));
    }

    /// <summary>A generic document icon for icon view: a page with the type glyph and the extension.</summary>
    private static Div DocumentTile(FileEntry entry, Theme theme)
    {
        Hsla color = TypeColor(entry.Type, theme);
        return Div()
            .Flex()
            .FlexCol()
            .ItemsCenter()
            .JustifyCenter()
            .Gap(Px(3))
            .W(Px(48))
            .H(Px(60))
            .Rounded(Px(4))
            .Bg(theme.IsDark ? theme.Control : theme.Surface)
            .Border1()
            .BorderColor(theme.Border)
            .Shadow(theme.ControlShadow)
            .Child(Icon(FileTypes.IconPath(entry.Type), 22, color))
            .When(entry.Extension.Length is > 0 and <= 5, d => d.Child(
                Div().TextSize(Px(8)).FontWeight(FontWeight.Bold).TextColor(color).Child(entry.Extension.ToUpperInvariant())));
    }

    // ---- Preview pane ---------------------------------------------------------------------

    private Div RenderPreview(Theme theme)
    {
        Div pane = Div()
            .WithId("preview")
            .Flex()
            .FlexCol()
            .W(Px(PreviewWidth))
            .FlexShrink0()
            .HFull()
            .BorderL1()
            .BorderColor(theme.Separator)
            .P(Px(16))
            .Gap(Px(12))
            .OverflowHidden();

        if (Folder.SelectedCount > 1)
        {
            return pane
                .Child(PreviewBox(theme, Icon(Icons.Document, 64, theme.SecondaryText), 140))
                .Child(Div().FontWeight(FontWeight.Semibold).Child(Formatting.Items(Folder.SelectedCount)))
                .Child(InfoSection(theme, [("Total size", Formatting.Size(SelectedSize)), ("Folders", Folder.SelectedEntries.Count(e => e.IsFolder).ToString(System.Globalization.CultureInfo.InvariantCulture))]));
        }

        FileEntry? entry = Folder.SingleSelection;
        if (entry is null)
        {
            string name = BreadcrumbSegments() is { Count: > 0 } segments ? segments[^1].Name : CurrentPath;
            return pane
                .Child(PreviewBox(theme, Icon(Icons.Folder, 72, theme.Blue), 140))
                .Child(Div().FontWeight(FontWeight.Semibold).Truncate().Child(name))
                .Child(Div().TextSize(Px(Theme.TextSmall)).TextColor(theme.SecondaryText).Child(
                    Formatting.Items(Folder.Visible.Count) + (AvailableSpace is { } space ? $", {Formatting.Size(space)} available" : "")));
        }

        DateTime now = DateTime.Now;
        IIntoElement visual;
        float height = 168;
        if (FileTypes.HasImagePreview(entry))
        {
            visual = Img(ImageSource.File(entry.FullPath)).MaxW(Px(PreviewWidth - 40)).MaxH(Px(height - 16)).ObjectFit(ObjectFit.Contain).Rounded(Px(4));
        }
        else if (FileTypes.HasTextPreview(entry) && PreviewText is { } text && PreviewPath == entry.FullPath)
        {
            visual = TextSnippet(text, theme);
            height = 220;
        }
        else
        {
            visual = entry.IsFolder ? Icon(Icons.Folder, 72, theme.Blue) : DocumentTile(entry, theme);
        }

        List<(string, string)> info =
        [
            ("Kind", FileTypes.Describe(entry)),
            entry.IsFolder
                ? ("Contents", PreviewPath == entry.FullPath && PreviewItemCount is { } count ? Formatting.Items(count) : "--")
                : ("Size", Formatting.Size(entry.Size)),
        ];
        if (PreviewPath == entry.FullPath && PreviewDimensions is { } dimensions)
        {
            info.Add(("Dimensions", $"{dimensions.Width} × {dimensions.Height}"));
        }
        info.AddRange(
        [
            ("Created", Formatting.Date(entry.Created, now)),
            ("Modified", Formatting.Date(entry.Modified, now)),
            ("Where", WhereText(entry)),
        ]);
        return pane
            .Child(PreviewBox(theme, visual, height))
            .Child(
                Div()
                    .Flex()
                    .FlexCol()
                    .Gap(Px(2))
                    .Child(Div().FontWeight(FontWeight.Semibold).LineClamp(2).Child(entry.Name))
                    .Child(Div().TextSize(Px(Theme.TextSmall)).TextColor(theme.SecondaryText).Child(
                        FileTypes.Describe(entry) + (entry.IsFolder ? "" : " – " + Formatting.Size(entry.Size)))))
            .Child(InfoSection(theme, info));
    }

    private string WhereText(FileEntry entry)
    {
        string parent = Path.GetDirectoryName(entry.FullPath) ?? entry.FullPath;
        string home = Path.TrimEndingDirectorySeparator(Home);
        return parent.StartsWith(home, StringComparison.Ordinal) ? "Home" + parent[home.Length..].Replace(Path.DirectorySeparatorChar.ToString(), " › ", StringComparison.Ordinal) : parent;
    }

    private static Div PreviewBox(Theme theme, IIntoElement child, float height) =>
        Div()
            .Flex()
            .ItemsCenter()
            .JustifyCenter()
            .WFull()
            .H(Px(height))
            .FlexShrink0()
            .Rounded(Px(Theme.RadiusLarge))
            .Bg(theme.WindowBackground.Opacity(theme.IsDark ? 0.6f : 0.55f))
            .OverflowHidden()
            .Child(child);

    private static Div TextSnippet(string text, Theme theme)
    {
        Div box = Div().Flex().FlexCol().SizeFull().P(Px(10)).TextSize(Px(10.5f)).LineHeight(Px(15)).TextColor(theme.SecondaryText).OverflowHidden();
        int lines = 0;
        foreach (ReadOnlySpan<char> line in text.AsSpan().EnumerateLines())
        {
            if (lines++ == 14)
            {
                break;
            }
            box = box.Child(Div().WhitespaceNowrap().Truncate().Child(line.Length == 0 ? " " : line.ToString()));
        }
        return box;
    }

    private static Div InfoSection(Theme theme, IEnumerable<(string Label, string Value)> rows) =>
        Div()
            .Flex()
            .FlexCol()
            .Gap(Px(5))
            .Pt(Px(10))
            .BorderT1()
            .BorderColor(theme.Separator)
            .TextSize(Px(Theme.TextSmall))
            .Child(Div().FontWeight(FontWeight.Semibold).TextColor(theme.Text).Pb(Px(2)).Child("Information"))
            .Children(rows.Select(r => (IIntoElement)Div()
                .Flex()
                .FlexRow()
                .JustifyBetween()
                .Gap(Px(12))
                .Child(Div().FlexShrink0().TextColor(theme.SecondaryText).Child(r.Label))
                .Child(Div().MinW0().Truncate().TextColor(theme.Text).Child(r.Value))));

    // ---- Status bar -----------------------------------------------------------------------

    private Div RenderStatusBar(Theme theme)
    {
        string status = StatusMessage ?? (IsLoading && Folder.Visible.Count == 0 ? "Loading…" : StatusText());
        return Div()
            .WithId("status")
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .JustifyCenter()
            .H(Px(StatusHeight))
            .FlexShrink0()
            .BorderT1()
            .BorderColor(theme.Separator)
            .TextSize(Px(Theme.TextSmall))
            .TextColor(theme.SecondaryText)
            .Child(status);
    }

    /// <summary>"24 items, 2 selected, 51.2 GB available".</summary>
    public string StatusText()
    {
        string text = Formatting.Items(Folder.Visible.Count);
        if (Folder.SelectedCount > 0)
        {
            text += $", {Folder.SelectedCount} selected";
        }
        if (AvailableSpace is { } space)
        {
            text += $", {Formatting.Size(space)} available";
        }
        return text;
    }

    // ---- Context menu and sheets ----------------------------------------------------------

    private IIntoElement RenderMenu(ContextMenu menu, Theme theme, Context<ExplorerView> cx)
    {
        bool single = Folder.SelectedCount == 1;
        Div Item(string id, string label, string icon, bool enabled, Action<ExplorerView, Window, Context<ExplorerView>> action, bool destructive = false) =>
            Div()
                .WithId(id)
                .Flex()
                .FlexRow()
                .ItemsCenter()
                .Gap(Px(8))
                .H(Px(24))
                .Px(Px(8))
                .Rounded(Px(Theme.RadiusSmall))
                .TextColor(enabled ? (destructive ? theme.Red : theme.Text) : theme.TertiaryText)
                .When(enabled, d => d
                    .Hover(s => s.Bg(theme.Accent).TextColor(theme.OnAccent))
                    .OnClick(cx.Listener<ClickEvent>((v, _, w, c) =>
                    {
                        v.Menu = null;
                        action(v, w, c);
                        c.Notify();
                    })))
                .Child(Icon(icon, 14, enabled ? (destructive ? theme.Red : theme.SecondaryText) : theme.TertiaryText))
                .Child(label);

        Div Separator() => Div().H(Px(1)).Mx(Px(8)).My(Px(4)).Bg(theme.Separator);

        Div list = Div()
            .WithId("context-menu")
            .Flex()
            .FlexCol()
            .MinW(Px(210))
            .P(Px(5))
            .Bg(theme.Surface)
            .Rounded(Px(Theme.RadiusLarge))
            .Border1()
            .BorderColor(theme.Separator)
            .Shadow(theme.PopoverShadow)
            .TextSize(Px(Theme.TextBody))
            .FontFamily(Theme.FontFamily)
            .OnMouseDownOut(cx.Listener<MouseDownEvent>((v, _, _, c) => v.CloseMenu(c)));

        if (menu.OnItems && Folder.SelectedCount > 0)
        {
            list = list
                .Child(Item("menu-open", "Open", Icons.Open, true, (v, _, c) => v.OpenSelection(c)))
                .Child(Separator())
                .Child(Item("menu-rename", "Rename", Icons.Pencil, single, (v, w, c) => v.StartRename(w, c)))
                .Child(Item("menu-copy-path", single ? "Copy Path" : "Copy Paths", Icons.Copy, true, (v, _, c) => v.CopySelectedPaths(c)))
                .Child(Separator())
                .Child(Item("menu-trash", "Move to Trash", Icons.Trash, true, (v, _, c) => v.TrashSelection(c)))
                .Child(Item("menu-delete", "Delete Immediately…", Icons.Trash, true, (v, _, c) => v.ConfirmDeleteSelection(c), destructive: true));
        }
        else
        {
            list = list
                .Child(Item("menu-new-folder", "New Folder", Icons.FolderPlus, LoadError is null, (v, w, c) => v.CreateFolder(w, c)))
                .Child(Item("menu-copy-path", "Copy Path", Icons.Copy, true, (v, _, c) => v.CopySelectedPaths(c)))
                .Child(Separator())
                .Child(Item("menu-refresh", "Refresh", Icons.Refresh, true, (v, _, c) => v.Refresh(c)))
                .Child(Item("menu-view", Mode == ViewMode.List ? "View as Icons" : "View as List", Mode == ViewMode.List ? Icons.Grid : Icons.List, true,
                    (v, _, c) => v.SetMode(v.Mode == ViewMode.List ? ViewMode.Icons : ViewMode.List, c)));
        }

        return Deferred(Anchored().Position(menu.Position).SnapToWindowWithMargin(Edges<Pixels>.All(Px(8))).Child(list)).WithPriority(1);
    }

    private IIntoElement RenderSheet(Sheet sheet, Theme theme, Context<ExplorerView> cx)
    {
        Div buttons = Div().Flex().FlexRow().JustifyEnd().Gap(Px(8)).Pt(Px(4));
        if (sheet.CancelLabel is { } cancel)
        {
            buttons = buttons.Child(PushButton("sheet-cancel", cancel, theme, ButtonStyle.Plain, cx.Listener<ClickEvent>((v, _, w, c) => v.CancelSheet(w, c))));
        }
        buttons = buttons.Child(PushButton("sheet-confirm", sheet.ConfirmLabel, theme, sheet.Destructive ? ButtonStyle.Destructive : ButtonStyle.Default,
            cx.Listener<ClickEvent>((v, _, w, c) => v.ConfirmSheet(w, c))));

        Div card = Div()
            .WithId("sheet")
            .Flex()
            .FlexCol()
            .Gap(Px(8))
            .W(Px(340))
            .P(Px(20))
            .Bg(theme.Surface)
            .Rounded(Px(Theme.RadiusLarge))
            .Border1()
            .BorderColor(theme.Separator)
            .Shadow(theme.PopoverShadow)
            .KeyContext(ExplorerKeys.DialogContext)
            .TrackFocus(DialogFocus)
            .OnAction(cx.Listener<DialogConfirm>((v, _, w, c) => v.ConfirmSheet(w, c)))
            .OnAction(cx.Listener<DialogCancel>((v, _, w, c) => v.CancelSheet(w, c)))
            .Child(Icon(sheet.Destructive ? Icons.Trash : Icons.Info, 28, sheet.Destructive ? theme.Red : theme.Accent))
            .Child(Div().FontWeight(FontWeight.Semibold).Child(sheet.Title))
            .Child(Div().TextSize(Px(Theme.TextSmall)).TextColor(theme.SecondaryText).Child(sheet.Message))
            .Child(buttons);

        return Deferred(
                Div()
                    .WithId("sheet-overlay")
                    .Absolute()
                    .Inset0()
                    .Flex()
                    .FlexCol()
                    .ItemsCenter()
                    .Pt(Px(Theme.TitlebarHeight + 24))
                    .Occlude()
                    .Child(card))
            .WithPriority(2);
    }
}
