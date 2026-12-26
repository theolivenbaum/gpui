using System.Buffers.Binary;

namespace Gpui.Platform.MacOS.CoreText;

/// <summary>A face's weight, style and stretch for CSS font matching (font-kit's <c>Properties</c>).</summary>
internal readonly record struct FaceProperties(float Weight, FontStyle Style, float Stretch = 1f);

/// <summary>
/// The pure part of the CoreText text system: CSS font matching, the conversions from Core Text's normalized traits,
/// turning <c>CTRun</c>s into <see cref="ShapedRun"/>s in visual order, rebuilding a face as a standalone SFNT, and the
/// arithmetic of glyph raster bounds. None of it calls macOS, so it is tested on every OS.
/// </summary>
internal static class CoreTextLayout
{
    private static ReadOnlySpan<float> WeightMapping => [-0.7f, -0.5f, -0.23f, 0.0f, 0.2f, 0.3f, 0.4f, 0.6f, 0.8f];

    private static ReadOnlySpan<float> StretchMapping => [-0.4f, -0.3f, -0.2f, -0.1f, 0.0f, 0.1f, 0.2f, 0.3f, 0.4f];

    private static ReadOnlySpan<float> CssStretches => [0.5f, 0.625f, 0.75f, 0.875f, 1f, 1.125f, 1.25f, 1.5f, 2f];

    /// <summary>
    /// The fractional index of <paramref name="value"/> in an ascending <paramref name="mapping"/>, clamped to its ends
    /// (font-kit's <c>piecewise_linear_find_index</c>).
    /// </summary>
    public static float PiecewiseLinearFindIndex(float value, ReadOnlySpan<float> mapping)
    {
        if (value <= mapping[0])
        {
            return 0;
        }
        for (int i = 0; i < mapping.Length - 1; i++)
        {
            if (value < mapping[i + 1])
            {
                return i + ((value - mapping[i]) / (mapping[i + 1] - mapping[i]));
            }
        }
        return mapping.Length - 1;
    }

    /// <summary>A CSS weight (100–900) for Core Text's normalized weight trait (−1 to 1), as font-kit maps it.</summary>
    public static float CssWeight(double normalizedWeight) => (PiecewiseLinearFindIndex((float)normalizedWeight, WeightMapping) * 100f) + 100f;

    /// <summary>A CSS stretch (0.5–2) for Core Text's normalized width trait, as font-kit maps it.</summary>
    public static float CssStretch(double normalizedWidth)
    {
        float index = PiecewiseLinearFindIndex((float)normalizedWidth, StretchMapping);
        int lower = Math.Clamp((int)MathF.Floor(index), 0, CssStretches.Length - 1);
        int upper = Math.Min(lower + 1, CssStretches.Length - 1);
        return CssStretches[lower] + ((CssStretches[upper] - CssStretches[lower]) * (index - lower));
    }

    /// <summary>
    /// The index of the candidate the CSS Fonts 3 matching algorithm picks for <paramref name="query"/> (font-kit's
    /// <c>find_best_match</c>): stretch first, then style, then weight; -1 when there are no candidates.
    /// </summary>
    public static int FindBestMatch(ReadOnlySpan<FaceProperties> candidates, FaceProperties query)
    {
        if (candidates.IsEmpty)
        {
            return -1;
        }
        // Stretch: the exact one, else narrower ones (descending) when narrow or normal is asked for, else wider ones
        // (ascending), then the other side.
        float stretch = NearestStretch(candidates, query.Stretch);
        // Style: italic → oblique → normal for italic; oblique → italic → normal for oblique; normal → oblique → italic.
        ReadOnlySpan<FontStyle> order = query.Style switch
        {
            FontStyle.Italic => [FontStyle.Italic, FontStyle.Oblique, FontStyle.Normal],
            FontStyle.Oblique => [FontStyle.Oblique, FontStyle.Italic, FontStyle.Normal],
            FontStyle.Normal => [FontStyle.Normal, FontStyle.Oblique, FontStyle.Italic],
        };
        FontStyle style = query.Style;
        foreach (FontStyle s in order)
        {
            bool any = false;
            foreach (FaceProperties c in candidates)
            {
                any |= c.Stretch == stretch && c.Style == s;
            }
            if (any)
            {
                style = s;
                break;
            }
        }
        float weight = query.Weight;
        int best = -1;
        float bestScore = float.MaxValue;
        for (int i = 0; i < candidates.Length; i++)
        {
            FaceProperties c = candidates[i];
            if (c.Stretch != stretch || c.Style != style)
            {
                continue;
            }
            float score = WeightScore(c.Weight, weight);
            if (score < bestScore)
            {
                (best, bestScore) = (i, score);
            }
        }
        return best >= 0 ? best : 0;
    }

