using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Gpui.Imaging;

/// <summary>
/// JPEG decoder: baseline and progressive Huffman coding, any chroma subsampling (with
/// libjpeg-style "fancy" triangle upsampling for 2×1, 1×2 and 2×2), restart intervals,
/// grayscale/YCbCr/RGB/CMYK/YCCK, and EXIF orientation. Arithmetic coding, lossless and
/// 12-bit JPEGs are rejected with <see cref="ImageFormatException"/>.
/// </summary>
public sealed class JpegDecoder
{
    internal static readonly byte[] ZigZag =
    [
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21,
        28, 35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61,
        54, 47, 55, 62, 63,
        // Padding so a corrupt run past 63 indexes harmlessly.
        63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63,
    ];

    private sealed class Component
    {
        public int Id;
        public int H;
        public int V;
        public int Tq;
        public int Td;
        public int Ta;
        public int BlocksPerLine;   // blocks covering the component's own width
        public int BlocksPerColumn;
        public int BlockStride;     // blocks per line in the MCU-padded grid
        public int BlockRows;       // block rows in the MCU-padded grid
        public short[] Coefficients = [];
        public int DcPredictor;
        public int Width;           // samples, downsampled
        public int Height;
        public byte[] Plane = [];   // BlockStride*8 × BlockRows*8 samples
    }

    private sealed class HuffmanTable
    {
        // 9-bit lookahead: (length << 8) | value, or 0 when the code is longer.
        public readonly ushort[] Lookup = new ushort[1 << LookupBits];
        public readonly int[] MaxCode = new int[18];
        public readonly int[] ValueOffset = new int[18];
        public byte[] Values = [];

        public const int LookupBits = 9;

        public HuffmanTable(ReadOnlySpan<byte> counts, ReadOnlySpan<byte> values)
        {
            Values = values.ToArray();
            int code = 0;
            int k = 0;
            for (int length = 1; length <= 16; length++)
            {
                int count = counts[length - 1];
                ValueOffset[length] = k - code;
                for (int i = 0; i < count; i++)
                {
                    if (length <= LookupBits)
                    {
                        int shift = LookupBits - length;
                        int first = code << shift;
                        for (int j = 0; j < 1 << shift; j++)
                        {
                            Lookup[first + j] = (ushort)((length << 8) | values[k]);
                        }
                    }
                    code++;
                    k++;
                }
                MaxCode[length] = count > 0 ? code - 1 : -1;
                if (code > 1 << length)
                {
                    throw new ImageFormatException("Invalid JPEG Huffman table.");
                }
                code <<= 1;
            }
            MaxCode[17] = int.MaxValue;
        }
    }

    private readonly byte[] _data;
    private readonly ushort[][] _quant = [new ushort[64], new ushort[64], new ushort[64], new ushort[64]];
    private readonly HuffmanTable?[] _dc = new HuffmanTable?[4];
    private readonly HuffmanTable?[] _ac = new HuffmanTable?[4];
    private Component[] _components = [];
    private bool _progressive;
    private bool _haveFrame;
    private int _width, _height, _maxH, _maxV, _mcusPerLine, _mcusPerColumn;
    private int _restartInterval;
    private int _adobeTransform = -1;
    private bool _jfif;
    private int _orientation = 1;
    private int _eobRun;

    // Bit reader state.
    private int _pos;
    private ulong _bits;
    private int _bitCount;
    private bool _hitMarker;

    private JpegDecoder(byte[] data) => _data = data;

    public static ImageFrame Decode(ReadOnlySpan<byte> data, ImageDecodeLimits limits)
    {
        var decoder = new JpegDecoder(data.ToArray());
        return decoder.Run(limits);
    }

