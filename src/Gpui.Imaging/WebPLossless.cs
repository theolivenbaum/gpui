using System.Buffers.Binary;
using System.Numerics;

namespace Gpui.Imaging;

/// <summary>
/// Decoder for lossless WebP (VP8L) bitstreams, after RFC 9649 and the <c>image-webp</c> crate
/// GPUI's <c>image</c> dependency uses. Produces straight-alpha ARGB pixels (<c>0xAARRGGBB</c>).
/// </summary>
internal sealed class WebPLossless
{
    private const int NumLiteralCodes = 256;
    private const int NumLengthCodes = 24;
    private const int NumDistanceCodes = 40;
    private const int CodeLengthCodes = 19;

    private static ReadOnlySpan<byte> CodeLengthCodeOrder => [17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];

    /// <summary>(x, y) offsets of the 120 short distance codes, interleaved.</summary>
    private static ReadOnlySpan<sbyte> DistanceMap =>
    [
        0, 1, 1, 0, 1, 1, -1, 1, 0, 2, 2, 0, 1, 2, -1, 2,
        2, 1, -2, 1, 2, 2, -2, 2, 0, 3, 3, 0, 1, 3, -1, 3,
        3, 1, -3, 1, 2, 3, -2, 3, 3, 2, -3, 2, 0, 4, 4, 0,
        1, 4, -1, 4, 4, 1, -4, 1, 3, 3, -3, 3, 2, 4, -2, 4,
        4, 2, -4, 2, 0, 5, 3, 4, -3, 4, 4, 3, -4, 3, 5, 0,
        1, 5, -1, 5, 5, 1, -5, 1, 2, 5, -2, 5, 5, 2, -5, 2,
        4, 4, -4, 4, 3, 5, -3, 5, 5, 3, -5, 3, 0, 6, 6, 0,
        1, 6, -1, 6, 6, 1, -6, 1, 2, 6, -2, 6, 6, 2, -6, 2,
        4, 5, -4, 5, 5, 4, -5, 4, 3, 6, -3, 6, 6, 3, -6, 3,
        0, 7, 7, 0, 1, 7, -1, 7, 5, 5, -5, 5, 7, 1, -7, 1,
        4, 6, -4, 6, 6, 4, -6, 4, 2, 7, -2, 7, 7, 2, -7, 2,
        3, 7, -3, 7, 7, 3, -7, 3, 5, 6, -5, 6, 6, 5, -6, 5,
        8, 0, 4, 7, -4, 7, 7, 4, -7, 4, 8, 1, 8, 2, 6, 6,
        -6, 6, 8, 3, 5, 7, -5, 7, 7, 5, -7, 5, 8, 4, 6, 7,
        -6, 7, 7, 6, -7, 6, 8, 5, 7, 7, -7, 7, 8, 6, 8, 7,
    ];

    private readonly BitReader _bits;
    private readonly ImageDecodeLimits _limits;
    private readonly List<Transform> _transforms = [];
    private int _width;
    private int _height;

    private WebPLossless(ReadOnlySpan<byte> data, ImageDecodeLimits limits)
    {
        _bits = new BitReader(data.ToArray());
        _limits = limits;
    }

    private enum TransformKind
    {
        Predictor = 0,
        Color = 1,
        SubtractGreen = 2,
        ColorIndexing = 3,
    }

    private sealed record Transform(TransformKind Kind, int SizeBits, uint[] Data, int XSize);

    /// <summary>Decodes a VP8L chunk (with its header).</summary>
    public static uint[] Decode(ReadOnlySpan<byte> data, ImageDecodeLimits limits, out int width, out int height)
    {
        var decoder = new WebPLossless(data, limits);
        if (decoder._bits.ReadBits(8) != 0x2f)
        {
            throw new ImageFormatException("Invalid VP8L signature.");
        }
        width = (int)decoder._bits.ReadBits(14) + 1;
        height = (int)decoder._bits.ReadBits(14) + 1;
        _ = decoder._bits.ReadBits(1); // alpha hint
        if (decoder._bits.ReadBits(3) != 0)
        {
            throw new ImageFormatException("Unsupported VP8L version.");
        }
        return decoder.DecodeImage(width, height);
    }

