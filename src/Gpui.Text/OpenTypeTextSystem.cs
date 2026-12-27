using System.Numerics;
using HarfBuzz;
using HarfBuzz.Collection;
using HarfBuzz.Raster;
using HarfBuzz.Raster.Hinting;
using HarfBuzz.Shaping;
using HarfBuzz.Unicode;
using OT = HarfBuzz;

namespace Gpui.Text;

/// <summary>
/// <see cref="IPlatformTextSystem"/> on top of the pure C# OpenType library: system font
/// discovery, CSS-style matching, OpenType shaping with per-cluster font fallback, and
/// anti-aliased glyph rasterization. Thread-safe.
/// </summary>
public sealed class OpenTypeTextSystem : IPlatformTextSystem
{
    private readonly Lock _lock = new();
    private readonly FontCollection _collection;
    private readonly List<FontFace> _faces = [];
    // A FontId is a face plus the OpenType features it shapes with (Rust's LoadedFont keeps both).
    private readonly List<OT.FontFeature[]> _faceFeatures = [];
    private readonly Dictionary<(FontFace Face, FeatureKey Features), FontId> _ids = [];
    // Every face of a family, for fallback chains (Rust's fallback_chain_for_face lists them all).
    private readonly Dictionary<string, FontDescriptor[]> _familyFaces = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(FontId, int), FontId?> _fallbacks = [];
    // The font's fallback families, tried in order before the collection-wide fallback (Rust's
    // `user_fallback_chain`). Keyed by the primary face, so the last chain requested for it wins.
    private readonly Dictionary<FontId, string[]> _fallbackChains = [];
    private readonly Dictionary<(FontFace, VariationKey), FontFace> _instances = [];
    private readonly Dictionary<(FontId, uint), bool> _colorGlyphs = [];
    private readonly Dictionary<(FontId, char, char), bool> _punctuationLigatures = [];

    // Port-only: the OS's own generic families and fallback order, where the collection's built-in lists don't know the OS
    // (Android's fonts.xml). Null: the collection decides.
    private readonly SystemFontSettings? _system;

    public OpenTypeTextSystem(FontCollection? collection = null)
        : this(collection, null)
    {
    }

    /// <summary>
    /// A text system over <paramref name="collection"/> whose generic families and fallback order come from
    /// <paramref name="system"/> (port-only; Android reads them from <c>/system/etc/fonts.xml</c>).
    /// </summary>
    public OpenTypeTextSystem(FontCollection? collection, SystemFontSettings? system)
    {
        _system = system;
        _collection = collection ?? FontCollection.CreateSystem();
        // Bitmap color glyphs (sbix, CBDT) are PNGs; HarfBuzz.Net decodes no images itself.
        ColorGlyphRasterizer.ImageDecoder ??= PngImageDecoder.Instance;
    }

    /// <summary>Decodes PNG glyph images with GPUI's decoders (premultiplied BGRA, as the rasterizer wants).</summary>
    private sealed class PngImageDecoder : IPaintImageDecoder
    {
        public static readonly PngImageDecoder Instance = new();

        public bool TryDecode(ReadOnlySpan<byte> data, Tag format, out int width, out int height, out byte[] premultipliedBgra)
        {
            (width, height, premultipliedBgra) = (0, 0, []);
            try
            {
                if (Gpui.Imaging.ImageDecoder.TryDecode(data) is not { Frames.Count: > 0 } image)
                {
                    return false;
                }
                Gpui.Imaging.ImageFrame frame = image.Frames[0];
                (width, height, premultipliedBgra) = (frame.Width, frame.Height, frame.Pixels);
                return true;
            }
            catch (Gpui.Imaging.ImageFormatException)
            {
                return false;
            }
        }
    }

    public FontCollection Collection => _collection;

    public void AddFonts(IEnumerable<ReadOnlyMemory<byte>> fonts)
    {
        lock (_lock)
        {
            foreach (ReadOnlyMemory<byte> font in fonts)
            {
                // Port-only: WOFF and WOFF2 fonts are decoded to OpenType first.
                if (WebFontDecoder.IsWebFont(font.Span))
                {
                    if (WebFontDecoder.TryDecode(font.Span, out byte[] sfnt))
                    {
                        _collection.AddFontData(sfnt);
                    }
                    continue;
                }
                _collection.AddFontData(font);
            }
        }
    }

    public IReadOnlyList<string> AllFontNames()
    {
        lock (_lock)
        {
            return [.. _collection.FamilyNames];
        }
    }

    public FontId FontId(Font font)
    {
        lock (_lock)
        {
            string family = font.Family;
            if (family == TextStyle.SystemUiFont)
            {
                family = Generic(HarfBuzz.Collection.GenericFontFamily.SystemUi)
                    ?? Generic(HarfBuzz.Collection.GenericFontFamily.SansSerif)
                    ?? family;
            }
            var query = new FontQuery(family, new OT.FontWeight((ushort)Math.Clamp(font.Weight.Value, 1, 1000)), ToStyle(font.Style), FontStretch.Normal);
            FontFace? face = _collection.MatchFace(query);
            if (face is null && font.Fallbacks is { } fallbacks)
            {
                foreach (string fallback in fallbacks)
                {
                    face = _collection.MatchFace(query with { Family = fallback });
                    if (face is not null)
                    {
                        break;
                    }
                }
            }
            face ??= _collection.MatchFace(query with { Family = Generic(HarfBuzz.Collection.GenericFontFamily.SansSerif) ?? family });
            // Last resort: some family's face closest to the requested weight and style (its first face could be bold).
            face ??= _collection.Descriptors.Count > 0
                ? _collection.MatchFace(query with { Family = _collection.Descriptors[0].FamilyName }) ?? _collection.LoadFace(_collection.Descriptors[0])
                : null;
            if (face is null)
            {
                throw new InvalidOperationException("No fonts are available. Install fonts or call TextSystem.AddFonts.");
            }
            FontId id = IdFor(Instance(face, font), ToFeatures(font.Features));
            RecordFallbackChain(id, font.Fallbacks);
            return id;
        }
    }

    public FontId? FindFontId(Font font)
    {
        lock (_lock)
        {
            string family = font.Family;
            if (family == TextStyle.SystemUiFont)
            {
                family = Generic(HarfBuzz.Collection.GenericFontFamily.SystemUi)
                    ?? Generic(HarfBuzz.Collection.GenericFontFamily.SansSerif)
                    ?? family;
            }
            var query = new FontQuery(family, new OT.FontWeight((ushort)Math.Clamp(font.Weight.Value, 1, 1000)), ToStyle(font.Style), FontStretch.Normal);
            if (_collection.MatchFace(query) is not { } face)
            {
                return null;
            }
            FontId id = IdFor(Instance(face, font), ToFeatures(font.Features));
            if (font.Fallbacks is not null)
            {
                RecordFallbackChain(id, font.Fallbacks);
            }
            return id;
        }
    }

