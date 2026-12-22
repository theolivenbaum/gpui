namespace Gpui;

public enum AtlasKeyKind : byte
{
    Glyph,
    Svg,
    Image,
}

/// <summary>
/// What a sprite atlas caches. A struct so per-frame lookups don't allocate: glyph keys carry
/// <see cref="RenderGlyphParams"/>; SVG and image keys carry an id, a size and a frame index.
/// </summary>
public readonly record struct AtlasKey(AtlasKeyKind Kind, RenderGlyphParams Glyph, ulong Id, Size<DevicePixels> Size, int Frame)
{
    public static AtlasKey ForGlyph(in RenderGlyphParams glyph) => new(AtlasKeyKind.Glyph, glyph, 0, default, 0);

    public static AtlasKey ForSvg(ulong pathHash, Size<DevicePixels> size) => new(AtlasKeyKind.Svg, default, pathHash, size, 0);

    public static AtlasKey ForImage(ulong imageId, int frame) => new(AtlasKeyKind.Image, default, imageId, default, frame);

    /// <summary>A vector image rasterized at a paint size (Rust's <c>SvgRasterKey</c>).</summary>
    public static AtlasKey ForSvgImage(ulong imageId, Size<DevicePixels> size) => new(AtlasKeyKind.Image, default, imageId, size, 0);

    public bool Equals(AtlasKey other) =>
        Kind == other.Kind && Glyph.Equals(other.Glyph) && Id == other.Id && Size == other.Size && Frame == other.Frame;

    public override int GetHashCode() => Kind switch
    {
        AtlasKeyKind.Glyph => Glyph.GetHashCode(),
        AtlasKeyKind.Svg or AtlasKeyKind.Image => HashCode.Combine(Kind, Id, Size, Frame),
    };

    public AtlasTextureKind TextureKind => Kind switch
    {
        AtlasKeyKind.Glyph => Glyph.IsEmoji ? AtlasTextureKind.Polychrome : Glyph.SubpixelRendering ? AtlasTextureKind.Subpixel : AtlasTextureKind.Monochrome,
        AtlasKeyKind.Svg => AtlasTextureKind.Monochrome,
        AtlasKeyKind.Image => AtlasTextureKind.Polychrome,
    };
}

/// <summary>
/// Pixels for a new tile: one byte of coverage per pixel for monochrome tiles, premultiplied BGRA
/// for polychrome tiles, or B, G, R coverage and an unused byte per pixel for subpixel tiles, rows
/// tightly packed.
/// </summary>
public sealed record RasterizedTile(Size<DevicePixels> Size, byte[] Bytes);

/// <summary>Caches rasterized sprites in GPU (or CPU) textures.</summary>
public interface IPlatformAtlas
{
    /// <summary>
    /// Returns the cached tile for <paramref name="key"/>, calling <paramref name="build"/> on a
    /// miss. Returns null when the build produced nothing (e.g. a whitespace glyph).
    /// </summary>
    AtlasTile? GetOrInsertWith(in AtlasKey key, Func<AtlasKey, RasterizedTile?> build);

    /// <summary>
    /// Frees <paramref name="key"/>'s tile (Rust's <c>PlatformAtlas::remove</c>): its space may be handed to a later
    /// tile. Sprites already recorded with it must not be drawn again.
    /// </summary>
    void Remove(in AtlasKey key);

    /// <summary>
    /// Rewrites <paramref name="region"/> (relative to the tile's top-left texel) of <paramref name="key"/>'s cached tile
    /// in place, from <paramref name="pixels"/>: rows <paramref name="sourceStride"/> bytes apart, the first at the
    /// region's top-left pixel, in the tile's format. GPU atlases upload only that region before the next frame they
    /// draw. Returns false, changing nothing, when no tile is cached for the key or the region isn't inside it; the
    /// default implementation (an atlas without in-place updates) removes the tile so the caller inserts it again.
    /// </summary>
    bool UpdateTile(in AtlasKey key, Bounds<DevicePixels> region, ReadOnlySpan<byte> pixels, int sourceStride)
    {
        Remove(key);
        return false;
    }

    /// <summary>The largest tile side the atlas can hold (Rust's <c>max_texture_dimension</c>).</summary>
    int MaxTextureDimension => int.MaxValue;
}
