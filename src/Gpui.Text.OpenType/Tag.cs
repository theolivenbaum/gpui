using System.Runtime.CompilerServices;

namespace Gpui.Text.OpenType;

/// <summary>A four-byte OpenType tag such as <c>'glyf'</c> or <c>'liga'</c>.</summary>
public readonly record struct Tag(uint Value) : ISpanFormattable
{
    /// <summary>Creates a tag from up to four ASCII characters, padding with spaces.</summary>
    public static Tag Create(ReadOnlySpan<char> text)
    {
        uint v = 0;
        for (int i = 0; i < 4; i++)
        {
            char c = i < text.Length ? text[i] : ' ';
            if (c > 0x7F)
            {
                throw new ArgumentException("Tags must be ASCII.", nameof(text));
            }
            v = v << 8 | c;
        }
        return new Tag(v);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Tag Create(char a, char b, char c, char d) =>
        new((uint)a << 24 | (uint)b << 16 | (uint)c << 8 | d);

    public static implicit operator Tag(string text) => Create(text);

    public override string ToString() => string.Create(4, Value, static (span, v) =>
    {
        span[0] = (char)(v >> 24 & 0xFF);
        span[1] = (char)(v >> 16 & 0xFF);
        span[2] = (char)(v >> 8 & 0xFF);
        span[3] = (char)(v & 0xFF);
    });

    public string ToString(string? format, IFormatProvider? formatProvider) => ToString();

    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
    {
        if (destination.Length < 4)
        {
            charsWritten = 0;
            return false;
        }
        destination[0] = (char)(Value >> 24 & 0xFF);
        destination[1] = (char)(Value >> 16 & 0xFF);
        destination[2] = (char)(Value >> 8 & 0xFF);
        destination[3] = (char)(Value & 0xFF);
        charsWritten = 4;
        return true;
    }
}

/// <summary>Well-known tags.</summary>
public static class Tags
{
    public static readonly Tag Head = Tag.Create('h', 'e', 'a', 'd');
    public static readonly Tag Hhea = Tag.Create('h', 'h', 'e', 'a');
    public static readonly Tag Maxp = Tag.Create('m', 'a', 'x', 'p');
    public static readonly Tag Os2 = Tag.Create('O', 'S', '/', '2');
    public static readonly Tag Name = Tag.Create('n', 'a', 'm', 'e');
    public static readonly Tag Post = Tag.Create('p', 'o', 's', 't');
    public static readonly Tag Cmap = Tag.Create('c', 'm', 'a', 'p');
    public static readonly Tag Hmtx = Tag.Create('h', 'm', 't', 'x');
    public static readonly Tag Loca = Tag.Create('l', 'o', 'c', 'a');
    public static readonly Tag Glyf = Tag.Create('g', 'l', 'y', 'f');
    public static readonly Tag Cff = Tag.Create('C', 'F', 'F', ' ');
    public static readonly Tag Cff2 = Tag.Create('C', 'F', 'F', '2');
    public static readonly Tag Kern = Tag.Create('k', 'e', 'r', 'n');
    public static readonly Tag Gdef = Tag.Create('G', 'D', 'E', 'F');
    public static readonly Tag Gsub = Tag.Create('G', 'S', 'U', 'B');
    public static readonly Tag Gpos = Tag.Create('G', 'P', 'O', 'S');
    public static readonly Tag Fvar = Tag.Create('f', 'v', 'a', 'r');
    public static readonly Tag Colr = Tag.Create('C', 'O', 'L', 'R');
    public static readonly Tag Cbdt = Tag.Create('C', 'B', 'D', 'T');
    public static readonly Tag Sbix = Tag.Create('s', 'b', 'i', 'x');

    // Scripts.
    public static readonly Tag ScriptDefault = Tag.Create('D', 'F', 'L', 'T');
    public static readonly Tag ScriptLatin = Tag.Create('l', 'a', 't', 'n');

    // Features.
    public static readonly Tag Ccmp = Tag.Create('c', 'c', 'm', 'p');
    public static readonly Tag Locl = Tag.Create('l', 'o', 'c', 'l');
    public static readonly Tag Rlig = Tag.Create('r', 'l', 'i', 'g');
    public static readonly Tag Liga = Tag.Create('l', 'i', 'g', 'a');
    public static readonly Tag Clig = Tag.Create('c', 'l', 'i', 'g');
    public static readonly Tag Calt = Tag.Create('c', 'a', 'l', 't');
    public static readonly Tag Rclt = Tag.Create('r', 'c', 'l', 't');
    public static readonly Tag KernFeature = Tag.Create('k', 'e', 'r', 'n');
    public static readonly Tag Mark = Tag.Create('m', 'a', 'r', 'k');
    public static readonly Tag Mkmk = Tag.Create('m', 'k', 'm', 'k');
    public static readonly Tag Dist = Tag.Create('d', 'i', 's', 't');
}