    /// <summary>Decodes a headerless VP8L stream of known size (ALPH chunks).</summary>
    public static uint[] DecodeImplicit(ReadOnlySpan<byte> data, int width, int height, ImageDecodeLimits limits) =>
        new WebPLossless(data, limits).DecodeImage(width, height);

    private uint[] DecodeImage(int width, int height)
    {
        _limits.CheckImage(width, height);
        _width = width;
        _height = height;
        int xsize = ReadTransforms();
        uint[] pixels = new uint[Math.Max(xsize, width) * height];
        DecodeImageStream(xsize, height, isArgbImage: true, pixels);
        int currentWidth = xsize;
        for (int i = _transforms.Count - 1; i >= 0; i--)
        {
            Transform transform = _transforms[i];
            switch (transform.Kind)
            {
                case TransformKind.Predictor:
                    ApplyPredictor(pixels, currentWidth, height, transform.SizeBits, transform.Data);
                    break;
                case TransformKind.Color:
                    ApplyColorTransform(pixels, currentWidth, height, transform.SizeBits, transform.Data);
                    break;
                case TransformKind.SubtractGreen:
                    ApplySubtractGreen(pixels, currentWidth * height);
                    break;
                case TransformKind.ColorIndexing:
                    ApplyColorIndexing(pixels, transform.XSize, width, height, transform.SizeBits, transform.Data);
                    currentWidth = width;
                    break;
            }
        }
        if (currentWidth != width || pixels.Length != width * height)
        {
            Array.Resize(ref pixels, width * height);
        }
        return pixels;
    }

    private static int SubsampleSize(int size, int bits) => (size + (1 << bits) - 1) >> bits;

    private int ReadTransforms()
    {
        int xsize = _width;
        int seen = 0;
        while (_bits.ReadBits(1) == 1)
        {
            var kind = (TransformKind)_bits.ReadBits(2);
            if ((seen & (1 << (int)kind)) != 0)
            {
                throw new ImageFormatException("A VP8L transform appears twice.");
            }
            seen |= 1 << (int)kind;
            switch (kind)
            {
                case TransformKind.Predictor:
                case TransformKind.Color:
                {
                    int sizeBits = (int)_bits.ReadBits(3) + 2;
                    int bw = SubsampleSize(xsize, sizeBits), bh = SubsampleSize(_height, sizeBits);
                    uint[] data = new uint[bw * bh];
                    DecodeImageStream(bw, bh, isArgbImage: false, data);
                    _transforms.Add(new Transform(kind, sizeBits, data, xsize));
                    break;
                }
                case TransformKind.SubtractGreen:
                    _transforms.Add(new Transform(kind, 0, [], xsize));
                    break;
                case TransformKind.ColorIndexing:
                {
                    int tableSize = (int)_bits.ReadBits(8) + 1;
                    uint[] table = new uint[tableSize];
                    DecodeImageStream(tableSize, 1, isArgbImage: false, table);
                    // The palette is delta-coded per channel.
                    for (int i = 1; i < tableSize; i++)
                    {
                        table[i] = AddPixels(table[i], table[i - 1]);
                    }
                    int bits = tableSize <= 2 ? 3 : tableSize <= 4 ? 2 : tableSize <= 16 ? 1 : 0;
                    xsize = SubsampleSize(xsize, bits);
                    _transforms.Add(new Transform(kind, bits, table, xsize));
                    break;
                }
            }
        }
        return xsize;
    }

    private void DecodeImageStream(int xsize, int ysize, bool isArgbImage, Span<uint> output)
    {
        int cacheBits = 0;
        if (_bits.ReadBits(1) == 1)
        {
            cacheBits = (int)_bits.ReadBits(4);
            if (cacheBits is < 1 or > 11)
            {
                throw new ImageFormatException("Invalid VP8L color cache size.");
            }
        }
        HuffmanInfo info = ReadHuffmanCodes(isArgbImage, xsize, ysize, cacheBits);
        DecodeImageData(xsize, ysize, info, cacheBits, output);
    }

