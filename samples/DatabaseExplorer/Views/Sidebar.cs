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

    /// <summary>Where the <paramref name="index"/>th table's row starts, from the sidebar's top (nothing above expanded).</summary>
    public static float TableRowTop(Theme theme, int index) =>
        TopPadding(theme) + HeaderHeight(theme) + RowHeight(theme) + HeaderHeight(theme) + (index * RowHeight(theme));

    internal static Div Render(ExplorerView view, Window window, Theme theme, Context<ExplorerView> cx)
    {
        Div root = Controls.Sidebar(theme, padding: SidebarPadding.None).WithId("sidebar");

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
            .Child(Controls.TreeRow("db", theme, RowSelection.None, 0, Icons.Database, schema.DatabaseName, iconColor: theme.Accent).FontWeight(FontWeight.Medium));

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
                list = list.Child(Controls.TreeRow(ElementId.Named("index:" + index.Name, 0), theme, RowSelection.None, 0, Icons.Index, index.Name,
                        iconColor: theme.SecondaryText, trailing: index.IsUnique ? Div().Child("unique") : null)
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
        list = list.Child(Controls.TreeRow(ElementId.Named("relation:" + name, 0), theme, Controls.Selection(selected, window, null), 0, icon, name,
                expanded ? TreeExpansion.Expanded : TreeExpansion.Collapsed, (_, app) => cx.Entity.Update(app, (v, c) =>
                {
                    v.ToggleRelation(name);
                    c.Notify();
                }), trailing: count is null ? null : Div().Child(count))
            .OnClick(cx.Listener<ClickEvent>((v, _, w, c) => v.RequestOpenRelation(name, w, c))));
        if (expanded)
        {
            foreach (SchemaColumn column in relation.Columns)
            {
                list = list.Child(Controls.TreeRow(ElementId.Named($"column:{name}.{column.Name}", 0), theme, RowSelection.None, 1,
                        column.IsPrimaryKey ? Icons.Key : Icons.Column, column.Name, iconColor: column.IsPrimaryKey ? theme.Orange : theme.TertiaryText,
                        trailing: column.DataType.Length > 0 ? Div().Child(column.DataType) : null, height: ColumnRowHeight(theme))
                    .TextSize(Px(theme.Metrics.CaptionText + 1)));
            }
        }
        return list;
    }
}