    /// <summary>
    /// Orders weights the way CSS tries them (lower is better): the exact weight; for 400–500, heavier weights up to 500,
    /// then lighter ones descending, then heavier than 500; below 400 lighter ones descending, then heavier; above 500
    /// heavier ones ascending, then lighter.
    /// </summary>
    private static float WeightScore(float candidate, float desired)
    {
        if (candidate == desired)
        {
            return 0;
        }
        if (desired is >= 400 and <= 500)
        {
            if (candidate > desired && candidate <= 500)
            {
                return 1 + (candidate - desired);
            }
            if (candidate < desired)
            {
                return 2000 + (desired - candidate);
            }
            return 4000 + (candidate - desired);
        }
        if (desired < 400)
        {
            return candidate < desired ? 1 + (desired - candidate) : 2000 + (candidate - desired);
        }
        return candidate > desired ? 1 + (candidate - desired) : 2000 + (desired - candidate);
    }

    private static float NearestStretch(ReadOnlySpan<FaceProperties> candidates, float desired)
    {
        float best = candidates[0].Stretch;
        float bestScore = float.MaxValue;
        foreach (FaceProperties c in candidates)
        {
            float score = c.Stretch == desired ? 0
                : desired <= 1 ? (c.Stretch < desired ? 1 + (desired - c.Stretch) : 100 + (c.Stretch - desired))
                : (c.Stretch > desired ? 1 + (c.Stretch - desired) : 100 + (desired - c.Stretch));
            if (score < bestScore)
            {
                (best, bestScore) = (c.Stretch, score);
            }
        }
        return best;
    }

    /// <summary>
    /// Which font runs CoreText lays out a hair larger (Rust's <c>break_ligature</c>): CoreText merges adjacent runs in
    /// equal fonts, including different fonts that fall back to the same one, so every other run that draws text is set
    /// at the next float up to keep ligatures from forming across them. The first run keeps its exact size (SF tracks
    /// by its exact point size), and a byte order mark alone at the start of the line doesn't count as text.
    /// </summary>
    public static void LigatureBreakingRuns(ReadOnlySpan<char> text, ReadOnlySpan<FontRun> runs, Span<bool> nudged)
    {
        bool breakLigature = false;
        int offset = 0;
        for (int i = 0; i < runs.Length; i++)
        {
            int length = Math.Clamp(runs[i].Length, 0, Math.Max(0, text.Length - offset));
            nudged[i] = breakLigature;
            bool leadingByteOrderMark = offset == 0 && length == 1 && text[0] == '\uFEFF';
            if (length > 0 && !leadingByteOrderMark)
            {
                breakLigature = !breakLigature;
            }
            offset += length;
        }
    }

    /// <summary>
    /// The raster bounds of a glyph from Core Text's bounding rectangle in points (Rust's <c>raster_bounds</c>): flipped
    /// to y-down, scaled to device pixels, rounded outward and grown by a pixel on each side for antialiasing. Port-only:
    /// a glyph drawn at a horizontal subpixel offset gets the extra column Rust adds to its bitmap here instead, so the
    /// tile matches its bounds.
    /// </summary>
    public static Bounds<DevicePixels> RasterBounds(CGRect rect, float scaleFactor, byte subpixelVariantX)
    {
        double scale = scaleFactor;
        double left = rect.Origin.X * scale;
        double top = -(rect.Origin.Y + rect.Size.Height) * scale;
        double right = (rect.Origin.X + rect.Size.Width) * scale;
        double bottom = -rect.Origin.Y * scale;
        int x0 = (int)Math.Floor(left) - 1, y0 = (int)Math.Floor(top) - 1;
        int x1 = (int)Math.Ceiling(right) + 1, y1 = (int)Math.Ceiling(bottom) + 1;
        if (subpixelVariantX > 0)
        {
            x1++;
        }
        return new Bounds<DevicePixels>(new Point<DevicePixels>(x0, y0), new Size<DevicePixels>(x1 - x0, y1 - y0));
    }