    private ImageFrame Run(ImageDecodeLimits limits)
    {
        byte[] d = _data;
        if (d.Length < 4 || d[0] != 0xFF || d[1] != 0xD8)
        {
            throw new ImageFormatException("Not a JPEG file.");
        }
        _pos = 2;
        bool done = false;
        bool anyScan = false;
        while (!done)
        {
            int marker = NextMarker();
            if (marker < 0)
            {
                break; // Truncated after the last scan: decode what we have.
            }
            switch (marker)
            {
                case 0xD8:
                    break;
                case 0xD9:
                    done = true;
                    break;
                case >= 0xD0 and <= 0xD7:
                case 0x01:
                    break; // Stray RST/TEM: no length.
                default:
                {
                    ReadOnlySpan<byte> segment = Segment();
                    switch (marker)
                    {
                        case 0xC0 or 0xC1 or 0xC2:
                            ParseFrame(segment, marker == 0xC2, limits);
                            break;
                        case 0xC3 or 0xC5 or 0xC6 or 0xC7:
                            throw new ImageFormatException("Lossless and hierarchical JPEGs are not supported.");
                        case >= 0xC9 and <= 0xCF and not 0xCC:
                            throw new ImageFormatException("Arithmetic-coded JPEGs are not supported.");
                        case 0xC4:
                            ParseHuffman(segment);
                            break;
                        case 0xDB:
                            ParseQuant(segment);
                            break;
                        case 0xDD:
                            if (segment.Length < 2)
                            {
                                throw new ImageFormatException("Invalid DRI segment.");
                            }
                            _restartInterval = BinaryPrimitives.ReadUInt16BigEndian(segment);
                            break;
                        case 0xDA:
                            if (!_haveFrame)
                            {
                                throw new ImageFormatException("JPEG scan before frame header.");
                            }
                            ParseScanAndDecode(segment);
                            anyScan = true;
                            break;
                        case 0xE0:
                            _jfif |= segment.StartsWith("JFIF\0"u8);
                            break;
                        case 0xE1:
                            if (segment.StartsWith("Exif\0\0"u8))
                            {
                                _orientation = ReadExifOrientation(segment[6..]);
                            }
                            break;
                        case 0xEE:
                            if (segment.StartsWith("Adobe"u8) && segment.Length >= 12)
                            {
                                _adobeTransform = segment[11];
                            }
                            break;
                        default:
                            break; // APPn, COM, DNL, ... ignored.
                    }
                    break;
                }
            }
        }
        if (!_haveFrame || !anyScan)
        {
            throw new ImageFormatException("JPEG has no image data.");
        }
        return Output();
    }

    // ---- Markers ---------------------------------------------------------------------------

    /// <summary>Finds the next marker at or after <see cref="_pos"/>, skipping fill bytes and garbage.</summary>
    private int NextMarker()
    {
        byte[] d = _data;
        while (_pos < d.Length - 1)
        {
            if (d[_pos] == 0xFF && d[_pos + 1] != 0x00 && d[_pos + 1] != 0xFF)
            {
                int marker = d[_pos + 1];
                _pos += 2;
                return marker;
            }
            _pos++;
        }
        return -1;
    }

    private ReadOnlySpan<byte> Segment()
    {
        if (_pos + 2 > _data.Length)
        {
            throw new ImageFormatException("Truncated JPEG segment.");
        }
        int length = BinaryPrimitives.ReadUInt16BigEndian(_data.AsSpan(_pos));
        if (length < 2 || _pos + length > _data.Length)
        {
            throw new ImageFormatException("Truncated JPEG segment.");
        }
        ReadOnlySpan<byte> segment = _data.AsSpan(_pos + 2, length - 2);
        _pos += length;
        return segment;
    }

    private void ParseQuant(ReadOnlySpan<byte> s)
    {
        int p = 0;
        while (p < s.Length)
        {
            int pq = s[p] >> 4;
            int tq = s[p] & 15;
            p++;
            if (tq > 3 || pq > 1)
            {
                throw new ImageFormatException("Invalid JPEG quantization table.");
            }
            ushort[] table = _quant[tq];
            for (int i = 0; i < 64; i++)
            {
                if (pq == 0)
                {
                    table[ZigZag[i]] = s[p++];
                }
                else
                {
                    table[ZigZag[i]] = (ushort)((s[p] << 8) | s[p + 1]);
                    p += 2;
                }
            }
        }
    }

    private void ParseHuffman(ReadOnlySpan<byte> s)
    {
        int p = 0;
        while (p < s.Length)
        {
            int tc = s[p] >> 4;
            int th = s[p] & 15;
            if (tc > 1 || th > 3 || p + 17 > s.Length)
            {
                throw new ImageFormatException("Invalid JPEG Huffman table.");
            }
            ReadOnlySpan<byte> counts = s.Slice(p + 1, 16);
            int total = 0;
            foreach (byte c in counts)
            {
                total += c;
            }
            if (total > 256 || p + 17 + total > s.Length)
            {
                throw new ImageFormatException("Invalid JPEG Huffman table.");
            }
            var table = new HuffmanTable(counts, s.Slice(p + 17, total));
            (tc == 0 ? _dc : _ac)[th] = table;
            p += 17 + total;
        }
    }