    private sealed class HuffmanInfo
    {
        public int Bits;
        public int XSize;
        public int Mask;
        public ushort[] Image = [];
        public HuffmanTree[][] Groups = [];

        public HuffmanTree[] GroupAt(int x, int y) =>
            Bits == 0 ? Groups[0] : Groups[Image[((y >> Bits) * XSize) + (x >> Bits)]];
    }

    private HuffmanInfo ReadHuffmanCodes(bool readMeta, int xsize, int ysize, int cacheBits)
    {
        var info = new HuffmanInfo { XSize = 1, Mask = -1 };
        int groups = 1;
        if (readMeta && _bits.ReadBits(1) == 1)
        {
            info.Bits = (int)_bits.ReadBits(3) + 2;
            info.XSize = SubsampleSize(xsize, info.Bits);
            int hy = SubsampleSize(ysize, info.Bits);
            uint[] entropy = new uint[info.XSize * hy];
            DecodeImageStream(info.XSize, hy, isArgbImage: false, entropy);
            info.Image = new ushort[entropy.Length];
            for (int i = 0; i < entropy.Length; i++)
            {
                int code = (int)((entropy[i] >> 8) & 0xFFFF);
                info.Image[i] = (ushort)code;
                groups = Math.Max(groups, code + 1);
            }
            info.Mask = (1 << info.Bits) - 1;
        }
        info.Groups = new HuffmanTree[groups][];
        for (int g = 0; g < groups; g++)
        {
            var group = new HuffmanTree[5];
            for (int j = 0; j < 5; j++)
            {
                int alphabet = j switch
                {
                    0 => NumLiteralCodes + NumLengthCodes + (cacheBits > 0 ? 1 << cacheBits : 0),
                    4 => NumDistanceCodes,
                    _ => 256,
                };
                group[j] = ReadHuffmanCode(alphabet);
            }
            info.Groups[g] = group;
        }
        return info;
    }

    private HuffmanTree ReadHuffmanCode(int alphabetSize)
    {
        if (_bits.ReadBits(1) == 1)
        {
            // Simple code: one or two symbols.
            int count = (int)_bits.ReadBits(1) + 1;
            int firstBits = _bits.ReadBits(1) == 1 ? 8 : 1;
            int zero = (int)_bits.ReadBits(firstBits);
            if (zero >= alphabetSize)
            {
                throw new ImageFormatException("Invalid VP8L Huffman symbol.");
            }
            if (count == 1)
            {
                return HuffmanTree.Single(zero);
            }
            int one = (int)_bits.ReadBits(8);
            if (one >= alphabetSize)
            {
                throw new ImageFormatException("Invalid VP8L Huffman symbol.");
            }
            // Bit 0 reads the first symbol and bit 1 the second, whatever their order.
            return HuffmanTree.Two(zero, one);
        }

        byte[] codeLengthCodeLengths = new byte[CodeLengthCodes];
        int numCodes = 4 + (int)_bits.ReadBits(4);
        for (int i = 0; i < numCodes; i++)
        {
            codeLengthCodeLengths[CodeLengthCodeOrder[i]] = (byte)_bits.ReadBits(3);
        }
        HuffmanTree lengthTree = HuffmanTree.Build(codeLengthCodeLengths);

        int maxSymbol = alphabetSize;
        if (_bits.ReadBits(1) == 1)
        {
            int lengthBits = 2 + (2 * (int)_bits.ReadBits(3));
            maxSymbol = 2 + (int)_bits.ReadBits(lengthBits);
            if (maxSymbol > alphabetSize)
            {
                throw new ImageFormatException("Invalid VP8L code length count.");
            }
        }

        byte[] codeLengths = new byte[alphabetSize];
        int previous = 8;
        int symbol = 0;
        while (symbol < alphabetSize)
        {
            if (maxSymbol-- == 0)
            {
                break;
            }
            int code = lengthTree.ReadSymbol(_bits);
            if (code < 16)
            {
                codeLengths[symbol++] = (byte)code;
                if (code != 0)
                {
                    previous = code;
                }
                continue;
            }
            (int extraBits, int offset) = code switch
            {
                16 => (2, 3),
                17 => (3, 3),
                18 => (7, 11),
                _ => throw new ImageFormatException("Invalid VP8L code length code."),
            };
            int repeat = (int)_bits.ReadBits(extraBits) + offset;
            if (symbol + repeat > alphabetSize)
            {
                throw new ImageFormatException("VP8L code lengths overflow the alphabet.");
            }
            byte length = code == 16 ? (byte)previous : (byte)0;
            codeLengths.AsSpan(symbol, repeat).Fill(length);
            symbol += repeat;
        }
        return HuffmanTree.Build(codeLengths);
    }

