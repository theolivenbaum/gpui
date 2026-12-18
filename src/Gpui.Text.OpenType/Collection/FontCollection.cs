using System.Buffers;
using Gpui.Text.OpenType.Tables;
using Microsoft.Win32.SafeHandles;
using static Gpui.Text.OpenType.BigEndian;

namespace Gpui.Text.OpenType.Collection;

/// <summary>Generic CSS font families.</summary>
public enum GenericFontFamily : byte
{
    SansSerif,
    Serif,
    Monospace,
    SystemUi,
}

/// <summary>
/// What the collection knows about one face without loading it: read from the <c>name</c>,
/// <c>OS/2</c>, <c>head</c> and <c>post</c> tables only.
/// </summary>
public sealed record FontDescriptor(
    string? Path,
    int FaceIndex,
    string FamilyName,
    string LegacyFamilyName,
    string SubfamilyName,
    string FullName,
    string PostScriptName,
    FontWeight Weight,
    FontStyle Style,
    FontStretch Stretch,
    bool IsMonospace);

/// <summary>A font request in CSS terms.</summary>
public readonly record struct FontQuery(string Family, FontWeight Weight, FontStyle Style, FontStretch Stretch)
{
    public FontQuery(string family) : this(family, FontWeight.Normal, FontStyle.Normal, FontStretch.Normal) { }
}

/// <summary>
/// An index of font faces from directories, files and in-memory data, with CSS-style matching
/// by family, stretch, style and weight. Directories are scanned lazily on first query (or
/// eagerly with <see cref="ScanAsync"/>), reading only a few small tables per face; faces are
/// loaded on first use and cached. Thread-safe.
/// </summary>
public sealed class FontCollection
{
    private sealed class Entry(FontDescriptor descriptor, FontFace? face)
    {
        public FontDescriptor Descriptor { get; } = descriptor;
        public FontFace? Face { get; set; } = face;
        public bool Failed { get; set; }
    }

    private readonly Lock _lock = new();
    private readonly List<Entry> _entries = [];
    private readonly List<string> _pendingDirectories = [];
    private readonly Dictionary<(int Codepoint, ushort Weight, FontStyle Style), Entry?> _fallbackCache = [];
    private readonly FontDataLoading _loading;

    public FontCollection(FontDataLoading loading = FontDataLoading.MemoryMap)
    {
        _loading = loading;
    }

    /// <summary>Creates a collection over the platform's standard font directories.</summary>
    public static FontCollection CreateSystem(FontDataLoading loading = FontDataLoading.MemoryMap)
    {
        var collection = new FontCollection(loading);
        foreach (var dir in GetSystemFontDirectories())
        {
            collection.AddDirectory(dir);
        }
        return collection;
    }

    /// <summary>The standard font directories of the current OS that exist.</summary>
    public static IReadOnlyList<string> GetSystemFontDirectories()
    {
        var dirs = new List<string>();
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
        {
            string windir = Environment.GetEnvironmentVariable("WINDIR") ?? @"C:\Windows";
            dirs.Add(System.IO.Path.Combine(windir, "Fonts"));
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            dirs.Add(System.IO.Path.Combine(local, "Microsoft", "Windows", "Fonts"));
        }
        else if (OperatingSystem.IsMacOS())
        {
            dirs.Add("/System/Library/Fonts");
            dirs.Add("/Library/Fonts");
            dirs.Add(System.IO.Path.Combine(home, "Library", "Fonts"));
        }
        else
        {
            string dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } x
                ? x
                : System.IO.Path.Combine(home, ".local", "share");
            dirs.Add(System.IO.Path.Combine(dataHome, "fonts"));
            dirs.Add(System.IO.Path.Combine(home, ".fonts"));
            string dataDirs = Environment.GetEnvironmentVariable("XDG_DATA_DIRS") is { Length: > 0 } d ? d : "/usr/local/share:/usr/share";
            foreach (var part in dataDirs.Split(':', StringSplitOptions.RemoveEmptyEntries))
            {
                dirs.Add(System.IO.Path.Combine(part, "fonts"));
            }
        }
        return dirs.Where(Directory.Exists).Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <summary>Queues a directory (searched recursively) for scanning on first query.</summary>
    public void AddDirectory(string path)
    {
        lock (_lock)
        {
            _pendingDirectories.Add(path);
            _fallbackCache.Clear();
        }
    }

