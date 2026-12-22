namespace Gpui.Samples.DiskUsage;

/// <summary>What a scanned entry is. Symlinks are recorded but never followed.</summary>
public enum NodeKind : byte
{
    Directory,
    File,
    Symlink,
}

/// <summary>
/// One entry of a scanned tree (a port of the reference app's <c>Node</c>, extended with files, a parent link and the
/// file extension). Sizes are logical file lengths summed over the subtree; <see cref="Items"/> counts every entry below
/// a directory. Children are kept sorted by size, largest first, which is the order the charts lay them out in.
/// </summary>
public sealed class FileNode
{
    private static readonly List<FileNode> s_noChildren = [];
    private readonly string? _rootPath;
    private List<FileNode> _children = s_noChildren;

    public FileNode(string name, NodeKind kind, FileNode? parent, string? rootPath = null)
    {
        Name = name;
        Kind = kind;
        Parent = parent;
        _rootPath = rootPath;
        Depth = parent is null ? 0 : parent.Depth + 1;
        Extension = kind == NodeKind.File ? ExtensionOf(name) : "";
    }

    public string Name { get; }
    public NodeKind Kind { get; }
    public FileNode? Parent { get; private set; }
    public int Depth { get; }

    /// <summary>Lower-case extension with its dot (".mp4"), or "" for directories and extensionless files.</summary>
    public string Extension { get; }

    /// <summary>Logical size in bytes (directories: the sum of their subtree).</summary>
    public long Size { get; set; }

    /// <summary>Entries below a directory (files, directories and links), recursively; 0 for files.</summary>
    public long Items { get; set; }

    /// <summary>Last write time (directories: the latest in their subtree).</summary>
    public DateTime Modified { get; set; }

    /// <summary>The directory could not be read (permissions, I/O error); its size is what could be counted.</summary>
    public bool Unreadable { get; set; }

    public bool IsDirectory => Kind == NodeKind.Directory;

    public IReadOnlyList<FileNode> Children => _children;

    public bool HasChildren => _children.Count > 0;

    /// <summary>The absolute path: the scan root's path for the root, else the parent's path plus the name.</summary>
    public string FullPath => Parent is null ? _rootPath ?? Name : Path.Combine(Parent.FullPath, Name);

    internal void SetChildren(List<FileNode> children)
    {
        children.Sort(BySizeDescending);
        _children = children;
    }

    /// <summary>Whether this node is <paramref name="ancestor"/> or lies below it.</summary>
    public bool IsWithin(FileNode ancestor)
    {
        for (FileNode? n = this; n is not null; n = n.Parent)
        {
            if (ReferenceEquals(n, ancestor))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>The nodes from the root down to this node, inclusive.</summary>
    public List<FileNode> PathFromRoot()
    {
        List<FileNode> path = [];
        for (FileNode? n = this; n is not null; n = n.Parent)
        {
            path.Add(n);
        }
        path.Reverse();
        return path;
    }

    /// <summary>
    /// Removes this node from its parent (after it was moved to the trash) and subtracts its size and items from every
    /// ancestor. Returns false for the root.
    /// </summary>
    public bool Detach()
    {
        if (Parent is not { } parent)
        {
            return false;
        }
        if (ReferenceEquals(parent._children, s_noChildren) || !parent._children.Remove(this))
        {
            return false;
        }
        long items = Items + 1;
        for (FileNode? n = parent; n is not null; n = n.Parent)
        {
            n.Size -= Size;
            n.Items -= items;
            // Re-sort the changed parent among its siblings so the charts keep largest-first order.
            n.Parent?._children.Sort(BySizeDescending);
        }
        Parent = null;
        return true;
    }

    /// <summary>The fraction of the parent's size this node takes (1 for the root or an empty parent).</summary>
    public double FractionOfParent => Parent is { Size: > 0 } p ? (double)Size / p.Size : 1;

    private static readonly Comparison<FileNode> BySizeDescending = static (a, b) =>
    {
        int bySize = b.Size.CompareTo(a.Size);
        return bySize != 0 ? bySize : string.CompareOrdinal(a.Name, b.Name);
    };

    public static string ExtensionOf(string name)
    {
        int dot = name.LastIndexOf('.');
        // Dotfiles (".bashrc") and names ending in a dot have no extension.
        if (dot <= 0 || dot == name.Length - 1 || name.Length - dot > 12)
        {
            return "";
        }
        return name[dot..].ToLowerInvariant();
    }

    public override string ToString() => $"{Name} ({Format.Size(Size)})";
}
