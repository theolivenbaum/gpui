using System.Buffers.Binary;
using System.IO.Compression;

namespace Gpui.Text;

/// <summary>
/// Port-only: decodes web fonts (WOFF 1.0 and WOFF 2.0, W3C) into the plain OpenType (sfnt) data the text system
/// loads, so apps can register <c>.woff</c>/<c>.woff2</c> files directly. WOFF2's transformed <c>glyf</c>/<c>loca</c>
/// and <c>hmtx</c> tables are reconstructed (spec §5); font collections (<c>ttcf</c> flavor) are not supported.
/// Runs once per font at registration, not per frame.
/// </summary>
public static class WebFontDecoder
{
    private const uint Woff1Signature = 0x774F4646; // 'wOFF'
    private const uint Woff2Signature = 0x774F4632; // 'wOF2'
    private const uint TtcfFlavor = 0x74746366;     // 'ttcf'

    private static readonly uint TagGlyf = Tag("glyf"), TagLoca = Tag("loca"), TagHmtx = Tag("hmtx"), TagHhea = Tag("hhea"), TagHead = Tag("head");

    // WOFF2's known table tags, by their 6-bit index (spec §5.1, table 2).
    internal static readonly uint[] s_knownTags =
    [
        .. new[]
        {
            "cmap", "head", "hhea", "hmtx", "maxp", "name", "OS/2", "post", "cvt ", "fpgm", "glyf", "loca", "prep", "CFF ", "VORG",
            "EBDT", "EBLC", "gasp", "hdmx", "kern", "LTSH", "PCLT", "VDMX", "vhea", "vmtx", "BASE", "GDEF", "GPOS", "GSUB", "EBSC",
            "JSTF", "MATH", "CBDT", "CBLC", "COLR", "CPAL", "SVG ", "sbix", "acnt", "avar", "bdat", "bloc", "bsln", "cvar", "fdsc",
            "feat", "fmtx", "fvar", "gvar", "hsty", "just", "lcar", "mort", "morx", "opbd", "prop", "trak", "Zapf", "Silf", "Glat",
            "Gloc", "Feat", "Sill",
        }.Select(Tag),
    ];

    private static uint Tag(string tag) => ((uint)tag[0] << 24) | ((uint)tag[1] << 16) | ((uint)tag[2] << 8) | tag[3];

    /// <summary>True when <paramref name="data"/> starts with a WOFF or WOFF2 signature.</summary>
    public static bool IsWebFont(ReadOnlySpan<byte> data) =>
        data.Length >= 4 && BinaryPrimitives.ReadUInt32BigEndian(data) is Woff1Signature or Woff2Signature;

    /// <summary>
    /// Decodes a WOFF or WOFF2 font into OpenType data. Returns false for anything else, malformed data and font
    /// collections.
    /// </summary>
    public static bool TryDecode(ReadOnlySpan<byte> data, out byte[] sfnt)
    {
        sfnt = [];
        if (data.Length < 4)
        {
            return false;
        }
        try
        {
            return BinaryPrimitives.ReadUInt32BigEndian(data) switch
            {
                Woff1Signature => TryDecodeWoff1(data, out sfnt),
                Woff2Signature => TryDecodeWoff2(data, out sfnt),
                _ => false,
            };
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException or ArgumentException or InvalidDataException or OverflowException)
        {
            sfnt = [];
            return false;
        }
    }

    private readonly record struct Table(uint Tag, byte[] Data);

    // ---- WOFF 1.0 ------------------------------------------------------------------------------

    private static bool TryDecodeWoff1(ReadOnlySpan<byte> data, out byte[] sfnt)
    {
        sfnt = [];
        uint flavor = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
        int numTables = BinaryPrimitives.ReadUInt16BigEndian(data[12..]);
        if (flavor == TtcfFlavor || data.Length < 44 + (numTables * 20))
        {
            return false;
        }
        var tables = new List<Table>(numTables);
        for (int i = 0; i < numTables; i++)
        {
            ReadOnlySpan<byte> entry = data.Slice(44 + (i * 20), 20);
            uint tag = BinaryPrimitives.ReadUInt32BigEndian(entry);
            int offset = checked((int)BinaryPrimitives.ReadUInt32BigEndian(entry[4..]));
            int compLength = checked((int)BinaryPrimitives.ReadUInt32BigEndian(entry[8..]));
            int origLength = checked((int)BinaryPrimitives.ReadUInt32BigEndian(entry[12..]));
            ReadOnlySpan<byte> stored = data.Slice(offset, compLength);
            byte[] table;
            if (compLength < origLength)
            {
                table = new byte[origLength];
                using var input = new MemoryStream(stored.ToArray());
                using var zlib = new ZLibStream(input, CompressionMode.Decompress);
                zlib.ReadExactly(table);
            }
            else if (compLength == origLength)
            {
                table = stored.ToArray();
            }
            else
            {
                return false;
            }
            tables.Add(new Table(tag, table));
        }
        sfnt = BuildSfnt(flavor, tables);
        return true;
    }

