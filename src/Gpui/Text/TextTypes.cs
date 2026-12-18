namespace Gpui;

public readonly record struct FontId(uint Value);

public readonly record struct GlyphId(uint Value);

/// <summary>Font-wide metrics in font units (divide by <see cref="UnitsPerEm"/> and multiply by the font size).</summary>
public readonly record struct FontMetrics(
    uint UnitsPerEm,
    float Ascent,
    float Descent,
    float LineGap,
    float UnderlinePosition,
    float UnderlineThickness,
    float CapHeight,
    float XHeight,
    Bounds<Pixels> BoundingBox)
{
    public Pixels AscentFor(Pixels fontSize) => fontSize * (Ascent / UnitsPerEm);

    /// <summary>Descent as a positive distance below the baseline.</summary>
    public Pixels DescentFor(Pixels fontSize) => fontSize * (-Descent / UnitsPerEm);

    public Pixels UnderlinePositionFor(Pixels fontSize) => fontSize * (UnderlinePosition / UnitsPerEm);

    public Pixels UnderlineThicknessFor(Pixels fontSize) => fontSize * (UnderlineThickness / UnitsPerEm);
}

/// <summary>Everything that determines a rasterized glyph bitmap. Used as the atlas key.</summary>
/// <remarks>Equality and hashing are hand-written: this is looked up for every painted glyph.</remarks>
public readonly record struct RenderGlyphParams(
    FontId FontId,
    GlyphId GlyphId,
    Pixels FontSize,
    byte SubpixelVariantX,
    byte SubpixelVariantY,
    float ScaleFactor,
    bool IsEmoji,
    bool SubpixelRendering = false,
    byte Dilation = 0)
{
    private ulong PackedFlags =>
        SubpixelVariantX | ((ulong)SubpixelVariantY << 8) | ((ulong)Dilation << 16) | (IsEmoji ? 1UL << 24 : 0) | (SubpixelRendering ? 1UL << 25 : 0);

    public bool Equals(RenderGlyphParams other) =>
        FontId.Value == other.FontId.Value
        && GlyphId.Value == other.GlyphId.Value
        && BitConverter.SingleToUInt32Bits(FontSize.Value) == BitConverter.SingleToUInt32Bits(other.FontSize.Value)
        && BitConverter.SingleToUInt32Bits(ScaleFactor) == BitConverter.SingleToUInt32Bits(other.ScaleFactor)
        && PackedFlags == other.PackedFlags;

    public override int GetHashCode()
    {
        ulong a = ((ulong)FontId.Value << 32) | GlyphId.Value;
        ulong b = ((ulong)BitConverter.SingleToUInt32Bits(FontSize.Value) << 32) | BitConverter.SingleToUInt32Bits(ScaleFactor);
        ulong h = (a * 0x9E3779B97F4A7C15UL) ^ (b * 0xC2B2AE3D27D4EB4FUL) ^ (PackedFlags * 0x165667B19E3779F9UL);
        return (int)(h ^ (h >> 32));
    }
}

/// <summary>A run of text in one font; <see cref="Length"/> is in UTF-16 code units.</summary>
public readonly record struct FontRun(int Length, FontId FontId);

/// <summary>A positioned glyph. <see cref="Index"/> is the UTF-16 offset of its cluster.</summary>
public readonly record struct ShapedGlyph(GlyphId Id, Point<Pixels> Position, int Index, bool IsEmoji);

public sealed class ShapedRun(FontId fontId, ShapedGlyph[] glyphs)
{
    public FontId FontId { get; } = fontId;

    public ShapedGlyph[] Glyphs { get; } = glyphs;
}

/// <summary>A shaped line of text: glyph runs positioned along a baseline at y = ascent.</summary>
public sealed class LineLayout
{
    public Pixels FontSize { get; init; }
    public Pixels Width { get; init; }
    public Pixels Ascent { get; init; }
    public Pixels Descent { get; init; }
    public ShapedRun[] Runs { get; init; } = [];

    /// <summary>Length of the shaped text in UTF-16 code units.</summary>
    public int Length { get; init; }

    public static LineLayout Empty(Pixels fontSize) => new() { FontSize = fontSize };

    /// <summary>The x position of the glyph at UTF-16 <paramref name="index"/>, or the width at the end.</summary>
    public Pixels XForIndex(int index)
    {
        foreach (ShapedRun run in Runs)
        {
            foreach (ShapedGlyph glyph in run.Glyphs)
            {
                if (glyph.Index >= index)
                {
                    return glyph.Position.X;
                }
            }
        }
        return Width;
    }

    /// <summary>The UTF-16 index of the glyph closest to <paramref name="x"/>.</summary>
    public int ClosestIndexForX(Pixels x)
    {
        Pixels previousX = Pixels.Zero;
        int previousIndex = 0;
        foreach (ShapedRun run in Runs)
        {
            foreach (ShapedGlyph glyph in run.Glyphs)
            {
                if (glyph.Position.X >= x)
                {
                    return glyph.Position.X - x < x - previousX ? glyph.Index : previousIndex;
                }
                previousX = glyph.Position.X;
                previousIndex = glyph.Index;
            }
        }
        return Width - x < x - previousX ? Length : previousIndex;
    }
}

/// <summary>Font discovery, shaping and rasterization provided by each platform.</summary>
public interface IPlatformTextSystem
{
    void AddFonts(IEnumerable<ReadOnlyMemory<byte>> fonts);

    IReadOnlyList<string> AllFontNames();

    /// <summary>Resolves a font request to a loaded face, falling back to a default face.</summary>
    FontId FontId(Font font);

    FontMetrics FontMetrics(FontId fontId);

    Bounds<Pixels> TypographicBounds(FontId fontId, GlyphId glyphId);

    Size<Pixels> Advance(FontId fontId, GlyphId glyphId);

    GlyphId? GlyphForChar(FontId fontId, int codepoint);

    /// <summary>The pixel bounds of the glyph's bitmap relative to its integer origin.</summary>
    Bounds<DevicePixels> GlyphRasterBounds(in RenderGlyphParams glyph);

    /// <summary>Rasterizes into an alpha mask (or BGRA for emoji) of the given bounds.</summary>
    RasterizedTile? RasterizeGlyph(in RenderGlyphParams glyph, Bounds<DevicePixels> rasterBounds);

    /// <summary>Shapes one line (no newlines) using the given font runs.</summary>
    LineLayout LayoutLine(ReadOnlySpan<char> text, Pixels fontSize, ReadOnlySpan<FontRun> runs);
}
