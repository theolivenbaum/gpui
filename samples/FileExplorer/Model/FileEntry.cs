namespace Gpui.Samples.FileExplorer.Model;

/// <summary>Whether a listing item is a folder or a file (symbolic links take their target's kind).</summary>
public enum EntryKind
{
    Folder,
    File,
}

/// <summary>
/// One item of a directory listing (rustyfiles' <c>rf_core::entry::Entry</c>): its name, kind, size and dates, with the
/// lower-case extension and the file type worked out once when the listing is read.
/// </summary>
public sealed class FileEntry
{
    public FileEntry(string fullPath, EntryKind kind, long size, DateTime modified, DateTime created, bool isHidden = false, bool isLink = false)
    {
        FullPath = fullPath;
        Name = Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (Name.Length == 0)
        {
            Name = fullPath;
        }
        Kind = kind;
        Size = size;
        Modified = modified;
        Created = created;
        IsHidden = isHidden;
        IsLink = isLink;
        Extension = kind == EntryKind.File ? ExtensionOf(Name) : "";
        Type = kind == EntryKind.Folder ? FileType.Folder : FileTypes.Classify(Extension);
    }

    public string Name { get; }
    public string FullPath { get; }
    public EntryKind Kind { get; }
    /// <summary>Bytes for a file; 0 for a folder.</summary>
    public long Size { get; }
    public DateTime Modified { get; }
    public DateTime Created { get; }
    public bool IsHidden { get; }
    /// <summary>A symbolic link (shown with the type of what it points to).</summary>
    public bool IsLink { get; }
    /// <summary>Lower-case extension without the dot; empty for folders and names without one (".bashrc" has none).</summary>
    public string Extension { get; }
    public FileType Type { get; }

    public bool IsFolder => Kind == EntryKind.Folder;

    /// <summary>Length of the name without its extension: what rename selects first, as Finder does.</summary>
    public int StemLength => Extension.Length == 0 ? Name.Length : Name.Length - Extension.Length - 1;

    public static string ExtensionOf(string name)
    {
        int dot = name.LastIndexOf('.');
        return dot > 0 && dot < name.Length - 1 ? name[(dot + 1)..].ToLowerInvariant() : "";
    }

    public override string ToString() => FullPath;
}
