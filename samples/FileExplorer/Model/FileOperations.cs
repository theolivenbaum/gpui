using System.Globalization;
using System.Text;

namespace Gpui.Samples.FileExplorer.Model;

/// <summary>
/// The file operations the browser offers (rustyfiles' <c>ops</c>, <c>new_folders</c>, <c>rename</c> and its freedesktop
/// trash): new folder, rename, move to the trash and permanent delete. Blocking: callers run them on the background
/// executor. Expected failures come back as <see cref="IOException"/>/<see cref="UnauthorizedAccessException"/>.
/// </summary>
public static class FileOperations
{
    public const string UntitledFolder = "untitled folder";

    /// <summary>Why <paramref name="name"/> can't name an item, or null when it can.</summary>
    public static string? ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "A name can't be empty.";
        }
        if (name is "." or "..")
        {
            return $"The name “{name}” is reserved.";
        }
        if (name.IndexOfAny(['/', '\0']) >= 0 || (OperatingSystem.IsWindows() && name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
        {
            return "A name can't contain “/”.";
        }
        return name.Length > 255 ? "The name is too long." : null;
    }

    /// <summary>"untitled folder", then "untitled folder 2", 3... (Finder's numbering): the first name not taken in <paramref name="parent"/>.</summary>
    public static string UniqueName(string parent, string name)
    {
        string candidate = name;
        string stem = Path.GetFileNameWithoutExtension(name);
        string extension = Path.GetExtension(name);
        if (Directory.Exists(Path.Combine(parent, name)))
        {
            // A folder's whole name is its stem ("archive.v2" stays one name).
            stem = name;
            extension = "";
        }
        for (int n = 2; Exists(Path.Combine(parent, candidate)); n++)
        {
            candidate = $"{stem} {n.ToString(CultureInfo.InvariantCulture)}{extension}";
        }
        return candidate;
    }

    /// <summary>Creates a new, uniquely named folder in <paramref name="parent"/> and returns its path.</summary>
    public static string CreateFolder(string parent, string name = UntitledFolder)
    {
        string path = Path.Combine(parent, UniqueName(parent, name));
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>Renames <paramref name="path"/> in place; returns the new path. A change of letter case alone is allowed.</summary>
    public static string Rename(string path, string newName)
    {
        if (ValidateName(newName) is { } error)
        {
            throw new IOException(error);
        }
        string parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) ?? throw new IOException("Can't rename a volume.");
        string target = Path.Combine(parent, newName);
        if (string.Equals(path, target, StringComparison.Ordinal))
        {
            return path;
        }
        bool caseOnly = string.Equals(path, target, StringComparison.OrdinalIgnoreCase);
        if (!caseOnly && Exists(target))
        {
            throw new IOException($"The name “{newName}” is already taken. Please choose a different name.");
        }
        if (Directory.Exists(path))
        {
            if (caseOnly)
            {
                // Case-insensitive file systems refuse a direct case-only move of a folder: go through a temporary name.
                string temporary = Path.Combine(parent, "." + newName + "." + Guid.NewGuid().ToString("N")[..8]);
                Directory.Move(path, temporary);
                Directory.Move(temporary, target);
            }
            else
            {
                Directory.Move(path, target);
            }
        }
        else if (File.Exists(path) || new FileInfo(path).LinkTarget is not null)
        {
            File.Move(path, target);
        }
        else
        {
            throw new FileNotFoundException($"“{Path.GetFileName(path)}” no longer exists.", path);
        }
        return target;
    }

    /// <summary>Deletes items permanently (folders with everything in them).</summary>
    public static void Delete(IEnumerable<string> paths)
    {
        foreach (string path in paths)
        {
            FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            if (info is DirectoryInfo directory && directory.LinkTarget is null)
            {
                directory.Delete(recursive: true);
            }
            else if (info.Exists || info.LinkTarget is not null)
            {
                info.Delete();
            }
        }
    }

    /// <summary>The trash folder this platform uses, or null where the sample doesn't support one (Windows uses the Recycle Bin).</summary>
    public static string? DefaultTrashDirectory()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsMacOS())
        {
            return Path.Combine(home, ".Trash");
        }
        if (OperatingSystem.IsWindows())
        {
            return null;
        }
        string dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } xdg ? xdg : Path.Combine(home, ".local", "share");
        return Path.Combine(dataHome, "Trash");
    }

    /// <summary>
    /// Moves items to the trash: the Recycle Bin on Windows, <c>~/.Trash</c> on macOS, the freedesktop.org trash
    /// (<c>files/</c> plus a <c>.trashinfo</c> in <c>info/</c>, so desktop trash apps can restore it) elsewhere.
    /// <paramref name="trashDirectory"/> overrides the location (tests).
    /// </summary>
    /// <returns>Each item's original path and where it went in the trash (null in the Recycle Bin, which the sample can't restore from).</returns>
    public static IReadOnlyList<(string Original, string? Trashed)> MoveToTrash(IEnumerable<string> paths, string? trashDirectory = null)
    {
        trashDirectory ??= DefaultTrashDirectory();
        List<(string, string?)> moved = [];
        foreach (string path in paths)
        {
            if (trashDirectory is null && OperatingSystem.IsWindows())
            {
                RecycleOnWindows(path);
                moved.Add((path, null));
                continue;
            }
            if (trashDirectory is null)
            {
                throw new IOException("This system has no trash.");
            }
            moved.Add((path, MoveToTrashDirectory(path, trashDirectory, freedesktop: !OperatingSystem.IsMacOS() || trashDirectory != DefaultTrashDirectory())));
        }
        return moved;
    }

    /// <summary>Puts trashed items back (undo of Move to Trash), removing their freedesktop.org <c>.trashinfo</c>; keeps both on a clash.</summary>
    public static IReadOnlyList<(string Source, string Result)> PutBack(IReadOnlyList<(string Original, string? Trashed)> items)
    {
        List<(string Original, string Result)> placed = [];
        foreach ((string original, string? trashed) in items)
        {
            if (trashed is null)
            {
                continue;
            }
            placed.Add((original, trashed));
        }
        IReadOnlyList<(string Source, string Result)> restored = FileTransfer.MoveBack(placed);
        foreach ((string _, string? trashed) in items)
        {
            if (trashed is not null && Path.GetDirectoryName(trashed) is { } files && Path.GetFileName(files) == "files"
                && Path.GetDirectoryName(files) is { } trash)
            {
                string info = Path.Combine(trash, "info", Path.GetFileName(trashed) + ".trashinfo");
                if (File.Exists(info))
                {
                    File.Delete(info);
                }
            }
        }
        return restored;
    }

    private static string MoveToTrashDirectory(string path, string trash, bool freedesktop)
    {
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        string files = freedesktop ? Path.Combine(trash, "files") : trash;
        Directory.CreateDirectory(files);
        string unique = UniqueName(files, name);
        string target = Path.Combine(files, unique);
        if (freedesktop)
        {
            string info = Path.Combine(trash, "info");
            Directory.CreateDirectory(info);
            // Percent-encode the original path as the spec asks (RFC 2396 escaping of everything but unreserved and "/").
            StringBuilder escaped = new();
            foreach (byte b in Encoding.UTF8.GetBytes(Path.GetFullPath(path)))
            {
                char c = (char)b;
                if (char.IsAsciiLetterOrDigit(c) || c is '/' or '-' or '_' or '.' or '~')
                {
                    escaped.Append(c);
                }
                else
                {
                    escaped.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
                }
            }
            string contents = $"[Trash Info]\nPath={escaped}\nDeletionDate={DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)}\n";
            File.WriteAllText(Path.Combine(info, unique + ".trashinfo"), contents);
        }
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Move(path, target);
            }
            else
            {
                File.Move(path, target);
            }
            return target;
        }
        catch (IOException)
        {
            // Another volume: the trash can't take it by a rename; leave no orphaned .trashinfo behind.
            if (freedesktop)
            {
                File.Delete(Path.Combine(trash, "info", unique + ".trashinfo"));
            }
            throw;
        }
    }

    private static void RecycleOnWindows(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        if (Directory.Exists(path))
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
        else
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
    }

    internal static bool Exists(string path) => File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget is not null;
}
