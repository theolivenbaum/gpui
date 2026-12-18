using System.Buffers;
using System.Runtime.CompilerServices;

namespace Gpui.Text.OpenType.Layout;

/// <summary>Per-glyph shaping state.</summary>
internal struct GlyphInfo
{
    public ushort Glyph;
    /// <summary>GDEF glyph class: 0 unknown, 1 base, 2 ligature, 3 mark, 4 component.</summary>
    public byte GlyphClass;
    public byte Flags;
    public int Cluster;
    public int Codepoint;

    public const byte FlagSubstituted = 1;
    public const byte FlagLigated = 2;
    /// <summary>A default-ignorable character (joiners, variation selectors, ...).</summary>
    public const byte FlagIgnorable = 4;
}

/// <summary>Glyph positioning in font units.</summary>
internal struct GlyphPos
{
    public int XAdvance;
    public int YAdvance;
    public int XOffset;
    public int YOffset;
    /// <summary>For attached marks, the (negative) distance to the glyph they attach to; 0 otherwise.</summary>
    public int AttachTo;
}

/// <summary>
/// A growable, reusable buffer of glyphs being shaped. Storage comes from <see cref="ArrayPool{T}"/>
/// and is kept between uses, so steady-state shaping does not allocate.
/// </summary>
internal sealed class GlyphBuffer : IDisposable
{
    private GlyphInfo[] _info;
    private GlyphPos[] _pos;

    public GlyphBuffer(int capacity = 64)
    {
        _info = ArrayPool<GlyphInfo>.Shared.Rent(capacity);
        _pos = ArrayPool<GlyphPos>.Shared.Rent(capacity);
    }

    public int Count { get; private set; }

    public Span<GlyphInfo> Info => _info.AsSpan(0, Count);

    public Span<GlyphPos> Pos => _pos.AsSpan(0, Count);

    public ref GlyphInfo this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref _info[index];
    }

    public void Clear() => Count = 0;

    private void EnsureCapacity(int needed)
    {
        if (needed <= _info.Length)
        {
            return;
        }
        int size = Math.Max(needed, _info.Length * 2);
        var info = ArrayPool<GlyphInfo>.Shared.Rent(size);
        var pos = ArrayPool<GlyphPos>.Shared.Rent(size);
        _info.AsSpan(0, Count).CopyTo(info);
        _pos.AsSpan(0, Count).CopyTo(pos);
        ArrayPool<GlyphInfo>.Shared.Return(_info);
        ArrayPool<GlyphPos>.Shared.Return(_pos);
        _info = info;
        _pos = pos;
    }

    public void Add(ushort glyph, int cluster, int codepoint)
    {
        EnsureCapacity(Count + 1);
        _info[Count] = new GlyphInfo { Glyph = glyph, Cluster = cluster, Codepoint = codepoint };
        _pos[Count] = default;
        Count++;
    }

    /// <summary>Inserts copies of the glyph at <paramref name="index"/> so it is followed by <paramref name="extra"/> more slots.</summary>
    public void Expand(int index, int extra)
    {
        if (extra <= 0)
        {
            return;
        }
        EnsureCapacity(Count + extra);
        Array.Copy(_info, index + 1, _info, index + 1 + extra, Count - index - 1);
        Array.Copy(_pos, index + 1, _pos, index + 1 + extra, Count - index - 1);
        for (int k = 1; k <= extra; k++)
        {
            _info[index + k] = _info[index];
            _pos[index + k] = _pos[index];
        }
        Count += extra;
    }

    public void RemoveAt(int index)
    {
        Array.Copy(_info, index + 1, _info, index, Count - index - 1);
        Array.Copy(_pos, index + 1, _pos, index, Count - index - 1);
        Count--;
    }

    public void Dispose()
    {
        ArrayPool<GlyphInfo>.Shared.Return(_info);
        ArrayPool<GlyphPos>.Shared.Return(_pos);
        _info = [];
        _pos = [];
        Count = 0;
    }
}
