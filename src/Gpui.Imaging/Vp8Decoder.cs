using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Gpui.Imaging;

/// <summary>
/// Decoder for lossy WebP (VP8 key frames, RFC 6386), ported from the <c>image-webp</c> crate GPUI's
/// <c>image</c> dependency uses: boolean entropy decoding, intra prediction, dequantized inverse
/// DCT/WHT, the normal and simple loop filters, and libwebp's "fancy" chroma upsampling.
/// </summary>
internal sealed class Vp8Decoder
{
    private const int MaxSegments = 4;

    // Luma prediction modes (whole macroblock) and sub-block modes, as numbered by the trees.
    private const int DcPred = 0, VPred = 1, HPred = 2, TmPred = 3, BPred = 4;
    private const int BDcPred = 0, BTmPred = 1, BVePred = 2, BHePred = 3, BLdPred = 4, BRdPred = 5, BVrPred = 6, BVlPred = 7, BHdPred = 8, BHuPred = 9;

    private const int DctEob = 11;
    private const int Dct0 = 0;

    private const int PlaneYAfterY2 = 0, PlaneY2 = 1, PlaneChroma = 2, PlaneYWithDc = 3;

    private readonly ReadOnlyMemory<byte> _data;
    private BoolDecoder _header;
    private BoolDecoder[] _partitions = [];

    private int _width, _height, _mbWidth, _mbHeight;
    private byte[] _y = [], _u = [], _v = [];

    private bool _segmentsEnabled, _segmentsUpdateMap;
    private readonly Segment[] _segments = new Segment[MaxSegments];
    private readonly byte[] _segmentProbs = [255, 255, 255];
    private bool _simpleFilter;
    private int _filterLevel, _sharpness;
    private bool _filterAdjustments;
    private readonly int[] _refDelta = new int[4], _modeDelta = new int[4];
    private readonly byte[] _coeffProbs = Vp8Tables.CoeffProbs.ToArray();
    private int _probSkipFalse = -1;

    private struct Segment
    {
        public int YDc, YAc, Y2Dc, Y2Ac, UvDc, UvAc;
        public bool DeltaValues;
        public int QuantizerLevel, LoopFilterLevel;
    }

    private struct MacroBlock
    {
        public byte LumaMode, ChromaMode, SegmentId;
        public bool CoeffsSkipped, NonZeroDct;
    }

    // Per macroblock column (top) and the current row (left): sub-block modes and non-zero contexts.
    private byte[] _topModes = [];
    private readonly byte[] _leftModes = new byte[4];
    private byte[] _topComplexity = [];
    private readonly byte[] _leftComplexity = new byte[9];

    private byte[] _topBorderY = [], _topBorderU = [], _topBorderV = [];
    private readonly byte[] _leftBorderY = new byte[17], _leftBorderU = new byte[9], _leftBorderV = new byte[9];

    private Vp8Decoder(ReadOnlyMemory<byte> data) => _data = data;

    /// <summary>A decoder with the normal loop filter and no frame, for testing <see cref="EdgeFilter"/>.</summary>
    internal static Vp8Decoder ForFilterTests() => new(default);

    public int Width => _width;

    public int Height => _height;

    /// <summary>Decodes a VP8 chunk into straight RGBA (alpha 255), <c>width * height * 4</c> bytes.</summary>
    public static byte[] DecodeRgba(ReadOnlyMemory<byte> data, ImageDecodeLimits limits, out int width, out int height)
    {
        var decoder = new Vp8Decoder(data);
        decoder.DecodeFrame(limits);
        width = decoder._width;
        height = decoder._height;
        return decoder.ToRgba();
    }

