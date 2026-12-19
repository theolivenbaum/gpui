using System.Numerics;
using HarfBuzz;
using HarfBuzz.Collection;
using HarfBuzz.Raster;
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
        var segments = new List<Segment>(runs.Length + 2);
        Itemize(text, runs, segments);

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
        TextDirection currentDirection = TextDirection.LeftToRight;
        float x = 0;
        foreach (int s in order)
        {
            foreach (Piece piece in pieces)
            {
                if (piece.Segment != s)
                {
                    continue;
                }
                TextDirection direction = (segments[s].Level & 1) != 0 ? TextDirection.RightToLeft : TextDirection.LeftToRight;
                if (runGlyphs.Count > 0 && (piece.Font != currentFont || direction != currentDirection))
                {
                    shapedRuns.Add(new ShapedRun(currentFont, [.. runGlyphs], currentDirection));
                    runGlyphs.Clear();
                }
                currentFont = piece.Font;
                currentDirection = direction;
                for (int g = piece.Start; g < piece.End; g++)
                {
                    PendingGlyph p = glyphs[g];
                    runGlyphs.Add(new Gpui.ShapedGlyph(p.Id, new Point<Pixels>(x + p.XOffset, -p.YOffset), p.Index, false));
                    x += p.XAdvance;
                }
            }
        }
        if (runGlyphs.Count > 0)
        {
            shapedRuns.Add(new ShapedRun(currentFont, [.. runGlyphs], currentDirection));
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

    /// <summary>A logical range of one font, script and bidi level.</summary>
    private readonly record struct Segment(int Start, int End, FontId Font, OT.Script Script, byte Level);

    /// <summary>Glyphs [Start, End) of the pending list, of one font, belonging to one segment.</summary>
    private readonly record struct Piece(int Segment, FontId Font, int Start, int End);

    private readonly record struct PendingGlyph(Gpui.GlyphId Id, float XOffset, float YOffset, float XAdvance, int Index);

    /// <summary>Intersects the font runs with the itemizer's script and bidi runs.</summary>
    private static void Itemize(ReadOnlySpan<char> text, ReadOnlySpan<FontRun> runs, List<Segment> segments)
    {
        ReadOnlySpan<TextItem> items = TextItemizer.Shared.Itemize(text);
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
    }

    private void ShapeSegment(ReadOnlySpan<char> text, int index, Segment segment, FontFace face, Pixels fontSize, List<PendingGlyph> glyphs,
        List<Piece> pieces, ref float ascent, ref float descent)
    {
        OT.Direction direction = (segment.Level & 1) != 0 ? OT.Direction.RightToLeft : OT.Direction.LeftToRight;
        ReadOnlySpan<char> slice = text[segment.Start..segment.End];
        // Copy: the shaper's span is reused by the fallback shaping below.
        OT.Shaping.ShapedGlyph[] primary = TextShaper.Shared.Shape(slice, face, fontSize.Value, direction, segment.Script, OT.Language.Invalid).ToArray();
        int pieceStart = glyphs.Count;
        FontId pieceFont = segment.Font;
        for (int i = 0; i < primary.Length; i++)
        {
            OT.Shaping.ShapedGlyph g = primary[i];
            if (g.IsMissing && TryFallback(text, segment, primary, i, direction, fontSize, glyphs, pieces, index, ref pieceStart, ref pieceFont,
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
    private bool TryFallback(ReadOnlySpan<char> text, Segment segment, OT.Shaping.ShapedGlyph[] primary, int index, OT.Direction direction, Pixels fontSize,
        List<PendingGlyph> glyphs, List<Piece> pieces, int segmentIndex, ref int pieceStart, ref FontId pieceFont, ref float ascent, ref float descent,
        out int consumed)
    {
        consumed = 0;
        int last = index;
        while (last + 1 < primary.Length && primary[last + 1].IsMissing)
        {
            last++;
        }
        int clusterStart = int.MaxValue, clusterMax = -1;
        for (int i = index; i <= last; i++)
        {
            clusterStart = Math.Min(clusterStart, primary[i].Cluster);
            clusterMax = Math.Max(clusterMax, primary[i].Cluster);
        }
        int clusterEnd = segment.End - segment.Start;
        foreach (OT.Shaping.ShapedGlyph g in primary)
        {
            if (g.Cluster > clusterMax && g.Cluster < clusterEnd)
            {
                clusterEnd = g.Cluster;
            }
        }
        ReadOnlySpan<char> run = text.Slice(segment.Start + clusterStart, clusterEnd - clusterStart);
        if (run.IsEmpty || char.IsWhiteSpace(run[0]))
        {
            return false;
        }
        int codepoint = char.IsHighSurrogate(run[0]) && run.Length > 1 ? char.ConvertToUtf32(run[0], run[1]) : run[0];
        FontId? fallback = Fallback(segment.Font, codepoint);
        if (fallback is not { } fallbackId)
        {
            return false;
        }
        FontFace face = Face(fallbackId);
        UpdateExtents(face, fontSize.Value, ref ascent, ref descent);
        if (pieceFont != fallbackId)
        {
            ClosePiece(pieces, segmentIndex, pieceFont, ref pieceStart, glyphs.Count);
            pieceFont = fallbackId;
        }
        foreach (OT.Shaping.ShapedGlyph g in TextShaper.Shared.Shape(run, face, fontSize.Value, direction, segment.Script, OT.Language.Invalid))
        {
            glyphs.Add(new PendingGlyph(new Gpui.GlyphId(g.Glyph.Value), g.XOffset, g.YOffset, g.XAdvance, segment.Start + clusterStart + g.Cluster));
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
