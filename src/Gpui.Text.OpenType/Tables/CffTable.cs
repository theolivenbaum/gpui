using static Gpui.Text.OpenType.BigEndian;

namespace Gpui.Text.OpenType.Tables;

/// <summary>A CFF INDEX: <see cref="Count"/> objects whose offsets are relative to <see cref="DataBase"/>.</summary>
internal readonly record struct CffIndex(int Start, int Count, int OffSize, int DataBase, int End)
{
    public static CffIndex Read(ReadOnlySpan<byte> cff, int start)
    {
        if (start <= 0 || start + 2 > cff.Length)
        {
            return new CffIndex(start, 0, 0, 0, Math.Min(start + 2, cff.Length));
        }
        int count = U16(cff, start);
        if (count == 0)
        {
            return new CffIndex(start, 0, 0, 0, start + 2);
        }
        int offSize = U8(cff, start + 2);
        if (offSize is < 1 or > 4)
        {
            throw new FontFormatException("Bad CFF INDEX offSize.");
        }
        int offsets = start + 3;
        int dataBase = offsets + (count + 1) * offSize - 1;
        int end = dataBase + ReadOffset(cff, offsets + count * offSize, offSize);
        if (end > cff.Length)
        {
            throw new FontFormatException("CFF INDEX runs past the end of the table.");
        }
        return new CffIndex(start, count, offSize, dataBase, end);
    }

    private static int ReadOffset(ReadOnlySpan<byte> cff, int at, int offSize) => offSize switch
    {
        1 => U8(cff, at),
        2 => U16(cff, at),
        3 => (int)U24(cff, at),
        _ => (int)U32(cff, at),
    };

    public ReadOnlySpan<byte> Get(ReadOnlySpan<byte> cff, int index)
    {
        if ((uint)index >= (uint)Count)
        {
            return default;
        }
        int offsets = Start + 3;
        int a = ReadOffset(cff, offsets + index * OffSize, OffSize);
        int b = ReadOffset(cff, offsets + (index + 1) * OffSize, OffSize);
        if (a < 1 || b < a || DataBase + b > cff.Length)
        {
            throw new FontFormatException("Bad CFF INDEX offsets.");
        }
        return cff.Slice(DataBase + a, b - a);
    }

    /// <summary>The Type 2 subroutine bias for an index of this size.</summary>
    public int SubrBias => Count < 1240 ? 107 : Count < 33900 ? 1131 : 32768;
}

/// <summary>
/// Parsed structure of a <c>CFF </c> table (CFF version 1, Type 2 charstrings), including
/// CID-keyed fonts with FDArray/FDSelect. Stores only offsets; decoding reads the table span.
/// </summary>
internal sealed class CffTable
{
    private const int MaxSubrDepth = 10;

    private readonly CffIndex _charStrings;
    private readonly CffIndex _globalSubrs;
    private readonly CffIndex _localSubrs;
    private readonly CffIndex[] _fdLocalSubrs;
    private readonly int _fdSelect;

    private CffTable(CffIndex charStrings, CffIndex globalSubrs, CffIndex localSubrs, CffIndex[] fdLocalSubrs, int fdSelect)
    {
        _charStrings = charStrings;
        _globalSubrs = globalSubrs;
        _localSubrs = localSubrs;
        _fdLocalSubrs = fdLocalSubrs;
        _fdSelect = fdSelect;
    }

    public int GlyphCount => _charStrings.Count;

