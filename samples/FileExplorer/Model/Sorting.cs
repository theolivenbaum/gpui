namespace Gpui.Samples.FileExplorer.Model;

/// <summary>The list view's sortable columns.</summary>
public enum SortColumn
{
    Name,
    DateModified,
    Size,
    Kind,
}

public enum SortDirection
{
    Ascending,
    Descending,
}

/// <summary>
/// How a listing is ordered (rustyfiles' <c>SortSpec</c>): a column and a direction, folders always first, ties broken by
/// the natural name order.
/// </summary>
public readonly record struct SortSpec(SortColumn Column, SortDirection Direction)
{
    public static SortSpec Default => new(SortColumn.Name, SortDirection.Ascending);

    /// <summary>
    /// Clicking a column header: the same column flips direction; a new column starts in its natural direction (dates and
    /// sizes newest/biggest first, names and kinds A to Z), as Finder and rustyfiles do.
    /// </summary>
    public SortSpec Toggled(SortColumn column)
    {
        if (column == Column)
        {
            return this with { Direction = Direction == SortDirection.Ascending ? SortDirection.Descending : SortDirection.Ascending };
        }
        SortDirection natural = column switch
        {
            SortColumn.DateModified or SortColumn.Size => SortDirection.Descending,
            SortColumn.Name or SortColumn.Kind => SortDirection.Ascending,
        };
        return new SortSpec(column, natural);
    }

    public int Compare(FileEntry a, FileEntry b)
    {
        if (a.IsFolder != b.IsFolder)
        {
            return a.IsFolder ? -1 : 1;
        }
        int primary = Column switch
        {
            SortColumn.Name => 0,
            SortColumn.DateModified => a.Modified.CompareTo(b.Modified),
            SortColumn.Size => a.Size.CompareTo(b.Size),
            SortColumn.Kind => string.CompareOrdinal(FileTypes.Describe(a), FileTypes.Describe(b)),
        };
        if (primary == 0)
        {
            primary = NaturalComparer.Instance.Compare(a.Name, b.Name);
        }
        return Direction == SortDirection.Ascending ? primary : -primary;
    }

    /// <summary>A comparer over entries for <see cref="List{T}.Sort(IComparer{T})"/>.</summary>
    public IComparer<FileEntry> Comparer => Comparer<FileEntry>.Create(Compare);
}

/// <summary>
/// Natural, case-insensitive name order ("file 2" before "file 10"; rustyfiles' <c>natural_cmp</c>): runs of digits
/// compare by value, other characters by their case-folded form, then by exact ordinal for a stable tiebreak.
/// </summary>
public sealed class NaturalComparer : IComparer<string>
{
    public static NaturalComparer Instance { get; } = new();

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }
        if (x is null)
        {
            return -1;
        }
        if (y is null)
        {
            return 1;
        }
        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            char a = x[i], b = y[j];
            if (char.IsAsciiDigit(a) && char.IsAsciiDigit(b))
            {
                int endA = i, endB = j;
                while (endA < x.Length && char.IsAsciiDigit(x[endA]))
                {
                    endA++;
                }
                while (endB < y.Length && char.IsAsciiDigit(y[endB]))
                {
                    endB++;
                }
                int order = CompareDigits(x.AsSpan(i, endA - i), y.AsSpan(j, endB - j));
                if (order != 0)
                {
                    return order;
                }
                i = endA;
                j = endB;
                continue;
            }
            int folded = char.ToUpperInvariant(a).CompareTo(char.ToUpperInvariant(b));
            if (folded != 0)
            {
                return folded;
            }
            i++;
            j++;
        }
        int remaining = (x.Length - i).CompareTo(y.Length - j);
        return remaining != 0 ? remaining : string.CompareOrdinal(x, y);
    }

    /// <summary>Two digit runs by value (any length, no overflow), then the shorter run (fewer leading zeros) first.</summary>
    private static int CompareDigits(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        ReadOnlySpan<char> ta = a.TrimStart('0'), tb = b.TrimStart('0');
        if (ta.Length != tb.Length)
        {
            return ta.Length.CompareTo(tb.Length);
        }
        int order = ta.SequenceCompareTo(tb);
        return order != 0 ? Math.Sign(order) : a.Length.CompareTo(b.Length);
    }
}
