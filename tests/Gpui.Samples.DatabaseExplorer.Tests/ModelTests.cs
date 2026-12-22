namespace Gpui.Samples.DatabaseExplorer.Tests;

/// <summary>A demo database in a fresh temp folder, deleted afterwards.</summary>
public sealed class DemoFixture : IDisposable
{
    public DemoFixture()
    {
        Directory = Path.Combine(Path.GetTempPath(), "dbexplorer-tests-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(Directory);
        DemoPath = DemoDatabase.EnsureCreated(Path.Combine(Directory, "demo.sqlite"));
    }

    public string Directory { get; }
    public string DemoPath { get; }

    /// <summary>A private copy of the demo, for tests that write.</summary>
    public string Copy()
    {
        string path = Path.Combine(Directory, Guid.NewGuid().ToString("N") + ".sqlite");
        File.Copy(DemoPath, path);
        return path;
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

public class SqliteSessionTests(DemoFixture demo) : IClassFixture<DemoFixture>
{
    [Fact]
    public void DemoSchemaListsTablesViewsAndIndexesWithRowCounts()
    {
        using SqliteSession session = SqliteSession.Open(demo.DemoPath);
        SchemaInfo schema = session.LoadSchema();
        Assert.Equal(["categories", "customers", "order_items", "orders", "products"], schema.Tables.Select(t => t.Name));
        Assert.Equal(["customer_totals", "product_sales"], schema.Views.Select(v => v.Name));
        Assert.Equal(DemoDatabase.CustomerCount, schema.Tables.Single(t => t.Name == "customers").RowCount);
        Assert.Equal(DemoDatabase.OrderCount, schema.Tables.Single(t => t.Name == "orders").RowCount);
        long total = schema.Tables.Sum(t => t.RowCount ?? 0);
        Assert.InRange(total, 1000, 4000);
        SchemaIndex email = schema.Indexes.Single(i => i.Name == "idx_customers_email");
        Assert.True(email.IsUnique);
        Assert.Equal("customers", email.Table);
        Assert.Equal(["email"], email.Columns);
        QueryResult emails = session.Execute("SELECT email FROM customers", 1000).Value!;
        Assert.All(emails.Rows, row => Assert.Matches("^[a-z]+\\.[a-z]+[0-9]+@example\\.com$", row[0].Display));
        SchemaColumn id = schema.Tables.Single(t => t.Name == "orders").Columns[0];
        Assert.Equal(new SchemaColumn("id", "integer", true, false), id);
    }

    [Fact]
    public void DemoIsDeterministicAndNotRebuiltWhenCurrent()
    {
        DateTime written = File.GetLastWriteTimeUtc(demo.DemoPath);
        DemoDatabase.EnsureCreated(demo.DemoPath);
        Assert.Equal(written, File.GetLastWriteTimeUtc(demo.DemoPath));

        string other = Path.Combine(demo.Directory, "again.sqlite");
        DemoDatabase.EnsureCreated(other);
        using SqliteSession a = SqliteSession.Open(demo.DemoPath), b = SqliteSession.Open(other);
        const string sql = "SELECT * FROM orders ORDER BY id LIMIT 50";
        Assert.Equal(
            a.Execute(sql, 100).Value!.Rows.SelectMany(r => r).Select(c => c.Display),
            b.Execute(sql, 100).Value!.Rows.SelectMany(r => r).Select(c => c.Display));
    }

    [Fact]
    public void SelectDecodesStorageClassesAndDeclaredTypes()
    {
        using SqliteSession session = SqliteSession.Open(demo.DemoPath);
        QueryResult result = session.Execute("SELECT 1 AS i, 2.5 AS r, 'x' AS t, NULL AS n, x'00ff' AS b, id, email FROM customers LIMIT 3", 500).Value!;
        Assert.Equal(["i", "r", "t", "n", "b", "id", "email"], result.Columns.Select(c => c.Name));
        Assert.Equal(["integer", "real", "text", "", "blob", "integer", "text"], result.Columns.Select(c => c.DataType));
        CellValue[] row = result.Rows[0];
        Assert.Equal(new CellValue(CellKind.Integer, "1"), row[0]);
        Assert.Equal(new CellValue(CellKind.Real, "2.5"), row[1]);
        Assert.Equal(new CellValue(CellKind.Text, "x"), row[2]);
        Assert.True(row[3].IsNull);
        Assert.Equal(new CellValue(CellKind.Blob, "x'00ff'"), row[4]);
        Assert.Equal(3, result.Rows.Count);
        Assert.False(result.Truncated);
    }

    [Fact]
    public void RowLimitTruncates()
    {
        using SqliteSession session = SqliteSession.Open(demo.DemoPath);
        QueryResult result = session.Execute("SELECT * FROM order_items", 500).Value!;
        Assert.Equal(500, result.Rows.Count);
        Assert.True(result.Truncated);
    }

    [Fact]
    public void ErrorsComeBackCleaned()
    {
        using SqliteSession session = SqliteSession.Open(demo.DemoPath);
        SqliteSession.Result result = session.Execute("SELECT * FROM nope", 500);
        Assert.Null(result.Value);
        Assert.Equal("no such table: nope", result.Error!.Message);
    }

    [Fact]
    public void MultipleStatementsReturnTheLastRowsAndChanges()
    {
        using SqliteSession session = SqliteSession.Open(demo.Copy());
        QueryResult update = session.Execute("UPDATE products SET stock = stock + 1 WHERE category_id = 1", 500).Value!;
        Assert.False(update.HasRows);
        Assert.Equal(8, update.RowsAffected);

        QueryResult both = session.Execute("CREATE TABLE t (a); INSERT INTO t VALUES (1), (2); SELECT a FROM t ORDER BY a DESC;", 500).Value!;
        Assert.Equal(3, both.Statements);
        Assert.Equal(["2", "1"], both.Rows.Select(r => r[0].Display));
        Assert.Contains("t", session.LoadSchema().Tables.Select(t => t.Name));
    }

    [Fact]
    public void OpeningAMissingOrNonDatabaseFileFails()
    {
        Assert.Throws<FileNotFoundException>(() => SqliteSession.Open(Path.Combine(demo.Directory, "missing.sqlite")));
        string text = Path.Combine(demo.Directory, "notes.txt");
        File.WriteAllText(text, "this is not a database, just some text that is long enough to have a header");
        Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => SqliteSession.Open(text));
    }

    [Theory]
    [InlineData("orders", "SELECT * FROM orders LIMIT 500;")]
    [InlineData("order items", "SELECT * FROM \"order items\" LIMIT 500;")]
    [InlineData("group", "SELECT * FROM \"group\" LIMIT 500;")]
    public void BrowseQueryQuotesWhenNeeded(string table, string expected) => Assert.Equal(expected, SqliteSession.BrowseQuery(table));
}

public class CellValueTests
{
    [Theory]
    [InlineData(3.0, "3.0")]
    [InlineData(19.99, "19.99")]
    [InlineData(-0.5, "-0.5")]
    [InlineData(1e21, "1E+21")]
    public void RealsAlwaysLookReal(double value, string expected) => Assert.Equal(expected, CellValue.FromReal(value).Display);

    [Fact]
    public void TextIsShownOnOneLineAndClipped()
    {
        Assert.Equal("a⏎b c", CellValue.FromText("a\nb\tc").Display);
        string longText = new('x', 1000);
        string shown = CellValue.FromText(longText).Display;
        Assert.Equal(CellValue.MaxDisplayLength + 1, shown.Length);
        Assert.EndsWith("…", shown, StringComparison.Ordinal);
        Assert.True(CellValue.FromInteger(5).IsNumeric);
        Assert.False(CellValue.Null.IsNumeric);
    }

    [Fact]
    public void BlobsShowAPrefixAndSize()
    {
        Assert.Equal("x'0102'", CellValue.FromBlob([1, 2]).Display);
        Assert.Equal("x'00000000000000000000000000000000…' (40 bytes)", CellValue.FromBlob(new byte[40]).Display);
    }
}

public class SqlTokenizerTests
{
    private static List<(string Text, SqlTokenKind Kind)> Lex(string sql)
    {
        List<SqlToken> tokens = [];
        SqlTokenizer.Tokenize(sql, tokens);
        Assert.Equal(sql.Length, tokens.Sum(t => t.Length));
        return [.. tokens.Where(t => t.Kind != SqlTokenKind.Whitespace).Select(t => (sql.Substring(t.Start, t.Length), t.Kind))];
    }

    [Fact]
    public void ClassifiesKeywordsFunctionsLiteralsAndComments()
    {
        List<(string, SqlTokenKind)> tokens = Lex("select count(*), 'it''s' AS \"x y\" -- note\nFROM t WHERE a >= 1.5e3 /* c */ AND b = :p;");
        Assert.Equal(
        [
            ("select", SqlTokenKind.Keyword), ("count", SqlTokenKind.Function), ("(", SqlTokenKind.Punctuation),
            ("*", SqlTokenKind.Operator), (")", SqlTokenKind.Punctuation), (",", SqlTokenKind.Punctuation),
            ("'it''s'", SqlTokenKind.String), ("AS", SqlTokenKind.Keyword), ("\"x y\"", SqlTokenKind.QuotedIdentifier),
            ("-- note", SqlTokenKind.Comment), ("FROM", SqlTokenKind.Keyword), ("t", SqlTokenKind.Identifier),
            ("WHERE", SqlTokenKind.Keyword), ("a", SqlTokenKind.Identifier), (">", SqlTokenKind.Operator),
            ("=", SqlTokenKind.Operator), ("1.5e3", SqlTokenKind.Number), ("/* c */", SqlTokenKind.Comment),
            ("AND", SqlTokenKind.Keyword), ("b", SqlTokenKind.Identifier), ("=", SqlTokenKind.Operator),
            (":p", SqlTokenKind.Parameter), (";", SqlTokenKind.Punctuation),
        ], tokens);
    }

    [Theory]
    [InlineData("SELECT 1", 1)]
    [InlineData("SELECT 1;", 1)]
    [InlineData("-- only a comment\n", 0)]
    [InlineData("SELECT ';'; INSERT INTO t VALUES (1);\n-- done", 2)]
    public void CountsStatements(string sql, int expected) => Assert.Equal(expected, SqlTokenizer.CountStatements(sql));

    [Fact]
    public void UnterminatedStringsAndCommentsRunToTheEnd()
    {
        Assert.Equal([("SELECT", SqlTokenKind.Keyword), ("'abc\ndef", SqlTokenKind.String)], Lex("SELECT 'abc\ndef"));
        Assert.Equal([("/* open\nstill", SqlTokenKind.Comment)], Lex("/* open\nstill"));
    }
}

public class QueryHistoryTests
{
    private static QueryHistoryEntry Entry(string sql) => new(sql, DateTimeOffset.UnixEpoch, TimeSpan.FromMilliseconds(3), true, 1, null);

    [Fact]
    public void NewestFirstAndRerunsMoveToTop()
    {
        var history = new QueryHistory();
        history.Add(Entry("SELECT 1"));
        history.Add(Entry("SELECT 2"));
        history.Add(Entry("  SELECT 1\n"));
        Assert.Equal(["  SELECT 1\n", "SELECT 2"], history.Entries.Select(e => e.Sql));
        Assert.Equal("SELECT 1", history.Entries[0].Summary);
        Assert.Equal("SELECT a, 'x  y' FROM t;", QueryHistoryEntry.Summarize("-- note\nSELECT a,\n  'x  y' /* c */ FROM t;"));
        Assert.Equal("-- only", QueryHistoryEntry.Summarize("-- only\n"));
    }

    [Fact]
    public void KeepsAtMostCapacityEntries()
    {
        var history = new QueryHistory();
        for (int i = 0; i < QueryHistory.Capacity + 10; i++)
        {
            history.Add(Entry($"SELECT {i}"));
        }
        Assert.Equal(QueryHistory.Capacity, history.Count);
        Assert.Equal($"SELECT {QueryHistory.Capacity + 9}", history.Entries[0].Sql);
    }
}

public class ColumnSizingTests
{
    private static QueryResult Result(params string[] values) => new()
    {
        Columns = [new ColumnInfo("name", "text"), new ColumnInfo("n", "int")],
        Rows = [.. values.Select(v => new[] { CellValue.FromText(v), CellValue.FromInteger(1) })],
    };

    private static float Measure(string text) => text.Length * 7;

    private static float Header(ColumnInfo column) => (column.Name.Length + column.DataType.Length) * 7 + ColumnSizing.HeaderGap;

    [Fact]
    public void FitsHeaderOrLongestValueWithinBounds()
    {
        var sizing = new ColumnSizing();
        sizing.Fit(Result("ab", "abcdefghijklmnopqrstuvwxyz"), Measure, Header);
        Assert.Equal(26 * 7 + ColumnSizing.CellPadding, sizing.Widths[0]);
        Assert.Equal(ColumnSizing.MinWidth, sizing.Widths[1]); // "n int" is narrow
        sizing.Fit(Result(new string('x', 500)), Measure, Header);
        Assert.Equal(ColumnSizing.MaxWidth, sizing.Widths[0]);
    }

    [Fact]
    public void ResizeKeepsUserWidthUntilAutoFit()
    {
        var sizing = new ColumnSizing();
        QueryResult result = Result("hello");
        sizing.Fit(result, Measure, Header);
        sizing.Resize(0, 300);
        Assert.Equal(300, sizing.Widths[0]);
        Assert.True(sizing.IsUserSet(0));
        Assert.Equal(300 + sizing.Widths[1], sizing.TotalWidth);
        sizing.Resize(1, 1);
        Assert.Equal(ColumnSizing.MinWidth, sizing.Widths[1]);
        sizing.AutoFit(0, result, Measure, Header);
        Assert.False(sizing.IsUserSet(0));
        Assert.Equal(ColumnSizing.FitColumn(result, 0, Measure, Header), sizing.Widths[0]);
    }

    [Fact]
    public void VisibleColumnsCoverTheViewportOnly()
    {
        var sizing = new ColumnSizing();
        sizing.Fit(new QueryResult
        {
            Columns = [.. Enumerable.Range(0, 20).Select(i => new ColumnInfo("c", ""))],
            Rows = [],
        }, Measure, _ => 100 - ColumnSizing.CellPadding);
        Assert.Equal(new Range(0, 3), sizing.VisibleColumns(0, 250));
        Assert.Equal(new Range(2, 6), sizing.VisibleColumns(250, 300));
        Assert.Equal(new Range(19, 20), sizing.VisibleColumns(1950, 300));
        Assert.Equal(500, sizing.Left(5));
    }
}

public class TextBufferTests
{
    [Fact]
    public void LinesAndPositions()
    {
        var buffer = new TextBuffer("SELECT *\nFROM t\n\nWHERE x");
        Assert.Equal(4, buffer.LineCount);
        Assert.Equal("FROM t", buffer.LineText(1).ToString());
        Assert.Equal("", buffer.LineText(2).ToString());
        Assert.Equal((3, 7), buffer.Position(buffer.Text.Length));
        Assert.Equal(9, buffer.Offset(1, 0));
        Assert.Equal(15, buffer.Offset(1, 99));
    }

    [Fact]
    public void VerticalMovesKeepTheGoalColumn()
    {
        var buffer = new TextBuffer("abcdef\nab\nabcdef");
        buffer.MoveTo(5, SelectionMode.Move);
        buffer.MoveDown(SelectionMode.Move);
        Assert.Equal((1, 2), buffer.Position(buffer.Head));
        buffer.MoveDown(SelectionMode.Move);
        Assert.Equal((2, 5), buffer.Position(buffer.Head));
        buffer.MoveDown(SelectionMode.Move);
        Assert.Equal(buffer.Text.Length, buffer.Head);
        buffer.MoveDocumentStart(SelectionMode.Move);
        buffer.MoveUp(SelectionMode.Move);
        Assert.Equal(0, buffer.Head);
    }

    [Fact]
    public void TypingSelectingAndDeleting()
    {
        var buffer = new TextBuffer();
        buffer.Insert("SELECT 1");
        buffer.MoveLeft(SelectionMode.Extend);
        Assert.Equal("1", buffer.SelectedText);
        buffer.Insert("42");
        Assert.Equal("SELECT 42", buffer.Text);
        buffer.MoveWordLeft(SelectionMode.Extend);
        Assert.Equal("42", buffer.SelectedText);
        buffer.Backspace();
        buffer.Backspace();
        Assert.Equal("SELECT", buffer.Text);
        buffer.MoveDocumentStart(SelectionMode.Move);
        buffer.Delete();
        Assert.Equal("ELECT", buffer.Text);
        buffer.SelectAll();
        buffer.Insert("x\r\ny");
        Assert.Equal("x\ny", buffer.Text);
        Assert.Equal(2, buffer.LineCount);
    }

    [Fact]
    public void NewlineKeepsIndentAndHomeTogglesFirstNonBlank()
    {
        var buffer = new TextBuffer("SELECT\n  a,");
        buffer.InsertNewline();
        Assert.Equal("SELECT\n  a,\n  ", buffer.Text);
        buffer.Insert("b");
        buffer.MoveLineStart(SelectionMode.Move);
        Assert.Equal((2, 2), buffer.Position(buffer.Head));
        buffer.MoveLineStart(SelectionMode.Move);
        Assert.Equal((2, 0), buffer.Position(buffer.Head));
        buffer.MoveLineEnd(SelectionMode.Extend);
        Assert.Equal("  b", buffer.SelectedText);
    }

    [Fact]
    public void UndoRedoRestoresTextAndSelection()
    {
        var buffer = new TextBuffer("a");
        buffer.Insert("b");
        buffer.Insert("c");
        Assert.True(buffer.Undo());
        Assert.Equal("ab", buffer.Text);
        Assert.True(buffer.Undo());
        Assert.Equal("a", buffer.Text);
        Assert.False(buffer.Undo());
        Assert.True(buffer.Redo());
        Assert.Equal("ab", buffer.Text);
        buffer.SetText("SELECT 1;");
        Assert.True(buffer.Undo());
        Assert.Equal("ab", buffer.Text);
    }

    [Fact]
    public void WordAndLineSelectionAndGraphemes()
    {
        var buffer = new TextBuffer("SELECT order_id FROM x\nnext");
        buffer.SelectWordAt(10);
        Assert.Equal("order_id", buffer.SelectedText);
        buffer.SelectLineAt(3);
        Assert.Equal("SELECT order_id FROM x\n", buffer.SelectedText);
        var emoji = new TextBuffer("a👍🏽");
        emoji.Backspace();
        Assert.Equal("a", emoji.Text);
    }
}

public class ResultSorterTests
{
    [Fact]
    public void SortsNullsNumbersTextLikeSqliteAndCyclesDirections()
    {
        var result = new QueryResult
        {
            Columns = [new ColumnInfo("v", "")],
            Rows =
            [
                [CellValue.FromText("b")], [CellValue.FromInteger(10)], [CellValue.Null], [CellValue.FromReal(2.5)], [CellValue.FromText("A")],
            ],
        };
        Assert.Equal([2, 3, 1, 4, 0], ResultSorter.Order(result, 0, SortDirection.Ascending));
        Assert.Equal([0, 4, 1, 3, 2], ResultSorter.Order(result, 0, SortDirection.Descending));
        Assert.Equal([0, 1, 2, 3, 4], ResultSorter.Order(result, 0, SortDirection.None));
        Assert.Equal(SortDirection.Ascending, ResultSorter.Next(SortDirection.None));
        Assert.Equal(SortDirection.None, ResultSorter.Next(SortDirection.Descending));
    }
}
