namespace Gpui.Samples.FileExplorer.Model;

/// <summary>A sidebar item: a name, the folder it opens and its icon.</summary>
public sealed record Place(string Name, string Path, IconSource Icon);

/// <summary>The sidebar's Favorites and Locations (rustyfiles' <c>places</c>).</summary>
public static class Places
{
    /// <summary>Home, Desktop, Documents, Downloads, Pictures, Music (those that exist) under <paramref name="home"/>.</summary>
    public static IReadOnlyList<Place> Favorites(string home)
    {
        List<Place> places = [new("Home", home, Symbol.Home)];
        (string Name, IconSource Icon)[] folders = [("Desktop", Icons.Desktop), ("Documents", Icons.DocumentsFolder), ("Downloads", Icons.Downloads), ("Pictures", Symbol.Image), ("Music", Icons.Audio)];
        foreach ((string name, IconSource icon) in folders)
        {
            string path = System.IO.Path.Combine(home, name);
            if (Directory.Exists(path))
            {
                places.Add(new Place(name, path, icon));
            }
        }
        return places;
    }

    /// <summary>
    /// Mounted volumes: drive letters on Windows; the root and <c>/Volumes</c> on macOS; the root and removable media
    /// (<c>/media</c>, <c>/run/media</c>, as GNOME Files lists them) on Linux, leaving out the many pseudo file systems.
    /// </summary>
    public static IReadOnlyList<Place> Locations()
    {
        List<Place> places = [];
        DriveInfo[] drives;
        try
        {
            drives = DriveInfo.GetDrives();
        }
        catch (IOException)
        {
            return [new Place(RootName(), "/", Icons.Drive)];
        }
        foreach (DriveInfo drive in drives)
        {
            string root = drive.RootDirectory.FullName;
            if (!IsUserVolume(drive, root))
            {
                continue;
            }
            string name = root == "/" ? RootName() : VolumeName(drive, root);
            IconSource icon = drive.DriveType is DriveType.Removable or DriveType.CDRom ? Icons.Eject : drive.DriveType == DriveType.Network ? Icons.Network : Icons.Drive;
            if (!places.Any(p => p.Path == root))
            {
                places.Add(new Place(name, root, icon));
            }
        }
        if (places.Count == 0 && !OperatingSystem.IsWindows())
        {
            places.Add(new Place(RootName(), "/", Icons.Drive));
        }
        return places;
    }

    private static bool IsUserVolume(DriveInfo drive, string root)
    {
        if (OperatingSystem.IsWindows())
        {
            return drive.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Network or DriveType.CDRom;
        }
        if (root == "/")
        {
            return true;
        }
        string[] prefixes = OperatingSystem.IsMacOS() ? ["/Volumes/"] : ["/media/", "/run/media/"];
        return prefixes.Any(p => root.StartsWith(p, StringComparison.Ordinal)) && SafeIsReady(drive);
    }

    private static bool SafeIsReady(DriveInfo drive)
    {
        try
        {
            return drive.IsReady;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static string RootName() => OperatingSystem.IsMacOS() ? "Macintosh HD" : "File System";

    private static string VolumeName(DriveInfo drive, string root)
    {
        string label = "";
        try
        {
            label = drive.IsReady ? drive.VolumeLabel : "";
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        if (OperatingSystem.IsWindows())
        {
            string letter = root.TrimEnd('\\');
            return label.Length > 0 && label != letter ? $"{label} ({letter})" : $"Local Disk ({letter})";
        }
        return label.Length > 0 && label != root ? label : System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(root));
    }
}
