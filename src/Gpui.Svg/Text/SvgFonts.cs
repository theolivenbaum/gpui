namespace Gpui.Svg;

/// <summary>A CSS generic font family (usvg's <c>FontFamily</c> variants other than <c>Named</c>).</summary>
public enum SvgGenericFamily : byte
{
    Serif,
    SansSerif,
    Cursive,
    Fantasy,
    Monospace,
}

/// <summary>One entry of a <c>font-family</c> list: a generic family or a named one.</summary>
public readonly record struct SvgFontFamily(SvgGenericFamily? Generic, string? Name)
{
    public static SvgFontFamily Named(string name) => new(null, name);

    public static SvgFontFamily Of(SvgGenericFamily generic) => new(generic, null);

    public override string ToString() => Name ?? Generic switch
    {
        SvgGenericFamily.Serif => "serif",
        SvgGenericFamily.SansSerif => "sans-serif",
        SvgGenericFamily.Cursive => "cursive",
        SvgGenericFamily.Fantasy => "fantasy",
        SvgGenericFamily.Monospace => "monospace",
        null => "",
    };
}

public enum SvgFontStyle : byte
{
    Normal,
    Italic,
    Oblique,
}

public enum SvgFontStretch : byte
{
    UltraCondensed,
    ExtraCondensed,
    Condensed,
    SemiCondensed,
    Normal,
    SemiExpanded,
    Expanded,
    ExtraExpanded,
    UltraExpanded,
}

/// <summary>The font a text span asks for (usvg's <c>Font</c>).</summary>
public sealed record SvgFont(IReadOnlyList<SvgFontFamily> Families, ushort Weight, SvgFontStyle Style, SvgFontStretch Stretch)
{
    public bool Equals(SvgFont? other) =>
        other is not null && Weight == other.Weight && Style == other.Style && Stretch == other.Stretch && Families.SequenceEqual(other.Families);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Weight);
        hash.Add(Style);
        hash.Add(Stretch);
        foreach (SvgFontFamily family in Families)
        {
            hash.Add(family);
        }
        return hash.ToHashCode();
    }
}

/// <summary>Identifies a font a resolver handed out (usvg's <c>FontKey</c>).</summary>
public readonly record struct SvgFontKey(ulong Value);

/// <summary>A font file and the index of the face in it (usvg's <c>FontData</c>).</summary>
public readonly record struct SvgFontData(ReadOnlyMemory<byte> Data, int Index);

/// <summary>
/// Finds fonts for SVG <c>text</c> (usvg's <c>FontResolver</c>). GPUI implements it over its
/// text system so SVG text uses the application's fonts. Without a resolver, text isn't drawn.
/// </summary>
public interface ISvgFontResolver
{
    /// <summary>The font for a span, or null when nothing matches (the span isn't drawn).</summary>
    SvgFontKey? SelectFont(SvgFont font);

    /// <summary>A font, other than those in <paramref name="used"/>, for a character they lack.</summary>
    SvgFontKey? SelectFallback(int codepoint, SvgFont font, IReadOnlyList<SvgFontKey> used);

    /// <summary>The font file behind a key.</summary>
    SvgFontData? Load(SvgFontKey key);
}

/// <summary>Loads files that SVG <c>image</c> elements reference by path (not data URLs).</summary>
public interface ISvgImageResolver
{
    /// <summary>The bytes of <paramref name="href"/> (a path relative to the document), or null to omit the image.</summary>
    byte[]? Load(string href);
}

/// <summary>What an SVG document may load while it renders.</summary>
public sealed record SvgOptions
{
    public static SvgOptions Default { get; } = new();

    /// <summary>Fonts for <c>text</c>; null draws no text.</summary>
    public ISvgFontResolver? FontResolver { get; init; }

    /// <summary>Files for <c>image</c> elements with a path href; null resolves data URLs only (GPUI's <c>parse_svg</c>).</summary>
    public ISvgImageResolver? ImageResolver { get; init; }

    /// <summary>The default font size (usvg's <c>Options::font_size</c>, 12).</summary>
    public float FontSize { get; init; } = 12;

    /// <summary>The family used when no <c>font-family</c> is set (usvg's <c>Options::font_family</c>).</summary>
    public string FontFamily { get; init; } = "Times New Roman";
}
