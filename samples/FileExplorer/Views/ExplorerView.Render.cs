using Gpui.Samples.FileExplorer.Model;

namespace Gpui.Samples.FileExplorer;

/// <summary>The window: frame, toolbar (macOS) or tabs, address bar and command bar (Windows 11), and the body.</summary>
public sealed partial class ExplorerView
{
    // ---- Metrics (from the theme; the list and grid are the app's own widgets) -------------

    public static float RowHeightFor(Theme theme) => theme.Metrics.RowHeight;
    public static float HeaderHeightFor(Theme theme) => theme.Metrics.ControlHeight + (theme.IsWindows ? 0 : 2);
    public static float PreviewWidthFor(Theme theme) => theme.Metrics.SidebarWidth + 44;
    public static float StatusHeightFor(Theme theme) => theme.IsWindows ? theme.Metrics.SmallControlHeight + 4 : theme.Metrics.ControlHeight;
    public static float TileWidthFor(Theme theme) => theme.IsWindows ? 104 : 112;
    public static float TileHeightFor(Theme theme) => theme.IsWindows ? 112 : 118;
    /// <summary>Height of the Windows address row (navigation buttons, address bar, search).</summary>
    public static float AddressRowHeightFor(Theme theme) => theme.Metrics.ControlHeight + 12;
    /// <summary>Height of the macOS tab bar, shown with two or more tabs.</summary>
    public static float MacTabBarHeightFor(Theme theme) => theme.Metrics.ControlHeight + 2;

    /// <summary>Top of the content area (below the toolbar rows) in window coordinates.</summary>
    public float ContentTop(Theme theme) => theme.IsWindows
        ? theme.Metrics.TitlebarHeight + AddressRowHeightFor(theme) + theme.Metrics.ToolbarHeight + 1
        : theme.Metrics.ToolbarHeight + 1 + (Tabs.Count > 1 ? MacTabBarHeightFor(theme) + 1 : 0);

    private ToolbarMenu _dismissedMenu;
    private Point<Pixels> _dismissedAt;

    /// <summary>Records the element's bounds under <paramref name="key"/> when bounds are recorded (tests).</summary>
    private Div Probe(Div div, string key)
    {
        if (!_options.RecordBounds)
        {
            return div;
        }
        Dictionary<string, Bounds<Pixels>> probes = Probes;
        return div.Child(Canvas((bounds, _, _) => probes[key] = bounds).Absolute().Top(Px(0)).Left(Px(0)).Right(Px(0)).Bottom(Px(0)));
    }

