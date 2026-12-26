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
    byte Dilation = 0,
    byte BlurRadius = 0)
{
    // BlurRadius (port-only, text shadows): the CSS blur radius in device pixels; the mask is blurred with σ = radius / 2.
    private ulong PackedFlags =>
        SubpixelVariantX | ((ulong)SubpixelVariantY << 8) | ((ulong)Dilation << 16) | (IsEmoji ? 1UL << 24 : 0) | (SubpixelRendering ? 1UL << 25 : 0)
        | ((ulong)BlurRadius << 26);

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
/// <param name="LetterSpacing">Port-only: extra space after each cluster, applied by <see cref="TextSystem"/> after shaping (platform shapers ignore it).</param>
public readonly record struct FontRun(int Length, FontId FontId, Pixels LetterSpacing = default);

/// <summary>A positioned glyph. <see cref="Index"/> is the UTF-16 offset of its cluster.</summary>
public readonly record struct ShapedGlyph(GlyphId Id, Point<Pixels> Position, int Index, bool IsEmoji);

/// <summary>
/// Glyphs of one font and one bidi embedding level, in visual (left-to-right) order. In a
/// right-to-left run the glyphs' <see cref="ShapedGlyph.Index"/> values decrease from left to right.
/// </summary>
/// <param name="bidiLevel">The UAX #9 embedding level; defaults to 0 or 1 by <paramref name="direction"/>.</param>
public sealed class ShapedRun(FontId fontId, ShapedGlyph[] glyphs, TextDirection direction = TextDirection.LeftToRight, byte? bidiLevel = null)
{
    public FontId FontId { get; } = fontId;

    public ShapedGlyph[] Glyphs { get; } = glyphs;

    public TextDirection Direction { get; } = direction;

    /// <summary>The run's resolved bidi embedding level (odd for right-to-left).</summary>
    public byte BidiLevel { get; } = bidiLevel ?? (direction == TextDirection.RightToLeft ? (byte)1 : (byte)0);
}

/// <summary>The direction of a shaped run.</summary>
public enum TextDirection : byte
{
    LeftToRight,
    RightToLeft,
}

/// <summary>A shaped line of text: glyph runs positioned along a baseline at y = ascent.</summary>
public sealed class LineLayout
{
    public Pixels FontSize { get; init; }
    public Pixels Width { get; init; }
    public Pixels Ascent { get; init; }
    public Pixels Descent { get; init; }
    public ShapedRun[] Runs { get; init; } = [];

    /// <summary>
    /// End of the shaped text in UTF-16 code units. For a whole line this is its length; for a
    /// visual row of a wrapped line (<see cref="WrappedLine.Rows"/>) the row covers the logical
    /// range [<see cref="Start"/>, <see cref="Length"/>) of the paragraph and glyph indices are
    /// paragraph offsets.
    /// </summary>
    public int Length { get; init; }

    /// <summary>First UTF-16 offset covered by this layout (non-zero only for rows of wrapped lines).</summary>
    public int Start { get; init; }

    /// <summary>The paragraph's base direction (UAX #9 P2–P3, the first strong character).</summary>
    public TextDirection ParagraphDirection { get; init; }

    public static LineLayout Empty(Pixels fontSize) => new() { FontSize = fontSize };

    /// <summary>True when some run is right-to-left, so glyph order is not logical order.</summary>
    public bool HasRightToLeft
    {
        get
        {
            foreach (ShapedRun run in Runs)
            {
                if (run.Direction == TextDirection.RightToLeft)
                {
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// The x position of the caret before UTF-16 <paramref name="index"/> (the leading edge of its
    /// cluster: the left edge in left-to-right runs, the right edge in right-to-left runs), or of
    /// the end of the text for <c>index &gt;= Length</c>. Inside a multi-character cluster (a
    /// ligature) the position is interpolated across the cluster.
    /// </summary>
    public Pixels XForIndex(int index)
    {
        if (!HasRightToLeft)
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

        index = Math.Clamp(index, Start, Length);
        // The cluster containing index: the largest cluster start at or before it.
        int cluster = -1;
        foreach (ShapedRun run in Runs)
        {
            foreach (ShapedGlyph glyph in run.Glyphs)
            {
                if (glyph.Index <= index && glyph.Index > cluster)
                {
                    cluster = glyph.Index;
                }
            }
        }
        if (cluster < 0)
        {
            return Pixels.Zero;
        }
        ClusterExtent(cluster, out float left, out float right, out bool rtl);
        int end = ClusterEnd(cluster);
        float f = end > cluster ? (float)(index - cluster) / (end - cluster) : 0f;
        return new Pixels(rtl ? right - (f * (right - left)) : left + (f * (right - left)));
    }

    /// <summary>The UTF-16 caret index closest to <paramref name="x"/>.</summary>
    public int ClosestIndexForX(Pixels x)
    {
        if (!HasRightToLeft)
        {
            Pixels previousX = Pixels.Zero;
            int previousIndex = Start;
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

        // The glyph under x (or the nearest one at either end), in visual order; a glyph's right
        // edge is the next glyph's x, or the width for the last one.
        float px = x.Value;
        ShapedGlyph? hit = null;
        float hitLeft = 0, hitRight = 0;
        bool hitRtl = false;
        ShapedGlyph? previous = null;
        float previousLeft = 0;
        bool previousRtl = false;
        foreach (ShapedRun run in Runs)
        {
            foreach (ShapedGlyph glyph in run.Glyphs)
            {
                float left = glyph.Position.X.Value;
                if (hit is null && previous is not null && px < left)
                {
                    (hit, hitLeft, hitRight, hitRtl) = (previous, previousLeft, left, previousRtl);
                }
                previous = glyph;
                previousLeft = left;
                previousRtl = run.Direction == TextDirection.RightToLeft;
            }
        }
        if (previous is null)
        {
            return Start;
        }
        if (hit is null)
        {
            (hit, hitLeft, hitRight, hitRtl) = (previous, previousLeft, Width.Value, previousRtl);
        }
        int cluster = hit.Value.Index;
        int end = ClusterEnd(cluster);
        float width = hitRight - hitLeft;
        float f = width > 0 ? Math.Clamp((px - hitLeft) / width, 0f, 1f) : 0f;
        if (hitRtl)
        {
            f = 1f - f;
        }
        if (end - cluster <= 2)
        {
            // One character (possibly a surrogate pair): snap to the nearer edge.
            return f < 0.5f ? cluster : end;
        }
        return cluster + (int)MathF.Round(f * (end - cluster));
    }

    /// <summary>The first cluster start after <paramref name="cluster"/>, or <see cref="Length"/>.</summary>
    private int ClusterEnd(int cluster)
    {
        int end = Length;
        foreach (ShapedRun run in Runs)
        {
            foreach (ShapedGlyph glyph in run.Glyphs)
            {
                if (glyph.Index > cluster && glyph.Index < end)
                {
                    end = glyph.Index;
                }
            }
        }
        return end;
    }

    /// <summary>The visual extent of the glyphs of a cluster (a glyph's right edge is the next glyph's x).</summary>
    private void ClusterExtent(int cluster, out float left, out float right, out bool rtl)
    {
        left = float.MaxValue;
        right = float.MinValue;
        rtl = false;
        bool previousInCluster = false;
        foreach (ShapedRun run in Runs)
        {
            foreach (ShapedGlyph glyph in run.Glyphs)
            {
                float x = glyph.Position.X.Value;
                if (previousInCluster)
                {
                    right = MathF.Max(right, x);
                }
                previousInCluster = glyph.Index == cluster;
                if (previousInCluster)
                {
                    left = MathF.Min(left, x);
                    right = MathF.Max(right, x);
                    rtl = run.Direction == TextDirection.RightToLeft;
                }
            }
        }
        if (previousInCluster)
        {
            right = MathF.Max(right, Width.Value);
        }
        if (left > right)
        {
            left = right = 0;
        }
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

    /// <summary>
    /// The face of exactly <paramref name="font"/>'s family, or null when the family isn't available
    /// (Rust's <c>lookup_font</c> returning <c>Direct</c>; <see cref="FontId(Font)"/> falls back instead).
    /// </summary>
    FontId? FindFontId(Font font) => null;

    /// <summary>The font file behind a face and the face's index in it (Rust's <c>font_data</c>), for SVG text.</summary>
    FontData? FontData(FontId fontId) => null;

    /// <summary>A face, not in <paramref name="excluded"/>, with a glyph for <paramref name="codepoint"/> (Rust's <c>fallback_font</c>).</summary>
    FontId? FallbackFont(FontId baseFont, int codepoint, IReadOnlyList<FontId> excluded) => null;

    /// <summary>The installed family for a CSS generic family (Rust's <c>generic_font_family</c>).</summary>
    string? GenericFontFamily(GenericFontFamily family) => null;

    /// <summary>
    /// The rendering mode <see cref="TextRenderingMode.PlatformDefault"/> resolves to for a font at a size (Rust's
    /// <c>recommended_rendering_mode</c>); never <see cref="TextRenderingMode.PlatformDefault"/>. Grayscale by default.
    /// </summary>
    TextRenderingMode RecommendedRenderingMode(FontId fontId, Pixels fontSize) => TextRenderingMode.Grayscale;

    /// <summary>
    /// Records the desktop's preferred antialiasing, which <see cref="RecommendedRenderingMode"/> follows where the
    /// text system honors it (Rust's <c>CosmicTextSystem::set_system_rendering_mode</c>). True if it changed.
    /// </summary>
    bool SetSystemRenderingMode(SystemTextRenderingMode mode) => false;
}

/// <summary>The desktop's preferred antialiasing (Rust's <c>SystemTextRenderingMode</c>), from its font settings.</summary>
public enum SystemTextRenderingMode : byte
{
    /// <summary>Subpixel antialiasing for a horizontal RGB panel (the default, as in Rust).</summary>
    Subpixel,

    /// <summary>Grayscale antialiasing.</summary>
    Grayscale,
}

/// <summary>A font file and the index of a face in it (Rust's <c>FontData</c>).</summary>
public readonly record struct FontData(ReadOnlyMemory<byte> Data, int Index);

/// <summary>CSS generic font families (Rust's <c>GenericFontFamily</c>).</summary>
public enum GenericFontFamily : byte
{
    Serif,
    SansSerif,
    Monospace,
    Cursive,
    Fantasy,
}
