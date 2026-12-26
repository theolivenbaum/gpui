namespace Gpui.Samples.DiskUsage;

/// <summary>
/// Creates a realistic home-folder-like hierarchy for <c>--demo</c> and screenshots: movies, photo libraries, music,
/// documents, downloads, a developer folder with many small files, caches and a virtual machine image. Large files are
/// sparse (their length is set without writing data), so the tree takes seconds to make and almost no disk space.
/// The layout is deterministic.
/// </summary>
public static class DemoTree
{
    private const long KB = 1000, MB = 1000 * KB, GB = 1000 * MB;
    private const string Version = "v4";

    /// <summary>The demo folder in the temp directory, created on first use.</summary>
    public static string EnsureCreated()
    {
        string root = Path.Combine(Path.GetTempPath(), "gpui-disk-usage-demo-" + Version, "Demo");
        string marker = Path.Combine(Path.GetTempPath(), "gpui-disk-usage-demo-" + Version, ".complete");
        if (!File.Exists(marker))
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
            Create(root, DateTime.UtcNow);
            File.WriteAllText(marker, "");
        }
        return root;
    }

    /// <summary>Creates the demo hierarchy under <paramref name="root"/>, with modification times before <paramref name="now"/>.</summary>
    public static void Create(string root, DateTime now)
    {
        var rng = new Random(20240611);
        var writer = new Writer(rng, now);

        string movies = Path.Combine(root, "Movies");
        foreach (string name in new[] { "Vacation 2024.mp4", "Wedding Highlights.mp4", "Drone Footage.mov", "Concert.mp4", "Screen Recording 2025-03-14.mov", "Family Reunion.mp4" })
        {
            writer.File(Path.Combine(movies, name), rng.NextInt64(700 * MB, 4200 * MB));
        }
        writer.Files(Path.Combine(movies, "Clips"), "clip-{0:000}.mp4", 18, 40 * MB, 260 * MB);

        string photos = Path.Combine(root, "Pictures", "Photos Library");
        for (int year = 2021; year <= 2025; year++)
        {
            writer.Files(Path.Combine(photos, year.ToString(System.Globalization.CultureInfo.InvariantCulture)), "IMG_{0:0000}.jpg", rng.Next(40, 90), 2 * MB, 9 * MB);
            writer.Files(Path.Combine(photos, year.ToString(System.Globalization.CultureInfo.InvariantCulture)), "IMG_{0:0000}.heic", rng.Next(10, 30), 1 * MB, 4 * MB, start: 5000);
        }
        writer.Files(Path.Combine(root, "Pictures", "Exports"), "export-{0:00}.png", 24, 3 * MB, 22 * MB);
        writer.Files(Path.Combine(root, "Pictures", "Wallpapers"), "wallpaper-{0:00}.png", 12, 4 * MB, 18 * MB);

        string[] artists = ["Aurora Lane", "The Night Owls", "Miles Ahead", "Chamber Strings", "Neon Coast"];
        foreach (string artist in artists)
        {
            for (int album = 1; album <= rng.Next(1, 4); album++)
            {
                writer.Files(Path.Combine(root, "Music", artist, $"Album {album}"), "{0:00} Track.m4a", rng.Next(8, 14), 4 * MB, 12 * MB);
            }
        }
        writer.Files(Path.Combine(root, "Music", "Podcasts"), "episode-{0:000}.mp3", 30, 20 * MB, 70 * MB);

        string documents = Path.Combine(root, "Documents");
        writer.Files(Path.Combine(documents, "Work", "Reports"), "Quarterly Report Q{0}.pdf", 12, 300 * KB, 6 * MB);
        writer.Files(Path.Combine(documents, "Work", "Presentations"), "Keynote {0:00}.key", 9, 8 * MB, 140 * MB);
        writer.Files(Path.Combine(documents, "Work", "Spreadsheets"), "Budget {0:00}.xlsx", 14, 40 * KB, 3 * MB);
        writer.Files(Path.Combine(documents, "Personal"), "Letter {0:00}.docx", 20, 20 * KB, 900 * KB);
        writer.Files(Path.Combine(documents, "Scans"), "scan-{0:000}.pdf", 40, 200 * KB, 4 * MB);
        writer.Files(Path.Combine(documents, "Notes"), "note-{0:000}.md", 60, 1 * KB, 40 * KB);

        string downloads = Path.Combine(root, "Downloads");
        foreach ((string name, long size) in new[]
        {
            ("ubuntu-24.04-desktop-amd64.iso", 5_900 * MB), ("Xcode_16.dmg", 3_100 * MB), ("Blender-4.2.dmg", 340 * MB),
            ("Figma-125.pkg", 260 * MB), ("dataset-2025.zip", 1_250 * MB), ("fonts.zip", 48 * MB), ("invoice-0425.pdf", 220 * KB),
        })
        {
            writer.File(Path.Combine(downloads, name), size);
        }
        writer.Files(Path.Combine(downloads, "Archives"), "backup-{0:00}.tar.gz", 8, 80 * MB, 900 * MB);

        string developer = Path.Combine(root, "Developer");
        foreach (string project in new[] { "gpui-app", "website", "ml-experiments" })
        {
            string dir = Path.Combine(developer, project);
            writer.Files(Path.Combine(dir, "src"), "Module{0:00}.cs", rng.Next(20, 45), 2 * KB, 60 * KB);
            writer.Files(Path.Combine(dir, "tests"), "Module{0:00}Tests.cs", rng.Next(8, 20), 2 * KB, 30 * KB);
            writer.Files(Path.Combine(dir, ".git", "objects", "pack"), "pack-{0:00}.pack", rng.Next(2, 5), 20 * MB, 220 * MB);
            writer.Files(Path.Combine(dir, "build"), "obj-{0:000}.o", rng.Next(30, 60), 40 * KB, 3 * MB);
            for (int p = 0; p < 14; p++)
            {
                writer.Files(Path.Combine(dir, "node_modules", $"package-{p:00}", "dist"), "index-{0:00}.js", rng.Next(3, 12), 2 * KB, 400 * KB);
            }
        }
        writer.Files(Path.Combine(developer, "ml-experiments", "checkpoints"), "epoch-{0:00}.pt", 10, 400 * MB, 1_200 * MB);
        writer.Files(Path.Combine(developer, "ml-experiments", "data"), "shard-{0:000}.parquet", 24, 60 * MB, 180 * MB);

        string library = Path.Combine(root, "Library");
        foreach (string app in new[] { "com.apple.Safari", "com.spotify.client", "com.microsoft.VSCode", "org.mozilla.firefox" })
        {
            writer.Files(Path.Combine(library, "Caches", app), "cache-{0:000}.db", rng.Next(10, 40), 100 * KB, 40 * MB);
        }
        writer.Files(Path.Combine(library, "Application Support", "Mail"), "mailbox-{0:00}.sqlite", 6, 50 * MB, 600 * MB);
        writer.Files(Path.Combine(library, "Logs"), "system-{0:000}.log", 50, 10 * KB, 8 * MB);

        writer.File(Path.Combine(root, "Virtual Machines", "Ubuntu.utm", "Data", "disk0.qcow2"), 14_500 * MB);
        writer.File(Path.Combine(root, "Virtual Machines", "Windows 11.utm", "Data", "disk0.qcow2"), 21_000 * MB);
        writer.File(Path.Combine(root, "Virtual Machines", "Windows 11.utm", "config.plist"), 4 * KB);

        writer.File(Path.Combine(root, ".zsh_history"), 180 * KB);
        writer.File(Path.Combine(root, "Desktop", "Screenshot 2025-11-02.png"), 2_400 * KB);
        writer.File(Path.Combine(root, "Desktop", "todo.txt"), 3 * KB);

        StampDirectories(root);

        // A symlink back up the tree: the scanner must list it without following it (no cycle).
        try
        {
            File.CreateSymbolicLink(Path.Combine(root, "Desktop", "Home Link"), root);
        }
        catch (IOException)
        {
            // Some file systems (and unprivileged Windows) refuse symlinks; the demo works without one.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Gives every folder the time of its newest entry, as if its files had been written in place.</summary>
    private static DateTime StampDirectories(string directory)
    {
        DateTime latest = default;
        foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
        {
            DateTime time = Directory.Exists(entry) ? StampDirectories(entry) : File.GetLastWriteTimeUtc(entry);
            if (time > latest)
            {
                latest = time;
            }
        }
        if (latest != default)
        {
            Directory.SetLastWriteTimeUtc(directory, latest);
        }
        return latest;
    }

    private sealed class Writer(Random rng, DateTime now)
    {
        public void File(string path, long size)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write))
            {
                // Sparse: the length is set without writing data.
                stream.SetLength(size);
            }
            System.IO.File.SetLastWriteTimeUtc(path, now - TimeSpan.FromHours(Math.Pow(rng.NextDouble(), 2.5) * 24 * 900));
        }

        public void Files(string directory, string pattern, int count, long minSize, long maxSize, int start = 1)
        {
            for (int i = 0; i < count; i++)
            {
                // Skewed sizes (a few big, many small), as real folders are.
                double t = Math.Pow(rng.NextDouble(), 2.2);
                long size = minSize + (long)((maxSize - minSize) * t);
                File(Path.Combine(directory, string.Format(System.Globalization.CultureInfo.InvariantCulture, pattern, start + i)), size);
            }
        }
    }
}