    public IIntoElement Render(Window window, Context<ExplorerView> cx)
    {
        Theme theme = Theme.For(window);
        if ((ActiveSheet is not null || PendingConflict is not null) && !DialogFocus.IsFocused(window))
        {
            window.Focus(DialogFocus);
        }
        float sidebar = theme.Metrics.SidebarWidth;
        float contentWidth = window.ViewportSize.Width.Value - sidebar - (ShowPreview ? PreviewWidthFor(theme) : 0);
        _gridColumns = Math.Max(1, (int)((contentWidth - 16) / TileWidthFor(theme)));
        Columns columns = new(Date: contentWidth >= 520, Size: contentWidth >= 400, Kind: contentWidth >= (theme.IsWindows ? 600 : 660));
        string placeholder = theme.IsWindows ? "Search " + DisplayName(CurrentPath) : "Search";
        if (Search.Read(cx.App).Placeholder != placeholder)
        {
            Search.Update(cx, (field, _) => field.Placeholder = placeholder);
        }

        Div main = Div()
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
            .Child(RenderStatusBar(theme, cx));

        Div body = Div()
            .Flex()
            .FlexRow()
            .SizeFull()
            .MinH0()
            .Child(RenderSidebar(window, theme, cx))
            .Child(main);

        IIntoElement toolbar = theme.IsWindows ? RenderWindowsBars(window, theme, cx) : RenderMacToolbar(window, theme, cx);
        Div frame = WindowChrome.Frame(window, cx.App, theme, theme.IsWindows ? body : WindowChrome.ContentLayer(theme, body), toolbar)
            .KeyContext(ExplorerKeys.RootContext)
            .OnAction(cx.Listener<GoBack>((v, _, _, c) => v.GoBack(c)))
            .OnAction(cx.Listener<GoForward>((v, _, _, c) => v.GoForward(c)))
            .OnAction(cx.Listener<GoUp>((v, _, _, c) => v.GoUp(c)))
            .OnAction(cx.Listener<NewFolder>((v, _, w, c) => v.CreateFolder(w, c)))
            .OnAction(cx.Listener<FocusSearch>((v, _, w, c) =>
            {
                w.Focus(v.Search.Read(c.App).FocusHandle);
                v.Search.Update(c, (f, fc) => f.SelectAll(fc));
            }))
            .OnAction(cx.Listener<ShowAsList>((v, _, _, c) => v.SetMode(ViewMode.List, c)))
            .OnAction(cx.Listener<ShowAsIcons>((v, _, _, c) => v.SetMode(ViewMode.Icons, c)))
            .OnAction(cx.Listener<TogglePreview>((v, _, _, c) => v.SetShowPreview(!v.ShowPreview, c)))
            .OnAction(cx.Listener<ToggleHiddenFiles>((v, _, _, c) => v.ToggleHidden(c)))
            .OnAction(cx.Listener<RefreshFolder>((v, _, _, c) => v.Refresh(c)))
            .OnAction(cx.Listener<NewTab>((v, _, _, c) => v.OpenTab(null, c)))
            .OnAction(cx.Listener<CloseTab>((v, _, w, c) => v.CloseTab(v.ActiveTabIndex, w, c)))
            .OnAction(cx.Listener<NextTab>((v, _, _, c) => v.ActivateTab(v.ActiveTabIndex + 1, c)))
            .OnAction(cx.Listener<PreviousTab>((v, _, _, c) => v.ActivateTab(v.ActiveTabIndex - 1, c)))
            .OnAction(cx.Listener<EditAddress>((v, _, w, c) => v.StartEditingAddress(w, c)))
            .OnAction(cx.Listener<UndoOperation>((v, _, _, c) => v.UndoLast(c)));

        if (Menu is { } menu)
        {
            frame = frame.Child(RenderContextMenu(menu, theme, cx));
        }
        if (ActiveSheet is { } sheet)
        {
            frame = frame.Child(Controls.Sheet("sheet", theme, DialogFocus, sheet.Spec,
                (w, app) => cx.WeakEntity.Update(app, (v, c) => v.ConfirmSheet(w, c)),
                sheet.Spec.CancelLabel is null ? null : (w, app) => cx.WeakEntity.Update(app, (v, c) => v.CancelSheet(w, c))));
        }
        if (PendingConflict is { } conflict)
        {
            frame = frame.Child(RenderConflictDialog(conflict, theme, cx));
        }
        return frame;
    }

    internal void ToggleHidden(Context<ExplorerView> cx)
    {
        bool show = !Folder.ShowHidden;
        foreach (ExplorerTab tab in Tabs)
        {
            tab.Folder.SetShowHidden(show);
        }
        OpenToolbarMenu = ToolbarMenu.None;
        Flash(show ? "Showing hidden files" : "Hiding hidden files", cx);
        AfterSelectionChange(cx);
    }

    // ---- Drop targets ---------------------------------------------------------------------

    /// <summary>
    /// Makes <paramref name="div"/> take dropped files into <paramref name="folder"/>: items dragged in the app (moved, or
    /// copied across volumes) and files from the OS file manager (copied, moved with Shift). Highlighted while a valid drag is over it.
    /// </summary>
    private Div DropTarget(Div div, string folder, Theme theme, Context<ExplorerView> cx, Hsla? highlight = null)
    {
        Hsla fill = highlight ?? theme.Accent.Opacity(theme.IsDark ? 0.3f : 0.18f);
        return div
            .CanDrop((value, _, _) => value switch
            {
                DraggedFiles files => CanDropInto(files.Paths, folder),
                ExternalPaths external => external.Paths.Count > 0 && !external.Paths.Any(p => FileTransfer.IsInsideItself(p, folder)),
                _ => false,
            })
            .DragOver<DraggedFiles>(s => s.Bg(fill))
            .DragOver<ExternalPaths>(s => s.Bg(fill))
            .OnDrop<DraggedFiles>((files, w, app) =>
            {
                w.StopPropagation();
                cx.WeakEntity.Update(app, (v, c) => v.DropFiles(files, folder, w.Modifiers, c));
            })
            .OnDrop<ExternalPaths>((files, w, app) =>
            {
                w.StopPropagation();
                cx.WeakEntity.Update(app, (v, c) => v.DropExternal(files, folder, w.Modifiers, c));
            });
    }

