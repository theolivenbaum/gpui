using System.Globalization;

namespace Gpui.Samples.DatabaseExplorer;

/// <summary>
/// The schema sidebar (port of cellar's <c>schema_tree</c>, for one SQLite file): the database, then collapsible
/// Tables, Views and Indexes groups. Tables and views show their row counts and expand to their columns; clicking
/// one opens it in the grid.
/// </summary>
public static class Sidebar
{
    public const float RowHeight = 26;

    internal static Div Render(ExplorerView view, Theme theme, Context<ExplorerView> cx)
    {
        Div list = Div()
            .WithId("sidebar-list")
            .Flex()
            .FlexCol()
            .Flex1()
            .MinH0()
            .OverflowYScroll()
            .Px(Px(8))
            .Pb(Px(8));

        Div root = Div()
            .WithId("sidebar")
            .Flex()
            .FlexCol()
            .W(Px(Theme.SidebarWidth))
            .FlexShrink0()
            .Bg(theme.Sidebar)
            .BorderR1()
            .BorderColor(theme.Separator);

        if (view.Schema is not { } schema || view.Session is null)
        {
            return root.Child(Div()
                .Flex()
                .FlexCol()
                .ItemsCenter()
                .JustifyCenter()
                .Flex1()
                .Gap(Px(4))
                .Px(Px(16))
                .TextColor(theme.SecondaryText)
                .TextSize(Px(12))
                .Child(view.Opening ? "Opening…" : "No database open")
                .When(!view.Opening, d => d.Child(Div()
                    .WithId("sidebar-open")
                    .TextColor(theme.Accent)
                    .CursorPointer()
                    .OnClick(cx.Listener<ClickEvent>((v, _, w, c) => v.ShowOpenPopover(true, w, c)))
                    .Child("Open a database…"))));
        }

        list = list
            .Child(SectionHeader("DATABASE", null, theme, Controls.IconButton("refresh-schema", theme, Icons.Refresh,
                cx.Listener<ClickEvent>((v, _, _, c) => v.RefreshSchema(c)))))
            .Child(Row("db", 0, theme, false, Icons.Database, theme.Accent, schema.DatabaseName, null, null, FontWeight.Medium));

        list = Group(list, view, SidebarGroup.Tables, "TABLES", schema.Tables.Count, theme, cx);
        if (view.IsGroupExpanded(SidebarGroup.Tables))
        {
            foreach (SchemaRelation table in schema.Tables)
            {
                list = Relation(list, view, table, theme, cx);
            }
        }
        list = Group(list, view, SidebarGroup.Views, "VIEWS", schema.Views.Count, theme, cx);
        if (view.IsGroupExpanded(SidebarGroup.Views))
        {
            foreach (SchemaRelation relation in schema.Views)
            {
                list = Relation(list, view, relation, theme, cx);
            }
        }
        list = Group(list, view, SidebarGroup.Indexes, "INDEXES", schema.Indexes.Count, theme, cx);
        if (view.IsGroupExpanded(SidebarGroup.Indexes))
        {
            foreach (SchemaIndex index in schema.Indexes)
            {
                list = list.Child(Row(ElementId.Named("index:" + index.Name, 0), 0, theme, false, Icons.Index, theme.SecondaryText, index.Name,
                    index.IsUnique ? "unique" : null, null, FontWeight.Normal)
                    .Tooltip((w, app) => Tooltip(Theme.For(w), $"{(index.IsUnique ? "UNIQUE " : "")}INDEX {index.Name} ON {index.Table} ({string.Join(", ", index.Columns)})")));
            }
        }
        return root.Child(list);
    }

    private static Div SectionHeader(string title, string? count, Theme theme, IIntoElement? trailing = null) =>
        Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .H(Px(28))
            .Mt(Px(6))
            .Px(Px(8))
            .Gap(Px(6))
            .TextSize(Px(Theme.TextSmall))
            .FontWeight(FontWeight.Semibold)
            .TextColor(theme.TertiaryText)
            .Child(title)
            .When(count is not null, d => d.Child(Div().FontWeight(FontWeight.Normal).Child(count!)))
            .Child(Div().Flex1())
            .When(trailing is not null, d => d.Child(trailing!));