    public FontData? FontData(FontId fontId)
    {
        FontFace face = Face(fontId);
        return new FontData(face.Data, face.FaceIndex);
    }

    public FontId? FallbackFont(FontId baseFont, int codepoint, IReadOnlyList<FontId> excluded)
    {
        lock (_lock)
        {
            FontFace face = _faces[(int)baseFont.Value];
            var faces = new List<FontFace>(excluded.Count + 1) { face };
            foreach (FontId id in excluded)
            {
                faces.Add(_faces[(int)id.Value]);
            }
            // The font's own fallback families first (Rust's user fallback chain), then the collection.
            if (_fallbackChains.TryGetValue(baseFont, out string[]? chain)
                && ChainFace(chain, face, codepoint, faces) is { } candidate)
            {
                return IdFor(candidate, _faceFeatures[(int)baseFont.Value]);
            }
            FontFace? fallback = SystemFallback(face, codepoint, faces) ?? _collection.FindFallback(codepoint, face.Weight, face.Style, faces);
            return fallback is null ? null : IdFor(fallback);
        }
    }

    public string? GenericFontFamily(Gpui.GenericFontFamily family)
    {
        lock (_lock)
        {
            return family switch
            {
                Gpui.GenericFontFamily.Serif => Generic(HarfBuzz.Collection.GenericFontFamily.Serif),
                Gpui.GenericFontFamily.SansSerif => Generic(HarfBuzz.Collection.GenericFontFamily.SansSerif),
                Gpui.GenericFontFamily.Monospace => Generic(HarfBuzz.Collection.GenericFontFamily.Monospace),
                // Rust's platforms map these to their sans-serif default too.
                Gpui.GenericFontFamily.Cursive or Gpui.GenericFontFamily.Fantasy => Generic(HarfBuzz.Collection.GenericFontFamily.SansSerif),
            };
        }
    }

    /// <summary>The installed family for a generic name: the OS settings' first, else the collection's list.</summary>
    private string? Generic(HarfBuzz.Collection.GenericFontFamily family)
    {
        string? configured = _system is null ? null : family switch
        {
            HarfBuzz.Collection.GenericFontFamily.SystemUi => _system.SystemUi ?? _system.SansSerif,
            HarfBuzz.Collection.GenericFontFamily.SansSerif => _system.SansSerif,
            HarfBuzz.Collection.GenericFontFamily.Serif => _system.Serif,
            HarfBuzz.Collection.GenericFontFamily.Monospace => _system.Monospace,
        };
        if (configured is not null && _collection.Match(new FontQuery(configured)) is not null)
        {
            return configured;
        }
        return _collection.ResolveGenericFamily(family);
    }

    /// <summary>The OS's fallback families (in their order) for a codepoint the font's own chain doesn't cover.</summary>
    private FontFace? SystemFallback(FontFace primary, int codepoint, IReadOnlyCollection<FontFace> excluded) =>
        _system is { Fallbacks.Count: > 0 } system ? ChainFace(system.FallbackArray, primary, codepoint, excluded) : null;

    private void RecordFallbackChain(FontId id, IReadOnlyList<string>? fallbacks)
    {
        string[] chain = fallbacks is null ? [] : [.. fallbacks];
        if (_fallbackChains.TryGetValue(id, out string[]? previous) && previous.AsSpan().SequenceEqual(chain))
        {
            return;
        }
        _fallbackChains[id] = chain;
        // Fallbacks already chosen for this font may change.
        foreach ((FontId, int) key in _fallbacks.Keys.Where(key => key.Item1 == id).ToArray())
        {
            _fallbacks.Remove(key);
        }
    }

    /// <summary>
    /// The instance of a variable face for the requested weight; the face itself when it is not variable or has
    /// no wght axis. Only wght is set, as GPUI's cosmic-text system does (<c>coords_of</c>): an italic request
    /// does not move ital or slnt. Port-only: <see cref="Font.OpticalSizing"/> sets opsz to <see cref="Font.OpticalSize"/>,
    /// then <see cref="Font.Variations"/> set any axis (CSS <c>font-variation-settings</c> wins over both), clamped to the
    /// axis range. Instances are cached, so equal requests share a FontId (and atlas tiles).
    /// </summary>
    private FontFace Instance(FontFace face, Font font)
    {
        if (!face.IsVariable)
        {
            return face;
        }
        IReadOnlyList<VariationAxis> axes = face.VariationAxes;
        float[] values = new float[axes.Count];
        bool any = false;
        for (int i = 0; i < axes.Count; i++)
        {
            VariationAxis axis = axes[i];
            float value = float.NaN;
            if (axis.Tag == WghtTag)
            {
                value = font.Weight.Value;
            }
            if (axis.Tag == OpszTag && font.OpticalSizing == FontOpticalSizing.Auto && font.OpticalSize is { } opticalSize)
            {
                value = opticalSize;
            }
            if (font.Variations is { } requested)
            {
                foreach ((string tag, float explicitValue) in requested.Settings)
                {
                    if (OT.Tag.Create(tag) == axis.Tag)
                    {
                        value = explicitValue;
                    }
                }
            }
            values[i] = float.IsNaN(value) ? float.NaN : Math.Clamp(value, axis.Min, axis.Max);
            any |= !float.IsNaN(value);
        }
        if (!any)
        {
            return face;
        }
        var key = new VariationKey(values);
        if (_instances.TryGetValue((face, key), out FontFace? cached))
        {
            return cached;
        }
        var variations = new List<Variation>(axes.Count);
        for (int i = 0; i < axes.Count; i++)
        {
            if (!float.IsNaN(values[i]))
            {
                variations.Add(new Variation(axes[i].Tag, values[i]));
            }
        }
        FontFace instance = face.WithVariations(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(variations));
        _instances[(face, key)] = instance;
        return instance;
    }