    private void ParseFrame(ReadOnlySpan<byte> s, bool progressive, ImageDecodeLimits limits)
    {
        if (_haveFrame)
        {
            throw new ImageFormatException("Multiple JPEG frames.");
        }
        if (s.Length < 6)
        {
            throw new ImageFormatException("Invalid JPEG frame header.");
        }
        if (s[0] != 8)
        {
            throw new ImageFormatException($"{s[0]}-bit JPEGs are not supported.");
        }
        _height = BinaryPrimitives.ReadUInt16BigEndian(s[1..]);
        _width = BinaryPrimitives.ReadUInt16BigEndian(s[3..]);
        if (_height == 0)
        {
            throw new ImageFormatException("JPEGs with DNL-defined height are not supported.");
        }
        limits.CheckImage(_width, _height);
        int count = s[5];
        if (count is not (1 or 3 or 4) || s.Length < 6 + (count * 3))
        {
            throw new ImageFormatException("Unsupported JPEG component count.");
        }
        _progressive = progressive;
        _components = new Component[count];
        for (int i = 0; i < count; i++)
        {
            int o = 6 + (i * 3);
            var c = new Component { Id = s[o], H = s[o + 1] >> 4, V = s[o + 1] & 15, Tq = s[o + 2] };
            if (c.H is < 1 or > 4 || c.V is < 1 or > 4 || c.Tq > 3)
            {
                throw new ImageFormatException("Invalid JPEG sampling factors.");
            }
            _components[i] = c;
            _maxH = Math.Max(_maxH, c.H);
            _maxV = Math.Max(_maxV, c.V);
        }
        _mcusPerLine = (_width + (8 * _maxH) - 1) / (8 * _maxH);
        _mcusPerColumn = (_height + (8 * _maxV) - 1) / (8 * _maxV);
        long totalCoefficients = 0;
        foreach (Component c in _components)
        {
            if (_maxH % c.H != 0 || _maxV % c.V != 0)
            {
                throw new ImageFormatException("Unsupported fractional JPEG sampling factors.");
            }
            c.Width = (_width * c.H + _maxH - 1) / _maxH;
            c.Height = (_height * c.V + _maxV - 1) / _maxV;
            c.BlocksPerLine = (c.Width + 7) / 8;
            c.BlocksPerColumn = (c.Height + 7) / 8;
            c.BlockStride = _mcusPerLine * c.H;
            c.BlockRows = _mcusPerColumn * c.V;
            totalCoefficients += (long)c.BlockStride * c.BlockRows * 64;
        }
        if (totalCoefficients * 2 > limits.MaxImageBytes)
        {
            throw new ImageFormatException("JPEG exceeds the decode limit.");
        }
        foreach (Component c in _components)
        {
            c.Coefficients = new short[c.BlockStride * c.BlockRows * 64];
        }
        _haveFrame = true;
    }

    private static int ReadExifOrientation(ReadOnlySpan<byte> tiff)
    {
        if (tiff.Length < 8)
        {
            return 1;
        }
        bool little = tiff[0] == 'I' && tiff[1] == 'I';
        if (!little && !(tiff[0] == 'M' && tiff[1] == 'M'))
        {
            return 1;
        }
        long ifd = little ? BinaryPrimitives.ReadUInt32LittleEndian(tiff[4..]) : BinaryPrimitives.ReadUInt32BigEndian(tiff[4..]);
        if (ifd + 2 > tiff.Length)
        {
            return 1;
        }
        int entries = U16(tiff, (int)ifd, little);
        for (int i = 0; i < entries; i++)
        {
            int e = (int)ifd + 2 + (i * 12);
            if (e + 12 > tiff.Length)
            {
                break;
            }
            if (U16(tiff, e, little) == 0x0112 && U16(tiff, e + 2, little) == 3)
            {
                int value = U16(tiff, e + 8, little);
                return value is >= 1 and <= 8 ? value : 1;
            }
        }
        return 1;
    }

    private static int U16(ReadOnlySpan<byte> s, int o, bool little) =>
        little ? BinaryPrimitives.ReadUInt16LittleEndian(s[o..]) : BinaryPrimitives.ReadUInt16BigEndian(s[o..]);

    // ---- Scans -----------------------------------------------------------------------------

    private void ParseScanAndDecode(ReadOnlySpan<byte> s)
    {
        int n = s.Length > 0 ? s[0] : 0;
        if (n is < 1 or > 4 || s.Length < 1 + (n * 2) + 3)
        {
            throw new ImageFormatException("Invalid JPEG scan header.");
        }
        var scan = new Component[n];
        for (int i = 0; i < n; i++)
        {
            int id = s[1 + (i * 2)];
            int tables = s[2 + (i * 2)];
            Component? c = Array.Find(_components, x => x.Id == id)
                ?? throw new ImageFormatException("JPEG scan references an unknown component.");
            c.Td = tables >> 4;
            c.Ta = tables & 15;
            if (c.Td > 3 || c.Ta > 3)
            {
                throw new ImageFormatException("Invalid JPEG table selector.");
            }
            scan[i] = c;
        }
        int o = 1 + (n * 2);
        int ss = s[o], se = s[o + 1], ah = s[o + 2] >> 4, al = s[o + 2] & 15;
        if (_progressive)
        {
            if (ss > 63 || se > 63 || ss > se || al > 13 || (ss == 0 && se != 0) || (ss > 0 && n != 1))
            {
                throw new ImageFormatException("Invalid progressive JPEG scan.");
            }
        }
        else
        {
            ss = 0;
            se = 63;
            ah = al = 0;
        }
        DecodeScan(scan, ss, se, ah, al);
    }

