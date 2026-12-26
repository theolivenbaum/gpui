namespace Gpui.Samples.DiskUsage;

/// <summary>Total size and file count of one file extension.</summary>
public readonly record struct ExtensionTotal(string Extension, long Bytes, long Files)
{
    /// <summary>The label the legend shows: ".mp4", or "No extension".</summary>
    public string Label => Extension.Length == 0 ? "No extension" : Extension;
}

/// <summary>
/// Per-extension totals of a scan, largest first. The <see cref="ColoredCount"/> largest extensions get their own
/// treemap color (WinDirStat-style); the rest share the "Other" color.
/// </summary>
public sealed class ExtensionStats
{
    public const int ColoredCount = 10;

    private readonly Dictionary<string, int> _colorIndex = new(StringComparer.Ordinal);

    private ExtensionStats(List<ExtensionTotal> all)
    {
        all.Sort(static (a, b) => b.Bytes != a.Bytes ? b.Bytes.CompareTo(a.Bytes) : string.CompareOrdinal(a.Extension, b.Extension));
        All = all;
        for (int i = 0; i < Math.Min(ColoredCount, all.Count); i++)
        {
            _colorIndex[all[i].Extension] = i;
        }
        long otherBytes = 0, otherFiles = 0;
        for (int i = ColoredCount; i < all.Count; i++)
        {
            otherBytes += all[i].Bytes;
            otherFiles += all[i].Files;
        }
        Other = new ExtensionTotal("", otherBytes, otherFiles);
    }

    public static ExtensionStats Empty { get; } = new([]);

    /// <summary>Every extension, largest total first.</summary>
    public IReadOnlyList<ExtensionTotal> All { get; }

    /// <summary>The extensions with their own color, largest first.</summary>
    public IEnumerable<ExtensionTotal> Colored => All.Take(ColoredCount);

    /// <summary>The total of the extensions without their own color.</summary>
    public ExtensionTotal Other { get; }

    /// <summary>The palette slot of <paramref name="extension"/>, or -1 for "Other".</summary>
    public int ColorIndex(string extension) => _colorIndex.TryGetValue(extension, out int index) ? index : -1;

    /// <summary>Recomputes the totals from a tree (after files were moved to the trash).</summary>
    public static ExtensionStats From(FileNode root)
    {
        var builder = new Builder();
        Stack<FileNode> stack = new();
        stack.Push(root);
        while (stack.TryPop(out FileNode? node))
        {
            if (node.Kind == NodeKind.File)
            {
                builder.Add(node.Extension, node.Size);
            }
            foreach (FileNode child in node.Children)
            {
                stack.Push(child);
            }
        }
        return builder.Build();
    }

    /// <summary>Accumulates totals while a scan runs (single-threaded).</summary>
    public sealed class Builder
    {
        private readonly Dictionary<string, (long Bytes, long Files)> _totals = new(StringComparer.Ordinal);

        public void Add(string extension, long bytes)
        {
            ref (long Bytes, long Files) total = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(_totals, extension, out _);
            total.Bytes += bytes;
            total.Files++;
        }

        public ExtensionStats Build() => new([.. _totals.Select(static kv => new ExtensionTotal(kv.Key, kv.Value.Bytes, kv.Value.Files))]);
    }
}
