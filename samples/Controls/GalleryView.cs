namespace Gpui.Samples.Gallery;

public enum GallerySection : byte
{
    All,
    Buttons,
    Toggles,
    Inputs,
    Lists,
    Overlays,
    Indicators,
}

public sealed record CloseOverlay : IAction;

/// <summary>
/// The gallery window: a sidebar of sections, and cards showing each shared control in every state (normal, hovered,
/// pressed, focused, disabled, selected), next to live ones. The toolbar switches the style and the appearance of
/// this window (<see cref="Theme.Override"/>).
/// </summary>
public sealed class GalleryView : IRender<GalleryView>
{
    private static readonly ControlState[] s_states = [ControlState.Normal, ControlState.Hovered, ControlState.Pressed, ControlState.Focused, ControlState.Disabled];
    private static readonly string[] s_stateNames = ["Normal", "Hover", "Pressed", "Focused", "Disabled"];

    private readonly FocusHandle _focus;
    private readonly FocusHandle _sheetFocus = new();
    private readonly FocusHandle _listFocus = new();
    private readonly ScrollHandle _scroll = new();

    public GalleryView(Context<GalleryView> cx)
    {
        _focus = cx.FocusHandle();
        NameField = TextField.Create(cx.App, "Your name");
        FilledField = TextField.Create(cx.App, "Folder", "~/Documents/Projects");
        DisabledField = TextField.Create(cx.App, "Disabled");
        DisabledField.Update(cx.App, (f, _) => f.IsEnabled = false);
        SearchField = TextField.Create(cx.App, "Search", chrome: TextFieldChrome.Search);
        FilledSearch = TextField.Create(cx.App, "Search", "invoice", TextFieldChrome.Search);
        cx.Subscribe<TextField, TextFieldSubmitted>(NameField, (v, _, e, c) =>
        {
            v.Submitted = e.Text;
            c.Notify();
        }).Detach();
    }

    public Entity<TextField> NameField { get; }
    public Entity<TextField> FilledField { get; }
    public Entity<TextField> DisabledField { get; }
    public Entity<TextField> SearchField { get; }
    public Entity<TextField> FilledSearch { get; }

    public GallerySection Section { get; private set; } = GallerySection.All;
    public bool Wifi { get; private set; } = true;
    public bool Bluetooth { get; private set; }
    public CheckState Subtitles { get; private set; } = CheckState.Checked;
    public string Quality { get; private set; } = "High";
    public double Volume { get; private set; } = 0.6;
    public SliderDrag VolumeDrag { get; } = new();
    public string View { get; private set; } = "Icons";
    public int SelectedRow { get; private set; } = 1;
    public Point<Pixels>? MenuPosition { get; private set; }
    public bool SheetOpen { get; private set; }
    public string? Submitted { get; private set; }
    public string LastAction { get; private set; } = "";
    public int? PromptAnswer { get; private set; }

    public static void BindKeys(App cx) => cx.BindKeys(KeyBinding.Create("escape", new CloseOverlay(), "Gallery"));

    /// <summary>Applies a <c>--state</c>: <c>menu</c>, <c>sheet</c>, <c>prompt</c>, <c>focus</c> or a section name.</summary>
    public void ApplyState(string? state, Window window, Context<GalleryView> cx)
    {
        window.Focus(NameField.Read(cx.App).FocusHandle);
        switch (state?.ToLowerInvariant())
        {
            case "menu":
                window.Focus(_focus);
                Section = GallerySection.Overlays;
                MenuPosition = new Point<Pixels>(Px(560), Px(300));
                break;
            case "sheet":
                OpenSheet(window, cx);
                break;
            case "prompt":
                ShowPrompt(window, cx);
                break;
            case { } name when Enum.TryParse(name, ignoreCase: true, out GallerySection section):
                Section = section;
                break;
        }
        cx.Notify();
    }

    public void SetSection(GallerySection section, Context<GalleryView> cx)
    {
        Section = section;
        cx.Notify();
    }

    public void OpenSheet(Window window, Context<GalleryView> cx)
    {
        SheetOpen = true;
        window.Focus(_sheetFocus);
        cx.Notify();
    }

    private void CloseSheet(string result, Window window, Context<GalleryView> cx)
    {
        SheetOpen = false;
        LastAction = result;
        window.Focus(_focus);
        cx.Notify();
    }

