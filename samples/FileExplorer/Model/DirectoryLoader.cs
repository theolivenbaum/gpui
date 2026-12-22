namespace Gpui.Samples.FileExplorer.Model;

/// <summary>A folder's contents as read from disk, or why it could not be read.</summary>
public sealed record DirectoryListing(string Path, IReadOnlyList<FileEntry> Entries, string? Error)
{
    public bool Succeeded => Error is null;
}

/// <summary>Reads folders. Blocking file system work: the views call it on the background executor.</summary>
public static class DirectoryLoader
{
    private static readonly EnumerationOptions s_options = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
    };

    public static DirectoryListing Load(string path, CancellationToken cancellation = default)
    {
        try
        {
            DirectoryInfo directory = new(path);
            if (!directory.Exists)
            {
                return new DirectoryListing(path, [], "The folder doesn't exist.");
            }
            List<FileEntry> entries = [];
            foreach (FileSystemInfo info in directory.EnumerateFileSystemInfos("*", s_options))
            {
                cancellation.ThrowIfCancellationRequested();
                if (Read(info) is { } entry)
                {
                    entries.Add(entry);
                }
            }
            return new DirectoryListing(path, entries, null);
        }
        catch (UnauthorizedAccessException)
        {
            return new DirectoryListing(path, [], "You don't have permission to see this folder's contents.");
        }
        catch (IOException e)
        {
            return new DirectoryListing(path, [], e.Message);
        }
    }

    /// <summary>One item; null when it vanished while being read.</summary>
    public static FileEntry? Read(FileSystemInfo info)
    {
        try
        {
            bool isLink = info.LinkTarget is not null;
            bool isFolder = info is DirectoryInfo;
            if (isLink && !isFolder && Directory.Exists(info.FullName))
            {
                isFolder = true;
            }
            long size = info is FileInfo file && !isFolder ? SafeLength(file) : 0;
            bool hidden = info.Name.StartsWith('.') || (OperatingSystem.IsWindows() && info.Attributes.HasFlag(FileAttributes.Hidden));
            return new FileEntry(info.FullName, isFolder ? EntryKind.Folder : EntryKind.File, size, info.LastWriteTime, info.CreationTime, hidden, isLink);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static FileEntry? Read(string path) =>
        Directory.Exists(path) ? Read(new DirectoryInfo(path)) : File.Exists(path) ? Read(new FileInfo(path)) : null;

    private static long SafeLength(FileInfo file)
    {
        try
        {
            return file.Length;
        }
        catch (IOException)
        {
            return 0;
        }
    }

    private static bool IsUnder(string path, string root) =>
        path.StartsWith(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
        && (path.Length == root.Length || Path.EndsInDirectorySeparator(root) || path[root.Length] == Path.DirectorySeparatorChar);

    /// <summary>How many items a folder holds (the info pane's "Contents"); null when it can't be read.</summary>
    public static int? CountItems(string path)
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(path, "*", s_options).Count();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Free space on the volume holding <paramref name="path"/>, for the status bar; null when unknown.</summary>
    public static long? AvailableSpace(string path)
    {
        try
        {
            DriveInfo? best = null;
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                string root = drive.RootDirectory.FullName;
                if (IsUnder(path, root)
                    && (best is null || root.Length > best.RootDirectory.FullName.Length) && drive.IsReady)
                {
                    best = drive;
                }
            }
            return best?.AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
