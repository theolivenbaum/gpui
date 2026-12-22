using System.Text.Json;
using System.Text.Json.Serialization;

namespace Gpui.Samples.DatabaseExplorer;

/// <summary>
/// One run of the query editor (port of cellar's <c>QueryHistoryRecord</c>), with the file name of the database it
/// ran on. Saved between runs by <see cref="HistoryStore"/>.
/// </summary>
public sealed record QueryHistoryEntry(string Sql, DateTimeOffset ExecutedAt, TimeSpan Elapsed, bool Success, int? RowCount, string? Error,
    string? Database = null)
{
    /// <summary>The SQL on one line for the history list, without comments when it has code.</summary>
    [JsonIgnore]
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

    /// <summary>Replaces the entries with <paramref name="entries"/> (newest first, as saved), keeping at most <see cref="Capacity"/>.</summary>
    public void Load(IEnumerable<QueryHistoryEntry> entries)
    {
        _entries.Clear();
        _entries.AddRange(entries.Take(Capacity));
    }
}

/// <summary>
/// Keeps the query history in a JSON file (<see cref="DefaultPath"/>: the app's folder under LocalApplicationData) so
/// it survives restarts. Serialization is source-generated (<see cref="HistoryJsonContext"/>), so it works trimmed
/// and with Native AOT. A missing or unreadable file is an empty history.
/// </summary>
public sealed class HistoryStore(string path)
{
    private readonly Lock _lock = new();
    private long _written;

    public string Path { get; } = path;

    /// <summary><c>&lt;LocalApplicationData&gt;/gpui-samples/DatabaseExplorer/history.json</c>.</summary>
    public static string DefaultPath => System.IO.Path.Combine(DemoDatabase.AppFolder, "history.json");

    /// <summary>Reads the saved entries, newest first (empty when there's no readable file).</summary>
    public List<QueryHistoryEntry> Load()
    {
        try
        {
            using FileStream stream = File.OpenRead(Path);
            HistoryFile? file = JsonSerializer.Deserialize(stream, HistoryJsonContext.Default.HistoryFile);
            return file?.Entries?.Where(e => e is { Sql: not null }).ToList() ?? [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return [];
        }
    }

    /// <summary>
    /// Writes <paramref name="entries"/> (call on the background executor). <paramref name="generation"/> increases with
    /// each change: a save older than the last one written is skipped, so saves finishing out of order keep the newest.
    /// The file is replaced atomically.
    /// </summary>
    public bool Save(IReadOnlyList<QueryHistoryEntry> entries, long generation)
    {
        lock (_lock)
        {
            if (generation < _written)
            {
                return false;
            }
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                string temp = Path + ".tmp";
                using (FileStream stream = File.Create(temp))
                {
                    JsonSerializer.Serialize(stream, new HistoryFile(1, [.. entries]), HistoryJsonContext.Default.HistoryFile);
                }
                File.Move(temp, Path, overwrite: true);
                _written = generation;
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }
}

/// <summary>The history file's shape.</summary>
public sealed record HistoryFile(int Version, List<QueryHistoryEntry> Entries);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(HistoryFile))]
internal sealed partial class HistoryJsonContext : JsonSerializerContext;