    private void DecodeFrame(ImageDecodeLimits limits)
    {
        ReadOnlySpan<byte> data = _data.Span;
        if (data.Length < 10)
        {
            throw new ImageFormatException("Truncated VP8 frame header.");
        }
        uint tag = (uint)(data[0] | (data[1] << 8) | (data[2] << 16));
        if ((tag & 1) != 0)
        {
            throw new ImageFormatException("VP8 inter frames are not supported in WebP.");
        }
        int firstPartitionSize = (int)(tag >> 5);
        if (data[3] != 0x9d || data[4] != 0x01 || data[5] != 0x2a)
        {
            throw new ImageFormatException("Invalid VP8 start code.");
        }
        _width = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]) & 0x3FFF;
        _height = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]) & 0x3FFF;
        limits.CheckImage(_width, _height);
        _mbWidth = (_width + 15) / 16;
        _mbHeight = (_height + 15) / 16;
        _y = new byte[_mbWidth * 16 * _mbHeight * 16];
        _u = new byte[_mbWidth * 8 * _mbHeight * 8];
        _v = new byte[_mbWidth * 8 * _mbHeight * 8];
        _topModes = new byte[_mbWidth * 4];
        _topComplexity = new byte[_mbWidth * 9];
        _topBorderY = new byte[(_mbWidth * 16) + 4 + 16];
        _topBorderU = new byte[_mbWidth * 8];
        _topBorderV = new byte[_mbWidth * 8];
        _topBorderY.AsSpan().Fill(127);
        _topBorderU.AsSpan().Fill(127);
        _topBorderV.AsSpan().Fill(127);

        int offset = 10;
        if (offset + firstPartitionSize > data.Length)
        {
            throw new ImageFormatException("Truncated VP8 first partition.");
        }
        _header = new BoolDecoder(_data.Slice(offset, firstPartitionSize));
        offset += firstPartitionSize;
        ReadFrameHeader(offset);

        var macroblocks = new MacroBlock[_mbWidth * _mbHeight];
        int[] blocks = new int[384];
        for (int mby = 0; mby < _mbHeight; mby++)
        {
            ref BoolDecoder partition = ref _partitions[mby % _partitions.Length];
            _leftModes.AsSpan().Clear();
            _leftComplexity.AsSpan().Clear();
            _leftBorderY.AsSpan().Fill(129);
            _leftBorderU.AsSpan().Fill(129);
            _leftBorderV.AsSpan().Fill(129);
            for (int mbx = 0; mbx < _mbWidth; mbx++)
            {
                MacroBlock mb = ReadMacroBlockHeader(mbx, out byte[] bpred);
                blocks.AsSpan().Clear();
                if (!mb.CoeffsSkipped)
                {
                    ReadResidualData(ref mb, mbx, ref partition, blocks);
                }
                else
                {
                    if (mb.LumaMode != BPred)
                    {
                        _leftComplexity[0] = 0;
                        _topComplexity[mbx * 9] = 0;
                    }
                    for (int i = 1; i < 9; i++)
                    {
                        _leftComplexity[i] = 0;
                        _topComplexity[(mbx * 9) + i] = 0;
                    }
                }
                PredictLuma(mbx, mby, mb, bpred, blocks);
                PredictChroma(mbx, mby, mb, blocks);
                macroblocks[(mby * _mbWidth) + mbx] = mb;
            }
        }
        for (int mby = 0; mby < _mbHeight; mby++)
        {
            for (int mbx = 0; mbx < _mbWidth; mbx++)
            {
                LoopFilter(mbx, mby, macroblocks[(mby * _mbWidth) + mbx]);
            }
        }
    }

    // ---- Headers ---------------------------------------------------------------------------

    private void ReadFrameHeader(int partitionsOffset)
    {
        ref BoolDecoder b = ref _header;
        int colorSpace = b.ReadLiteral(1);
        _ = b.ReadLiteral(1); // clamping type
        if (colorSpace != 0)
        {
            throw new ImageFormatException("Unsupported VP8 color space.");
        }
        _segmentsEnabled = b.ReadFlag();
        if (_segmentsEnabled)
        {
            _segmentsUpdateMap = b.ReadFlag();
            bool updateData = b.ReadFlag();
            if (updateData)
            {
                bool absolute = b.ReadFlag();
                for (int i = 0; i < MaxSegments; i++)
                {
                    _segments[i].DeltaValues = !absolute;
                }
                for (int i = 0; i < MaxSegments; i++)
                {
                    _segments[i].QuantizerLevel = b.ReadOptionalSigned(7);
                }
                for (int i = 0; i < MaxSegments; i++)
                {
                    _segments[i].LoopFilterLevel = b.ReadOptionalSigned(6);
                }
            }
            if (_segmentsUpdateMap)
            {
                for (int i = 0; i < 3; i++)
                {
                    _segmentProbs[i] = b.ReadFlag() ? (byte)b.ReadLiteral(8) : (byte)255;
                }
            }
        }
        _simpleFilter = b.ReadFlag();
        _filterLevel = b.ReadLiteral(6);
        _sharpness = b.ReadLiteral(3);
        _filterAdjustments = b.ReadFlag();
        if (_filterAdjustments && b.ReadFlag())
        {
            for (int i = 0; i < 4; i++)
            {
                if (b.ReadFlag())
                {
                    _refDelta[i] = b.ReadSigned(6);
                }
            }
            for (int i = 0; i < 4; i++)
            {
                if (b.ReadFlag())
                {
                    _modeDelta[i] = b.ReadSigned(6);
                }
            }
        }
        int numPartitions = 1 << b.ReadLiteral(2);
        InitPartitions(partitionsOffset, numPartitions);
        ReadQuantization();
        _ = b.ReadLiteral(1); // refresh entropy probs: irrelevant for a single key frame
        for (int i = 0; i < _coeffProbs.Length; i++)
        {
            if (b.ReadBool(Vp8Tables.CoeffUpdateProbs[i]))
            {
                _coeffProbs[i] = (byte)b.ReadLiteral(8);
            }
        }
        _probSkipFalse = b.ReadLiteral(1) == 1 ? b.ReadLiteral(8) : -1;
    }

    private void InitPartitions(int offset, int count)
    {
        ReadOnlySpan<byte> data = _data.Span;
        int sizesBytes = 3 * (count - 1);
        if (offset + sizesBytes > data.Length)
        {
            throw new ImageFormatException("Truncated VP8 partition sizes.");
        }
        int start = offset + sizesBytes;
        _partitions = new BoolDecoder[count];
        for (int i = 0; i < count; i++)
        {
            int size;
            if (i < count - 1)
            {
                int p = offset + (3 * i);
                size = data[p] | (data[p + 1] << 8) | (data[p + 2] << 16);
            }
            else
            {
                size = data.Length - start;
            }
            if (size < 0 || start + size > data.Length)
            {
                throw new ImageFormatException("Truncated VP8 partition.");
            }
            _partitions[i] = new BoolDecoder(_data.Slice(start, size));
            start += size;
        }
    }

    private void ReadQuantization()
    {
        ref BoolDecoder b = ref _header;
        int yacAbs = b.ReadLiteral(7);
        int ydcDelta = b.ReadOptionalSigned(4);
        int y2dcDelta = b.ReadOptionalSigned(4);
        int y2acDelta = b.ReadOptionalSigned(4);
        int uvdcDelta = b.ReadOptionalSigned(4);
        int uvacDelta = b.ReadOptionalSigned(4);
        static int Dc(int index) => Vp8Tables.DcQuant[Math.Clamp(index, 0, 127)];
        static int Ac(int index) => Vp8Tables.AcQuant[Math.Clamp(index, 0, 127)];
        int n = _segmentsEnabled ? MaxSegments : 1;
        for (int i = 0; i < n; i++)
        {
            ref Segment s = ref _segments[i];
            int q = _segmentsEnabled ? (s.DeltaValues ? s.QuantizerLevel + yacAbs : s.QuantizerLevel) : yacAbs;
            s.YDc = Dc(q + ydcDelta);
            s.YAc = Ac(q);
            s.Y2Dc = Dc(q + y2dcDelta) * 2;
            s.Y2Ac = Math.Max(Ac(q + y2acDelta) * 155 / 100, 8);
            s.UvDc = Math.Min(Dc(q + uvdcDelta), 132);
            s.UvAc = Ac(q + uvacDelta);
        }
    }

    private MacroBlock ReadMacroBlockHeader(int mbx, out byte[] bpred)
    {
        ref BoolDecoder b = ref _header;
        var mb = new MacroBlock();
        if (_segmentsEnabled && _segmentsUpdateMap)
        {
            mb.SegmentId = (byte)b.ReadTree(Vp8Tables.SegmentIdTree, _segmentProbs);
        }
        mb.CoeffsSkipped = _probSkipFalse >= 0 && b.ReadBool((byte)_probSkipFalse);
        mb.LumaMode = (byte)b.ReadTree(Vp8Tables.YModeTree, Vp8Tables.YModeProbs);
        bpred = _bpred;
        if (mb.LumaMode == BPred)
        {
            for (int y = 0; y < 4; y++)
            {
                for (int x = 0; x < 4; x++)
                {
                    int top = _topModes[(mbx * 4) + x], left = _leftModes[y];
                    int mode = b.ReadTree(Vp8Tables.BModeTree, Vp8Tables.BModeProbs.Slice(((top * 10) + left) * 9, 9));
                    bpred[(y * 4) + x] = (byte)mode;
                    _topModes[(mbx * 4) + x] = (byte)mode;
                    _leftModes[y] = (byte)mode;
                }
            }
        }
        else
        {
            byte mode = mb.LumaMode switch
            {
                DcPred => BDcPred,
                VPred => BVePred,
                HPred => BHePred,
                _ => BTmPred,
            };
            for (int i = 0; i < 4; i++)
            {
                _topModes[(mbx * 4) + i] = mode;
                _leftModes[i] = mode;
            }
        }
        mb.ChromaMode = (byte)b.ReadTree(Vp8Tables.UvModeTree, Vp8Tables.UvModeProbs);
        return mb;
    }

    private readonly byte[] _bpred = new byte[16];

    // ---- Coefficients ----------------------------------------------------------------------

    private bool ReadCoefficients(Span<int> block, ref BoolDecoder decoder, int plane, int complexity, int dcq, int acq)
    {
        int first = plane == PlaneYAfterY2 ? 1 : 0;
        int planeBase = plane * 8 * 3 * 11;
        bool hasCoefficients = false;
        bool skipEob = false;
        for (int i = first; i < 16; i++)
        {
            int band = Vp8Tables.CoeffBands[i];
            ReadOnlySpan<byte> probs = _coeffProbs.AsSpan(planeBase + (((band * 3) + complexity) * 11), 11);
            int token = decoder.ReadTree(Vp8Tables.TokenTree, probs, skipEob ? 2 : 0);
            if (token == DctEob)
            {
                break;
            }
            if (token == Dct0)
            {
                skipEob = true;
                hasCoefficients = true;
                complexity = 0;
                continue;
            }
            int value;
            if (token <= 4)
            {
                value = token;
            }
            else
            {
                int category = token - 5;
                ReadOnlySpan<byte> catProbs = Vp8Tables.DctCatProbs.Slice(category * 12, 12);
                int extra = 0;
                foreach (byte p in catProbs)
                {
                    if (p == 0)
                    {
                        break;
                    }
                    extra = extra + extra + (decoder.ReadBool(p) ? 1 : 0);
                }
                value = Vp8Tables.DctCatBase[category] + extra;
            }
            skipEob = false;
            complexity = value == 0 ? 0 : value == 1 ? 1 : 2;
            if (decoder.ReadFlag())
            {
                value = -value;
            }
            int zigzag = Vp8Tables.Zigzag[i];
            block[zigzag] = value * (zigzag > 0 ? acq : dcq);
            hasCoefficients = true;
        }
        return hasCoefficients;
    }

    private void ReadResidualData(ref MacroBlock mb, int mbx, ref BoolDecoder partition, int[] blocks)
    {
        Segment segment = _segments[mb.SegmentId];
        int plane = mb.LumaMode == BPred ? PlaneYWithDc : PlaneY2;
        int top = mbx * 9;
        if (plane == PlaneY2)
        {
            Span<int> block = stackalloc int[16];
            block.Clear();
            int complexity = _topComplexity[top] + _leftComplexity[0];
            bool n = ReadCoefficients(block, ref partition, PlaneY2, complexity, segment.Y2Dc, segment.Y2Ac);
            _leftComplexity[0] = _topComplexity[top] = n ? (byte)1 : (byte)0;
            InverseWht(block);
            for (int k = 0; k < 16; k++)
            {
                blocks[16 * k] = block[k];
            }
            plane = PlaneYAfterY2;
        }
        for (int y = 0; y < 4; y++)
        {
            int left = _leftComplexity[y + 1];
            for (int x = 0; x < 4; x++)
            {
                Span<int> block = blocks.AsSpan(((y * 4) + x) * 16, 16);
                int complexity = _topComplexity[top + x + 1] + left;
                bool n = ReadCoefficients(block, ref partition, plane, complexity, segment.YDc, segment.YAc);
                if (block[0] != 0 || n)
                {
                    mb.NonZeroDct = true;
                    InverseDct(block);
                }
                left = n ? 1 : 0;
                _topComplexity[top + x + 1] = (byte)left;
            }
            _leftComplexity[y + 1] = (byte)left;
        }
        foreach (int j in (ReadOnlySpan<int>)[5, 7])
        {
            for (int y = 0; y < 2; y++)
            {
                int left = _leftComplexity[y + j];
                for (int x = 0; x < 2; x++)
                {
                    int i = x + (y * 2) + (j == 5 ? 16 : 20);
                    Span<int> block = blocks.AsSpan(i * 16, 16);
                    int complexity = _topComplexity[top + x + j] + left;
                    bool n = ReadCoefficients(block, ref partition, PlaneChroma, complexity, segment.UvDc, segment.UvAc);
                    if (block[0] != 0 || n)
                    {
                        mb.NonZeroDct = true;
                        InverseDct(block);
                    }
                    left = n ? 1 : 0;
                    _topComplexity[top + x + j] = (byte)left;
                }
                _leftComplexity[y + j] = (byte)left;
            }
        }
    }

    private static void InverseDct(Span<int> block)
    {
        const long C1 = 20091, C2 = 35468;
        for (int i = 0; i < 4; i++)
        {
            long a1 = (long)block[i] + block[8 + i];
            long b1 = (long)block[i] - block[8 + i];
            long t1 = (block[4 + i] * C2) >> 16;
            long t2 = block[12 + i] + ((block[12 + i] * C1) >> 16);
            long c1 = t1 - t2;
            t1 = block[4 + i] + ((block[4 + i] * C1) >> 16);
            t2 = (block[12 + i] * C2) >> 16;
            long d1 = t1 + t2;
            block[i] = (int)(a1 + d1);
            block[4 + i] = (int)(b1 + c1);
            block[12 + i] = (int)(a1 - d1);
            block[8 + i] = (int)(b1 - c1);
        }
        for (int i = 0; i < 4; i++)
        {
            int r = 4 * i;
            long a1 = (long)block[r] + block[r + 2];
            long b1 = (long)block[r] - block[r + 2];
            long t1 = (block[r + 1] * C2) >> 16;
            long t2 = block[r + 3] + ((block[r + 3] * C1) >> 16);
            long c1 = t1 - t2;
            t1 = block[r + 1] + ((block[r + 1] * C1) >> 16);
            t2 = (block[r + 3] * C2) >> 16;
            long d1 = t1 + t2;
            block[r] = (int)((a1 + d1 + 4) >> 3);
            block[r + 3] = (int)((a1 - d1 + 4) >> 3);
            block[r + 1] = (int)((b1 + c1 + 4) >> 3);
            block[r + 2] = (int)((b1 - c1 + 4) >> 3);
        }
    }

    private static void InverseWht(Span<int> block)
    {
        for (int i = 0; i < 4; i++)
        {
            int a1 = block[i] + block[12 + i];
            int b1 = block[4 + i] + block[8 + i];
            int c1 = block[4 + i] - block[8 + i];
            int d1 = block[i] - block[12 + i];
            block[i] = a1 + b1;
            block[4 + i] = c1 + d1;
            block[8 + i] = a1 - b1;
            block[12 + i] = d1 - c1;
        }
        for (int r = 0; r < 16; r += 4)
        {
            int a1 = block[r] + block[r + 3];
            int b1 = block[r + 1] + block[r + 2];
            int c1 = block[r + 1] - block[r + 2];
            int d1 = block[r] - block[r + 3];
            block[r] = (a1 + b1 + 3) >> 3;
            block[r + 1] = (c1 + d1 + 3) >> 3;
            block[r + 2] = (a1 - b1 + 3) >> 3;
            block[r + 3] = (d1 - c1 + 3) >> 3;
        }
    }

    // ---- Prediction --------------------------------------------------------------------------

    private const int LumaStride = 1 + 16 + 4;
    private const int ChromaStride = 1 + 8;
    private readonly byte[] _ws = new byte[LumaStride * 17];
    private readonly byte[] _uws = new byte[ChromaStride * 9];
    private readonly byte[] _vws = new byte[ChromaStride * 9];

    private void PredictLuma(int mbx, int mby, MacroBlock mb, byte[] bpred, int[] residual)
    {
        byte[] ws = _ws;
        const int stride = LumaStride;
        // Border: the row above (with 4 pixels of top-right), the column to the left, the corner.
        if (mby == 0)
        {
            ws.AsSpan(1, stride - 1).Fill(127);
        }
        else
        {
            _topBorderY.AsSpan(mbx * 16, 16).CopyTo(ws.AsSpan(1));
            if (mbx == _mbWidth - 1)
            {
                ws.AsSpan(17, 4).Fill(_topBorderY[(mbx * 16) + 15]);
            }
            else
            {
                _topBorderY.AsSpan((mbx * 16) + 16, 4).CopyTo(ws.AsSpan(17));
            }
        }
        for (int i = 17; i < stride; i++)
        {
            ws[(4 * stride) + i] = ws[i];
            ws[(8 * stride) + i] = ws[i];
            ws[(12 * stride) + i] = ws[i];
        }
        for (int i = 0; i < 16; i++)
        {
            ws[(i + 1) * stride] = mbx == 0 ? (byte)129 : _leftBorderY[i + 1];
        }
        ws[0] = mby == 0 ? (byte)127 : mbx == 0 ? (byte)129 : _leftBorderY[0];

        switch (mb.LumaMode)
        {
            case VPred:
                PredictV(ws, 16, stride);
                break;
            case HPred:
                PredictH(ws, 16, stride);
                break;
            case TmPred:
                PredictTm(ws, 16, 1, 1, stride);
                break;
            case DcPred:
                PredictDc(ws, 16, stride, mby != 0, mbx != 0);
                break;
            default:
                for (int sby = 0; sby < 4; sby++)
                {
                    for (int sbx = 0; sbx < 4; sbx++)
                    {
                        int i = sbx + (sby * 4);
                        int y0 = (sby * 4) + 1, x0 = (sbx * 4) + 1;
                        PredictSubBlock(ws, bpred[i], x0, y0, stride);
                        AddResidue(ws, residual.AsSpan(i * 16, 16), y0, x0, stride);
                    }
                }
                break;
        }
        if (mb.LumaMode != BPred)
        {
            for (int y = 0; y < 4; y++)
            {
                for (int x = 0; x < 4; x++)
                {
                    AddResidue(ws, residual.AsSpan(((y * 4) + x) * 16, 16), 1 + (y * 4), 1 + (x * 4), stride);
                }
            }
        }
        _leftBorderY[0] = ws[16];
        for (int i = 0; i < 16; i++)
        {
            _leftBorderY[i + 1] = ws[((i + 1) * stride) + 16];
        }
        ws.AsSpan((16 * stride) + 1, 16).CopyTo(_topBorderY.AsSpan(mbx * 16));
        int lumaWidth = _mbWidth * 16;
        for (int y = 0; y < 16; y++)
        {
            ws.AsSpan(((1 + y) * stride) + 1, 16).CopyTo(_y.AsSpan((((mby * 16) + y) * lumaWidth) + (mbx * 16)));
        }
    }

    private void PredictChroma(int mbx, int mby, MacroBlock mb, int[] residual)
    {
        const int stride = ChromaStride;
        foreach ((byte[] ws, byte[] top, byte[] left, byte[] plane, int residualBase) in new[] { (_uws, _topBorderU, _leftBorderU, _u, 16), (_vws, _topBorderV, _leftBorderV, _v, 20) })
        {
            if (mby == 0)
            {
                ws.AsSpan(1, 8).Fill(127);
            }
            else
            {
                top.AsSpan(mbx * 8, 8).CopyTo(ws.AsSpan(1));
            }
            for (int y = 0; y < 8; y++)
            {
                ws[(y + 1) * stride] = mbx == 0 ? (byte)129 : left[y + 1];
            }
            ws[0] = mby == 0 ? (byte)127 : mbx == 0 ? (byte)129 : left[0];
            switch (mb.ChromaMode)
            {
                case DcPred:
                    PredictDc(ws, 8, stride, mby != 0, mbx != 0);
                    break;
                case VPred:
                    PredictV(ws, 8, stride);
                    break;
                case HPred:
                    PredictH(ws, 8, stride);
                    break;
                default:
                    PredictTm(ws, 8, 1, 1, stride);
                    break;
            }
            for (int y = 0; y < 2; y++)
            {
                for (int x = 0; x < 2; x++)
                {
                    AddResidue(ws, residual.AsSpan((residualBase + x + (y * 2)) * 16, 16), 1 + (y * 4), 1 + (x * 4), stride);
                }
            }
            left[0] = ws[8];
            for (int i = 0; i < 8; i++)
            {
                left[i + 1] = ws[((i + 1) * stride) + 8];
            }
            ws.AsSpan((8 * stride) + 1, 8).CopyTo(top.AsSpan(mbx * 8));
            int chromaWidth = _mbWidth * 8;
            for (int y = 0; y < 8; y++)
            {
                ws.AsSpan(((1 + y) * stride) + 1, 8).CopyTo(plane.AsSpan((((mby * 8) + y) * chromaWidth) + (mbx * 8)));
            }
        }
    }

    private static void AddResidue(byte[] ws, ReadOnlySpan<int> residual, int y0, int x0, int stride)
    {
        int pos = (y0 * stride) + x0;
        for (int r = 0; r < 4; r++)
        {
            for (int c = 0; c < 4; c++)
            {
                ws[pos + c] = (byte)Math.Clamp(residual[(r * 4) + c] + ws[pos + c], 0, 255);
            }
            pos += stride;
        }
    }

    private static void PredictV(byte[] a, int size, int stride)
    {
        for (int y = 1; y <= size; y++)
        {
            Array.Copy(a, 1, a, (y * stride) + 1, size);
        }
    }

    private static void PredictH(byte[] a, int size, int stride)
    {
        for (int y = 1; y <= size; y++)
        {
            a.AsSpan((y * stride) + 1, size).Fill(a[y * stride]);
        }
    }

    private static void PredictDc(byte[] a, int size, int stride, bool above, bool left)
    {
        int sum = 0;
        int shift = size == 8 ? 2 : 3;
        if (left)
        {
            for (int y = 0; y < size; y++)
            {
                sum += a[(y + 1) * stride];
            }
            shift++;
        }
        if (above)
        {
            for (int x = 1; x <= size; x++)
            {
                sum += a[x];
            }
            shift++;
        }
        byte dc = !left && !above ? (byte)128 : (byte)((sum + (1 << (shift - 1))) >> shift);
        for (int y = 0; y < size; y++)
        {
            a.AsSpan(1 + (stride * (y + 1)), size).Fill(dc);
        }
    }

    private static void PredictTm(byte[] a, int size, int x0, int y0, int stride)
    {
        int p = a[((y0 - 1) * stride) + x0 - 1];
        int above = ((y0 - 1) * stride) + x0;
        for (int y = 0; y < size; y++)
        {
            int leftMinusP = a[((y0 + y) * stride) + x0 - 1] - p;
            int row = ((y0 + y) * stride) + x0;
            for (int x = 0; x < size; x++)
            {
                a[row + x] = (byte)Math.Clamp(leftMinusP + a[above + x], 0, 255);
            }
        }
    }

    private static byte Avg3(int l, int t, int r) => (byte)((l + (2 * t) + r + 2) >> 2);

    private static byte Avg2(int t, int r) => (byte)((t + r + 1) >> 1);

    private static void PredictSubBlock(byte[] a, int mode, int x0, int y0, int stride)
    {
        int top = ((y0 - 1) * stride) + x0;
        int p = a[top - 1];
        int a0 = a[top], a1 = a[top + 1], a2 = a[top + 2], a3 = a[top + 3], a4 = a[top + 4], a5 = a[top + 5], a6 = a[top + 6], a7 = a[top + 7];
        int l0 = a[(y0 * stride) + x0 - 1], l1 = a[((y0 + 1) * stride) + x0 - 1], l2 = a[((y0 + 2) * stride) + x0 - 1], l3 = a[((y0 + 3) * stride) + x0 - 1];
        // Edge from bottom-left up to the top-right: l3 l2 l1 l0 p a0 a1 a2 a3.
        int e0 = l3, e1 = l2, e2 = l1, e3 = l0, e4 = p, e5 = a0, e6 = a1, e7 = a2, e8 = a3;
        void Set(int x, int y, byte value) => a[((y0 + y) * stride) + x0 + x] = value;
        switch (mode)
        {
            case BTmPred:
                PredictTm(a, 4, x0, y0, stride);
                break;
            case BVePred:
            {
                ReadOnlySpan<byte> avg = [Avg3(p, a0, a1), Avg3(a0, a1, a2), Avg3(a1, a2, a3), Avg3(a2, a3, a4)];
                for (int y = 0; y < 4; y++)
                {
                    for (int x = 0; x < 4; x++)
                    {
                        Set(x, y, avg[x]);
                    }
                }
                break;
            }
            case BHePred:
            {
                ReadOnlySpan<byte> avg = [Avg3(p, l0, l1), Avg3(l0, l1, l2), Avg3(l1, l2, l3), Avg3(l2, l3, l3)];
                for (int y = 0; y < 4; y++)
                {
                    for (int x = 0; x < 4; x++)
                    {
                        Set(x, y, avg[y]);
                    }
                }
                break;
            }
            case BDcPred:
            {
                int v = 4 + a0 + a1 + a2 + a3 + l0 + l1 + l2 + l3;
                for (int y = 0; y < 4; y++)
                {
                    for (int x = 0; x < 4; x++)
                    {
                        Set(x, y, (byte)(v >> 3));
                    }
                }
                break;
            }
            case BLdPred:
            {
                ReadOnlySpan<byte> avg = [Avg3(a0, a1, a2), Avg3(a1, a2, a3), Avg3(a2, a3, a4), Avg3(a3, a4, a5), Avg3(a4, a5, a6), Avg3(a5, a6, a7), Avg3(a6, a7, a7)];
                for (int y = 0; y < 4; y++)
                {
                    for (int x = 0; x < 4; x++)
                    {
                        Set(x, y, avg[x + y]);
                    }
                }
                break;
            }
            case BRdPred:
            {
                ReadOnlySpan<byte> avg = [Avg3(e0, e1, e2), Avg3(e1, e2, e3), Avg3(e2, e3, e4), Avg3(e3, e4, e5), Avg3(e4, e5, e6), Avg3(e5, e6, e7), Avg3(e6, e7, e8)];
                for (int y = 0; y < 4; y++)
                {
                    for (int x = 0; x < 4; x++)
                    {
                        Set(x, y, avg[3 - y + x]);
                    }
                }
                break;
            }
            case BVrPred:
                Set(0, 3, Avg3(e1, e2, e3));
                Set(0, 2, Avg3(e2, e3, e4));
                Set(1, 3, Avg3(e3, e4, e5));
                Set(0, 1, Avg3(e3, e4, e5));
                Set(1, 2, Avg2(e4, e5));
                Set(0, 0, Avg2(e4, e5));
                Set(2, 3, Avg3(e4, e5, e6));
                Set(1, 1, Avg3(e4, e5, e6));
                Set(2, 2, Avg2(e5, e6));
                Set(1, 0, Avg2(e5, e6));
                Set(3, 3, Avg3(e5, e6, e7));
                Set(2, 1, Avg3(e5, e6, e7));
                Set(3, 2, Avg2(e6, e7));
                Set(2, 0, Avg2(e6, e7));
                Set(3, 1, Avg3(e6, e7, e8));
                Set(3, 0, Avg2(e7, e8));
                break;
            case BVlPred:
                Set(0, 0, Avg2(a0, a1));
                Set(0, 1, Avg3(a0, a1, a2));
                Set(0, 2, Avg2(a1, a2));
                Set(1, 0, Avg2(a1, a2));
                Set(1, 1, Avg3(a1, a2, a3));
                Set(0, 3, Avg3(a1, a2, a3));
                Set(1, 2, Avg2(a2, a3));
                Set(2, 0, Avg2(a2, a3));
                Set(1, 3, Avg3(a2, a3, a4));
                Set(2, 1, Avg3(a2, a3, a4));
                Set(2, 2, Avg2(a3, a4));
                Set(3, 0, Avg2(a3, a4));
                Set(2, 3, Avg3(a3, a4, a5));
                Set(3, 1, Avg3(a3, a4, a5));
                Set(3, 2, Avg3(a4, a5, a6));
                Set(3, 3, Avg3(a5, a6, a7));
                break;
            case BHdPred:
                Set(0, 3, Avg2(e0, e1));
                Set(1, 3, Avg3(e0, e1, e2));
                Set(0, 2, Avg2(e1, e2));
                Set(2, 3, Avg2(e1, e2));
                Set(1, 2, Avg3(e1, e2, e3));
                Set(3, 3, Avg3(e1, e2, e3));
                Set(2, 2, Avg2(e2, e3));
                Set(0, 1, Avg2(e2, e3));
                Set(3, 2, Avg3(e2, e3, e4));
                Set(1, 1, Avg3(e2, e3, e4));
                Set(2, 1, Avg2(e3, e4));
                Set(0, 0, Avg2(e3, e4));
                Set(3, 1, Avg3(e3, e4, e5));
                Set(1, 0, Avg3(e3, e4, e5));
                Set(2, 0, Avg3(e4, e5, e6));
                Set(3, 0, Avg3(e5, e6, e7));
                break;
            case BHuPred:
                Set(0, 0, Avg2(l0, l1));
                Set(1, 0, Avg3(l0, l1, l2));
                Set(2, 0, Avg2(l1, l2));
                Set(0, 1, Avg2(l1, l2));
                Set(3, 0, Avg3(l1, l2, l3));
                Set(1, 1, Avg3(l1, l2, l3));
                Set(2, 1, Avg2(l2, l3));
                Set(0, 2, Avg2(l2, l3));
                Set(3, 1, Avg3(l2, l3, l3));
                Set(1, 2, Avg3(l2, l3, l3));
                Set(2, 2, (byte)l3);
                Set(3, 2, (byte)l3);
                Set(0, 3, (byte)l3);
                Set(1, 3, (byte)l3);
                Set(2, 3, (byte)l3);
                Set(3, 3, (byte)l3);
                break;
            default:
                throw new ImageFormatException("Invalid VP8 sub-block mode.");
        }
    }

    // ---- Loop filter ---------------------------------------------------------------------------

    private (int Level, int Interior, int HevThreshold) FilterParameters(MacroBlock mb)
    {
        int level = _filterLevel;
        if (level == 0)
        {
            return (0, 0, 0);
        }
        Segment segment = _segments[mb.SegmentId];
        if (_segmentsEnabled)
        {
            level = segment.DeltaValues ? level + segment.LoopFilterLevel : segment.LoopFilterLevel;
        }
        level = Math.Clamp(level, 0, 63);
        if (_filterAdjustments)
        {
            level += _refDelta[0];
            if (mb.LumaMode == BPred)
            {
                level += _modeDelta[0];
            }
        }
        level = Math.Clamp(level, 0, 63);
        int interior = level;
        if (_sharpness > 0)
        {
            interior >>= _sharpness > 4 ? 2 : 1;
            interior = Math.Min(interior, 9 - _sharpness);
        }
        interior = Math.Max(interior, 1);
        int hev = level >= 40 ? 2 : level >= 15 ? 1 : 0;
        return (level, interior, hev);
    }

    private void LoopFilter(int mbx, int mby, MacroBlock mb)
    {
        (int level, int interior, int hev) = FilterParameters(mb);
        if (level == 0)
        {
            return;
        }
        int lumaWidth = _mbWidth * 16, chromaWidth = _mbWidth * 8;
        int mbEdge = ((level + 2) * 2) + interior;
        int subEdge = (level * 2) + interior;
        bool inner = mb.LumaMode == BPred || (!mb.CoeffsSkipped && mb.NonZeroDct);
        int lumaTop = mby * 16 * lumaWidth, lumaLeft = mbx * 16;
        int chromaTop = mby * 8 * chromaWidth, chromaLeft = mbx * 8;
        // Across vertical edges (step 1 along a row; the 16 or 8 pixels along the edge are a row apart), then across
        // horizontal edges (step = stride; the pixels along the edge are adjacent).
        if (mbx > 0)
        {
            FilterEdge(_y, lumaTop + lumaLeft, 1, lumaWidth, 16, mbEdge, interior, hev, macroblockEdge: true);
            if (!_simpleFilter)
            {
                FilterEdge(_u, chromaTop + chromaLeft, 1, chromaWidth, 8, mbEdge, interior, hev, macroblockEdge: true);
                FilterEdge(_v, chromaTop + chromaLeft, 1, chromaWidth, 8, mbEdge, interior, hev, macroblockEdge: true);
            }
        }
        if (inner)
        {
            for (int x = 4; x < 16; x += 4)
            {
                FilterEdge(_y, lumaTop + lumaLeft + x, 1, lumaWidth, 16, subEdge, interior, hev, macroblockEdge: false);
            }
            if (!_simpleFilter)
            {
                FilterEdge(_u, chromaTop + chromaLeft + 4, 1, chromaWidth, 8, subEdge, interior, hev, macroblockEdge: false);
                FilterEdge(_v, chromaTop + chromaLeft + 4, 1, chromaWidth, 8, subEdge, interior, hev, macroblockEdge: false);
            }
        }
        if (mby > 0)
        {
            FilterEdge(_y, lumaTop + lumaLeft, lumaWidth, 1, 16, mbEdge, interior, hev, macroblockEdge: true);
            if (!_simpleFilter)
            {
                FilterEdge(_u, chromaTop + chromaLeft, chromaWidth, 1, 8, mbEdge, interior, hev, macroblockEdge: true);
                FilterEdge(_v, chromaTop + chromaLeft, chromaWidth, 1, 8, mbEdge, interior, hev, macroblockEdge: true);
            }
        }
        if (inner)
        {
            for (int y = 4; y < 16; y += 4)
            {
                FilterEdge(_y, lumaTop + (y * lumaWidth) + lumaLeft, lumaWidth, 1, 16, subEdge, interior, hev, macroblockEdge: false);
            }
            if (!_simpleFilter)
            {
                FilterEdge(_u, chromaTop + (4 * chromaWidth) + chromaLeft, chromaWidth, 1, 8, subEdge, interior, hev, macroblockEdge: false);
                FilterEdge(_v, chromaTop + (4 * chromaWidth) + chromaLeft, chromaWidth, 1, 8, subEdge, interior, hev, macroblockEdge: false);
            }
        }
    }

    /// <summary>
    /// Filters <paramref name="count"/> pixels along one edge: pixel <c>i</c>'s <c>q0</c> is
    /// <c>q0 + i * along</c>, and <paramref name="step"/> walks across the edge. The normal filter runs 8 pixels at a
    /// time where SIMD is available.
    /// </summary>
    private void FilterEdge(byte[] px, int q0, int step, int along, int count, int edgeLimit, int interior, int hevThreshold, bool macroblockEdge)
    {
        if (!_simpleFilter && Vector128.IsHardwareAccelerated)
        {
            for (int i = 0; i < count; i += 8)
            {
                EdgeFilter8(px, q0 + (i * along), step, along, edgeLimit, interior, hevThreshold, macroblockEdge);
            }
            return;
        }
        for (int i = 0; i < count; i++)
        {
            EdgeFilter(px, q0 + (i * along), step, edgeLimit, interior, hevThreshold, macroblockEdge);
        }
    }

    /// <summary>
    /// <see cref="EdgeFilter"/> (the normal filter) for 8 pixels along an edge at once, in 16-bit lanes: every branch of
    /// the scalar filter becomes a lane mask, so each lane computes exactly what the scalar filter would.
    /// </summary>
    internal static void EdgeFilter8(byte[] px, int q0, int step, int along, int edgeLimit, int interior, int hevThreshold, bool macroblockEdge)
    {
        Vector128<short> p3 = LoadLanes(px, q0 - (4 * step), along), p2 = LoadLanes(px, q0 - (3 * step), along);
        Vector128<short> p1 = LoadLanes(px, q0 - (2 * step), along), p0 = LoadLanes(px, q0 - step, along);
        Vector128<short> q0v = LoadLanes(px, q0, along), q1 = LoadLanes(px, q0 + step, along);
        Vector128<short> q2 = LoadLanes(px, q0 + (2 * step), along), q3 = LoadLanes(px, q0 + (3 * step), along);

        var limit = Vector128.Create((short)interior);
        Vector128<short> simpleOk = Vector128.LessThanOrEqual(
            (Vector128.Abs(p0 - q0v) * 2) + Vector128.ShiftRightArithmetic(Vector128.Abs(p1 - q1), 1), Vector128.Create((short)edgeLimit));
        Vector128<short> filter = simpleOk
            & Vector128.LessThanOrEqual(Vector128.Abs(p3 - p2), limit)
            & Vector128.LessThanOrEqual(Vector128.Abs(p2 - p1), limit)
            & Vector128.LessThanOrEqual(Vector128.Abs(p1 - p0), limit)
            & Vector128.LessThanOrEqual(Vector128.Abs(q3 - q2), limit)
            & Vector128.LessThanOrEqual(Vector128.Abs(q2 - q1), limit)
            & Vector128.LessThanOrEqual(Vector128.Abs(q1 - q0v), limit);
        if (filter == Vector128<short>.Zero)
        {
            return;
        }
        var threshold = Vector128.Create((short)hevThreshold);
        Vector128<short> hev = Vector128.GreaterThan(Vector128.Abs(p1 - p0), threshold) | Vector128.GreaterThan(Vector128.Abs(q1 - q0v), threshold);

        // Signed values (U2S).
        var bias = Vector128.Create((short)128);
        Vector128<short> sp2 = p2 - bias, sp1 = p1 - bias, sp0 = p0 - bias, sq0 = q0v - bias, sq1 = q1 - bias, sq2 = q2 - bias;

        // CommonAdjust, with the outer taps where `outerMask` is set.
        Vector128<short> CommonAdjust(Vector128<short> outerMask, out Vector128<short> newP0, out Vector128<short> newQ0)
        {
            Vector128<short> outer = Clamp128(sp1 - sq1) & outerMask;
            Vector128<short> a = Clamp128(outer + ((sq0 - sp0) * 3));
            Vector128<short> b = Vector128.ShiftRightArithmetic(Clamp128(a + Vector128.Create((short)3)), 3);
            a = Vector128.ShiftRightArithmetic(Clamp128(a + Vector128.Create((short)4)), 3);
            newQ0 = S2U(sq0 - a);
            newP0 = S2U(sp0 + b);
            return a;
        }

        Vector128<short> outP2 = p2, outP1 = p1, outP0, outQ0, outQ1 = q1, outQ2 = q2;
        if (macroblockEdge)
        {
            // hev: the common adjustment with outer taps; otherwise the wide filter over p2..q2.
            CommonAdjust(Vector128<short>.AllBitsSet, out Vector128<short> hevP0, out Vector128<short> hevQ0);
            Vector128<short> w = Clamp128(Clamp128(sp1 - sq1) + ((sq0 - sp0) * 3));
            Vector128<short> a = Clamp128(Vector128.ShiftRightArithmetic((w * 27) + Vector128.Create((short)63), 7));
            Vector128<short> wideQ0 = S2U(sq0 - a), wideP0 = S2U(sp0 + a);
            a = Clamp128(Vector128.ShiftRightArithmetic((w * 18) + Vector128.Create((short)63), 7));
            Vector128<short> wideQ1 = S2U(sq1 - a), wideP1 = S2U(sp1 + a);
            a = Clamp128(Vector128.ShiftRightArithmetic((w * 9) + Vector128.Create((short)63), 7));
            Vector128<short> wideQ2 = S2U(sq2 - a), wideP2 = S2U(sp2 + a);
            outP0 = Vector128.ConditionalSelect(hev, hevP0, wideP0);
            outQ0 = Vector128.ConditionalSelect(hev, hevQ0, wideQ0);
            outP1 = Vector128.ConditionalSelect(hev, p1, wideP1);
            outQ1 = Vector128.ConditionalSelect(hev, q1, wideQ1);
            outP2 = Vector128.ConditionalSelect(hev, p2, wideP2);
            outQ2 = Vector128.ConditionalSelect(hev, q2, wideQ2);
        }
        else
        {
            Vector128<short> a = CommonAdjust(hev, out outP0, out outQ0);
            a = Vector128.ShiftRightArithmetic(a + Vector128<short>.One, 1);
            outQ1 = Vector128.ConditionalSelect(hev, q1, S2U(sq1 - a));
            outP1 = Vector128.ConditionalSelect(hev, p1, S2U(sp1 + a));
        }
        if (macroblockEdge)
        {
            StoreLanes(px, q0 - (3 * step), along, Vector128.ConditionalSelect(filter, outP2, p2));
            StoreLanes(px, q0 + (2 * step), along, Vector128.ConditionalSelect(filter, outQ2, q2));
        }
        StoreLanes(px, q0 - (2 * step), along, Vector128.ConditionalSelect(filter, outP1, p1));
        StoreLanes(px, q0 - step, along, Vector128.ConditionalSelect(filter, outP0, p0));
        StoreLanes(px, q0, along, Vector128.ConditionalSelect(filter, outQ0, q0v));
        StoreLanes(px, q0 + step, along, Vector128.ConditionalSelect(filter, outQ1, q1));

        static Vector128<short> Clamp128(Vector128<short> v) => Vector128.Min(Vector128.Max(v, Vector128.Create((short)-128)), Vector128.Create((short)127));

        static Vector128<short> S2U(Vector128<short> v) => Clamp128(v) + Vector128.Create((short)128);
    }

    /// <summary>8 pixels <paramref name="along"/> apart, widened to 16 bits.</summary>
    private static Vector128<short> LoadLanes(byte[] px, int index, int along)
    {
        if (along == 1)
        {
            ulong bytes = BinaryPrimitives.ReadUInt64LittleEndian(px.AsSpan(index, 8));
            return Vector128.WidenLower(Vector128.CreateScalarUnsafe(bytes).AsByte()).AsInt16();
        }
        ReadOnlySpan<byte> span = px.AsSpan(index, (7 * along) + 1);
        return Vector128.Create(span[0], span[along], span[2 * along], span[3 * along], span[4 * along], span[5 * along], span[6 * along], (short)span[7 * along]);
    }

    /// <summary>Writes 8 lanes holding 0..255 back as pixels <paramref name="along"/> apart.</summary>
    private static void StoreLanes(byte[] px, int index, int along, Vector128<short> value)
    {
        Vector128<byte> bytes = Vector128.Narrow(value.AsUInt16(), value.AsUInt16());
        if (along == 1)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(px.AsSpan(index, 8), bytes.AsUInt64().ToScalar());
            return;
        }
        Span<byte> span = px.AsSpan(index, (7 * along) + 1);
        for (int i = 0; i < 8; i++)
        {
            span[i * along] = bytes.GetElement(i);
        }
    }

    private static int Clamp128(int v) => Math.Clamp(v, -128, 127);

    private static int U2S(byte v) => v - 128;

    private static byte S2U(int v) => (byte)(Clamp128(v) + 128);

    /// <summary>Filters across the edge before pixel <paramref name="q0"/>; <paramref name="step"/> walks across it.</summary>
    internal void EdgeFilter(byte[] px, int q0, int step, int edgeLimit, int interior, int hevThreshold, bool macroblockEdge)
    {
        int p0i = q0 - step, p1i = q0 - (2 * step), q1i = q0 + step;
        bool simpleOk = (Math.Abs(px[p0i] - px[q0]) * 2) + (Math.Abs(px[p1i] - px[q1i]) / 2) <= edgeLimit;
        if (_simpleFilter)
        {
            if (simpleOk)
            {
                CommonAdjust(px, q0, step, useOuterTaps: true);
            }
            return;
        }
        int p3i = q0 - (4 * step), p2i = q0 - (3 * step), q2i = q0 + (2 * step), q3i = q0 + (3 * step);
        bool shouldFilter = simpleOk
            && Math.Abs(px[p3i] - px[p2i]) <= interior
            && Math.Abs(px[p2i] - px[p1i]) <= interior
            && Math.Abs(px[p1i] - px[p0i]) <= interior
            && Math.Abs(px[q3i] - px[q2i]) <= interior
            && Math.Abs(px[q2i] - px[q1i]) <= interior
            && Math.Abs(px[q1i] - px[q0]) <= interior;
        if (!shouldFilter)
        {
            return;
        }
        bool hev = Math.Abs(px[p1i] - px[p0i]) > hevThreshold || Math.Abs(px[q1i] - px[q0]) > hevThreshold;
        if (macroblockEdge)
        {
            if (hev)
            {
                CommonAdjust(px, q0, step, useOuterTaps: true);
                return;
            }
            int p2 = U2S(px[p2i]), p1 = U2S(px[p1i]), p0 = U2S(px[p0i]), q0v = U2S(px[q0]), q1 = U2S(px[q1i]), q2 = U2S(px[q2i]);
            int w = Clamp128(Clamp128(p1 - q1) + (3 * (q0v - p0)));
            int a = Clamp128(((27 * w) + 63) >> 7);
            px[q0] = S2U(q0v - a);
            px[p0i] = S2U(p0 + a);
            a = Clamp128(((18 * w) + 63) >> 7);
            px[q1i] = S2U(q1 - a);
            px[p1i] = S2U(p1 + a);
            a = Clamp128(((9 * w) + 63) >> 7);
            px[q2i] = S2U(q2 - a);
            px[p2i] = S2U(p2 + a);
        }
        else
        {
            int a = (CommonAdjust(px, q0, step, useOuterTaps: hev) + 1) >> 1;
            if (!hev)
            {
                px[q1i] = S2U(U2S(px[q1i]) - a);
                px[p1i] = S2U(U2S(px[p1i]) + a);
            }
        }
    }

    private static int CommonAdjust(byte[] px, int q0i, int step, bool useOuterTaps)
    {
        int p1 = U2S(px[q0i - (2 * step)]), p0 = U2S(px[q0i - step]), q0 = U2S(px[q0i]), q1 = U2S(px[q0i + step]);
        int outer = useOuterTaps ? Clamp128(p1 - q1) : 0;
        int a = Clamp128(outer + (3 * (q0 - p0)));
        int b = Clamp128(a + 3) >> 3;
        a = Clamp128(a + 4) >> 3;
        px[q0i] = S2U(q0 - a);
        px[q0i - step] = S2U(p0 + b);
        return a;
    }

    // ---- Color conversion ----------------------------------------------------------------------

    private static int MulHi(int v, int coeff) => (v * coeff) >> 8;

    private static byte Clip(int v) => (byte)Math.Clamp(v >> 6, 0, 255);

    internal static void SetPixel(Span<byte> rgba, int y, int u, int v)
    {
        int yy = MulHi(y, 19077);
        rgba[0] = Clip(yy + MulHi(v, 26149) - 14234);
        rgba[1] = Clip(yy - MulHi(u, 6419) - MulHi(v, 13320) + 8708);
        rgba[2] = Clip(yy + MulHi(u, 33050) - 17685);
        rgba[3] = 255;
    }

    /// <summary>YUV 4:2:0 to RGBA with libwebp-style bilinear ("fancy") chroma upsampling.</summary>
    private byte[] ToRgba()
    {
        int width = _width, height = _height;
        byte[] rgba = new byte[width * height * 4];
        int lumaStride = _mbWidth * 16, chromaStride = _mbWidth * 8;
        int chromaHeight = (height + 1) / 2;
        // Each row's chroma, upsampled to one value per pixel (reused for every row).
        int[] rowU = new int[width], rowV = new int[width];
        for (int y = 0; y < height; y++)
        {
            // Each luma row sits between chroma rows: the nearer one (weight 3) and the farther (weight 1).
            int near = Math.Min(y / 2, chromaHeight - 1);
            int far;
            if (y == 0 || (y == height - 1 && (height & 1) == 0))
            {
                far = near; // first row, and the last row of an even height: one chroma row
            }
            else
            {
                // Odd rows: chroma rows y/2 and y/2 + 1; even rows: y/2 and y/2 - 1.
                far = (y & 1) == 1 ? Math.Min(near + 1, chromaHeight - 1) : near - 1;
            }
            Span<byte> outRow = rgba.AsSpan(y * width * 4, width * 4);
            ReadOnlySpan<byte> yRow = _y.AsSpan(y * lumaStride, width);
            UpsampleRow(rowU, _u.AsSpan(near * chromaStride), _u.AsSpan(far * chromaStride), width);
            UpsampleRow(rowV, _v.AsSpan(near * chromaStride), _v.AsSpan(far * chromaStride), width);
            FillRow(outRow, yRow, rowU, rowV);
        }
        return rgba;
    }

    /// <summary>
    /// One row's chroma at every pixel: libwebp's fancy upsampling weighs the nearer chroma sample 9, the two next 3 and
    /// the diagonal 1 (<c>(9a + 3b + 3c + d + 8) / 16</c>). With <c>r = 3·near + far</c> per chroma column, a pixel is
    /// <c>(3·r[main] + r[other] + 8) >> 4</c>; the first and last pixels have one column.
    /// </summary>
    private static void UpsampleRow(Span<int> output, ReadOnlySpan<byte> near, ReadOnlySpan<byte> far, int width)
    {
        int chromaWidth = (width + 1) / 2;
        int previous = (3 * near[0]) + far[0];
        output[0] = ((4 * previous) + 8) >> 4;
        // Pixels 1,2 / 3,4 / ... sit between chroma columns c and c + 1.
        int x = 1;
        for (int c = 0; c + 1 < chromaWidth; c++)
        {
            int next = (3 * near[c + 1]) + far[c + 1];
            output[x] = ((3 * previous) + next + 8) >> 4;
            if (x + 1 < width)
            {
                output[x + 1] = ((3 * next) + previous + 8) >> 4;
            }
            previous = next;
            x += 2;
        }
        if (x < width)
        {
            output[x] = ((4 * previous) + 8) >> 4;
        }
    }

    /// <summary>BT.601 YUV to RGBA with libwebp's 14-bit fixed point (<c>VP8YUVToR/G/B</c>), 8 pixels at a time where SIMD is available.</summary>
    internal static void FillRow(Span<byte> output, ReadOnlySpan<byte> y, ReadOnlySpan<int> u, ReadOnlySpan<int> v)
    {
        int width = y.Length;
        int x = 0;
        if (Vector256.IsHardwareAccelerated && width >= 8)
        {
            Span<int> pixels = MemoryMarshal.Cast<byte, int>(output);
            ref byte yRef = ref MemoryMarshal.GetReference(y);
            var max = Vector256.Create(255 << 6);
            var alpha = Vector256.Create(unchecked((int)0xFF000000));
            for (; x + 8 <= width; x += 8)
            {
                Vector128<byte> luma = Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref yRef, x))).AsByte();
                (Vector128<uint> lumaLow, Vector128<uint> lumaHigh) = Vector128.Widen(Vector128.WidenLower(luma));
                Vector256<int> yy = Vector256.ShiftRightArithmetic(Vector256.Create(lumaLow, lumaHigh).AsInt32() * 19077, 8);
                Vector256<int> cu = Vector256.Create(u.Slice(x, 8));
                Vector256<int> cv = Vector256.Create(v.Slice(x, 8));
                Vector256<int> r = yy + Vector256.ShiftRightArithmetic(cv * 26149, 8) - Vector256.Create(14234);
                Vector256<int> g = yy - Vector256.ShiftRightArithmetic(cu * 6419, 8) - Vector256.ShiftRightArithmetic(cv * 13320, 8) + Vector256.Create(8708);
                Vector256<int> b = yy + Vector256.ShiftRightArithmetic(cu * 33050, 8) - Vector256.Create(17685);
                // Clip(v) = clamp(v >> 6, 0, 255), the same as clamping before the shift.
                r = Vector256.ShiftRightArithmetic(Vector256.Min(Vector256.Max(r, Vector256<int>.Zero), max), 6);
                g = Vector256.ShiftRightArithmetic(Vector256.Min(Vector256.Max(g, Vector256<int>.Zero), max), 6);
                b = Vector256.ShiftRightArithmetic(Vector256.Min(Vector256.Max(b, Vector256<int>.Zero), max), 6);
                (r | Vector256.ShiftLeft(g, 8) | Vector256.ShiftLeft(b, 16) | alpha).CopyTo(pixels.Slice(x, 8));
            }
        }
        for (; x < width; x++)
        {
            SetPixel(output.Slice(x * 4), y[x], u[x], v[x]);
        }
    }

    // ---- Boolean entropy decoder ---------------------------------------------------------------

    /// <summary>VP8's boolean entropy decoder (RFC 6386 section 7); reads zeros past the end.</summary>
    private struct BoolDecoder
    {
        private readonly ReadOnlyMemory<byte> _data;
        private int _position;
        private uint _value;
        private uint _range;
        private int _bitCount;

        public BoolDecoder(ReadOnlyMemory<byte> data)
        {
            _data = data;
            _position = 0;
            _value = 0;
            _range = 255;
            _bitCount = 0;
            _value = (uint)((NextByte() << 8) | NextByte());
        }

        private int NextByte()
        {
            int b = _position < _data.Length ? _data.Span[_position] : 0;
            _position++;
            return b;
        }

        public bool ReadBool(byte probability)
        {
            uint split = 1 + (((_range - 1) * probability) >> 8);
            uint bigSplit = split << 8;
            bool bit;
            if (_value >= bigSplit)
            {
                _range -= split;
                _value -= bigSplit;
                bit = true;
            }
            else
            {
                _range = split;
                bit = false;
            }
            while (_range < 128)
            {
                _value <<= 1;
                _range <<= 1;
                if (++_bitCount == 8)
                {
                    _bitCount = 0;
                    _value |= (uint)NextByte();
                }
            }
            return bit;
        }

        public bool ReadFlag() => ReadBool(128);

        public int ReadLiteral(int bits)
        {
            int v = 0;
            for (int i = 0; i < bits; i++)
            {
                v = (v << 1) | (ReadFlag() ? 1 : 0);
            }
            return v;
        }

        /// <summary>A magnitude of <paramref name="bits"/> bits then a sign bit.</summary>
        public int ReadSigned(int bits)
        {
            int magnitude = ReadLiteral(bits);
            return ReadFlag() ? -magnitude : magnitude;
        }

        /// <summary>A flag, then (if set) a signed value; 0 when the flag is clear.</summary>
        public int ReadOptionalSigned(int bits) => ReadFlag() ? ReadSigned(bits) : 0;

        public int ReadTree(ReadOnlySpan<sbyte> tree, ReadOnlySpan<byte> probs, int start = 0)
        {
            int i = start;
            while ((i = tree[i + (ReadBool(probs[i >> 1]) ? 1 : 0)]) > 0)
            {
            }
            return -i;
        }
    }
}
