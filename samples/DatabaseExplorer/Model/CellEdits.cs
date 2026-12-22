namespace Gpui.Samples.DatabaseExplorer;

/// <summary>A cell of a result: its row in the result (before sorting and filtering) and its column.</summary>
public readonly record struct CellRef(int Row, int Column);

/// <summary>
/// Uncommitted cell edits on a result (cellar's pending changes): the new value of each edited cell (null = NULL),
/// in the order they were made. <see cref="Updates"/> turns them into one UPDATE per row; a failed commit marks the
/// row it failed on.
/// </summary>
public sealed class CellEdits
{
    private readonly Dictionary<CellRef, string?> _values = [];
    private readonly List<CellRef> _order = [];

    public int Count => _values.Count;

    /// <summary>Rows that have edits.</summary>
    public int RowCount => _order.Select(c => c.Row).Distinct().Count();

    /// <summary>The row the last commit failed on, if it failed.</summary>
    public int? FailedRow { get; set; }

    public bool TryGet(CellRef cell, out string? value) => _values.TryGetValue(cell, out value);

    public bool Contains(CellRef cell) => _values.ContainsKey(cell);

    /// <summary>
    /// Sets <paramref name="cell"/>'s new value; setting it back to <paramref name="original"/> drops the edit.
    /// </summary>
    public void Set(CellRef cell, string? value, CellValue original)
    {
        bool same = value is null ? original.IsNull : !original.IsNull && string.Equals(value, original.Text, StringComparison.Ordinal);
        if (same)
        {
            Remove(cell);
            return;
        }
        if (_values.TryAdd(cell, value))
        {
            _order.Add(cell);
        }
        else
        {
            _values[cell] = value;
        }
    }

    public void Remove(CellRef cell)
    {
        if (_values.Remove(cell))
        {
            _order.Remove(cell);
        }
    }

    public void Clear()
    {
        _values.Clear();
        _order.Clear();
        FailedRow = null;
    }

    /// <summary>
    /// The edits as one update per row, in the order rows were first edited, with each row's key read from
    /// <paramref name="result"/>. Null when a row's key can't be bound (a blob key).
    /// </summary>
    public List<SqliteSession.RowUpdate>? Updates(QueryResult result, EditTarget target)
    {
        var updates = new List<SqliteSession.RowUpdate>();
        var byRow = new Dictionary<int, List<(int, string?)>>();
        foreach (CellRef cell in _order)
        {
            if (!byRow.TryGetValue(cell.Row, out List<(int, string?)>? values))
            {
                values = [];
                byRow.Add(cell.Row, values);
                var key = new object?[target.KeyColumns.Count];
                for (int k = 0; k < key.Length; k++)
                {
                    if (!SqliteSession.TryKeyValue(result.Rows[cell.Row][target.KeyColumns[k]], out key[k]))
                    {
                        return null;
                    }
                }
                updates.Add(new SqliteSession.RowUpdate(cell.Row, key, values));
            }
            values.Add((cell.Column, _values[cell]));
        }
        return updates;
    }
}