    /// <summary>Swaps premultiplied RGBA from a bitmap context into the premultiplied BGRA the port's atlases hold.</summary>
    public static void RgbaToBgra(Span<byte> pixels)
    {
        for (int i = 0; i + 3 < pixels.Length; i += 4)
        {
            (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
        }
    }

    /// <summary>
    /// Rebuilds a face as a standalone SFNT from its tables (Rust's <c>serialize_face</c>), even if it came from a
    /// collection: tables sorted by tag, <c>DSIG</c> dropped (it no longer matches), checksums and <c>head</c>'s
    /// checksum adjustment recomputed. Null when the face has no <c>head</c> or a table can't be read.
    /// </summary>
    public static byte[]? SerializeFace(ReadOnlySpan<uint> availableTags, Func<uint, byte[]?> table)
    {
        uint head = FontFaceInfo.Tag("head"), dsig = FontFaceInfo.Tag("DSIG"), cff = FontFaceInfo.Tag("CFF "), cff2 = FontFaceInfo.Tag("CFF2");
        var tags = new List<uint>(availableTags.Length);
        foreach (uint tag in availableTags)
        {
            if (tag != dsig && !tags.Contains(tag))
            {
                tags.Add(tag);
            }
        }
        tags.Sort();
        int headIndex = tags.IndexOf(head);
        if (headIndex < 0 || tags.Count > ushort.MaxValue)
        {
            return null;
        }
        uint version = tags.Contains(cff) || tags.Contains(cff2) ? FontFaceInfo.Tag("OTTO") : 0x00010000u;
        ushort count = (ushort)tags.Count;
        ushort entrySelector = (ushort)Math.Log2(count);
        ushort searchRange = (ushort)((1 << entrySelector) * 16);
        ushort rangeShift = (ushort)((count * 16) - searchRange);
        var data = new List<byte>(12 + (tags.Count * 16));
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(word, version);
        data.AddRange(word);
        foreach (ushort field in (ReadOnlySpan<ushort>)[count, searchRange, entrySelector, rangeShift])
        {
            BinaryPrimitives.WriteUInt16BigEndian(word, field);
            data.AddRange(word[..2]);
        }
        data.AddRange(new byte[tags.Count * 16]);
        byte[] bytes;
        int adjustmentOffset = -1;
        var records = new (uint Tag, uint Checksum, uint Offset, uint Length)[tags.Count];
        for (int i = 0; i < tags.Count; i++)
        {
            if (table(tags[i]) is not { } contents)
            {
                return null;
            }
            int offset = data.Count;
            data.AddRange(contents);
            while (data.Count % 4 != 0)
            {
                data.Add(0);
            }
            if (i == headIndex)
            {
                if (contents.Length < 12)
                {
                    return null;
                }
                adjustmentOffset = offset + 8;
                for (int k = 0; k < 4; k++)
                {
                    data[adjustmentOffset + k] = 0;
                }
            }
            records[i] = (tags[i], Checksum(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(data)[offset..]), (uint)offset, (uint)contents.Length);
        }
        bytes = [.. data];
        for (int i = 0; i < records.Length; i++)
        {
            Span<byte> record = bytes.AsSpan(12 + (i * 16), 16);
            BinaryPrimitives.WriteUInt32BigEndian(record, records[i].Tag);
            BinaryPrimitives.WriteUInt32BigEndian(record[4..], records[i].Checksum);
            BinaryPrimitives.WriteUInt32BigEndian(record[8..], records[i].Offset);
            BinaryPrimitives.WriteUInt32BigEndian(record[12..], records[i].Length);
        }
        uint adjustment = 0xB1B0AFBAu - Checksum(bytes);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(adjustmentOffset), adjustment);
        return bytes;
    }

    /// <summary>The SFNT checksum: the sum of big-endian 32-bit words (a trailing partial word is ignored, as Rust's <c>as_chunks</c> does).</summary>
    public static uint Checksum(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        for (int i = 0; i + 4 <= data.Length; i += 4)
        {
            sum += BinaryPrimitives.ReadUInt32BigEndian(data[i..]);
        }
        return sum;
    }
}