    private enum ScanKind : byte
    {
        Baseline,
        DcFirst,
        DcRefine,
        AcFirst,
        AcRefine,
    }

    private void DecodeScan(Component[] scan, int ss, int se, int ah, int al)
    {
        ScanKind kind = !_progressive ? ScanKind.Baseline
            : ss == 0 ? (ah == 0 ? ScanKind.DcFirst : ScanKind.DcRefine)
            : (ah == 0 ? ScanKind.AcFirst : ScanKind.AcRefine);
        foreach (Component c in scan)
        {
            bool needDc = kind is ScanKind.Baseline or ScanKind.DcFirst;
            bool needAc = kind is ScanKind.Baseline or ScanKind.AcFirst or ScanKind.AcRefine;
            if ((needDc && _dc[c.Td] is null) || (needAc && _ac[c.Ta] is null))
            {
                throw new ImageFormatException("JPEG scan uses an undefined Huffman table.");
            }
            c.DcPredictor = 0;
        }
        _eobRun = 0;
        ResetBits();

        bool single = scan.Length == 1;
        int totalUnits = single
            ? scan[0].BlocksPerLine * scan[0].BlocksPerColumn
            : _mcusPerLine * _mcusPerColumn;
        int interval = _restartInterval > 0 ? _restartInterval : int.MaxValue;
        int unit = 0;
        while (unit < totalUnits)
        {
            int end = (int)Math.Min(totalUnits, (long)unit + interval);
            for (; unit < end; unit++)
            {
                if (single)
                {
                    Component c = scan[0];
                    int row = unit / c.BlocksPerLine;
                    int col = unit % c.BlocksPerLine;
                    DecodeBlock(kind, c, (row * c.BlockStride) + col, ss, se, ah, al);
                }
                else
                {
                    int mcuRow = unit / _mcusPerLine;
                    int mcuCol = unit % _mcusPerLine;
                    foreach (Component c in scan)
                    {
                        for (int v = 0; v < c.V; v++)
                        {
                            for (int h = 0; h < c.H; h++)
                            {
                                int blockRow = (mcuRow * c.V) + v;
                                int blockCol = (mcuCol * c.H) + h;
                                DecodeBlock(kind, c, (blockRow * c.BlockStride) + blockCol, ss, se, ah, al);
                            }
                        }
                    }
                }
            }
            if (unit >= totalUnits)
            {
                break;
            }
            // Restart: byte-align, expect RSTn, reset predictors.
            if (!SkipToRestart())
            {
                break; // Corrupt or truncated; keep what we decoded.
            }
            foreach (Component c in scan)
            {
                c.DcPredictor = 0;
            }
            _eobRun = 0;
        }
        // The bit reader never consumes a marker, so _pos is at or before the next one.
    }

    private bool SkipToRestart()
    {
        byte[] d = _data;
        while (_pos < d.Length - 1)
        {
            if (d[_pos] == 0xFF && d[_pos + 1] is >= 0xD0 and <= 0xD7)
            {
                _pos += 2;
                ResetBits();
                return true;
            }
            if (d[_pos] == 0xFF && d[_pos + 1] != 0 && d[_pos + 1] != 0xFF)
            {
                return false; // Another marker: the scan ended early.
            }
            _pos++;
        }
        return false;
    }

    private void DecodeBlock(ScanKind kind, Component c, int block, int ss, int se, int ah, int al)
    {
        Span<short> coef = c.Coefficients.AsSpan(block * 64, 64);
        switch (kind)
        {
            case ScanKind.Baseline:
            {
                int t = DecodeHuffman(_dc[c.Td]!);
                int diff = t == 0 ? 0 : ReceiveExtend(t);
                c.DcPredictor += diff;
                coef[0] = (short)c.DcPredictor;
                HuffmanTable ac = _ac[c.Ta]!;
                for (int k = 1; k < 64;)
                {
                    int rs = DecodeHuffman(ac);
                    int sz = rs & 15, r = rs >> 4;
                    if (sz == 0)
                    {
                        if (r < 15)
                        {
                            break;
                        }
                        k += 16;
                        continue;
                    }
                    k += r;
                    if (k > 63)
                    {
                        throw new ImageFormatException("Corrupt JPEG data: coefficient index out of range.");
                    }
                    coef[ZigZag[k]] = (short)ReceiveExtend(sz);
                    k++;
                }
                break;
            }
            case ScanKind.DcFirst:
            {
                int t = DecodeHuffman(_dc[c.Td]!);
                int diff = t == 0 ? 0 : ReceiveExtend(t);
                c.DcPredictor += diff;
                coef[0] = (short)(c.DcPredictor << al);
                break;
            }
            case ScanKind.DcRefine:
                if (ReadBit() != 0)
                {
                    coef[0] |= (short)(1 << al);
                }
                break;
            case ScanKind.AcFirst:
            {
                if (_eobRun > 0)
                {
                    _eobRun--;
                    break;
                }
                HuffmanTable ac = _ac[c.Ta]!;
                for (int k = ss; k <= se;)
                {
                    int rs = DecodeHuffman(ac);
                    int sz = rs & 15, r = rs >> 4;
                    if (sz == 0)
                    {
                        if (r < 15)
                        {
                            _eobRun = (1 << r) - 1;
                            if (r > 0)
                            {
                                _eobRun += Receive(r);
                            }
                            break;
                        }
                        k += 16;
                        continue;
                    }
                    k += r;
                    if (k > 63)
                    {
                        throw new ImageFormatException("Corrupt JPEG data: coefficient index out of range.");
                    }
                    coef[ZigZag[k]] = (short)(ReceiveExtend(sz) * (1 << al));
                    k++;
                }
                break;
            }
            case ScanKind.AcRefine:
                DecodeAcRefine(coef, _ac[c.Ta]!, ss, se, al);
                break;
        }
    }

