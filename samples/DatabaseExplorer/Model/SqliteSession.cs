using System.Diagnostics;
using Microsoft.Data.Sqlite;

namespace Gpui.Samples.DatabaseExplorer;

/// <summary>
/// An open SQLite database: introspection and query execution (port of cellar's SQLite driver: <c>introspect</c>,
/// <c>query</c>, <c>decode</c>). Calls are synchronous and serialized; the views run them on the background executor.
/// </summary>
public sealed class SqliteSession : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly Lock _lock = new();

    private SqliteSession(string path, SqliteConnection connection)
    {
        Path = path;
        _connection = connection;
    }

    public string Path { get; }

    /// <summary>The file name shown in the sidebar and titlebar.</summary>
    public string DisplayName => System.IO.Path.GetFileName(Path);

    /// <summary>Opens an existing database file; throws <see cref="FileNotFoundException"/> or <see cref="SqliteException"/>.</summary>
    public static SqliteSession Open(string path, SqliteOpenMode mode = SqliteOpenMode.ReadWrite)
    {
        string full = System.IO.Path.GetFullPath(path);
        if (mode != SqliteOpenMode.ReadWriteCreate && !File.Exists(full))
        {
            throw new FileNotFoundException($"No such file: {full}", full);
        }
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = full, Mode = mode, Pooling = false }.ToString());
        try
        {
            connection.Open();
            // Fail now, not at the first query, when the file is not a database.
            using SqliteCommand probe = connection.CreateCommand();
            probe.CommandText = "SELECT count(*) FROM sqlite_master";
            probe.ExecuteScalar();
        }
        catch
        {
            connection.Dispose();
            throw;
        }
        return new SqliteSession(full, connection);
    }

    /// <summary>The SQLite library version, for the status bar.</summary>
    public string SqliteVersion => _connection.ServerVersion;

    /// <summary>Reads tables (with row counts), views and indexes from <c>sqlite_schema</c>.</summary>
    public SchemaInfo LoadSchema()
    {
        lock (_lock)
        {
            List<(string Name, string Type)> objects = [];
            List<SchemaIndex> indexes = [];
            using (SqliteCommand command = _connection.CreateCommand())
            {
                command.CommandText = "SELECT name, type, tbl_name FROM sqlite_master WHERE type IN ('table', 'view', 'index') AND name NOT LIKE 'sqlite_%' ORDER BY name COLLATE NOCASE";
                using SqliteDataReader reader = command.ExecuteReader();
                List<(string Name, string Table)> indexNames = [];
                while (reader.Read())
                {
                    string name = reader.GetString(0), type = reader.GetString(1);
                    if (type == "index")
                    {
                        indexNames.Add((name, reader.GetString(2)));
                    }
                    else
                    {
                        objects.Add((name, type));
                    }
                }
                reader.Close();
                foreach ((string name, string table) in indexNames)
                {
                    indexes.Add(new SchemaIndex(name, table, IsUniqueIndex(table, name), IndexColumns(name)));
                }
            }

            List<SchemaRelation> tables = [], views = [];
            foreach ((string name, string type) in objects)
            {
                bool isView = type == "view";
                var relation = new SchemaRelation(name, isView ? SchemaObjectKind.View : SchemaObjectKind.Table, Columns(name), CountRows(name));
                (isView ? views : tables).Add(relation);
            }
            return new SchemaInfo(DisplayName, tables, views, indexes);
        }
    }

    private List<SchemaColumn> Columns(string relation)
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = "SELECT name, type, pk, \"notnull\" FROM pragma_table_info($name) ORDER BY cid";
        command.Parameters.AddWithValue("$name", relation);
        List<SchemaColumn> columns = [];
        try
        {
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                columns.Add(new SchemaColumn(reader.GetString(0), reader.GetString(1).ToLowerInvariant(), reader.GetInt64(2) > 0, reader.GetInt64(3) != 0));
            }
        }
        catch (SqliteException)
        {
            // A view over a missing table has no readable columns; list it anyway.
        }
        return columns;
    }

    private long? CountRows(string relation)
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = $"SELECT count(*) FROM {QuoteIdentifier(relation)}";
        try
        {
            return (long)command.ExecuteScalar()!;
        }
        catch (SqliteException)
        {
            return null;
        }
    }

    private bool IsUniqueIndex(string table, string index)
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = "SELECT \"unique\" FROM pragma_index_list($table) WHERE name = $index";
        command.Parameters.AddWithValue("$table", table);
        command.Parameters.AddWithValue("$index", index);
        return command.ExecuteScalar() is long unique && unique != 0;
    }

    private List<string> IndexColumns(string index)
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = "SELECT name FROM pragma_index_info($index) ORDER BY seqno";
        command.Parameters.AddWithValue("$index", index);
        using SqliteDataReader reader = command.ExecuteReader();
        List<string> columns = [];
        while (reader.Read())
        {
            columns.Add(reader.IsDBNull(0) ? "<expr>" : reader.GetString(0));
        }
        return columns;
    }

    /// <summary>
    /// Runs every statement in <paramref name="sql"/> and returns the last statement's rows (up to
    /// <paramref name="maxRows"/>), or how many rows the statements changed. SQLite errors come back as
    /// <see cref="QueryError"/>; statements before the failing one stay applied, as in the sqlite3 shell.
    /// </summary>
    public Result Execute(string sql, int maxRows)
    {
        lock (_lock)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            try
            {
                using SqliteCommand command = _connection.CreateCommand();
                command.CommandText = sql;
                using SqliteDataReader reader = command.ExecuteReader();
                IReadOnlyList<ColumnInfo> columns = [];
                List<CellValue[]> rows = [];
                bool truncated = false;
                do
                {
                    if (reader.FieldCount == 0)
                    {
                        continue;
                    }
                    // Each statement that returns rows replaces the previous one's: the grid shows the last.
                    columns = ReadColumns(reader);
                    rows = [];
                    truncated = false;
                    while (reader.Read())
                    {
                        if (rows.Count == maxRows)
                        {
                            truncated = true;
                            break;
                        }
                        rows.Add(ReadRow(reader));
                    }
                    FillObservedTypes(reader, columns, rows);
                }
                while (reader.NextResult());
                int affected = reader.RecordsAffected;
                return new Result(new QueryResult
                {
                    Columns = columns,
                    Rows = rows,
                    RowsAffected = affected,
                    Truncated = truncated,
                    Elapsed = stopwatch.Elapsed,
                    Statements = SqlTokenizer.CountStatements(sql),
                }, null);
            }
            catch (SqliteException exception)
            {
                return new Result(null, new QueryError(CleanMessage(exception), stopwatch.Elapsed));
            }
        }
    }

    /// <summary>Either rows or an error.</summary>
    public readonly record struct Result(QueryResult? Value, QueryError? Error);

    private static ColumnInfo[] ReadColumns(SqliteDataReader reader)
    {
        var columns = new ColumnInfo[reader.FieldCount];
        for (int i = 0; i < columns.Length; i++)
        {
            // The declared type when the column comes from a table; expressions have none until a row is read.
            string declared = "";
            try
            {
                declared = reader.GetDataTypeName(i);
            }
            catch (InvalidOperationException)
            {
            }
            columns[i] = new ColumnInfo(reader.GetName(i), declared.ToLowerInvariant());
        }
        return columns;
    }

    /// <summary>Expression columns (<c>count(*)</c>, <c>a + b</c>) take the storage class of their first non-null value.</summary>
    private static void FillObservedTypes(SqliteDataReader reader, IReadOnlyList<ColumnInfo> columns, List<CellValue[]> rows)
    {
        if (columns is not ColumnInfo[] array)
        {
            return;
        }
        for (int i = 0; i < array.Length; i++)
        {
            if (array[i].DataType.Length > 0 && array[i].DataType != "blob" || reader.FieldCount <= i)
            {
                continue;
            }
            CellKind kind = CellKind.Null;
            foreach (CellValue[] row in rows)
            {
                if (!row[i].IsNull)
                {
                    kind = row[i].Kind;
                    break;
                }
            }
            string observed = kind switch
            {
                CellKind.Integer => "integer",
                CellKind.Real => "real",
                CellKind.Text => "text",
                CellKind.Blob => "blob",
                CellKind.Null => "",
            };
            array[i] = array[i] with { DataType = observed };
        }
    }

    /// <summary>Decodes one row by each value's storage class (cellar's <c>decode_cell</c>: the declared type is only a hint).</summary>
    private static CellValue[] ReadRow(SqliteDataReader reader)
    {
        var row = new CellValue[reader.FieldCount];
        for (int i = 0; i < row.Length; i++)
        {
            if (reader.IsDBNull(i))
            {
                row[i] = CellValue.Null;
                continue;
            }
            // GetFieldType reports the value's storage class for this row.
            Type type = reader.GetFieldType(i);
            row[i] = type == typeof(long) ? CellValue.FromInteger(reader.GetInt64(i))
                : type == typeof(double) ? CellValue.FromReal(reader.GetDouble(i))
                : type == typeof(byte[]) ? CellValue.FromBlob((byte[])reader.GetValue(i))
                : CellValue.FromText(reader.GetString(i));
        }
        return row;
    }

    /// <summary>SQLite's message without the ADO.NET prefix ("SQLite Error 1: 'no such table: x'." → "no such table: x").</summary>
    public static string CleanMessage(SqliteException exception)
    {
        string message = exception.Message;
        int open = message.IndexOf('\'', StringComparison.Ordinal);
        int close = message.LastIndexOf('\'');
        return message.StartsWith("SQLite Error", StringComparison.Ordinal) && open >= 0 && close > open
            ? message[(open + 1)..close]
            : message;
    }

    /// <summary>Quotes an identifier for SQL: <c>order items</c> → <c>"order items"</c>, doubling embedded quotes.</summary>
    public static string QuoteIdentifier(string name) => "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    /// <summary>The query clicking a table or view runs (as cellar's table browser opens a table).</summary>
    public static string BrowseQuery(string relation, int limit = 500)
    {
        bool plain = relation.Length > 0 && !char.IsDigit(relation[0]) && relation.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
            && !SqlTokenizer.IsKeyword(relation);
        return $"SELECT * FROM {(plain ? relation : QuoteIdentifier(relation))} LIMIT {limit};";
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _connection.Dispose();
        }
    }
}
