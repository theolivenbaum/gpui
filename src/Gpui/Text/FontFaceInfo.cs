using System.Buffers.Binary;

namespace Gpui;

/// <summary>The <c>COLR</c> glyphs a text system's rasterizer draws in color (Rust's <c>ColrSupport</c>).</summary>
public enum ColrSupport : byte
{
    /// <summary>Glyphs with a version 0 base glyph record, drawn as layers of solid colors.</summary>
    Layers,

    /// <summary>Glyphs with version 0 layers or a version 1 paint graph.</summary>
    LayersAndPaintGraphs,
}

/// <summary>Whether a text system's rasterizer draws the color images of <c>CBDT</c> and <c>sbix</c> glyphs.</summary>
public enum ColorBitmapSupport : byte
{
    /// <summary>Color images are drawn, so glyphs with one are color glyphs.</summary>
    Drawn,

    /// <summary>Color images are not drawn, so glyphs with one are drawn from their outlines, as text.</summary>
    NotDrawn,
}

/// <summary>The color glyph formats a text system's rasterizer draws in color (Rust's <c>ColorGlyphSupport</c>).</summary>
public readonly record struct ColorGlyphSupport(ColrSupport Colr, ColorBitmapSupport Bitmaps);

/// <summary>Reads one OpenType table of a face by its tag (big-endian, as in the table directory), or null.</summary>
public delegate byte[]? FontTableReader(uint tag);

/// <summary>
/// What a native text system needs to know about a face that its API doesn't tell: which glyphs it draws in color, read
/// from the face's <c>COLR</c>/<c>CPAL</c>, <c>sbix</c> and <c>CBDT</c>/<c>CBLC</c> tables (Rust's <c>FontFaceInfo</c>).
/// A face whose tables can't be read has no color glyphs. Rust also records the face's fallback class for its missing
/// glyph reports, which the port has no sink for.
/// </summary>
public sealed class FontFaceInfo
{
    private readonly ushort[] _colorGlyphs;

    private FontFaceInfo(ushort[] colorGlyphs) => _colorGlyphs = colorGlyphs;

    /// <summary>A face with no color glyphs.</summary>
    public static FontFaceInfo Empty { get; } = new([]);

    /// <summary>The color glyphs, ascending.</summary>
    public ReadOnlySpan<ushort> ColorGlyphs => _colorGlyphs;

    /// <summary>Whether the rasterizer draws <paramref name="glyph"/> in color.</summary>
    public bool IsColorGlyph(GlyphId glyph) => glyph.Value <= ushort.MaxValue && _colorGlyphs.AsSpan().BinarySearch((ushort)glyph.Value) >= 0;

    /// <summary>The big-endian tag of a four-character table name.</summary>
    public static uint Tag(ReadOnlySpan<char> name) => ((uint)name[0] << 24) | ((uint)name[1] << 16) | ((uint)name[2] << 8) | name[3];