    // ---- WOFF 2.0 ------------------------------------------------------------------------------

    private readonly record struct Woff2Entry(uint Tag, int Transform, int OrigLength, int StoredLength);

    private static bool TryDecodeWoff2(ReadOnlySpan<byte> data, out byte[] sfnt)
    {
        sfnt = [];
        uint flavor = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
        int numTables = BinaryPrimitives.ReadUInt16BigEndian(data[12..]);
        int totalCompressedSize = checked((int)BinaryPrimitives.ReadUInt32BigEndian(data[20..]));
        if (flavor == TtcfFlavor || numTables == 0)
        {
            return false;
        }
        var reader = new Reader(data, 48);
        var entries = new Woff2Entry[numTables];
        long totalStored = 0;
        for (int i = 0; i < numTables; i++)
        {
            byte flags = reader.U8();
            int index = flags & 0x3F;
            int transform = flags >> 6;
            uint tag = index == 63 ? reader.U32() : s_knownTags[index];
            int origLength = checked((int)reader.UIntBase128());
            bool isGlyfOrLoca = tag == TagGlyf || tag == TagLoca;
            // glyf/loca: version 0 is transformed and 3 is not; other tables: version 0 is not transformed.
            bool transformed = isGlyfOrLoca ? transform != 3 : transform != 0;
            int stored = transformed ? checked((int)reader.UIntBase128()) : origLength;
            entries[i] = new Woff2Entry(tag, transformed ? transform : -1, origLength, stored);
            totalStored += stored;
        }
        if (totalStored > int.MaxValue || reader.Position + totalCompressedSize > data.Length)
        {
            return false;
        }
        byte[] stream = new byte[(int)totalStored];
        if (!BrotliDecoder.TryDecompress(data.Slice(reader.Position, totalCompressedSize), stream, out int written) || written != stream.Length)
        {
            return false;
        }

        var raw = new Dictionary<uint, (Woff2Entry Entry, byte[] Data)>(numTables);
        int position = 0;
        foreach (Woff2Entry entry in entries)
        {
            raw[entry.Tag] = (entry, stream.AsSpan(position, entry.StoredLength).ToArray());
            position += entry.StoredLength;
        }

        var tables = new List<Table>(numTables);
        byte[]? glyf = null, loca = null;
        short[]? xMins = null;
        int indexFormat = 0;
        if (raw.TryGetValue(TagGlyf, out var glyfRaw) && glyfRaw.Entry.Transform == 0)
        {
            if (!raw.ContainsKey(TagLoca))
            {
                return false;
            }
            (glyf, loca, xMins, indexFormat) = ReconstructGlyf(glyfRaw.Data);
        }
        foreach (Woff2Entry entry in entries)
        {
            byte[] table = raw[entry.Tag].Data;
            if (entry.Tag == TagGlyf && glyf is not null)
            {
                table = glyf;
            }
            else if (entry.Tag == TagLoca && loca is not null)
            {
                table = loca;
            }
            else if (entry.Tag == TagHmtx && entry.Transform == 1)
            {
                if (xMins is null || !raw.TryGetValue(TagHhea, out var hhea))
                {
                    return false;
                }
                table = ReconstructHmtx(table, BinaryPrimitives.ReadUInt16BigEndian(hhea.Data.AsSpan(34)), xMins);
            }
            else if (entry.Transform >= 0 && entry.Tag != TagGlyf && entry.Tag != TagLoca)
            {
                // A transform this decoder doesn't know.
                return false;
            }
            tables.Add(new Table(entry.Tag, table));
        }
        if (raw.TryGetValue(TagHead, out var head) && head.Data.Length >= 54 && loca is not null)
        {
            // head.indexToLocFormat must describe the reconstructed loca.
            BinaryPrimitives.WriteInt16BigEndian(head.Data.AsSpan(50), (short)indexFormat);
        }
        sfnt = BuildSfnt(flavor, tables);
        return true;
    }

