namespace Gpui.Samples.DiskUsage.Tests;

/// <summary>A throwaway directory tree for scanner and view tests.</summary>
internal sealed class TempTree : IDisposable
{
    public TempTree()
    {
        Root = Path.Combine(Path.GetTempPath(), "gpui-du-test-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string File(string relative, long size)
    {
        string path = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        stream.SetLength(size);
        return path;
    }

    public string Dir(string relative)
    {
        string path = Path.Combine(Root, relative);
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>
    /// A small "home folder": media (big), documents (medium), code (many small files), an empty folder and a
    /// symlink pointing back to the root.
    /// </summary>
    public static TempTree Sample()
    {
        var tree = new TempTree();
        tree.File("Media/movie.mp4", 6_000_000);
        tree.File("Media/clip.mp4", 2_000_000);
        tree.File("Media/Photos/a.jpg", 900_000);
        tree.File("Media/Photos/b.jpg", 600_000);
        tree.File("Docs/report.pdf", 400_000);
        tree.File("Docs/notes.txt", 50_000);
        for (int i = 0; i < 12; i++)
        {
            tree.File($"Code/src/file{i:00}.cs", 1_000 + (i * 100));
        }
        tree.File("readme", 10);
        tree.Dir("Empty");
        System.IO.File.CreateSymbolicLink(Path.Combine(tree.Root, "loop"), tree.Root);
        return tree;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
