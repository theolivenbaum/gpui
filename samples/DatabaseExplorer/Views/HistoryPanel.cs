using System.Globalization;

namespace Gpui.Samples.DatabaseExplorer;

/// <summary>
/// The query history list (port of cellar's History bottom panel): newest first, each run's status, SQL, database,
/// row count, duration and time. Clicking an entry puts its SQL in the editor; double-clicking also runs it. The
/// history is saved between runs (<see cref="HistoryStore"/>).
/// </summary>
internal static class HistoryPanel
{
    public static IIntoElement Render(ExplorerView view, Theme theme, Context<ExplorerView> cx)
    {
        if (view.History.Count == 0)
        {
            return ExplorerView.Placeholder(theme, Symbol.Clock, theme.TertiaryText, "No queries yet", "Queries you run appear here, and are kept between runs.");
        }
        Font mono = EditorFonts.Get(cx.App).Mono;
        WeakEntity<ExplorerView> self = cx.WeakEntity;
        // At most QueryHistory.Capacity rows: a plain scrolling list is enough.
        Div list = Div().WithId("history").Flex().FlexCol().SizeFull().OverflowYScroll().Py(Px(4)).Px(Px(theme.IsWindows ? 4 : 6));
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
        DateTimeOffset local = entry.ExecutedAt.ToLocalTime();
        string time = local.Date == DateTimeOffset.Now.Date
            ? local.ToString("HH:mm:ss", CultureInfo.InvariantCulture)
            : local.ToString("MMM d, HH:mm", CultureInfo.InvariantCulture);
        return Controls.ListRow(ElementId.Named("history-row", (ulong)index), theme, RowSelection.None, height: theme.IsWindows ? 36 : 30)
            .Gap(Px(10))
            .FlexShrink0()
            .CursorPointer()
            .OnClick((e, _, app) => self.Update(app, (v, c) => v.LoadHistory(entry, e.ClickCount >= 2, c)))
            .Child(Controls.Icon(entry.Success ? Icons.Success : Symbol.Warning, entry.Success ? theme.Green : theme.Red, 14))
            .Child(Div()
                .Flex1()
                .MinW0()
                .Truncate()
                .FontFamily(mono.Family)
                .TextSize(Px(12))
                .Child(entry.Summary))
            .When(entry.Database is not null, d => d.Child(Div()
                .FlexShrink0()
                .MaxW(Px(160))
                .Truncate()
                .TextSize(Px(theme.Metrics.CaptionText))
                .TextColor(theme.TertiaryText)
                .Child(entry.Database!)))
            .Child(Div()
                .FlexShrink0()
                .W(Px(70))
                .TextRight()
                .TextSize(Px(theme.Metrics.CaptionText))
                .TextColor(entry.Success ? theme.SecondaryText : theme.Red)
                .Child(detail))
            .Child(Div()
                .FlexShrink0()
                .W(Px(64))
                .TextRight()
                .TextSize(Px(theme.Metrics.CaptionText))
                .TextColor(theme.SecondaryText)
                .Child(ExplorerView.FormatElapsed(entry.Elapsed)))
            .Child(Div()
                .FlexShrink0()
                .W(Px(84))
                .TextRight()
                .TextSize(Px(theme.Metrics.CaptionText))
                .TextColor(theme.TertiaryText)
                .Child(time));
    }
}