    public void ShowPrompt(Window window, Context<GalleryView> cx)
    {
        Task<int> answer = window.Prompt(PromptLevel.Warning, "Replace “Report.pdf”?", "A file with the same name already exists in this folder.",
            [PromptButton.Ok("Replace"), PromptButton.Cancel()]);
        _ = cx.Spawn(async (self, acx) =>
        {
            int index = await answer;
            acx.Update(self, (v, c) =>
            {
                v.PromptAnswer = index;
                c.Notify();
            });
        });
    }

    private void Do(string what, Context<GalleryView> cx)
    {
        LastAction = what;
        cx.Notify();
    }

    public IIntoElement Render(Window window, Context<GalleryView> cx)
    {
        Theme theme = Theme.For(window);
        Div body = Div()
            .Flex()
            .FlexRow()
            .SizeFull()
            .Child(Sidebar(theme, cx))
            .Child(WindowChrome.ContentLayer(theme, Content(window, theme, cx), theme.IsWindows ? ContentCorner.RoundedTopLeft : ContentCorner.Square));
        Div frame = WindowChrome.Frame(window, cx.App, theme, body, Toolbar(window, theme, cx));
        if (MenuPosition is { } position)
        {
            frame = frame.Child(Controls.ContextMenu(position, ContextMenu(theme, cx)));
        }
        if (SheetOpen)
        {
            frame = frame.Child(Controls.Sheet("sheet", theme, _sheetFocus,
                new SheetSpec("Move “Quarterly Report” to the Trash?", "Move to Trash")
                {
                    Message = "You can restore it from the Trash until you empty it.",
                    Icon = Symbol.Trash,
                    Tone = SheetTone.Destructive,
                },
                cx.Listener<int>((v, _, w, c) => v.CloseSheet("confirmed", w, c)).Adapt(),
                cx.Listener<int>((v, _, w, c) => v.CloseSheet("cancelled", w, c)).Adapt()));
        }
        return Div()
            .WithId("gallery")
            .KeyContext("Gallery")
            .TrackFocus(_focus)
            .SizeFull()
            .OnAction(cx.Listener<CloseOverlay>((v, _, _, c) =>
            {
                v.MenuPosition = null;
                c.Notify();
            }))
            .Child(frame);
    }

    // ---- Toolbar and sidebar ------------------------------------------------------------------------------------

