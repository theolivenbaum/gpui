using System.Diagnostics;
using System.IO.Enumeration;

namespace Gpui.Samples.DiskUsage;

/// <summary>A point-in-time copy of a running scan's counters.</summary>
public readonly record struct ScanSnapshot(long Files, long Directories, long Bytes, long Errors, string CurrentPath)
{
    public long Entries => Files + Directories;
}

/// <summary>
/// Counters a scan updates from the background executor and the UI polls (the reference's <c>Progress</c>).
/// </summary>
public sealed class ScanProgress
{
    private long _files;
    private long _directories;
    private long _bytes;
    private long _errors;
    private volatile string _current = "";

    internal void AddFile(long bytes)
    {
        Interlocked.Increment(ref _files);
        Interlocked.Add(ref _bytes, bytes);
    }

    internal void AddDirectory(string path)
    {
        Interlocked.Increment(ref _directories);
        _current = path;
    }

    internal void AddError() => Interlocked.Increment(ref _errors);

    public ScanSnapshot Snapshot() => new(
        Interlocked.Read(ref _files), Interlocked.Read(ref _directories), Interlocked.Read(ref _bytes), Interlocked.Read(ref _errors), _current);
}

/// <summary>A finished scan.</summary>
public sealed record ScanResult(FileNode Root, ExtensionStats Extensions, TimeSpan Elapsed, long Errors);

/// <summary>
/// Walks a directory tree into <see cref="FileNode"/>s (a port of the reference's <c>scan.rs</c>). Symlinks are recorded
/// as leaves and never followed; unreadable directories are marked <see cref="FileNode.Unreadable"/> and the scan goes on.
/// Run it on the background executor; it checks <paramref name="cancellation"/> between entries.
/// </summary>
public static class Scanner
{
    private const int MaxDepth = 256;

    /// <summary>Kernel pseudo-filesystems that are skipped when a scan reaches them (their sizes are meaningless).</summary>
    private static readonly HashSet<string> s_pseudoFileSystems = OperatingSystem.IsLinux()
        ? new(StringComparer.Ordinal) { "/proc", "/sys", "/dev", "/run" }
        : [];

    private static readonly EnumerationOptions s_options = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
    };

    private readonly record struct Entry(string Name, NodeKind Kind, long Length, DateTime Modified);

    public static ScanResult Scan(string path, ScanProgress progress, CancellationToken cancellation = default)
    {
        string root = Path.GetFullPath(path);
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException($"“{path}” is not a folder.");
        }
        var stopwatch = Stopwatch.StartNew();
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
        var node = new FileNode(name.Length == 0 ? root : name, NodeKind.Directory, null, root)
        {
            Modified = Directory.GetLastWriteTimeUtc(root),
        };
        var extensions = new ExtensionStats.Builder();
        progress.AddDirectory(root);
        ScanDirectory(node, root, progress, extensions, cancellation);
        return new ScanResult(node, extensions.Build(), stopwatch.Elapsed, progress.Snapshot().Errors);
    }

    private static void ScanDirectory(FileNode node, string path, ScanProgress progress, ExtensionStats.Builder extensions, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        List<Entry> entries = [];
        try
        {
            var enumerable = new FileSystemEnumerable<Entry>(path, static (ref FileSystemEntry e) => new Entry(
                e.FileName.ToString(),
                // Links (including links to directories) are leaves: following them could loop or leave the tree.
                (e.Attributes & FileAttributes.ReparsePoint) != 0 ? NodeKind.Symlink : e.IsDirectory ? NodeKind.Directory : NodeKind.File,
                e.IsDirectory ? 0 : e.Length,
                e.LastWriteTimeUtc.UtcDateTime), s_options);
            foreach (Entry entry in enumerable)
            {
                entries.Add(entry);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            node.Unreadable = true;
            progress.AddError();
        }

        List<FileNode> children = new(entries.Count);
        long size = 0, items = 0;
        DateTime latest = node.Modified;
        foreach (Entry entry in entries)
        {
            cancellation.ThrowIfCancellationRequested();
            var child = new FileNode(entry.Name, entry.Kind, node) { Modified = entry.Modified };
            switch (entry.Kind)
            {
                case NodeKind.Directory:
                    string childPath = Path.Join(path, entry.Name);
                    if (s_pseudoFileSystems.Contains(childPath))
                    {
                        continue;
                    }
                    progress.AddDirectory(childPath);
                    if (node.Depth + 1 < MaxDepth)
                    {
                        ScanDirectory(child, childPath, progress, extensions, cancellation);
                    }
                    break;
                case NodeKind.File:
                    child.Size = entry.Length;
                    progress.AddFile(entry.Length);
                    extensions.Add(child.Extension, entry.Length);
                    break;
                case NodeKind.Symlink:
                    progress.AddFile(0);
                    break;
            }
            size += child.Size;
            items += child.Items + 1;
            if (child.Modified > latest)
            {
                latest = child.Modified;
            }
            children.Add(child);
        }
        node.Size = size;
        node.Items = items;
        node.Modified = latest;
        node.SetChildren(children);
    }
}