    /// <summary>Rebuilds glyf and loca from WOFF2's transformed glyf (spec §5.1-5.3); also returns each glyph's xMin.</summary>
    private static (byte[] Glyf, byte[] Loca, short[] XMins, int IndexFormat) ReconstructGlyf(byte[] data)
    {
        var header = new Reader(data, 0);
        header.U16(); // reserved
        int optionFlags = header.U16();
        int numGlyphs = header.U16();
        int indexFormat = header.U16();
        int[] sizes = new int[7];
        for (int i = 0; i < sizes.Length; i++)
        {
            sizes[i] = checked((int)header.U32());
        }
        int offset = header.Position;
        var nContours = new Reader(data, offset, sizes[0]);
        offset += sizes[0];
        var nPoints = new Reader(data, offset, sizes[1]);
        offset += sizes[1];
        var flagStream = new Reader(data, offset, sizes[2]);
        offset += sizes[2];
        var glyphStream = new Reader(data, offset, sizes[3]);
        offset += sizes[3];
        var compositeStream = new Reader(data, offset, sizes[4]);
        offset += sizes[4];
        int bboxBitmapLength = ((numGlyphs + 31) >> 5) * 4;
        ReadOnlySpan<byte> bboxBitmap = data.AsSpan(offset, bboxBitmapLength);
        var bboxStream = new Reader(data, offset + bboxBitmapLength, sizes[5] - bboxBitmapLength);
        offset += sizes[5];
        var instructionStream = new Reader(data, offset, sizes[6]);
        offset += sizes[6];
        ReadOnlySpan<byte> overlapBitmap = (optionFlags & 1) != 0 ? data.AsSpan(offset, (numGlyphs + 7) >> 3) : default;

        var glyf = new GlyphWriter();
        int[] locaOffsets = new int[numGlyphs + 1];
        short[] xMins = new short[numGlyphs];
        var points = new List<(int X, int Y, bool OnCurve)>();
        for (int g = 0; g < numGlyphs; g++)
        {
            locaOffsets[g] = glyf.Length;
            short contours = (short)nContours.U16();
            bool hasBbox = (bboxBitmap[g >> 3] & (0x80 >> (g & 7))) != 0;
            if (contours == 0)
            {
                if (hasBbox)
                {
                    throw new InvalidDataException("An empty glyph has a bounding box.");
                }
                continue;
            }
            if (contours == -1)
            {
                // Composite: the components are copied as they are.
                if (!hasBbox)
                {
                    throw new InvalidDataException("A composite glyph has no bounding box.");
                }
                int start = compositeStream.Position;
                bool haveInstructions = false;
                ushort flags;
                do
                {
                    flags = compositeStream.U16();
                    compositeStream.U16(); // glyph index
                    compositeStream.Skip((flags & 0x0001) != 0 ? 4 : 2);
                    compositeStream.Skip((flags & 0x0008) != 0 ? 2 : (flags & 0x0040) != 0 ? 4 : (flags & 0x0080) != 0 ? 8 : 0);
                    haveInstructions |= (flags & 0x0100) != 0;
                }
                while ((flags & 0x0020) != 0);
                ReadOnlySpan<byte> components = data.AsSpan(start, compositeStream.Position - start);
                glyf.I16(-1);
                short xMin = (short)bboxStream.U16();
                xMins[g] = xMin;
                glyf.I16(xMin);
                glyf.I16((short)bboxStream.U16());
                glyf.I16((short)bboxStream.U16());
                glyf.I16((short)bboxStream.U16());
                glyf.Bytes(components);
                if (haveInstructions)
                {
                    int length = glyphStream.Read255UInt16();
                    glyf.U16((ushort)length);
                    glyf.Bytes(instructionStream.Take(length));
                }
                glyf.Pad4();
                continue;
            }
            if (contours < 0)
            {
                throw new InvalidDataException("A glyph has a negative contour count other than -1.");
            }
            // Simple glyph.
            ushort[] endPoints = new ushort[contours];
            int total = 0;
            for (int c = 0; c < contours; c++)
            {
                total += nPoints.Read255UInt16();
                endPoints[c] = checked((ushort)(total - 1));
            }
            points.Clear();
            int x = 0, y = 0;
            for (int p = 0; p < total; p++)
            {
                int flag = flagStream.U8();
                bool onCurve = (flag & 0x80) == 0;
                flag &= 0x7F;
                int dx, dy;
                if (flag < 10)
                {
                    dx = 0;
                    dy = WithSign(flag, ((flag & 14) << 7) + glyphStream.U8());
                }
                else if (flag < 20)
                {
                    dx = WithSign(flag, (((flag - 10) & 14) << 7) + glyphStream.U8());
                    dy = 0;
                }
                else if (flag < 84)
                {
                    int b0 = flag - 20, b1 = glyphStream.U8();
                    dx = WithSign(flag, 1 + (b0 & 0x30) + (b1 >> 4));
                    dy = WithSign(flag >> 1, 1 + ((b0 & 0x0C) << 2) + (b1 & 0x0F));
                }
                else if (flag < 120)
                {
                    int b0 = flag - 84;
                    int d0 = glyphStream.U8(), d1 = glyphStream.U8();
                    dx = WithSign(flag, 1 + ((b0 / 12) << 8) + d0);
                    dy = WithSign(flag >> 1, 1 + (((b0 % 12) >> 2) << 8) + d1);
                }
                else if (flag < 124)
                {
                    int d0 = glyphStream.U8(), b2 = glyphStream.U8(), d2 = glyphStream.U8();
                    dx = WithSign(flag, (d0 << 4) + (b2 >> 4));
                    dy = WithSign(flag >> 1, ((b2 & 0x0F) << 8) + d2);
                }
                else
                {
                    int d0 = glyphStream.U8(), d1 = glyphStream.U8(), d2 = glyphStream.U8(), d3 = glyphStream.U8();
                    dx = WithSign(flag, (d0 << 8) + d1);
                    dy = WithSign(flag >> 1, (d2 << 8) + d3);
                }
                x += dx;
                y += dy;
                points.Add((x, y, onCurve));
            }
            int instructionLength = glyphStream.Read255UInt16();
            ReadOnlySpan<byte> instructions = instructionStream.Take(instructionLength);
            short bxMin, byMin, bxMax, byMax;
            if (hasBbox)
            {
                bxMin = (short)bboxStream.U16();
                byMin = (short)bboxStream.U16();
                bxMax = (short)bboxStream.U16();
                byMax = (short)bboxStream.U16();
            }
            else
            {
                int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
                foreach ((int px, int py, _) in points)
                {
                    minX = Math.Min(minX, px);
                    minY = Math.Min(minY, py);
                    maxX = Math.Max(maxX, px);
                    maxY = Math.Max(maxY, py);
                }
                (bxMin, byMin, bxMax, byMax) = total == 0 ? ((short)0, (short)0, (short)0, (short)0) : ((short)minX, (short)minY, (short)maxX, (short)maxY);
            }
            xMins[g] = bxMin;
            bool overlap = !overlapBitmap.IsEmpty && (overlapBitmap[g >> 3] & (0x80 >> (g & 7))) != 0;
            glyf.SimpleGlyph(contours, bxMin, byMin, bxMax, byMax, endPoints, instructions, points, overlap);
            glyf.Pad4();
        }
        locaOffsets[numGlyphs] = glyf.Length;

        byte[] loca;
        if (indexFormat == 0)
        {
            loca = new byte[(numGlyphs + 1) * 2];
            for (int i = 0; i <= numGlyphs; i++)
            {
                BinaryPrimitives.WriteUInt16BigEndian(loca.AsSpan(i * 2), checked((ushort)(locaOffsets[i] / 2)));
            }
        }
        else
        {
            loca = new byte[(numGlyphs + 1) * 4];
            for (int i = 0; i <= numGlyphs; i++)
            {
                BinaryPrimitives.WriteUInt32BigEndian(loca.AsSpan(i * 4), (uint)locaOffsets[i]);
            }
        }
        return (glyf.ToArray(), loca, xMins, indexFormat);
    }

