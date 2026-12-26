using System.IO.Compression;
using System.Text;

namespace Gpui.Samples.FileExplorer.Model;

/// <summary>
/// Generates a realistic home folder in a temporary directory for <c>--demo</c> and the screenshots: Desktop, Documents,
/// Downloads, Pictures, Music with documents, code, real PNG pictures and SVGs, a ZIP archive, a hidden folder and a
/// 2,000-file folder that shows off the virtualized list. Dates are spread over the past months, relative to now.
/// </summary>
public static class DemoTree
{
    /// <summary>Creates the tree under <paramref name="root"/> (a fresh temporary folder when null) and returns the home folder.</summary>
    public static string Create(string? root = null, DateTime? now = null)
    {
        root ??= Path.Combine(Path.GetTempPath(), "gpui-file-explorer-demo");
        string home = Path.Combine(root, "Home");
        if (Directory.Exists(home))
        {
            Directory.Delete(home, recursive: true);
        }
        DateTime clock = now ?? DateTime.Now;
        Builder b = new(clock);

        string desktop = b.Folder(home, "Desktop", TimeSpan.FromHours(2));
        b.Picture(desktop, "Screenshot 2026-12-18 at 10.14.32.png", 3, TimeSpan.FromDays(4));
        b.Text(desktop, "todo.txt", Todo, TimeSpan.FromMinutes(25));
        b.Blob(desktop, "Boarding Pass.pdf", 182_400, TimeSpan.FromDays(1.2));

        string documents = b.Folder(home, "Documents", TimeSpan.FromHours(1));
        string projects = b.Folder(documents, "Projects", TimeSpan.FromHours(3));
        string website = b.Folder(projects, "website", TimeSpan.FromHours(3));
        b.Text(website, "index.html", IndexHtml, TimeSpan.FromHours(3));
        b.Text(website, "style.css", StyleCss, TimeSpan.FromHours(5));
        b.Text(website, "app.js", AppJs, TimeSpan.FromDays(2));
        string explorer = b.Folder(projects, "file-explorer", TimeSpan.FromDays(1));
        b.Text(explorer, "README.md", Readme, TimeSpan.FromDays(1));
        b.Text(explorer, "Program.cs", ProgramCs, TimeSpan.FromDays(1.1));
        b.Text(explorer, "FileExplorer.csproj", Csproj, TimeSpan.FromDays(6));
        b.Folder(projects, "experiments", TimeSpan.FromDays(40));
        string invoices = b.Folder(documents, "Invoices 2026", TimeSpan.FromDays(9));
        for (int month = 1; month <= 12; month++)
        {
            b.Blob(invoices, $"Invoice {month:00}-2026.pdf", 48_000 + (month * 3_917), TimeSpan.FromDays(360 - (month * 29)));
        }
        string notes = b.Folder(documents, "Notes", TimeSpan.FromDays(2));
        b.Text(notes, "Ideas.md", "# Ideas\n\n- Tags with colors in the sidebar\n- Quick Look with the space bar\n- Column view\n", TimeSpan.FromDays(2));
        b.Text(notes, "Reading List.md", "# Reading list\n\n1. The Design of Everyday Things\n2. Thinking, Fast and Slow\n3. A Pattern Language\n", TimeSpan.FromDays(17));
        b.Picture(documents, "Cover Art.png", 0, TimeSpan.FromHours(5));
        b.Text(documents, "Logo.svg", LogoSvg, TimeSpan.FromDays(12));
        b.Text(documents, "Budget Q4.csv", BudgetCsv, TimeSpan.FromDays(3));
        b.Text(documents, "Project Brief.md", ProjectBrief, TimeSpan.FromMinutes(40));
        b.Text(documents, "Meeting Notes.md", MeetingNotes, TimeSpan.FromDays(1));
        b.Blob(documents, "Quarterly Report.pdf", 2_861_000, TimeSpan.FromDays(6));
        b.Blob(documents, "Pitch Deck.key", 14_300_000, TimeSpan.FromDays(8));
        b.Blob(documents, "Contract.docx", 84_200, TimeSpan.FromDays(31));
        b.Zip(documents, "Sources.zip", website, TimeSpan.FromDays(14));

        string downloads = b.Folder(home, "Downloads", TimeSpan.FromMinutes(12));
        b.Blob(downloads, "Installer.dmg", 84_500_000, TimeSpan.FromDays(3));
        b.Blob(downloads, "Podcast Episode 42.mp3", 38_200_000, TimeSpan.FromDays(5));
        b.Blob(downloads, "Keynote Recording.mp4", 412_000_000, TimeSpan.FromDays(11));
        b.Blob(downloads, "Report Final (1).pdf", 1_204_000, TimeSpan.FromMinutes(12));
        b.Picture(downloads, "photo-mountains.png", 1, TimeSpan.FromDays(2));
        b.Text(downloads, "diagram.svg", DiagramSvg, TimeSpan.FromDays(7));
        string sensor = b.Folder(downloads, "Sensor Data", TimeSpan.FromDays(20));
        for (int i = 1; i <= 2000; i++)
        {
            // Small files, written directly: a 2,000-row folder for the virtualized list.
            string path = Path.Combine(sensor, $"reading-{i:0000}.csv");
            File.WriteAllText(path, $"time,temperature,humidity\n{i},{20 + (i % 7)}.{i % 10},{40 + (i % 13)}\n");
            File.SetLastWriteTime(path, clock - TimeSpan.FromMinutes(20 * (2001 - i)) - TimeSpan.FromDays(20));
        }
        b.Touch(sensor, TimeSpan.FromDays(20));

        string pictures = b.Folder(home, "Pictures", TimeSpan.FromDays(2));
        string[] names = ["Sunset Ridge.png", "Alpine Lake.png", "Desert Dusk.png", "Northern Night.png", "Coastal Morning.png"];
        for (int i = 0; i < names.Length; i++)
        {
            b.Picture(pictures, names[i], i, TimeSpan.FromDays(2 + (i * 9)));
        }
        b.Text(pictures, "Logo.svg", LogoSvg, TimeSpan.FromDays(12));

        string music = b.Folder(home, "Music", TimeSpan.FromDays(30));
        b.Blob(music, "01 Morning Light.m4a", 7_400_000, TimeSpan.FromDays(60));
        b.Blob(music, "02 Long Road.m4a", 9_100_000, TimeSpan.FromDays(60));
        b.Blob(music, "03 Harbour.flac", 31_800_000, TimeSpan.FromDays(61));

        string config = b.Folder(home, ".config", TimeSpan.FromDays(90));
        b.Text(config, "settings.json", "{\n  \"theme\": \"system\"\n}\n", TimeSpan.FromDays(90));
        b.Text(home, ".profile", "export EDITOR=vim\n", TimeSpan.FromDays(120));

        // Folder dates last: creating children touched them.
        b.ApplyFolderDates();
        return home;
    }