    // ---- Toolbar menus --------------------------------------------------------------------

    private Action<ClickEvent, Window, App> MenuToggle(ToolbarMenu menu, Context<ExplorerView> cx) =>
        cx.Listener<ClickEvent>((v, e, _, c) =>
        {
            if (v._dismissedMenu == menu && e.Down is { } down && down.Position == v._dismissedAt)
            {
                // This press closed the menu; don't reopen it on the release.
                v._dismissedMenu = ToolbarMenu.None;
                return;
            }
            v.ToggleToolbarMenu(menu, c);
        });

    /// <summary>A trigger with its dropdown attached under it while open.</summary>
    private Div WithDropdown(Div trigger, ToolbarMenu menu, Theme theme, Context<ExplorerView> cx)
    {
        Div host = Div().Relative().Child(trigger);
        if (OpenToolbarMenu != menu)
        {
            return host;
        }
        IReadOnlyList<MenuEntry> entries = ToolbarMenuEntries(menu, cx);
        Div list = Controls.Menu("menu-" + menu.ToString().ToLowerInvariant(), theme, entries, (w, app) => cx.WeakEntity.Update(app, (v, c) =>
        {
            v._dismissedMenu = menu;
            v._dismissedAt = w.MousePosition;
            v.CloseMenus(c);
        }), minWidth: 200);
        return host.Child(Controls.Attached(list));
    }

    private Action<Window, App> Do(Context<ExplorerView> cx, Action<ExplorerView, Window, Context<ExplorerView>> action) =>
        (w, app) => cx.WeakEntity.Update(app, (v, c) =>
        {
            v.OpenToolbarMenu = ToolbarMenu.None;
            v.Menu = null;
            action(v, w, c);
            c.Notify();
        });