    private void DecodeImageData(int width, int height, HuffmanInfo info, int cacheBits, Span<uint> data)
    {
        int total = width * height;
        uint[]? cache = cacheBits > 0 ? new uint[1 << cacheBits] : null;
        int cacheShift = 32 - cacheBits;
        int index = 0;
        int nextBlockStart = 0;
        HuffmanTree[] group = info.GroupAt(0, 0);
        int lastCached = 0;
        while (index < total)
        {
            if (index >= nextBlockStart)
            {
                int bx = index % width, by = index / width;
                nextBlockStart = Math.Min(bx | info.Mask, width - 1) + (by * width) + 1;
                group = info.GroupAt(bx, by);
            }
            int code = group[0].ReadSymbol(_bits);
            if (code < NumLiteralCodes)
            {
                int red = group[1].ReadSymbol(_bits);
                int blue = group[2].ReadSymbol(_bits);
                int alpha = group[3].ReadSymbol(_bits);
                data[index++] = ((uint)alpha << 24) | ((uint)red << 16) | ((uint)code << 8) | (uint)blue;
            }
            else if (code < NumLiteralCodes + NumLengthCodes)
            {
                int length = CopyDistance(code - NumLiteralCodes);
                int distSymbol = group[4].ReadSymbol(_bits);
                int dist = PlaneCodeToDistance(width, CopyDistance(distSymbol));
                if (index < dist || total - index < length)
                {
                    throw new ImageFormatException("Invalid VP8L backward reference.");
                }
                for (int i = 0; i < length; i++)
                {
                    data[index + i] = data[index + i - dist];
                }
                index += length;
                if (index < total && index >= nextBlockStart)
                {
                    // The group may change inside a copy; it is looked up again at the next pixel.
                }
            }
            else
            {
                if (cache is null)
                {
                    throw new ImageFormatException("VP8L color cache code without a cache.");
                }
                int key = code - (NumLiteralCodes + NumLengthCodes);
                if (key >= cache.Length)
                {
                    throw new ImageFormatException("Invalid VP8L color cache index.");
                }
                // Pixels before this one must be in the cache before it is read.
                for (; lastCached < index; lastCached++)
                {
                    cache[(0x1e35a7bd * data[lastCached]) >> cacheShift] = data[lastCached];
                }
                data[index++] = cache[key];
            }
            if (cache is not null)
            {
                for (; lastCached < index; lastCached++)
                {
                    cache[(0x1e35a7bd * data[lastCached]) >> cacheShift] = data[lastCached];
                }
            }
        }
    }

    private int CopyDistance(int prefix)
    {
        if (prefix < 4)
        {
            return prefix + 1;
        }
        int extraBits = (prefix - 2) >> 1;
        int offset = (2 + (prefix & 1)) << extraBits;
        return offset + (int)_bits.ReadBits(extraBits) + 1;
    }

    private static int PlaneCodeToDistance(int xsize, int planeCode)
    {
        if (planeCode > 120)
        {
            return planeCode - 120;
        }
        int x = DistanceMap[(planeCode - 1) * 2], y = DistanceMap[((planeCode - 1) * 2) + 1];
        return Math.Max(1, x + (y * xsize));
    }

    // ---- Transforms ------------------------------------------------------------------------

    private static uint AddPixels(uint a, uint b)
    {
        uint alphaGreen = (a & 0xFF00FF00u) + (b & 0xFF00FF00u);
        uint redBlue = (a & 0x00FF00FFu) + (b & 0x00FF00FFu);
        return (alphaGreen & 0xFF00FF00u) | (redBlue & 0x00FF00FFu);
    }