    private sealed class Builder(DateTime now)
    {
        private readonly List<(string Path, DateTime Time)> _folders = [];

        public string Folder(string parent, string name, TimeSpan age)
        {
            string path = Path.Combine(parent, name);
            Directory.CreateDirectory(path);
            _folders.Add((path, now - age));
            return path;
        }

        public void Touch(string folder, TimeSpan age) => _folders.Add((folder, now - age));

        public void Text(string folder, string name, string contents, TimeSpan age)
        {
            string path = Path.Combine(folder, name);
            File.WriteAllText(path, contents.ReplaceLineEndings("\n"), Encoding.UTF8);
            File.SetLastWriteTime(path, now - age);
        }

        /// <summary>A file of the given size with no real contents (sparse where the file system allows it).</summary>
        public void Blob(string folder, string name, long size, TimeSpan age)
        {
            string path = Path.Combine(folder, name);
            using (FileStream stream = new(path, FileMode.Create, FileAccess.Write))
            {
                stream.SetLength(size);
            }
            File.SetLastWriteTime(path, now - age);
        }

        public void Picture(string folder, string name, int palette, TimeSpan age)
        {
            string path = Path.Combine(folder, name);
            using (FileStream stream = new(path, FileMode.Create, FileAccess.Write))
            {
                Landscape(stream, 480, 320, palette);
            }
            File.SetLastWriteTime(path, now - age);
        }