    private IReadOnlyList<MenuEntry> ToolbarMenuEntries(ToolbarMenu menu, Context<ExplorerView> cx)
    {
        bool canWrite = LoadError is null;
        SortSpec sort = Folder.Sort;
        MenuEntry SortBy(SortColumn column, string label) =>
            new("sort-" + column.ToString().ToLowerInvariant(), label, Do(cx, (v, _, c) => v.SetSort(new SortSpec(column, v.Folder.Sort.Direction), c))) { Checked = sort.Column == column };
        return menu switch
        {
            ToolbarMenu.New =>
            [
                new MenuEntry("new-folder", "Folder", Do(cx, (v, w, c) => v.CreateFolder(w, c))) { Icon = Symbol.FolderPlus, Shortcut = Controls.Shortcut("Ctrl+Shift+N"), Enabled = canWrite },
                new MenuEntry("new-text", "Text Document", Do(cx, (v, w, c) => v.CreateTextFile(w, c))) { Icon = Symbol.Document, Enabled = canWrite },
            ],
            ToolbarMenu.Sort =>
            [
                SortBy(SortColumn.Name, "Name"),
                SortBy(SortColumn.DateModified, "Date modified"),
                SortBy(SortColumn.Kind, "Type"),
                SortBy(SortColumn.Size, "Size"),
                MenuEntry.Separator,
                new MenuEntry("ascending", "Ascending", Do(cx, (v, _, c) => v.SetSort(v.Folder.Sort with { Direction = SortDirection.Ascending }, c))) { Checked = sort.Direction == SortDirection.Ascending },
                new MenuEntry("descending", "Descending", Do(cx, (v, _, c) => v.SetSort(v.Folder.Sort with { Direction = SortDirection.Descending }, c))) { Checked = sort.Direction == SortDirection.Descending },
            ],
            ToolbarMenu.View =>
            [
                new MenuEntry("large-icons", "Large icons", Do(cx, (v, _, c) => v.SetMode(ViewMode.Icons, c))) { Icon = Symbol.Grid, Checked = Mode == ViewMode.Icons, Shortcut = Controls.Shortcut("Ctrl+2") },
                new MenuEntry("details", "Details", Do(cx, (v, _, c) => v.SetMode(ViewMode.List, c))) { Icon = Symbol.List, Checked = Mode == ViewMode.List, Shortcut = Controls.Shortcut("Ctrl+1") },
                MenuEntry.Separator,
                new MenuEntry("details-pane", "Details pane", Do(cx, (v, _, c) => v.SetShowPreview(!v.ShowPreview, c))) { Checked = ShowPreview, Shortcut = Controls.Shortcut("Ctrl+Shift+P") },
                new MenuEntry("hidden-items", "Hidden items", Do(cx, (v, _, c) => v.ToggleHidden(c))) { Checked = Folder.ShowHidden },
            ],
            ToolbarMenu.More =>
            [
                new MenuEntry("undo", Undo.Peek is { } op ? "Undo " + op.Name : "Undo", Do(cx, (v, _, c) => v.UndoLast(c))) { Icon = Symbol.Undo, Enabled = Undo.Count > 0, Shortcut = Controls.Shortcut("Ctrl+Z") },
                MenuEntry.Separator,
                new MenuEntry("select-all", "Select all", Do(cx, (v, _, c) =>
                {
                    v.Folder.SelectAll();
                    v.AfterSelectionChange(c);
                })) { Shortcut = Controls.Shortcut("Ctrl+A") },
                new MenuEntry("select-none", "Select none", Do(cx, (v, _, c) =>
                {
                    v.Folder.ClearSelection();
                    v.AfterSelectionChange(c);
                })),
                MenuEntry.Separator,
                new MenuEntry("new-tab", "Open in new tab", Do(cx, (v, _, c) => v.OpenTab(v.Folder.SingleSelection is { IsFolder: true } f ? f.FullPath : null, c))) { Shortcut = Controls.Shortcut("Ctrl+T") },
                new MenuEntry("copy-path", "Copy as path", Do(cx, (v, _, c) => v.CopySelectedPaths(c))) { Icon = Symbol.Link, Shortcut = Controls.Shortcut("Ctrl+Shift+C") },
                new MenuEntry("refresh", "Refresh", Do(cx, (v, _, c) => v.Refresh(c))) { Icon = Symbol.Refresh, Shortcut = "F5" },
            ],
            ToolbarMenu.None => [],
        };
    }

    // ---- macOS: unified toolbar and tab bar -----------------------------------------------

