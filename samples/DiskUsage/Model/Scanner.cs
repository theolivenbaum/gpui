using System.Diagnostics;
using System.IO.Enumeration;
using Gpui.Scheduler;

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

    /// <summary>Scans <paramref name="path"/> on the calling thread.</summary>
    public static ScanResult Scan(string path, ScanProgress progress, CancellationToken cancellation = default) =>
        ScanAsync(path, progress, null, cancellation).GetAwaiter().GetResult();

    /// <summary>
    /// Scans <paramref name="path"/>. With an <paramref name="executor"/>, the folders of the first
    /// <see cref="ParallelDepth"/> levels are scanned as concurrent background tasks (disk scans wait on I/O, so this
    /// pays off even on one core), like the reference's rayon pool.
    /// </summary>
    public static async Task<ScanResult> ScanAsync(string path, ScanProgress progress, BackgroundExecutor? executor, CancellationToken cancellation = default)
    {
        string root = Path.GetFullPath(path);
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException($"“{path}” is not a folder.");
        }
        var stopwatch = Stopwatch.StartNew();
        var node = new FileNode(DisplayName(root), NodeKind.Directory, null, root)
        {
            Modified = Directory.GetLastWriteTimeUtc(root),
        };
        progress.AddDirectory(root);
        await ScanDirectory(node, root, progress, executor, cancellation);
        ExtensionStats extensions = ExtensionStats.From(node);
        return new ScanResult(node, extensions, stopwatch.Elapsed, progress.Snapshot().Errors);
    }

    /// <summary>Folders this many levels deep or less scan their subfolders concurrently.</summary>
    public const int ParallelDepth = 2;

    /// <summary>The name shown for a scanned folder ("/" and drive roots keep their path).</summary>
    public static string DisplayName(string path)
    {
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return name.Length == 0 ? path : name;
    }

    private static async ValueTask ScanDirectory(FileNode node, string path, ScanProgress progress, BackgroundExecutor? executor, CancellationToken cancellation)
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
        List<Task>? concurrent = null;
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
                    if (node.Depth + 1 >= MaxDepth)
                    {
                        break;
                    }
                    if (executor is not null && node.Depth < ParallelDepth)
                    {
                        (concurrent ??= []).Add(executor.Spawn(() => ScanDirectory(child, childPath, progress, executor, cancellation).AsTask()));
                    }
                    else
                    {
                        await ScanDirectory(child, childPath, progress, null, cancellation);
                    }
                    break;
                case NodeKind.File:
                    child.Size = entry.Length;
                    progress.AddFile(entry.Length);
                    break;
                case NodeKind.Symlink:
                    progress.AddFile(0);
                    break;
            }
            children.Add(child);
        }
        if (concurrent is not null)
        {
            // Awaited on the executor's scheduler (no ConfigureAwait(false)) so tests stay deterministic.
            await Task.WhenAll(concurrent);
        }

        long size = 0, items = 0;
        DateTime latest = node.Modified;
        foreach (FileNode child in children)
        {
            size += child.Size;
            items += child.Items + 1;
            if (child.Modified > latest)
            {
                latest = child.Modified;
            }
        }
        node.Size = size;
        node.Items = items;
        node.Modified = latest;
        node.SetChildren(children);
    }
}