    private static uint Average2(uint a, uint b) => (((a ^ b) & 0xFEFEFEFEu) >> 1) + (a & b);

    private static int Channel(uint p, int shift) => (int)((p >> shift) & 0xFF);

    private static uint Select(uint left, uint top, uint topLeft)
    {
        int predictLeft = 0, predictTop = 0;
        for (int shift = 0; shift < 32; shift += 8)
        {
            predictLeft += Math.Abs(Channel(top, shift) - Channel(topLeft, shift));
            predictTop += Math.Abs(Channel(left, shift) - Channel(topLeft, shift));
        }
        return predictLeft < predictTop ? left : top;
    }

    private static uint ClampAddSubtractFull(uint a, uint b, uint c)
    {
        uint result = 0;
        for (int shift = 0; shift < 32; shift += 8)
        {
            result |= (uint)Math.Clamp(Channel(a, shift) + Channel(b, shift) - Channel(c, shift), 0, 255) << shift;
        }
        return result;
    }

    private static uint ClampAddSubtractHalf(uint a, uint b)
    {
        uint result = 0;
        for (int shift = 0; shift < 32; shift += 8)
        {
            int ca = Channel(a, shift);
            result |= (uint)Math.Clamp(ca + ((ca - Channel(b, shift)) / 2), 0, 255) << shift;
        }
        return result;
    }

    private static uint Predict(int mode, uint left, uint top, uint topRight, uint topLeft) => mode switch
    {
        0 => 0xFF000000u,
        1 => left,
        2 => top,
        3 => topRight,
        4 => topLeft,
        5 => Average2(Average2(left, topRight), top),
        6 => Average2(left, topLeft),
        7 => Average2(left, top),
        8 => Average2(topLeft, top),
        9 => Average2(top, topRight),
        10 => Average2(Average2(left, topLeft), Average2(top, topRight)),
        11 => Select(left, top, topLeft),
        12 => ClampAddSubtractFull(left, top, topLeft),
        13 => ClampAddSubtractHalf(Average2(left, top), topLeft),
        _ => 0, // 14 and 15 behave as 0 + black alpha in libwebp; the spec leaves them unused
    };

    private static void ApplyPredictor(uint[] pixels, int width, int height, int sizeBits, uint[] data)
    {
        int blocksWide = SubsampleSize(width, sizeBits);
        // Top-left pixel: black; top row: left; left column: top.
        pixels[0] = AddPixels(pixels[0], 0xFF000000u);
        for (int x = 1; x < width; x++)
        {
            pixels[x] = AddPixels(pixels[x], pixels[x - 1]);
        }
        for (int y = 1; y < height; y++)
        {
            int row = y * width;
            pixels[row] = AddPixels(pixels[row], pixels[row - width]);
            int blockRow = (y >> sizeBits) * blocksWide;
            for (int x = 1; x < width; x++)
            {
                int mode = (int)((data[blockRow + (x >> sizeBits)] >> 8) & 0xF);
                int i = row + x;
                // The top-right of the last pixel in a row is the first pixel of the current row,
                // which is where the flat index lands.
                uint prediction = Predict(mode, pixels[i - 1], pixels[i - width], pixels[i - width + 1], pixels[i - width - 1]);
                pixels[i] = AddPixels(pixels[i], prediction);
            }
        }
    }

    private static int ColorTransformDelta(sbyte t, sbyte c) => (t * c) >> 5;

    private static void ApplyColorTransform(uint[] pixels, int width, int height, int sizeBits, uint[] data)
    {
        int blocksWide = SubsampleSize(width, sizeBits);
        for (int y = 0; y < height; y++)
        {
            int blockRow = (y >> sizeBits) * blocksWide;
            for (int x = 0; x < width; x++)
            {
                uint element = data[blockRow + (x >> sizeBits)];
                sbyte greenToRed = (sbyte)(element & 0xFF);
                sbyte greenToBlue = (sbyte)((element >> 8) & 0xFF);
                sbyte redToBlue = (sbyte)((element >> 16) & 0xFF);
                int i = (y * width) + x;
                uint p = pixels[i];
                sbyte green = (sbyte)((p >> 8) & 0xFF);
                int red = (int)((p >> 16) & 0xFF) + ColorTransformDelta(greenToRed, green);
                int blue = (int)(p & 0xFF) + ColorTransformDelta(greenToBlue, green) + ColorTransformDelta(redToBlue, (sbyte)red);
                pixels[i] = (p & 0xFF00FF00u) | ((uint)(red & 0xFF) << 16) | (uint)(blue & 0xFF);
            }
        }
    }

