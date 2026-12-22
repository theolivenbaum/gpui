namespace Gpui.Samples.Ui;

public enum RowSelection : byte
{
    None,
    /// <summary>Selected, and the list has focus in a key window.</summary>
    Selected,
    /// <summary>Selected, but the list isn't focused or the window isn't key (macOS greys the selection).</summary>
    SelectedInactive,
}

public enum RowStripe : byte
{
    None,
    /// <summary>The tinted one of alternating rows.</summary>
    Alternate,
}

public static partial class Controls
{
    /// <summary>
    /// The selection state of a row in a list that owns <paramref name="listFocus"/>: active when the list (or a
    /// descendant) is focused and the window is key, else inactive.
    /// </summary>
    public static RowSelection Selection(bool selected, Window window, FocusHandle? listFocus) =>
        !selected ? RowSelection.None
            : window.IsActive && (listFocus is null || listFocus.ContainsFocused(window)) ? RowSelection.Selected : RowSelection.SelectedInactive;

    /// <summary>The primary text color of a row in <paramref name="selection"/>.</summary>
    public static Hsla RowText(Theme theme, RowSelection selection) => selection switch
    {
        RowSelection.None => theme.Text,
        RowSelection.Selected => theme.SelectionText,
        RowSelection.SelectedInactive => theme.SelectionInactiveText,
    };

    /// <summary>The secondary text color of a row in <paramref name="selection"/>.</summary>
    public static Hsla RowSecondaryText(Theme theme, RowSelection selection) => selection switch
    {
        RowSelection.Selected when !theme.IsWindows => theme.SelectionText.Opacity(0.85f),
        RowSelection.None or RowSelection.Selected or RowSelection.SelectedInactive => theme.SecondaryText,
    };

    /// <summary>The fill of a row in <paramref name="selection"/> (transparent when unselected).</summary>
    public static Hsla RowFill(Theme theme, RowSelection selection) => selection switch
    {
        RowSelection.None => Hsla.TransparentBlack,
        RowSelection.Selected => theme.Selection,
        RowSelection.SelectedInactive => theme.SelectionInactive,
    };

    /// <summary>
    /// Fluent's selection indicator: a 3 × 16 px accent pill at the left edge of the selected list or navigation item.
    /// Absolutely positioned; put it in a <c>.Relative()</c> row.
    /// </summary>
    public static Div SelectionPill(Theme theme, float height = 16) =>
        Div().Absolute().Left(Px(0)).Top(Px(0)).Bottom(Px(0)).Flex().ItemsCenter()
            .Child(Div().W(Px(3)).H(Px(height)).RoundedFull().Bg(theme.Accent));

    /// <summary>
    /// A list or table row: a rounded, inset row with the hover fill and the selection (macOS: a solid accent row
    /// that greys when inactive; Fluent: a subtle fill with the accent pill). Add the cells as children; color their
    /// text with <see cref="RowText"/>. <paramref name="height"/> defaults to the theme's row height.
    /// </summary>
    public static Div ListRow(ElementId id, Theme theme, RowSelection selection, RowStripe stripe = RowStripe.None, float? height = null,
        ControlState state = ControlState.Normal)
    {
        bool win = theme.IsWindows;
        Div row = Div()
            .WithId(id)
            .Relative()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .H(Px(height ?? theme.Metrics.RowHeight))
            .Px(Px(win ? 12 : 6))
            .Rounded(Px(theme.Metrics.SmallRadius))
            .WhitespaceNowrap()
            .TextColor(RowText(theme, selection))
            .When(selection == RowSelection.None && stripe == RowStripe.Alternate, d => d.Bg(theme.AlternateRow))
            .When(selection != RowSelection.None, d => d.Bg(RowFill(theme, selection)));
        if (selection == RowSelection.None || win)
        {
            row = row.Interactive(state, s => s.Bg(selection == RowSelection.None ? theme.RowHover : theme.RowHover.WithAlpha(theme.RowHover.A + RowFill(theme, selection).A * 0.6f)),
                s => s.Bg(win ? theme.RowHover.Opacity(0.7f) : theme.RowHover));
        }
        if (win && selection != RowSelection.None)
        {
            row = row.Child(SelectionPill(theme));
        }
        return row;
    }

    /// <summary>
    /// A sidebar item: a macOS source-list row (accent icon; a grey selection) or a Fluent NavigationView item (36 px,
    /// a subtle fill and the accent pill when selected). <paramref name="trailing"/> goes at the end (a badge, a count).
    /// </summary>
    public static Div NavItem(ElementId id, Theme theme, IconSource? icon, string label, bool selected, Action<ClickEvent, Window, App>? onClick,
        IIntoElement? trailing = null, ControlState state = ControlState.Normal)
    {
        bool win = theme.IsWindows;
        Div item = Div()
            .WithId(id)
            .Relative()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(win ? 12 : 7))
            .H(Px(theme.Metrics.NavItemHeight))
            .Px(Px(win ? 12 : 8))
            .Rounded(Px(theme.Metrics.SmallRadius))
            .TextColor(state == ControlState.Disabled ? theme.DisabledText : theme.Text)
            .WhitespaceNowrap()
            .When(selected, d => d.Bg(win ? theme.Selection : theme.IsDark ? Theme.FromHex(0xffffff, 0.1f) : Theme.FromHex(0x000000, 0.08f)))
            .Interactive(state, s => s.Bg(selected ? (win ? theme.RowHover.WithAlpha(theme.RowHover.A + theme.Selection.A * 0.5f) : theme.IsDark ? Theme.FromHex(0xffffff, 0.12f) : Theme.FromHex(0x000000, 0.1f)) : theme.RowHover),
                s => s.Bg(win ? theme.RowHover.Opacity(0.7f) : theme.RowHover).When(win, p => p.TextColor(theme.SecondaryText)));
        if (win && selected)
        {
            item = item.Child(SelectionPill(theme));
        }
        if (icon is { } glyph)
        {
            item = item.Child(Icon(glyph, state == ControlState.Disabled ? theme.DisabledText : win ? theme.Text : theme.Accent, 16));
        }
        item = item.Child(Div().Flex1().MinW0().Truncate().When(selected && !win, d => d.FontWeight(FontWeight.Medium)).Child(label));
        if (trailing is not null)
        {
            item = item.Child(trailing);
        }
        if (onClick is not null && state != ControlState.Disabled)
        {
            item = item.OnClick(onClick);
        }
        return item;
    }

    /// <summary>
    /// A sidebar pane: the sidebar fill (macOS source list) or the Mica NavigationView pane, with items laid out in a
    /// column. Add <see cref="NavItem"/>s and <see cref="SectionHeader"/>s. <paramref name="width"/> defaults to the theme's.
    /// </summary>
    public static Div Sidebar(Theme theme, float? width = null) =>
        Div()
            .Flex()
            .FlexCol()
            .Gap(Px(theme.IsWindows ? 4 : 1))
            .W(Px(width ?? theme.Metrics.SidebarWidth))
            .FlexShrink0()
            .HFull()
            .Px(Px(theme.IsWindows ? 4 : 10))
            .Py(Px(theme.IsWindows ? 4 : 8))
            .Bg(theme.Sidebar)
            .When(!theme.IsWindows, d => d.BorderR1().BorderColor(theme.Separator));
}