    private Div Toolbar(Window window, Theme theme, Context<GalleryView> cx)
    {
        Div switchers = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(8))
            .Child(Controls.Segmented<UiStyle>("style", theme,
                [new(UiStyle.MacOS, "macOS"), new(UiStyle.Windows11, "Windows 11")], theme.Style,
                (style, w, app) =>
                {
                    Theme.Override(w, style, Theme.For(w).IsDark);
                    w.Refresh();
                }))
            .Child(Controls.Segmented<bool>("appearance", theme,
                [new(false, "Light", Symbol.Sun), new(true, "Dark", Symbol.Moon)], theme.IsDark,
                (dark, w, app) =>
                {
                    Theme.Override(w, Theme.For(w).Style, dark);
                    w.Refresh();
                }));
        Div search = Div().W(Px(220)).Child(SearchField.AsView());
        return theme.IsWindows
            ? WindowChrome.Toolbar(window, cx.App, theme, "Controls",
                leading: Div().Flex().FlexRow().Gap(Px(4))
                    .Child(Controls.Button("new", theme, "New", (_, _, app) => cx.Entity.Update(app, (v, c) => v.Do("new", c)), Symbol.Plus, ButtonKind.Toolbar))
                    .Child(Controls.Button("share", theme, "Share", (_, _, app) => cx.Entity.Update(app, (v, c) => v.Do("share", c)), Symbol.Export, ButtonKind.Toolbar))
                    .Child(Controls.Separator(theme, Orientation.Vertical, 20).Mx(Px(4)))
                    .Child(Controls.IconButton("more", theme, Symbol.More, (_, _, app) => cx.Entity.Update(app, (v, c) => v.Do("more", c)), tooltip: "More")),
                center: Div(),
                trailing: Div().Flex().FlexRow().ItemsCenter().Gap(Px(8)).Child(switchers).Child(search),
                appIcon: Symbol.Palette)
            : WindowChrome.Toolbar(window, cx.App, theme, "Controls",
                leading: Div().Flex().FlexRow().Gap(Px(6))
                    .Child(Controls.Button("new", theme, null, (_, _, app) => cx.Entity.Update(app, (v, c) => v.Do("new", c)), Symbol.Plus, ButtonKind.Toolbar, tooltip: "New"))
                    .Child(Controls.Button("share", theme, null, (_, _, app) => cx.Entity.Update(app, (v, c) => v.Do("share", c)), Symbol.Export, ButtonKind.Toolbar, tooltip: "Share")),
                center: switchers,
                trailing: search);
    }

    private static (GallerySection Section, string Label, Symbol Icon)[] Sections { get; } =
    [
        (GallerySection.All, "All Controls", Symbol.Grid),
        (GallerySection.Buttons, "Buttons", Symbol.Star),
        (GallerySection.Toggles, "Toggles", Symbol.Check),
        (GallerySection.Inputs, "Inputs", Symbol.Pencil),
        (GallerySection.Lists, "Lists", Symbol.List),
        (GallerySection.Overlays, "Overlays", Symbol.Copy),
        (GallerySection.Indicators, "Indicators", Symbol.Clock),
    ];

    private Div Sidebar(Theme theme, Context<GalleryView> cx)
    {
        Div sidebar = Controls.Sidebar(theme, theme.IsWindows ? 240 : 200)
            .Child(Div().Px(Px(theme.IsWindows ? 12 : 8)).Pt(Px(theme.IsWindows ? 4 : 2)).Pb(Px(4)).Child(Controls.SectionHeader(theme, "Library")));
        foreach ((GallerySection section, string label, Symbol icon) in Sections)
        {
            GallerySection target = section;
            sidebar = sidebar.Child(Controls.NavItem(ElementId.Named("nav", (ulong)section), theme, icon, label, Section == section,
                cx.Listener<ClickEvent>((v, _, _, c) => v.SetSection(target, c)),
                section == GallerySection.Inputs ? Controls.Badge(theme, "5", theme.IsWindows ? BadgeTone.Accent : BadgeTone.Neutral) : null));
        }
        return sidebar
            .Child(Div().Flex1())
            .Child(Controls.NavItem("nav-settings", theme, Symbol.Gear, "Settings", false, null, state: ControlState.Disabled));
    }

    // ---- Content ------------------------------------------------------------------------------------------------

    private Div Content(Window window, Theme theme, Context<GalleryView> cx)
    {
        bool all = Section == GallerySection.All;
        Div grid;
        if (all)
        {
            // Two columns of cards.
            grid = Div().Flex().FlexRow().Gap(Px(16)).ItemsStart()
                .Child(Div().Flex().FlexCol().Gap(Px(16)).Flex1().MinW0()
                    .Child(Buttons(theme, cx)).Child(Inputs(theme, cx)).Child(Lists(window, theme, cx)))
                .Child(Div().Flex().FlexCol().Gap(Px(16)).Flex1().MinW0()
                    .Child(Toggles(theme, cx)).Child(Overlays(theme, cx)).Child(Indicators(window, theme)));
        }
        else
        {
            grid = Div().Flex().FlexCol().Gap(Px(16)).W(Px(640)).Child(Section switch
            {
                GallerySection.Buttons => Buttons(theme, cx),
                GallerySection.Toggles => Toggles(theme, cx),
                GallerySection.Inputs => Inputs(theme, cx),
                GallerySection.Lists => Lists(window, theme, cx),
                GallerySection.Overlays => Overlays(theme, cx),
                GallerySection.Indicators => Indicators(window, theme),
                GallerySection.All => Div(),
            });
        }
        return Div()
            .WithId("content")
            .Flex()
            .FlexCol()
            .Gap(Px(theme.IsWindows ? 20 : 16))
            .SizeFull()
            .OverflowYScroll()
            .TrackScroll(_scroll)
            .Px(Px(theme.IsWindows ? 36 : 24))
            .Py(Px(theme.IsWindows ? 24 : 20))
            .Bg(theme.IsWindows ? Hsla.TransparentBlack : theme.Surface)
            .Child(Div().Flex().FlexCol().Gap(Px(2))
                .Child(Div().TextSize(Px(theme.Metrics.TitleText)).FontWeight(FontWeight.Semibold).Child(Sections[(int)Section].Label))
                .Child(Div().TextColor(theme.SecondaryText).Child(theme.IsWindows
                    ? "Fluent 2 controls drawn from the Windows 11 tokens."
                    : "macOS controls drawn from the system color and metric tokens.")))
            .Child(grid);
    }

    private static Div Card(Theme theme, string title, float width, IIntoElement content) =>
        Controls.Card(theme)
            .WFull()
            .Gap(Px(12))
            .P(Px(16))
            .Child(Controls.SectionHeader(theme, title))
            .Child(content);

    private static Div Caption(Theme theme, string text, float width = 72) =>
        Div().W(Px(width)).FlexShrink0().TextSize(Px(theme.Metrics.CaptionText)).TextColor(theme.SecondaryText).Child(text);

    private static Div Row(params IIntoElement[] children)
    {
        Div row = Div().Flex().FlexRow().ItemsCenter().Gap(Px(10));
        foreach (IIntoElement child in children)
        {
            row = row.Child(child);
        }
        return row;
    }

    private Div Buttons(Theme theme, Context<GalleryView> cx)
    {
        Div table = Div().Flex().FlexCol().Gap(Px(10));
        Div header = Row(Caption(theme, ""));
        foreach (string name in s_stateNames)
        {
            header = header.Child(Caption(theme, name, 80));
        }
        table = table.Child(header);
        (ButtonKind Kind, string Name, string Label)[] kinds =
        [
            (ButtonKind.Bordered, "Bordered", "Button"),
            (ButtonKind.Primary, "Primary", "Save"),
            (ButtonKind.Plain, "Plain", "Plain"),
            (ButtonKind.Destructive, "Destructive", "Delete"),
            (ButtonKind.Toolbar, "Toolbar", "Share"),
        ];
        foreach ((ButtonKind kind, string name, string label) in kinds)
        {
            Div row = Row(Caption(theme, name));
            for (int i = 0; i < s_states.Length; i++)
            {
                ControlState state = s_states[i];
                row = row.Child(Div().W(Px(80)).FlexShrink0().Child(Controls.Button(ElementId.Named("button-" + name, (ulong)i), theme, label,
                    (_, _, app) => cx.Entity.Update(app, (v, c) => v.Do(name, c)), kind == ButtonKind.Toolbar ? Symbol.Export : null, kind, state: state).MinW(Px(0))));
            }
            table = table.Child(row);
        }
        table = table
            .Child(Controls.Separator(theme))
            .Child(Row(Caption(theme, "Sizes"),
                Controls.Button("size-small", theme, "Small", null, size: ControlSize.Small),
                Controls.Button("size-regular", theme, "Regular", null),
                Controls.Button("size-large", theme, "Large", null, kind: ButtonKind.Primary, size: ControlSize.Large),
                Controls.Button("with-icon", theme, "Import", null, Symbol.Import),
                Controls.Button("with-shortcut", theme, "Find", null, Symbol.Search, shortcut: Controls.Shortcut("Ctrl+F"))))
            .Child(Row(Caption(theme, "Icon"),
                Controls.IconButton("icon-normal", theme, Symbol.Trash, null, tooltip: "Delete"),
                Controls.IconButton("icon-hover", theme, Symbol.Pencil, null, state: ControlState.Hovered),
                Controls.IconButton("icon-pressed", theme, Symbol.Copy, null, state: ControlState.Pressed),
                Controls.IconButton("icon-toggled", theme, Symbol.Sidebar, null, toggled: true),
                Controls.IconButton("icon-focused", theme, Symbol.Refresh, null, state: ControlState.Focused),
                Controls.IconButton("icon-disabled", theme, Symbol.Undo, null, state: ControlState.Disabled),
                Controls.IconButton("icon-small", theme, Symbol.Close, null, ControlSize.Small)));
        return Card(theme, "Buttons", 600, table);
    }

    private Div Toggles(Theme theme, Context<GalleryView> cx)
    {
        Div content = Div().Flex().FlexCol().Gap(Px(12))
            .Child(Row(Caption(theme, "Live"),
                Controls.Toggle("wifi", theme, Wifi, cx.Listener<bool>((v, on, _, c) => { v.Wifi = on; c.Notify(); }).Adapt(), "Wi-Fi"),
                Controls.Toggle("bluetooth", theme, Bluetooth, cx.Listener<bool>((v, on, _, c) => { v.Bluetooth = on; c.Notify(); }).Adapt(), "Bluetooth")))
            .Child(Row(Caption(theme, "Off"),
                Controls.Toggle("off-hover", theme, false, null, state: ControlState.Hovered),
                Controls.Toggle("off-pressed", theme, false, null, state: ControlState.Pressed),
                Controls.Toggle("off-focused", theme, false, null, state: ControlState.Focused),
                Controls.Toggle("off-disabled", theme, false, null, state: ControlState.Disabled)))
            .Child(Row(Caption(theme, "On"),
                Controls.Toggle("on-hover", theme, true, null, state: ControlState.Hovered),
                Controls.Toggle("on-pressed", theme, true, null, state: ControlState.Pressed),
                Controls.Toggle("on-focused", theme, true, null, state: ControlState.Focused),
                Controls.Toggle("on-disabled", theme, true, null, state: ControlState.Disabled)))
            .Child(Controls.Separator(theme))
            .Child(Row(Caption(theme, "Checkbox"),
                Controls.Checkbox("subtitles", theme, Subtitles, "Subtitles", cx.Listener<int>((v, _, _, c) =>
                {
                    v.Subtitles = v.Subtitles == CheckState.Checked ? CheckState.Unchecked : CheckState.Checked;
                    c.Notify();
                }).Adapt()),
                Controls.Checkbox("check-off", theme, CheckState.Unchecked, "Off", null),
                Controls.Checkbox("check-mixed", theme, CheckState.Mixed, "Mixed", null)))
            .Child(Row(Caption(theme, ""),
                Controls.Checkbox("check-hover", theme, CheckState.Unchecked, "Hover", null, ControlState.Hovered),
                Controls.Checkbox("check-focused", theme, CheckState.Checked, "Focused", null, ControlState.Focused),
                Controls.Checkbox("check-disabled", theme, CheckState.Checked, "Disabled", null, ControlState.Disabled)))
            .Child(Row(Caption(theme, "Radio"),
                Radio(theme, "Low", cx), Radio(theme, "High", cx), Radio(theme, "Auto", cx),
                Controls.RadioButton("radio-disabled", theme, false, "Off", null, ControlState.Disabled)));
        return Card(theme, "Toggles", 520, content);
    }

    private Div Radio(Theme theme, string value, Context<GalleryView> cx) =>
        Controls.RadioButton("radio-" + value, theme, Quality == value, value, cx.Listener<int>((v, _, _, c) =>
        {
            v.Quality = value;
            c.Notify();
        }).Adapt());

    private Div Inputs(Theme theme, Context<GalleryView> cx)
    {
        Div content = Div().Flex().FlexCol().Gap(Px(12))
            .Child(Row(Caption(theme, "Focused"), Div().Flex1().Child(NameField.AsView())))
            .Child(Row(Caption(theme, "Filled"), Div().Flex1().Child(FilledField.AsView())))
            .Child(Row(Caption(theme, "Disabled"), Div().Flex1().Child(DisabledField.AsView())))
            .Child(Row(Caption(theme, "Search"), Div().Flex1().Child(FilledSearch.AsView())))
            .Child(Controls.Separator(theme))
            .Child(Row(Caption(theme, "Slider"), Div().Flex1().Child(Controls.Slider("volume", theme, VolumeDrag, Volume, 0, 1,
                (value, _, app) => cx.Entity.Update(app, (v, c) => { v.Volume = value; c.Notify(); }))),
                Div().W(Px(36)).TextRight().TextColor(theme.SecondaryText).Child($"{Math.Round(Volume * 100)}%")))
            .Child(Row(Caption(theme, "Hover"), Div().Flex1().Child(Controls.Slider("slider-hover", theme, new SliderDrag(), 0.3, 0, 1, (_, _, _) => { }, state: ControlState.Hovered))))
            .Child(Row(Caption(theme, "Disabled"), Div().Flex1().Child(Controls.Slider("slider-disabled", theme, new SliderDrag(), 0.45, 0, 1, (_, _, _) => { }, state: ControlState.Disabled))))
            .Child(Controls.Separator(theme))
            .Child(Row(Caption(theme, "Segmented"), Controls.Segmented<string>("view", theme,
                [new("Icons", "Icons", Symbol.Grid), new("List", "List", Symbol.List), new("Gallery", "Gallery", Symbol.Image)], View,
                (value, _, app) => cx.Entity.Update(app, (v, c) => { v.View = value; c.Notify(); }))))
            .Child(Row(Caption(theme, "Fill"), Div().Flex1().Child(Controls.Segmented<int>("fill", theme,
                [new(0, "Day"), new(1, "Week"), new(2, "Month"), new(3, "Year", Enabled: false)], 1, null, SegmentedWidth.Fill))))
            .Child(Row(Caption(theme, "Disabled"), Controls.Segmented<int>("seg-disabled", theme,
                [new(0, "On"), new(1, "Off")], 0, null, state: ControlState.Disabled)));
        return Card(theme, "Inputs", 520, content);
    }

    private Div Lists(Window window, Theme theme, Context<GalleryView> cx)
    {
        string[] names = ["Documents", "Downloads", "Movies", "Music", "Pictures", "Projects"];
        Div list = Div().Flex().FlexCol().Gap(Px(theme.IsWindows ? 2 : 0)).P(Px(theme.IsWindows ? 0 : 4))
            .KeyContext("GalleryList").TrackFocus(_listFocus);
        for (int i = 0; i < names.Length; i++)
        {
            int index = i;
            RowSelection selection = Controls.Selection(SelectedRow == i, window, _listFocus);
            ControlState state = i == 3 ? ControlState.Hovered : ControlState.Normal;
            list = list.Child(Controls.ListRow(ElementId.Named("row", (ulong)i), theme, selection, i % 2 == 1 ? RowStripe.Alternate : RowStripe.None, state: state)
                .Gap(Px(8))
                .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((v, _, w, c) =>
                {
                    w.Focus(v._listFocus);
                    v.SelectedRow = index;
                    c.Notify();
                }))
                .Child(Controls.Icon(Symbol.Folder, selection == RowSelection.Selected && !theme.IsWindows ? theme.SelectionText : theme.Accent, 16))
                .Child(Div().Flex1().Child(names[i] + (i == 3 ? " (hover)" : "")))
                .Child(Div().TextColor(Controls.RowSecondaryText(theme, selection)).TextSize(Px(theme.Metrics.CaptionText)).Child($"{(i + 2) * 7} items")));
        }
        Div inactive = Div().Flex().FlexCol().P(Px(theme.IsWindows ? 0 : 4))
            .Child(Controls.ListRow("inactive-row", theme, RowSelection.SelectedInactive).Gap(Px(8))
                .Child(Controls.Icon(Symbol.Document, theme.SecondaryText, 16)).Child("Inactive selection"));
        Div navs = Div().Flex().FlexCol().Gap(Px(theme.IsWindows ? 4 : 1)).W(Px(220))
            .Child(Controls.NavItem("nav-demo-home", theme, Symbol.Home, "Home", true, null))
            .Child(Controls.NavItem("nav-demo-hover", theme, Symbol.Clock, "Recent (hover)", false, null, state: ControlState.Hovered))
            .Child(Controls.NavItem("nav-demo-badge", theme, Symbol.Star, "Favorites", false, null, Controls.Badge(theme, "12")))
            .Child(Controls.NavItem("nav-demo-disabled", theme, Symbol.Trash, "Trash", false, null, state: ControlState.Disabled));
        Div content = Div().Flex().FlexRow().Gap(Px(16))
            .Child(Div().Flex().FlexCol().Flex1().Gap(Px(8))
                .Child(Div().Rounded(Px(theme.Metrics.SmallRadius + 2)).Border1().BorderColor(theme.Separator).Bg(theme.Surface).OverflowHidden().Child(list))
                .Child(inactive))
            .Child(navs);
        return Card(theme, "Lists and navigation", 600, content);
    }

    private IReadOnlyList<MenuEntry> MenuItems(Context<GalleryView> cx) =>
    [
        new MenuEntry("open", "Open", (_, app) => cx.Entity.Update(app, (v, c) => v.Do("open", c))) { Icon = Symbol.Open, Shortcut = Controls.Shortcut("Ctrl+O") },
        new MenuEntry("rename", "Rename", (_, app) => cx.Entity.Update(app, (v, c) => v.Do("rename", c))) { Icon = Symbol.Pencil },
        new MenuEntry("copy", "Copy Path", (_, app) => cx.Entity.Update(app, (v, c) => v.Do("copy", c))) { Icon = Symbol.Copy, Shortcut = Controls.Shortcut("Ctrl+Shift+C") },
        MenuEntry.Separator,
        new MenuEntry("hidden", "Show Hidden Files", (_, app) => cx.Entity.Update(app, (v, c) => v.Do("hidden", c))) { Checked = true },
        new MenuEntry("share", "Share…") { Icon = Symbol.Export, Enabled = false },
        MenuEntry.Separator,
        new MenuEntry("trash", "Move to Trash", (_, app) => cx.Entity.Update(app, (v, c) => v.Do("trash", c))) { Icon = Symbol.Trash, Kind = MenuEntryKind.Destructive },
    ];

    private Div ContextMenu(Theme theme, Context<GalleryView> cx) =>
        Controls.Menu("context-menu", theme, MenuItems(cx), (_, app) => cx.Entity.Update(app, (v, c) =>
        {
            v.MenuPosition = null;
            c.Notify();
        }));

    private Div Overlays(Theme theme, Context<GalleryView> cx)
    {
        Div menu = Controls.Menu("menu-preview", theme, MenuItems(cx), (_, _) => { }, highlighted: 1);
        Div tooltip = Controls.Tooltip(theme, "Move to Trash", Controls.Shortcut("Ctrl+Backspace"));
        Div popover = Controls.Popover(theme).W(Px(220)).P(Px(12)).Gap(Px(8))
            .Child(Div().FontWeight(FontWeight.Semibold).Child("Popover"))
            .Child(Div().TextColor(theme.SecondaryText).TextSize(Px(theme.Metrics.CaptionText)).Child("A flyout surface for small forms and pickers."))
            .Child(Controls.Toggle("popover-toggle", theme, true, null, "Snap to grid"));
        Div dialog = Div().Relative().W(Px(theme.IsWindows ? 460 : 340)).H(Px(theme.IsWindows ? 260 : 230)).Rounded(Px(theme.Metrics.CardRadius)).OverflowHidden()
            .Bg(theme.WindowBackground)
            .Child(Controls.Dialog("dialog-preview", theme, _sheetFocus, "Discard changes?", "Your edits to “Budget.xlsx” will be lost.", Symbol.Warning,
                theme.IsWindows
                    ? [Controls.Button("preview-ok", theme, "Discard", null, kind: ButtonKind.Primary, size: ControlSize.Large).Flex1(), Controls.Button("preview-cancel", theme, "Cancel", null, size: ControlSize.Large).Flex1()]
                    : [Controls.Button("preview-cancel", theme, "Cancel", null, size: ControlSize.Large).Flex1(), Controls.Button("preview-ok", theme, "Discard", null, kind: ButtonKind.Primary, size: ControlSize.Large).Flex1()],
                null, null).When(!theme.IsWindows, d => d.Pt(Px(14))));
        Div actions = Div().Flex().FlexRow().FlexWrap().Gap(Px(8))
            .Child(Controls.Button("show-sheet", theme, "Show Sheet…", cx.Listener<ClickEvent>((v, _, w, c) => v.OpenSheet(w, c))))
            .Child(Controls.Button("show-prompt", theme, "Show Prompt…", cx.Listener<ClickEvent>((v, _, w, c) => v.ShowPrompt(w, c))))
            .Child(Div()
                .WithId("menu-target")
                .Flex()
                .ItemsCenter()
                .JustifyCenter()
                .H(Px(theme.Metrics.ControlHeight))
                .Px(Px(12))
                .Rounded(Px(theme.Metrics.ControlRadius))
                .Border1()
                .BorderDashed()
                .BorderColor(theme.StrongBorder)
                .TextColor(theme.SecondaryText)
                .OnMouseDown(MouseButton.Right, cx.Listener<MouseDownEvent>((v, e, w, c) =>
                {
                    w.Focus(v._focus);
                    v.MenuPosition = e.Position;
                    c.Notify();
                }))
                .Child("Right-click for a menu"))
            .When(LastAction.Length > 0 || PromptAnswer is not null, d => d.Child(Div().Flex().ItemsCenter().TextColor(theme.SecondaryText)
                .TextSize(Px(theme.Metrics.CaptionText)).Child(PromptAnswer is { } a ? $"Prompt answered {a}" : $"Last: {LastAction}")));
        Div content = Div().Flex().FlexCol().Gap(Px(16))
            .Child(Div().Flex().FlexRow().Gap(Px(16)).ItemsStart()
                .Child(menu)
                .Child(Div().Flex().FlexCol().Gap(Px(16)).Child(tooltip.SelfStart()).Child(popover)))
            .Child(dialog)
            .Child(actions);
        return Card(theme, "Menus, popovers and dialogs", 520, content);
    }

    private static Div Indicators(Window window, Theme theme)
    {
        Div swatches = Row(
            Controls.Swatch("swatch-blue", theme, theme.Blue, true, null),
            Controls.Swatch("swatch-green", theme, theme.Green, false, null),
            Controls.Swatch("swatch-orange", theme, theme.Orange, false, null),
            Controls.Swatch("swatch-gradient", theme, LinearGradient(135, LinearColorStop(theme.Purple, 0), LinearColorStop(theme.Pink, 1)), false, null),
            Controls.Swatch("swatch-square", theme, theme.Teal, false, null, SwatchShape.Square),
            Controls.Swatch("swatch-square-selected", theme, theme.Red, true, null, SwatchShape.Square));
        Div badges = Row(
            Controls.Badge(theme, "Neutral"), Controls.Badge(theme, "3", BadgeTone.Accent), Controls.Badge(theme, "Done", BadgeTone.Success),
            Controls.Badge(theme, "Beta", BadgeTone.Warning), Controls.Badge(theme, "!", BadgeTone.Critical));
        Div chrome = theme.IsWindows
            ? Div().Flex().FlexRow().Rounded(Px(theme.Metrics.SmallRadius)).OverflowHidden().Border1().BorderColor(theme.Separator).Bg(theme.WindowBackground)
                .Child(WindowChrome.CaptionButtons(window, theme))
                .Child(Controls.Separator(theme, Orientation.Vertical, 32))
                .Child(WindowChrome.CaptionButtons(window, theme, CaptionHighlight.Close))
            : Div().Flex().FlexRow().ItemsCenter().H(Px(32)).Px(Px(12)).Rounded(Px(theme.Metrics.SmallRadius)).Border1().BorderColor(theme.Separator)
                .Bg(theme.WindowBackground).Child(WindowChrome.TrafficLights(window, theme));
        Div content = Div().Flex().FlexCol().Gap(Px(14))
            .Child(Row(Caption(theme, "30%"), Div().Flex1().Child(Controls.ProgressBar(theme, 0.3))))
            .Child(Row(Caption(theme, "75%"), Div().Flex1().Child(Controls.ProgressBar(theme, 0.75))))
            .Child(Row(Caption(theme, "Indeterminate"), Div().Flex1().Child(Controls.ProgressBar(theme, null, 0.35))))
            .Child(Row(Caption(theme, "Disabled"), Div().Flex1().Child(Controls.ProgressBar(theme, 0.5, state: ControlState.Disabled))))
            .Child(Controls.Separator(theme))
            .Child(Row(Caption(theme, "Badges"), badges))
            .Child(Row(Caption(theme, "Swatches"), swatches))
            .Child(Row(Caption(theme, "Window"), chrome))
            .Child(Row(Caption(theme, "Headers"), Controls.SectionHeader(theme, "Section"), Controls.SectionHeader(theme, "Inspector", LetterCase.Upper)));
        return Card(theme, "Indicators", 600, content);
    }
}

internal static class ListenerAdapters
{
    /// <summary>Adapts a <c>cx.Listener&lt;int&gt;</c> (whose event is ignored) to a <c>(Window, App)</c> callback.</summary>
    public static Action<Window, App> Adapt(this Action<int, Window, App> listener) => (w, cx) => listener(0, w, cx);

    /// <summary>Adapts a <c>cx.Listener&lt;bool&gt;</c> to the <c>(bool, Window, App)</c> callback a toggle takes.</summary>
    public static Action<bool, Window, App> Adapt(this Action<bool, Window, App> listener) => listener;
}
