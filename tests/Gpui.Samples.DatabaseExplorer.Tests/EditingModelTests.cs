using Microsoft.Data.Sqlite;

namespace Gpui.Samples.DatabaseExplorer.Tests;

public class EditTargetTests(DemoFixture demo) : IClassFixture<DemoFixture>
{
    [Fact]
    public void ATableWithItsKeyIsEditableAndExpressionsAreNot()
    {
        using SqliteSession session = SqliteSession.Open(demo.DemoPath);
        EditTarget target = session.Execute("SELECT id, name, price * 2 AS doubled FROM products", 10).Value!.EditTarget!;
        Assert.Equal("products", target.Table);
        Assert.Equal([0], target.KeyColumns);
        Assert.True(target.IsEditable(1));
        Assert.False(target.IsEditable(2));

        // A composite key must be complete.
        Assert.Equal([0, 1], session.Execute("SELECT order_id, line, quantity FROM order_items", 10).Value!.EditTarget!.KeyColumns);
        Assert.Null(session.Execute("SELECT order_id, quantity FROM order_items", 10).Value!.EditTarget);
        // Without its key, or from a join or a view over a join, rows don't map back to table rows.
        Assert.Null(session.Execute("SELECT name FROM products", 10).Value!.EditTarget);
        Assert.Null(session.Execute("SELECT o.id, c.email FROM orders o JOIN customers c ON c.id = o.customer_id", 10).Value!.EditTarget);
        Assert.Null(session.Execute("SELECT count(*) FROM products", 10).Value!.EditTarget);
    }

    [Fact]
    public void ATableWithoutAPrimaryKeyIsEditableThroughItsRowid()
    {
        string path = demo.Copy();
        using SqliteSession session = SqliteSession.Open(path);
        session.Execute("CREATE TABLE notes (body TEXT); INSERT INTO notes VALUES ('a'), ('b');", 10);
        Assert.Null(session.Execute("SELECT * FROM notes", 10).Value!.EditTarget);
        QueryResult result = session.Execute("SELECT rowid, * FROM notes", 10).Value!;
        EditTarget target = result.EditTarget!;
        Assert.Equal([0], target.KeyColumns);

        var edits = new CellEdits();
        edits.Set(new CellRef(1, 1), "beta", result.Rows[1][1]);
        SqliteSession.EditOutcome outcome = session.ApplyEdits(target, edits.Updates(result, target)!);
        Assert.Null(outcome.Error);
        Assert.Equal("beta", session.Execute("SELECT body FROM notes WHERE rowid = 2", 10).Value!.Rows[0][0].Display);
    }

    [Fact]
    public void ApplyEditsWritesInOneTransactionAndReadsBackStoredValues()
    {
        string path = demo.Copy();
        using SqliteSession session = SqliteSession.Open(path);
        QueryResult result = session.Execute("SELECT id, name, price, stock FROM products ORDER BY id LIMIT 5", 10).Value!;
        EditTarget target = result.EditTarget!;
        var edits = new CellEdits();
        edits.Set(new CellRef(0, 2), "12.5", result.Rows[0][2]);
        edits.Set(new CellRef(0, 1), "Renamed", result.Rows[0][1]);
        edits.Set(new CellRef(3, 3), "7", result.Rows[3][3]);
        Assert.Equal(3, edits.Count);
        Assert.Equal(2, edits.RowCount);
        List<SqliteSession.RowUpdate> updates = edits.Updates(result, target)!;
        Assert.Equal(2, updates.Count);

        SqliteSession.EditOutcome outcome = session.ApplyEdits(target, updates);
        Assert.Null(outcome.Error);
        // Text bound to a REAL / INTEGER column is stored as a number (type affinity).
        Assert.Equal(new CellValue(CellKind.Real, "12.5"), outcome.Stored![0][0]);
        Assert.Equal(new CellValue(CellKind.Text, "Renamed"), outcome.Stored[0][1]);
        Assert.Equal(new CellValue(CellKind.Integer, "7"), outcome.Stored[1][0]);
        CellValue[] row = session.Execute($"SELECT name, price FROM products WHERE id = {result.Rows[0][0].Display}", 10).Value!.Rows[0];
        Assert.Equal(["Renamed", "12.5"], row.Select(c => c.Display));
    }

