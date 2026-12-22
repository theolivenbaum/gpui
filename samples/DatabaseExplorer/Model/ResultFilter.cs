namespace Gpui.Samples.DatabaseExplorer;

/// <summary>The grid's quick filter: rows where any cell contains the text, ignoring case (NULL matches "NULL").</summary>
public static class ResultFilter
{
    /// <summary>Keeps the entries of <paramref name="order"/> whose rows match <paramref name="filter"/> (all when empty).</summary>
    public static int[] Apply(QueryResult result, int[] order, string filter)
    {
        string needle = filter.Trim();
        if (needle.Length == 0)
        {
            return order;
        }
        var kept = new List<int>(order.Length);
        foreach (int row in order)
        {
            if (Matches(result.Rows[row], needle))
            {
                kept.Add(row);
            }
        }
        return [.. kept];
    }

    public static bool Matches(CellValue[] row, string needle)
    {
        foreach (CellValue cell in row)
        {
            if (cell.Display.Contains(needle, StringComparison.OrdinalIgnoreCase)
                || (cell.Full is { } full && full.Contains(needle, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }
        return false;
    }
}