        public void Zip(string folder, string name, string source, TimeSpan age)
        {
            string path = Path.Combine(folder, name);
            File.Delete(path);
            ZipFile.CreateFromDirectory(source, path);
            File.SetLastWriteTime(path, now - age);
        }

        public void ApplyFolderDates()
        {
            for (int i = _folders.Count - 1; i >= 0; i--)
            {
                Directory.SetLastWriteTime(_folders[i].Path, _folders[i].Time);
            }
        }
    }

    private static readonly (uint SkyTop, uint SkyHorizon, uint Sun, uint Far, uint Mid, uint Near)[] s_palettes =
    [
        (0x2b1d4f, 0xf49a6b, 0xffe3b0, 0x8a5a7a, 0x553a5e, 0x2a1f38), // sunset
        (0x3f86c8, 0xcfe6f5, 0xfffbe8, 0x8fb2cc, 0x5b7f99, 0x2f4a5c), // alpine day
        (0x5a2f2a, 0xf2b45c, 0xfff0c0, 0xc27a4a, 0x8c4a30, 0x4a2418), // desert
        (0x07101f, 0x1f3a5f, 0xdfe8ff, 0x22344f, 0x16243a, 0x0a1220), // night
        (0x8cc6e8, 0xf8e2c8, 0xfff6dc, 0x9db8c8, 0x6f93a6, 0x3e5f70), // coast
    ];

    /// <summary>A small generated landscape: sky gradient, a sun with a soft glow and three ridges of hills.</summary>
    private static void Landscape(Stream output, int width, int height, int palette)
    {
        var p = s_palettes[palette % s_palettes.Length];
        byte[] rgb = new byte[width * height * 3];
        float sunX = width * (0.3f + (0.1f * palette)), sunY = height * 0.42f, sunRadius = height * 0.09f;
        for (int y = 0; y < height; y++)
        {
            float t = y / (float)height;
            for (int x = 0; x < width; x++)
            {
                (float r, float g, float b) = Mix(p.SkyTop, p.SkyHorizon, MathF.Min(1, t * 1.6f));
                float distance = MathF.Sqrt(((x - sunX) * (x - sunX)) + ((y - sunY) * (y - sunY)));
                float glow = MathF.Max(0, 1 - (distance / (sunRadius * 4)));
                (r, g, b) = Blend((r, g, b), Rgb(p.Sun), glow * glow * 0.6f);
                if (distance < sunRadius)
                {
                    (r, g, b) = Rgb(p.Sun);
                }
                (r, g, b) = Ridge(x, y, width, height, 0.55f, 0.08f, 0.013f, 1.3f, p.Far, (r, g, b));
                (r, g, b) = Ridge(x, y, width, height, 0.68f, 0.07f, 0.021f, 2.1f, p.Mid, (r, g, b));
                (r, g, b) = Ridge(x, y, width, height, 0.82f, 0.06f, 0.031f, 0.4f, p.Near, (r, g, b));
                int i = ((y * width) + x) * 3;
                rgb[i] = (byte)Math.Clamp(r, 0, 255);
                rgb[i + 1] = (byte)Math.Clamp(g, 0, 255);
                rgb[i + 2] = (byte)Math.Clamp(b, 0, 255);
            }
        }
        PngWriter.Write(output, width, height, rgb);
    }

    private static (float R, float G, float B) Ridge(int x, int y, int width, int height, float baseline, float amplitude, float frequency, float phase, uint color, (float R, float G, float B) under)
    {
        float top = height * (baseline - (amplitude * ((MathF.Sin((x * frequency) + phase) * 0.6f) + (MathF.Sin((x * frequency * 2.7f) + (phase * 3)) * 0.4f))));
        if (y < top)
        {
            return under;
        }
        // Slightly lighter at the ridge line, like haze.
        float depth = MathF.Min(1, (y - top) / (height * 0.25f));
        return Blend(Rgb(color), under, (1 - depth) * 0.15f);
    }