    private void DecodeAcRefine(Span<short> coef, HuffmanTable ac, int ss, int se, int al)
    {
        int p1 = 1 << al;
        int m1 = -1 << al;
        int k = ss;
        if (_eobRun == 0)
        {
            for (; k <= se; k++)
            {
                int rs = DecodeHuffman(ac);
                int r = rs >> 4;
                int s = rs & 15;
                if (s != 0)
                {
                    if (s != 1)
                    {
                        throw new ImageFormatException("Corrupt JPEG data: bad refinement coefficient.");
                    }
                    s = ReadBit() != 0 ? p1 : m1;
                }
                else if (r != 15)
                {
                    _eobRun = 1 << r;
                    if (r > 0)
                    {
                        _eobRun += Receive(r);
                    }
                    break;
                }
                do
                {
                    int z = ZigZag[k];
                    if (coef[z] != 0)
                    {
                        if (ReadBit() != 0 && (coef[z] & p1) == 0)
                        {
                            coef[z] = (short)(coef[z] >= 0 ? coef[z] + p1 : coef[z] + m1);
                        }
                    }
                    else
                    {
                        if (--r < 0)
                        {
                            break;
                        }
                    }
                    k++;
                }
                while (k <= se);
                if (s != 0 && k <= 63)
                {
                    coef[ZigZag[k]] = (short)s;
                }
            }
        }
        if (_eobRun > 0)
        {
            for (; k <= se; k++)
            {
                int z = ZigZag[k];
                if (coef[z] != 0 && ReadBit() != 0 && (coef[z] & p1) == 0)
                {
                    coef[z] = (short)(coef[z] >= 0 ? coef[z] + p1 : coef[z] + m1);
                }
            }
            _eobRun--;
        }
    }

    // ---- Bits ------------------------------------------------------------------------------

