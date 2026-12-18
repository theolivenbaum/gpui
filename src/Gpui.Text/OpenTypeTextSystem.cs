using System.Numerics;
using Gpui.Text.OpenType;
using Gpui.Text.OpenType.Collection;
using Gpui.Text.OpenType.Raster;
using Gpui.Text.OpenType.Shaping;
using OT = Gpui.Text.OpenType;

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
    private readonly Dictionary<FontFace, FontId> _ids = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(FontId, int), FontId?> _fallbacks = [];

    public OpenTypeTextSystem(FontCollection? collection = null) => _collection = collection ?? FontCollection.CreateSystem();

    public FontCollection Collection => _collection;

    public void AddFonts(IEnumerable<ReadOnlyMemory<byte>> fonts)
    {
        lock (_lock)
        {
            foreach (ReadOnlyMemory<byte> font in fonts)
            {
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
                family = _collection.ResolveGenericFamily(GenericFontFamily.SystemUi)
                    ?? _collection.ResolveGenericFamily(GenericFontFamily.SansSerif)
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
            face ??= _collection.MatchFace(query with { Family = _collection.ResolveGenericFamily(GenericFontFamily.SansSerif) ?? family });
            face ??= _collection.Descriptors.Count > 0 ? _collection.LoadFace(_collection.Descriptors[0]) : null;
            if (face is null)
            {
                throw new InvalidOperationException("No fonts are available. Install fonts or call TextSystem.AddFonts.");
            }
            return IdFor(face);
        }
    }

    private FontId IdFor(FontFace face)
    {
        if (!_ids.TryGetValue(face, out FontId id))
        {
            id = new FontId((uint)_faces.Count);
            _faces.Add(face);
            _ids.Add(face, id);
        }
        return id;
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

    private static Vector2 SubpixelOffset(in RenderGlyphParams glyph) =>
        new((float)glyph.SubpixelVariantX / TextSystem.SubpixelVariantsX, (float)glyph.SubpixelVariantY / TextSystem.SubpixelVariantsY);

    public Bounds<DevicePixels> GlyphRasterBounds(in RenderGlyphParams glyph)
    {
        FontFace face = Face(glyph.FontId);
        RasterBounds b = GlyphRasterizer.Shared.GetRasterBounds(face, new OT.GlyphId((ushort)glyph.GlyphId.Value), glyph.FontSize.Value * glyph.ScaleFactor, SubpixelOffset(glyph));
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
        byte[] bytes = new byte[width * height];
        if (!GlyphRasterizer.Shared.Rasterize(face, new OT.GlyphId((ushort)glyph.GlyphId.Value), glyph.FontSize.Value * glyph.ScaleFactor, SubpixelOffset(glyph), bounds, bytes, width))
        {
            return null;
        }
        return new RasterizedTile(rasterBounds.Size, bytes);
    }

    public LineLayout LayoutLine(ReadOnlySpan<char> text, Pixels fontSize, ReadOnlySpan<FontRun> runs)
    {
        var shapedRuns = new List<ShapedRun>(runs.Length);
        var glyphs = new List<Gpui.ShapedGlyph>(text.Length);
        float x = 0;
        int offset = 0;
        float ascent = 0;
        float descent = 0;
        foreach (FontRun run in runs)
        {
            int end = Math.Min(text.Length, offset + run.Length);
            FontFace face = Face(run.FontId);
            UpdateExtents(face, fontSize.Value, ref ascent, ref descent);
            glyphs.Clear();
            FontId currentFont = run.FontId;
            ReadOnlySpan<OT.Shaping.ShapedGlyph> shaped = TextShaper.Shared.Shape(text[offset..end], face, fontSize.Value);
            // Copy: the shaper's span is reused by nested fallback shaping below.
            OT.Shaping.ShapedGlyph[] primary = shaped.ToArray();
            for (int i = 0; i < primary.Length; i++)
            {
                OT.Shaping.ShapedGlyph g = primary[i];
                if (g.IsMissing && TryFallback(text, offset, end, primary, i, run.FontId, fontSize, ref x, shapedRuns, glyphs, ref currentFont, ref ascent, ref descent, out int consumed))
                {
                    i += consumed - 1;
                    continue;
                }
                if (currentFont != run.FontId)
                {
                    Flush(shapedRuns, glyphs, currentFont);
                    currentFont = run.FontId;
                }
                glyphs.Add(new Gpui.ShapedGlyph(new Gpui.GlyphId(g.Glyph.Value), new Point<Pixels>(x + g.XOffset, -g.YOffset), offset + g.Cluster, false));
                x += g.XAdvance;
            }
            Flush(shapedRuns, glyphs, currentFont);
            offset = end;
        }
        if (runs.IsEmpty)
        {
            return LineLayout.Empty(fontSize);
        }
        return new LineLayout
        {
            FontSize = fontSize,
            Width = x,
            Ascent = ascent,
            Descent = descent,
            Runs = [.. shapedRuns],
            Length = text.Length,
        };
    }

    private static void UpdateExtents(FontFace face, float fontSize, ref float ascent, ref float descent)
    {
        OT.FontMetrics m = face.Metrics;
        ascent = MathF.Max(ascent, fontSize * m.Ascent / m.UnitsPerEm);
        descent = MathF.Max(descent, fontSize * -m.Descent / m.UnitsPerEm);
    }

    private static void Flush(List<ShapedRun> runs, List<Gpui.ShapedGlyph> glyphs, FontId font)
    {
        if (glyphs.Count > 0)
        {
            runs.Add(new ShapedRun(font, [.. glyphs]));
            glyphs.Clear();
        }
    }

    /// <summary>Shapes a run of missing glyphs' clusters with a fallback face. Returns how many primary glyphs it replaced.</summary>
    private bool TryFallback(ReadOnlySpan<char> text, int runStart, int runEnd, OT.Shaping.ShapedGlyph[] primary, int index, FontId primaryFont, Pixels fontSize,
        ref float x, List<ShapedRun> runs, List<Gpui.ShapedGlyph> glyphs, ref FontId currentFont, ref float ascent, ref float descent, out int consumed)
    {
        consumed = 0;
        int clusterStart = primary[index].Cluster;
        int last = index;
        while (last + 1 < primary.Length && primary[last + 1].IsMissing)
        {
            last++;
        }
        int clusterEnd = last + 1 < primary.Length ? primary[last + 1].Cluster : runEnd - runStart;
        ReadOnlySpan<char> segment = text.Slice(runStart + clusterStart, clusterEnd - clusterStart);
        if (segment.IsEmpty || char.IsWhiteSpace(segment[0]))
        {
            return false;
        }
        int codepoint = char.IsHighSurrogate(segment[0]) && segment.Length > 1 ? char.ConvertToUtf32(segment[0], segment[1]) : segment[0];
        FontId? fallback = Fallback(primaryFont, codepoint);
        if (fallback is not { } fallbackId)
        {
            return false;
        }
        FontFace face = Face(fallbackId);
        UpdateExtents(face, fontSize.Value, ref ascent, ref descent);
        if (currentFont != fallbackId)
        {
            Flush(runs, glyphs, currentFont);
            currentFont = fallbackId;
        }
        foreach (OT.Shaping.ShapedGlyph g in TextShaper.Shared.Shape(segment, face, fontSize.Value))
        {
            glyphs.Add(new Gpui.ShapedGlyph(new Gpui.GlyphId(g.Glyph.Value), new Point<Pixels>(x + g.XOffset, -g.YOffset), runStart + clusterStart + g.Cluster, false));
            x += g.XAdvance;
        }
        consumed = last - index + 1;
        return true;
    }

    private FontId? Fallback(FontId primary, int codepoint)
    {
        lock (_lock)
        {
            if (_fallbacks.TryGetValue((primary, codepoint), out FontId? cached))
            {
                return cached;
            }
            FontFace face = _faces[(int)primary.Value];
            FontFace? fallback = _collection.FindFallback(codepoint, face.Weight, face.Style, [face]);
            FontId? id = fallback is null ? null : IdFor(fallback);
            _fallbacks[(primary, codepoint)] = id;
            return id;
        }
    }
}
