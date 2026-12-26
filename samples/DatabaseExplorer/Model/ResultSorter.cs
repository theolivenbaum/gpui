using System.Globalization;

namespace Gpui.Samples.DatabaseExplorer;

/// <summary>How the grid orders loaded rows by a column (cellar's sort toggle: ascending → descending → off).</summary>
public enum SortDirection : byte
{
    None,
    Ascending,
    Descending,
}

/// <summary>Sorts loaded result rows client-side, as SQLite would compare them: NULL &lt; numbers &lt; text &lt; blobs.</summary>
public static class ResultSorter
{
    public static SortDirection Next(SortDirection direction) => direction switch
    {
        SortDirection.None => SortDirection.Ascending,
        SortDirection.Ascending => SortDirection.Descending,
        SortDirection.Descending => SortDirection.None,
    };

    /// <summary>Row indexes in display order: stable, so equal values keep the query's order.</summary>
    public static int[] Order(QueryResult result, int column, SortDirection direction)
    {
        int[] order = new int[result.Rows.Count];
        for (int i = 0; i < order.Length; i++)
        {
            order[i] = i;
        }
        if (direction == SortDirection.None)
        {
            return order;
        }
        // Parse numbers once, not per comparison.
        double[] numbers = new double[order.Length];
        for (int i = 0; i < order.Length; i++)
        {
            CellValue cell = result.Rows[i][column];
            numbers[i] = cell.IsNumeric ? double.Parse(cell.Display, CultureInfo.InvariantCulture) : 0;
        }
        int sign = direction == SortDirection.Ascending ? 1 : -1;
        Comparison<int> compare = (a, b) =>
        {
            int c = Compare(result.Rows[a][column], numbers[a], result.Rows[b][column], numbers[b]);
            return c != 0 ? sign * c : a.CompareTo(b);
        };
        Array.Sort(order, compare);
        return order;
    }

    private static int Rank(CellKind kind) => kind switch
    {
        CellKind.Null => 0,
        CellKind.Integer or CellKind.Real => 1,
        CellKind.Text => 2,
        CellKind.Blob => 3,
    };

    private static int Compare(CellValue a, double an, CellValue b, double bn)
    {
        int rank = Rank(a.Kind).CompareTo(Rank(b.Kind));
        if (rank != 0)
        {
            return rank;
        }
        return a.Kind switch
        {
            CellKind.Integer or CellKind.Real => an.CompareTo(bn),
            CellKind.Null => 0,
            CellKind.Text or CellKind.Blob => string.Compare(a.Display, b.Display, StringComparison.OrdinalIgnoreCase),
        };
    }
}
