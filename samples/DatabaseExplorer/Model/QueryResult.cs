namespace Gpui.Samples.DatabaseExplorer;

/// <summary>A result column: its name and the declared (or, for expressions, the observed) SQLite type, lowercase.</summary>
public sealed record ColumnInfo(string Name, string DataType);

/// <summary>
/// The outcome of running some SQL: the last statement's rows (when any statement returned rows), how many rows
/// statements changed, and how long it took. Port of cellar's <c>QueryResult</c>, without paging.
/// </summary>
public sealed class QueryResult
{
    public required IReadOnlyList<ColumnInfo> Columns { get; init; }
    public required IReadOnlyList<CellValue[]> Rows { get; init; }
    /// <summary>Rows inserted, updated or deleted by the statements (SQLite's <c>changes()</c>), or -1 when none ran.</summary>
    public int RowsAffected { get; init; } = -1;
    /// <summary>Whether more rows were available than the row limit.</summary>
    public bool Truncated { get; init; }
    public TimeSpan Elapsed { get; init; }
    /// <summary>How many statements ran.</summary>
    public int Statements { get; init; } = 1;

    public bool HasRows => Columns.Count > 0;

    public static QueryResult Empty { get; } = new() { Columns = [], Rows = [] };
}

/// <summary>A query failure SQLite reported (syntax errors, missing tables, constraint violations).</summary>
public sealed record QueryError(string Message, TimeSpan Elapsed);
