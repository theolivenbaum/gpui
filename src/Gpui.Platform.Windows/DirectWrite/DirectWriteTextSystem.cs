using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gpui.Platform.Windows.DirectWrite;

/// <summary>
/// <see cref="IPlatformTextSystem"/> over DirectWrite (port of Rust's <c>DirectWriteTextSystem</c>,
/// <c>gpui_platform_windows/src/direct_write.rs</c>): the system font collection plus fonts added from memory, matched by
/// <c>IDWriteFontSet::GetMatchingFonts</c>; lines laid out by <c>IDWriteTextLayout</c> (itemization, bidi, shaping and
/// font fallback are DirectWrite's) and read back through a custom <c>IDWriteTextRenderer</c>; glyphs rasterized by
/// <c>IDWriteGlyphRunAnalysis</c> in grayscale or ClearType, COLR glyphs layer by layer. Needs Windows 10 1703 or later
/// (<c>IDWriteFactory5</c>). Thread-safe: every call takes one lock, as Rust's <c>RwLock</c> does for writers.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class DirectWriteTextSystem : IPlatformTextSystem, IDisposable, IDWriteGlyphRunSink
{
    /// <summary>The glyphs DirectWrite draws in color: <see cref="ColorLayers"/> asks only for COLR version 0 layers.</summary>
    private static readonly ColorGlyphSupport s_colorSupport = new(ColrSupport.Layers, ColorBitmapSupport.NotDrawn);

    private sealed class FontInfo
    {
        public required nint Face { get; init; } // IDWriteFontFace3*
        public required nint FaceKey { get; init; } // its IUnknown identity
        public required string Family { get; init; }
        public required nint Typography { get; init; } // IDWriteTypography*
        public required nint Fallback { get; init; } // IDWriteFontFallback*, or 0
        public required nint Collection { get; init; } // IDWriteFontCollection1*
        public required FontFaceInfo Info { get; init; }
        public int Weight => Com.CallInt(Face, Slot.FontFace3_GetWeight);
        public int Style => Com.CallInt(Face, Slot.FontFace3_GetStyle);
        public DWriteFontMetrics1 Metrics;
    }

    private readonly Lock _lock = new();
    private readonly string _locale;
    private readonly string _systemUiFont;
    private readonly bool _systemSubpixel;
    private nint _factory; // IDWriteFactory5*
    private nint _inMemoryLoader; // IDWriteInMemoryFontFileLoader*
    private nint _setBuilder; // IDWriteFontSetBuilder1*
    private nint _systemCollection; // IDWriteFontCollection1*
    private nint _customCollection; // IDWriteFontCollection1*
    private readonly DWriteTextRenderer _renderer = new();
    private readonly DWriteFallbackSource _fallbackSource;
    private readonly List<FontInfo> _fonts = [];
    private readonly Dictionary<string, FontId?> _fontIds = [];
    private readonly Dictionary<nint, FontId> _faceIds = [];
    private readonly Dictionary<(FontId, int), FontId?> _fallbacks = [];
    private readonly DirectWriteRunCollector _collector = new();
    private readonly List<(int Start, int Length)> _segments = [];
    private readonly List<FontRun> _segmentRuns = [];
    private DirectWriteRenderingParams? _renderingParams;
    // The font runs of the segment being drawn, so a glyph run in a requested face keeps that run's FontId (one face
    // can back several FontIds with different features).
    private FontRun[] _drawRuns = [];

    /// <summary>Creates the factory and font collections; throws <see cref="DirectWriteException"/> when DirectWrite is unavailable.</summary>
    public DirectWriteTextSystem()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063))
        {
            throw new PlatformNotSupportedException("The DirectWrite text system needs Windows 10 1703 or later.");
        }
        nint factory;
        Guid iid = Com.IID_IDWriteFactory5;
        Com.Check(DWriteNative.DWriteCreateFactory(DWrite.FACTORY_TYPE_SHARED, &iid, &factory), "DWriteCreateFactory");
        _factory = factory;
        nint loader;
        Com.Check(Com.Call(_factory, Slot.Factory5_CreateInMemoryFontFileLoader, (nint)(&loader)), "CreateInMemoryFontFileLoader");
        _inMemoryLoader = loader;
        Com.Check(Com.Call(_factory, Slot.Factory_RegisterFontFileLoader, _inMemoryLoader), "RegisterFontFileLoader");
        nint builder;
        Com.Check(Com.Call(_factory, Slot.Factory5_CreateFontSetBuilder, (nint)(&builder)), "CreateFontSetBuilder");
        _setBuilder = builder;
        _locale = UserLocale();
        _fallbackSource = new DWriteFallbackSource(_locale);
        _systemSubpixel = SystemSubpixelRendering();
        _systemUiFont = SystemUiFontName();
        _systemCollection = SystemCollection();
        _customCollection = CustomCollection();
    }

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (FontInfo font in _fonts)
            {
                Com.Release(font.Face);
                Com.Release(font.Typography);
                Com.Release(font.Fallback);
                Com.Release(font.Collection);
            }
            _fonts.Clear();
            Com.Release(_systemCollection);
            Com.Release(_customCollection);
            Com.Release(_setBuilder);
            if (_factory != 0 && _inMemoryLoader != 0)
            {
                Com.Call(_factory, Slot.Factory_UnregisterFontFileLoader, _inMemoryLoader);
            }
            Com.Release(_inMemoryLoader);
            Com.Release(_factory);
            (_systemCollection, _customCollection, _setBuilder, _inMemoryLoader, _factory) = (0, 0, 0, 0, 0);
            _renderer.Dispose();
            _fallbackSource.Dispose();
        }
    }

    private nint SystemCollection()
    {
        nint collection;
        Com.Check(((delegate* unmanaged[Stdcall]<nint, int, nint*, int, int>)Com.Vtbl(_factory)[Slot.Factory3_GetSystemFontCollection])(_factory, 0, &collection, 0),
            "GetSystemFontCollection");
        return collection;
    }

    private nint CustomCollection()
    {
        nint set;
        Com.Check(Com.Call(_setBuilder, Slot.SetBuilder_CreateFontSet, (nint)(&set)), "CreateFontSet");
        try
        {
            nint collection;
            Com.Check(Com.Call(_factory, Slot.Factory3_CreateFontCollectionFromFontSet, set, (nint)(&collection)), "CreateFontCollectionFromFontSet");
            return collection;
        }
        finally
        {
            Com.Release(set);
        }
    }

    public void AddFonts(IEnumerable<ReadOnlyMemory<byte>> fonts)
    {
        lock (_lock)
        {
            foreach (ReadOnlyMemory<byte> font in fonts)
            {
                // SAFETY: with no owner object, CreateInMemoryFontFileReference copies the data before it returns.
                fixed (byte* data = font.Span)
                {
                    nint file;
                    int hr = ((delegate* unmanaged[Stdcall]<nint, nint, byte*, uint, nint, nint*, int>)Com.Vtbl(_inMemoryLoader)[Slot.InMemoryLoader_CreateInMemoryFontFileReference])(
                        _inMemoryLoader, _factory, data, (uint)font.Length, 0, &file);
                    Com.Check(hr, "CreateInMemoryFontFileReference");
                    try
                    {
                        Com.Check(Com.Call(_setBuilder, Slot.SetBuilder1_AddFontFile, file), "AddFontFile");
                    }
                    finally
                    {
                        Com.Release(file);
                    }
                }
            }
            nint previous = _customCollection;
            _customCollection = CustomCollection();
            Com.Release(previous);
            // Fonts that weren't found may be now.
            foreach (string key in _fontIds.Where(entry => entry.Value is null).Select(entry => entry.Key).ToArray())
            {
                _fontIds.Remove(key);
            }
        }
    }

    public IReadOnlyList<string> AllFontNames()
    {
        lock (_lock)
        {
            var names = new SortedSet<string>(StringComparer.Ordinal);
            foreach (nint collection in (ReadOnlySpan<nint>)[_systemCollection, _customCollection])
            {
                uint count = Com.CallUInt(collection, Slot.Collection_GetFontFamilyCount);
                for (uint i = 0; i < count; i++)
                {
                    nint family;
                    if (Com.Call(collection, Slot.Collection_GetFontFamily, i, (nint)(&family)) < 0)
                    {
                        continue;
                    }
                    nint strings;
                    if (Com.Call(family, Slot.Family_GetFamilyNames, (nint)(&strings)) >= 0)
                    {
                        if (LocalizedName(strings, _locale) is { } name)
                        {
                            names.Add(name);
                        }
                        Com.Release(strings);
                    }
                    Com.Release(family);
                }
                // Fonts are found by their typographic family names too.
                foreach (string name in TypographicNames(collection))
                {
                    names.Add(name);
                }
            }
            return [.. names];
        }
    }

    private List<string> TypographicNames(nint collection)
    {
        var result = new List<string>();
        nint set;
        if (Com.Call(collection, Slot.Collection1_GetFontSet, (nint)(&set)) < 0)
        {
            return result;
        }
        nint list;
        fixed (char* locale = _locale)
        {
            int hr = ((delegate* unmanaged[Stdcall]<nint, int, char*, nint*, int>)Com.Vtbl(set)[Slot.FontSet_GetPropertyValuesForLocale])(
                set, DWrite.FONT_PROPERTY_ID_TYPOGRAPHIC_FAMILY_NAME, locale, &list);
            Com.Release(set);
            if (hr < 0)
            {
                return result;
            }
        }
        uint count = Com.CallUInt(list, Slot.StringList_GetCount);
        for (uint i = 0; i < count; i++)
        {
            if (ListString(list, i) is { } name)
            {
                result.Add(name);
            }
        }
        Com.Release(list);
        return result;
    }

    public string? GenericFontFamily(Gpui.GenericFontFamily family) => family switch
    {
        Gpui.GenericFontFamily.Serif => "Times New Roman",
        Gpui.GenericFontFamily.SansSerif => "Arial",
        Gpui.GenericFontFamily.Monospace => "Consolas",
        Gpui.GenericFontFamily.Cursive => "Segoe Script",
        Gpui.GenericFontFamily.Fantasy => "Impact",
    };

    public FontId FontId(Font font)
    {
        if (FindFontId(font) is { } id)
        {
            return id;
        }
        // Rust's TextSystem falls back through its fallback stack; the port's contract is that FontId never fails.
        if (font.Fallbacks is { } fallbacks)
        {
            foreach (string family in fallbacks)
            {
                if (FindFontId(font with { Family = family, Fallbacks = null }) is { } fallback)
                {
                    return fallback;
                }
            }
        }
        foreach (string family in (ReadOnlySpan<string>)[_systemUiFont, "Segoe UI", "Arial"])
        {
            if (FindFontId(font with { Family = family, Fallbacks = null }) is { } fallback)
            {
                return fallback;
            }
        }
        throw new InvalidOperationException($"No font matches '{font.Family}', and none of the system's fallback fonts were found.");
    }

    public FontId? FindFontId(Font font)
    {
        string key = NativeTextSupport.FontKey(font);
        lock (_lock)
        {
            if (_fontIds.TryGetValue(key, out FontId? cached))
            {
                return cached;
            }
            FontId? id = SelectFont(font);
            if (id is null)
            {
                // Reselect from the current system collection, which picks up fonts installed since it was fetched
                // (without forcing DirectWrite to check for updates, which blocks for milliseconds).
                nint updated = SystemCollection();
                Com.Release(_systemCollection);
                _systemCollection = updated;
                id = SelectFont(font);
            }
            _fontIds[key] = id;
            return id;
        }
    }

    private FontId? SelectFont(Font font)
    {
        foreach (nint collection in (ReadOnlySpan<nint>)[_customCollection, _systemCollection])
        {
            if (FontFromCollection(font, collection) is { } info)
            {
                return Register(info);
            }
        }
        return null;
    }

    private FontId Register(FontInfo info)
    {
        var id = new FontId((uint)_fonts.Count);
        _fonts.Add(info);
        _faceIds[info.FaceKey] = id;
        return id;
    }

    private static nint Identity(nint unknown)
    {
        nint identity = Com.Query(unknown, Com.IID_IUnknown);
        Com.Release(identity);
        return identity;
    }

    /// <summary>The first face of <paramref name="font"/>'s family in <paramref name="collection"/> (Rust's <c>make_font_from_font_collection</c>).</summary>
    private FontInfo? FontFromCollection(Font font, nint collection)
    {
        string family = font.Family == TextStyle.SystemUiFont ? _systemUiFont : font.Family;
        nint set;
        if (Com.Call(collection, Slot.Collection1_GetFontSet, (nint)(&set)) < 0)
        {
            return FaceFromFamily(collection, family, WeightOf(font.Weight), StyleOf(font.Style)) is { } familyFace
                ? NewFontInfoOwningCollection(familyFace, family, collection, font)
                : null;
        }
        try
        {
            nint matching = MatchingFonts(set, family, WeightOf(font.Weight), StyleOf(font.Style));
            if (matching != 0 && Com.CallUInt(matching, Slot.FontSet_GetFontCount) == 0 && WwsFamily(set, family) is { } wws)
            {
                Com.Release(matching);
                matching = MatchingFonts(set, wws, WeightOf(font.Weight), StyleOf(font.Style));
                family = wws;
            }
            if (matching == 0)
            {
                return null;
            }
            try
            {
                uint count = Com.CallUInt(matching, Slot.FontSet_GetFontCount);
                for (uint i = 0; i < count; i++)
                {
                    nint reference;
                    if (Com.Call(matching, Slot.FontSet_GetFontFaceReference, i, (nint)(&reference)) < 0)
                    {
                        continue;
                    }
                    nint face;
                    int hr = Com.Call(reference, Slot.FaceReference_CreateFontFace, (nint)(&face));
                    Com.Release(reference);
                    if (hr < 0)
                    {
                        continue;
                    }
                    Com.AddRef(collection);
                    return NewFontInfo(face, family, collection, font.Features, font.Fallbacks);
                }
                return null;
            }
            finally
            {
                Com.Release(matching);
            }
        }
        finally
        {
            Com.Release(set);
        }
    }

    private FontInfo NewFontInfoOwningCollection(nint face, string family, nint collection, Font font)
    {
        Com.AddRef(collection);
        return NewFontInfo(face, family, collection, font.Features, font.Fallbacks);
    }

    /// <summary>
    /// The face of <paramref name="family"/> closest to <paramref name="weight"/> and <paramref name="style"/> through
    /// the older family API (<c>FindFamilyName</c>, <c>GetFirstMatchingFont</c>), as an <c>IDWriteFontFace3</c>, or
    /// null. Used when the collection has no font set (<c>IDWriteFontCollection1::GetFontSet</c> failed; Wine 9 doesn't
    /// implement it), so it finds weight-stretch-style family names only, not typographic ones.
    /// </summary>
    private static nint? FaceFromFamily(nint collection, string family, int weight, int style)
    {
        uint index = 0;
        int exists = 0;
        fixed (char* name = family)
        {
            int hr = ((delegate* unmanaged[Stdcall]<nint, char*, uint*, int*, int>)Com.Vtbl(collection)[Slot.Collection_FindFamilyName])(collection, name, &index, &exists);
            if (hr < 0 || exists == 0)
            {
                return null;
            }
        }
        nint fontFamily;
        if (Com.Call(collection, Slot.Collection_GetFontFamily, index, (nint)(&fontFamily)) < 0)
        {
            return null;
        }
        nint font;
        int matched = ((delegate* unmanaged[Stdcall]<nint, int, int, int, nint*, int>)Com.Vtbl(fontFamily)[Slot.Family_GetFirstMatchingFont])(
            fontFamily, weight, DWrite.FONT_STRETCH_NORMAL, style, &font);
        Com.Release(fontFamily);
        if (matched < 0)
        {
            return null;
        }
        nint face;
        int created = Com.Call(font, Slot.Font_CreateFontFace, (nint)(&face));
        Com.Release(font);
        if (created < 0)
        {
            return null;
        }
        nint face3 = Com.Query(face, Com.IID_IDWriteFontFace3);
        Com.Release(face);
        return face3 == 0 ? null : face3;
    }

    /// <summary>A font's state; takes ownership of <paramref name="face"/> and <paramref name="collection"/>.</summary>
    private FontInfo NewFontInfo(nint face, string family, nint collection, FontFeatures features, IReadOnlyList<string>? fallbacks)
    {
        var info = new FontInfo
        {
            Face = face,
            FaceKey = Identity(face),
            Family = family,
            Typography = Typography(features),
            Fallback = fallbacks is { Count: > 0 } ? FontFallback(fallbacks) : 0,
            Collection = collection,
            Info = FontFaceInfo.FromTables(tag => FontTable(face, tag), s_colorSupport),
        };
        // SAFETY: GetMetrics writes one DWRITE_FONT_METRICS1.
        fixed (DWriteFontMetrics1* metrics = &info.Metrics)
        {
            ((delegate* unmanaged[Stdcall]<nint, DWriteFontMetrics1*, void>)Com.Vtbl(face)[Slot.FontFace1_GetMetrics])(face, metrics);
        }
        return info;
    }

    private static nint MatchingFonts(nint set, string family, int weight, int style)
    {
        nint matching;
        fixed (char* name = family)
        {
            int hr = ((delegate* unmanaged[Stdcall]<nint, char*, int, int, int, nint*, int>)Com.Vtbl(set)[Slot.FontSet_GetMatchingFonts])(
                set, name, weight, DWrite.FONT_STRETCH_NORMAL, style, &matching);
            return hr < 0 ? 0 : matching;
        }
    }

    /// <summary>
    /// The weight-stretch-style family name of the fonts whose typographic family name is <paramref name="family"/>
    /// (Rust's <c>wws_family_for_typographic_family</c>): <c>GetMatchingFonts</c> matches only the former, which a
    /// variable font with axes other than weight, stretch and style extends with their instance names.
    /// </summary>
    private static string? WwsFamily(nint set, string family)
    {
        fixed (char* name = family)
        {
            var property = new DWriteFontProperty { PropertyId = DWrite.FONT_PROPERTY_ID_TYPOGRAPHIC_FAMILY_NAME, PropertyValue = name, LocaleName = null };
            nint fonts;
            if (((delegate* unmanaged[Stdcall]<nint, DWriteFontProperty*, uint, nint*, int>)Com.Vtbl(set)[Slot.FontSet_GetMatchingFontsByProperty])(set, &property, 1, &fonts) < 0)
            {
                return null;
            }
            nint list;
            int hr = ((delegate* unmanaged[Stdcall]<nint, int, nint*, int>)Com.Vtbl(fonts)[Slot.FontSet_GetPropertyValues])(
                fonts, DWrite.FONT_PROPERTY_ID_WEIGHT_STRETCH_STYLE_FAMILY_NAME, &list);
            Com.Release(fonts);
            if (hr < 0)
            {
                return null;
            }
            string? result = Com.CallUInt(list, Slot.StringList_GetCount) > 0 ? ListString(list, 0) : null;
            Com.Release(list);
            return result;
        }
    }

    private nint Typography(FontFeatures features)
    {
        nint typography;
        Com.Check(Com.Call(_factory, Slot.Factory_CreateTypography, (nint)(&typography)), "CreateTypography");
        foreach ((uint tag, uint value) in DirectWriteLayout.Features(features))
        {
            int hr = ((delegate* unmanaged[Stdcall]<nint, DWriteFontFeature, int>)Com.Vtbl(typography)[Slot.Typography_AddFontFeature])(typography, new DWriteFontFeature(tag, value));
            Com.Check(hr, "AddFontFeature");
        }
        return typography;
    }

    /// <summary>
    /// The fallback for a font's fallback families, each looked up among the added fonts first, then the system's,
    /// followed by the system fallback (Rust's <c>generate_font_fallbacks</c>). 0 when it can't be built.
    /// </summary>
    private nint FontFallback(IReadOnlyList<string> families)
    {
        nint builder;
        if (Com.Call(_factory, Slot.Factory2_CreateFontFallbackBuilder, (nint)(&builder)) < 0)
        {
            return 0;
        }
        var ranges = new List<DWriteUnicodeRange>();
        try
        {
            foreach (string family in families)
            {
                ranges.Clear();
                nint mappedCollection = 0;
                foreach (nint collection in (ReadOnlySpan<nint>)[_customCollection, _systemCollection])
                {
                    nint set;
                    if (Com.Call(collection, Slot.Collection1_GetFontSet, (nint)(&set)) < 0)
                    {
                        continue;
                    }
                    nint fonts = MatchingFonts(set, family, DWrite.FONT_WEIGHT_NORMAL, DWrite.FONT_STYLE_NORMAL);
                    Com.Release(set);
                    if (fonts == 0)
                    {
                        continue;
                    }
                    uint count = Com.CallUInt(fonts, Slot.FontSet_GetFontCount);
                    // DirectWrite picks the face for a run's weight and style among the family's fonts, so map every
                    // character any face covers.
                    for (uint i = 0; i < count; i++)
                    {
                        AppendUnicodeRanges(fonts, i, ranges);
                    }
                    Com.Release(fonts);
                    if (count > 0)
                    {
                        mappedCollection = collection;
                        break;
                    }
                }
                if (mappedCollection == 0)
                {
                    continue;
                }
                Span<DWriteUnicodeRange> span = CollectionsMarshal.AsSpan(ranges);
                int merged = DirectWriteLayout.MergeUnicodeRanges(span);
                if (merged == 0)
                {
                    continue;
                }
                fixed (DWriteUnicodeRange* r = span)
                fixed (char* name = family)
                {
                    char* names = name;
                    // Without a collection, DirectWrite looks the family up among the system's fonts only.
                    int hr = ((delegate* unmanaged[Stdcall]<nint, DWriteUnicodeRange*, uint, char**, uint, nint, char*, char*, float, int>)Com.Vtbl(builder)[Slot.FallbackBuilder_AddMapping])(
                        builder, r, (uint)merged, &names, 1, mappedCollection, null, null, 1f);
                    Com.Check(hr, "AddMapping");
                }
            }
            nint system;
            Com.Check(Com.Call(_factory, Slot.Factory2_GetSystemFontFallback, (nint)(&system)), "GetSystemFontFallback");
            int added = Com.Call(builder, Slot.FallbackBuilder_AddMappings, system);
            Com.Release(system);
            Com.Check(added, "AddMappings");
            nint fallback;
            Com.Check(Com.Call(builder, Slot.FallbackBuilder_CreateFontFallback, (nint)(&fallback)), "CreateFontFallback");
            return fallback;
        }
        catch (DirectWriteException)
        {
            return 0;
        }
        finally
        {
            Com.Release(builder);
        }
    }

    private static void AppendUnicodeRanges(nint fonts, uint index, List<DWriteUnicodeRange> ranges)
    {
        nint reference;
        if (Com.Call(fonts, Slot.FontSet_GetFontFaceReference, index, (nint)(&reference)) < 0)
        {
            return;
        }
        nint face;
        int hr = Com.Call(reference, Slot.FaceReference_CreateFontFace, (nint)(&face));
        Com.Release(reference);
        if (hr < 0)
        {
            return;
        }
        var getRanges = (delegate* unmanaged[Stdcall]<nint, uint, DWriteUnicodeRange*, uint*, int>)Com.Vtbl(face)[Slot.FontFace1_GetUnicodeRanges];
        uint count = 0;
        getRanges(face, 0, null, &count); // E_NOT_SUFFICIENT_BUFFER, with the count
        if (count > 0)
        {
            var buffer = new DWriteUnicodeRange[count];
            fixed (DWriteUnicodeRange* b = buffer)
            {
                if (getRanges(face, count, b, &count) >= 0)
                {
                    ranges.AddRange(buffer.AsSpan(0, (int)Math.Min(count, (uint)buffer.Length)));
                }
            }
        }
        Com.Release(face);
    }

    private static int WeightOf(FontWeight weight) => Math.Clamp((int)weight.Value, 1, 999);

    private static int StyleOf(Gpui.FontStyle style) => style switch
    {
        Gpui.FontStyle.Normal => DWrite.FONT_STYLE_NORMAL,
        Gpui.FontStyle.Italic => DWrite.FONT_STYLE_ITALIC,
        Gpui.FontStyle.Oblique => DWrite.FONT_STYLE_OBLIQUE,
    };

    private FontInfo Info(FontId id)
    {
        lock (_lock)
        {
            return _fonts[(int)id.Value];
        }
    }

    public FontData? FontData(FontId fontId)
    {
        nint face = Info(fontId).Face;
        uint count = 0;
        var getFiles = (delegate* unmanaged[Stdcall]<nint, uint*, nint*, int>)Com.Vtbl(face)[Slot.FontFace_GetFiles];
        if (getFiles(face, &count, null) < 0 || count != 1)
        {
            return null;
        }
        nint file;
        if (getFiles(face, &count, &file) < 0 || file == 0)
        {
            return null;
        }
        try
        {
            void* key;
            uint keySize;
            nint loader;
            if (((delegate* unmanaged[Stdcall]<nint, void**, uint*, int>)Com.Vtbl(file)[Slot.File_GetReferenceKey])(file, &key, &keySize) < 0
                || Com.Call(file, Slot.File_GetLoader, (nint)(&loader)) < 0)
            {
                return null;
            }
            nint stream;
            int hr = ((delegate* unmanaged[Stdcall]<nint, void*, uint, nint*, int>)Com.Vtbl(loader)[Slot.Loader_CreateStreamFromKey])(loader, key, keySize, &stream);
            Com.Release(loader);
            if (hr < 0)
            {
                return null;
            }
            try
            {
                ulong size;
                if (((delegate* unmanaged[Stdcall]<nint, ulong*, int>)Com.Vtbl(stream)[Slot.Stream_GetFileSize])(stream, &size) < 0 || size == 0 || size > int.MaxValue)
                {
                    return null;
                }
                void* data;
                void* context;
                if (((delegate* unmanaged[Stdcall]<nint, void**, ulong, ulong, void**, int>)Com.Vtbl(stream)[Slot.Stream_ReadFileFragment])(stream, &data, 0, size, &context) < 0)
                {
                    return null;
                }
                // SAFETY: DirectWrite owns the fragment until it is released; it is copied first.
                byte[] bytes = data is null ? [] : new ReadOnlySpan<byte>(data, (int)size).ToArray();
                ((delegate* unmanaged[Stdcall]<nint, void*, void>)Com.Vtbl(stream)[Slot.Stream_ReleaseFileFragment])(stream, context);
                return bytes.Length == 0 ? null : new FontData(bytes, (int)Com.CallUInt(face, Slot.FontFace_GetIndex));
            }
            finally
            {
                Com.Release(stream);
            }
        }
        finally
        {
            Com.Release(file);
        }
    }

    public FontId? FallbackFont(FontId baseFont, int codepoint, IReadOnlyList<FontId> excluded)
    {
        lock (_lock)
        {
            if (excluded.Count == 0 && _fallbacks.TryGetValue((baseFont, codepoint), out FontId? cached))
            {
                return cached;
            }
            FontInfo info = _fonts[(int)baseFont.Value];
            FontId? result = null;
            if (info.Fallback != 0)
            {
                result = MapCharacter(info.Fallback, info, baseFont, codepoint, excluded);
            }
            if (result is null)
            {
                nint system;
                if (Com.Call(_factory, Slot.Factory2_GetSystemFontFallback, (nint)(&system)) >= 0)
                {
                    result = MapCharacter(system, info, baseFont, codepoint, excluded);
                    Com.Release(system);
                }
            }
            if (excluded.Count == 0)
            {
                _fallbacks[(baseFont, codepoint)] = result;
            }
            return result;
        }
    }

    /// <summary>The face <paramref name="fallback"/> maps <paramref name="codepoint"/> to, unless it is the base font or excluded.</summary>
    private FontId? MapCharacter(nint fallback, FontInfo baseInfo, FontId baseFont, int codepoint, IReadOnlyList<FontId> excluded)
    {
        nint source = _fallbackSource.For(codepoint);
        uint length = _fallbackSource.Length;
        if (length == 0)
        {
            return null;
        }
        uint mappedLength = 0;
        nint mappedFont = 0;
        float scale = 1;
        fixed (char* family = baseInfo.Family)
        {
            int hr = ((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, nint, char*, int, int, int, uint*, nint*, float*, int>)Com.Vtbl(fallback)[Slot.Fallback_MapCharacters])(
                fallback, source, 0, length, baseInfo.Collection, family, baseInfo.Weight, baseInfo.Style,
                Com.CallInt(baseInfo.Face, Slot.FontFace3_GetStretch), &mappedLength, &mappedFont, &scale);
            if (hr < 0 || mappedLength != length || mappedFont == 0)
            {
                Com.Release(mappedFont);
                return null;
            }
        }
        try
        {
            nint plainFace;
            if (Com.Call(mappedFont, Slot.Font_CreateFontFace, (nint)(&plainFace)) < 0)
            {
                return null;
            }
            nint face = Com.Query(plainFace, Com.IID_IDWriteFontFace3);
            Com.Release(plainFace);
            if (face == 0)
            {
                return null;
            }
            if (SameFace(face, baseFont) || excluded.Any(id => SameFace(face, id)))
            {
                Com.Release(face);
                return null;
            }
            if (_faceIds.TryGetValue(Identity(face), out FontId known))
            {
                Com.Release(face);
                return known;
            }
            nint fontFamily;
            if (Com.Call(mappedFont, Slot.Font_GetFontFamily, (nint)(&fontFamily)) < 0)
            {
                Com.Release(face);
                return null;
            }
            string name = "";
            nint collection = 0;
            nint names;
            if (Com.Call(fontFamily, Slot.Family_GetFamilyNames, (nint)(&names)) >= 0)
            {
                name = LocalizedName(names, _locale) ?? "";
                Com.Release(names);
            }
            nint plainCollection;
            if (Com.Call(fontFamily, Slot.FontList_GetFontCollection, (nint)(&plainCollection)) >= 0)
            {
                collection = Com.Query(plainCollection, Com.IID_IDWriteFontCollection1);
                Com.Release(plainCollection);
            }
            Com.Release(fontFamily);
            if (collection == 0)
            {
                Com.AddRef(_systemCollection);
                collection = _systemCollection;
            }
            return Register(NewFontInfo(face, name, collection, FontFeatures.Default, null));
        }
        finally
        {
            Com.Release(mappedFont);
        }
    }

    /// <summary>Whether <paramref name="face"/> is the same font face as <paramref name="id"/>'s, by their face references.</summary>
    private bool SameFace(nint face, FontId id)
    {
        if ((int)id.Value >= _fonts.Count)
        {
            return false;
        }
        nint a, b;
        if (Com.Call(face, Slot.FontFace3_GetFontFaceReference, (nint)(&a)) < 0)
        {
            return false;
        }
        if (Com.Call(_fonts[(int)id.Value].Face, Slot.FontFace3_GetFontFaceReference, (nint)(&b)) < 0)
        {
            Com.Release(a);
            return false;
        }
        bool same = ((delegate* unmanaged[Stdcall]<nint, nint, int>)Com.Vtbl(a)[Slot.FaceReference_Equals])(a, b) != 0;
        Com.Release(a);
        Com.Release(b);
        return same;
    }

    public Gpui.FontMetrics FontMetrics(FontId fontId)
    {
        DWriteFontMetrics1 m = Info(fontId).Metrics;
        return new Gpui.FontMetrics(m.DesignUnitsPerEm, m.Ascent, -(float)m.Descent, m.LineGap, m.UnderlinePosition, m.UnderlineThickness, m.CapHeight, m.XHeight,
            new Bounds<Pixels>(new Point<Pixels>(m.GlyphBoxLeft, m.GlyphBoxBottom), new Size<Pixels>(m.GlyphBoxRight - m.GlyphBoxLeft, m.GlyphBoxTop - m.GlyphBoxBottom)));
    }

    private DWriteGlyphMetrics DesignMetrics(FontId fontId, GlyphId glyphId)
    {
        nint face = Info(fontId).Face;
        ushort glyph = (ushort)glyphId.Value;
        DWriteGlyphMetrics metrics;
        Com.Check(((delegate* unmanaged[Stdcall]<nint, ushort*, uint, DWriteGlyphMetrics*, int, int>)Com.Vtbl(face)[Slot.FontFace_GetDesignGlyphMetrics])(face, &glyph, 1, &metrics, 0),
            "GetDesignGlyphMetrics");
        return metrics;
    }

    public Bounds<Pixels> TypographicBounds(FontId fontId, GlyphId glyphId)
    {
        DWriteGlyphMetrics m = DesignMetrics(fontId, glyphId);
        int advanceWidth = (int)m.AdvanceWidth, advanceHeight = (int)m.AdvanceHeight;
        int y = m.VerticalOriginY + m.BottomSideBearing - advanceHeight;
        int width = advanceWidth - (m.LeftSideBearing + m.RightSideBearing);
        int height = advanceHeight - (m.TopSideBearing + m.BottomSideBearing);
        return new Bounds<Pixels>(new Point<Pixels>(m.LeftSideBearing, y), new Size<Pixels>(width, height));
    }

    public Size<Pixels> Advance(FontId fontId, GlyphId glyphId) => new(DesignMetrics(fontId, glyphId).AdvanceWidth, 0);

    public GlyphId? GlyphForChar(FontId fontId, int codepoint)
    {
        nint face = Info(fontId).Face;
        uint cp = (uint)codepoint;
        ushort glyph = 0;
        int hr = ((delegate* unmanaged[Stdcall]<nint, uint*, uint, ushort*, int>)Com.Vtbl(face)[Slot.FontFace_GetGlyphIndices])(face, &cp, 1, &glyph);
        // Rust returns glyph 0 too; GPUI treats a missing glyph as None, which the port's callers expect.
        return hr < 0 || glyph == 0 ? null : new GlyphId(glyph);
    }

    public TextRenderingMode RecommendedRenderingMode(FontId fontId, Pixels fontSize) =>
        _systemSubpixel ? TextRenderingMode.Subpixel : TextRenderingMode.Grayscale;

    // ---- Line layout ----

    public LineLayout LayoutLine(ReadOnlySpan<char> text, Pixels fontSize, ReadOnlySpan<FontRun> runs)
    {
        lock (_lock)
        {
            try
            {
                DirectWriteLayout.SplitAtLineSeparators(text, _segments);
                if (_segments.Count == 1)
                {
                    return LayoutSegment(text, fontSize, runs);
                }
                var lineRuns = new List<ShapedRun>();
                float width = 0, ascent = 0, descent = 0;
                foreach ((int start, int length) in _segments.ToArray())
                {
                    DirectWriteLayout.SliceRuns(runs, start, length, _segmentRuns);
                    LineLayout segment = LayoutSegment(text.Slice(start, length), fontSize, CollectionsMarshal.AsSpan(_segmentRuns));
                    DirectWriteLayout.AppendSegment(lineRuns, ref width, segment, start);
                    ascent = MathF.Max(ascent, segment.Ascent.Value);
                    descent = MathF.Max(descent, segment.Descent.Value);
                }
                return new LineLayout
                {
                    FontSize = fontSize,
                    Width = new Pixels(width),
                    Ascent = new Pixels(ascent),
                    Descent = new Pixels(descent),
                    Runs = [.. lineRuns],
                    Length = text.Length,
                    ParagraphDirection = NativeTextSupport.ParagraphDirection(text),
                };
            }
            catch (DirectWriteException)
            {
                // Rust logs the error and lays the line out without glyphs, keeping its cursor positions.
                return DirectWriteLayout.Glyphless(text, fontSize);
            }
        }
    }

    private LineLayout LayoutSegment(ReadOnlySpan<char> text, Pixels fontSize, ReadOnlySpan<FontRun> runs)
    {
        if (runs.IsEmpty || text.IsEmpty || fontSize.Value <= 0)
        {
            return DirectWriteLayout.Glyphless(text, fontSize);
        }
        TextDirection paragraph = NativeTextSupport.ParagraphDirection(text);
        bool rtl = paragraph == TextDirection.RightToLeft;
        FontInfo first = _fonts[(int)runs[0].FontId.Value];
        nint format = 0, layout = 0;
        fixed (char* chars = text)
        fixed (char* family = first.Family)
        fixed (char* locale = _locale)
        {
            try
            {
                Com.Check(((delegate* unmanaged[Stdcall]<nint, char*, nint, int, int, int, float, char*, nint*, int>)Com.Vtbl(_factory)[Slot.Factory_CreateTextFormat])(
                    _factory, family, first.Collection, first.Weight, first.Style, DWrite.FONT_STRETCH_NORMAL, fontSize.Value, locale, &format), "CreateTextFormat");
                if (first.Fallback != 0)
                {
                    nint format1 = Com.Query(format, Com.IID_IDWriteTextFormat1);
                    if (format1 != 0)
                    {
                        Com.Call(format1, Slot.Format1_SetFontFallback, first.Fallback);
                        Com.Release(format1);
                    }
                }
                // DirectWrite lays every paragraph out left to right unless told otherwise.
                if (rtl)
                {
                    Com.Check(Com.Call(format, Slot.Format_SetReadingDirection, DWrite.READING_DIRECTION_RIGHT_TO_LEFT), "SetReadingDirection");
                    Com.Check(Com.Call(format, Slot.Format_SetWordWrapping, DWrite.WORD_WRAPPING_NO_WRAP), "SetWordWrapping");
                }
                // A right-to-left paragraph starts at the layout's right edge, so an infinite width would put it at
                // infinity. It doesn't wrap: start with no width and set the text's width once its fonts are set.
                float maxWidth = rtl ? 0 : float.PositiveInfinity;
                Com.Check(((delegate* unmanaged[Stdcall]<nint, char*, uint, nint, float, float, nint*, int>)Com.Vtbl(_factory)[Slot.Factory_CreateTextLayout])(
                    _factory, chars, (uint)text.Length, format, maxWidth, float.PositiveInfinity, &layout), "CreateTextLayout");

                // The line's ascent and descent come from the requested fonts only: DirectWrite's line metrics cover
                // fallback fonts too, which would move the baseline when a taller fallback appears. DirectWrite puts a
                // font's line gap above the baseline, so the ascent includes it.
                float ascent = 0, descent = 0;
                int offset = 0;
                bool breakLigatures = true;
                for (int i = 0; i < runs.Length; i++)
                {
                    FontRun run = runs[i];
                    FontInfo info = _fonts[(int)run.FontId.Value];
                    float scale = fontSize.Value / info.Metrics.DesignUnitsPerEm;
                    ascent = MathF.Max(ascent, scale * (info.Metrics.Ascent + info.Metrics.LineGap));
                    descent = MathF.Max(descent, scale * info.Metrics.Descent);
                    int length = Math.Min(run.Length, text.Length - offset);
                    if (length <= 0)
                    {
                        continue;
                    }
                    var range = new DWriteTextRange((uint)offset, (uint)length);
                    offset += length;
                    if (i > 0)
                    {
                        // Every other run is a hair larger, so DirectWrite doesn't merge runs and ligate across them.
                        float size = breakLigatures ? DirectWriteLayout.LigatureBreakingSize(fontSize.Value) : fontSize.Value;
                        breakLigatures = !breakLigatures;
                        fixed (char* runFamily = info.Family)
                        {
                            SetRange(layout, Slot.Layout_SetFontCollection, info.Collection, range);
                            Com.Check(((delegate* unmanaged[Stdcall]<nint, char*, DWriteTextRange, int>)Com.Vtbl(layout)[Slot.Layout_SetFontFamilyName])(layout, runFamily, range), "SetFontFamilyName");
                            Com.Check(((delegate* unmanaged[Stdcall]<nint, float, DWriteTextRange, int>)Com.Vtbl(layout)[Slot.Layout_SetFontSize])(layout, size, range), "SetFontSize");
                            Com.Check(((delegate* unmanaged[Stdcall]<nint, int, DWriteTextRange, int>)Com.Vtbl(layout)[Slot.Layout_SetFontStyle])(layout, info.Style, range), "SetFontStyle");
                            Com.Check(((delegate* unmanaged[Stdcall]<nint, int, DWriteTextRange, int>)Com.Vtbl(layout)[Slot.Layout_SetFontWeight])(layout, info.Weight, range), "SetFontWeight");
                        }
                    }
                    SetRange(layout, Slot.Layout_SetTypography, info.Typography, range);
                }
                if (rtl)
                {
                    DWriteTextMetrics metrics;
                    Com.Check(Com.Call(layout, Slot.Layout_GetMetrics, (nint)(&metrics)), "GetMetrics");
                    Com.Check(Com.Call(layout, Slot.Layout_SetMaxWidth, metrics.WidthIncludingTrailingWhitespace), "SetMaxWidth");
                }

                _collector.Reset();
                _drawRuns = runs.ToArray();
                GCHandle self = GCHandle.Alloc(this);
                try
                {
                    Com.Check(((delegate* unmanaged[Stdcall]<nint, nint, nint, float, float, int>)Com.Vtbl(layout)[Slot.Layout_Draw])(
                        layout, GCHandle.ToIntPtr(self), _renderer.Pointer, 0, 0), "Draw");
                }
                finally
                {
                    self.Free();
                    _drawRuns = [];
                }
                return new LineLayout
                {
                    FontSize = fontSize,
                    Width = new Pixels(_collector.Width),
                    Ascent = new Pixels(ascent),
                    Descent = new Pixels(descent),
                    Runs = _collector.Finish(),
                    Length = text.Length,
                    ParagraphDirection = paragraph,
                };
            }
            finally
            {
                Com.Release(layout);
                Com.Release(format);
            }
        }
    }

    private static void SetRange(nint layout, int slot, nint value, DWriteTextRange range) =>
        Com.Check(((delegate* unmanaged[Stdcall]<nint, nint, DWriteTextRange, int>)Com.Vtbl(layout)[slot])(layout, value, range), "IDWriteTextLayout::Set");

    /// <summary>Called by <see cref="DWriteTextRenderer"/> during <c>Draw</c>, on this thread and under the lock.</summary>
    void IDWriteGlyphRunSink.DrawGlyphRun(float baselineOriginX, DWriteGlyphRun* run, DWriteGlyphRunDescription* description)
    {
        // Runs without glyphs only carry tabs, which GPUI's TextSystem replaces with spaces before laying out a line.
        if (run->GlyphCount == 0 || run->FontFace == 0 || run->GlyphIndices is null)
        {
            return;
        }
        FontId font = FontIdForFace(run->FontFace, (int)description->TextPosition);
        int count = (int)run->GlyphCount;
        var glyphIds = new ReadOnlySpan<ushort>(run->GlyphIndices, count);
        ReadOnlySpan<float> advances = run->GlyphAdvances is null ? [] : new ReadOnlySpan<float>(run->GlyphAdvances, count);
        ReadOnlySpan<DWriteGlyphOffset> offsets = run->GlyphOffsets is null ? [] : new ReadOnlySpan<DWriteGlyphOffset>(run->GlyphOffsets, count);
        ReadOnlySpan<ushort> clusterMap = description->ClusterMap is null ? [] : new ReadOnlySpan<ushort>(description->ClusterMap, (int)description->StringLength);
        _collector.AddGlyphRun(font, baselineOriginX, run->BidiLevel, glyphIds, advances, offsets, clusterMap, (int)description->TextPosition, _fonts[(int)font.Value].Info);
    }

    /// <summary>
    /// The FontId of a face DirectWrite drew with: the requested run's when it's that run's face, a known face's, or a
    /// new id for a face it fell back to (usually Segoe UI Symbol and other system fallbacks).
    /// </summary>
    private FontId FontIdForFace(nint face, int textPosition)
    {
        nint key = Identity(face);
        int offset = 0;
        foreach (FontRun run in _drawRuns)
        {
            if (textPosition < offset + run.Length)
            {
                if (_fonts[(int)run.FontId.Value].FaceKey == key)
                {
                    return run.FontId;
                }
                break;
            }
            offset += run.Length;
        }
        if (_faceIds.TryGetValue(key, out FontId id))
        {
            return id;
        }
        nint face3 = Com.Query(face, Com.IID_IDWriteFontFace3);
        if (face3 == 0)
        {
            throw new DirectWriteException("QueryInterface(IDWriteFontFace3)", Com.E_NOINTERFACE);
        }
        string family = "";
        nint names;
        if (Com.Call(face3, Slot.FontFace3_GetFamilyNames, (nint)(&names)) >= 0)
        {
            family = LocalizedName(names, _locale) ?? "";
            Com.Release(names);
        }
        Com.AddRef(_systemCollection);
        return Register(NewFontInfo(face3, family, _systemCollection, FontFeatures.Default, null));
    }

    // ---- Rasterization ----

    private readonly record struct RenderingMode(int Mode, int GridFit);

    private RenderingMode RecommendedMode(FontInfo font, float emSize)
    {
        int mode = 0, gridFit = 0;
        int hr = ((delegate* unmanaged[Stdcall]<nint, float, float, float, DWriteMatrix*, int, int, int, nint, int*, int*, int>)Com.Vtbl(font.Face)[Slot.FontFace3_GetRecommendedRenderingMode])(
            font.Face, emSize, 96, 96, null, 0, DWrite.OUTLINE_THRESHOLD_ANTIALIASED, DWrite.MEASURING_MODE_NATURAL, 0, &mode, &gridFit);
        Com.Check(hr, "GetRecommendedRenderingMode");
        // Bitmaps are rasterized, which outline rendering can't produce.
        return new RenderingMode(mode == DWrite.RENDERING_MODE1_OUTLINE ? DWrite.RENDERING_MODE1_NATURAL_SYMMETRIC : mode, gridFit);
    }

    private static DWriteGlyphRun SingleGlyphRun(FontInfo font, in RenderGlyphParams glyph, ushort* id, float* advance, DWriteGlyphOffset* offset) => new()
    {
        FontFace = font.Face,
        FontEmSize = glyph.FontSize.Value * glyph.ScaleFactor,
        GlyphCount = 1,
        GlyphIndices = id,
        GlyphAdvances = advance,
        GlyphOffsets = offset,
        IsSideways = 0,
        BidiLevel = 0,
    };

    private static D2DPoint2F BaselineOrigin(in RenderGlyphParams glyph) =>
        new((float)glyph.SubpixelVariantX / TextSystem.SubpixelVariantsX, (float)glyph.SubpixelVariantY / TextSystem.SubpixelVariantsY);

    /// <summary>A glyph run analysis of the glyph (the caller releases it).</summary>
    private nint GlyphAnalysis(FontInfo font, in RenderGlyphParams glyph)
    {
        RenderingMode mode = RecommendedMode(font, glyph.FontSize.Value * glyph.ScaleFactor);
        ushort id = (ushort)glyph.GlyphId.Value;
        float advance = 0;
        DWriteGlyphOffset offset = default;
        DWriteGlyphRun run = SingleGlyphRun(font, glyph, &id, &advance, &offset);
        D2DPoint2F origin = BaselineOrigin(glyph);
        nint analysis;
        int antialias = glyph.SubpixelRendering ? DWrite.TEXT_ANTIALIAS_MODE_CLEARTYPE : DWrite.TEXT_ANTIALIAS_MODE_GRAYSCALE;
        Com.Check(((delegate* unmanaged[Stdcall]<nint, DWriteGlyphRun*, DWriteMatrix*, int, int, int, int, float, float, nint*, int>)Com.Vtbl(_factory)[Slot.Factory3_CreateGlyphRunAnalysis])(
            _factory, &run, null, mode.Mode, DWrite.MEASURING_MODE_NATURAL, mode.GridFit, antialias, origin.X, origin.Y, &analysis), "CreateGlyphRunAnalysis");
        return analysis;
    }

    private readonly record struct ColorLayer((float R, float G, float B, float A) Color, nint Analysis);

    /// <summary>The COLR layers of an emoji glyph, each with a grayscale analysis (the caller releases them); empty when it has none.</summary>
    private List<ColorLayer> ColorLayers(FontInfo font, in RenderGlyphParams glyph)
    {
        var layers = new List<ColorLayer>();
        RenderingMode mode = RecommendedMode(font, glyph.FontSize.Value * glyph.ScaleFactor);
        ushort id = (ushort)glyph.GlyphId.Value;
        float advance = 0;
        DWriteGlyphOffset offset = default;
        DWriteGlyphRun run = SingleGlyphRun(font, glyph, &id, &advance, &offset);
        nint enumerator;
        int hr = ((delegate* unmanaged[Stdcall]<nint, D2DPoint2F, DWriteGlyphRun*, DWriteGlyphRunDescription*, uint, int, DWriteMatrix*, uint, nint*, int>)Com.Vtbl(_factory)[Slot.Factory4_TranslateColorGlyphRun])(
            _factory, BaselineOrigin(glyph), &run, null, DWrite.GLYPH_IMAGE_FORMATS_COLR, DWrite.MEASURING_MODE_NATURAL, null, 0, &enumerator);
        if (hr == Com.DWRITE_E_NOCOLOR)
        {
            return layers;
        }
        Com.Check(hr, "TranslateColorGlyphRun");
        try
        {
            while (true)
            {
                int more;
                Com.Check(Com.Call(enumerator, Slot.ColorEnum_MoveNext, (nint)(&more)), "MoveNext");
                if (more == 0)
                {
                    break;
                }
                DWriteColorGlyphRun1* color;
                Com.Check(Com.Call(enumerator, Slot.ColorEnum1_GetCurrentRun, (nint)(&color)), "GetCurrentRun");
                if ((color->GlyphImageFormat & ~DWrite.GLYPH_IMAGE_FORMATS_TRUETYPE) != DWrite.GLYPH_IMAGE_FORMATS_COLR)
                {
                    continue;
                }
                nint analysis;
                Com.Check(((delegate* unmanaged[Stdcall]<nint, DWriteGlyphRun*, DWriteMatrix*, int, int, int, int, float, float, nint*, int>)Com.Vtbl(_factory)[Slot.Factory3_CreateGlyphRunAnalysis])(
                    _factory, &color->Base.GlyphRun, null, mode.Mode, DWrite.MEASURING_MODE_NATURAL, mode.GridFit, DWrite.TEXT_ANTIALIAS_MODE_GRAYSCALE,
                    color->Base.BaselineOriginX, color->Base.BaselineOriginY, &analysis), "CreateGlyphRunAnalysis");
                DWriteColorF c = color->Base.RunColor;
                layers.Add(new ColorLayer((c.R, c.G, c.B, c.A), analysis));
            }
        }
        catch
        {
            foreach (ColorLayer layer in layers)
            {
                Com.Release(layer.Analysis);
            }
            throw;
        }
        finally
        {
            Com.Release(enumerator);
        }
        return layers;
    }

    private static Win32Rect TextureBounds(nint analysis, int textureType)
    {
        Win32Rect rect;
        Com.Check(((delegate* unmanaged[Stdcall]<nint, int, Win32Rect*, int>)Com.Vtbl(analysis)[Slot.Analysis_GetAlphaTextureBounds])(analysis, textureType, &rect), "GetAlphaTextureBounds");
        return rect;
    }

    private static void AlphaTexture(nint analysis, int textureType, Win32Rect bounds, Span<byte> buffer)
    {
        fixed (byte* b = buffer)
        {
            Com.Check(((delegate* unmanaged[Stdcall]<nint, int, Win32Rect*, byte*, uint, int>)Com.Vtbl(analysis)[Slot.Analysis_CreateAlphaTexture])(analysis, textureType, &bounds, b, (uint)buffer.Length),
                "CreateAlphaTexture");
        }
    }

    public Bounds<DevicePixels> GlyphRasterBounds(in RenderGlyphParams glyph)
    {
        lock (_lock)
        {
            FontInfo font = _fonts[(int)glyph.FontId.Value];
            List<ColorLayer> layers = [];
            if (glyph.IsEmoji)
            {
                try
                {
                    layers = ColorLayers(font, glyph);
                }
                catch (DirectWriteException)
                {
                    layers = [];
                }
            }
            nint single = layers.Count == 0 ? GlyphAnalysis(font, glyph) : 0;
            int textureType = glyph.SubpixelRendering ? DWrite.TEXTURE_CLEARTYPE_3x1 : DWrite.TEXTURE_ALIASED_1x1;
            try
            {
                int left = 0, top = 0, right = 0, bottom = 0;
                bool any = false;
                List<nint> analyses = single != 0 ? [single] : [.. layers.Select(layer => layer.Analysis)];
                foreach (nint analysis in analyses)
                {
                    Win32Rect r = TextureBounds(analysis, textureType);
                    if (r.Right <= r.Left || r.Bottom <= r.Top)
                    {
                        continue;
                    }
                    (left, top, right, bottom) = any ? (Math.Min(left, r.Left), Math.Min(top, r.Top), Math.Max(right, r.Right), Math.Max(bottom, r.Bottom)) : (r.Left, r.Top, r.Right, r.Bottom);
                    any = true;
                }
                return new Bounds<DevicePixels>(new Point<DevicePixels>(left, top), new Size<DevicePixels>(right - left, bottom - top));
            }
            finally
            {
                Com.Release(single);
                foreach (ColorLayer layer in layers)
                {
                    Com.Release(layer.Analysis);
                }
            }
        }
    }

    public RasterizedTile? RasterizeGlyph(in RenderGlyphParams glyph, Bounds<DevicePixels> rasterBounds)
    {
        int width = rasterBounds.Size.Width.Value, height = rasterBounds.Size.Height.Value;
        if (width <= 0 || height <= 0)
        {
            return null;
        }
        lock (_lock)
        {
            FontInfo font = _fonts[(int)glyph.FontId.Value];
            byte[] bytes;
            if (glyph.IsEmoji)
            {
                bytes = RasterizeColor(font, glyph, rasterBounds) ?? MonochromeAsBgra(RasterizeMonochrome(font, glyph with { SubpixelRendering = false }, rasterBounds));
            }
            else
            {
                bytes = RasterizeMonochrome(font, glyph, rasterBounds);
            }
            return new RasterizedTile(rasterBounds.Size, bytes);
        }
    }

    private static byte[] MonochromeAsBgra(byte[] alpha)
    {
        byte[] bgra = new byte[alpha.Length * 4];
        for (int i = 0; i < alpha.Length; i++)
        {
            bgra[(i * 4) + 3] = alpha[i];
        }
        return bgra;
    }

    private byte[] RasterizeMonochrome(FontInfo font, in RenderGlyphParams glyph, Bounds<DevicePixels> bounds)
    {
        nint analysis = GlyphAnalysis(font, glyph);
        try
        {
            int width = bounds.Size.Width.Value, height = bounds.Size.Height.Value, pixels = width * height;
            var rect = new Win32Rect { Left = bounds.Origin.X.Value, Top = bounds.Origin.Y.Value, Right = bounds.Origin.X.Value + width, Bottom = bounds.Origin.Y.Value + height };
            if (!glyph.SubpixelRendering)
            {
                byte[] alpha = new byte[pixels];
                AlphaTexture(analysis, DWrite.TEXTURE_ALIASED_1x1, rect, alpha);
                return alpha;
            }
            byte[] bytes = new byte[pixels * 4];
            AlphaTexture(analysis, DWrite.TEXTURE_CLEARTYPE_3x1, rect, bytes.AsSpan(0, pixels * 3));
            DirectWriteLayout.ExpandClearType(bytes, pixels);
            return bytes;
        }
        finally
        {
            Com.Release(analysis);
        }
    }

    private byte[]? RasterizeColor(FontInfo font, in RenderGlyphParams glyph, Bounds<DevicePixels> bounds)
    {
        List<ColorLayer> layers;
        try
        {
            layers = ColorLayers(font, glyph);
        }
        catch (DirectWriteException)
        {
            return null;
        }
        if (layers.Count == 0)
        {
            return null;
        }
        try
        {
            var bitmap = new ColorGlyphBitmap(bounds.Size.Width.Value, bounds.Size.Height.Value);
            DirectWriteRenderingParams rendering = RenderingParams();
            foreach (ColorLayer layer in layers)
            {
                Win32Rect r = TextureBounds(layer.Analysis, DWrite.TEXTURE_ALIASED_1x1);
                int w = r.Right - r.Left, h = r.Bottom - r.Top;
                if (w <= 0 || h <= 0)
                {
                    continue;
                }
                byte[] coverage = new byte[w * h];
                AlphaTexture(layer.Analysis, DWrite.TEXTURE_ALIASED_1x1, r, coverage);
                bitmap.Composite(layer.Color, r.Left - bounds.Origin.X.Value, r.Top - bounds.Origin.Y.Value, w, h, coverage, rendering);
            }
            return bitmap.ToPremultipliedBgra();
        }
        finally
        {
            foreach (ColorLayer layer in layers)
            {
                Com.Release(layer.Analysis);
            }
        }
    }

    /// <summary>DirectWrite's default rendering parameters, read once (Rust's <c>system_font_rendering_params</c>).</summary>
    private DirectWriteRenderingParams RenderingParams()
    {
        if (_renderingParams is { } known)
        {
            return known;
        }
        DirectWriteRenderingParams result = DirectWriteRenderingParams.Default;
        nint plain;
        if (Com.Call(_factory, Slot.Factory_CreateRenderingParams, (nint)(&plain)) >= 0)
        {
            nint params1 = Com.Query(plain, Com.IID_IDWriteRenderingParams1);
            if (params1 != 0)
            {
                result = new DirectWriteRenderingParams(Com.CallFloat(params1, Slot.RenderingParams_GetGamma), Com.CallFloat(params1, Slot.RenderingParams1_GetGrayscaleEnhancedContrast));
                Com.Release(params1);
            }
            Com.Release(plain);
        }
        _renderingParams = result;
        return result;
    }

    // ---- Helpers ----

    /// <summary>A copy of a font table (big-endian tag), or null.</summary>
    private static byte[]? FontTable(nint face, uint tag)
    {
        // DirectWrite takes the tag as its bytes in file order read little-endian.
        uint dwriteTag = System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(tag);
        void* data;
        uint size;
        void* context;
        int exists;
        int hr = ((delegate* unmanaged[Stdcall]<nint, uint, void**, uint*, void**, int*, int>)Com.Vtbl(face)[Slot.FontFace_TryGetFontTable])(face, dwriteTag, &data, &size, &context, &exists);
        if (hr < 0 || exists == 0)
        {
            return null;
        }
        // SAFETY: DirectWrite keeps the table alive until the context is released below.
        byte[] table = data is null ? [] : new ReadOnlySpan<byte>(data, (int)size).ToArray();
        ((delegate* unmanaged[Stdcall]<nint, void*, void>)Com.Vtbl(face)[Slot.FontFace_ReleaseFontTable])(face, context);
        return table;
    }

    /// <summary>A localized string in <paramref name="locale"/>, else en-US, else the first one (Rust's <c>get_name</c>).</summary>
    private static string? LocalizedName(nint strings, string locale)
    {
        uint index = 0;
        int exists = 0;
        var find = (delegate* unmanaged[Stdcall]<nint, char*, uint*, int*, int>)Com.Vtbl(strings)[Slot.Localized_FindLocaleName];
        fixed (char* l = locale)
        {
            find(strings, l, &index, &exists);
        }
        if (exists == 0)
        {
            fixed (char* l = "en-US")
            {
                find(strings, l, &index, &exists);
            }
        }
        if (exists == 0)
        {
            // Some fonts are named only in the language they were made for: take the first name they have.
            if (Com.CallUInt(strings, Slot.Localized_GetCount) == 0)
            {
                return null;
            }
            index = 0;
        }
        return ReadString(strings, index, Slot.Localized_GetStringLength, Slot.Localized_GetString);
    }

    private static string? ListString(nint list, uint index) => ReadString(list, index, Slot.StringList_GetStringLength, Slot.StringList_GetString);

    private static string? ReadString(nint strings, uint index, int lengthSlot, int stringSlot)
    {
        uint length;
        if (((delegate* unmanaged[Stdcall]<nint, uint, uint*, int>)Com.Vtbl(strings)[lengthSlot])(strings, index, &length) < 0)
        {
            return null;
        }
        char[] buffer = new char[length + 1];
        fixed (char* b = buffer)
        {
            if (((delegate* unmanaged[Stdcall]<nint, uint, char*, uint, int>)Com.Vtbl(strings)[stringSlot])(strings, index, b, length + 1) < 0)
            {
                return null;
            }
        }
        return new string(buffer, 0, (int)length);
    }

    private static string UserLocale()
    {
        char* buffer = stackalloc char[85];
        int length = DWriteNative.GetUserDefaultLocaleName(buffer, 85);
        return length > 1 ? new string(buffer, 0, length - 1) : "en-US";
    }

    private static bool SystemSubpixelRendering()
    {
        uint value = 0;
        return !DWriteNative.SystemParametersInfo(DWriteNative.SPI_GETFONTSMOOTHINGTYPE, 0, &value, 0) || value == DWriteNative.FE_FONTSMOOTHINGCLEARTYPE;
    }

    /// <summary>The icon title font's face name (Rust's <c>get_system_ui_font_name</c>), else Segoe UI.</summary>
    private static string SystemUiFontName()
    {
        byte* logFont = stackalloc byte[DWriteNative.LogFontSize];
        new Span<byte>(logFont, DWriteNative.LogFontSize).Clear();
        if (!DWriteNative.SystemParametersInfo(DWriteNative.SPI_GETICONTITLELOGFONT, DWriteNative.LogFontSize, logFont, 0))
        {
            return "Segoe UI";
        }
        var name = new ReadOnlySpan<char>(logFont + DWriteNative.LogFontFaceNameOffset, 32);
        int end = name.IndexOf('\0');
        string result = new(end < 0 ? name : name[..end]);
        return result.Length == 0 ? "Segoe UI" : result;
    }
}