    private static void ApplySubtractGreen(uint[] pixels, int count)
    {
        for (int i = 0; i < count; i++)
        {
            uint p = pixels[i];
            uint green = (p >> 8) & 0xFF;
            uint redBlue = (p & 0x00FF00FFu) + ((green << 16) | green);
            pixels[i] = (p & 0xFF00FF00u) | (redBlue & 0x00FF00FFu);
        }
    }

    /// <summary>Expands palette indices (packed several per pixel when the palette is small) into colors, in place.</summary>
    private static void ApplyColorIndexing(uint[] pixels, int packedWidth, int width, int height, int bits, uint[] table)
    {
        int perPixel = 1 << bits;
        int bitsPerIndex = 8 >> bits;
        uint mask = (1u << bitsPerIndex) - 1;
        // Rows expand from packedWidth to width; go bottom-up so unexpanded rows aren't overwritten.
        for (int y = height - 1; y >= 0; y--)
        {
            for (int x = width - 1; x >= 0; x--)
            {
                uint packed = pixels[(y * packedWidth) + (x >> bits)];
                int index = (int)(((packed >> 8) >> ((x & (perPixel - 1)) * bitsPerIndex)) & (bits == 0 ? 0xFF : mask));
                pixels[(y * width) + x] = index < table.Length ? table[index] : 0;
            }
        }
    }

    // ---- Bits and codes --------------------------------------------------------------------

    /// <summary>Reads VP8L's least-significant-bit-first bitstream; past the end it reads zeros.</summary>
    private sealed class BitReader(byte[] data)
    {
        private ulong _buffer;
        private int _count;
        private int _position;

        public bool PastEnd => _position >= data.Length && _count < 0;

        private void Fill()
        {
            while (_count <= 56)
            {
                if (_position + 8 <= data.Length && _count == 0)
                {
                    _buffer = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(_position));
                    _position += 7;
                    _buffer &= 0x00FF_FFFF_FFFF_FFFFul;
                    _count = 56;
                    return;
                }
                ulong next = _position < data.Length ? data[_position] : 0ul;
                _position++;
                _buffer |= next << _count;
                _count += 8;
            }
        }

        public uint Peek(int bits)
        {
            if (_count < bits)
            {
                Fill();
            }
            return (uint)(_buffer & ((1ul << bits) - 1));
        }

        public void Skip(int bits)
        {
            if (_count < bits)
            {
                Fill();
            }
            _buffer >>= bits;
            _count -= bits;
            if (_position > data.Length + 8)
            {
                throw new ImageFormatException("Truncated VP8L data.");
            }
        }