    /// <summary>The axis values of an instance (NaN = the axis isn't set), compared by value.</summary>
    private readonly struct VariationKey(float[] values) : IEquatable<VariationKey>
    {
        private readonly float[] _values = values;

        public bool Equals(VariationKey other) => _values.AsSpan().SequenceEqual(other._values);

        public override bool Equals(object? obj) => obj is VariationKey other && Equals(other);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            foreach (float value in _values)
            {
                hash.Add(value);
            }
            return hash.ToHashCode();
        }
    }

    private static readonly Tag WghtTag = Tag.Create('w', 'g', 'h', 't');
    private static readonly Tag OpszTag = Tag.Create('o', 'p', 's', 'z');

    /// <summary>True when the glyph paints in color (COLR, sbix or CBDT); cached per font and glyph.</summary>
    private bool IsColorGlyph(FontId font, Gpui.GlyphId glyph)
    {
        lock (_lock)
        {
            if (_colorGlyphs.TryGetValue((font, glyph.Value), out bool color))
            {
                return color;
            }
            FontFace face = _faces[(int)font.Value];
            color = face.HasColorGlyphs && ColorGlyphRasterizer.HasColorGlyph(face, new OT.GlyphId((ushort)glyph.Value));
            _colorGlyphs[(font, glyph.Value)] = color;
            return color;
        }
    }

    private FontId IdFor(FontFace face, OT.FontFeature[]? features = null)
    {
        features ??= [];
        if (!_ids.TryGetValue((face, new FeatureKey(features)), out FontId id))
        {
            id = new FontId((uint)_faces.Count);
            _faces.Add(face);
            _faceFeatures.Add(features);
            _ids.Add((face, new FeatureKey(features)), id);
        }
        return id;
    }

    private OT.FontFeature[] FeaturesOf(FontId id)
    {
        lock (_lock)
        {
            return _faceFeatures[(int)id.Value];
        }
    }

    private static OT.FontFeature[] ToFeatures(FontFeatures features)
    {
        if (features.Settings.Count == 0)
        {
            return [];
        }
        var result = new OT.FontFeature[features.Settings.Count];
        for (int i = 0; i < result.Length; i++)
        {
            (string tag, uint value) = features.Settings[i];
            result[i] = new OT.FontFeature(OT.Tag.Create(tag), value);
        }
        return result;
    }

    /// <summary>
    /// The first face of the fallback families, in order, that maps <paramref name="codepoint"/>: each family's faces
    /// with <paramref name="primary"/>'s style first, then by distance from its weight (Rust's
    /// <c>fallback_chain_for_face</c>).
    /// </summary>
    private FontFace? TryLoadFace(FontDescriptor descriptor)
    {
        try
        {
            return _collection.LoadFace(descriptor);
        }
        catch (FontFormatException)
        {
            return null;
        }
    }

    private FontFace? ChainFace(string[] chain, FontFace primary, int codepoint, IReadOnlyCollection<FontFace> excluded)
    {
        foreach (string family in chain)
        {
            if (!_familyFaces.TryGetValue(family, out FontDescriptor[]? descriptors))
            {
                descriptors = [.. _collection.Descriptors.Where(d =>
                    string.Equals(d.FamilyName, family, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(d.LegacyFamilyName, family, StringComparison.OrdinalIgnoreCase))];
                _familyFaces[family] = descriptors;
            }
            FontDescriptor[] ordered = [.. descriptors
                .OrderBy(d => d.Style != primary.Style)
                .ThenBy(d => Math.Abs(d.Weight.Value - primary.Weight.Value))];
            foreach (FontDescriptor descriptor in ordered)
            {
                // A file that fails to load (unsupported or damaged) is skipped, as the collection's own fallback does.
                if (TryLoadFace(descriptor) is not { } candidate)
                {
                    continue;
                }
                if (!excluded.Contains(candidate) && candidate.HasGlyph(codepoint))
                {
                    return candidate;
                }
            }
        }
        return null;
    }

    /// <summary>Feature lists compared by value, for <see cref="_ids"/>.</summary>
    private readonly struct FeatureKey(OT.FontFeature[] features) : IEquatable<FeatureKey>
    {
        private readonly OT.FontFeature[] _features = features;

        public bool Equals(FeatureKey other) => _features.AsSpan().SequenceEqual(other._features);

        public override bool Equals(object? obj) => obj is FeatureKey other && Equals(other);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            foreach (OT.FontFeature feature in _features)
            {
                hash.Add(feature);
            }
            return hash.ToHashCode();
        }
    }

    private FontFace Face(FontId id)
    {
        lock (_lock)
        {
            return _faces[(int)id.Value];
        }
    }

    private static OT.FontStyle ToStyle(Gpui.FontStyle style) => style switch
    {
        Gpui.FontStyle.Normal => OT.FontStyle.Normal,
        Gpui.FontStyle.Italic => OT.FontStyle.Italic,
        Gpui.FontStyle.Oblique => OT.FontStyle.Oblique,
    };

    public Gpui.FontMetrics FontMetrics(FontId fontId)
    {
        OT.FontMetrics m = Face(fontId).Metrics;
        GlyphBounds box = m.BoundingBox;
        return new Gpui.FontMetrics((uint)m.UnitsPerEm, m.Ascent, m.Descent, m.LineGap, m.UnderlinePosition, m.UnderlineThickness, m.CapHeight, m.XHeight,
            new Bounds<Pixels>(new Point<Pixels>(box.XMin, box.YMin), new Size<Pixels>(box.XMax - box.XMin, box.YMax - box.YMin)));
    }

    public Bounds<Pixels> TypographicBounds(FontId fontId, Gpui.GlyphId glyphId)
    {
        FontFace face = Face(fontId);
        return face.TryGetGlyphBounds(new OT.GlyphId((ushort)glyphId.Value), out GlyphBounds b)
            ? new Bounds<Pixels>(new Point<Pixels>(b.XMin, b.YMin), new Size<Pixels>(b.XMax - b.XMin, b.YMax - b.YMin))
            : default;
    }

    public Size<Pixels> Advance(FontId fontId, Gpui.GlyphId glyphId) =>
        new(Face(fontId).GetAdvanceWidth(new OT.GlyphId((ushort)glyphId.Value)), 0);

    public Gpui.GlyphId? GlyphForChar(FontId fontId, int codepoint)
    {
        OT.GlyphId glyph = Face(fontId).GetGlyphIndex(codepoint);
        return glyph.IsNotDef ? null : new Gpui.GlyphId(glyph.Value);
    }

    /// <summary>
    /// GPUI's render_glyph_image builds its swash scaler with <c>.hint(true)</c> at font size × scale factor; the
    /// hinting instance does not depend on the subpixel offset, which is applied to the hinted outline.
    /// </summary>
    private const GlyphHinting Hinting = GlyphHinting.Smooth;

    /// <summary>swash's <c>Render</c> foreground (<c>[128, 128, 128, 255]</c>), which color-glyph layers in the text color get.</summary>
    private static readonly OT.Color EmojiForeground = OT.Color.FromRgba(128, 128, 128, 255);

    // As GPUI's render_glyph_image: the variant fraction is divided by the scale factor.
    private static Vector2 SubpixelOffset(in RenderGlyphParams glyph) =>
        new((float)glyph.SubpixelVariantX / TextSystem.SubpixelVariantsX / glyph.ScaleFactor,
            (float)glyph.SubpixelVariantY / TextSystem.SubpixelVariantsY / glyph.ScaleFactor);

    public Bounds<DevicePixels> GlyphRasterBounds(in RenderGlyphParams glyph)
    {
        FontFace face = Face(glyph.FontId);
        if (glyph.IsEmoji)
        {
            // Emoji go through swash's Source::ColorOutline with hint(true): COLRv0 layers are hinted and placed as swash does.
            RasterBounds c = ColorGlyphRasterizer.Shared.GetRasterBounds(face, new OT.GlyphId((ushort)glyph.GlyphId.Value), glyph.FontSize.Value * glyph.ScaleFactor,
                Vector2.Zero, Hinting, face.Variations);
            return new Bounds<DevicePixels>(new Point<DevicePixels>(c.X, c.Y), new Size<DevicePixels>(c.Width, c.Height));
        }
        RasterBounds b = GlyphRasterizer.Shared.GetRasterBounds(face, new OT.GlyphId((ushort)glyph.GlyphId.Value), glyph.FontSize.Value * glyph.ScaleFactor, SubpixelOffset(glyph), Hinting);
        return new Bounds<DevicePixels>(new Point<DevicePixels>(b.X, b.Y), new Size<DevicePixels>(b.Width, b.Height));
    }

    public RasterizedTile? RasterizeGlyph(in RenderGlyphParams glyph, Bounds<DevicePixels> rasterBounds)
    {
        int width = rasterBounds.Size.Width.Value;
        int height = rasterBounds.Size.Height.Value;
        if (width <= 0 || height <= 0)
        {
            return null;
        }
        FontFace face = Face(glyph.FontId);
        var bounds = new RasterBounds(rasterBounds.Origin.X.Value, rasterBounds.Origin.Y.Value, width, height);
        if (glyph.IsEmoji)
        {
            // Premultiplied BGRA for the polychrome atlas. Layers in the text color use swash's Render default
            // foreground, opaque gray 128 (GPUI never sets one): atlas tiles are shared by every color the glyph is
            // painted in.
            byte[] bgra = new byte[width * height * 4];
            return ColorGlyphRasterizer.Shared.Rasterize(face, new OT.GlyphId((ushort)glyph.GlyphId.Value), glyph.FontSize.Value * glyph.ScaleFactor, Vector2.Zero,
                Hinting, bounds, bgra, width * 4, 0, EmojiForeground, face.Variations)
                ? new RasterizedTile(rasterBounds.Size, bgra)
                : null;
        }
        if (glyph.SubpixelRendering)
        {
            return RasterizeSubpixel(face, glyph, bounds, rasterBounds.Size);
        }
        byte[] bytes = new byte[width * height];
        if (!GlyphRasterizer.Shared.Rasterize(face, new OT.GlyphId((ushort)glyph.GlyphId.Value), glyph.FontSize.Value * glyph.ScaleFactor, SubpixelOffset(glyph), Hinting, bounds, bytes, width))
        {
            return null;
        }
        return new RasterizedTile(rasterBounds.Size, bytes);
    }

    /// <summary>
    /// How far each color channel's coverage is shifted for subpixel text, in pixels: zeno's
    /// <c>Format::subpixel_bgra()</c> (+0.3, 0, −0.3) after GPUI swaps it to BGRA, so red samples the glyph 0.3 px
    /// to its left and blue 0.3 px to its right, as on a horizontal RGB panel.
    /// </summary>
    internal const float SubpixelChannelOffset = 0.3f;

    /// <summary>
    /// Rasterizes the subpixel (LCD) mask the way GPUI's Linux text system does (swash's subpixel format over zeno):
    /// the outline is rendered three times, shifted right by 0.3 px for red, unshifted for green and shifted left by
    /// 0.3 px for blue, into the grayscale glyph's bounds. Pixels are B, G, R and an unused 0 byte, as Rust uploads them.
    /// </summary>
    private static RasterizedTile? RasterizeSubpixel(FontFace face, in RenderGlyphParams glyph, RasterBounds bounds, Size<DevicePixels> size)
    {
        int width = bounds.Width, height = bounds.Height, count = width * height;
        var id = new OT.GlyphId((ushort)glyph.GlyphId.Value);
        float pixelSize = glyph.FontSize.Value * glyph.ScaleFactor;
        Vector2 offset = SubpixelOffset(glyph);
        byte[] channels = System.Buffers.ArrayPool<byte>.Shared.Rent(count * 3);
        try
        {
            Span<byte> red = channels.AsSpan(0, count), green = channels.AsSpan(count, count), blue = channels.AsSpan(count * 2, count);
            GlyphRasterizer rasterizer = GlyphRasterizer.Shared;
            if (!rasterizer.Rasterize(face, id, pixelSize, offset + new Vector2(SubpixelChannelOffset, 0), Hinting, bounds, red, width)
                || !rasterizer.Rasterize(face, id, pixelSize, offset, Hinting, bounds, green, width)
                || !rasterizer.Rasterize(face, id, pixelSize, offset - new Vector2(SubpixelChannelOffset, 0), Hinting, bounds, blue, width))
            {
                return null;
            }
            byte[] bgra = new byte[count * 4];
            for (int i = 0; i < count; i++)
            {
                bgra[i * 4] = blue[i];
                bgra[(i * 4) + 1] = green[i];
                bgra[(i * 4) + 2] = red[i];
            }
            return new RasterizedTile(size, bgra);
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(channels);
        }
    }

    private SystemTextRenderingMode _systemRenderingMode = SystemTextRenderingMode.Subpixel;

    /// <summary>The desktop's antialiasing, subpixel until the platform reads it (Rust's <c>recommended_rendering_mode</c>).</summary>
    public TextRenderingMode RecommendedRenderingMode(FontId fontId, Pixels fontSize) => _systemRenderingMode switch
    {
        SystemTextRenderingMode.Subpixel => TextRenderingMode.Subpixel,
        SystemTextRenderingMode.Grayscale => TextRenderingMode.Grayscale,
    };

    public bool SetSystemRenderingMode(SystemTextRenderingMode mode)
    {
        bool changed = _systemRenderingMode != mode;
        _systemRenderingMode = mode;
        return changed;
    }

    /// <summary>
    /// Shapes one line: the text is itemized into runs of one font, script and bidi level
    /// (<see cref="TextItemizer"/>: UAX #9 levels with the paragraph direction taken from the
    /// first strong character, UAX #24 scripts), each run is shaped with HarfBuzz in its
    /// direction, glyphs the font lacks are re-shaped cluster by cluster with a fallback face,
    /// and the runs are laid out left to right in visual order (rule L2).
    /// </summary>
    public LineLayout LayoutLine(ReadOnlySpan<char> text, Pixels fontSize, ReadOnlySpan<FontRun> runs)
    {
        if (runs.IsEmpty)
        {
            return LineLayout.Empty(fontSize);
        }
        float ascent = 0;
        float descent = 0;
        var itemized = new List<Segment>(runs.Length + 2);
        byte paragraphLevel = Itemize(text, runs, itemized);
        var segments = new List<Segment>(itemized.Count + 8);
        SplitWords(text, itemized, segments, fontSize);

        // Shape every segment in logical order into pieces (one per font) in visual order within the segment.
        var pieces = new List<Piece>(segments.Count);
        var glyphs = new List<PendingGlyph>(text.Length);
        for (int i = 0; i < segments.Count; i++)
        {
            FontFace face = Face(segments[i].Font);
            UpdateExtents(face, fontSize.Value, ref ascent, ref descent);
            ShapeSegment(text, i, segments[i], face, fontSize, glyphs, pieces, ref ascent, ref descent);
        }

        // Rule L2 over segments, then lay out pieces left to right.
        Span<byte> levels = segments.Count <= 128 ? stackalloc byte[segments.Count] : new byte[segments.Count];
        Span<int> order = segments.Count <= 128 ? stackalloc int[segments.Count] : new int[segments.Count];
        for (int i = 0; i < segments.Count; i++)
        {
            levels[i] = segments[i].Level;
        }
        BidiParagraph.ReorderVisual(levels, order);

        var shapedRuns = new List<ShapedRun>(pieces.Count);
        var runGlyphs = new List<Gpui.ShapedGlyph>(glyphs.Count);
        FontId currentFont = default;
        byte currentLevel = 0;
        float x = 0;
        foreach (int s in order)
        {
            foreach (Piece piece in pieces)
            {
                if (piece.Segment != s)
                {
                    continue;
                }
                byte level = segments[s].Level;
                if (runGlyphs.Count > 0 && (piece.Font != currentFont || level != currentLevel))
                {
                    shapedRuns.Add(new ShapedRun(currentFont, [.. runGlyphs], DirectionOf(currentLevel), currentLevel));
                    runGlyphs.Clear();
                }
                currentFont = piece.Font;
                currentLevel = level;
                bool colorFont = Face(piece.Font).HasColorGlyphs;
                for (int g = piece.Start; g < piece.End; g++)
                {
                    PendingGlyph p = glyphs[g];
                    runGlyphs.Add(new Gpui.ShapedGlyph(p.Id, new Point<Pixels>(x + p.XOffset, -p.YOffset), p.Index, colorFont && IsColorGlyph(piece.Font, p.Id)));
                    x += p.XAdvance;
                }
            }
        }
        if (runGlyphs.Count > 0)
        {
            shapedRuns.Add(new ShapedRun(currentFont, [.. runGlyphs], DirectionOf(currentLevel), currentLevel));
        }
        return new LineLayout
        {
            FontSize = fontSize,
            Width = x,
            Ascent = ascent,
            Descent = descent,
            Runs = [.. shapedRuns],
            Length = text.Length,
            ParagraphDirection = DirectionOf(paragraphLevel),
        };
    }

    private static TextDirection DirectionOf(byte level) => (level & 1) != 0 ? TextDirection.RightToLeft : TextDirection.LeftToRight;

    /// <summary>A logical range of one font, script and bidi level.</summary>
    private readonly record struct Segment(int Start, int End, FontId Font, OT.Script Script, byte Level);

    /// <summary>Glyphs [Start, End) of the pending list, of one font, belonging to one segment.</summary>
    private readonly record struct Piece(int Segment, FontId Font, int Start, int End);

    private readonly record struct PendingGlyph(Gpui.GlyphId Id, float XOffset, float YOffset, float XAdvance, int Index);

    /// <summary>Intersects the font runs with the itemizer's script and bidi runs; returns the paragraph level.</summary>
    private static byte Itemize(ReadOnlySpan<char> text, ReadOnlySpan<FontRun> runs, List<Segment> segments)
    {
        ReadOnlySpan<TextItem> items = TextItemizer.Shared.Itemize(text);
        byte paragraphLevel = TextItemizer.Shared.ParagraphLevel;
        int item = 0;
        int offset = 0;
        foreach (FontRun run in runs)
        {
            int runEnd = Math.Min(text.Length, offset + run.Length);
            int start = offset;
            while (start < runEnd)
            {
                while (item < items.Length && items[item].End <= start)
                {
                    item++;
                }
                if (item >= items.Length)
                {
                    segments.Add(new Segment(start, runEnd, run.FontId, OT.Script.Invalid, 0));
                    break;
                }
                int end = Math.Min(runEnd, items[item].End);
                segments.Add(new Segment(start, end, run.FontId, items[item].Script, items[item].BidiLevel));
                start = end;
            }
            offset = runEnd;
        }
        if (segments.Count == 0 && runs.Length > 0)
        {
            segments.Add(new Segment(0, 0, runs[0].FontId, OT.Script.Invalid, 0));
        }
        return paragraphLevel;
    }

    /// <summary>
    /// Splits segments into the words cosmic-text (GPUI's Linux text system) shapes one at a time, so
    /// nothing kerns or ligates across them (<c>ShapeSpan::build</c>): within each run of one bidi level,
    /// a word ends at each UAX #14 break opportunity, and each whitespace character before a break is a
    /// word of its own. A break between two ASCII punctuation characters that the font ligates or
    /// substitutes when shaped on their own (coding ligatures such as "->") is skipped.
    /// </summary>
    private void SplitWords(ReadOnlySpan<char> text, List<Segment> segments, List<Segment> words, Pixels fontSize)
    {
        int first = 0;
        while (first < segments.Count)
        {
            // A bidi run: segments of one level (cosmic-text's spans).
            int last = first;
            while (last + 1 < segments.Count && segments[last + 1].Level == segments[first].Level)
            {
                last++;
            }
            int spanStart = segments[first].Start;
            int spanEnd = segments[last].End;
            ReadOnlySpan<char> span = text[spanStart..spanEnd];
            int segment = first;
            int startWord = 0;
            LineBreaks.Enumerator breaks = LineBreaks.Opportunities(span);
            while (breaks.MoveNext())
            {
                int endBreak = breaks.Current;
                if (endBreak > 0 && endBreak < span.Length && SplitsPunctuationLigature(span[endBreak - 1], span[endBreak], FontAt(segments, spanStart + endBreak), fontSize))
                {
                    continue;
                }
                int startBreak = endBreak;
                while (startBreak > startWord && char.IsWhiteSpace(span[startBreak - 1]))
                {
                    startBreak--;
                }
                AddWord(segments, ref segment, spanStart + startWord, spanStart + startBreak, words);
                for (int i = startBreak; i < endBreak; i++)
                {
                    AddWord(segments, ref segment, spanStart + i, spanStart + i + 1, words);
                }
                startWord = endBreak;
            }
            AddWord(segments, ref segment, spanStart + startWord, spanEnd, words);
            first = last + 1;
        }
        if (words.Count == 0 && segments.Count > 0)
        {
            words.Add(segments[0]);
        }

        static FontId FontAt(List<Segment> segments, int index)
        {
            foreach (Segment s in segments)
            {
                if (index >= s.Start && index < s.End)
                {
                    return s.Font;
                }
            }
            return segments[^1].Font;
        }
    }

    /// <summary>Adds [start, end) as words, split where it crosses segments (cosmic-text splits words by attributes).</summary>
    private static void AddWord(List<Segment> segments, ref int segment, int start, int end, List<Segment> words)
    {
        while (start < end)
        {
            while (segments[segment].End <= start)
            {
                segment++;
            }
            Segment s = segments[segment];
            int wordEnd = Math.Min(end, s.End);
            words.Add(s with { Start = start, End = wordEnd });
            start = wordEnd;
        }
    }

    /// <summary>
    /// Whether a break between <paramref name="before"/> and <paramref name="after"/> would split a
    /// ligature or contextual alternate: cosmic-text shapes the two ASCII punctuation characters alone
    /// and keeps them together if that makes fewer glyphs or glyphs other than their cmap glyphs.
    /// </summary>
    private bool SplitsPunctuationLigature(char before, char after, FontId font, Pixels fontSize)
    {
        static bool IsAsciiPunctuation(char c) => c is > ' ' and < '\x7F' && !char.IsAsciiLetterOrDigit(c);
        if (IsAsciiPunctuation(before) && IsAsciiPunctuation(after))
        {
            // Substitutions don't depend on the size: probe each pair once per font.
            lock (_lock)
            {
                if (_punctuationLigatures.TryGetValue((font, before, after), out bool known))
                {
                    return known;
                }
            }
            bool result = ProbePunctuationLigature(before, after, font, fontSize);
            lock (_lock)
            {
                _punctuationLigatures[(font, before, after)] = result;
            }
            return result;
        }
        return false;
    }

    private bool ProbePunctuationLigature(char before, char after, FontId font, Pixels fontSize)
    {
        FontFace face = Face(font);
        ReadOnlySpan<char> pair = [before, after];
        ReadOnlySpan<OT.Shaping.ShapedGlyph> shaped = TextShaper.Shared.Shape(pair, 0, 2, face, fontSize.Value, OT.Direction.LeftToRight,
            OT.Script.Common, OT.Language.Invalid, FeaturesOf(font));
        if (shaped.Length < 2)
        {
            return true;
        }
        return shaped.Length == 2 && (shaped[0].Glyph != face.GetGlyphIndex(before) || shaped[1].Glyph != face.GetGlyphIndex(after));
    }

    private void ShapeSegment(ReadOnlySpan<char> text, int index, Segment segment, FontFace face, Pixels fontSize, List<PendingGlyph> glyphs,
        List<Piece> pieces, ref float ascent, ref float descent)
    {
        OT.Direction direction = (segment.Level & 1) != 0 ? OT.Direction.RightToLeft : OT.Direction.LeftToRight;
        // The rest of the line is the pre/post context, so joining continues across font and
        // script changes. Clusters come back relative to the segment start. Copy: the shaper's
        // span is reused by the fallback shaping below.
        // Lines are shaped word by word, so this runs per word: rent the copy rather than allocate it.
        ReadOnlySpan<OT.Shaping.ShapedGlyph> shaped = TextShaper.Shared.Shape(text, segment.Start, segment.End - segment.Start, face, fontSize.Value,
            direction, segment.Script, OT.Language.Invalid, FeaturesOf(segment.Font));
        OT.Shaping.ShapedGlyph[] rented = System.Buffers.ArrayPool<OT.Shaping.ShapedGlyph>.Shared.Rent(Math.Max(shaped.Length, 1));
        try
        {
            ShapeSegmentGlyphs(text, index, segment, rented.AsSpan(0, shaped.Length), shaped, direction, fontSize, glyphs, pieces, ref ascent, ref descent);
        }
        finally
        {
            System.Buffers.ArrayPool<OT.Shaping.ShapedGlyph>.Shared.Return(rented);
        }
    }

    private void ShapeSegmentGlyphs(ReadOnlySpan<char> text, int index, Segment segment, Span<OT.Shaping.ShapedGlyph> primary,
        ReadOnlySpan<OT.Shaping.ShapedGlyph> shaped, OT.Direction direction, Pixels fontSize, List<PendingGlyph> glyphs, List<Piece> pieces,
        ref float ascent, ref float descent)
    {
        for (int i = 0; i < primary.Length; i++)
        {
            primary[i] = shaped[i] with { Cluster = shaped[i].Cluster - segment.Start };
        }
        // cosmic-text replaces whole clusters: a glyph the font has (a base) in a cluster with a missing one (its mark)
        // goes to the fallback with it, so the base isn't drawn twice or from another face than its mark.
        int segmentLength = segment.End - segment.Start;
        bool[]? missingClusters = null;
        foreach (OT.Shaping.ShapedGlyph g in primary)
        {
            if (g.IsMissing && (uint)g.Cluster < (uint)segmentLength)
            {
                (missingClusters ??= new bool[segmentLength])[g.Cluster] = true;
            }
        }
        int pieceStart = glyphs.Count;
        FontId pieceFont = segment.Font;
        for (int i = 0; i < primary.Length; i++)
        {
            OT.Shaping.ShapedGlyph g = primary[i];
            bool inMissingCluster = g.IsMissing || (missingClusters is not null && (uint)g.Cluster < (uint)segmentLength && missingClusters[g.Cluster]);
            if (inMissingCluster && TryFallback(text, segment, primary, i, direction, fontSize, glyphs, pieces, index, ref pieceStart, ref pieceFont,
                ref ascent, ref descent, out int consumed))
            {
                i += consumed - 1;
                continue;
            }
            if (pieceFont != segment.Font)
            {
                ClosePiece(pieces, index, pieceFont, ref pieceStart, glyphs.Count);
                pieceFont = segment.Font;
            }
            glyphs.Add(new PendingGlyph(new Gpui.GlyphId(g.Glyph.Value), g.XOffset, g.YOffset, g.XAdvance, segment.Start + g.Cluster));
        }
        ClosePiece(pieces, index, pieceFont, ref pieceStart, glyphs.Count);
    }

    private static void ClosePiece(List<Piece> pieces, int segment, FontId font, ref int start, int end)
    {
        if (end > start)
        {
            pieces.Add(new Piece(segment, font, start, end));
        }
        start = end;
    }

    private static void UpdateExtents(FontFace face, float fontSize, ref float ascent, ref float descent)
    {
        OT.FontMetrics m = face.Metrics;
        ascent = MathF.Max(ascent, fontSize * m.Ascent / m.UnitsPerEm);
        descent = MathF.Max(descent, fontSize * -m.Descent / m.UnitsPerEm);
    }

    /// <summary>
    /// Re-shapes a run of missing glyphs with a fallback face. The clusters of consecutive
    /// missing glyphs form one logical range (clusters are monotone in either direction), which
    /// is shaped in the segment's direction and put in place of the missing glyphs.
    /// </summary>
    private bool TryFallback(ReadOnlySpan<char> text, Segment segment, ReadOnlySpan<OT.Shaping.ShapedGlyph> primary, int index, OT.Direction direction, Pixels fontSize,
        List<PendingGlyph> glyphs, List<Piece> pieces, int segmentIndex, ref int pieceStart, ref FontId pieceFont, ref float ascent, ref float descent,
        out int consumed)
    {
        consumed = 0;
        int last = index;
        // The run may start at a glyph the font has, sharing its cluster with the missing glyphs after it.
        while (last + 1 < primary.Length && (primary[last + 1].IsMissing || primary[last + 1].Cluster == primary[index].Cluster))
        {
            last++;
        }
        int clusterStart = int.MaxValue, clusterMax = -1;
        for (int i = index; i <= last; i++)
        {
            clusterStart = Math.Min(clusterStart, primary[i].Cluster);
            clusterMax = Math.Max(clusterMax, primary[i].Cluster);
        }
        // Glyphs the primary font has for the same clusters (such as the joiners of an emoji ZWJ
        // sequence, which form one grapheme cluster) are replaced along with the missing ones.
        while (last + 1 < primary.Length && primary[last + 1].Cluster >= clusterStart && primary[last + 1].Cluster <= clusterMax)
        {
            last++;
            if (primary[last].IsMissing)
            {
                continue;
            }
            while (last + 1 < primary.Length && primary[last + 1].IsMissing)
            {
                last++;
                clusterStart = Math.Min(clusterStart, primary[last].Cluster);
                clusterMax = Math.Max(clusterMax, primary[last].Cluster);
            }
        }
        int clusterEnd = segment.End - segment.Start;
        foreach (OT.Shaping.ShapedGlyph g in primary)
        {
            if (g.Cluster > clusterMax && g.Cluster < clusterEnd)
            {
                clusterEnd = g.Cluster;
            }
        }
        int runStart = segment.Start + clusterStart;
        ReadOnlySpan<char> run = text.Slice(runStart, clusterEnd - clusterStart);
        if (run.IsEmpty || char.IsWhiteSpace(run[0]))
        {
            return false;
        }
        // The fallback is chosen for the run's visually first cluster: its logical start in left-to-right runs, its
        // logical end (the cluster of the glyph at index) in right-to-left ones.
        int lookup = direction == OT.Direction.LeftToRight ? 0 : Math.Clamp(primary[index].Cluster - clusterStart, 0, run.Length - 1);
        ReadOnlySpan<char> lookupRun = run[lookup..];
        bool emoji = IsEmojiPresentation(lookupRun, 0);
        // Look the fallback up for the first character the font lacks (a base it has may precede its missing mark);
        // emoji sequences go by their first code point.
        int codepoint = emoji
            ? char.IsHighSurrogate(lookupRun[0]) && lookupRun.Length > 1 ? char.ConvertToUtf32(lookupRun[0], lookupRun[1]) : lookupRun[0]
            : FirstUncovered(lookupRun, Face(segment.Font));
        FontId? fallback = Fallback(segment.Font, codepoint, emoji);
        if (fallback is not { } fallbackId)
        {
            return false;
        }
        FontFace face = Face(fallbackId);
        consumed = last - index + 1;
        if (direction == OT.Direction.LeftToRight)
        {
            // Keep only the leading clusters the fallback face covers (marks, joiners and variation
            // selectors stay with their base); the rest gets a fallback of its own.
            int covered = CoveredPrefix(run, face, emoji, 0, segment.Font, fallbackId);
            if (covered > 0 && covered < run.Length)
            {
                run = run[..covered];
                consumed = 0;
                while (index + consumed <= last && primary[index + consumed].Cluster < clusterStart + covered)
                {
                    consumed++;
                }
            }
        }
        else
        {
            // Visual order runs from the logical end: keep the longest logical suffix, from a cluster boundary, that the
            // fallback face covers (cosmic-text splits per cluster in both directions); the rest is visited next.
            int keep = -1;
            for (int k = index; k <= last; k++)
            {
                int start = primary[k].Cluster - clusterStart;
                if (start < 0 || start >= run.Length || (k > index && primary[k].Cluster == primary[k - 1].Cluster))
                {
                    continue;
                }
                if (CoveredPrefix(run[start..], face, emoji, lookup - start, segment.Font, fallbackId) < run.Length - start)
                {
                    break;
                }
                keep = start;
            }
            if (keep > 0)
            {
                run = run[keep..];
                runStart += keep;
                consumed = 0;
                while (index + consumed <= last && primary[index + consumed].Cluster >= clusterStart + keep)
                {
                    consumed++;
                }
            }
        }
        if (consumed == 0)
        {
            return false;
        }
        // Like Rust's text systems, the line's ascent and descent come from the requested fonts only:
        // a fallback face with taller metrics (Noto Sans CJK) doesn't push the baseline down.
        if (pieceFont != fallbackId)
        {
            ClosePiece(pieces, segmentIndex, pieceFont, ref pieceStart, glyphs.Count);
            pieceFont = fallbackId;
        }
        foreach (OT.Shaping.ShapedGlyph g in TextShaper.Shared.Shape(text, runStart, run.Length, face, fontSize.Value, direction, segment.Script,
            OT.Language.Invalid, FeaturesOf(fallbackId)))
        {
            glyphs.Add(new PendingGlyph(new Gpui.GlyphId(g.Glyph.Value), g.XOffset, g.YOffset, g.XAdvance, g.Cluster));
        }
        return true;
    }

    /// <summary>The first code point of <paramref name="run"/> that <paramref name="face"/> doesn't map, else the first one.</summary>
    private static int FirstUncovered(ReadOnlySpan<char> run, FontFace face)
    {
        int first = char.IsHighSurrogate(run[0]) && run.Length > 1 ? char.ConvertToUtf32(run[0], run[1]) : run[0];
        for (int i = 0; i < run.Length;)
        {
            int cp = char.IsHighSurrogate(run[i]) && i + 1 < run.Length ? char.ConvertToUtf32(run[i], run[i + 1]) : run[i];
            if (face.GetGlyphIndex(cp).IsNotDef)
            {
                return cp;
            }
            i += cp > 0xFFFF ? 2 : 1;
        }
        return first;
    }

    /// <summary>
    /// The length of the prefix of <paramref name="run"/> whose base characters <paramref name="face"/> maps (and, for
    /// emoji, presents in color). As cosmic-text tries the fallbacks in order for every cluster, a base character that an
    /// earlier fallback than <paramref name="chosen"/> maps ends the prefix, except the one at <paramref name="exempt"/>
    /// (the character <paramref name="chosen"/> was looked up for).
    /// </summary>
    private int CoveredPrefix(ReadOnlySpan<char> run, FontFace face, bool emoji, int exempt, FontId primary, FontId chosen)
    {
        int i = 0;
        while (i < run.Length)
        {
            int cp = char.IsHighSurrogate(run[i]) && i + 1 < run.Length ? char.ConvertToUtf32(run[i], run[i + 1]) : run[i];
            int width = cp > 0xFFFF ? 2 : 1;
            System.Globalization.UnicodeCategory category = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(cp);
            bool attached = i > 0 && (category is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.EnclosingMark
                or System.Globalization.UnicodeCategory.SpacingCombiningMark or System.Globalization.UnicodeCategory.Format
                || cp is (>= 0xFE00 and <= 0xFE0F) or (>= 0x1F3FB and <= 0x1F3FF) or (>= 0xE0020 and <= 0xE007F));
            if (!attached && (!face.HasGlyph(cp) || (i > 0 && emoji != IsEmojiPresentation(run, i))))
            {
                return i;
            }
            if (!attached && !emoji && i != exempt && Fallback(primary, cp, emoji: false) is { } preferred && preferred != chosen)
            {
                return i;
            }
            i += width;
        }
        return i;
    }

    /// <summary>
    /// True when the character at <paramref name="i"/> is presented as an emoji: followed by
    /// VS16, or Emoji_Presentation (the pictograph blocks and the BMP emoji that default to it).
    /// </summary>
    internal static bool IsEmojiPresentation(ReadOnlySpan<char> text, int i)
    {
        int cp = char.IsHighSurrogate(text[i]) && i + 1 < text.Length ? char.ConvertToUtf32(text[i], text[i + 1]) : text[i];
        int next = i + (cp > 0xFFFF ? 2 : 1);
        if (next < text.Length && text[next] == '\uFE0F')
        {
            return true;
        }
        if (next < text.Length && text[next] == '\uFE0E')
        {
            return false;
        }
        return cp switch
        {
            >= 0x1F300 and <= 0x1F5FF => true, // Misc symbols and pictographs
            >= 0x1F600 and <= 0x1F64F => true, // Emoticons
            >= 0x1F680 and <= 0x1F6FF => true, // Transport and map
            >= 0x1F900 and <= 0x1FAFF => true, // Supplemental symbols and pictographs, extended-A
            >= 0x1F1E6 and <= 0x1F1FF => true, // Regional indicators
            0x1F004 or 0x1F0CF or 0x1F18E or (>= 0x1F191 and <= 0x1F19A) or 0x1F201 or 0x1F21A or 0x1F22F or (>= 0x1F232 and <= 0x1F236)
                or (>= 0x1F238 and <= 0x1F23A) or 0x1F250 or 0x1F251 => true,
            0x231A or 0x231B or (>= 0x23E9 and <= 0x23EC) or 0x23F0 or 0x23F3 or 0x25FD or 0x25FE or 0x2614 or 0x2615 or (>= 0x2648 and <= 0x2653)
                or 0x267F or 0x2693 or 0x26A1 or 0x26AA or 0x26AB or 0x26BD or 0x26BE or 0x26C4 or 0x26C5 or 0x26CE or 0x26D4 or 0x26EA or 0x26F2
                or 0x26F3 or 0x26F5 or 0x26FA or 0x26FD or 0x2705 or 0x270A or 0x270B or 0x2728 or 0x274C or 0x274E or (>= 0x2753 and <= 0x2755)
                or 0x2757 or (>= 0x2795 and <= 0x2797) or 0x27B0 or 0x27BF or 0x2B1B or 0x2B1C or 0x2B50 or 0x2B55 => true,
            _ => false,
        };
    }

    private FontId? Fallback(FontId primary, int codepoint, bool emoji)
    {
        lock (_lock)
        {
            int key = emoji ? -codepoint - 1 : codepoint;
            if (_fallbacks.TryGetValue((primary, key), out FontId? cached))
            {
                return cached;
            }
            FontFace face = _faces[(int)primary.Value];
            FontFace? fallback = emoji ? ColorEmojiFace(codepoint) : null;
            // The font's own fallback families first (they shape with the font's features, as Rust's
            // load_family(fallback, features) does); then the collection, with none.
            OT.FontFeature[] features = [];
            if (fallback is null && _fallbackChains.TryGetValue(primary, out string[]? chain)
                && ChainFace(chain, face, codepoint, [face]) is { } candidate)
            {
                fallback = candidate;
                features = _faceFeatures[(int)primary.Value];
            }
            fallback ??= SystemFallback(face, codepoint, [face]);
            fallback ??= _collection.FindFallback(codepoint, face.Weight, face.Style, [face]);
            FontId? id = fallback is null ? null : IdFor(fallback, features);
            _fallbacks[(primary, key)] = id;
            return id;
        }
    }

    /// <summary>A color font of the collection (by family name: "… Emoji") that maps <paramref name="codepoint"/>.</summary>
    private FontFace? ColorEmojiFace(int codepoint)
    {
        foreach (FontDescriptor descriptor in _collection.Descriptors)
        {
            if (!descriptor.FamilyName.Contains("Emoji", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            FontFace? face = _collection.LoadFace(descriptor);
            if (face is { HasColorGlyphs: true } && face.HasGlyph(codepoint))
            {
                return face;
            }
        }
        return null;
    }
}