    public static CffTable Parse(ReadOnlySpan<byte> cff)
    {
        if (cff.Length < 4 || cff[0] != 1)
        {
            throw new FontFormatException("Unsupported CFF version.");
        }
        int hdrSize = cff[2];
        var names = CffIndex.Read(cff, hdrSize);
        var topDicts = CffIndex.Read(cff, names.End);
        var strings = CffIndex.Read(cff, topDicts.End);
        var gsubrs = CffIndex.Read(cff, strings.End);
        if (topDicts.Count < 1)
        {
            throw new FontFormatException("CFF has no Top DICT.");
        }

        var top = topDicts.Get(cff, 0);
        int charStringsOffset = 0, privateSize = 0, privateOffset = 0, fdArrayOffset = 0, fdSelectOffset = 0;
        int charstringType = 2;
        Span<double> operands = stackalloc double[48];
        var dict = new DictReader(top);
        while (dict.Next(operands, out int op, out int n))
        {
            switch (op)
            {
                case 17 when n >= 1: charStringsOffset = (int)operands[0]; break;
                case 18 when n >= 2: privateSize = (int)operands[0]; privateOffset = (int)operands[1]; break;
                case 0x0C06 when n >= 1: charstringType = (int)operands[0]; break;
                case 0x0C24 when n >= 1: fdArrayOffset = (int)operands[0]; break;
                case 0x0C25 when n >= 1: fdSelectOffset = (int)operands[0]; break;
                default: break;
            }
        }
        if (charstringType != 2)
        {
            throw new FontFormatException("Only Type 2 charstrings are supported.");
        }
        var charStrings = CffIndex.Read(cff, charStringsOffset);
        if (charStrings.Count == 0)
        {
            throw new FontFormatException("CFF has no CharStrings.");
        }
        var localSubrs = ReadPrivateSubrs(cff, privateOffset, privateSize, operands);

        CffIndex[] fdSubrs = [];
        if (fdArrayOffset > 0 && fdSelectOffset > 0)
        {
            var fdArray = CffIndex.Read(cff, fdArrayOffset);
            fdSubrs = new CffIndex[fdArray.Count];
            for (int i = 0; i < fdArray.Count; i++)
            {
                var fd = new DictReader(fdArray.Get(cff, i));
                int pSize = 0, pOffset = 0;
                while (fd.Next(operands, out int op, out int n))
                {
                    if (op == 18 && n >= 2)
                    {
                        pSize = (int)operands[0];
                        pOffset = (int)operands[1];
                    }
                }
                fdSubrs[i] = ReadPrivateSubrs(cff, pOffset, pSize, operands);
            }
        }
        return new CffTable(charStrings, gsubrs, localSubrs, fdSubrs, fdSubrs.Length > 0 ? fdSelectOffset : 0);
    }

    private static CffIndex ReadPrivateSubrs(ReadOnlySpan<byte> cff, int offset, int size, scoped Span<double> operands)
    {
        if (offset <= 0 || size <= 0 || offset + size > cff.Length)
        {
            return default;
        }
        var dict = new DictReader(cff.Slice(offset, size));
        while (dict.Next(operands, out int op, out int n))
        {
            if (op == 19 && n >= 1)
            {
                return CffIndex.Read(cff, offset + (int)operands[0]);
            }
        }
        return default;
    }

    private CffIndex LocalSubrsFor(ReadOnlySpan<byte> cff, ushort glyph)
    {
        if (_fdSelect == 0)
        {
            return _localSubrs;
        }
        int format = U8(cff, _fdSelect);
        int fd = -1;
        if (format == 0)
        {
            fd = U8(cff, _fdSelect + 1 + glyph);
        }
        else if (format == 3)
        {
            int ranges = U16(cff, _fdSelect + 1);
            for (int i = 0; i < ranges; i++)
            {
                int rec = _fdSelect + 3 + i * 3;
                int first = U16(cff, rec);
                int next = U16(cff, rec + 3);
                if (glyph >= first && glyph < next)
                {
                    fd = U8(cff, rec + 2);
                    break;
                }
            }
        }
        return (uint)fd < (uint)_fdLocalSubrs.Length ? _fdLocalSubrs[fd] : default;
    }

    /// <summary>Runs the glyph's charstring, emitting cubic outlines in font units.</summary>
    public bool Decode<TSink>(ReadOnlySpan<byte> cff, ushort glyph, ref TSink sink, in OutlineTransform transform)
        where TSink : IGlyphOutlineSink
    {
        if (glyph >= _charStrings.Count)
        {
            return false;
        }
        var code = _charStrings.Get(cff, glyph);
        Span<float> stack = stackalloc float[Type2Interpreter<TSink>.StackSize];
        var interpreter = new Type2Interpreter<TSink>(ref sink, cff, _globalSubrs, LocalSubrsFor(cff, glyph), stack, transform);
        interpreter.Run(code, 0);
        interpreter.Finish();
        return true;
    }

    /// <summary>Iterates operator/operand pairs of a CFF DICT.</summary>
    private ref struct DictReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _p;

