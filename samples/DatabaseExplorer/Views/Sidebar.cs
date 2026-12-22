using System.Globalization;

namespace Gpui.Samples.DatabaseExplorer;

/// <summary>
/// The schema sidebar (port of cellar's <c>schema_tree</c>, for one SQLite file): the database, then collapsible
/// Tables, Views and Indexes groups. Tables and views show their row counts and expand to their columns; clicking
/// one opens it in the grid. macOS: a source list (uppercase group labels, the accent selection). Windows 11: the
/// navigation pane on Mica with TreeView rows (32 px, chevrons on the left, a subtle selection with the accent pill).
/// </summary>
public static class Sidebar
{
    /// <summary>A table or view row's height.</summary>
    public static float RowHeight(Theme theme) => theme.Metrics.RowHeight;
    /// <summary>A column row's height (under an expanded table).</summary>
    public static float ColumnRowHeight(Theme theme) => theme.IsWindows ? 28 : 24;
    /// <summary>A group header's height (the label sits at its bottom, so it doubles as the space above the group).</summary>
    public static float HeaderHeight(Theme theme) => theme.IsWindows ? 40 : 30;
    public static float TopPadding(Theme theme) => theme.IsWindows ? 4 : 6;
    private static float Indent(Theme theme) => theme.IsWindows ? 16 : 14;

    /// <summary>Where the <paramref name="index"/>th table's row starts, from the sidebar's top (nothing above expanded).</summary>
    public static float TableRowTop(Theme theme, int index) =>
        TopPadding(theme) + HeaderHeight(theme) + RowHeight(theme) + HeaderHeight(theme) + (index * RowHeight(theme));

    internal static Div Render(ExplorerView view, Window window, Theme theme, Context<ExplorerView> cx)
    {
        Div root = Controls.Sidebar(theme)
            .WithId("sidebar")
            .Gap(Px(0))
            .Px(Px(0))
            .Py(Px(0));

        if (view.Schema is not { } schema || view.Session is null)
        {
            return root.Child(Div()
                .Flex()
                .FlexCol()
                .ItemsCenter()
                .JustifyCenter()
                .Flex1()
                .Gap(Px(8))
                .Px(Px(16))
                .TextColor(theme.SecondaryText)
                .TextSize(Px(theme.Metrics.CaptionText + 1))
                .Child(Controls.Icon(Icons.Database, theme.TertiaryText, 24))
                .Child(view.Opening ? "Opening…" : "No database open")
                .When(!view.Opening, d => d.Child(Controls.Button("sidebar-open", theme, "Open a database…",
                    cx.Listener<ClickEvent>((v, _, w, c) => v.ShowOpenPopover(true, w, c)), kind: ButtonKind.Plain, size: ControlSize.Small)
                    .TextColor(theme.Accent))));
        }

        Div list = Div()
            .WithId("sidebar-list")
            .Flex()
            .FlexCol()
            .Flex1()
            .MinH0()
            .OverflowYScroll()
            .Px(Px(theme.IsWindows ? 4 : 10))
            .Pt(Px(TopPadding(theme)))
            .Pb(Px(8));

        list = list
            .Child(Header(theme, "Database", null, null, Controls.IconButton("refresh-schema", theme, Symbol.Refresh,
                cx.Listener<ClickEvent>((v, _, _, c) => v.RefreshSchema(c)), ControlSize.Small, tooltip: "Reload the schema")))
            .Child(Row("db", window, theme, 0, false, null, Icons.Database, theme.Accent, schema.DatabaseName, null, FontWeight.Medium));

        list = Group(list, view, SidebarGroup.Tables, "Tables", schema.Tables.Count, theme, cx);
        if (view.IsGroupExpanded(SidebarGroup.Tables))
        {
            foreach (SchemaRelation table in schema.Tables)
            {
                list = Relation(list, view, window, table, theme, cx);
            }
        }
        list = Group(list, view, SidebarGroup.Views, "Views", schema.Views.Count, theme, cx);
        if (view.IsGroupExpanded(SidebarGroup.Views))
        {
            foreach (SchemaRelation relation in schema.Views)
            {
                list = Relation(list, view, window, relation, theme, cx);
            }
        }
        list = Group(list, view, SidebarGroup.Indexes, "Indexes", schema.Indexes.Count, theme, cx);
        if (view.IsGroupExpanded(SidebarGroup.Indexes))
        {
            foreach (SchemaIndex index in schema.Indexes)
            {
                string definition = $"{(index.IsUnique ? "UNIQUE " : "")}INDEX {index.Name} ON {index.Table} ({string.Join(", ", index.Columns)})";
                list = list.Child(Row(ElementId.Named("index:" + index.Name, 0), window, theme, 0, false, null, Icons.Index, theme.SecondaryText,
                    index.Name, index.IsUnique ? "unique" : null, FontWeight.Normal)
                    .WithTooltip(theme, definition));
            }
        }
        return root.Child(list);
    }

    /// <summary>A group label (macOS uppercase caption, Fluent body-strong) with a count, a chevron and a trailing control.</summary>
    private static Div Header(Theme theme, string title, string? count, IIntoElement? chevron, IIntoElement? trailing = null) =>
        Div()
            .Flex()
            .FlexRow()
            .ItemsEnd()
            .H(Px(HeaderHeight(theme)))
            .FlexShrink0()
            .Pb(Px(theme.IsWindows ? 6 : 5))
            .Px(Px(theme.IsWindows ? 12 : 8))
            .Child(Div().Flex().FlexRow().ItemsCenter().Gap(Px(6)).Flex1().MinW0()
                .Child(Controls.SectionHeader(theme, title, LetterCase.Upper))
                .When(count is not null, d => d.Child(Div().TextSize(Px(theme.Metrics.CaptionText)).TextColor(theme.TertiaryText).Child(count!)))
                .Child(Div().Flex1())
                .When(chevron is not null, d => d.Child(chevron!))
                .When(trailing is not null, d => d.Child(Div().Mb(Px(-4)).Child(trailing!))));

