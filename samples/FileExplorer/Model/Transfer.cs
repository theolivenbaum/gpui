using System.Globalization;

namespace Gpui.Samples.FileExplorer.Model;

/// <summary>Copy the items, or move them (cut and paste, a drag within a volume).</summary>
public enum TransferKind : byte
{
    Copy,
    Move,
}

/// <summary>What to do with an item whose name is already taken at the destination (rustyfiles' <c>Resolve</c>).</summary>
public enum ConflictChoice : byte
{
    /// <summary>Copy or move it under a free name, "name (2).ext".</summary>
    KeepBoth,
    /// <summary>Delete what's there first.</summary>
    Replace,
    /// <summary>Leave this item where it is.</summary>
    Skip,
}

/// <summary>
/// A copy or move of <see cref="Sources"/> into <see cref="Destination"/>. <see cref="Conflicts"/> answers name clashes;
/// an item pasted into its own folder always keeps both (Finder and Explorer make a copy beside it).
/// </summary>
public sealed record TransferJob(IReadOnlyList<string> Sources, string Destination, TransferKind Kind)
{
    public ConflictChoice Conflicts { get; init; } = ConflictChoice.KeepBoth;
}

/// <summary>What a transfer did: each item it placed (source → result), the ones it skipped, and the first error.</summary>
public sealed record TransferResult(IReadOnlyList<(string Source, string Result)> Placed, IReadOnlyList<string> Skipped, string? Error, bool Cancelled);

/// <summary>
/// Progress of a running transfer, written by the background copy and read by the foreground (so it is plain
/// <see cref="Interlocked"/>/<see cref="Volatile"/> fields, no locks): bytes and items done out of the totals, and the
/// item being copied.
/// </summary>
public sealed class TransferProgress
{
    private long _bytesDone;
    private long _totalBytes;
    private int _itemsDone;
    private string _current = "";

    public long BytesDone => Interlocked.Read(ref _bytesDone);
    public long TotalBytes => Interlocked.Read(ref _totalBytes);
    public int ItemsDone => Volatile.Read(ref _itemsDone);
    public int TotalItems { get; internal set; }
    public string CurrentName => Volatile.Read(ref _current);

    /// <summary>0–1 by bytes (by items when there are no bytes to copy, e.g. a move within a volume).</summary>
    public double Fraction
    {
        get
        {
            long total = TotalBytes;
            if (total > 0)
            {
                return Math.Clamp((double)BytesDone / total, 0, 1);
            }
            return TotalItems == 0 ? 0 : Math.Clamp((double)ItemsDone / TotalItems, 0, 1);
        }
    }

    internal void SetTotalBytes(long bytes) => Interlocked.Exchange(ref _totalBytes, bytes);
    internal void AddBytes(long bytes) => Interlocked.Add(ref _bytesDone, bytes);
    internal void ItemDone() => Interlocked.Increment(ref _itemsDone);
    internal void Current(string name) => Volatile.Write(ref _current, name);
}

/// <summary>
/// Copies and moves files and folders (rustyfiles' <c>rf-linux::ops</c> transfer, reduced): sizes up front for the
/// progress, a 1 MiB chunked copy that reports bytes and checks for cancellation, a rename for moves within a volume and
/// copy-then-delete across volumes. Blocking: run it on the background executor.
/// </summary>
public static class FileTransfer
{
    private const int ChunkSize = 1 << 20;

    /// <summary>The items of <paramref name="job"/> whose name is taken at the destination (not counting items already there).</summary>
    public static IReadOnlyList<string> FindConflicts(IReadOnlyList<string> sources, string destination)
    {
        List<string> conflicts = [];
        foreach (string source in sources)
        {
            string target = Path.Combine(destination, NameOf(source));
            if (!IsSameFolder(Parent(source), destination) && FileOperations.Exists(target))
            {
                conflicts.Add(source);
            }
        }
        return conflicts;
    }