        public bool Next(scoped Span<double> operands, out int op, out int count)
        {
            count = 0;
            while (_p < _data.Length)
            {
                int b0 = _data[_p];
                if (b0 <= 21)
                {
                    _p++;
                    op = b0;
                    if (b0 == 12)
                    {
                        op = 0x0C00 | _data[_p++];
                    }
                    return true;
                }
                double value;
                if (b0 == 28)
                {
                    value = I16(_data, _p + 1);
                    _p += 3;
                }
                else if (b0 == 29)
                {
                    value = I32(_data, _p + 1);
                    _p += 5;
                }
                else if (b0 == 30)
                {
                    value = ReadReal();
                }
                else if (b0 is >= 32 and <= 246)
                {
                    value = b0 - 139;
                    _p++;
                }
                else if (b0 is >= 247 and <= 250)
                {
                    value = (b0 - 247) * 256 + _data[_p + 1] + 108;
                    _p += 2;
                }
                else if (b0 is >= 251 and <= 254)
                {
                    value = -(b0 - 251) * 256 - _data[_p + 1] - 108;
                    _p += 2;
                }
                else
                {
                    throw new FontFormatException("Bad CFF DICT operand.");
                }
                if (count < operands.Length)
                {
                    operands[count++] = value;
                }
            }
            op = -1;
            return false;
        }

        private double ReadReal()
        {
            _p++;
            Span<char> buf = stackalloc char[32];
            int n = 0;
            while (_p < _data.Length)
            {
                byte b = _data[_p++];
                for (int half = 0; half < 2; half++)
                {
                    int nibble = half == 0 ? b >> 4 : b & 0xF;
                    switch (nibble)
                    {
                        case <= 9: Append(buf, ref n, (char)('0' + nibble)); break;
                        case 0xA: Append(buf, ref n, '.'); break;
                        case 0xB: Append(buf, ref n, 'E'); break;
                        case 0xC: Append(buf, ref n, 'E'); Append(buf, ref n, '-'); break;
                        case 0xE: Append(buf, ref n, '-'); break;
                        case 0xF:
                            return double.TryParse(buf[..n], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) ? v : 0;
                        default: break;
                    }
                }
            }
            return 0;
        }

