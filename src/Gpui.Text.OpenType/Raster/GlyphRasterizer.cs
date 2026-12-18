using System.Numerics;

namespace Gpui.Text.OpenType.Raster;

/// <summary>
/// Integer pixel bounds of a rasterized glyph relative to its origin (the pen position on the
/// baseline), with y pointing down: <see cref="Y"/> is negative for glyphs above the baseline.
/// </summary>
public readonly record struct RasterBounds(int X, int Y, int Width, int Height)
{
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public int Right => X + Width;

    public int Bottom => Y + Height;
}

/// <summary>
/// Rasterizes glyph outlines to 8-bit alpha masks. The glyph is scaled to
/// <c>pixelSize</c> pixels per em (font size × scale factor) and shifted right/down by a
/// subpixel offset in [0, 1). Outlines are not hinted. Instances reuse their scratch buffers and
/// are not thread-safe; use <see cref="Shared"/> for a per-thread instance.
/// </summary>
public sealed class GlyphRasterizer : IDisposable
{
    [ThreadStatic]
    private static GlyphRasterizer? t_shared;

    private readonly CoverageRasterizer _coverage = new();

    /// <summary>A rasterizer owned by the current thread.</summary>
    public static GlyphRasterizer Shared => t_shared ??= new GlyphRasterizer();

    private static OutlineTransform DeviceTransform(FontFace face, float pixelSize, Vector2 offset, float dx, float dy)
    {
        float s = pixelSize / face.UnitsPerEm;
        return new OutlineTransform(s, 0, 0, -s, offset.X + dx, offset.Y + dy);
    }

    /// <summary>Computes the pixel bounds of the glyph's coverage. Empty for blank glyphs.</summary>
    public RasterBounds GetRasterBounds(FontFace face, GlyphId glyph, float pixelSize, Vector2 subpixelOffset)
    {
        ArgumentNullException.ThrowIfNull(face);
        var sink = new FlatteningSink<LineBounds>(default, DeviceTransform(face, pixelSize, subpixelOffset, 0, 0));
        if (!face.GetGlyphOutline(glyph, ref sink))
        {
            return default;
        }
        sink.Close();
        var b = sink.Lines;
        if (!b.Any || b.XMax <= b.XMin || b.YMax <= b.YMin)
        {
            return default;
        }
        int left = (int)MathF.Floor(b.XMin);
        int top = (int)MathF.Floor(b.YMin);
        int right = (int)MathF.Ceiling(b.XMax);
        int bottom = (int)MathF.Ceiling(b.YMax);
        return new RasterBounds(left, top, right - left, bottom - top);
    }

    /// <summary>
    /// Renders the glyph's coverage for <paramref name="bounds"/> (normally from
    /// <see cref="GetRasterBounds"/>) into <paramref name="destination"/>, one byte per pixel with
    /// rows <paramref name="stride"/> bytes apart. Returns false when the glyph has no outline.
    /// </summary>
    public bool Rasterize(FontFace face, GlyphId glyph, float pixelSize, Vector2 subpixelOffset, RasterBounds bounds, Span<byte> destination, int stride)
    {
        ArgumentNullException.ThrowIfNull(face);
        if (bounds.IsEmpty)
        {
            return false;
        }
        _coverage.Reset(bounds.Width, bounds.Height);
        var sink = new FlatteningSink<CoverageRasterizer>(_coverage, DeviceTransform(face, pixelSize, subpixelOffset, -bounds.X, -bounds.Y));
        bool ok = face.GetGlyphOutline(glyph, ref sink);
        sink.Close();
        _coverage.Resolve(destination, stride);
        return ok;
    }

    /// <summary>Convenience overload that allocates a tightly packed mask.</summary>
    public byte[] Rasterize(FontFace face, GlyphId glyph, float pixelSize, Vector2 subpixelOffset, out RasterBounds bounds)
    {
        bounds = GetRasterBounds(face, glyph, pixelSize, subpixelOffset);
        if (bounds.IsEmpty)
        {
            return [];
        }
        var mask = new byte[bounds.Width * bounds.Height];
        Rasterize(face, glyph, pixelSize, subpixelOffset, bounds, mask, bounds.Width);
        return mask;
    }

    public void Dispose() => _coverage.Dispose();
}
