using System.Globalization;
using Gpui.Samples.FileExplorer.Model;

namespace Gpui.Samples.FileExplorer;

/// <summary>The sidebar, the list and icon views, the preview pane, the status bar, menus and dialogs.</summary>
public sealed partial class ExplorerView
{
    private const float DateWidth = 172;
    private const float SizeWidth = 84;
    private const float KindWidth = 150;

    /// <summary>Which optional list columns fit the content width.</summary>
    private readonly record struct Columns(bool Date, bool Size, bool Kind);

    // ---- Sidebar --------------------------------------------------------------------------

    private Div RenderSidebar(Window window, Theme theme, Context<ExplorerView> cx)
    {
        Action<ClickEvent, Window, App> Go(Place place) => cx.Listener<ClickEvent>((v, _, w, c) =>
        {
            v.Navigate(place.Path, HistoryStep.Record, null, c);
            v.FocusList(w, c);
        });
        bool IsCurrent(Place place) => NavigationHistory.PathsEqual(place.Path, CurrentPath);

        Div pane = Controls.Sidebar(theme).WithId("sidebar").OverflowYScroll();
        if (!theme.IsWindows)
        {
            // Finder: Favorites and Locations, accent icons, a grey selection.
            pane = pane.Child(Controls.SectionHeader(theme, "Favorites").Px(Px(8)).Pt(Px(6)).Pb(Px(4)));
            for (int i = 0; i < Favorites.Count; i++)
            {
                Place place = Favorites[i];
                pane = pane.Child(Probe(DropTarget(Controls.NavItem($"fav-{i}", theme, place.Icon, place.Name, IsCurrent(place), Go(place)), place.Path, theme, cx), "place-" + place.Name));
            }
            pane = pane.Child(Controls.SectionHeader(theme, "Locations").Px(Px(8)).Pt(Px(14)).Pb(Px(4)));
            for (int i = 0; i < Locations.Count; i++)
            {
                Place place = Locations[i];
                pane = pane.Child(Probe(DropTarget(Controls.NavItem($"loc-{i}", theme, place.Icon, place.Name, IsCurrent(place), Go(place)), place.Path, theme, cx), "place-" + place.Name));
            }
            return pane;
        }

        // File Explorer's navigation pane: Home, the Quick access folders (pinned), then This PC with its drives.
        pane = pane.Bg(theme.Surface).BorderR1().BorderColor(theme.Separator).Px(Px(6)).Pt(Px(8)).Gap(Px(2));
        Place? home = Favorites.FirstOrDefault(p => p.Name == "Home");
        if (home is not null)
        {
            pane = pane.Child(Probe(NavPlace("fav-0", theme, home.Icon, theme.Accent, "Home", IsCurrent(home), Go(home), 0, null, home.Path, cx), "place-Home"));
        }
        pane = pane.Child(Div().H(Px(1)).Mx(Px(12)).My(Px(6)).Bg(theme.Separator));
        int index = 1;
        foreach (Place place in Favorites)
        {
            if (ReferenceEquals(place, home))
            {
                continue;
            }
            pane = pane.Child(Probe(NavPlace($"fav-{index++}", theme, place.Icon, PlaceColor(place, theme), place.Name, IsCurrent(place), Go(place), 0,
                Controls.Icon(Icons.Pin, theme.TertiaryText, 12), place.Path, cx), "place-" + place.Name));
        }
        pane = pane.Child(Div().H(Px(1)).Mx(Px(12)).My(Px(6)).Bg(theme.Separator));
        pane = pane.Child(NavPlace("this-pc", theme, Icons.Computer, theme.Blue, "This PC", false, null, 0, null, null, cx, expanded: true));
        for (int i = 0; i < Locations.Count; i++)
        {
            Place place = Locations[i];
            pane = pane.Child(Probe(NavPlace($"loc-{i}", theme, place.Icon, theme.SecondaryText, place.Name, IsCurrent(place), Go(place), 1, null, place.Path, cx), "place-" + place.Name));
        }
        return pane;
    }

    private static Hsla PlaceColor(Place place, Theme theme) => place.Name switch
    {
        "Desktop" => theme.Blue,
        "Documents" => theme.Blue,
        "Downloads" => theme.Green,
        "Pictures" => theme.Teal,
        "Music" => theme.Orange,
        _ => theme.Yellow,
    };