    private static int WithSign(int flag, int value) => (flag & 1) != 0 ? value : -value;

    /// <summary>Rebuilds hmtx from WOFF2's transform version 1 (spec §5.4): absent side bearings are the glyphs' xMin.</summary>
    private static byte[] ReconstructHmtx(byte[] data, int numHMetrics, short[] xMins)
    {
        int numGlyphs = xMins.Length;
        var reader = new Reader(data, 0);
        int flags = reader.U8();
        bool proportionalLsbAbsent = (flags & 1) != 0, monospacedLsbAbsent = (flags & 2) != 0;
        ushort[] advances = new ushort[numHMetrics];
        for (int i = 0; i < numHMetrics; i++)
        {
            advances[i] = reader.U16();
        }
        short[] lsbs = new short[numGlyphs];
        for (int i = 0; i < numHMetrics; i++)
        {
            lsbs[i] = proportionalLsbAbsent ? xMins[i] : (short)reader.U16();
        }
        for (int i = numHMetrics; i < numGlyphs; i++)
        {
            lsbs[i] = monospacedLsbAbsent ? xMins[i] : (short)reader.U16();
        }
        byte[] hmtx = new byte[(numHMetrics * 4) + ((numGlyphs - numHMetrics) * 2)];
        for (int i = 0; i < numHMetrics; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(hmtx.AsSpan(i * 4), advances[i]);
            BinaryPrimitives.WriteInt16BigEndian(hmtx.AsSpan((i * 4) + 2), lsbs[i]);
        }
        for (int i = numHMetrics; i < numGlyphs; i++)
        {
            BinaryPrimitives.WriteInt16BigEndian(hmtx.AsSpan((numHMetrics * 4) + ((i - numHMetrics) * 2)), lsbs[i]);
        }
        return hmtx;
    }