    /// <summary>Indexes one font file or collection now. Returns the number of faces added.</summary>
    public int AddFile(string path)
    {
        var found = new List<FontDescriptor>();
        IndexFile(path, found);
        lock (_lock)
        {
            foreach (var d in found)
            {
                _entries.Add(new Entry(d, null));
            }
            _fallbackCache.Clear();
        }
        return found.Count;
    }

    /// <summary>Adds every face of in-memory font data (e.g. embedded assets). Returns the faces added.</summary>
    public IReadOnlyList<FontFace> AddFontData(ReadOnlyMemory<byte> data)
    {
        var faces = FontFace.LoadAll(data);
        lock (_lock)
        {
            foreach (var face in faces)
            {
                _entries.Add(new Entry(Describe(face), face));
            }
            _fallbackCache.Clear();
        }
        return faces;
    }

    /// <summary>Scans queued directories on a background thread.</summary>
    public Task ScanAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => EnsureScanned(cancellationToken), cancellationToken);

    /// <summary>Snapshot of every indexed face.</summary>
    public IReadOnlyList<FontDescriptor> Descriptors
    {
        get
        {
            EnsureScanned(default);
            lock (_lock)
            {
                return _entries.Select(e => e.Descriptor).ToArray();
            }
        }
    }

    /// <summary>Distinct typographic family names, sorted.</summary>
    public IReadOnlyList<string> FamilyNames
    {
        get
        {
            EnsureScanned(default);
            lock (_lock)
            {
                return _entries.Select(e => e.Descriptor.FamilyName).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Order(StringComparer.OrdinalIgnoreCase).ToArray();
            }
        }
    }

    /// <summary>Finds the face that best matches <paramref name="query"/>, or null if no face has that family.</summary>
    public FontDescriptor? Match(in FontQuery query) => MatchEntry(query)?.Descriptor;

    /// <summary>Loads the face that best matches <paramref name="query"/>, or null.</summary>
    public FontFace? MatchFace(in FontQuery query) => MatchEntry(query) is { } e ? Load(e) : null;

    /// <summary>Returns the first installed family from the platform's list for <paramref name="family"/>.</summary>
    public string? ResolveGenericFamily(GenericFontFamily family)
    {
        EnsureScanned(default);
        foreach (var name in GenericCandidates(family))
        {
            lock (_lock)
            {
                foreach (var e in _entries)
                {
                    if (FamilyMatches(e.Descriptor, name))
                    {
                        return e.Descriptor.FamilyName;
                    }
                }
            }
        }
        return null;
    }

    /// <summary>Loads (and caches) the face for a descriptor from this collection.</summary>
    public FontFace LoadFace(FontDescriptor descriptor)
    {
        Entry? entry;
        lock (_lock)
        {
            entry = _entries.Find(e => ReferenceEquals(e.Descriptor, descriptor) || e.Descriptor == descriptor);
        }
        if (entry is null)
        {
            throw new ArgumentException("The descriptor does not belong to this collection.", nameof(descriptor));
        }
        return Load(entry) ?? throw new FontFormatException($"Could not load '{descriptor.Path}'.");
    }

    /// <summary>
    /// Finds a face that has a glyph for <paramref name="codepoint"/>, preferring generic
    /// sans-serif families and then the closest style. <paramref name="excluded"/> faces are skipped.
    /// </summary>
    public FontFace? FindFallback(int codepoint, FontWeight weight, FontStyle style, IReadOnlyCollection<FontFace>? excluded = null)
    {
        EnsureScanned(default);
        var key = (codepoint, weight.Value, style);
        Entry? cached;
        bool hit;
        lock (_lock)
        {
            hit = _fallbackCache.TryGetValue(key, out cached);
        }
        if (hit && (cached is null || (cached.Face is { } cf && excluded?.Contains(cf) != true)))
        {
            return cached?.Face;
        }

        Entry[] candidates;
        lock (_lock)
        {
            candidates = [.. _entries];
        }
        var preferred = GenericCandidates(GenericFontFamily.SansSerif);
        var ordered = candidates
            .OrderBy(e => PreferenceRank(e.Descriptor, preferred))
            .ThenBy(e => e.Descriptor.Style == style ? 0 : 1)
            .ThenBy(e => Math.Abs(e.Descriptor.Weight.Value - weight.Value))
            .ThenBy(e => e.Descriptor.FamilyName, StringComparer.OrdinalIgnoreCase);
        foreach (var e in ordered)
        {
            var face = Load(e);
            if (face is null || excluded?.Contains(face) == true || !face.HasGlyph(codepoint))
            {
                continue;
            }
            lock (_lock)
            {
                _fallbackCache[key] = e;
            }
            return face;
        }
        if (excluded is null || excluded.Count == 0)
        {
            lock (_lock)
            {
                _fallbackCache[key] = null;
            }
        }
        return null;
    }

    private static int PreferenceRank(FontDescriptor d, string[] preferred)
    {
        for (int i = 0; i < preferred.Length; i++)
        {
            if (FamilyMatches(d, preferred[i]))
            {
                return i;
            }
        }
        return preferred.Length;
    }

    private FontFace? Load(Entry entry)
    {
        if (entry.Face is { } face)
        {
            return face;
        }
        if (entry.Failed || entry.Descriptor.Path is null)
        {
            return null;
        }
        lock (entry)
        {
            if (entry.Face is null && !entry.Failed)
            {
                try
                {
                    var data = FontData.Open(entry.Descriptor.Path, _loading);
                    entry.Face = FontFace.Load(data, entry.Descriptor.FaceIndex);
                }
                catch (Exception e) when (e is FontFormatException or IOException or UnauthorizedAccessException)
                {
                    entry.Failed = true;
                }
            }
            return entry.Face;
        }
    }

    // ---------------------------------------------------------------- matching

    private static bool FamilyMatches(FontDescriptor d, string family) =>
        string.Equals(d.FamilyName, family, StringComparison.OrdinalIgnoreCase)
        || string.Equals(d.LegacyFamilyName, family, StringComparison.OrdinalIgnoreCase);

    private Entry? MatchEntry(in FontQuery query)
    {
        EnsureScanned(default);
        List<Entry> candidates;
        lock (_lock)
        {
            string family = query.Family;
            candidates = _entries.FindAll(e => FamilyMatches(e.Descriptor, family));
        }
        if (candidates.Count == 0)
        {
            return null;
        }
        int index = MatchIndex(candidates.Select(e => e.Descriptor).ToArray(), query);
        return index < 0 ? null : candidates[index];
    }

    /// <summary>
    /// The CSS Fonts Level 4 matching algorithm (§5.2) over faces of one family: narrow by
    /// stretch, then style, then weight. Returns the index of the chosen face.
    /// </summary>
    public static int MatchIndex(ReadOnlySpan<FontDescriptor> faces, in FontQuery query)
    {
        if (faces.Length == 0)
        {
            return -1;
        }
        Span<bool> alive = faces.Length <= 256 ? stackalloc bool[faces.Length] : new bool[faces.Length];
        alive.Fill(true);

        // Stretch.
        int bestStretch = -1, bestStretchScore = int.MaxValue;
        for (int i = 0; i < faces.Length; i++)
        {
            int score = StretchScore(faces[i].Stretch.Value, query.Stretch.Value);
            if (score < bestStretchScore)
            {
                bestStretchScore = score;
                bestStretch = faces[i].Stretch.Value;
            }
        }
        for (int i = 0; i < faces.Length; i++)
        {
            alive[i] = faces[i].Stretch.Value == bestStretch;
        }

        // Style.
        ReadOnlySpan<FontStyle> order = query.Style switch
        {
            FontStyle.Italic => [FontStyle.Italic, FontStyle.Oblique, FontStyle.Normal],
            FontStyle.Oblique => [FontStyle.Oblique, FontStyle.Italic, FontStyle.Normal],
            FontStyle.Normal => [FontStyle.Normal, FontStyle.Oblique, FontStyle.Italic],
        };
        foreach (var style in order)
        {
            bool any = false;
            for (int i = 0; i < faces.Length; i++)
            {
                any |= alive[i] && faces[i].Style == style;
            }
            if (any)
            {
                for (int i = 0; i < faces.Length; i++)
                {
                    alive[i] &= faces[i].Style == style;
                }
                break;
            }
        }

        // Weight.
        int best = -1, bestScore = int.MaxValue;
        for (int i = 0; i < faces.Length; i++)
        {
            if (!alive[i])
            {
                continue;
            }
            int score = WeightScore(faces[i].Weight.Value, query.Weight.Value);
            if (score < bestScore)
            {
                bestScore = score;
                best = i;
            }
        }
        return best;
    }

    private static int StretchScore(int available, int desired)
    {
        if (available == desired)
        {
            return 0;
        }
        // At or below normal, narrower widths are preferred first; above normal, wider widths.
        bool preferNarrower = desired <= 5;
        bool isNarrower = available < desired;
        int distance = Math.Abs(available - desired);
        return preferNarrower == isNarrower ? distance : 100 + distance;
    }

    private static int WeightScore(int available, int desired)
    {
        if (available == desired)
        {
            return 0;
        }
        if (desired is >= 400 and <= 500)
        {
            // First weights between desired and 500 ascending, then below desired descending, then above 500 ascending.
            if (available > desired && available <= 500)
            {
                return available - desired;
            }
            if (available < desired)
            {
                return 1000 + (desired - available);
            }
            return 2000 + (available - desired);
        }
        if (desired < 400)
        {
            return available < desired ? desired - available : 1000 + (available - desired);
        }
        return available > desired ? available - desired : 1000 + (desired - available);
    }

    private static string[] GenericCandidates(GenericFontFamily family)
    {
        if (OperatingSystem.IsWindows())
        {
            return family switch
            {
                GenericFontFamily.SansSerif or GenericFontFamily.SystemUi => ["Segoe UI", "Arial", "Tahoma"],
                GenericFontFamily.Serif => ["Times New Roman", "Georgia", "Cambria"],
                GenericFontFamily.Monospace => ["Cascadia Mono", "Consolas", "Courier New"],
            };
        }
        if (OperatingSystem.IsMacOS())
        {
            return family switch
            {
                GenericFontFamily.SansSerif or GenericFontFamily.SystemUi => [".AppleSystemUIFont", "SF Pro", "Helvetica Neue", "Helvetica"],
                GenericFontFamily.Serif => ["Times New Roman", "Times", "New York"],
                GenericFontFamily.Monospace => ["SF Mono", "Menlo", "Monaco", "Courier New"],
            };
        }
        return family switch
        {
            GenericFontFamily.SansSerif or GenericFontFamily.SystemUi =>
                ["Noto Sans", "DejaVu Sans", "Cantarell", "Ubuntu", "Liberation Sans", "Inter", "FreeSans"],
            GenericFontFamily.Serif => ["Noto Serif", "DejaVu Serif", "Liberation Serif", "FreeSerif"],
            GenericFontFamily.Monospace => ["Noto Sans Mono", "DejaVu Sans Mono", "Liberation Mono", "JetBrains Mono", "Ubuntu Mono", "FreeMono"],
        };
    }

    // ---------------------------------------------------------------- scanning

    private void EnsureScanned(CancellationToken cancellationToken)
    {
        while (true)
        {
            string dir;
            lock (_lock)
            {
                if (_pendingDirectories.Count == 0)
                {
                    return;
                }
                dir = _pendingDirectories[^1];
                _pendingDirectories.RemoveAt(_pendingDirectories.Count - 1);
            }
            var found = new List<FontDescriptor>();
            ScanDirectory(dir, found, cancellationToken);
            lock (_lock)
            {
                foreach (var d in found)
                {
                    _entries.Add(new Entry(d, null));
                }
                _fallbackCache.Clear();
            }
        }
    }

    private static void ScanDirectory(string dir, List<FontDescriptor> found, CancellationToken cancellationToken)
    {
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(dir, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.System,
            });
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var ext = System.IO.Path.GetExtension(file.AsSpan());
                if (ext.Equals(".ttf", StringComparison.OrdinalIgnoreCase) || ext.Equals(".otf", StringComparison.OrdinalIgnoreCase)
                    || ext.Equals(".ttc", StringComparison.OrdinalIgnoreCase) || ext.Equals(".otc", StringComparison.OrdinalIgnoreCase))
                {
                    IndexFile(file, found);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Missing or unreadable directories contribute nothing.
        }
    }

    /// <summary>Reads only the directory and the small descriptive tables of each face in a file.</summary>
    private static void IndexFile(string path, List<FontDescriptor> found)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            long length = RandomAccess.GetLength(handle);
            Span<byte> header = stackalloc byte[12];
            if (length < 12 || RandomAccess.Read(handle, header, 0) < 12)
            {
                return;
            }
            if (U32(header, 0) == 0x74746366)
            {
                int count = (int)Math.Min(U32(header, 8), 1024u);
                byte[] offsets = new byte[count * 4];
                if (RandomAccess.Read(handle, offsets, 12) < offsets.Length)
                {
                    return;
                }
                for (int i = 0; i < count; i++)
                {
                    IndexFace(handle, length, path, i, U32(offsets, i * 4), found);
                }
            }
            else
            {
                IndexFace(handle, length, path, 0, 0, found);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FontFormatException or ArgumentOutOfRangeException)
        {
            // Unreadable or malformed files are skipped.
        }
    }

    private static void IndexFace(SafeFileHandle handle, long fileLength, string path, int faceIndex, uint directory, List<FontDescriptor> found)
    {
        Span<byte> head12 = stackalloc byte[12];
        if (RandomAccess.Read(handle, head12, directory) < 12)
        {
            return;
        }
        uint version = U32(head12, 0);
        if (version is not (0x00010000 or 0x4F54544F or 0x74727565))
        {
            return;
        }
        int numTables = U16(head12, 4);
        byte[] records = ArrayPool<byte>.Shared.Rent(numTables * 16);
        try
        {
            var recs = records.AsSpan(0, numTables * 16);
            if (RandomAccess.Read(handle, recs, directory + 12) < recs.Length)
            {
                return;
            }
            byte[]? name = ReadTable(handle, fileLength, recs, Tags.Name, 1 << 20);
            byte[]? os2 = ReadTable(handle, fileLength, recs, Tags.Os2, 4096);
            byte[]? head = ReadTable(handle, fileLength, recs, Tags.Head, 4096);
            byte[]? post = ReadTable(handle, fileLength, recs, Tags.Post, 64);
            if (name is null || head is null)
            {
                return;
            }
            var headTable = HeadTable.Parse(head);
            var os2Table = os2 is null ? null : Os2Table.TryParse(os2);
            var postTable = post is null ? null : PostTable.TryParse(post);
            string family = NameTable.Get(name, NameId.TypographicFamilyName) ?? NameTable.Get(name, NameId.FamilyName) ?? string.Empty;
            if (family.Length == 0)
            {
                return;
            }
            string legacy = NameTable.Get(name, NameId.FamilyName) ?? family;
            string sub = NameTable.Get(name, NameId.TypographicSubfamilyName) ?? NameTable.Get(name, NameId.SubfamilyName) ?? string.Empty;
            string full = NameTable.Get(name, NameId.FullName) ?? family;
            string ps = NameTable.Get(name, NameId.PostScriptName) ?? string.Empty;
            found.Add(new FontDescriptor(path, faceIndex, family, legacy, sub, full, ps,
                FontFace.DescribeWeight(os2Table, headTable), FontFace.DescribeStyle(os2Table, headTable),
                new FontStretch((byte)Math.Clamp((int)(os2Table?.WidthClass ?? 5), 1, 9)),
                postTable is { IsFixedPitch: true } || os2Table is { PanoseFamilyType: 2, PanoseProportion: 9 }));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(records);
        }
    }

    private static byte[]? ReadTable(SafeFileHandle handle, long fileLength, ReadOnlySpan<byte> records, Tag tag, int maxLength)
    {
        for (int i = 0; i + 16 <= records.Length; i += 16)
        {
            if (U32(records, i) != tag.Value)
            {
                continue;
            }
            uint offset = U32(records, i + 8);
            uint length = Math.Min(U32(records, i + 12), (uint)maxLength);
            if (offset + (long)length > fileLength)
            {
                return null;
            }
            var data = new byte[length];
            return RandomAccess.Read(handle, data, offset) == data.Length ? data : null;
        }
        return null;
    }

    private static FontDescriptor Describe(FontFace face) => new(
        null, face.FaceIndex, face.FamilyName, face.LegacyFamilyName, face.SubfamilyName, face.FullName,
        face.PostScriptName, face.Weight, face.Style, face.Stretch, face.IsMonospace);
}