    private static Div Group(Div list, ExplorerView view, SidebarGroup group, string title, int count, Theme theme, Context<ExplorerView> cx)
    {
        bool expanded = view.IsGroupExpanded(group);
        return list.Child(Header(theme, title, count.ToString(CultureInfo.InvariantCulture),
                Controls.Icon(expanded ? Symbol.ChevronDown : Symbol.ChevronRight, theme.TertiaryText, 12))
            .WithId(ElementId.Named("group", (ulong)group))
            .CursorPointer()
            .OnClick(cx.Listener<ClickEvent>((v, _, _, c) =>
            {
                v.ToggleGroup(group);
                c.Notify();
            })));
    }

    private static Div Relation(Div list, ExplorerView view, Window window, SchemaRelation relation, Theme theme, Context<ExplorerView> cx)
    {
        bool selected = view.SelectedRelation == relation.Name;
        bool expanded = view.IsRelationExpanded(relation.Name);
        string name = relation.Name;
        string? count = relation.RowCount is { } rows ? rows.ToString("N0", CultureInfo.InvariantCulture) : null;
        byte[] icon = relation.Kind == SchemaObjectKind.View ? Icons.View : Icons.Table;
        RowSelection selection = Controls.Selection(selected, window, null);
        bool solid = selection == RowSelection.Selected && !theme.IsWindows;
        Div disclosure = Div()
            .WithId(ElementId.Named("disclose:" + name, 0))
            .Flex()
            .ItemsCenter()
            .JustifyCenter()
            .Size(Px(16))
            .Rounded(Px(3))
            .Hover(s => s.Bg(theme.RowHover))
            .OnClick(cx.Listener<ClickEvent>((v, _, _, c) =>
            {
                v.ToggleRelation(name);
                c.Notify();
            }))
            .Child(Controls.Icon(expanded ? Symbol.ChevronDown : Symbol.ChevronRight, solid ? theme.SelectionText : theme.TertiaryText, 11));

        list = list.Child(Row(ElementId.Named("relation:" + name, 0), window, theme, 0, selected, disclosure, icon,
                solid ? theme.SelectionText : theme.IsWindows ? theme.SecondaryText : theme.Accent, name, count, FontWeight.Normal)
            .OnClick(cx.Listener<ClickEvent>((v, _, w, c) => v.RequestOpenRelation(name, w, c))));
        if (expanded)
        {
            foreach (SchemaColumn column in relation.Columns)
            {
                list = list.Child(Row(ElementId.Named($"column:{name}.{column.Name}", 0), window, theme, 1, false, null,
                    column.IsPrimaryKey ? Icons.Key : Icons.Column, column.IsPrimaryKey ? theme.Orange : theme.TertiaryText,
                    column.Name, column.DataType.Length > 0 ? column.DataType : null, FontWeight.Normal, small: true));
            }
        }
        return list;
    }

    /// <summary>
    /// A tree row: disclosure slot, icon, name and a right-aligned detail (row count, type). Selected: the macOS
    /// accent row, or the Fluent subtle fill with the accent pill.
    /// </summary>
    private static Div Row(ElementId id, Window window, Theme theme, int depth, bool selected, IIntoElement? disclosure, IconSource icon, Hsla iconColor,
        string name, string? detail, FontWeight weight, bool small = false)
    {
        RowSelection selection = Controls.Selection(selected, window, null);
        Hsla fill = Controls.RowFill(theme, selection);
        Hsla detailColor = selection == RowSelection.Selected && !theme.IsWindows ? theme.SelectionText.Opacity(0.8f) : theme.TertiaryText;
        Div row = Div()
            .WithId(id)
            .Relative()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(theme.IsWindows ? 8 : 6))
            .H(Px(small ? ColumnRowHeight(theme) : RowHeight(theme)))
            .Pl(Px((theme.IsWindows ? 8 : 4) + (depth * Indent(theme))))
            .Pr(Px(theme.IsWindows ? 12 : 8))
            .Rounded(Px(theme.Metrics.SmallRadius))
            .FlexShrink0()
            .TextSize(Px(small ? theme.Metrics.CaptionText + 1 : theme.Metrics.BodyText))
            .TextColor(Controls.RowText(theme, selection))
            .When(selection != RowSelection.None, d => d.Bg(fill))
            .Interactive(ControlState.Normal,
                s => s.Bg(selection == RowSelection.None ? theme.RowHover : theme.IsWindows ? theme.RowHover.WithAlpha(theme.RowHover.A + (fill.A * 0.6f)) : fill),
                s => s.Bg(theme.IsWindows ? theme.RowHover.Opacity(0.7f) : selection == RowSelection.None ? theme.RowHover : fill))
            .Child(disclosure is not null ? Div().FlexShrink0().Child(disclosure) : Div().W(Px(depth > 0 ? 0 : 16)).FlexShrink0())
            .Child(Controls.Icon(icon, iconColor, small ? 13 : 15))
            .Child(Div().Flex1().MinW0().Truncate().FontWeight(weight).Child(name))
            .When(detail is not null, d => d.Child(Div()
                .FlexShrink0()
                .TextSize(Px(theme.Metrics.CaptionText))
                .TextColor(detailColor)
                .Child(detail!)));
        if (theme.IsWindows && selection != RowSelection.None)
        {
            row = row.Child(Controls.SelectionPill(theme));
        }
        return row;
    }
}