    [Fact]
    public void AFailingEditRollsBackTheWholeCommit()
    {
        string path = demo.Copy();
        using SqliteSession session = SqliteSession.Open(path);
        QueryResult result = session.Execute("SELECT id, name FROM products ORDER BY id LIMIT 3", 10).Value!;
        EditTarget target = result.EditTarget!;
        var edits = new CellEdits();
        edits.Set(new CellRef(0, 1), "Fine", result.Rows[0][1]);
        edits.Set(new CellRef(2, 1), null, result.Rows[2][1]); // name is NOT NULL
        SqliteSession.EditOutcome outcome = session.ApplyEdits(target, edits.Updates(result, target)!);
        Assert.Null(outcome.Stored);
        Assert.Equal(2, outcome.FailedRow);
        Assert.Contains("NOT NULL", outcome.Error, StringComparison.Ordinal);
        Assert.Equal(result.Rows[0][1], session.Execute($"SELECT name FROM products WHERE id = {result.Rows[0][0].Display}", 10).Value!.Rows[0][0]);

        // A row deleted meanwhile fails too.
        session.Execute("CREATE TABLE tmp (id INTEGER PRIMARY KEY, v TEXT); INSERT INTO tmp VALUES (1, 'a'), (2, 'b');", 10);
        result = session.Execute("SELECT * FROM tmp ORDER BY id", 10).Value!;
        session.Execute("DELETE FROM tmp WHERE id = 2", 10);
        edits.Clear();
        edits.Set(new CellRef(1, 1), "Gone", result.Rows[1][1]);
        outcome = session.ApplyEdits(result.EditTarget!, edits.Updates(result, result.EditTarget!)!);
        Assert.Equal(1, outcome.FailedRow);
        Assert.Contains("no longer exists", outcome.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void KeysUseExactValuesEvenWhenTheGridShowsThemShortened()
    {
        string path = demo.Copy();
        using SqliteSession session = SqliteSession.Open(path);
        string longKey = new('k', CellValue.MaxDisplayLength + 40);
        session.Execute($"CREATE TABLE t (k TEXT PRIMARY KEY, r REAL, v TEXT); INSERT INTO t VALUES ('{longKey}', 0.1 + 0.2, 'old');", 10);
        QueryResult result = session.Execute("SELECT * FROM t", 10).Value!;
        Assert.NotEqual(longKey, result.Rows[0][0].Display);
        Assert.Equal(longKey, result.Rows[0][0].Text);
        Assert.Equal((0.1 + 0.2).ToString("R", System.Globalization.CultureInfo.InvariantCulture), result.Rows[0][1].Text);
        var edits = new CellEdits();
        edits.Set(new CellRef(0, 2), "new", result.Rows[0][2]);
        Assert.Null(session.ApplyEdits(result.EditTarget!, edits.Updates(result, result.EditTarget!)!).Error);
        Assert.Equal("new", session.Execute("SELECT v FROM t", 10).Value!.Rows[0][0].Display);
    }

    [Fact]
    public void SettingACellBackToItsValueDropsTheEdit()
    {
        var edits = new CellEdits();
        CellValue original = CellValue.FromText("abc");
        edits.Set(new CellRef(0, 0), "abd", original);
        Assert.True(edits.TryGet(new CellRef(0, 0), out string? value));
        Assert.Equal("abd", value);
        edits.Set(new CellRef(0, 0), "abc", original);
        Assert.Equal(0, edits.Count);
        edits.Set(new CellRef(0, 1), null, CellValue.Null);
        Assert.Equal(0, edits.Count);
        edits.Set(new CellRef(0, 1), "", CellValue.Null);
        Assert.Equal(1, edits.Count);
    }
}

public class FilterAndCsvTests
{
    private static readonly ColumnInfo[] s_columns = [new("id", "integer"), new("name", "text"), new("note", "text")];

    private static QueryResult Result() => new()
    {
        Columns = s_columns,
        Rows =
        [
            [CellValue.FromInteger(1), CellValue.FromText("Ada"), CellValue.Null],
            [CellValue.FromInteger(2), CellValue.FromText("Grace, \"Amazing\""), CellValue.FromText("line1\nline2")],
            [CellValue.FromInteger(3), CellValue.FromText("Linus"), CellValue.FromText("plain")],
        ],
    };

    [Fact]
    public void FilterMatchesAnyCellIgnoringCaseIncludingHiddenText()
    {
        QueryResult result = Result();
        int[] all = [0, 1, 2];
        Assert.Equal(all, ResultFilter.Apply(result, all, " "));
        Assert.Equal(all, ResultFilter.Apply(result, all, "a"));
        Assert.Equal([0], ResultFilter.Apply(result, all, "ADA"));
        Assert.Equal([2], ResultFilter.Apply(result, all, "LINUS"));
        Assert.Equal([1], ResultFilter.Apply(result, [2, 1, 0], "line2"));
        Assert.Equal([0], ResultFilter.Apply(result, all, "null"));
        Assert.Empty(ResultFilter.Apply(result, all, "zzz"));
    }

    [Fact]
    public void CsvQuotesFieldsThatNeedItAndLeavesNullEmpty()
    {
        QueryResult result = Result();
        string csv = CsvWriter.ToString(result.Columns, result.Rows);
        Assert.Equal("id,name,note\r\n1,Ada,\r\n2,\"Grace, \"\"Amazing\"\"\",\"line1\nline2\"\r\n3,Linus,plain\r\n", csv);
    }
}

public class HistoryStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "dbexplorer-history-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void SavesAndLoadsEntriesAndIgnoresStaleSaves()
    {
        var store = new HistoryStore(Path.Combine(_directory, "nested", "history.json"));
        Assert.Empty(store.Load());
        QueryHistoryEntry[] entries =
        [
            new("SELECT 2", new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), TimeSpan.FromMilliseconds(4.5), true, 3, null, "a.sqlite"),
            new("SELECT nope", new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero), TimeSpan.FromMilliseconds(1), false, null, "no such column: nope"),
        ];
        Assert.True(store.Save(entries, 2));
        Assert.False(store.Save([], 1)); // an older save finishing late doesn't overwrite
        List<QueryHistoryEntry> loaded = store.Load();
        Assert.Equal(entries, loaded);
        Assert.Equal("SELECT 2", loaded[0].Summary);
        Assert.DoesNotContain("summary", File.ReadAllText(store.Path), StringComparison.Ordinal);
    }

    [Fact]
    public void ACorruptFileIsAnEmptyHistory()
    {
        Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, "history.json");
        File.WriteAllText(path, "{ not json");
        Assert.Empty(new HistoryStore(path).Load());
    }
}