    /// <summary>Writes an sfnt: offset table, sorted table records with checksums, 4-byte aligned tables.</summary>
    private static byte[] BuildSfnt(uint flavor, List<Table> tables)
    {
        tables.Sort((a, b) => a.Tag.CompareTo(b.Tag));
        int numTables = tables.Count;
        int headerLength = 12 + (16 * numTables);
        int total = headerLength;
        foreach (Table table in tables)
        {
            total += (table.Data.Length + 3) & ~3;
        }
        byte[] sfnt = new byte[total];
        Span<byte> span = sfnt;
        int entrySelector = 0;
        while ((2 << entrySelector) <= numTables)
        {
            entrySelector++;
        }
        int searchRange = (1 << entrySelector) * 16;
        BinaryPrimitives.WriteUInt32BigEndian(span, flavor);
        BinaryPrimitives.WriteUInt16BigEndian(span[4..], (ushort)numTables);
        BinaryPrimitives.WriteUInt16BigEndian(span[6..], (ushort)searchRange);
        BinaryPrimitives.WriteUInt16BigEndian(span[8..], (ushort)entrySelector);
        BinaryPrimitives.WriteUInt16BigEndian(span[10..], (ushort)((numTables * 16) - searchRange));
        int offset = headerLength;
        for (int i = 0; i < numTables; i++)
        {
            Table table = tables[i];
            if (table.Tag == TagHead && table.Data.Length >= 12)
            {
                BinaryPrimitives.WriteUInt32BigEndian(table.Data.AsSpan(8), 0); // checkSumAdjustment, not recomputed
            }
            table.Data.CopyTo(span[offset..]);
            Span<byte> record = span.Slice(12 + (i * 16), 16);
            BinaryPrimitives.WriteUInt32BigEndian(record, table.Tag);
            BinaryPrimitives.WriteUInt32BigEndian(record[4..], Checksum(span.Slice(offset, (table.Data.Length + 3) & ~3)));
            BinaryPrimitives.WriteUInt32BigEndian(record[8..], (uint)offset);
            BinaryPrimitives.WriteUInt32BigEndian(record[12..], (uint)table.Data.Length);
            offset += (table.Data.Length + 3) & ~3;
        }
        return sfnt;
    }

    private static uint Checksum(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        for (int i = 0; i + 4 <= data.Length; i += 4)
        {
            sum += BinaryPrimitives.ReadUInt32BigEndian(data[i..]);
        }
        return sum;
    }

    /// <summary>A bounds-checked big-endian reader over a slice of a buffer.</summary>
    private ref struct Reader(ReadOnlySpan<byte> data, int start, int length = -1)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private readonly int _end = length < 0 ? data.Length : checked(start + length);
        private int _position = start;

        public readonly int Position => _position;

        private ReadOnlySpan<byte> Next(int count)
        {
            if (count < 0 || _position + count > _end)
            {
                throw new InvalidDataException("Truncated WOFF data.");
            }
            ReadOnlySpan<byte> slice = _data.Slice(_position, count);
            _position += count;
            return slice;
        }

        public byte U8() => Next(1)[0];

        public ushort U16() => BinaryPrimitives.ReadUInt16BigEndian(Next(2));

        public uint U32() => BinaryPrimitives.ReadUInt32BigEndian(Next(4));