    private Div RenderMacToolbar(Window window, Theme theme, Context<ExplorerView> cx)
    {
        // Line the navigation buttons up with the content, past the sidebar, as Finder's unified toolbar does.
        float lead = theme.Metrics.SidebarWidth - WindowChrome.TrafficLightsWidth - 8 - 6;
        Div leading = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(2))
            .Child(Div().W(Px(lead)).FlexShrink0())
            .Child(Probe(Controls.IconButton("back", theme, Symbol.ChevronLeft, cx.Listener<ClickEvent>((v, _, _, c) => v.GoBack(c)),
                state: History.CanGoBack ? ControlState.Normal : ControlState.Disabled, tooltip: "Back"), "back"))
            .Child(Controls.IconButton("forward", theme, Symbol.ChevronRight, cx.Listener<ClickEvent>((v, _, _, c) => v.GoForward(c)),
                state: History.CanGoForward ? ControlState.Normal : ControlState.Disabled, tooltip: "Forward"));
        Div center = Div().Flex().FlexRow().ItemsCenter().Flex1().MinW0()
            .Child(EditingAddress ? Div().W(Px(360)).MinW0().Child(AddressField.AsView()) : RenderBreadcrumb(theme, cx));
        TextField search = Search.Read(cx.App);
        Div trailing = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(6))
            .Child(Controls.Segmented<ViewMode>("view-mode", theme, [new(ViewMode.List, null, Symbol.List), new(ViewMode.Icons, null, Symbol.Grid)], Mode,
                (mode, _, app) => cx.WeakEntity.Update(app, (v, c) => v.SetMode(mode, c))))
            .Child(WithDropdown(Controls.IconButton("sort", theme, Icons.Sort, MenuToggle(ToolbarMenu.Sort, cx), toggled: OpenToolbarMenu == ToolbarMenu.Sort, tooltip: "Sort By"), ToolbarMenu.Sort, theme, cx))
            .Child(Controls.IconButton("new-folder", theme, Symbol.FolderPlus, cx.Listener<ClickEvent>((v, _, w, c) => v.CreateFolder(w, c)),
                state: LoadError is null ? ControlState.Normal : ControlState.Disabled, tooltip: "New Folder"))
            .Child(Controls.IconButton("toggle-preview", theme, Symbol.Sidebar, cx.Listener<ClickEvent>((v, _, _, c) => v.SetShowPreview(!v.ShowPreview, c)),
                toggled: ShowPreview, tooltip: ShowPreview ? "Hide Preview" : "Show Preview"))
            .Child(Div().W(Px(search.Content.Length > 0 || search.FocusHandle.IsFocused(window) ? 200 : 168)).Child(Search.AsView()));
        Div toolbar = WindowChrome.Toolbar(window, cx.App, theme, DisplayName(CurrentPath), leading, center, trailing);
        if (Tabs.Count < 2)
        {
            return toolbar;
        }
        return Div().Flex().FlexCol().WFull().FlexShrink0().Child(toolbar).Child(RenderMacTabBar(theme, cx));
    }

    /// <summary>Finder's tab bar: equal-width tabs (the active one lighter), close buttons on hover, and a + at the end.</summary>
    private Div RenderMacTabBar(Theme theme, Context<ExplorerView> cx)
    {
        Hsla bar = theme.IsDark ? Theme.FromHex(0x000000, 0.25f) : Theme.FromHex(0x000000, 0.07f);
        Div strip = Div()
            .WithId("tab-bar")
            .Flex()
            .FlexRow()
            .ItemsStretch()
            .H(Px(MacTabBarHeightFor(theme)))
            .FlexShrink0()
            .WFull()
            .Bg(theme.WindowBackground)
            .BorderB1()
            .BorderColor(theme.Separator);
        Div tabs = Div().Flex().FlexRow().Flex1().MinW0().Bg(bar);
        for (int i = 0; i < Tabs.Count; i++)
        {
            ExplorerTab tab = Tabs[i];
            bool active = i == _activeTab;
            int index = i;
            string group = "tab-" + tab.Id;
            Div item = Div()
                .WithId(ElementId.Named("tab", (ulong)tab.Id))
                .Group(group)
                .Relative()
                .Flex()
                .FlexRow()
                .ItemsCenter()
                .JustifyCenter()
                .Flex1()
                .MinW0()
                .Px(Px(24))
                .TextSize(Px(theme.Metrics.CaptionText + 1))
                .TextColor(active ? theme.Text : theme.SecondaryText)
                .When(i > 0, d => d.BorderL1().BorderColor(theme.Separator))
                .When(active, d => d.Bg(theme.WindowBackground).FontWeight(FontWeight.Medium))
                .When(!active, d => d.Hover(s => s.Bg(theme.RowHover)))
                .OnClick(cx.Listener<ClickEvent>((v, _, _, c) => v.ActivateTab(index, c)))
                .Child(Div().Truncate().Child(DisplayName(tab.CurrentPath)))
                .Child(Div()
                    .WithId("close")
                    .Absolute()
                    .Left(Px(6))
                    .Top(Px(0))
                    .Bottom(Px(0))
                    .Flex()
                    .ItemsCenter()
                    .Child(Div()
                        .WithId("close-button")
                        .Flex()
                        .ItemsCenter()
                        .JustifyCenter()
                        .Size(Px(16))
                        .Rounded(Px(theme.Metrics.SmallRadius - 1))
                        .Opacity(0)
                        .GroupHover(group, s => s.Opacity(1))
                        .Hover(s => s.Bg(theme.RowHover))
                        .OnClick(cx.Listener<ClickEvent>((v, _, w, c) => v.CloseTab(index, w, c)))
                        .Child(Controls.Icon(Symbol.Close, theme.SecondaryText, 10))));
            tabs = tabs.Child(Probe(DropTarget(item, tab.CurrentPath, theme, cx), "tab-" + i));
        }
        return strip.Child(tabs).Child(
            Div().Flex().ItemsCenter().JustifyCenter().W(Px(MacTabBarHeightFor(theme))).Bg(bar).BorderL1().BorderColor(theme.Separator)
                .Child(Controls.IconButton("new-tab", theme, Symbol.Plus, cx.Listener<ClickEvent>((v, _, _, c) => v.OpenTab(null, c)), ControlSize.Small, tooltip: "New Tab")));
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
        bool win = theme.IsWindows;
        IReadOnlyList<(string Name, string Path)> segments = BreadcrumbSegments();
        int maxShown = win ? 6 : 4;
        int first = Math.Max(0, segments.Count - maxShown);
        Div crumb = Div().WithId("breadcrumb").Flex().FlexRow().ItemsCenter().MinW0().Gap(Px(win ? 0 : 1)).OverflowHidden();
        Hsla chevron = win ? theme.SecondaryText : theme.TertiaryText;
        if (first > 0)
        {
            crumb = crumb.Child(Div().Px(Px(4)).TextColor(theme.TertiaryText).Child("…")).Child(Controls.Icon(Symbol.ChevronRight, chevron, 10));
        }
        for (int i = first; i < segments.Count; i++)
        {
            (string name, string path) = segments[i];
            bool last = i == segments.Count - 1;
            bool isHome = NavigationHistory.PathsEqual(path, Home);
            if (i > first)
            {
                crumb = crumb.Child(Div().Px(Px(win ? 2 : 0)).Child(Controls.Icon(Symbol.ChevronRight, chevron, 10)));
            }
            Div segment = Div()
                .WithId(i)
                .Flex()
                .FlexRow()
                .ItemsCenter()
                .Gap(Px(5))
                .H(Px(win ? theme.Metrics.ControlHeight - 8 : theme.Metrics.SmallControlHeight + 2))
                .Px(Px(6))
                .MinW0()
                .When(!last, d => d.FlexShrink())
                .FlexShrink0()
                .Rounded(Px(theme.Metrics.SmallRadius))
                .Hover(s => s.Bg(theme.RowHover))
                .OnMouseDown(MouseButton.Left, (_, w, _) => w.StopPropagation())
                .OnClick(cx.Listener<ClickEvent>((v, _, _, c) =>
                {
                    if (!NavigationHistory.PathsEqual(path, v.CurrentPath))
                    {
                        v.Navigate(path, HistoryStep.Record, ChildOf(path, v.CurrentPath), c);
                    }
                }))
                .When(isHome && !win, d => d.Child(Controls.Icon(Symbol.Home, last ? theme.Text : theme.SecondaryText, 14)))
                .Child(
                    Div()
                        .Truncate()
                        .TextColor(last || win ? theme.Text : theme.SecondaryText)
                        .When(last && !win, d => d.FontWeight(FontWeight.Semibold))
                        .Child(name));
            crumb = crumb.Child(Probe(DropTarget(segment, path, theme, cx), "crumb-" + i));
        }
        return crumb;
    }

    // ---- Windows 11: tabs in the caption row, address row, command bar --------------------

    private Div RenderWindowsBars(Window window, Theme theme, Context<ExplorerView> cx) =>
        Div()
            .Flex()
            .FlexCol()
            .WFull()
            .FlexShrink0()
            .Child(WindowChrome.Titlebar(window, cx.App, theme, RenderWindowsTabs(theme, cx), separator: false))
            .Child(RenderAddressRow(window, theme, cx))
            .Child(RenderCommandBar(theme, cx));

    /// <summary>File Explorer's tabs (Edge-style): rounded on top, the active one joins the bars below; + opens another.</summary>
    private Div RenderWindowsTabs(Theme theme, Context<ExplorerView> cx)
    {
        float height = theme.Metrics.TitlebarHeight - 4;
        Div strip = Div().Flex().FlexRow().ItemsEnd().H(Px(theme.Metrics.TitlebarHeight)).MinW0().Ml(Px(-8)).Gap(Px(2));
        for (int i = 0; i < Tabs.Count; i++)
        {
            ExplorerTab tab = Tabs[i];
            bool active = i == _activeTab;
            int index = i;
            Div item = Div()
                .WithId(ElementId.Named("tab", (ulong)tab.Id))
                .Relative()
                .Flex()
                .FlexRow()
                .ItemsCenter()
                .Gap(Px(10))
                .W(Px(220))
                .MinW(Px(96))
                .FlexShrink()
                .H(Px(height))
                .Pl(Px(12))
                .Pr(Px(6))
                .RoundedT(Px(theme.Metrics.CardRadius))
                .TextSize(Px(theme.Metrics.CaptionText))
                .TextColor(theme.Text)
                .When(active, d => d.Bg(theme.Surface).Shadow([new BoxShadow(theme.IsDark ? Theme.FromHex(0x000000, 0.3f) : Theme.FromHex(0x000000, 0.08f), new Point<Pixels>(Px(0), Px(0)), Px(1), Px(0))]))
                .When(!active, d => d.Hover(s => s.Bg(theme.RowHover)))
                .OnMouseDown(MouseButton.Left, (_, w, _) => w.StopPropagation())
                .OnClick(cx.Listener<ClickEvent>((v, _, _, c) => v.ActivateTab(index, c)))
                .Child(Controls.Icon(Icons.Folder, TypeColor(FileType.Folder, theme), 16))
                .Child(Div().Flex1().MinW0().Truncate().Child(DisplayName(tab.CurrentPath)))
                .Child(Controls.IconButton("close", theme, Symbol.Close, cx.Listener<ClickEvent>((v, _, w, c) => v.CloseTab(index, w, c)), ControlSize.Small, tooltip: "Close tab"));
            if (!active && i + 1 != _activeTab && i + 1 < Tabs.Count)
            {
                item = item.Child(Div().Absolute().Right(Px(-2)).Top(Px(8)).Bottom(Px(8)).W(Px(1)).Bg(theme.Separator));
            }
            strip = strip.Child(Probe(DropTarget(item, tab.CurrentPath, theme, cx), "tab-" + i));
        }
        return strip.Child(Div().Flex().ItemsCenter().H(Px(height)).Pl(Px(4))
            .Child(Controls.IconButton("new-tab", theme, Symbol.Plus, cx.Listener<ClickEvent>((v, _, _, c) => v.OpenTab(null, c)), ControlSize.Small, tooltip: "New tab")));
    }

    private Div RenderAddressRow(Window window, Theme theme, Context<ExplorerView> cx)
    {
        Div address;
        if (EditingAddress)
        {
            address = Div().Flex1().MinW0().Child(AddressField.AsView());
        }
        else
        {
            address = Div()
                .WithId("address")
                .Flex()
                .FlexRow()
                .ItemsCenter()
                .Gap(Px(6))
                .Flex1()
                .MinW0()
                .H(Px(theme.Metrics.ControlHeight))
                .Pl(Px(10))
                .Pr(Px(4))
                .Rounded(Px(theme.Metrics.ControlRadius))
                .Bg(theme.Input)
                .Border1()
                .BorderColor(theme.Border)
                .Hover(s => s.Bg(theme.ControlHover))
                .Cursor(CursorStyle.IBeam)
                .OnClick(cx.Listener<ClickEvent>((v, _, w, c) => v.StartEditingAddress(w, c)))
                .Child(Controls.Icon(Icons.Folder, TypeColor(FileType.Folder, theme), 16))
                .Child(Controls.Icon(Symbol.ChevronRight, theme.SecondaryText, 10))
                .Child(Div().Flex().Flex1().MinW0().Child(RenderBreadcrumb(theme, cx)));
        }
        return Div()
            .WithId("address-row")
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(4))
            .H(Px(AddressRowHeightFor(theme)))
            .FlexShrink0()
            .WFull()
            .Px(Px(8))
            .Bg(theme.Surface)
            .Child(Probe(Controls.IconButton("back", theme, Symbol.ChevronLeft, cx.Listener<ClickEvent>((v, _, _, c) => v.GoBack(c)),
                state: History.CanGoBack ? ControlState.Normal : ControlState.Disabled, tooltip: "Back (Alt+Left Arrow)"), "back"))
            .Child(Controls.IconButton("forward", theme, Symbol.ChevronRight, cx.Listener<ClickEvent>((v, _, _, c) => v.GoForward(c)),
                state: History.CanGoForward ? ControlState.Normal : ControlState.Disabled, tooltip: "Forward (Alt+Right Arrow)"))
            .Child(Controls.IconButton("up", theme, Symbol.ChevronUp, cx.Listener<ClickEvent>((v, _, _, c) => v.GoUp(c)),
                state: CanGoUp ? ControlState.Normal : ControlState.Disabled, tooltip: "Up to parent folder (Alt+Up Arrow)"))
            .Child(Controls.IconButton("refresh", theme, Symbol.Refresh, cx.Listener<ClickEvent>((v, _, _, c) => v.Refresh(c)), tooltip: "Refresh (F5)").Mr(Px(4)))
            .Child(address)
            .Child(Div().W(Px(Math.Clamp(window.ViewportSize.Width.Value * 0.22f, 180, 300))).FlexShrink0().Ml(Px(4)).Child(Search.AsView()));
    }

    /// <summary>File Explorer's command bar: New, the clipboard and file commands, Sort, View, more, and the Details pane toggle.</summary>
    private Div RenderCommandBar(Theme theme, Context<ExplorerView> cx)
    {
        bool any = Folder.SelectedCount > 0 && RenamingPath is null;
        ControlState selection = any ? ControlState.Normal : ControlState.Disabled;
        ControlState single = Folder.SelectedCount == 1 ? ControlState.Normal : ControlState.Disabled;
        Div Dropdown(string id, string label, IconSource icon, ToolbarMenu menu) =>
            WithDropdown(
                Probe(Controls.Button(id, theme, label, MenuToggle(menu, cx), icon, ButtonKind.Toolbar)
                    .When(OpenToolbarMenu == menu, d => d.Bg(theme.RowHover))
                    .Child(Controls.Icon(Symbol.ChevronDown, theme.SecondaryText, 10).Ml(Px(2))), id + "-button"),
                menu, theme, cx);
        Div Command(string id, IconSource icon, string tooltip, ControlState state, Action<ExplorerView, Window, Context<ExplorerView>> action) =>
            Probe(Controls.IconButton(id, theme, icon, cx.Listener<ClickEvent>((v, _, w, c) => action(v, w, c)), state: state, tooltip: tooltip), id);

        return Div()
            .WithId("command-bar")
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(4))
            .H(Px(theme.Metrics.ToolbarHeight))
            .FlexShrink0()
            .WFull()
            .Px(Px(12))
            .Bg(theme.Surface)
            .BorderB1()
            .BorderColor(theme.Separator)
            .Child(Dropdown("new", "New", Icons.New, ToolbarMenu.New))
            .Child(Controls.Separator(theme, Orientation.Vertical, 20).Mx(Px(4)))
            .Child(Command("cut", Icons.Cut, "Cut (Ctrl+X)", selection, (v, _, c) => v.PutSelectionOnClipboard(TransferKind.Move, c)))
            .Child(Command("copy", Symbol.Copy, "Copy (Ctrl+C)", selection, (v, _, c) => v.PutSelectionOnClipboard(TransferKind.Copy, c)))
            .Child(Command("paste", Icons.Paste, "Paste (Ctrl+V)", CanPaste(cx.App) ? ControlState.Normal : ControlState.Disabled, (v, _, c) => v.Paste(false, c)))
            .Child(Command("rename", Symbol.Pencil, "Rename (F2)", single, (v, w, c) => v.StartRename(w, c)))
            .Child(Command("share", Icons.Share, "Share (copies the path)", selection, (v, _, c) => v.CopySelectedPaths(c)))
            .Child(Command("delete", Symbol.Trash, "Delete (Delete)", selection, (v, _, c) => v.TrashSelection(c)))
            .Child(Controls.Separator(theme, Orientation.Vertical, 20).Mx(Px(4)))
            .Child(Dropdown("sort", "Sort", Icons.Sort, ToolbarMenu.Sort))
            .Child(Dropdown("view", "View", Icons.View, ToolbarMenu.View))
            .Child(Controls.Separator(theme, Orientation.Vertical, 20).Mx(Px(4)))
            .Child(WithDropdown(Controls.IconButton("more", theme, Symbol.More, MenuToggle(ToolbarMenu.More, cx), tooltip: "See more"), ToolbarMenu.More, theme, cx))
            .Child(Div().Flex1())
            .Child(Controls.Button("details-pane", theme, "Details", cx.Listener<ClickEvent>((v, _, _, c) => v.SetShowPreview(!v.ShowPreview, c)), Icons.Details, ButtonKind.Toolbar)
                .When(ShowPreview, d => d.Bg(theme.Selection)));
    }
}