    /// <summary>
    /// A Fluent NavigationView tree item: <see cref="Controls.NavItem"/>'s look (36 px, subtle selection fill with the
    /// accent pill) plus what File Explorer's pane adds: colored folder icons, indentation, an expander chevron, and
    /// drop targets.
    /// </summary>
    private Div NavPlace(string id, Theme theme, IconSource icon, Hsla iconColor, string label, bool selected, Action<ClickEvent, Window, App>? onClick,
        int depth, IIntoElement? trailing, string? dropFolder, Context<ExplorerView> cx, bool? expanded = null)
    {
        Div item = Div()
            .WithId(id)
            .Group(id)
            .Relative()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(10))
            .H(Px(theme.Metrics.NavItemHeight - 4))
            .Pl(Px(8 + (depth * 20)))
            .Pr(Px(10))
            .Rounded(Px(theme.Metrics.SmallRadius))
            .TextColor(theme.Text)
            .WhitespaceNowrap()
            .When(selected, d => d.Bg(theme.Selection))
            .Interactive(ControlState.Normal, s => s.Bg(selected ? theme.RowHover.WithAlpha(theme.RowHover.A + (theme.Selection.A * 0.5f)) : theme.RowHover),
                s => s.Bg(theme.RowHover.Opacity(0.7f)));
        if (selected)
        {
            item = item.Child(Controls.SelectionPill(theme));
        }
        item = item
            .Child(Div().W(Px(12)).Flex().JustifyCenter().FlexShrink0().When(expanded is not null, d => d.Child(Controls.Icon(expanded == true ? Symbol.ChevronDown : Symbol.ChevronRight, theme.SecondaryText, 10))))
            .Child(Controls.Icon(icon, iconColor, 16))
            .Child(Div().Flex1().MinW0().Truncate().Child(label));
        if (trailing is not null)
        {
            item = item.Child(Div().Opacity(0).GroupHover(id, s => s.Opacity(1)).Child(trailing));
        }
        if (onClick is not null)
        {
            item = item.OnClick(onClick);
        }
        return dropFolder is null ? item : DropTarget(item, dropFolder, theme, cx);
    }

    // ---- Content --------------------------------------------------------------------------

    private Div RenderContent(Window window, Theme theme, Columns columns, Context<ExplorerView> cx)
    {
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
                if (v.Menu is not null || v.OpenToolbarMenu != ToolbarMenu.None)
                {
                    v.CloseMenus(c);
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
            .OnAction(cx.Listener<CopyFiles>((v, _, _, c) => v.PutSelectionOnClipboard(TransferKind.Copy, c)))
            .OnAction(cx.Listener<CutFiles>((v, _, _, c) => v.PutSelectionOnClipboard(TransferKind.Move, c)))
            .OnAction(cx.Listener<PasteFiles>((v, _, _, c) => v.Paste(false, c)))
            .OnAction(cx.Listener<MoveFilesHere>((v, _, _, c) => v.Paste(true, c)))
            .OnKeyDown(cx.Listener<KeyDownEvent>((v, e, w, c) => v.TypeSelect(e, w, c)))
            .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((v, e, w, c) => v.PressBackground(e, w, c)))
            .OnMouseDown(MouseButton.Right, cx.Listener<MouseDownEvent>((v, e, w, c) => v.PressBackground(e, w, c)));
        content = DropTarget(content, CurrentPath, theme, cx, theme.Accent.Opacity(0.06f));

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
        RowContext rowContext = new(theme, columns, Controls.Selection(true, window, ListFocus) == RowSelection.Selected, DateTime.Now, SelectionPayload());
        if (Mode == ViewMode.List)
        {
            area = area.Child(
                Elements.UniformList("rows", Folder.Visible.Count, (range, _, app) => BuildRows(weak, range, rowContext, app))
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
                Elements.UniformList("tiles", rows, (range, _, app) => BuildTileRows(weak, range, columnsPerRow, rowContext, app))
                    .Flex1()
                    .WFull()
                    .Pt(Px(8))
                    .TrackScroll(GridScroll))
                .Child(ScrollThumb(GridScroll, theme));
        }
        return content.Child(area);
    }

    /// <summary>What every row of one frame shares: the theme, the visible columns, focus, the clock, and the selection's drag payload.</summary>
    private sealed record RowContext(Theme Theme, Columns Columns, bool Focused, DateTime Now, DraggedFiles Selection);

    private DraggedFiles SelectionPayload() => new([.. Folder.SelectedEntries.Select(e => e.FullPath)]);

    /// <summary>A thin overlay scroll indicator (macOS overlay scrollers, Fluent's collapsed scroll bar) when the list is taller than its viewport.</summary>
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
            .W(Px(theme.IsWindows ? 3 : 6))
            .H(Px(thumb))
            .RoundedFull()
            .Bg(theme.IsWindows ? theme.TertiaryText : theme.Text.Opacity(theme.IsDark ? 0.3f : 0.25f));
    }

    private Div RenderHeader(Theme theme, Columns columns, Context<ExplorerView> cx)
    {
        bool win = theme.IsWindows;
        Div Cell(SortColumn column, string title, float? width, bool alignRight, bool separator)
        {
            bool sorted = Folder.Sort.Column == column;
            Div cell = Div()
                .WithId($"header-{column}")
                .Relative()
                .Flex()
                .FlexRow()
                .ItemsCenter()
                .Gap(Px(4))
                .HFull()
                .MinW0()
                .When(separator, d => d.BorderL1().BorderColor(theme.Separator).Pl(Px(win ? 10 : 8)))
                .When(alignRight && !win, d => d.JustifyEnd().Pr(Px(4)))
                .When(win, d => d.Hover(s => s.Bg(theme.RowHover)))
                .When(!win, d => d.Hover(s => s.TextColor(theme.Text)))
                .OnClick(cx.Listener<ClickEvent>((v, _, _, c) =>
                {
                    v.Folder.ToggleSort(column);
                    v.AfterSelectionChange(c);
                }))
                .TextColor(sorted && !win ? theme.Text : theme.SecondaryText)
                .When(sorted && !win, d => d.FontWeight(FontWeight.Medium))
                .Child(Div().Truncate().Child(title));
            if (sorted)
            {
                SvgElement arrow = Controls.Icon(Folder.Sort.Direction == SortDirection.Ascending ? Symbol.ChevronUp : Symbol.ChevronDown, theme.SecondaryText, win ? 8 : 10);
                // Explorer puts the sort arrow above the header text, centered; Finder after it.
                cell = win ? cell.Child(Div().Absolute().Top(Px(-1)).Left(Px(0)).Right(Px(0)).Flex().JustifyCenter().Child(arrow)) : cell.Child(arrow);
            }
            return Probe(width is { } w ? cell.W(Px(w)).FlexShrink0() : cell.Flex1(), "header-" + column);
        }

        // Explorer's Details view orders the columns Name, Date modified, Type, Size; Finder's Name, Date Modified, Size, Kind.
        Div header = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .H(Px(HeaderHeightFor(theme)))
            .FlexShrink0()
            .Mx(Px(8))
            .Px(Px(win ? 12 : 6))
            .When(!win, d => d.BorderB1().BorderColor(theme.Separator))
            .TextSize(Px(theme.Metrics.CaptionText))
            .Child(Cell(SortColumn.Name, "Name", null, false, false).Pl(Px(22)))
            .When(columns.Date, d => d.Child(Cell(SortColumn.DateModified, win ? "Date modified" : "Date Modified", DateWidth, false, true)));
        return win
            ? header
                .When(columns.Kind, d => d.Child(Cell(SortColumn.Kind, "Type", KindWidth, false, true)))
                .When(columns.Size, d => d.Child(Cell(SortColumn.Size, "Size", SizeWidth, true, true)))
            : header
                .When(columns.Size, d => d.Child(Cell(SortColumn.Size, "Size", SizeWidth, true, true)))
                .When(columns.Kind, d => d.Child(Cell(SortColumn.Kind, "Kind", KindWidth, false, true)));
    }

    private static Hsla TypeColor(FileType type, Theme theme) => type switch
    {
        // Explorer's folders are manila (a file-type color, not a UI token); Finder's blue.
        FileType.Folder => theme.IsWindows ? Theme.FromHex(theme.IsDark ? 0xf3c64au : 0xf0b429u) : theme.Blue,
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

    private static Action<TEvent, Window, App> On<TEvent>(WeakEntity<ExplorerView> weak, Action<ExplorerView, TEvent, Window, Context<ExplorerView>> handler) =>
        (e, w, app) => weak.Update(app, (v, c) => handler(v, e, w, c));

    private static List<IIntoElement> BuildRows(WeakEntity<ExplorerView> weak, Range range, RowContext context, App app)
    {
        List<IIntoElement> rows = new(range.End.Value - range.Start.Value);
        if (weak.Upgrade() is not { } entity)
        {
            return rows;
        }
        ExplorerView view = entity.Read(app);
        for (int i = range.Start.Value; i < range.End.Value && i < view.Folder.Visible.Count; i++)
        {
            rows.Add(view.RenderRow(weak, i, view.Folder.Visible[i], context, app));
        }
        return rows;
    }

    /// <summary>Press, release and drag handling shared by rows and tiles; folders also take drops.</summary>
    private Div ItemInteractions(Div item, WeakEntity<ExplorerView> weak, int index, FileEntry entry, bool selected, RowContext context)
    {
        DraggedFiles payload = selected && context.Selection.Paths.Count > 0 ? context.Selection : new DraggedFiles([entry.FullPath]);
        Theme theme = context.Theme;
        item = item
            .OnMouseDown(MouseButton.Left, On<MouseDownEvent>(weak, (v, e, w, c) =>
            {
                w.StopPropagation();
                v.PressItem(index, e, w, c);
            }))
            .OnMouseDown(MouseButton.Right, On<MouseDownEvent>(weak, (v, e, w, c) =>
            {
                w.StopPropagation();
                v.PressItem(index, e, w, c);
            }))
            .OnMouseUp(MouseButton.Left, (_, _, app) =>
            {
                // A release that ended a drag doesn't collapse the selection.
                if (!app.HasActiveDrag)
                {
                    weak.Update(app, (v, c) => v.ReleaseItem(index, c));
                }
            })
            .OnDrag(payload, (files, _, _, _) => DragPreview(files, entry, theme))
            .ExternalDragPayload<DraggedFiles>((files, _, _) =>
                new ExternalDragPayload.Files(new FileDragPaths(files.Paths.Select(p => (p, Directory.Exists(p))))));
        if (entry.IsFolder && weak.Upgrade() is { })
        {
            item = item
                .CanDrop((value, _, _) => value switch
                {
                    DraggedFiles files => CanDropInto(files.Paths, entry.FullPath),
                    ExternalPaths external => external.Paths.Count > 0 && !external.Paths.Any(p => FileTransfer.IsInsideItself(p, entry.FullPath)),
                    _ => false,
                })
                .DragOver<DraggedFiles>(s => s.Bg(theme.Accent.Opacity(theme.IsDark ? 0.35f : 0.2f)))
                .DragOver<ExternalPaths>(s => s.Bg(theme.Accent.Opacity(theme.IsDark ? 0.35f : 0.2f)))
                .OnDrop<DraggedFiles>((files, w, app) =>
                {
                    w.StopPropagation();
                    weak.Update(app, (v, c) => v.DropFiles(files, entry.FullPath, w.Modifiers, c));
                })
                .OnDrop<ExternalPaths>((files, w, app) =>
                {
                    w.StopPropagation();
                    weak.Update(app, (v, c) => v.DropExternal(files, entry.FullPath, w.Modifiers, c));
                });
        }
        return item;
    }

    /// <summary>What follows the pointer during a drag: the item's icon and name, or a count badge for several.</summary>
    private static Div DragPreview(DraggedFiles files, FileEntry entry, Theme theme)
    {
        Div preview = Controls.Popover(theme)
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(8))
            .Px(Px(10))
            .Py(Px(6))
            .Rounded(Px(theme.Metrics.ControlRadius))
            .Opacity(0.92f)
            .Child(Controls.Icon(FileTypes.IconPath(entry.Type), TypeColor(entry.Type, theme), 16))
            .Child(Div().MaxW(Px(220)).Truncate().Child(files.Paths.Count == 1 ? entry.Name : Formatting.Items(files.Paths.Count)));
        if (files.Paths.Count > 1)
        {
            preview = preview.Child(Div().Px(Px(6)).H(Px(18)).Flex().ItemsCenter().RoundedFull().Bg(theme.Red).TextColor(Hsla.White)
                .TextSize(Px(11)).FontWeight(FontWeight.Semibold).Child(files.Paths.Count.ToString(CultureInfo.InvariantCulture)));
        }
        return preview;
    }

    private Div RenderRow(WeakEntity<ExplorerView> weak, int index, FileEntry entry, RowContext context, App app)
    {
        Theme theme = context.Theme;
        Columns columns = context.Columns;
        bool selected = Folder.IsSelected(entry);
        bool renaming = RenamingPath == entry.FullPath;
        RowSelection selection = !selected ? RowSelection.None : context.Focused ? RowSelection.Selected : RowSelection.SelectedInactive;
        bool solid = selection == RowSelection.Selected && !theme.IsWindows;
        Hsla text = Controls.RowText(theme, selection);
        Hsla secondary = Controls.RowSecondaryText(theme, selection);
        bool dim = entry.IsHidden || IsCut(entry.FullPath, app);
        RowStripe stripe = !theme.IsWindows && index % 2 == 1 ? RowStripe.Alternate : RowStripe.None;
        Div name = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(theme.IsWindows ? 8 : 6))
            .Flex1()
            .MinW0()
            .Child(Controls.Icon(FileTypes.IconPath(entry.Type), solid ? theme.SelectionText : TypeColor(entry.Type, theme), 16).When(dim, s => s.Opacity(0.5f)))
            .Child(renaming
                ? RenameBox(theme)
                : Div().Truncate().TextColor(text).When(dim, d => d.Opacity(0.6f)).Child(entry.Name));
        Div date = Div().W(Px(DateWidth)).FlexShrink0().Pl(Px(theme.IsWindows ? 11 : 9)).Truncate().TextColor(secondary)
            .Child(theme.IsWindows ? Formatting.WindowsDate(entry.Modified) : Formatting.Date(entry.Modified, context.Now));
        Div size = Div().W(Px(SizeWidth)).FlexShrink0().Pr(Px(4)).When(!theme.IsWindows, d => d.TextRight()).When(theme.IsWindows, d => d.Pl(Px(11))).Truncate().TextColor(secondary)
            .Child(entry.IsFolder ? (theme.IsWindows ? "" : "--") : theme.IsWindows ? Formatting.WindowsSize(entry.Size) : Formatting.Size(entry.Size));
        Div kind = Div().W(Px(KindWidth)).FlexShrink0().Pl(Px(theme.IsWindows ? 11 : 9)).Truncate().TextColor(secondary).Child(FileTypes.Describe(entry));
        Div row = Controls.ListRow("cells", theme, selection, stripe, height: RowHeightFor(theme) - (theme.IsWindows ? 2 : 0))
            .Flex1()
            .MinW0()
            .Child(name)
            .When(columns.Date, d => d.Child(date));
        row = theme.IsWindows
            ? row.When(columns.Kind, d => d.Child(kind)).When(columns.Size, d => d.Child(size))
            : row.When(columns.Size, d => d.Child(size)).When(columns.Kind, d => d.Child(kind));
        Div line = Div().WithId(index).Flex().FlexRow().ItemsCenter().WFull().H(Px(RowHeightFor(theme))).Px(Px(8)).Child(row);
        return Probe(ItemInteractions(line, weak, index, entry, selected, context), "row-" + entry.Name);
    }

    /// <summary>The inline rename field (Finder's edit box: a surface with an accent outline; Explorer's text box with its accent underline).</summary>
    private Div RenameBox(Theme theme) =>
        Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Flex1()
            .MinW0()
            .H(Px(RowHeightFor(theme) - (theme.IsWindows ? 8 : 6)))
            .Px(Px(4))
            .Bg(theme.IsWindows ? theme.InputFocused : theme.Surface)
            .TextColor(theme.Text)
            .Rounded(Px(theme.IsWindows ? theme.Metrics.SmallRadius : 3))
            .Border1()
            .BorderColor(theme.IsWindows ? theme.Border : theme.Accent)
            .Shadow(theme.IsWindows
                ? [new BoxShadow(theme.Accent, new Point<Pixels>(Px(0), Px(-2)), Px(0), Px(0), true)]
                : Controls.FocusShadow(theme))
            .OnMouseDown(MouseButton.Left, (_, w, _) => w.StopPropagation())
            .Child(RenameField.AsView());

    private static List<IIntoElement> BuildTileRows(WeakEntity<ExplorerView> weak, Range range, int columnsPerRow, RowContext context, App app)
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
            Div line = Div().WithId(row).Flex().FlexRow().WFull().H(Px(TileHeightFor(context.Theme))).Px(Px(8));
            for (int column = 0; column < columnsPerRow; column++)
            {
                int index = (row * columnsPerRow) + column;
                if (index >= visible.Count)
                {
                    break;
                }
                line = line.Child(view.RenderTile(weak, index, visible[index], context, app));
            }
            rows.Add(line);
        }
        return rows;
    }

    private Div RenderTile(WeakEntity<ExplorerView> weak, int index, FileEntry entry, RowContext context, App app)
    {
        Theme theme = context.Theme;
        bool win = theme.IsWindows;
        bool selected = Folder.IsSelected(entry);
        bool renaming = RenamingPath == entry.FullPath;
        bool dim = entry.IsHidden || IsCut(entry.FullPath, app);
        float tileWidth = TileWidthFor(theme);
        IIntoElement icon = FileTypes.HasImagePreview(entry)
            ? Img(ImageSource.File(entry.FullPath)).MaxW(Px(70)).MaxH(Px(64)).ObjectFit(ObjectFit.Contain).Rounded(Px(3))
            : entry.IsFolder
                ? Controls.Icon(Icons.Folder, TypeColor(FileType.Folder, theme), 64)
                : DocumentTile(entry, theme);
        Div label = renaming
            ? Div().W(Px(tileWidth - 8)).Child(RenameBox(theme))
            : Div()
                .MaxW(Px(tileWidth - 8))
                .Px(Px(5))
                .Py(Px(1))
                .Rounded(Px(theme.Metrics.SmallRadius - 1))
                .TextSize(Px(theme.Metrics.CaptionText + 1))
                .LineHeight(Px(theme.Metrics.CaptionText + 4))
                .TextCenter()
                .LineClamp(2)
                .When(selected && !win, d => d.Bg(context.Focused ? theme.Selection : theme.SelectionInactive))
                .TextColor(selected && context.Focused && !win ? theme.SelectionText : theme.Text)
                .When(dim, d => d.Opacity(0.6f))
                .Child(entry.Name);
        Div tile = Div()
            .WithId(index)
            .Relative()
            .Flex()
            .FlexCol()
            .ItemsCenter()
            .W(Px(tileWidth))
            .HFull()
            .Pt(Px(4))
            .Gap(Px(4))
            .Rounded(Px(theme.Metrics.SmallRadius))
            // Explorer selects the whole tile (a subtle fill); Finder the icon's backdrop and the name's pill.
            .When(win && selected, d => d.Bg(context.Focused ? theme.Selection : theme.SelectionInactive))
            .When(win && !selected, d => d.Hover(s => s.Bg(theme.RowHover)))
            .Child(
                Div()
                    .Flex()
                    .ItemsCenter()
                    .JustifyCenter()
                    .Size(Px(78))
                    .Rounded(Px(theme.Metrics.ControlRadius))
                    .When(selected && !win, d => d.Bg(theme.Text.Opacity(theme.IsDark ? 0.14f : 0.08f)))
                    .When(dim, d => d.Opacity(0.5f))
                    .Child(icon))
            .Child(label);
        return Probe(ItemInteractions(tile, weak, index, entry, selected, context), "tile-" + entry.Name);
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
            .Rounded(Px(theme.Metrics.SmallRadius - 1))
            .Bg(theme.IsDark ? theme.Control : theme.Surface)
            .Border1()
            .BorderColor(theme.Border)
            .Shadow(theme.ControlShadow)
            .Child(Controls.Icon(FileTypes.IconPath(entry.Type), color, 22))
            .When(entry.Extension.Length is > 0 and <= 5, d => d.Child(
                Div().TextSize(Px(8)).FontWeight(FontWeight.Bold).TextColor(color).Child(entry.Extension.ToUpperInvariant())));
    }

    // ---- Preview pane ---------------------------------------------------------------------

    private Div RenderPreview(Theme theme)
    {
        bool win = theme.IsWindows;
        float width = PreviewWidthFor(theme);
        Div pane = Div()
            .WithId("preview")
            .Flex()
            .FlexCol()
            .W(Px(width))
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
                .Child(PreviewBox(theme, Controls.Icon(Symbol.Document, theme.SecondaryText, 64), 140))
                .Child(PreviewTitle(theme, Formatting.Items(Folder.SelectedCount) + " selected"))
                .Child(InfoSection(theme, [("Total size", Formatting.Size(SelectedSize)), ("Folders", Folder.SelectedEntries.Count(e => e.IsFolder).ToString(CultureInfo.InvariantCulture))]));
        }

        FileEntry? entry = Folder.SingleSelection;
        if (entry is null)
        {
            string name = BreadcrumbSegments() is { Count: > 0 } segments ? segments[^1].Name : CurrentPath;
            return pane
                .Child(PreviewBox(theme, Controls.Icon(Icons.Folder, TypeColor(FileType.Folder, theme), 72), 140))
                .Child(PreviewTitle(theme, name))
                .Child(Div().TextSize(Px(theme.Metrics.CaptionText)).TextColor(theme.SecondaryText).Child(
                    win ? "Select a single file to get more information" : Formatting.Items(Folder.Visible.Count) + (AvailableSpace is { } space ? $", {Formatting.Size(space)} available" : "")));
        }

        DateTime now = DateTime.Now;
        IIntoElement visual;
        float height = 168;
        if (FileTypes.HasImagePreview(entry))
        {
            visual = Img(ImageSource.File(entry.FullPath)).MaxW(Px(width - 40)).MaxH(Px(height - 16)).ObjectFit(ObjectFit.Contain).Rounded(Px(theme.Metrics.SmallRadius - 1));
        }
        else if (FileTypes.HasTextPreview(entry) && PreviewText is { } text && PreviewPath == entry.FullPath)
        {
            visual = TextSnippet(text, theme);
            height = 220;
        }
        else
        {
            visual = entry.IsFolder ? Controls.Icon(Icons.Folder, TypeColor(FileType.Folder, theme), 72) : DocumentTile(entry, theme);
        }

        List<(string, string)> info =
        [
            (win ? "Type" : "Kind", FileTypes.Describe(entry)),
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
            (win ? "Date created" : "Created", win ? Formatting.WindowsDate(entry.Created) : Formatting.Date(entry.Created, now)),
            (win ? "Date modified" : "Modified", win ? Formatting.WindowsDate(entry.Modified) : Formatting.Date(entry.Modified, now)),
            (win ? "Location" : "Where", WhereText(entry)),
        ]);
        return pane
            .Child(PreviewBox(theme, visual, height))
            .Child(
                Div()
                    .Flex()
                    .FlexCol()
                    .Gap(Px(2))
                    .Child(PreviewTitle(theme, entry.Name))
                    .Child(Div().TextSize(Px(theme.Metrics.CaptionText)).TextColor(theme.SecondaryText).Child(
                        FileTypes.Describe(entry) + (entry.IsFolder ? "" : " – " + Formatting.Size(entry.Size)))))
            .Child(InfoSection(theme, info));
    }

    private static Div PreviewTitle(Theme theme, string text) =>
        theme.IsWindows
            ? Div().TextSize(Px(theme.Metrics.SubtitleText - 4)).FontWeight(FontWeight.Semibold).LineClamp(2).Child(text)
            : Div().FontWeight(FontWeight.Semibold).LineClamp(2).Child(text);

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
            .Rounded(Px(theme.Metrics.CardRadius))
            .Bg(theme.IsWindows ? theme.Recess : theme.WindowBackground.Opacity(theme.IsDark ? 0.6f : 0.55f))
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

    private static Div InfoSection(Theme theme, IEnumerable<(string Label, string Value)> rows)
    {
        bool win = theme.IsWindows;
        Div section = Div()
            .Flex()
            .FlexCol()
            .Gap(Px(win ? 8 : 5))
            .Pt(Px(10))
            .BorderT1()
            .BorderColor(theme.Separator)
            .TextSize(Px(theme.Metrics.CaptionText))
            .Child(Div().FontWeight(FontWeight.Semibold).TextColor(theme.Text).Pb(Px(2)).Child(win ? "Properties" : "Information"));
        foreach ((string label, string value) in rows)
        {
            section = section.Child(win
                // Explorer's details pane: the label above the value.
                ? Div().Flex().FlexCol().Gap(Px(1)).Child(Div().TextColor(theme.SecondaryText).Child(label)).Child(Div().Truncate().TextColor(theme.Text).Child(value))
                : Div().Flex().FlexRow().JustifyBetween().Gap(Px(12))
                    .Child(Div().FlexShrink0().TextColor(theme.SecondaryText).Child(label))
                    .Child(Div().MinW0().Truncate().TextColor(theme.Text).Child(value)));
        }
        return section;
    }

    // ---- Status bar -----------------------------------------------------------------------

    private Div RenderStatusBar(Theme theme, Context<ExplorerView> cx)
    {
        Div bar = Div()
            .WithId("status")
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(12))
            .H(Px(StatusHeightFor(theme)))
            .FlexShrink0()
            .Px(Px(12))
            .BorderT1()
            .BorderColor(theme.Separator)
            .TextSize(Px(theme.Metrics.CaptionText))
            .TextColor(theme.SecondaryText);
        if (Transfers.Count > 0)
        {
            RunningTransfer transfer = Transfers[0];
            TransferProgress progress = transfer.Progress;
            string verb = transfer.Job.Kind == TransferKind.Copy ? "Copying" : "Moving";
            string what = progress.CurrentName.Length > 0 && progress.TotalItems <= 1 ? $"“{progress.CurrentName}”" : Formatting.Items(transfer.Job.Sources.Count);
            string detail = progress.TotalBytes > 0
                ? $"{Formatting.Size(progress.BytesDone)} of {Formatting.Size(progress.TotalBytes)}"
                : $"{progress.ItemsDone} of {progress.TotalItems}";
            return bar
                .Child(Div().FlexShrink().MinW0().Truncate().Child($"{verb} {what} to “{DisplayName(transfer.Job.Destination)}”"))
                .Child(Div().W(Px(180)).FlexShrink0().Child(Controls.ProgressBar(theme, progress.Fraction)))
                .Child(Div().FlexShrink0().Child(detail + (Transfers.Count > 1 ? $" (+{Transfers.Count - 1} more)" : "")))
                .Child(Div().Flex1())
                .Child(Probe(Controls.IconButton("cancel-transfer", theme, Symbol.Close, cx.Listener<ClickEvent>((v, _, _, c) => v.CancelTransfer(transfer, c)), ControlSize.Small, tooltip: "Stop"), "cancel-transfer"));
        }
        string status = StatusMessage ?? (IsLoading && Folder.Visible.Count == 0 ? "Loading…" : StatusText());
        if (!theme.IsWindows)
        {
            return bar.JustifyCenter().Child(status);
        }
        // Explorer: the counts on the left, the view toggles on the right.
        string left = StatusMessage ?? (IsLoading && Folder.Visible.Count == 0 ? "Loading…" : WindowsStatusText());
        return bar
            .Child(Div().Flex1().MinW0().Truncate().Child(left))
            .Child(Controls.IconButton("status-details", theme, Symbol.List, cx.Listener<ClickEvent>((v, _, _, c) => v.SetMode(ViewMode.List, c)), ControlSize.Small, toggled: Mode == ViewMode.List, tooltip: "Details"))
            .Child(Controls.IconButton("status-icons", theme, Symbol.Grid, cx.Listener<ClickEvent>((v, _, _, c) => v.SetMode(ViewMode.Icons, c)), ControlSize.Small, toggled: Mode == ViewMode.Icons, tooltip: "Large icons").Ml(Px(-8)));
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

    /// <summary>Explorer's "24 items    2 items selected  1.2 MB".</summary>
    public string WindowsStatusText()
    {
        string text = Formatting.Items(Folder.Visible.Count);
        if (Folder.SelectedCount > 0)
        {
            text += Folder.SelectedCount == 1 ? "    1 item selected" : $"    {Folder.SelectedCount} items selected";
            if (Folder.SelectedEntries.All(e => !e.IsFolder))
            {
                text += "  " + Formatting.Size(SelectedSize);
            }
        }
        return text;
    }

    // ---- Context menu and dialogs ---------------------------------------------------------

    private IIntoElement RenderContextMenu(ContextMenuState menu, Theme theme, Context<ExplorerView> cx)
    {
        bool single = Folder.SelectedCount == 1;
        bool win = theme.IsWindows;
        List<MenuEntry> entries;
        if (menu.OnItems && Folder.SelectedCount > 0)
        {
            FileEntry? folder = single && Folder.SingleSelection is { IsFolder: true } f ? f : null;
            entries =
            [
                new MenuEntry("menu-open", "Open", Do(cx, (v, _, c) => v.OpenSelection(c))) { Icon = Symbol.Open, Shortcut = win ? "Enter" : null },
            ];
            if (folder is not null)
            {
                entries.Add(new MenuEntry("menu-open-tab", "Open in new tab", Do(cx, (v, _, c) => v.OpenTab(folder.FullPath, c))));
            }
            entries.AddRange(
            [
                MenuEntry.Separator,
                new MenuEntry("menu-cut", "Cut", Do(cx, (v, _, c) => v.PutSelectionOnClipboard(TransferKind.Move, c))) { Icon = Icons.Cut, Shortcut = Controls.Shortcut("Ctrl+X") },
                new MenuEntry("menu-copy", single ? "Copy" : $"Copy {Folder.SelectedCount} Items", Do(cx, (v, _, c) => v.PutSelectionOnClipboard(TransferKind.Copy, c))) { Icon = Symbol.Copy, Shortcut = Controls.Shortcut("Ctrl+C") },
                new MenuEntry("menu-paste", "Paste", Do(cx, (v, _, c) => v.Paste(false, c))) { Icon = Icons.Paste, Shortcut = Controls.Shortcut("Ctrl+V"), Enabled = CanPaste(cx.App) },
                new MenuEntry("menu-copy-path", win ? "Copy as path" : single ? "Copy Path" : "Copy Paths", Do(cx, (v, _, c) => v.CopySelectedPaths(c))) { Icon = Symbol.Link, Shortcut = Controls.Shortcut("Ctrl+Shift+C") },
                MenuEntry.Separator,
                new MenuEntry("menu-rename", "Rename", Do(cx, (v, w, c) => v.StartRename(w, c))) { Icon = Symbol.Pencil, Shortcut = "F2", Enabled = single },
                new MenuEntry("menu-trash", win ? "Delete" : "Move to Trash", Do(cx, (v, _, c) => v.TrashSelection(c))) { Icon = Symbol.Trash, Shortcut = win ? "Delete" : Controls.Shortcut("Ctrl+Backspace") },
                new MenuEntry("menu-delete", win ? "Permanently delete…" : "Delete Immediately…", Do(cx, (v, _, c) => v.ConfirmDeleteSelection(c))) { Kind = MenuEntryKind.Destructive, Shortcut = win ? "Shift+Delete" : null },
            ]);
        }
        else
        {
            entries =
            [
                new MenuEntry("menu-view", Mode == ViewMode.List ? (win ? "View as large icons" : "View as Icons") : (win ? "View as details" : "View as List"),
                    Do(cx, (v, _, c) => v.SetMode(v.Mode == ViewMode.List ? ViewMode.Icons : ViewMode.List, c))) { Icon = Mode == ViewMode.List ? Symbol.Grid : Symbol.List },
                new MenuEntry("menu-refresh", "Refresh", Do(cx, (v, _, c) => v.Refresh(c))) { Icon = Symbol.Refresh, Shortcut = win ? "F5" : null },
                MenuEntry.Separator,
                new MenuEntry("menu-paste", "Paste", Do(cx, (v, _, c) => v.Paste(false, c))) { Icon = Icons.Paste, Shortcut = Controls.Shortcut("Ctrl+V"), Enabled = CanPaste(cx.App) },
                new MenuEntry("menu-undo", Undo.Peek is { } op ? "Undo " + op.Name : "Undo", Do(cx, (v, _, c) => v.UndoLast(c))) { Icon = Symbol.Undo, Shortcut = Controls.Shortcut("Ctrl+Z"), Enabled = Undo.Count > 0 },
                MenuEntry.Separator,
                new MenuEntry("menu-new-folder", "New Folder", Do(cx, (v, w, c) => v.CreateFolder(w, c))) { Icon = Symbol.FolderPlus, Shortcut = Controls.Shortcut("Ctrl+Shift+N"), Enabled = LoadError is null },
                new MenuEntry("menu-new-tab", "New Tab", Do(cx, (v, _, c) => v.OpenTab(null, c))) { Shortcut = Controls.Shortcut("Ctrl+T") },
                new MenuEntry("menu-copy-path", "Copy Path", Do(cx, (v, _, c) => v.CopySelectedPaths(c))) { Icon = Symbol.Link },
            ];
        }
        Action<Window, App> dismiss = (_, app) => cx.WeakEntity.Update(app, (v, c) => v.CloseMenus(c));
        if (!win || !menu.OnItems || Folder.SelectedCount == 0)
        {
            return Controls.ContextMenu(menu.Position, Controls.Menu("context-menu", theme, entries, dismiss, minWidth: win ? 240 : 220));
        }
        // Windows 11's context menu: the common commands as an icon row above the list.
        Div Command(string id, IconSource icon, string tooltip, bool enabled, Action<ExplorerView, Window, Context<ExplorerView>> action)
        {
            Action<Window, App> run = Do(cx, action);
            return Probe(Controls.IconButton(id, theme, icon, (_, w, app) => run(w, app), state: enabled ? ControlState.Normal : ControlState.Disabled, tooltip: tooltip), id);
        }
        Div icons = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .JustifyBetween()
            .Px(Px(4))
            .Pb(Px(4))
            .Child(Command("context-cut", Icons.Cut, "Cut", true, (v, _, c) => v.PutSelectionOnClipboard(TransferKind.Move, c)))
            .Child(Command("context-copy", Symbol.Copy, "Copy", true, (v, _, c) => v.PutSelectionOnClipboard(TransferKind.Copy, c)))
            .Child(Command("context-rename", Symbol.Pencil, "Rename", single, (v, w, c) => v.StartRename(w, c)))
            .Child(Command("context-share", Icons.Share, "Share", true, (v, _, c) => v.CopySelectedPaths(c)))
            .Child(Command("context-delete", Symbol.Trash, "Delete", true, (v, _, c) => v.TrashSelection(c)));
        entries.RemoveAll(e => e.Id is "menu-cut" or "menu-copy" or "menu-rename" or "menu-trash");
        // The list keeps its rows but sits inside the outer flyout, which owns the dismissal.
        Div list = Controls.Menu("context-menu", theme, entries, (_, _) => { }, minWidth: 260)
            .Bg(Hsla.TransparentBlack)
            .BorderW(Px(0))
            .Shadow([])
            .P(Px(0));
        Div flyout = Controls.Popover(theme)
            .WithId("context-flyout")
            .P(Px(4))
            .OnMouseDownOut((_, w, app) => dismiss(w, app))
            .Child(icons)
            .Child(Div().H(Px(1)).Mx(Px(-4)).Mb(Px(2)).Bg(theme.Separator))
            .Child(list);
        return Controls.ContextMenu(menu.Position, flyout);
    }

    /// <summary>"Replace or keep both?" — asked when pasted or dropped items meet names already at the destination.</summary>
    private IIntoElement RenderConflictDialog(ConflictPrompt prompt, Theme theme, Context<ExplorerView> cx)
    {
        string destination = DisplayName(prompt.Job.Destination);
        string verb = prompt.Job.Kind == TransferKind.Copy ? "copying" : "moving";
        string title = prompt.Conflicts.Count == 1
            ? $"An item named “{FileTransfer.NameOf(prompt.Conflicts[0])}” already exists in “{destination}”."
            : $"{prompt.Conflicts.Count} items with the same names already exist in “{destination}”.";
        string message = prompt.Conflicts.Count == 1
            ? $"Do you want to replace it with the one you're {verb}, or keep both?"
            : $"Do you want to replace them with the ones you're {verb}, keep both, or skip them?";
        Action<Window, App> Answer(ConflictChoice? choice) => (w, app) => cx.WeakEntity.Update(app, (v, c) => v.ResolveConflict(choice, w, c));
        Div keepBoth = Controls.Button("keep-both", theme, "Keep Both", (_, w, app) => Answer(ConflictChoice.KeepBoth)(w, app), kind: ButtonKind.Primary, size: ControlSize.Large).Flex1();
        Div replace = Controls.Button("replace", theme, "Replace", (_, w, app) => Answer(ConflictChoice.Replace)(w, app), size: ControlSize.Large).Flex1();
        Div skip = Controls.Button("skip", theme, "Skip", (_, w, app) => Answer(ConflictChoice.Skip)(w, app), size: ControlSize.Large).Flex1();
        Div stop = Controls.Button("stop", theme, theme.IsWindows ? "Cancel" : "Stop", (_, w, app) => Answer(null)(w, app), size: ControlSize.Large).Flex1();
        keepBoth = Probe(keepBoth, "conflict-keep-both");
        replace = Probe(replace, "conflict-replace");
        skip = Probe(skip, "conflict-skip");
        stop = Probe(stop, "conflict-stop");
        // A ContentDialog's buttons sit side by side; a macOS alert with more than two stacks them, the default on top.
        IReadOnlyList<Div?> buttons = theme.IsWindows
            ? [keepBoth, replace, skip, stop]
            : [Div().Flex().FlexCol().Gap(Px(8)).Flex1().Child(keepBoth.WFull()).Child(replace.WFull()).Child(skip.WFull()).Child(stop.WFull())];
        return Deferred(Controls.Dialog("conflict", theme, DialogFocus, title, message, Symbol.Copy, buttons,
            Answer(ConflictChoice.KeepBoth), Answer(null))).WithPriority(2);
    }
}
