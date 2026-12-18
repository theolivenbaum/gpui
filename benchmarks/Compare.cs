// Aggregates benchmark runs from run.sh into a Markdown comparison (median of per-run medians).
// Usage: dotnet run Compare.cs -- <directory with cs_N.jsonl and rust_N.jsonl>
using System.Globalization;
using System.Text.Json;

string dir = args[0];
var cs = Load("cs_");
var rust = Load("rust_");
var inv = CultureInfo.InvariantCulture;

Console.WriteLine("| Benchmark | Rust GPUI | C# port | C# / Rust | C# alloc/op |");
Console.WriteLine("|---|---:|---:|---:|---:|");
foreach (string name in cs.Keys.Union(rust.Keys).Order())
{
    string r = rust.TryGetValue(name, out var rv) ? Format(Median(rv.Select(x => x.Ns))) : "—";
    string c = cs.TryGetValue(name, out var cv) ? Format(Median(cv.Select(x => x.Ns))) : "—";
    string ratio = rv is not null && cv is not null ? (Median(cv.Select(x => x.Ns)) / Median(rv.Select(x => x.Ns))).ToString("0.00", inv) + "×" : "—";
    string alloc = cv is not null ? Bytes(Median(cv.Select(x => x.Alloc))) : "—";
    Console.WriteLine($"| `{name}` | {r} | {c} | {ratio} | {alloc} |");
}

Dictionary<string, List<(double Ns, double Alloc)>> Load(string prefix)
{
    var result = new Dictionary<string, List<(double, double)>>();
    foreach (string file in Directory.GetFiles(dir, prefix + "*.jsonl"))
    {
        foreach (string line in File.ReadLines(file))
        {
            if (!line.StartsWith('{'))
            {
                continue;
            }
            using JsonDocument doc = JsonDocument.Parse(line);
            JsonElement root = doc.RootElement;
            string name = root.GetProperty("name").GetString()!;
            double alloc = root.TryGetProperty("alloc_bytes", out JsonElement a) ? a.GetDouble() : 0;
            if (!result.TryGetValue(name, out var list))
            {
                result[name] = list = [];
            }
            list.Add((root.GetProperty("median_ns").GetDouble(), alloc));
        }
    }
    return result;
}

static double Median(IEnumerable<double> values)
{
    double[] sorted = [.. values.Order()];
    return sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[(sorted.Length / 2) - 1] + sorted[sorted.Length / 2]) / 2;
}

static string Format(double ns) => ns switch
{
    >= 1_000_000 => (ns / 1_000_000).ToString("0.00", CultureInfo.InvariantCulture) + " ms",
    >= 1_000 => (ns / 1_000).ToString("0.0", CultureInfo.InvariantCulture) + " µs",
    _ => ns.ToString("0", CultureInfo.InvariantCulture) + " ns",
};

static string Bytes(double b) => b switch
{
    >= 1024 * 1024 => (b / 1024 / 1024).ToString("0.0", CultureInfo.InvariantCulture) + " MB",
    >= 1024 => (b / 1024).ToString("0.0", CultureInfo.InvariantCulture) + " KB",
    _ => b.ToString("0", CultureInfo.InvariantCulture) + " B",
};