    private static (float R, float G, float B) Rgb(uint c) => ((c >> 16) & 0xff, (c >> 8) & 0xff, c & 0xff);

    private static (float R, float G, float B) Mix(uint a, uint b, float t) => Blend(Rgb(a), Rgb(b), t);

    private static (float R, float G, float B) Blend((float R, float G, float B) a, (float R, float G, float B) b, float t) =>
        (a.R + ((b.R - a.R) * t), a.G + ((b.G - a.G) * t), a.B + ((b.B - a.B) * t));

    private const string Todo = """
        - Send the Q4 budget to Maya
        - Book flights for the offsite
        - Review the website copy
        - Renew the domain (expires Jan 9)
        """;

    private const string ProjectBrief = """
        # Project Brief: File Explorer

        A fast, native-feeling file browser built on GPUI.

        ## Goals
        - Open any folder instantly; load listings off the UI thread.
        - List and icon views, sortable columns, multi-select.
        - Preview pane with thumbnails, text and metadata.

        ## Milestones
        1. Navigation and history — done
        2. File operations (rename, new folder, trash) — done
        3. File system watching — in review
        4. Quick Look and tags — next

        ## Team
        Maya (design), Jonas (engineering), Priya (QA)
        """;

    private const string MeetingNotes = """
        # Weekly sync — Dec 21

        Attendees: Maya, Jonas, Priya

        - Icon view spacing feels right; keep 8 px grid.
        - Preview pane: show image dimensions next.
        - Ship the beta to the design team on Friday.
        """;

    private const string BudgetCsv = """
        Category,October,November,December
        Hosting,1200,1200,1350
        Design tools,340,340,340
        Contractors,8200,7600,9100
        Travel,1900,450,2750
        Hardware,0,2499,0
        """;

    private const string Readme = """
        # file-explorer

        A Finder-like file browser. Run it with `dotnet run -- --demo`.
        """;

    private const string ProgramCs = """
        namespace Demo;

        public static class Program
        {
            public static void Main(string[] args) => Console.WriteLine("Hello, files!");
        }
        """;

    private const string Csproj = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <OutputType>Exe</OutputType>
            <TargetFramework>net11.0</TargetFramework>
          </PropertyGroup>
        </Project>
        """;

    private const string IndexHtml = """
        <!doctype html>
        <html lang="en">
          <head><title>Studio</title><link rel="stylesheet" href="style.css"></head>
          <body><h1>Hello from the studio</h1><script src="app.js"></script></body>
        </html>
        """;

    private const string StyleCss = """
        body { font-family: system-ui, sans-serif; margin: 4rem auto; max-width: 40rem; }
        h1 { font-weight: 600; letter-spacing: -0.02em; }
        """;

    private const string AppJs = """
        document.querySelector('h1').addEventListener('click', () => alert('Hi!'));
        """;

    private const string LogoSvg = """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 120 120">
          <defs><linearGradient id="g" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="#5ac8fa"/><stop offset="1" stop-color="#007aff"/></linearGradient></defs>
          <rect x="8" y="8" width="104" height="104" rx="26" fill="url(#g)"/>
          <path d="M34 44h22l6 8h24v28a6 6 0 0 1-6 6H40a6 6 0 0 1-6-6z" fill="#fff" opacity="0.95"/>
        </svg>
        """;

    private const string DiagramSvg = """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 200 120">
          <rect width="200" height="120" fill="#f5f5f7"/>
          <rect x="14" y="40" width="50" height="40" rx="8" fill="#34c759"/>
          <rect x="76" y="40" width="50" height="40" rx="8" fill="#007aff"/>
          <rect x="138" y="40" width="50" height="40" rx="8" fill="#af52de"/>
          <path d="M64 60h12M126 60h12" stroke="#1d1d1f" stroke-width="3"/>
        </svg>
        """;
}