    private static Div Group(Div list, ExplorerView view, SidebarGroup group, string title, int count, Theme theme, Context<ExplorerView> cx)
    {
        bool expanded = view.IsGroupExpanded(group);
        return list.Child(Div()
            .WithId(ElementId.Named("group", (ulong)group))
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .H(Px(28))
            .Mt(Px(8))
            .Px(Px(8))
            .Gap(Px(6))
            .Rounded(Px(6))
            .TextSize(Px(Theme.TextSmall))
            .FontWeight(FontWeight.Semibold)
            .TextColor(theme.TertiaryText)
            .CursorPointer()
            .Hover(s => s.TextColor(theme.SecondaryText))
            .OnClick(cx.Listener<ClickEvent>((v, _, _, c) =>
            {
                v.ToggleGroup(group);
                c.Notify();
            }))
            .Child(title)
            .Child(Div().FontWeight(FontWeight.Normal).Child(count.ToString(CultureInfo.InvariantCulture)))
            .Child(Div().Flex1())
            .Child(Icons.Icon(expanded ? Icons.ChevronDown : Icons.ChevronRight, theme.TertiaryText, 11)));
    }

    private static Div Relation(Div list, ExplorerView view, SchemaRelation relation, Theme theme, Context<ExplorerView> cx)
    {
        bool selected = view.SelectedRelation == relation.Name;
        bool expanded = view.IsRelationExpanded(relation.Name);
        string name = relation.Name;
        string? count = relation.RowCount is { } rows ? rows.ToString("N0", CultureInfo.InvariantCulture) : null;
        byte[] icon = relation.Kind == SchemaObjectKind.View ? Icons.View : Icons.Table;
        Div disclosure = Div()
            .WithId(ElementId.Named("disclose:" + name, 0))
            .Flex()
            .ItemsCenter()
            .JustifyCenter()
            .Size(Px(14))
            .Rounded(Px(3))
            .Hover(s => s.Bg(theme.RowHover))
            .OnClick(cx.Listener<ClickEvent>((v, _, _, c) =>
            {
                v.ToggleRelation(name);
                c.Notify();
            }))
            .Child(Icons.Icon(expanded ? Icons.ChevronDown : Icons.ChevronRight, selected ? theme.SelectionText : theme.TertiaryText, 10));

        list = list.Child(Row(ElementId.Named("relation:" + name, 0), 0, theme, selected, icon, selected ? theme.SelectionText : theme.Accent, name, count, disclosure, FontWeight.Normal)
            .OnClick(cx.Listener<ClickEvent>((v, e, _, c) =>
            {
                v.OpenRelation(name, c);
            })));
        if (expanded)
        {
            foreach (SchemaColumn column in relation.Columns)
            {
                list = list.Child(Row(ElementId.Named($"column:{name}.{column.Name}", 0), 2, theme, false,
                    column.IsPrimaryKey ? Icons.Key : Icons.Column, column.IsPrimaryKey ? theme.Orange : theme.TertiaryText,
                    column.Name, column.DataType.Length > 0 ? column.DataType : null, null, FontWeight.Normal, small: true));
            }
        }
        return list;
    }

    /// <summary>A source-list row: disclosure slot, icon, name, and a right-aligned detail (row count, type).</summary>
    private static Div Row(ElementId id, int depth, Theme theme, bool selected, byte[] icon, Hsla iconColor, string name, string? detail,
        IIntoElement? disclosure, FontWeight weight, bool small = false) =>
        Div()
            .WithId(id)
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(6))
            .H(Px(small ? 24 : RowHeight))
            .Pl(Px(4 + (depth * 14)))
            .Pr(Px(8))
            .Rounded(Px(6))
            .FlexShrink0()
            .TextSize(Px(small ? 12 : Theme.TextBody))
            .TextColor(selected ? theme.SelectionText : theme.Text)
            .When(selected, d => d.Bg(theme.Selection))
            .When(!selected, d => d.Hover(s => s.Bg(theme.RowHover)))
            .Child(disclosure is not null ? Div().FlexShrink0().Child(disclosure) : Div().W(Px(depth == 2 ? 0 : 14)).FlexShrink0())
            .Child(Icons.Icon(icon, iconColor, small ? 12 : 14))
            .Child(Div().Flex1().MinW0().Truncate().FontWeight(weight).Child(name))
            .When(detail is not null, d => d.Child(Div()
                .FlexShrink0()
                .TextSize(Px(Theme.TextSmall))
                .TextColor(selected ? theme.SelectionText with { A = 0.8f } : theme.TertiaryText)
                .Child(detail!)));

    internal static Div Tooltip(Theme theme, string text) =>
        Div()
            .Px(Px(8))
            .Py(Px(4))
            .Rounded(Px(Theme.RadiusSmall))
            .Bg(theme.Surface)
            .Border1()
            .BorderColor(theme.Border)
            .Shadow(theme.PopoverShadow)
            .TextColor(theme.Text)
            .FontFamily(Theme.FontFamily)
            .TextSize(Px(12))
            .Child(text);
}