        public void Skip(int count) => Next(count);

        public ReadOnlySpan<byte> Take(int count) => Next(count);

        /// <summary>WOFF2's UIntBase128 (at most five bytes, no leading zeros, fits in 32 bits).</summary>
        public uint UIntBase128()
        {
            uint value = 0;
            for (int i = 0; i < 5; i++)
            {
                byte b = U8();
                if (i == 0 && b == 0x80)
                {
                    throw new InvalidDataException("UIntBase128 with a leading zero.");
                }
                if ((value & 0xFE000000) != 0)
                {
                    throw new InvalidDataException("UIntBase128 overflow.");
                }
                value = (value << 7) | (uint)(b & 0x7F);
                if ((b & 0x80) == 0)
                {
                    return value;
                }
            }
            throw new InvalidDataException("UIntBase128 longer than five bytes.");
        }

        /// <summary>WOFF2's 255UInt16.</summary>
        public int Read255UInt16()
        {
            byte code = U8();
            return code switch
            {
                253 => U16(),
                255 => U8() + 253,
                254 => U8() + (253 * 2),
                _ => code,
            };
        }
    }

    /// <summary>Encodes TrueType glyphs into a growing buffer.</summary>
    private sealed class GlyphWriter
    {
        private byte[] _buffer = new byte[4096];

        public int Length { get; private set; }

        private Span<byte> Reserve(int count)
        {
            if (Length + count > _buffer.Length)
            {
                Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, Length + count));
            }
            Span<byte> span = _buffer.AsSpan(Length, count);
            Length += count;
            return span;
        }

        public void U8(byte value) => Reserve(1)[0] = value;

        public void U16(ushort value) => BinaryPrimitives.WriteUInt16BigEndian(Reserve(2), value);

        public void I16(short value) => BinaryPrimitives.WriteInt16BigEndian(Reserve(2), value);

        public void Bytes(ReadOnlySpan<byte> bytes) => bytes.CopyTo(Reserve(bytes.Length));

        public void Pad4()
        {
            while ((Length & 3) != 0)
            {
                U8(0);
            }
        }

        public byte[] ToArray() => _buffer.AsSpan(0, Length).ToArray();

        /// <summary>A simple glyph with flags and coordinates in their shortest forms (no flag repeats).</summary>
        public void SimpleGlyph(short contours, short xMin, short yMin, short xMax, short yMax, ushort[] endPoints, ReadOnlySpan<byte> instructions, List<(int X, int Y, bool OnCurve)> points, bool overlap)
        {
            I16(contours);
            I16(xMin);
            I16(yMin);
            I16(xMax);
            I16(yMax);
            foreach (ushort end in endPoints)
            {
                U16(end);
            }
            U16((ushort)instructions.Length);
            Bytes(instructions);
            const byte OnCurve = 0x01, XShort = 0x02, YShort = 0x04, XSameOrPositive = 0x10, YSameOrPositive = 0x20, OverlapSimple = 0x40;
            int px = 0, py = 0;
            for (int i = 0; i < points.Count; i++)
            {
                int dx = points[i].X - px, dy = points[i].Y - py;
                byte flag = points[i].OnCurve ? OnCurve : (byte)0;
                if (i == 0 && overlap)
                {
                    flag |= OverlapSimple;
                }
                flag |= dx == 0 ? XSameOrPositive : Math.Abs(dx) <= 255 ? (byte)(XShort | (dx > 0 ? XSameOrPositive : 0)) : (byte)0;
                flag |= dy == 0 ? YSameOrPositive : Math.Abs(dy) <= 255 ? (byte)(YShort | (dy > 0 ? YSameOrPositive : 0)) : (byte)0;
                U8(flag);
                px = points[i].X;
                py = points[i].Y;
            }
            px = 0;
            foreach ((int x, _, _) in points)
            {
                int dx = x - px;
                if (dx != 0)
                {
                    if (Math.Abs(dx) <= 255)
                    {
                        U8((byte)Math.Abs(dx));
                    }
                    else
                    {
                        I16(checked((short)dx));
                    }
                }
                px = x;
            }
            py = 0;
            foreach ((_, int y, _) in points)
            {
                int dy = y - py;
                if (dy != 0)
                {
                    if (Math.Abs(dy) <= 255)
                    {
                        U8((byte)Math.Abs(dy));
                    }
                    else
                    {
                        I16(checked((short)dy));
                    }
                }
                py = y;
            }
        }
    }
}
