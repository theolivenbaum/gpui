namespace Gpui.Samples.DatabaseExplorer;

/// <summary>One run of the query editor (port of cellar's <c>QueryHistoryRecord</c>, kept in memory).</summary>
public sealed record QueryHistoryEntry(string Sql, DateTimeOffset ExecutedAt, TimeSpan Elapsed, bool Success, int? RowCount, string? Error)
{
    /// <summary>The SQL on one line for the history list, without comments when it has code.</summary>
    public string Summary { get; } = Summarize(Sql);

    public static string Summarize(string sql)
    {
        List<SqlToken> tokens = [];
        SqlTokenizer.Tokenize(sql, tokens);
        var text = new System.Text.StringBuilder();
        bool space = false;
        foreach (SqlToken token in tokens)
        {
            if (token.Kind is SqlTokenKind.Whitespace or SqlTokenKind.Comment)
            {
                space = text.Length > 0;
                continue;
            }
            if (space)
            {
                text.Append(' ');
                space = false;
            }
            text.Append(sql, token.Start, token.Length);
        }
        return CellValue.SingleLine(text.Length > 0 ? text.ToString() : sql.Trim());
    }
}

/// <summary>
/// The queries run in this session, newest first. Running the same SQL again moves it to the top instead of
/// adding a duplicate; the list keeps the newest <see cref="Capacity"/> entries.
/// </summary>
public sealed class QueryHistory
{
    public const int Capacity = 200;

    private readonly List<QueryHistoryEntry> _entries = [];

    /// <summary>Newest first.</summary>
    public IReadOnlyList<QueryHistoryEntry> Entries => _entries;

    public int Count => _entries.Count;

    public void Add(QueryHistoryEntry entry)
    {
        string key = entry.Sql.Trim();
        int existing = _entries.FindIndex(e => string.Equals(e.Sql.Trim(), key, StringComparison.Ordinal));
        if (existing >= 0)
        {
            _entries.RemoveAt(existing);
        }
        _entries.Insert(0, entry);
        if (_entries.Count > Capacity)
        {
            _entries.RemoveRange(Capacity, _entries.Count - Capacity);
        }
    }

    public void Clear() => _entries.Clear();
}
