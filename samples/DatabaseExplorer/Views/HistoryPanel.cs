using System.Globalization;

namespace Gpui.Samples.DatabaseExplorer;

/// <summary>
/// The query history list (port of cellar's History bottom panel): newest first, each run's status, SQL, row count,
/// duration and time. Clicking an entry puts its SQL in the editor; double-clicking also runs it.
/// </summary>
internal static class HistoryPanel
{
    public static IIntoElement Render(ExplorerView view, Theme theme, Context<ExplorerView> cx)
    {
        if (view.History.Count == 0)
        {
            return Div()
                .Flex()
                .FlexCol()
                .ItemsCenter()
                .JustifyCenter()
                .Gap(Px(6))
                .SizeFull()
                .Child(Icons.Icon(Icons.Clock, theme.TertiaryText, 28))
                .Child(Div().Mt(Px(4)).TextSize(Px(Theme.TextHeadline)).FontWeight(FontWeight.Semibold).Child("No queries yet"))
                .Child(Div().TextColor(theme.SecondaryText).Child("Queries you run appear here."));
        }
        Font mono = EditorFonts.Get(cx.App).Mono;
        WeakEntity<ExplorerView> self = cx.WeakEntity;
        // At most QueryHistory.Capacity rows: a plain scrolling list is enough.
        Div list = Div().WithId("history").Flex().FlexCol().SizeFull().OverflowYScroll().Py(Px(4));
        IReadOnlyList<QueryHistoryEntry> entries = view.History.Entries;
        for (int i = 0; i < entries.Count; i++)
        {
            list = list.Child(Row(i, entries[i], mono, theme, self));
        }
        return list;
    }

    private static Div Row(int index, QueryHistoryEntry entry, Font mono, Theme theme, WeakEntity<ExplorerView> self)
    {
        string detail = entry.Success
            ? $"{entry.RowCount?.ToString("N0", CultureInfo.InvariantCulture) ?? "0"} {(entry.RowCount == 1 ? "row" : "rows")}"
            : "failed";
        return Div()
            .WithId(ElementId.Named("history-row", (ulong)index))
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(10))
            .H(Px(30))
            .FlexShrink0()
            .Mx(Px(6))
            .Px(Px(8))
            .Rounded(Px(6))
            .Hover(s => s.Bg(theme.RowHover))
            .CursorPointer()
            .OnClick((e, _, app) => self.Update(app, (v, c) => v.LoadHistory(entry, e.ClickCount >= 2, c)))
            .Child(Icons.Icon(entry.Success ? Icons.Check : Icons.Warning, entry.Success ? theme.Green : theme.Red, 13))
            .Child(Div()
                .Flex1()
                .MinW0()
                .Truncate()
                .FontFamily(mono.Family)
                .TextSize(Px(12))
                .Child(entry.Summary))
            .Child(Div()
                .FlexShrink0()
                .TextSize(Px(Theme.TextSmall))
                .TextColor(entry.Success ? theme.SecondaryText : theme.Red)
                .Child(detail))
            .Child(Div()
                .FlexShrink0()
                .W(Px(64))
                .TextRight()
                .TextSize(Px(Theme.TextSmall))
                .TextColor(theme.SecondaryText)
                .Child(ExplorerView.FormatElapsed(entry.Elapsed)))
            .Child(Div()
                .FlexShrink0()
                .W(Px(58))
                .TextRight()
                .TextSize(Px(Theme.TextSmall))
                .TextColor(theme.TertiaryText)
                .Child(entry.ExecutedAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)));
    }
}