    /// <summary>Whether moving or copying <paramref name="source"/> into <paramref name="destination"/> would put a folder inside itself.</summary>
    public static bool IsInsideItself(string source, string destination)
    {
        string from = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        string to = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        return NavigationHistory.PathsEqual(from, to)
            || to.StartsWith(from + Path.DirectorySeparatorChar, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether a move from <paramref name="source"/> to <paramref name="destination"/> stays on one volume (so a drag moves rather than copies).</summary>
    public static bool SameVolume(string source, string destination)
    {
        string a = VolumeOf(source), b = VolumeOf(destination);
        return string.Equals(a, b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static string VolumeOf(string path)
    {
        string full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows())
        {
            return Path.GetPathRoot(full) ?? full;
        }
        // The longest mount point that contains the path.
        string best = "/";
        try
        {
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                string root = drive.RootDirectory.FullName;
                if (root.Length > best.Length && (full + "/").StartsWith(Path.TrimEndingDirectorySeparator(root) + "/", StringComparison.Ordinal))
                {
                    best = root;
                }
            }
        }
        catch (IOException)
        {
        }
        return best;
    }

    /// <summary>"name (2).ext", "name (3).ext"…: the first free name in <paramref name="folder"/> (a folder's whole name is its stem).</summary>
    public static string KeepBothName(string folder, string name, bool isFolder, ICollection<string>? taken = null)
    {
        string stem = name, extension = "";
        if (!isFolder && FileEntry.ExtensionOf(name).Length > 0)
        {
            extension = Path.GetExtension(name);
            stem = name[..^extension.Length];
        }
        for (int n = 2; n < 100_000; n++)
        {
            string candidate = Path.Combine(folder, $"{stem} ({n.ToString(CultureInfo.InvariantCulture)}){extension}");
            if (!FileOperations.Exists(candidate) && taken?.Contains(candidate) != true)
            {
                return candidate;
            }
        }
        return Path.Combine(folder, name);
    }

    /// <summary>Runs <paramref name="job"/>, reporting into <paramref name="progress"/>. Stops between chunks when <paramref name="cancellation"/> fires.</summary>
    public static TransferResult Run(TransferJob job, TransferProgress progress, CancellationToken cancellation = default)
    {
        List<(string, string)> placed = [];
        List<string> skipped = [];
        HashSet<string> planned = [];
        progress.TotalItems = job.Sources.Count;
        bool needsCopy = job.Kind == TransferKind.Copy || job.Sources.Any(s => !SameVolume(s, job.Destination));
        if (needsCopy)
        {
            progress.SetTotalBytes(job.Sources.Sum(s => job.Kind == TransferKind.Move && SameVolume(s, job.Destination) ? 0 : SizeOf(s)));
        }
        try
        {
            foreach (string source in job.Sources)
            {
                cancellation.ThrowIfCancellationRequested();
                string name = NameOf(source);
                progress.Current(name);
                bool isFolder = Directory.Exists(source) && new DirectoryInfo(source).LinkTarget is null;
                if (isFolder && IsInsideItself(source, job.Destination))
                {
                    throw new IOException($"“{name}” can't be put inside itself.");
                }
                bool sameFolder = IsSameFolder(Parent(source), job.Destination);
                string target = Path.Combine(job.Destination, name);
                if (sameFolder)
                {
                    if (job.Kind == TransferKind.Move)
                    {
                        // Moving into the folder it's already in does nothing.
                        skipped.Add(source);
                        progress.ItemDone();
                        continue;
                    }
                    target = KeepBothName(job.Destination, name, isFolder, planned);
                }
                else if (FileOperations.Exists(target) || planned.Contains(target))
                {
                    switch (job.Conflicts)
                    {
                        case ConflictChoice.Skip:
                            skipped.Add(source);
                            progress.ItemDone();
                            progress.AddBytes(job.Kind == TransferKind.Copy ? SizeOf(source) : 0);
                            continue;
                        case ConflictChoice.KeepBoth:
                            target = KeepBothName(job.Destination, name, isFolder, planned);
                            break;
                        case ConflictChoice.Replace:
                            FileOperations.Delete([target]);
                            break;
                    }
                }
                planned.Add(target);
                if (job.Kind == TransferKind.Move && SameVolume(source, job.Destination))
                {
                    MoveItem(source, target, isFolder);
                }
                else
                {
                    CopyItem(source, target, isFolder, progress, cancellation);
                    if (job.Kind == TransferKind.Move)
                    {
                        FileOperations.Delete([source]);
                    }
                }
                placed.Add((source, target));
                progress.ItemDone();
            }
        }
        catch (OperationCanceledException)
        {
            return new TransferResult(placed, skipped, null, Cancelled: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new TransferResult(placed, skipped, e.Message, Cancelled: false);
        }
        return new TransferResult(placed, skipped, null, Cancelled: false);
    }

    /// <summary>Moves items back where they came from (undo of a move): each <c>Result</c> to its <c>Source</c>, keeping both on a clash.</summary>
    public static IReadOnlyList<(string Source, string Result)> MoveBack(IReadOnlyList<(string Source, string Result)> placed)
    {
        List<(string, string)> moved = [];
        foreach ((string source, string result) in placed)
        {
            if (!FileOperations.Exists(result))
            {
                continue;
            }
            bool isFolder = Directory.Exists(result);
            string target = FileOperations.Exists(source) ? KeepBothName(Parent(source), NameOf(source), isFolder) : source;
            Directory.CreateDirectory(Parent(target));
            if (SameVolume(result, Parent(target)))
            {
                MoveItem(result, target, isFolder);
            }
            else
            {
                CopyItem(result, target, isFolder, new TransferProgress(), CancellationToken.None);
                FileOperations.Delete([result]);
            }
            moved.Add((result, target));
        }
        return moved;
    }

    /// <summary>Bytes in a file, or in everything under a folder (links count as nothing).</summary>
    public static long SizeOf(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                return new FileInfo(path).Length;
            }
            if (!Directory.Exists(path) || new DirectoryInfo(path).LinkTarget is not null)
            {
                return 0;
            }
            long total = 0;
            foreach (FileInfo file in new DirectoryInfo(path).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 }))
            {
                if (file.LinkTarget is null)
                {
                    total += file.Length;
                }
            }
            return total;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static void MoveItem(string source, string target, bool isFolder)
    {
        if (isFolder)
        {
            Directory.Move(source, target);
        }
        else
        {
            File.Move(source, target, overwrite: false);
        }
    }

    private static void CopyItem(string source, string target, bool isFolder, TransferProgress progress, CancellationToken cancellation)
    {
        if (!isFolder)
        {
            CopyFile(source, target, progress, cancellation);
            return;
        }
        Directory.CreateDirectory(target);
        foreach (string entry in Directory.EnumerateFileSystemEntries(source))
        {
            cancellation.ThrowIfCancellationRequested();
            string child = Path.Combine(target, Path.GetFileName(entry));
            bool childFolder = Directory.Exists(entry) && new DirectoryInfo(entry).LinkTarget is null;
            CopyItem(entry, child, childFolder, progress, cancellation);
        }
    }

    private static void CopyFile(string source, string target, TransferProgress progress, CancellationToken cancellation)
    {
        FileInfo info = new(source);
        if (info.LinkTarget is { } link)
        {
            File.CreateSymbolicLink(target, link);
            return;
        }
        // Copy to a hidden part file, then rename, so a cancelled copy leaves nothing half-written under the real name.
        string part = Path.Combine(Parent(target), "." + Path.GetFileName(target) + ".part");
        byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(ChunkSize);
        try
        {
            using (FileStream from = new(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.SequentialScan))
            using (FileStream to = new(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1))
            {
                int read;
                while ((read = from.Read(buffer, 0, ChunkSize)) > 0)
                {
                    if (cancellation.IsCancellationRequested)
                    {
                        break;
                    }
                    to.Write(buffer, 0, read);
                    progress.AddBytes(read);
                }
            }
            if (cancellation.IsCancellationRequested)
            {
                File.Delete(part);
                cancellation.ThrowIfCancellationRequested();
            }
            File.Move(part, target, overwrite: false);
            File.SetLastWriteTimeUtc(target, info.LastWriteTimeUtc);
        }
        catch
        {
            if (File.Exists(part))
            {
                File.Delete(part);
            }
            throw;
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    internal static string NameOf(string path) => Path.GetFileName(Path.TrimEndingDirectorySeparator(path));

    internal static string Parent(string path) => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) ?? path;

    private static bool IsSameFolder(string a, string b) => NavigationHistory.PathsEqual(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b));
}