    /// <summary>Reads a face from its individual tables, for text systems that expose tables rather than font files.</summary>
    public static FontFaceInfo FromTables(FontTableReader table, ColorGlyphSupport support)
    {
        byte[]? head = table(Tag("head")), hhea = table(Tag("hhea")), maxp = table(Tag("maxp"));
        if (head is not { Length: >= 54 } || hhea is not { Length: >= 36 } || maxp is not { Length: >= 6 })
        {
            return Empty;
        }
        int count = BinaryPrimitives.ReadUInt16BigEndian(maxp.AsSpan(4));
        int unitsPerEm = BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(18));
        if (count == 0 || unitsPerEm is < 16 or > 16384)
        {
            return Empty;
        }
        byte[]? colr = table(Tag("COLR"));
        if (colr is not null && !HasPalettes(table(Tag("CPAL"))))
        {
            colr = null;
        }
        byte[]? cbdt = null, cblc = null, sbix = null;
        if (support.Bitmaps == ColorBitmapSupport.Drawn)
        {
            cbdt = table(Tag("CBDT"));
            cblc = cbdt is null ? null : table(Tag("CBLC"));
            sbix = table(Tag("sbix"));
        }
        int strike = sbix is null ? -1 : LargestSbixStrike(sbix, count);
        if (cblc is null)
        {
            cbdt = null;
        }
        if (colr is null && strike < 0 && cbdt is null)
        {
            return Empty;
        }
        var glyphs = new List<ushort>();
        for (int id = 0; id < count; id++)
        {
            bool inColr = colr is not null && (HasV0BaseGlyph(colr, id) || (support.Colr == ColrSupport.LayersAndPaintGraphs && HasV1BaseGlyph(colr, id)));
            bool color = inColr || (strike >= 0 ? HasSbixImage(sbix!, strike, count, id) : cbdt is not null && HasCbdtImage(cbdt, cblc!, id));
            if (color)
            {
                glyphs.Add((ushort)id);
            }
        }
        return glyphs.Count == 0 ? Empty : new FontFaceInfo([.. glyphs]);
    }

    /// <summary>Reads the face at <paramref name="faceIndex"/> of a font file or collection (Rust's <c>from_font_data</c>).</summary>
    public static FontFaceInfo FromFontData(ReadOnlyMemory<byte> data, int faceIndex, ColorGlyphSupport support) =>
        FromTables(tag => ReadTable(data.Span, faceIndex, tag), support);

    /// <summary>The table directory offset of a face in a font file, or a TrueType collection, or -1.</summary>
    private static int FaceOffset(ReadOnlySpan<byte> font, int faceIndex)
    {
        if (font.Length < 12)
        {
            return -1;
        }
        if (BinaryPrimitives.ReadUInt32BigEndian(font) != Tag("ttcf"))
        {
            return faceIndex == 0 ? 0 : -1;
        }
        long count = BinaryPrimitives.ReadUInt32BigEndian(font[8..]);
        if (faceIndex < 0 || faceIndex >= count || 12 + ((faceIndex + 1) * 4) > font.Length)
        {
            return -1;
        }
        long offset = BinaryPrimitives.ReadUInt32BigEndian(font[(12 + (faceIndex * 4))..]);
        return offset + 12 <= font.Length ? (int)offset : -1;
    }

    /// <summary>The tags of a face's tables, in directory order.</summary>
    public static uint[] TableTags(ReadOnlySpan<byte> font, int faceIndex = 0)
    {
        int face = FaceOffset(font, faceIndex);
        if (face < 0)
        {
            return [];
        }
        int count = BinaryPrimitives.ReadUInt16BigEndian(font[(face + 4)..]);
        if (face + 12 + (count * 16) > font.Length)
        {
            return [];
        }
        uint[] tags = new uint[count];
        for (int i = 0; i < count; i++)
        {
            tags[i] = BinaryPrimitives.ReadUInt32BigEndian(font[(face + 12 + (i * 16))..]);
        }
        return tags;
    }

    /// <summary>A copy of one table of a face in a font file or collection, or null.</summary>
    public static byte[]? ReadTable(ReadOnlySpan<byte> font, int faceIndex, uint tag)
    {
        int face = FaceOffset(font, faceIndex);
        if (face < 0)
        {
            return null;
        }
        int count = BinaryPrimitives.ReadUInt16BigEndian(font[(face + 4)..]);
        for (int i = 0; i < count && face + 12 + ((i + 1) * 16) <= font.Length; i++)
        {
            ReadOnlySpan<byte> record = font.Slice(face + 12 + (i * 16), 16);
            if (BinaryPrimitives.ReadUInt32BigEndian(record) != tag)
            {
                continue;
            }
            long offset = BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
            long length = BinaryPrimitives.ReadUInt32BigEndian(record[12..]);
            return offset + length <= font.Length ? font.Slice((int)offset, (int)length).ToArray() : null;
        }
        return null;
    }

    /// <summary>Whether a <c>CPAL</c> table has usable palettes: every palette's entries lie within the color records.</summary>
    internal static bool HasPalettes(byte[]? cpal)
    {
        if (cpal is not { Length: >= 12 })
        {
            return false;
        }
        ReadOnlySpan<byte> t = cpal;
        int version = BinaryPrimitives.ReadUInt16BigEndian(t);
        int entries = BinaryPrimitives.ReadUInt16BigEndian(t[2..]);
        int palettes = BinaryPrimitives.ReadUInt16BigEndian(t[4..]);
        int records = BinaryPrimitives.ReadUInt16BigEndian(t[6..]);
        long recordsOffset = BinaryPrimitives.ReadUInt32BigEndian(t[8..]);
        if (version > 1 || entries == 0 || palettes == 0 || recordsOffset + ((long)records * 4) > t.Length || 12 + (palettes * 2) > t.Length)
        {
            return false;
        }
        for (int i = 0; i < palettes; i++)
        {
            if (BinaryPrimitives.ReadUInt16BigEndian(t[(12 + (i * 2))..]) + entries > records)
            {
                return false;
            }
        }
        return true;
    }

    private static bool HasV0BaseGlyph(byte[] colr, int glyph)
    {
        if (colr.Length < 14)
        {
            return false;
        }
        int count = BinaryPrimitives.ReadUInt16BigEndian(colr.AsSpan(2));
        long offset = BinaryPrimitives.ReadUInt32BigEndian(colr.AsSpan(4));
        return BinarySearchRecords(colr, offset, count, 6, glyph);
    }

    private static bool HasV1BaseGlyph(byte[] colr, int glyph)
    {
        if (colr.Length < 34 || BinaryPrimitives.ReadUInt16BigEndian(colr) < 1)
        {
            return false;
        }
        long list = BinaryPrimitives.ReadUInt32BigEndian(colr.AsSpan(14));
        if (list == 0 || list + 4 > colr.Length)
        {
            return false;
        }
        long count = BinaryPrimitives.ReadUInt32BigEndian(colr.AsSpan((int)list));
        return BinarySearchRecords(colr, list + 4, count, 6, glyph);
    }

    /// <summary>Binary search of records that start with a big-endian glyph id.</summary>
    private static bool BinarySearchRecords(byte[] data, long offset, long count, int size, int glyph)
    {
        if (offset == 0 || count == 0 || offset + (count * size) > data.Length)
        {
            return false;
        }
        long lo = 0, hi = count - 1;
        while (lo <= hi)
        {
            long mid = (lo + hi) / 2;
            int id = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan((int)(offset + (mid * size))));
            if (id == glyph)
            {
                return true;
            }
            if (id < glyph)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return false;
    }

    /// <summary>The offset of the <c>sbix</c> strike with the largest ppem, or -1.</summary>
    private static int LargestSbixStrike(byte[] sbix, int glyphCount)
    {
        if (sbix.Length < 8)
        {
            return -1;
        }
        long strikes = BinaryPrimitives.ReadUInt32BigEndian(sbix.AsSpan(4));
        int best = -1, bestPpem = -1;
        for (long i = 0; i < strikes && 8 + ((i + 1) * 4) <= sbix.Length; i++)
        {
            long offset = BinaryPrimitives.ReadUInt32BigEndian(sbix.AsSpan((int)(8 + (i * 4))));
            if (offset + 4 + (((long)glyphCount + 1) * 4) > sbix.Length)
            {
                continue;
            }
            int ppem = BinaryPrimitives.ReadUInt16BigEndian(sbix.AsSpan((int)offset));
            if (ppem > bestPpem)
            {
                (best, bestPpem) = ((int)offset, ppem);
            }
        }
        return best;
    }

    /// <summary>
    /// Whether glyph <paramref name="glyph"/> has a PNG in the strike at <paramref name="strike"/>, following
    /// <c>dupe</c> records (bounded, as a duplicate can point to another duplicate).
    /// </summary>
    internal static bool HasSbixImage(byte[] sbix, int strike, int glyphCount, int glyph)
    {
        for (int hop = 0; hop < 10; hop++)
        {
            if ((uint)glyph >= (uint)glyphCount || strike + 4 + ((glyph + 2) * 4) > sbix.Length)
            {
                return false;
            }
            long start = strike + (long)BinaryPrimitives.ReadUInt32BigEndian(sbix.AsSpan(strike + 4 + (glyph * 4)));
            long end = strike + (long)BinaryPrimitives.ReadUInt32BigEndian(sbix.AsSpan(strike + 4 + ((glyph + 1) * 4)));
            if (end <= start || end > sbix.Length || end - start < 8)
            {
                return false;
            }
            ReadOnlySpan<byte> record = sbix.AsSpan((int)start, (int)(end - start));
            uint type = BinaryPrimitives.ReadUInt32BigEndian(record[4..]);
            ReadOnlySpan<byte> data = record[8..];
            if (type == Tag("png "))
            {
                // An sbix PNG must at least contain the IHDR dimensions.
                return data.Length >= 24 && data.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
            }
            if (type != Tag("dupe") || data.Length != 2)
            {
                return false;
            }
            glyph = BinaryPrimitives.ReadUInt16BigEndian(data);
        }
        return false;
    }

    /// <summary>
    /// Whether glyph <paramref name="glyph"/> has a non-empty color image in its largest <c>CBLC</c> size: a PNG
    /// (image formats 17–19) or a 32-bit bitmap.
    /// </summary>
    internal static bool HasCbdtImage(byte[] cbdt, byte[] cblc, int glyph)
    {
        if (cblc.Length < 8)
        {
            return false;
        }
        long sizes = BinaryPrimitives.ReadUInt32BigEndian(cblc.AsSpan(4));
        int best = -1, bestPpem = -1;
        for (long i = 0; i < sizes && 8 + ((i + 1) * 48) <= cblc.Length; i++)
        {
            int record = (int)(8 + (i * 48));
            int startGlyph = BinaryPrimitives.ReadUInt16BigEndian(cblc.AsSpan(record + 40));
            int endGlyph = BinaryPrimitives.ReadUInt16BigEndian(cblc.AsSpan(record + 42));
            int ppem = cblc[record + 44];
            if (glyph >= startGlyph && glyph <= endGlyph && ppem > bestPpem)
            {
                (best, bestPpem) = (record, ppem);
            }
        }
        if (best < 0)
        {
            return false;
        }
        long arrayOffset = BinaryPrimitives.ReadUInt32BigEndian(cblc.AsSpan(best));
        long subtables = BinaryPrimitives.ReadUInt32BigEndian(cblc.AsSpan(best + 8));
        int bitDepth = cblc[best + 46];
        for (long i = 0; i < subtables; i++)
        {
            long entry = arrayOffset + (i * 8);
            if (entry + 8 > cblc.Length)
            {
                return false;
            }
            int first = BinaryPrimitives.ReadUInt16BigEndian(cblc.AsSpan((int)entry));
            int last = BinaryPrimitives.ReadUInt16BigEndian(cblc.AsSpan((int)entry + 2));
            if (glyph < first || glyph > last)
            {
                continue;
            }
            long subtable = arrayOffset + BinaryPrimitives.ReadUInt32BigEndian(cblc.AsSpan((int)entry + 4));
            if (!TryLocate(cblc, subtable, glyph - first, out int imageFormat, out long start, out long length))
            {
                return false;
            }
            if (length <= 0 || start + length > cbdt.Length)
            {
                return false;
            }
            return imageFormat is 17 or 18 or 19 || bitDepth == 32;
        }
        return false;
    }

    /// <summary>The image format and byte range in <c>CBDT</c> of the glyph at <paramref name="index"/> of an index subtable.</summary>
    private static bool TryLocate(byte[] cblc, long subtable, int index, out int imageFormat, out long start, out long length)
    {
        (imageFormat, start, length) = (0, 0, 0);
        if (subtable + 8 > cblc.Length)
        {
            return false;
        }
        int indexFormat = BinaryPrimitives.ReadUInt16BigEndian(cblc.AsSpan((int)subtable));
        imageFormat = BinaryPrimitives.ReadUInt16BigEndian(cblc.AsSpan((int)subtable + 2));
        long dataOffset = BinaryPrimitives.ReadUInt32BigEndian(cblc.AsSpan((int)subtable + 4));
        long body = subtable + 8;
        switch (indexFormat)
        {
            case 1:
                if (body + ((index + 2) * 4L) > cblc.Length)
                {
                    return false;
                }
                start = BinaryPrimitives.ReadUInt32BigEndian(cblc.AsSpan((int)(body + (index * 4))));
                length = BinaryPrimitives.ReadUInt32BigEndian(cblc.AsSpan((int)(body + ((index + 1) * 4)))) - start;
                break;
            case 3:
                if (body + ((index + 2) * 2L) > cblc.Length)
                {
                    return false;
                }
                start = BinaryPrimitives.ReadUInt16BigEndian(cblc.AsSpan((int)(body + (index * 2))));
                length = BinaryPrimitives.ReadUInt16BigEndian(cblc.AsSpan((int)(body + ((index + 1) * 2)))) - start;
                break;
            case 2:
                if (body + 4 > cblc.Length)
                {
                    return false;
                }
                length = BinaryPrimitives.ReadUInt32BigEndian(cblc.AsSpan((int)body));
                start = length * index;
                break;
            default:
                // Formats 4 and 5 (sparse glyph lists) are rare in color fonts; their glyphs count as images when present.
                start = 0;
                length = 1;
                break;
        }
        start += dataOffset;
        return true;
    }
}