    private void ResetBits()
    {
        _bits = 0;
        _bitCount = 0;
        _hitMarker = false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Fill()
    {
        byte[] d = _data;
        while (_bitCount <= 56)
        {
            uint b = 0;
            if (!_hitMarker && _pos < d.Length)
            {
                b = d[_pos];
                if (b == 0xFF)
                {
                    byte next = _pos + 1 < d.Length ? d[_pos + 1] : (byte)0xD9;
                    if (next == 0x00)
                    {
                        _pos += 2;
                    }
                    else if (next == 0xFF)
                    {
                        _pos++; // fill byte
                        continue;
                    }
                    else
                    {
                        _hitMarker = true;
                        b = 0;
                    }
                }
                else
                {
                    _pos++;
                }
            }
            _bits |= (ulong)b << (56 - _bitCount);
            _bitCount += 8;
        }
    }

    private int ReadBit()
    {
        if (_bitCount < 1)
        {
            Fill();
        }
        int bit = (int)(_bits >> 63);
        _bits <<= 1;
        _bitCount--;
        return bit;
    }

    private int Receive(int length)
    {
        if (_bitCount < length)
        {
            Fill();
        }
        int value = (int)(_bits >> (64 - length));
        _bits <<= length;
        _bitCount -= length;
        return value;
    }

    private int ReceiveExtend(int length)
    {
        if (length > 16)
        {
            throw new ImageFormatException("Corrupt JPEG data: magnitude category too large.");
        }
        int value = Receive(length);
        return value < 1 << (length - 1) ? value - (1 << length) + 1 : value;
    }

    private int DecodeHuffman(HuffmanTable table)
    {
        if (_bitCount < 16)
        {
            Fill();
        }
        int look = (int)(_bits >> (64 - HuffmanTable.LookupBits));
        int entry = table.Lookup[look];
        if (entry != 0)
        {
            int length = entry >> 8;
            _bits <<= length;
            _bitCount -= length;
            return entry & 0xFF;
        }
        int code16 = (int)(_bits >> 48);
        for (int length = HuffmanTable.LookupBits + 1; length <= 16; length++)
        {
            int code = code16 >> (16 - length);
            if (code <= table.MaxCode[length])
            {
                _bits <<= length;
                _bitCount -= length;
                int index = table.ValueOffset[length] + code;
                if ((uint)index >= (uint)table.Values.Length)
                {
                    break;
                }
                return table.Values[index];
            }
        }
        throw new ImageFormatException("Corrupt JPEG data: invalid Huffman code.");
    }

    // ---- Reconstruction --------------------------------------------------------------------

    private static readonly float[] s_basis = CreateBasis();

    private static float[] CreateBasis()
    {
        var basis = new float[64];
        for (int u = 0; u < 8; u++)
        {
            float cu = u == 0 ? MathF.Sqrt(0.5f) : 1f;
            for (int x = 0; x < 8; x++)
            {
                basis[(u * 8) + x] = 0.5f * cu * (float)Math.Cos(((2 * x) + 1) * u * Math.PI / 16);
            }
        }
        return basis;
    }

    /// <summary>Dequantizes and inverse-transforms one block into 8×8 samples (row stride <paramref name="stride"/>).</summary>
    internal static void InverseDct(ReadOnlySpan<short> coef, ReadOnlySpan<ushort> quant, Span<byte> output, int stride)
    {
        Span<float> input = stackalloc float[64];
        Span<float> temp = stackalloc float[64];
        for (int i = 0; i < 64; i++)
        {
            input[i] = coef[i] * quant[i];
        }
        ReadOnlySpan<float> basis = s_basis;
        if (Vector256.IsHardwareAccelerated)
        {
            ref float b = ref MemoryMarshal.GetReference(basis);
            ref float inp = ref MemoryMarshal.GetReference(input);
            ref float tmp = ref MemoryMarshal.GetReference(temp);
            // Rows: temp[y] = Σu input[y,u] · basis[u].
            for (int y = 0; y < 8; y++)
            {
                Vector256<float> acc = Vector256<float>.Zero;
                for (int u = 0; u < 8; u++)
                {
                    float c = Unsafe.Add(ref inp, (y * 8) + u);
                    if (c != 0)
                    {
                        acc += Vector256.Create(c) * Vector256.LoadUnsafe(ref b, (nuint)(u * 8));
                    }
                }
                acc.StoreUnsafe(ref tmp, (nuint)(y * 8));
            }
            // Columns: out[y] = Σv basis[v,y] · temp[v] + 128.
            var bias = Vector256.Create(128.5f);
            var zero = Vector256<float>.Zero;
            var max = Vector256.Create(255f);
            Span<int> ints = stackalloc int[8];
            for (int y = 0; y < 8; y++)
            {
                Vector256<float> acc = bias;
                for (int v = 0; v < 8; v++)
                {
                    acc += Vector256.Create(Unsafe.Add(ref b, (v * 8) + y)) * Vector256.LoadUnsafe(ref tmp, (nuint)(v * 8));
                }
                acc = Vector256.Min(Vector256.Max(acc, zero), max);
                Vector256.ConvertToInt32(Vector256.Floor(acc)).CopyTo(ints);
                Span<byte> row = output.Slice(y * stride, 8);
                for (int x = 0; x < 8; x++)
                {
                    row[x] = (byte)ints[x];
                }
            }
            return;
        }
        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x < 8; x++)
            {
                float acc = 0;
                for (int u = 0; u < 8; u++)
                {
                    acc += input[(y * 8) + u] * basis[(u * 8) + x];
                }
                temp[(y * 8) + x] = acc;
            }
        }
        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x < 8; x++)
            {
                float acc = 128.5f;
                for (int v = 0; v < 8; v++)
                {
                    acc += basis[(v * 8) + y] * temp[(v * 8) + x];
                }
                output[(y * stride) + x] = (byte)Math.Clamp((int)MathF.Floor(acc), 0, 255);
            }
        }
    }

    private ImageFrame Output()
    {
        foreach (Component c in _components)
        {
            int planeWidth = c.BlockStride * 8;
            c.Plane = new byte[planeWidth * c.BlockRows * 8];
            ushort[] quant = _quant[c.Tq];
            for (int by = 0; by < c.BlockRows; by++)
            {
                for (int bx = 0; bx < c.BlockStride; bx++)
                {
                    int block = (by * c.BlockStride) + bx;
                    InverseDct(c.Coefficients.AsSpan(block * 64, 64), quant, c.Plane.AsSpan((by * 8 * planeWidth) + (bx * 8)), planeWidth);
                }
            }
            c.Coefficients = [];
        }

        int w = _width, h = _height;
        // Upsample every component to full resolution.
        var planes = new byte[_components.Length][];
        for (int i = 0; i < _components.Length; i++)
        {
            planes[i] = Upsample(_components[i]);
        }

        var pixels = new byte[w * h * 4];
        Span<uint> output = MemoryMarshal.Cast<byte, uint>(pixels);
        switch (_components.Length)
        {
            case 1:
                PixelOps.GrayToBgra(planes[0].AsSpan(0, w * h), pixels);
                break;
            case 3:
                bool rgb = _adobeTransform == 0
                    || (!_jfif && _adobeTransform < 0 && _components[0].Id == 'R' && _components[1].Id == 'G' && _components[2].Id == 'B');
                if (rgb)
                {
                    for (int i = 0; i < w * h; i++)
                    {
                        output[i] = 0xFF000000u | ((uint)planes[0][i] << 16) | ((uint)planes[1][i] << 8) | planes[2][i];
                    }
                }
                else
                {
                    YCbCrToBgra(planes[0], planes[1], planes[2], output);
                }
                break;
            case 4:
                for (int i = 0; i < w * h; i++)
                {
                    int c0 = planes[0][i], c1 = planes[1][i], c2 = planes[2][i], k = planes[3][i];
                    if (_adobeTransform == 2)
                    {
                        // YCCK: convert YCC to (inverted) CMY first.
                        (int r, int g, int b) = YccToRgb(c0, c1, c2);
                        (c0, c1, c2) = (255 - r, 255 - g, 255 - b);
                    }
                    // Adobe stores CMYK inverted, so the stored values are already 255 - ink.
                    uint rr = PixelOps.Div255(c0 * k), gg = PixelOps.Div255(c1 * k), bb = PixelOps.Div255(c2 * k);
                    output[i] = 0xFF000000u | (rr << 16) | (gg << 8) | bb;
                }
                break;
        }
        int ow = w, oh = h;
        pixels = PixelOps.ApplyOrientation(pixels, ref ow, ref oh, _orientation);
        return new ImageFrame(ow, oh, pixels, TimeSpan.Zero);
    }

    private static (int R, int G, int B) YccToRgb(int y, int cb, int cr)
    {
        float fcb = cb - 128f, fcr = cr - 128f;
        int r = (int)MathF.Round(y + (1.402f * fcr));
        int g = (int)MathF.Round(y - (0.344136f * fcb) - (0.714136f * fcr));
        int b = (int)MathF.Round(y + (1.772f * fcb));
        return (Math.Clamp(r, 0, 255), Math.Clamp(g, 0, 255), Math.Clamp(b, 0, 255));
    }

    internal static void YCbCrToBgra(ReadOnlySpan<byte> yPlane, ReadOnlySpan<byte> cbPlane, ReadOnlySpan<byte> crPlane, Span<uint> output)
    {
        int n = output.Length;
        int i = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            var c128 = Vector256.Create(128f);
            var kr = Vector256.Create(1.402f);
            var kgb = Vector256.Create(0.344136f);
            var kgr = Vector256.Create(0.714136f);
            var kb = Vector256.Create(1.772f);
            var half = Vector256.Create(0.5f);
            var zero = Vector256<int>.Zero;
            var max = Vector256.Create(255);
            var alpha = Vector256.Create(unchecked((int)0xFF000000));
            ref byte yr = ref MemoryMarshal.GetReference(yPlane);
            ref byte cbr = ref MemoryMarshal.GetReference(cbPlane);
            ref byte crr = ref MemoryMarshal.GetReference(crPlane);
            ref uint outr = ref MemoryMarshal.GetReference(output);
            for (; i <= n - 8; i += 8)
            {
                Vector256<float> y = Widen8(ref Unsafe.Add(ref yr, i));
                Vector256<float> cb = Widen8(ref Unsafe.Add(ref cbr, i)) - c128;
                Vector256<float> cr = Widen8(ref Unsafe.Add(ref crr, i)) - c128;
                Vector256<int> r = Vector256.ConvertToInt32(Vector256.Floor(y + (kr * cr) + half));
                Vector256<int> g = Vector256.ConvertToInt32(Vector256.Floor(y - (kgb * cb) - (kgr * cr) + half));
                Vector256<int> b = Vector256.ConvertToInt32(Vector256.Floor(y + (kb * cb) + half));
                r = Vector256.Min(Vector256.Max(r, zero), max);
                g = Vector256.Min(Vector256.Max(g, zero), max);
                b = Vector256.Min(Vector256.Max(b, zero), max);
                Vector256<int> packed = alpha | Vector256.ShiftLeft(r, 16) | Vector256.ShiftLeft(g, 8) | b;
                packed.AsUInt32().StoreUnsafe(ref outr, (nuint)i);
            }
        }
        for (; i < n; i++)
        {
            (int r, int g, int b) = YccToRgb(yPlane[i], cbPlane[i], crPlane[i]);
            output[i] = 0xFF000000u | ((uint)r << 16) | ((uint)g << 8) | (uint)b;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Widen8(ref byte source)
    {
        Vector128<byte> bytes = Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<ulong>(ref source)).AsByte();
        Vector128<ushort> shorts = Vector128.WidenLower(bytes);
        Vector256<int> ints = Vector256.Create(Vector128.WidenLower(shorts), Vector128.WidenUpper(shorts)).AsInt32();
        return Vector256.ConvertToSingle(ints);
    }

    /// <summary>Returns the component upsampled to a tightly packed <c>width × height</c> plane.</summary>
    private byte[] Upsample(Component c)
    {
        int w = _width, h = _height;
        int rx = _maxH / c.H, ry = _maxV / c.V;
        int stride = c.BlockStride * 8;
        byte[] src = c.Plane;
        var dst = new byte[w * h];
        if (rx == 1 && ry == 1)
        {
            for (int y = 0; y < h; y++)
            {
                src.AsSpan(y * stride, w).CopyTo(dst.AsSpan(y * w));
            }
            return dst;
        }
        int cw = c.Width, ch = c.Height;
        Span<byte> wide = rx == 2 ? new byte[cw * 2] : default;
        for (int y = 0; y < h; y++)
        {
            Span<byte> outRow = dst.AsSpan(y * w, w);
            int sy = y / ry;
            if (rx == 2 && ry == 1)
            {
                FancyH2(src.AsSpan(Math.Min(sy, ch - 1) * stride, cw), wide);
                wide[..w].CopyTo(outRow);
            }
            else if (rx == 2 && ry == 2)
            {
                // Triangle filter: the nearer source row weighs 3, the farther 1.
                int near = Math.Min(sy, ch - 1);
                int far = (y & 1) == 0 ? Math.Max(near - 1, 0) : Math.Min(near + 1, ch - 1);
                FancyH2V2(src.AsSpan(near * stride, cw), src.AsSpan(far * stride, cw), wide);
                wide[..w].CopyTo(outRow);
            }
            else if (rx == 1 && ry == 2)
            {
                int near = Math.Min(sy, ch - 1);
                int far = (y & 1) == 0 ? Math.Max(near - 1, 0) : Math.Min(near + 1, ch - 1);
                ReadOnlySpan<byte> a = src.AsSpan(near * stride, cw), b = src.AsSpan(far * stride, cw);
                int bias = (y & 1) == 0 ? 1 : 2;
                for (int x = 0; x < w; x++)
                {
                    outRow[x] = (byte)(((a[x] * 3) + b[x] + bias) >> 2);
                }
            }
            else
            {
                ReadOnlySpan<byte> row = src.AsSpan(Math.Min(sy, ch - 1) * stride, stride);
                for (int x = 0; x < w; x++)
                {
                    outRow[x] = row[Math.Min(x / rx, cw - 1)];
                }
            }
        }
        return dst;
    }

    private static void FancyH2(ReadOnlySpan<byte> input, Span<byte> output)
    {
        int n = input.Length;
        if (n == 1)
        {
            output[0] = output[1] = input[0];
            return;
        }
        output[0] = input[0];
        output[1] = (byte)(((input[0] * 3) + input[1] + 2) >> 2);
        for (int i = 1; i < n - 1; i++)
        {
            int v = input[i] * 3;
            output[2 * i] = (byte)((v + input[i - 1] + 1) >> 2);
            output[(2 * i) + 1] = (byte)((v + input[i + 1] + 2) >> 2);
        }
        output[(2 * n) - 2] = (byte)(((input[n - 1] * 3) + input[n - 2] + 1) >> 2);
        output[(2 * n) - 1] = input[n - 1];
    }

    private static void FancyH2V2(ReadOnlySpan<byte> near, ReadOnlySpan<byte> far, Span<byte> output)
    {
        int n = near.Length;
        int thisSum = (near[0] * 3) + far[0];
        if (n == 1)
        {
            output[0] = (byte)(((thisSum * 4) + 8) >> 4);
            output[1] = (byte)(((thisSum * 4) + 7) >> 4);
            return;
        }
        int nextSum = (near[1] * 3) + far[1];
        output[0] = (byte)(((thisSum * 4) + 8) >> 4);
        output[1] = (byte)(((thisSum * 3) + nextSum + 7) >> 4);
        int lastSum = thisSum;
        thisSum = nextSum;
        for (int i = 1; i < n - 1; i++)
        {
            nextSum = (near[i + 1] * 3) + far[i + 1];
            output[2 * i] = (byte)(((thisSum * 3) + lastSum + 8) >> 4);
            output[(2 * i) + 1] = (byte)(((thisSum * 3) + nextSum + 7) >> 4);
            lastSum = thisSum;
            thisSum = nextSum;
        }
        output[(2 * n) - 2] = (byte)(((thisSum * 3) + lastSum + 8) >> 4);
        output[(2 * n) - 1] = (byte)(((thisSum * 4) + 7) >> 4);
    }
}
