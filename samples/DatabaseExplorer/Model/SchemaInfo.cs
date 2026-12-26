namespace Gpui.Samples.DatabaseExplorer;

/// <summary>A table or view column from <c>pragma_table_info</c>.</summary>
public sealed record SchemaColumn(string Name, string DataType, bool IsPrimaryKey, bool NotNull);

/// <summary>What kind of schema object a sidebar row stands for.</summary>
public enum SchemaObjectKind : byte
{
    Table,
    View,
    Index,
}

/// <summary>A table or view with its columns and row count (null when counting failed, e.g. a broken view).</summary>
public sealed record SchemaRelation(string Name, SchemaObjectKind Kind, IReadOnlyList<SchemaColumn> Columns, long? RowCount);

/// <summary>An index on a table.</summary>
public sealed record SchemaIndex(string Name, string Table, bool IsUnique, IReadOnlyList<string> Columns);

/// <summary>One database's objects (port of cellar's <c>Database → Schema → Table/View</c> tree; SQLite has one schema).</summary>
public sealed record SchemaInfo(string DatabaseName, IReadOnlyList<SchemaRelation> Tables, IReadOnlyList<SchemaRelation> Views, IReadOnlyList<SchemaIndex> Indexes)
{
    public static SchemaInfo Empty(string name) => new(name, [], [], []);
}