/// <summary>
/// Turns the <c>CTRun</c>s of a <c>CTLine</c> into <see cref="ShapedRun"/>s (Rust's loop over <c>line.glyph_runs()</c>):
/// glyphs Core Text drew nothing for (<c>kCGFontIndexInvalid</c>) are dropped, y is flipped to grow downwards, and runs
/// of one font and direction merge. Port-only: runs and the glyphs of each right-to-left run are put in visual (x)
/// order, and each run records its direction, which GPUI for .NET's <see cref="LineLayout"/> needs and Rust's lacks.
/// </summary>
internal sealed class CoreTextRunCollector
{
    /// <summary><c>kCGFontIndexInvalid</c>: the id Core Text gives a glyph that draws nothing, such as a leading byte order mark.</summary>
    public const ushort InvalidGlyph = 0xFFFF;

    private readonly List<(FontId Font, bool Rtl, List<ShapedGlyph> Glyphs)> _runs = [];

    public void Reset() => _runs.Clear();

    /// <summary>Adds one run's glyphs, positions (Core Text's y-up line coordinates) and UTF-16 string indices.</summary>
    public void AddRun(FontId font, bool rightToLeft, ReadOnlySpan<ushort> glyphs, ReadOnlySpan<CGPoint> positions, ReadOnlySpan<nint> indices,
        FontFaceInfo faceInfo)
    {
        var list = new List<ShapedGlyph>(glyphs.Length);
        for (int i = 0; i < glyphs.Length && i < positions.Length && i < indices.Length; i++)
        {
            if (glyphs[i] == InvalidGlyph)
            {
                continue;
            }
            var id = new GlyphId(glyphs[i]);
            list.Add(new ShapedGlyph(id, new Point<Pixels>(new Pixels((float)positions[i].X), new Pixels(-(float)positions[i].Y)), (int)indices[i], faceInfo.IsColorGlyph(id)));
        }
        if (list.Count == 0)
        {
            return;
        }
        if (rightToLeft)
        {
            SortByX(list);
        }
        _runs.Add((font, rightToLeft, list));
    }

    /// <summary>A stable sort by x, so glyphs at one x (a mark over its base) keep Core Text's order.</summary>
    private static void SortByX(List<ShapedGlyph> glyphs)
    {
        bool sorted = true;
        for (int i = 1; i < glyphs.Count && sorted; i++)
        {
            sorted = glyphs[i - 1].Position.X.Value <= glyphs[i].Position.X.Value;
        }
        if (sorted)
        {
            return;
        }
        ShapedGlyph[] array = [.. glyphs];
        var keys = new (float X, int Order)[array.Length];
        for (int i = 0; i < array.Length; i++)
        {
            keys[i] = (array[i].Position.X.Value, i);
        }
        Array.Sort(keys, array);
        glyphs.Clear();
        glyphs.AddRange(array);
    }

    /// <summary>
    /// The runs in visual order, merged where neighbors share a font and direction. Bidi levels follow the paragraph:
    /// right-to-left runs are level 1; left-to-right runs are 0, or 2 inside a right-to-left paragraph.
    /// </summary>
    public ShapedRun[] Finish(TextDirection paragraph)
    {
        // Core Text lists runs in logical order; order them by their leftmost glyph (stable).
        var order = new (float Left, int Index)[_runs.Count];
        for (int i = 0; i < _runs.Count; i++)
        {
            order[i] = (_runs[i].Glyphs[0].Position.X.Value, i);
        }
        Array.Sort(order);
        var result = new List<ShapedRun>(_runs.Count);
        List<ShapedGlyph>? pending = null;
        FontId pendingFont = default;
        bool pendingRtl = false;
        foreach ((_, int index) in order)
        {
            (FontId font, bool rtl, List<ShapedGlyph> glyphs) = _runs[index];
            if (pending is not null && pendingFont == font && pendingRtl == rtl)
            {
                pending.AddRange(glyphs);
                continue;
            }
            if (pending is not null)
            {
                result.Add(Make(pendingFont, pendingRtl, pending, paragraph));
            }
            (pending, pendingFont, pendingRtl) = ([.. glyphs], font, rtl);
        }
        if (pending is not null)
        {
            result.Add(Make(pendingFont, pendingRtl, pending, paragraph));
        }
        return [.. result];
    }

    private static ShapedRun Make(FontId font, bool rtl, List<ShapedGlyph> glyphs, TextDirection paragraph) =>
        new(font, [.. glyphs], rtl ? TextDirection.RightToLeft : TextDirection.LeftToRight,
            rtl ? (byte)1 : paragraph == TextDirection.RightToLeft ? (byte)2 : (byte)0);
}