        private static void Append(Span<char> buf, ref int n, char c)
        {
            if (n < buf.Length)
            {
                buf[n++] = c;
            }
        }
    }

    /// <summary>A Type 2 charstring interpreter that streams the outline into a sink.</summary>
    private ref struct Type2Interpreter<TSink>
        where TSink : IGlyphOutlineSink
    {
        public const int StackSize = 48;

        private ref TSink _sink;
        private readonly ReadOnlySpan<byte> _cff;
        private readonly CffIndex _gsubrs;
        private readonly CffIndex _lsubrs;
        private readonly Span<float> _stack;
        private readonly OutlineTransform _t;
        private int _sp;
        private int _stems;
        private float _x, _y;
        private float _startX, _startY;
        private bool _open;
        private bool _ended;

        public Type2Interpreter(ref TSink sink, ReadOnlySpan<byte> cff, CffIndex gsubrs, CffIndex lsubrs, Span<float> stack, in OutlineTransform transform)
        {
            _sink = ref sink;
            _cff = cff;
            _gsubrs = gsubrs;
            _lsubrs = lsubrs;
            _stack = stack;
            _t = transform;
        }

        private void Push(float v)
        {
            if (_sp >= StackSize)
            {
                throw new FontFormatException("Charstring stack overflow.");
            }
            _stack[_sp++] = v;
        }

        private float Pop() => _sp > 0 ? _stack[--_sp] : throw new FontFormatException("Charstring stack underflow.");

        private void MoveTo(float dx, float dy)
        {
            ClosePath();
            _x += dx;
            _y += dy;
            _startX = _x;
            _startY = _y;
            var p = _t.Apply(_x, _y);
            _sink.MoveTo(p.X, p.Y);
            _open = true;
        }

        private void LineTo(float dx, float dy)
        {
            _x += dx;
            _y += dy;
            var p = _t.Apply(_x, _y);
            _sink.LineTo(p.X, p.Y);
        }

        private void CurveTo(float dx1, float dy1, float dx2, float dy2, float dx3, float dy3)
        {
            float x1 = _x + dx1, y1 = _y + dy1;
            float x2 = x1 + dx2, y2 = y1 + dy2;
            _x = x2 + dx3;
            _y = y2 + dy3;
            var c1 = _t.Apply(x1, y1);
            var c2 = _t.Apply(x2, y2);
            var p = _t.Apply(_x, _y);
            _sink.CubicTo(c1.X, c1.Y, c2.X, c2.Y, p.X, p.Y);
        }

        private void ClosePath()
        {
            if (!_open)
            {
                return;
            }
            if (_x != _startX || _y != _startY)
            {
                var p = _t.Apply(_startX, _startY);
                _sink.LineTo(p.X, p.Y);
            }
            _sink.Close();
            _open = false;
        }

        public void Finish() => ClosePath();

        private void Stems()
        {
            _stems += _sp / 2;
            _sp = 0;
        }

        public void Run(ReadOnlySpan<byte> code, int depth)
        {
            if (depth > MaxSubrDepth)
            {
                throw new FontFormatException("Charstring subroutines nest too deeply.");
            }
            int p = 0;
            while (p < code.Length && !_ended)
            {
                int b0 = code[p++];
                if (b0 >= 32 || b0 == 28)
                {
                    if (b0 == 28)
                    {
                        Push(I16(code, p));
                        p += 2;
                    }
                    else if (b0 <= 246)
                    {
                        Push(b0 - 139);
                    }
                    else if (b0 <= 250)
                    {
                        Push((b0 - 247) * 256 + code[p++] + 108);
                    }
                    else if (b0 <= 254)
                    {
                        Push(-(b0 - 251) * 256 - code[p++] - 108);
                    }
                    else
                    {
                        Push(I32(code, p) / 65536f);
                        p += 4;
                    }
                    continue;
                }

                var s = _stack;
                switch (b0)
                {
                    case 1: // hstem
                    case 3: // vstem
                    case 18: // hstemhm
                    case 23: // vstemhm
                        Stems();
                        break;
                    case 19: // hintmask
                    case 20: // cntrmask
                        Stems();
                        p += (_stems + 7) / 8;
                        break;
                    case 21: // rmoveto
                    {
                        int a = _sp > 2 ? 1 : 0;
                        MoveTo(_sp > a ? s[a] : 0, _sp > a + 1 ? s[a + 1] : 0);
                        _sp = 0;
                        break;
                    }
                    case 22: // hmoveto
                    {
                        int a = _sp > 1 ? 1 : 0;
                        MoveTo(_sp > a ? s[a] : 0, 0);
                        _sp = 0;
                        break;
                    }
                    case 4: // vmoveto
                    {
                        int a = _sp > 1 ? 1 : 0;
                        MoveTo(0, _sp > a ? s[a] : 0);
                        _sp = 0;
                        break;
                    }
                    case 5: // rlineto
                        for (int i = 0; i + 1 < _sp; i += 2)
                        {
                            LineTo(s[i], s[i + 1]);
                        }
                        _sp = 0;
                        break;
                    case 6: // hlineto
                    case 7: // vlineto
                    {
                        bool horizontal = b0 == 6;
                        for (int i = 0; i < _sp; i++)
                        {
                            if (horizontal)
                            {
                                LineTo(s[i], 0);
                            }
                            else
                            {
                                LineTo(0, s[i]);
                            }
                            horizontal = !horizontal;
                        }
                        _sp = 0;
                        break;
                    }
                    case 8: // rrcurveto
                        for (int i = 0; i + 5 < _sp; i += 6)
                        {
                            CurveTo(s[i], s[i + 1], s[i + 2], s[i + 3], s[i + 4], s[i + 5]);
                        }
                        _sp = 0;
                        break;
                    case 24: // rcurveline
                    {
                        int i = 0;
                        for (; i + 7 < _sp; i += 6)
                        {
                            CurveTo(s[i], s[i + 1], s[i + 2], s[i + 3], s[i + 4], s[i + 5]);
                        }
                        if (i + 1 < _sp)
                        {
                            LineTo(s[i], s[i + 1]);
                        }
                        _sp = 0;
                        break;
                    }
                    case 25: // rlinecurve
                    {
                        int i = 0;
                        for (; i + 7 < _sp; i += 2)
                        {
                            LineTo(s[i], s[i + 1]);
                        }
                        if (i + 5 < _sp)
                        {
                            CurveTo(s[i], s[i + 1], s[i + 2], s[i + 3], s[i + 4], s[i + 5]);
                        }
                        _sp = 0;
                        break;
                    }
                    case 26: // vvcurveto
                    {
                        int i = 0;
                        float dx1 = 0;
                        if ((_sp & 1) != 0)
                        {
                            dx1 = s[0];
                            i = 1;
                        }
                        for (; i + 3 < _sp; i += 4)
                        {
                            CurveTo(dx1, s[i], s[i + 1], s[i + 2], 0, s[i + 3]);
                            dx1 = 0;
                        }
                        _sp = 0;
                        break;
                    }
                    case 27: // hhcurveto
                    {
                        int i = 0;
                        float dy1 = 0;
                        if ((_sp & 1) != 0)
                        {
                            dy1 = s[0];
                            i = 1;
                        }
                        for (; i + 3 < _sp; i += 4)
                        {
                            CurveTo(s[i], dy1, s[i + 1], s[i + 2], s[i + 3], 0);
                            dy1 = 0;
                        }
                        _sp = 0;
                        break;
                    }
                    case 30: // vhcurveto
                    case 31: // hvcurveto
                    {
                        bool horizontal = b0 == 31;
                        for (int i = 0; i + 3 < _sp; i += 4)
                        {
                            float last = _sp - i == 5 ? s[i + 4] : 0;
                            if (horizontal)
                            {
                                CurveTo(s[i], 0, s[i + 1], s[i + 2], last, s[i + 3]);
                            }
                            else
                            {
                                CurveTo(0, s[i], s[i + 1], s[i + 2], s[i + 3], last);
                            }
                            horizontal = !horizontal;
                        }
                        _sp = 0;
                        break;
                    }
                    case 10: // callsubr
                    case 29: // callgsubr
                    {
                        var index = b0 == 10 ? _lsubrs : _gsubrs;
                        int n = (int)Pop() + index.SubrBias;
                        if ((uint)n >= (uint)index.Count)
                        {
                            throw new FontFormatException("Charstring subroutine index out of range.");
                        }
                        Run(index.Get(_cff, n), depth + 1);
                        break;
                    }
                    case 11: // return
                        return;
                    case 14: // endchar
                        // A 4-argument endchar (seac accent composition) is not supported; the base outline is kept.
                        ClosePath();
                        _sp = 0;
                        _ended = true;
                        return;
                    case 12:
                        Escape(code[p++]);
                        break;
                    default:
                        // Reserved operators: ignore and clear, as other rasterizers do.
                        _sp = 0;
                        break;
                }
            }
        }

        private void Escape(int op)
        {
            var s = _stack;
            switch (op)
            {
                case 35 when _sp >= 13: // flex
                    CurveTo(s[0], s[1], s[2], s[3], s[4], s[5]);
                    CurveTo(s[6], s[7], s[8], s[9], s[10], s[11]);
                    break;
                case 34 when _sp >= 7: // hflex
                    CurveTo(s[0], 0, s[1], s[2], s[3], 0);
                    CurveTo(s[4], 0, s[5], -s[2], s[6], 0);
                    break;
                case 36 when _sp >= 9: // hflex1
                    CurveTo(s[0], s[1], s[2], s[3], s[4], 0);
                    CurveTo(s[5], 0, s[6], s[7], s[8], -(s[1] + s[3] + s[7]));
                    break;
                case 37 when _sp >= 11: // flex1
                {
                    float dx = s[0] + s[2] + s[4] + s[6] + s[8];
                    float dy = s[1] + s[3] + s[5] + s[7] + s[9];
                    CurveTo(s[0], s[1], s[2], s[3], s[4], s[5]);
                    if (MathF.Abs(dx) > MathF.Abs(dy))
                    {
                        CurveTo(s[6], s[7], s[8], s[9], s[10], -dy);
                    }
                    else
                    {
                        CurveTo(s[6], s[7], s[8], s[9], -dx, s[10]);
                    }
                    break;
                }
                case 9 when _sp >= 1: s[_sp - 1] = MathF.Abs(s[_sp - 1]); return; // abs
                case 10 when _sp >= 2: _sp--; s[_sp - 1] += s[_sp]; return; // add
                case 11 when _sp >= 2: _sp--; s[_sp - 1] -= s[_sp]; return; // sub
                case 12 when _sp >= 2: _sp--; s[_sp - 1] = s[_sp] == 0 ? 0 : s[_sp - 1] / s[_sp]; return; // div
                case 14 when _sp >= 1: s[_sp - 1] = -s[_sp - 1]; return; // neg
                case 18 when _sp >= 1: _sp--; return; // drop
                case 24 when _sp >= 2: _sp--; s[_sp - 1] *= s[_sp]; return; // mul
                case 26 when _sp >= 1: s[_sp - 1] = MathF.Sqrt(MathF.Max(0, s[_sp - 1])); return; // sqrt
                case 27 when _sp >= 1: Push(s[_sp - 1]); return; // dup
                case 28 when _sp >= 2: (s[_sp - 1], s[_sp - 2]) = (s[_sp - 2], s[_sp - 1]); return; // exch
                default:
                    break;
            }
            _sp = 0;
        }
    }
}
