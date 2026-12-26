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

/// <summary>Whether a tree row has children and, if so, whether they are shown.</summary>
public enum TreeExpansion : byte
{
    /// <summary>No children: an empty disclosure slot keeps the icon aligned with its siblings'.</summary>
    Leaf,
    Collapsed,
    Expanded,
}

/// <summary>When a row's trailing content (a count, a pin, a badge) is drawn.</summary>
public enum TrailingVisibility : byte
{
    Always,
    /// <summary>Only while the pointer is over the row (File Explorer's pin, row actions).</summary>
    OnHover,
}

/// <summary>Whether <see cref="Controls.Sidebar"/> pads its items and spaces them.</summary>
public enum SidebarPadding : byte
{
    /// <summary>The style's inset and item gap, for a pane of <see cref="Controls.NavItem"/>s.</summary>
    Padded,
    /// <summary>No padding and no gap: the pane's content lays itself out (a scrolling tree, a pane with its own header).</summary>
    None,
}

public static partial class Controls
{
    private const string TreeRowGroup = "ui-tree-row";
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
    /// A tree's disclosure triangle: a chevron pointing right (collapsed) or down (expanded), or an empty slot for a
    /// leaf, <paramref name="size"/> square. With <paramref name="onToggle"/> it toggles on mouse down and stops the
    /// press there, so the row under it neither selects nor activates. <paramref name="color"/> defaults to the
    /// style's chevron color. Use it in your own tree cells (a tree table's name column); <see cref="TreeRow"/> uses it.
    /// </summary>
    public static Div Disclosure(ElementId id, Theme theme, TreeExpansion expansion, Action<Window, App>? onToggle, Hsla? color = null, float size = 16)
    {
        Div slot = Div().WithId(id).Flex().ItemsCenter().JustifyCenter().Size(Px(size)).FlexShrink0().Rounded(Px(theme.IsWindows ? 4 : 3));
        if (expansion == TreeExpansion.Leaf)
        {
            return slot;
        }
        Symbol chevron = expansion == TreeExpansion.Expanded ? Symbol.ChevronDown : Symbol.ChevronRight;
        slot = slot.Child(Icon(chevron, color ?? (theme.IsWindows ? theme.SecondaryText : theme.TertiaryText), theme.IsWindows ? 10 : 11));
        if (onToggle is null)
        {
            return slot;
        }
        return slot
            .Hover(s => s.Bg(theme.RowHover))
            .OnMouseDown(MouseButton.Left, (_, w, cx) =>
            {
                w.StopPropagation();
                onToggle(w, cx);
            });
    }

    /// <summary>
    /// A tree row (macOS source list / outline row, Fluent TreeView item): indented by <paramref name="depth"/> ×
    /// <paramref name="indent"/>, a <see cref="Disclosure"/> (toggled with <paramref name="onToggle"/>), an icon in
    /// <paramref name="iconColor"/> (default: the accent on macOS, secondary text on Windows; the selection text on a
    /// solid macOS selection), the label, and <paramref name="trailing"/> content (a count, a badge; in the caption
    /// size and tertiary color), optionally only on hover. Selection follows <see cref="ListRow"/>: get it from
    /// <see cref="Selection"/>; Fluent draws the <see cref="SelectionPill"/>. Add <c>.OnClick</c> /
    /// <c>.OnMouseDown</c> for selecting; the disclosure stops its own press. <paramref name="height"/> defaults to the
    /// theme's row height; a row under 26 px uses a 13 px icon.
    /// </summary>
    public static Div TreeRow(ElementId id, Theme theme, RowSelection selection, int depth, IconSource? icon, string label,
        TreeExpansion expansion = TreeExpansion.Leaf, Action<Window, App>? onToggle = null, Hsla? iconColor = null,
        IIntoElement? trailing = null, TrailingVisibility trailingVisibility = TrailingVisibility.Always,
        float? height = null, float? indent = null, ControlState state = ControlState.Normal)
    {
        bool win = theme.IsWindows;
        bool disabled = state == ControlState.Disabled;
        bool solid = selection == RowSelection.Selected && !win;
        float rowHeight = height ?? theme.Metrics.RowHeight;
        Hsla fill = RowFill(theme, selection);
        Div row = Div()
            .WithId(id)
            .Group(TreeRowGroup)
            .Relative()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(win ? 8 : 6))
            .H(Px(rowHeight))
            .FlexShrink0()
            .Pl(Px((win ? 8 : 4) + (Math.Max(0, depth) * (indent ?? (win ? 16 : 14)))))
            .Pr(Px(win ? 12 : 8))
            .Rounded(Px(theme.Metrics.SmallRadius))
            .WhitespaceNowrap()
            .TextColor(disabled ? theme.DisabledText : RowText(theme, selection))
            .When(selection != RowSelection.None, d => d.Bg(fill));
        if (!disabled && (selection == RowSelection.None || win))
        {
            row = row.Interactive(state,
                s => s.Bg(selection == RowSelection.None ? theme.RowHover : theme.RowHover.WithAlpha(theme.RowHover.A + (fill.A * 0.6f))),
                s => s.Bg(win ? theme.RowHover.Opacity(0.7f) : theme.RowHover));
        }
        if (win && selection != RowSelection.None)
        {
            row = row.Child(SelectionPill(theme));
        }
        row = row.Child(Disclosure(ElementId.Named("disclosure", 0), theme, expansion, disabled ? null : onToggle,
            solid ? theme.SelectionText : null));
        if (icon is { } glyph)
        {
            Hsla color = disabled ? theme.DisabledText : solid ? theme.SelectionText : iconColor ?? (win ? theme.SecondaryText : theme.Accent);
            row = row.Child(Icon(glyph, color, rowHeight < 26 ? 13 : win ? 16 : 15));
        }
        row = row.Child(Div().Flex1().MinW0().Truncate().Child(label));
        if (trailing is not null)
        {
            Div end = Div()
                .Flex()
                .FlexRow()
                .ItemsCenter()
                .FlexShrink0()
                .TextSize(Px(theme.Metrics.CaptionText))
                .TextColor(solid ? theme.SelectionText.Opacity(0.8f) : theme.TertiaryText)
                .Child(trailing);
            if (trailingVisibility == TrailingVisibility.OnHover && state != ControlState.Hovered)
            {
                end = end.Opacity(0).GroupHover(TreeRowGroup, s => s.Opacity(1));
            }
            row = row.Child(end);
        }
        return row;
    }

    /// <summary>
    /// A sidebar pane: the sidebar fill (macOS source list) or the Mica NavigationView pane, with items laid out in a
    /// column. Add <see cref="NavItem"/>s, <see cref="TreeRow"/>s and <see cref="SectionHeader"/>s. <paramref name="width"/>
    /// defaults to the theme's; <see cref="SidebarPadding.None"/> drops the inset and the item gap.
    /// </summary>
    public static Div Sidebar(Theme theme, float? width = null, SidebarPadding padding = SidebarPadding.Padded)
    {
        Div pane = Div()
            .Flex()
            .FlexCol()
            .W(Px(width ?? theme.Metrics.SidebarWidth))
            .FlexShrink0()
            .HFull()
            .Bg(theme.Sidebar)
            .When(!theme.IsWindows, d => d.BorderR1().BorderColor(theme.Separator));
        return padding switch
        {
            SidebarPadding.Padded => pane.Gap(Px(theme.IsWindows ? 4 : 1)).Px(Px(theme.IsWindows ? 4 : 10)).Py(Px(theme.IsWindows ? 4 : 8)),
            SidebarPadding.None => pane,
        };
    }
}