        public uint ReadBits(int bits)
        {
            if (bits == 0)
            {
                return 0;
            }
            uint value = Peek(bits);
            Skip(bits);
            return value;
        }
    }

    /// <summary>A canonical Huffman code: an 8-bit lookup table, then a bit-by-bit walk for longer codes.</summary>
    private sealed class HuffmanTree
    {
        private const int TableBits = 8;
        private readonly int _single = -1;
        private readonly short[] _table = [];       // symbol | length << 12 for codes up to TableBits
        private readonly int[] _firstCode = [];     // canonical code of the first symbol of each length
        private readonly int[] _firstIndex = [];    // index into _sorted of that symbol
        private readonly int[] _counts = [];
        private readonly short[] _sorted = [];
        private readonly int _maxLength;

        private HuffmanTree(int single) => _single = single;

        private HuffmanTree(short[] table, int[] firstCode, int[] firstIndex, int[] counts, short[] sorted, int maxLength)
        {
            _table = table;
            _firstCode = firstCode;
            _firstIndex = firstIndex;
            _counts = counts;
            _sorted = sorted;
            _maxLength = maxLength;
        }

        public static HuffmanTree Single(int symbol) => new(symbol);

        public static HuffmanTree Two(int zero, int one)
        {
            short[] table = new short[1 << TableBits];
            for (int i = 0; i < table.Length; i++)
            {
                table[i] = (short)(((i & 1) == 0 ? zero : one) | (1 << 12));
            }
            return new HuffmanTree(table, new int[16], new int[16], new int[16], [], 1);
        }

        public static HuffmanTree Build(ReadOnlySpan<byte> lengths)
        {
            int[] counts = new int[16];
            int symbols = 0, lastSymbol = 0;
            for (int s = 0; s < lengths.Length; s++)
            {
                if (lengths[s] > 15)
                {
                    throw new ImageFormatException("Invalid VP8L code length.");
                }
                counts[lengths[s]]++;
                if (lengths[s] != 0)
                {
                    symbols++;
                    lastSymbol = s;
                }
            }
            if (symbols == 0)
            {
                throw new ImageFormatException("Empty VP8L Huffman code.");
            }
            if (symbols == 1)
            {
                return Single(lastSymbol);
            }
            counts[0] = 0;
            int maxLength = 15;
            while (counts[maxLength] == 0)
            {
                maxLength--;
            }
            // The code must be complete.
            long space = 0;
            for (int len = 1; len <= maxLength; len++)
            {
                space += (long)counts[len] << (maxLength - len);
            }
            if (space != 1L << maxLength)
            {
                throw new ImageFormatException("Incomplete VP8L Huffman code.");
            }
            int[] firstCode = new int[16], firstIndex = new int[16];
            int code = 0, index = 0;
            for (int len = 1; len <= 15; len++)
            {
                firstCode[len] = code;
                firstIndex[len] = index;
                code = (code + counts[len]) << 1;
                index += counts[len];
            }
            short[] sorted = new short[symbols];
            int[] next = (int[])firstIndex.Clone();
            for (int s = 0; s < lengths.Length; s++)
            {
                if (lengths[s] != 0)
                {
                    sorted[next[lengths[s]]++] = (short)s;
                }
            }
            // Table entries: codes are read most-significant bit first but stored bit-reversed.
            short[] table = new short[1 << TableBits];
            table.AsSpan().Fill(-1);
            int[] nextCode = (int[])firstCode.Clone();
            for (int s = 0; s < lengths.Length; s++)
            {
                int len = lengths[s];
                if (len == 0)
                {
                    continue;
                }
                int symbolCode = nextCode[len]++;
                if (len > TableBits)
                {
                    continue;
                }
                int reversed = (int)(BitReverse((uint)symbolCode) >> (32 - len));
                for (int fill = reversed; fill < table.Length; fill += 1 << len)
                {
                    table[fill] = (short)(s | (len << 12));
                }
            }
            return new HuffmanTree(table, firstCode, firstIndex, counts, sorted, maxLength);
        }

        private static uint BitReverse(uint v)
        {
            v = ((v >> 1) & 0x55555555u) | ((v & 0x55555555u) << 1);
            v = ((v >> 2) & 0x33333333u) | ((v & 0x33333333u) << 2);
            v = ((v >> 4) & 0x0F0F0F0Fu) | ((v & 0x0F0F0F0Fu) << 4);
            v = ((v >> 8) & 0x00FF00FFu) | ((v & 0x00FF00FFu) << 8);
            return BitOperations.RotateLeft(v, 16);
        }

        public int ReadSymbol(BitReader bits)
        {
            if (_single >= 0)
            {
                return _single;
            }
            int entry = _table[bits.Peek(TableBits)];
            if (entry >= 0)
            {
                bits.Skip(entry >> 12);
                return entry & 0xFFF;
            }
            // Longer code: walk canonical codes one bit at a time.
            int code = 0;
            for (int len = 1; len <= _maxLength; len++)
            {
                code |= (int)bits.ReadBits(1);
                int offset = code - _firstCode[len];
                if (offset >= 0 && offset < _counts[len])
                {
                    return _sorted[_firstIndex[len] + offset];
                }
                code <<= 1;
            }
            throw new ImageFormatException("Invalid VP8L Huffman code.");
        }
    }
}
