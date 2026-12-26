using System.Runtime.Versioning;

namespace Gpui.Platform.MacOS.CoreText;

/// <summary>
/// <see cref="IPlatformTextSystem"/> over CoreText (port of Rust's <c>AppleTextSystem</c>,
/// <c>gpui_platform_apple/src/text_system.rs</c> and <c>open_type.rs</c>): families matched among the fonts added from
/// memory, then the installed ones, with CSS matching over each family's faces; features and fallback families as
/// font descriptor attributes (<c>kCTFontFeatureSettingsAttribute</c>, <c>kCTFontCascadeListAttribute</c>); lines laid
/// out by <c>CTLine</c> (itemization, bidi, shaping and fallback are Core Text's); glyphs drawn into a
/// <c>CGBitmapContext</c>, in color for emoji. Rust reads metrics through font-kit; the port reads the same values from
/// the <c>CTFont</c>. Thread-safe: every call takes one lock.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed unsafe class CoreTextTextSystem : IPlatformTextSystem, IDisposable
{
    /// <summary>The glyphs Core Text draws in color, which include COLR version 1 paint graphs and bitmap images.</summary>
    private static readonly ColorGlyphSupport s_colorSupport = new(ColrSupport.LayersAndPaintGraphs, ColorBitmapSupport.Drawn);

    /// <summary>The font Core Text falls back to once no other covers a character; its glyphs aren't missing by id.</summary>
    private const string LastResortPostScriptName = "LastResort";

    /// <summary>Font sizes can animate, so the sized-font cache is cleared rather than left to grow.</summary>
    private const int MaxSizedFonts = 256;

    private sealed class LoadedFont
    {
        public required nint Font { get; init; } // CTFont at the base size, with features and cascade applied
        public required FontFaceInfo Info { get; init; }
        public required FaceProperties Properties { get; init; }
        public WeightAxis? WeightAxis { get; init; }
        public byte[]? Serialized { get; set; }
    }

    /// <summary>A face loaded from font data the app added (Rust's <c>AddedFace</c>).</summary>
    private sealed record AddedFace(string Family, nint Descriptor, double Weight, bool Italic);

    /// <summary>The range and current coordinate of a variable face's weight axis (Rust's <c>WeightAxis</c>).</summary>
    private readonly record struct WeightAxis(double Min, double Max, double Current);

    private readonly Lock _lock = new();
    private readonly List<LoadedFont> _fonts = [];
    private readonly List<AddedFace> _addedFaces = [];
    private readonly Dictionary<string, FontId?> _selections = [];
    private readonly Dictionary<string, FontId[]> _families = [];
    private readonly Dictionary<string, FontId> _byPostScriptName = [];
    private readonly Dictionary<(FontId, long), FontId> _variations = [];
    private readonly Dictionary<(FontId, uint), nint> _sizedFonts = [];
    private readonly CoreTextRunCollector _collector = new();

    public CoreTextTextSystem()
    {
        if (!OperatingSystem.IsMacOS())
        {
            throw new PlatformNotSupportedException("The CoreText text system runs on macOS.");
        }
        // Touch CoreText so a missing framework fails here, where the caller falls back.
        _ = CT.kCTFontAttributeName;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (LoadedFont font in _fonts)
            {
                CT.ReleaseIfNotNull(font.Font);
            }
            _fonts.Clear();
            foreach (nint sized in _sizedFonts.Values)
            {
                CT.ReleaseIfNotNull(sized);
            }
            _sizedFonts.Clear();
            foreach (AddedFace face in _addedFaces)
            {
                CT.ReleaseIfNotNull(face.Descriptor);
            }
            _addedFaces.Clear();
        }
    }

    // ---- Fonts ----

    /// <summary>
    /// Loads each face in each font's data as its own descriptor (Rust's <c>fonts_in_data</c>): the named instances of a
    /// variable font, the fonts of a collection, or the one font of any other file. Faces without a family or PostScript
    /// name are skipped.
    /// </summary>
    public void AddFonts(IEnumerable<ReadOnlyMemory<byte>> fonts)
    {
        lock (_lock)
        {
            foreach (ReadOnlyMemory<byte> font in fonts)
            {
                nint data;
                fixed (byte* bytes = font.Span)
                {
                    data = CT.CFDataCreate(0, bytes, font.Length);
                }
                nint descriptors = CT.CTFontManagerCreateFontDescriptorsFromData(data);
                CT.CFRelease(data);
                if (descriptors == 0)
                {
                    continue;
                }
                nint count = CT.CFArrayGetCount(descriptors);
                for (nint i = 0; i < count; i++)
                {
                    nint descriptor = CT.CFArrayGetValueAtIndex(descriptors, i);
                    nint native = CT.CTFontCreateWithFontDescriptor(descriptor, 16, 0);
                    if (native == 0)
                    {
                        continue;
                    }
                    string? family = CT.FontName(native, CT.kCTFontFamilyNameKey);
                    string? postScript = CT.FontName(native, CT.kCTFontPostScriptNameKey);
                    if (family is not null && postScript is not null)
                    {
                        _addedFaces.Add(new AddedFace(family, CT.CFRetain(descriptor), NormalizedWeight(native), (CT.CTFontGetSymbolicTraits(native) & CT.kCTFontItalicTrait) != 0));
                    }
                    CT.CFRelease(native);
                }
                CT.CFRelease(descriptors);
            }
            // Families that weren't found may be now.
            foreach (string key in _selections.Where(entry => entry.Value is null).Select(entry => entry.Key).ToArray())
            {
                _selections.Remove(key);
            }
        }
    }

    public IReadOnlyList<string> AllFontNames()
    {
        lock (_lock)
        {
            var names = new SortedSet<string>(StringComparer.Ordinal);
            nint families = CT.CTFontManagerCopyAvailableFontFamilyNames();
            if (families != 0)
            {
                nint count = CT.CFArrayGetCount(families);
                for (nint i = 0; i < count; i++)
                {
                    if (CT.ToManaged(CT.CFArrayGetValueAtIndex(families, i)) is { } name)
                    {
                        names.Add(name);
                    }
                }
                CT.CFRelease(families);
            }
            foreach (AddedFace face in _addedFaces)
            {
                names.Add(face.Family);
            }
            return [.. names];
        }
    }

    public string? GenericFontFamily(Gpui.GenericFontFamily family) => family switch
    {
        Gpui.GenericFontFamily.Serif => "Times New Roman",
        Gpui.GenericFontFamily.SansSerif => "Helvetica",
        Gpui.GenericFontFamily.Monospace => "Menlo",
        Gpui.GenericFontFamily.Cursive => "Snell Roundhand",
        Gpui.GenericFontFamily.Fantasy => "Papyrus",
    };

    public FontId FontId(Font font)
    {
        if (FindFontId(font) is { } id)
        {
            return id;
        }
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
        foreach (string family in (ReadOnlySpan<string>)[TextStyle.SystemUiFont, "Helvetica"])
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
        string selection = NativeTextSupport.FontKey(font);
        lock (_lock)
        {
            if (_selections.TryGetValue(selection, out FontId? known))
            {
                return known;
            }
            string familyKey = FamilyKey(font);
            if (!_families.TryGetValue(familyKey, out FontId[]? candidates))
            {
                candidates = LoadFamily(font.Family, font.Features, font.Fallbacks);
                if (candidates.Length > 0)
                {
                    _families[familyKey] = candidates;
                }
            }
            FontId? id = null;
            if (candidates.Length > 0)
            {
                var properties = new FaceProperties[candidates.Length];
                for (int i = 0; i < candidates.Length; i++)
                {
                    properties[i] = _fonts[(int)candidates[i].Value].Properties;
                }
                int best = CoreTextLayout.FindBestMatch(properties, new FaceProperties(font.Weight.Value, font.Style));
                id = InstanceForWeight(candidates[Math.Max(best, 0)], font.Weight);
            }
            _selections[selection] = id;
            return id;
        }
    }

    private static string FamilyKey(Font font) =>
        NativeTextSupport.FontKey(font with { Weight = FontWeight.Normal, Style = FontStyle.Normal });

    /// <summary>The faces of a family with the features and fallbacks applied (Rust's <c>load_family</c>).</summary>
    private FontId[] LoadFamily(string name, FontFeatures features, IReadOnlyList<string>? fallbacks)
    {
        string family = name == TextStyle.SystemUiFont ? ".AppleSystemUIFont" : name;
        var ids = new List<FontId>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        List<nint> descriptors = [];
        bool added = false;
        foreach (AddedFace face in _addedFaces)
        {
            if (string.Equals(face.Family, family, StringComparison.OrdinalIgnoreCase))
            {
                descriptors.Add(CT.CFRetain(face.Descriptor));
                added = true;
            }
        }
        if (!added)
        {
            descriptors = SystemFamily(family);
        }
        foreach (nint descriptor in descriptors)
        {
            nint plain = CT.CTFontCreateWithFontDescriptor(descriptor, 16, 0);
            CT.CFRelease(descriptor);
            if (plain == 0)
            {
                continue;
            }
            nint font = ApplyFeaturesAndFallbacks(plain, features, fallbacks);
            CT.CFRelease(plain);
            string? fullName = CT.FontName(font, CT.kCTFontFullNameKey);
            // GPUI measures with 'm' in places; a font without one isn't loaded (Segoe Fluent Icons excepted, as in Rust).
            if (GlyphFor(font, 'm') is null && fullName != "Segoe Fluent Icons")
            {
                CT.CFRelease(font);
                continue;
            }
            string? postScript = CT.FontName(font, CT.kCTFontPostScriptNameKey);
            if (postScript is null || !seen.Add(postScript) || TraitsOf(font) is not { } properties)
            {
                CT.CFRelease(font);
                continue;
            }
            var id = new FontId((uint)_fonts.Count);
            ids.Add(id);
            _byPostScriptName[postScript] = id;
            // Only app-added fonts use CSS weights as axis coordinates; installed fonts keep their named instances.
            _fonts.Add(new LoadedFont { Font = font, Info = FaceInfo(font), Properties = properties, WeightAxis = added ? WeightAxisOf(font) : null });
        }
        return [.. ids];
    }

    /// <summary>The descriptors of an installed family's faces (the caller releases them).</summary>
    private static List<nint> SystemFamily(string family)
    {
        var result = new List<nint>();
        nint name = CT.String(family);
        nint attributes = CT.Dictionary([CT.kCTFontFamilyNameAttribute], [name]);
        CT.CFRelease(name);
        nint descriptor = CT.CTFontDescriptorCreateWithAttributes(attributes);
        CT.CFRelease(attributes);
        nint matching = CT.CTFontDescriptorCreateMatchingFontDescriptors(descriptor, 0);
        CT.CFRelease(descriptor);
        if (matching == 0)
        {
            return result;
        }
        nint count = CT.CFArrayGetCount(matching);
        for (nint i = 0; i < count; i++)
        {
            nint candidate = CT.CFArrayGetValueAtIndex(matching, i);
            nint familyName = CT.CTFontDescriptorCopyAttribute(candidate, CT.kCTFontFamilyNameAttribute);
            bool same = string.Equals(CT.ToManaged(familyName), family, StringComparison.OrdinalIgnoreCase);
            CT.ReleaseIfNotNull(familyName);
            if (same)
            {
                result.Add(CT.CFRetain(candidate));
            }
        }
        CT.CFRelease(matching);
        return result;
    }

    /// <summary>A copy of <paramref name="font"/> with feature settings and a cascade list (Rust's <c>apply_features_and_fallbacks</c>).</summary>
    private nint ApplyFeaturesAndFallbacks(nint font, FontFeatures features, IReadOnlyList<string>? fallbacks)
    {
        var keys = new List<nint> { CT.kCTFontFeatureSettingsAttribute };
        var values = new List<nint> { FeatureArray(features) };
        if (fallbacks is { Count: > 0 })
        {
            keys.Add(CT.kCTFontCascadeListAttribute);
            values.Add(FallbackArray(fallbacks, font));
        }
        nint attributes = CT.Dictionary(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(keys), System.Runtime.InteropServices.CollectionsMarshal.AsSpan(values));
        foreach (nint value in values)
        {
            CT.CFRelease(value);
        }
        nint descriptor = CT.CTFontDescriptorCreateWithAttributes(attributes);
        CT.CFRelease(attributes);
        nint copy = CT.CTFontCreateCopyWithAttributes(font, 0, 0, descriptor);
        CT.CFRelease(descriptor);
        return copy != 0 ? copy : CT.CFRetain(font);
    }

    /// <summary>The OpenType feature settings, as Core Text's tag/value dictionaries.</summary>
    private static nint FeatureArray(FontFeatures features)
    {
        nint array = CT.CFArrayCreateMutable(0, 0, CT.kCFTypeArrayCallBacks);
        foreach ((string tag, uint value) in features.Settings)
        {
            nint tagString = CT.String(tag);
            nint number = CT.Number((int)value);
            nint entry = CT.Dictionary([CT.kCTFontOpenTypeFeatureTag, CT.kCTFontOpenTypeFeatureValue], [tagString, number]);
            CT.CFArrayAppendValue(array, entry);
            CT.CFRelease(entry);
            CT.CFRelease(number);
            CT.CFRelease(tagString);
        }
        return array;
    }

    /// <summary>
    /// The cascade list for a font's fallback families (Rust's <c>generate_fallback_array</c>): an added family's faces
    /// (Core Text finds families by name only among installed fonts), closest style and weight first; an installed
    /// family by name with the font's weight and slant; then the system's default cascade.
    /// </summary>
    private nint FallbackArray(IReadOnlyList<string> fallbacks, nint font)
    {
        double weight = NormalizedWeight(font);
        bool italic = (CT.CTFontGetSymbolicTraits(font) & CT.kCTFontItalicTrait) != 0;
        nint array = CT.CFArrayCreateMutable(0, 0, CT.kCFTypeArrayCallBacks);
        foreach (string fallback in fallbacks)
        {
            AddedFace[] faces = [.. _addedFaces.Where(face => face.Family == fallback)
                .OrderBy(face => face.Italic != italic).ThenBy(face => Math.Abs(face.Weight - weight))];
            if (faces.Length > 0)
            {
                foreach (AddedFace face in faces)
                {
                    CT.CFArrayAppendValue(array, face.Descriptor);
                }
                continue;
            }
            nint name = CT.String(fallback);
            nint weightNumber = CT.Number(weight);
            nint slantNumber = CT.Number(italic ? 1.0 : 0.0);
            nint traits = CT.Dictionary([CT.kCTFontWeightTrait, CT.kCTFontSlantTrait], [weightNumber, slantNumber]);
            nint attributes = CT.Dictionary([CT.kCTFontFamilyNameAttribute, CT.kCTFontTraitsAttribute], [name, traits]);
            nint descriptor = CT.CTFontDescriptorCreateWithAttributes(attributes);
            CT.CFArrayAppendValue(array, descriptor);
            foreach (nint value in (ReadOnlySpan<nint>)[descriptor, attributes, traits, slantNumber, weightNumber, name])
            {
                CT.CFRelease(value);
            }
        }
        nint cascade = DefaultCascade(font);
        if (cascade != 0)
        {
            nint count = CT.CFArrayGetCount(cascade);
            for (nint i = 0; i < count; i++)
            {
                CT.CFArrayAppendValue(array, CT.CFArrayGetValueAtIndex(cascade, i));
            }
            CT.CFRelease(cascade);
        }
        return array;
    }

    private static nint DefaultCascade(nint font)
    {
        nint languages = CT.CFLocaleCopyPreferredLanguages();
        nint cascade = CT.CTFontCopyDefaultCascadeListForLanguages(font, languages);
        CT.ReleaseIfNotNull(languages);
        return cascade;
    }

    /// <summary>A font's weight from −1 to 1, or 0 (regular) for a font that doesn't report one.</summary>
    private static double NormalizedWeight(nint font)
    {
        nint traits = CT.CTFontCopyTraits(font);
        if (traits == 0)
        {
            return 0;
        }
        double weight = CT.ToDouble(CT.CFDictionaryGetValue(traits, CT.kCTFontWeightTrait)) ?? 0;
        CT.CFRelease(traits);
        return weight;
    }

    /// <summary>A face's CSS properties from its traits (font-kit's <c>properties</c>), or null when a trait is missing.</summary>
    private static FaceProperties? TraitsOf(nint font)
    {
        nint traits = CT.CTFontCopyTraits(font);
        if (traits == 0)
        {
            return null;
        }
        try
        {
            if (CT.ToDouble(CT.CFDictionaryGetValue(traits, CT.kCTFontWeightTrait)) is not { } weight
                || CT.ToDouble(CT.CFDictionaryGetValue(traits, CT.kCTFontWidthTrait)) is not { } width
                || CT.ToDouble(CT.CFDictionaryGetValue(traits, CT.kCTFontSlantTrait)) is not { } slant
                || CT.CFDictionaryGetValue(traits, CT.kCTFontSymbolicTrait) == 0)
            {
                return null;
            }
            bool italic = (CT.CTFontGetSymbolicTraits(font) & CT.kCTFontItalicTrait) != 0;
            FontStyle style = italic ? FontStyle.Italic : slant > 0 ? FontStyle.Oblique : FontStyle.Normal;
            return new FaceProperties(CoreTextLayout.CssWeight(weight), style, CoreTextLayout.CssStretch(width));
        }
        finally
        {
            CT.CFRelease(traits);
        }
    }

    private static WeightAxis? WeightAxisOf(nint font)
    {
        const long WeightTag = 0x77676874; // 'wght'
        nint axes = CT.CTFontCopyVariationAxes(font);
        if (axes == 0)
        {
            return null;
        }
        try
        {
            nint count = CT.CFArrayGetCount(axes);
            for (nint i = 0; i < count; i++)
            {
                nint axis = CT.CFArrayGetValueAtIndex(axes, i);
                if (CT.ToDouble(CT.CFDictionaryGetValue(axis, CT.kCTFontVariationAxisIdentifierKey)) != WeightTag)
                {
                    continue;
                }
                if (CT.ToDouble(CT.CFDictionaryGetValue(axis, CT.kCTFontVariationAxisMinimumValueKey)) is not { } min
                    || CT.ToDouble(CT.CFDictionaryGetValue(axis, CT.kCTFontVariationAxisMaximumValueKey)) is not { } max
                    || CT.ToDouble(CT.CFDictionaryGetValue(axis, CT.kCTFontVariationAxisDefaultValueKey)) is not { } defaultValue
                    || !double.IsFinite(min) || !double.IsFinite(max) || min > max)
                {
                    return null;
                }
                double current = defaultValue;
                nint variation = CT.CTFontCopyVariation(font);
                if (variation != 0)
                {
                    nint key = CT.Number(WeightTag);
                    current = CT.ToDouble(CT.CFDictionaryGetValue(variation, key)) ?? defaultValue;
                    CT.CFRelease(key);
                    CT.CFRelease(variation);
                }
                return new WeightAxis(min, max, current);
            }
            return null;
        }
        finally
        {
            CT.CFRelease(axes);
        }
    }

    /// <summary>The instance of an added variable face at a weight (Rust's <c>instance_for_weight</c>), cached.</summary>
    private FontId InstanceForWeight(FontId id, FontWeight weight)
    {
        LoadedFont source = _fonts[(int)id.Value];
        if (source.WeightAxis is not { } axis || !float.IsFinite(weight.Value))
        {
            return id;
        }
        double current = Math.Clamp(weight.Value, axis.Min, axis.Max);
        if (current == axis.Current)
        {
            return id;
        }
        long bits = BitConverter.DoubleToInt64Bits(current);
        if (_variations.TryGetValue((id, bits), out FontId existing))
        {
            return existing;
        }
        nint key = CT.Number(0x77676874L);
        nint value = CT.Number(current);
        nint variation = CT.Dictionary([key], [value]);
        nint attributes = CT.Dictionary([CT.kCTFontVariationAttribute], [variation]);
        nint descriptor = CT.CTFontDescriptorCreateWithAttributes(attributes);
        nint font = CT.CTFontCreateCopyWithAttributes(source.Font, 0, 0, descriptor);
        foreach (nint release in (ReadOnlySpan<nint>)[descriptor, attributes, variation, value, key])
        {
            CT.CFRelease(release);
        }
        if (font == 0)
        {
            return id;
        }
        var instance = new FontId((uint)_fonts.Count);
        _fonts.Add(new LoadedFont { Font = font, Info = source.Info, Properties = source.Properties, WeightAxis = axis with { Current = current } });
        _variations[(id, bits)] = instance;
        return instance;
    }

    /// <summary>The id of a font Core Text substituted, by PostScript name (Rust's <c>id_for_native_font</c>).</summary>
    private FontId IdForNativeFont(nint font, string? postScriptName)
    {
        postScriptName ??= "";
        if (_byPostScriptName.TryGetValue(postScriptName, out FontId id))
        {
            return id;
        }
        id = new FontId((uint)_fonts.Count);
        _byPostScriptName[postScriptName] = id;
        _fonts.Add(new LoadedFont { Font = CT.CFRetain(font), Info = FaceInfo(font), Properties = TraitsOf(font) ?? new FaceProperties(400, FontStyle.Normal) });
        return id;
    }

    private static FontFaceInfo FaceInfo(nint font) => FontFaceInfo.FromTables(tag => Table(font, tag), s_colorSupport);

    private static byte[]? Table(nint font, uint tag)
    {
        nint data = CT.CTFontCopyTable(font, tag, CT.kCTFontTableOptionNoOptions);
        if (data == 0)
        {
            return null;
        }
        // SAFETY: the bytes belong to the CFData, copied before it is released.
        byte[] bytes = new ReadOnlySpan<byte>(CT.CFDataGetBytePtr(data), (int)CT.CFDataGetLength(data)).ToArray();
        CT.CFRelease(data);
        return bytes;
    }

    private LoadedFont Loaded(FontId id)
    {
        lock (_lock)
        {
            return _fonts[(int)id.Value];
        }
    }

    public FontData? FontData(FontId fontId)
    {
        LoadedFont font = Loaded(fontId);
        lock (_lock)
        {
            if (font.Serialized is null)
            {
                nint tags = CT.CTFontCopyAvailableTables(font.Font, CT.kCTFontTableOptionNoOptions);
                if (tags == 0)
                {
                    return null;
                }
                nint count = CT.CFArrayGetCount(tags);
                uint[] tagList = new uint[count];
                for (nint i = 0; i < count; i++)
                {
                    // The array holds CTFontTableTag values themselves, not CF objects.
                    tagList[i] = (uint)CT.CFArrayGetValueAtIndex(tags, i);
                }
                CT.CFRelease(tags);
                font.Serialized = CoreTextLayout.SerializeFace(tagList, tag => Table(font.Font, tag));
            }
            return font.Serialized is { } bytes ? new FontData(bytes, 0) : null;
        }
    }

    public FontId? FallbackFont(FontId baseFont, int codepoint, IReadOnlyList<FontId> excluded)
    {
        lock (_lock)
        {
            nint font = _fonts[(int)baseFont.Value].Font;
            string? name = CT.FontName(font, CT.kCTFontPostScriptNameKey);
            bool Accept(nint candidate, out string? postScript)
            {
                postScript = CT.FontName(candidate, CT.kCTFontPostScriptNameKey);
                if (postScript is null || postScript == name || postScript == LastResortPostScriptName)
                {
                    return false;
                }
                return !(_byPostScriptName.TryGetValue(postScript, out FontId id) && (id == baseFont || excluded.Contains(id)));
            }
            if (FindFallback(font, codepoint, Accept) is not ({ } fallback, { } fallbackName))
            {
                return null;
            }
            FontId result = _byPostScriptName.TryGetValue(fallbackName, out FontId known) ? known : IdForNativeFont(fallback, fallbackName);
            CT.CFRelease(fallback);
            return result;
        }
    }

    private delegate bool Acceptor(nint candidate, out string? postScriptName);

    /// <summary>
    /// A font with a glyph for <paramref name="codepoint"/> that <paramref name="accept"/> takes (Rust's
    /// <c>find_fallback</c>): Core Text's pick for the character, then the font's cascade list, then the system's
    /// default cascade. The caller releases the font.
    /// </summary>
    private static (nint Font, string? Name)? FindFallback(nint font, int codepoint, Acceptor accept)
    {
        if (!System.Text.Rune.TryCreate(codepoint, out System.Text.Rune rune))
        {
            return null;
        }
        char* units = stackalloc char[2];
        int length = rune.EncodeToUtf16(new Span<char>(units, 2));
        double size = CT.CTFontGetSize(font);

        (nint, string?)? Check(nint candidate)
        {
            if (candidate == 0)
            {
                return null;
            }
            if (accept(candidate, out string? postScript))
            {
                ushort* glyphs = stackalloc ushort[2];
                CT.CTFontGetGlyphsForCharacters(candidate, units, glyphs, length);
                if (glyphs[0] != 0)
                {
                    return (candidate, postScript);
                }
            }
            CT.CFRelease(candidate);
            return null;
        }

        nint text = CT.String(new ReadOnlySpan<char>(units, length));
        nint forString = CT.CTFontCreateForString(font, text, new CFRange(0, length));
        CT.CFRelease(text);
        if (Check(forString) is { } direct)
        {
            return direct;
        }
        nint descriptor = CT.CTFontCopyFontDescriptor(font);
        nint cascade = descriptor == 0 ? 0 : CT.CTFontDescriptorCopyAttribute(descriptor, CT.kCTFontCascadeListAttribute);
        CT.ReleaseIfNotNull(descriptor);
        foreach (nint list in (ReadOnlySpan<nint>)[cascade, 0])
        {
            nint array = list != 0 ? list : DefaultCascade(font);
            if (array == 0 || CT.CFGetTypeID(array) != CT.CFArrayGetTypeID())
            {
                CT.ReleaseIfNotNull(array);
                continue;
            }
            nint count = CT.CFArrayGetCount(array);
            for (nint i = 0; i < count; i++)
            {
                if (Check(CT.CTFontCreateWithFontDescriptor(CT.CFArrayGetValueAtIndex(array, i), size, 0)) is { } found)
                {
                    CT.CFRelease(array);
                    return found;
                }
            }
            CT.CFRelease(array);
        }
        return null;
    }

    // ---- Metrics ----

    public Gpui.FontMetrics FontMetrics(FontId fontId)
    {
        nint font = Loaded(fontId).Font;
        uint unitsPerEm = CT.CTFontGetUnitsPerEm(font);
        float scale = (float)(unitsPerEm / CT.CTFontGetSize(font));
        float thickness = (float)CT.CTFontGetUnderlineThickness(font);
        CGRect box = CT.CTFontGetBoundingBox(font);
        return new Gpui.FontMetrics(unitsPerEm,
            (float)CT.CTFontGetAscent(font) * scale,
            -(float)CT.CTFontGetDescent(font) * scale,
            (float)CT.CTFontGetLeading(font) * scale,
            // font-kit reports the underline's center line.
            ((float)CT.CTFontGetUnderlinePosition(font) + (thickness * 0.5f)) * scale,
            thickness * scale,
            (float)CT.CTFontGetCapHeight(font) * scale,
            (float)CT.CTFontGetXHeight(font) * scale,
            new Bounds<Pixels>(new Point<Pixels>((float)box.Origin.X * scale, (float)box.Origin.Y * scale), new Size<Pixels>((float)box.Size.Width * scale, (float)box.Size.Height * scale)));
    }

    public Bounds<Pixels> TypographicBounds(FontId fontId, GlyphId glyphId)
    {
        nint font = Loaded(fontId).Font;
        ushort glyph = (ushort)glyphId.Value;
        CGRect rect;
        CT.CTFontGetBoundingRectsForGlyphs(font, CT.kCTFontOrientationDefault, &glyph, &rect, 1);
        float scale = (float)(CT.CTFontGetUnitsPerEm(font) / CT.CTFontGetSize(font));
        return new Bounds<Pixels>(new Point<Pixels>((float)rect.Origin.X * scale, (float)rect.Origin.Y * scale), new Size<Pixels>((float)rect.Size.Width * scale, (float)rect.Size.Height * scale));
    }

    public Size<Pixels> Advance(FontId fontId, GlyphId glyphId)
    {
        nint font = Loaded(fontId).Font;
        ushort glyph = (ushort)glyphId.Value;
        CGSize advance;
        CT.CTFontGetAdvancesForGlyphs(font, CT.kCTFontOrientationDefault, &glyph, &advance, 1);
        float scale = (float)(CT.CTFontGetUnitsPerEm(font) / CT.CTFontGetSize(font));
        return new Size<Pixels>((float)advance.Width * scale, (float)advance.Height * scale);
    }

    public GlyphId? GlyphForChar(FontId fontId, int codepoint) => GlyphFor(Loaded(fontId).Font, codepoint);

    private static GlyphId? GlyphFor(nint font, int codepoint)
    {
        if (!System.Text.Rune.TryCreate(codepoint, out System.Text.Rune rune))
        {
            return null;
        }
        char* units = stackalloc char[2];
        ushort* glyphs = stackalloc ushort[2];
        int length = rune.EncodeToUtf16(new Span<char>(units, 2));
        CT.CTFontGetGlyphsForCharacters(font, units, glyphs, length);
        return glyphs[0] == 0 ? null : new GlyphId(glyphs[0]);
    }

    public TextRenderingMode RecommendedRenderingMode(FontId fontId, Pixels fontSize) => TextRenderingMode.Grayscale;

    // ---- Line layout ----

    /// <summary>
    /// Shares fonts across layout, measurement and drawing (Rust's <c>SizedFonts</c>): Core Text rebuilds its glyph
    /// advance cache for every new <c>CTFont</c>. Called under the lock; the cache owns the fonts.
    /// </summary>
    private nint SizedFont(FontId id, float size)
    {
        var key = (id, BitConverter.SingleToUInt32Bits(size));
        if (_sizedFonts.TryGetValue(key, out nint font))
        {
            return font;
        }
        if (_sizedFonts.Count >= MaxSizedFonts)
        {
            foreach (nint old in _sizedFonts.Values)
            {
                CT.CFRelease(old);
            }
            _sizedFonts.Clear();
        }
        font = CT.CTFontCreateCopyWithAttributes(_fonts[(int)id.Value].Font, size, 0, 0);
        _sizedFonts[key] = font;
        return font;
    }

    public LineLayout LayoutLine(ReadOnlySpan<char> text, Pixels fontSize, ReadOnlySpan<FontRun> runs)
    {
        TextDirection paragraph = NativeTextSupport.ParagraphDirection(text);
        if (runs.IsEmpty)
        {
            return new LineLayout { FontSize = fontSize, Length = text.Length, ParagraphDirection = paragraph };
        }
        lock (_lock)
        {
            nint attributed = CT.CFAttributedStringCreateMutable(0, 0);
            nint line = 0;
            // Requested fonts by the end of their run, retained here so a cache reset during layout can't free them.
            var requested = new (int End, nint Font)[runs.Length];
            try
            {
                nint cfText = CT.String(text);
                CT.CFAttributedStringReplaceString(attributed, new CFRange(0, 0), cfText);
                CT.CFRelease(cfText);
                Span<bool> nudged = runs.Length <= 64 ? stackalloc bool[runs.Length] : new bool[runs.Length];
                CoreTextLayout.LigatureBreakingRuns(text, runs, nudged);
                float ascent = 0, descent = 0;
                int offset = 0;
                for (int i = 0; i < runs.Length; i++)
                {
                    int length = Math.Clamp(runs[i].Length, 0, Math.Max(0, text.Length - offset));
                    LoadedFont loaded = _fonts[(int)runs[i].FontId.Value];
                    double unitsPerEm = CT.CTFontGetUnitsPerEm(loaded.Font);
                    double baseScale = unitsPerEm / CT.CTFontGetSize(loaded.Font);
                    float scale = (float)(fontSize.Value / unitsPerEm);
                    ascent = MathF.Max(ascent, (float)(CT.CTFontGetAscent(loaded.Font) * baseScale) * scale);
                    descent = MathF.Max(descent, (float)(CT.CTFontGetDescent(loaded.Font) * baseScale) * scale);
                    float size = nudged[i] ? MathF.BitIncrement(fontSize.Value) : fontSize.Value;
                    nint sized = CT.CFRetain(SizedFont(runs[i].FontId, size));
                    CT.CFAttributedStringSetAttribute(attributed, new CFRange(offset, length), CT.kCTFontAttributeName, sized);
                    offset += length;
                    requested[i] = (offset, sized);
                }
                line = CT.CTLineCreateWithAttributedString(attributed);
                _collector.Reset();
                nint glyphRuns = CT.CTLineGetGlyphRuns(line);
                nint runCount = CT.CFArrayGetCount(glyphRuns);
                for (nint r = 0; r < runCount; r++)
                {
                    AddRun(CT.CFArrayGetValueAtIndex(glyphRuns, r), runs, requested);
                }
                double width = CT.CTLineGetTypographicBounds(line, null, null, null);
                return new LineLayout
                {
                    FontSize = fontSize,
                    Width = new Pixels((float)width),
                    Ascent = new Pixels(ascent),
                    Descent = new Pixels(descent),
                    Runs = _collector.Finish(paragraph),
                    Length = text.Length,
                    ParagraphDirection = paragraph,
                };
            }
            finally
            {
                CT.ReleaseIfNotNull(line);
                CT.CFRelease(attributed);
                foreach ((_, nint font) in requested)
                {
                    CT.ReleaseIfNotNull(font);
                }
            }
        }
    }

    private void AddRun(nint run, ReadOnlySpan<FontRun> runs, (int End, nint Font)[] requested)
    {
        int count = (int)CT.CTRunGetGlyphCount(run);
        if (count <= 0)
        {
            return;
        }
        ushort[] glyphs = new ushort[count];
        CGPoint[] positions = new CGPoint[count];
        nint[] indices = new nint[count];
        fixed (ushort* g = glyphs)
        fixed (CGPoint* p = positions)
        fixed (nint* s = indices)
        {
            var all = new CFRange(0, count);
            CT.CTRunGetGlyphs(run, all, g);
            CT.CTRunGetPositions(run, all, p);
            CT.CTRunGetStringIndices(run, all, s);
        }
        nint attributes = CT.CTRunGetAttributes(run);
        nint font = attributes == 0 ? 0 : CT.CFDictionaryGetValue(attributes, CT.kCTFontAttributeName);
        if (font == 0)
        {
            return;
        }
        // PostScript names don't tell feature and fallback configurations apart: keep the source run's id unless Core
        // Text substituted another font.
        int first = (int)indices.Min();
        int source = 0;
        while (source < requested.Length && requested[source].End <= first)
        {
            source++;
        }
        FontId id = source < requested.Length && CT.CFEqual(requested[source].Font, font)
            ? runs[source].FontId
            : IdForNativeFont(font, CT.FontName(font, CT.kCTFontPostScriptNameKey));
        bool rtl = (CT.CTRunGetStatus(run) & CT.kCTRunStatusRightToLeft) != 0;
        _collector.AddRun(id, rtl, glyphs, positions, indices, _fonts[(int)id.Value].Info);
    }

    // ---- Rasterization ----

    public Bounds<DevicePixels> GlyphRasterBounds(in RenderGlyphParams glyph)
    {
        lock (_lock)
        {
            // Optical sizing changes the outline, so measure the font that's drawn rather than scaling the base font.
            nint font = SizedFont(glyph.FontId, glyph.FontSize.Value);
            ushort id = (ushort)glyph.GlyphId.Value;
            CGRect rect;
            CT.CTFontGetBoundingRectsForGlyphs(font, CT.kCTFontOrientationDefault, &id, &rect, 1);
            return CoreTextLayout.RasterBounds(rect, glyph.ScaleFactor, glyph.SubpixelVariantX);
        }
    }

    public RasterizedTile? RasterizeGlyph(in RenderGlyphParams glyph, Bounds<DevicePixels> rasterBounds)
    {
        int width = rasterBounds.Size.Width.Value, height = rasterBounds.Size.Height.Value;
        if (width <= 0 || height <= 0)
        {
            return null;
        }
        // Rust widens the bitmap by a pixel for subpixel variants; RasterBounds already did.
        int bytesPerPixel = glyph.IsEmoji ? 4 : 1;
        byte[] bytes = new byte[width * height * bytesPerPixel];
        lock (_lock)
        {
            nint font = SizedFont(glyph.FontId, glyph.FontSize.Value);
            nint space = glyph.IsEmoji ? CT.CGColorSpaceCreateDeviceRGB() : CT.CGColorSpaceCreateDeviceGray();
            fixed (byte* data = bytes)
            {
                // SAFETY: the context draws into `bytes`, pinned until the context is released below.
                nint context = CT.CGBitmapContextCreate(data, (nuint)width, (nuint)height, 8, (nuint)(width * bytesPerPixel), space,
                    glyph.IsEmoji ? CT.kCGImageAlphaPremultipliedLast : CT.kCGImageAlphaOnly);
                CT.CGColorSpaceRelease(space);
                if (context == 0)
                {
                    return null;
                }
                try
                {
                    // Map Core Text's baseline into the top-left-based raster bounds.
                    CT.CGContextTranslateCTM(context, -rasterBounds.Origin.X.Value, rasterBounds.Origin.Y.Value + height);
                    CT.CGContextScaleCTM(context, glyph.ScaleFactor, glyph.ScaleFactor);
                    CT.CGContextSetTextDrawingMode(context, CT.kCGTextFill);
                    CT.CGContextSetAllowsAntialiasing(context, true);
                    CT.CGContextSetShouldAntialias(context, true);
                    CT.CGContextSetAllowsFontSubpixelPositioning(context, true);
                    CT.CGContextSetShouldSubpixelPositionFonts(context, true);
                    CT.CGContextSetAllowsFontSubpixelQuantization(context, false);
                    CT.CGContextSetShouldSubpixelQuantizeFonts(context, false);
                    if (glyph.Dilation > 0)
                    {
                        CT.CGContextSetShouldSmoothFonts(context, true);
                        CT.CGContextSetGrayFillColor(context, glyph.Dilation * 0.25, 1);
                    }
                    else
                    {
                        CT.CGContextSetGrayFillColor(context, 0, 1);
                    }
                    ushort id = (ushort)glyph.GlyphId.Value;
                    var position = new CGPoint(
                        (float)glyph.SubpixelVariantX / TextSystem.SubpixelVariantsX / glyph.ScaleFactor,
                        (float)glyph.SubpixelVariantY / TextSystem.SubpixelVariantsY / glyph.ScaleFactor);
                    CT.CTFontDrawGlyphs(font, &id, &position, 1, context);
                }
                finally
                {
                    CT.CGContextRelease(context);
                }
            }
        }
        if (glyph.IsEmoji)
        {
            CoreTextLayout.RgbaToBgra(bytes);
        }
        return new RasterizedTile(rasterBounds.Size, bytes);
    }
}
