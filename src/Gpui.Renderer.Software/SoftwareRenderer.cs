using System.Numerics;
using Gpui.Util.Pooling;

namespace Gpui.Renderer.Software;

/// <summary>
/// Rasterizes a <see cref="Scene"/> into a <see cref="Framebuffer"/> on the CPU. Used for
/// headless rendering, screenshots, tests, and as a fallback where no GPU backend runs.
/// </summary>
public sealed class SoftwareRenderer
{
    private readonly PooledList<float> _accumulation = new();
    private readonly PooledList<byte> _coverage = new();

    public SoftwareRenderer(SoftwareAtlas? atlas = null) => Atlas = atlas ?? new SoftwareAtlas();

    public SoftwareAtlas Atlas { get; }

    /// <summary>Background the framebuffer is cleared to (premultiplied BGRA).</summary>
    public uint ClearColor { get; set; } = 0xFFFFFFFF;

    public void Draw(Scene scene, Framebuffer target)
    {
        target.Clear(ClearColor);
        foreach (PrimitiveBatch batch in scene.Batches())
        {
            for (int i = batch.Start; i < batch.Start + batch.Count; i++)
            {
                switch (batch.Kind)
                {
                    case PrimitiveKind.Shadow:
                        DrawShadow(scene.Shadows[i], target);
                        break;
                    case PrimitiveKind.Quad:
                        DrawQuad(scene.Quads[i], target);
                        break;
                    case PrimitiveKind.Path:
                        DrawPath(scene, scene.Paths[i], target);
                        break;
                    case PrimitiveKind.Underline:
                        DrawUnderline(scene.Underlines[i], target);
                        break;
                    case PrimitiveKind.MonochromeSprite:
                        DrawMonochrome(scene.MonochromeSprites[i], target);
                        break;
                    case PrimitiveKind.SubpixelSprite:
                        DrawSubpixel(scene.SubpixelSprites[i], target);
                        break;
                    case PrimitiveKind.PolychromeSprite:
                        DrawPolychrome(scene.PolychromeSprites[i], target);
                        break;
                }
            }
        }
    }

    /// <summary>The pixel rectangle covered by <paramref name="bounds"/> ∩ <paramref name="mask"/> ∩ target.</summary>
    private static bool PixelRect(in Bounds<ScaledPixels> bounds, in ContentMask<ScaledPixels> mask, Framebuffer target, out int x0, out int y0, out int x1, out int y1)
    {
        Bounds<ScaledPixels> clip = bounds.Intersect(mask.Bounds);
        x0 = Math.Max(0, (int)MathF.Floor(clip.Left.Value));
        y0 = Math.Max(0, (int)MathF.Floor(clip.Top.Value));
        x1 = Math.Min(target.Width, (int)MathF.Ceiling(clip.Right.Value));
        y1 = Math.Min(target.Height, (int)MathF.Ceiling(clip.Bottom.Value));
        return x1 > x0 && y1 > y0;
    }

    /// <summary>Fractional coverage of a pixel by the content mask, so clipped edges antialias like the GPU path.</summary>
    private static float MaskCoverage(in ContentMask<ScaledPixels> mask, int x, int y)
    {
        float left = Math.Clamp(mask.Bounds.Left.Value - x, 0f, 1f);
        float right = Math.Clamp(x + 1 - mask.Bounds.Right.Value, 0f, 1f);
        float top = Math.Clamp(mask.Bounds.Top.Value - y, 0f, 1f);
        float bottom = Math.Clamp(y + 1 - mask.Bounds.Bottom.Value, 0f, 1f);
        return (1f - left - right) * (1f - top - bottom);
    }

    private static bool IsPixelAligned(in Bounds<ScaledPixels> b) =>
        b.Left.Value == MathF.Floor(b.Left.Value) && b.Top.Value == MathF.Floor(b.Top.Value)
        && b.Right.Value == MathF.Floor(b.Right.Value) && b.Bottom.Value == MathF.Floor(b.Bottom.Value);

    private static void DrawQuad(in Quad quad, Framebuffer target)
    {
        if (!PixelRect(quad.Bounds, quad.ContentMask, target, out int x0, out int y0, out int x1, out int y1))
        {
            return;
        }
        bool plain = quad.Background.Tag == BackgroundTag.Solid
            && quad.CornerRadii == default
            && (quad.BorderWidths == default || quad.BorderColor.IsTransparent)
            && IsPixelAligned(quad.Bounds.Intersect(quad.ContentMask.Bounds));
        if (plain)
        {
            // Fast path: a SIMD row fill.
            uint color = ColorF.From(quad.Background.SolidColor).ToPremultiplied(1f);
            for (int y = y0; y < y1; y++)
            {
                Blend.OverRow(target.Row(y).Slice(x0, x1 - x0), color);
            }
            return;
        }
        Shaders.PreparedBackground prepared = Shaders.Prepare(quad.Background);
        ColorF borderColor = ColorF.From(quad.BorderColor);
        for (int y = y0; y < y1; y++)
        {
            Span<uint> row = target.Row(y);
            for (int x = x0; x < x1; x++)
            {
                (ColorF color, float coverage) = Shaders.Quad(quad, prepared, borderColor, new Vector2(x + 0.5f, y + 0.5f));
                coverage *= MaskCoverage(quad.ContentMask, x, y);
                if (coverage > 0f && color.A > 0f)
                {
                    row[x] = Blend.Over(color.ToPremultiplied(coverage), row[x]);
                }
            }
        }
    }

    private static void DrawShadow(in Shadow shadow, Framebuffer target)
    {
        if (!PixelRect(shadow.Bounds, shadow.ContentMask, target, out int x0, out int y0, out int x1, out int y1))
        {
            return;
        }
        ColorF color = ColorF.From(shadow.Color);
        var shapeSize = new Vector2(shadow.ShapeBounds.Size.Width.Value, shadow.ShapeBounds.Size.Height.Value);
        Vector2 center = new Vector2(shadow.ShapeBounds.Origin.X.Value, shadow.ShapeBounds.Origin.Y.Value) + (shapeSize / 2f);
        Shaders.BlurredRect prepared = Shaders.PrepareBlurredRoundedRect(shapeSize, shadow.ShapeCornerRadii, shadow.BlurRadius.Value);
        for (int y = y0; y < y1; y++)
        {
            Span<uint> row = target.Row(y);
            for (int x = x0; x < x1; x++)
            {
                var p = new Vector2(x + 0.5f, y + 0.5f);
                float alpha = shadow.BlurRadius.Value == 0f
                    ? Shaders.Saturate(0.5f - Shaders.QuadSdf(p, shadow.ShapeBounds, shadow.ShapeCornerRadii))
                    : Shaders.BlurredRoundedRect(p - center, prepared);
                if (shadow.Inset)
                {
                    alpha = (1f - alpha) * Shaders.Saturate(0.5f - Shaders.QuadSdf(p, shadow.Bounds, shadow.CornerRadii));
                }
                alpha *= MaskCoverage(shadow.ContentMask, x, y);
                if (alpha > 0f)
                {
                    row[x] = Blend.Over(color.ToPremultiplied(alpha), row[x]);
                }
            }
        }
    }

    private static void DrawUnderline(in Underline underline, Framebuffer target)
    {
        if (!PixelRect(underline.Bounds, underline.ContentMask, target, out int x0, out int y0, out int x1, out int y1))
        {
            return;
        }
        ColorF color = ColorF.From(underline.Color);
        float thickness = underline.Thickness.Value;
        for (int y = y0; y < y1; y++)
        {
            Span<uint> row = target.Row(y);
            for (int x = x0; x < x1; x++)
            {
                float alpha;
                if (underline.Wavy)
                {
                    // Distance to a sine wave centered in the bounds, as the shader does.
                    float half = underline.Bounds.Size.Height.Value / 2f;
                    float px = x + 0.5f - underline.Bounds.Origin.X.Value;
                    float py = y + 0.5f - underline.Bounds.Origin.Y.Value - half;
                    float frequency = MathF.PI * 3f * thickness / 8f;
                    float amplitude = 1f / (2f * thickness);
                    float sine = MathF.Sin(px * frequency * (1f / thickness)) * amplitude * thickness;
                    float distance = MathF.Abs(py - sine) - (thickness / 2f);
                    alpha = Shaders.Saturate(0.5f - distance);
                }
                else
                {
                    alpha = 1f;
                }
                alpha *= MaskCoverage(underline.ContentMask, x, y);
                if (alpha > 0)
                {
                    row[x] = Blend.Over(color.ToPremultiplied(alpha), row[x]);
                }
            }
        }
    }

    private void DrawMonochrome(in MonochromeSprite sprite, Framebuffer target)
    {
        AtlasTexture texture = Atlas.Texture(sprite.Tile.TextureId);
        if (texture.Alpha is not { } alpha)
        {
            return;
        }
        if (!sprite.Transformation.IsUnit)
        {
            DrawTransformedMonochrome(sprite, texture, alpha, target);
            return;
        }
        if (!PixelRect(sprite.Bounds, sprite.ContentMask, target, out int x0, out int y0, out int x1, out int y1))
        {
            return;
        }
        ColorF color = ColorF.From(sprite.Color);
        int ox = (int)MathF.Floor(sprite.Bounds.Origin.X.Value);
        int oy = (int)MathF.Floor(sprite.Bounds.Origin.Y.Value);
        int tx = sprite.Tile.Bounds.Origin.X.Value;
        int ty = sprite.Tile.Bounds.Origin.Y.Value;
        int tw = sprite.Tile.Bounds.Size.Width.Value;
        int th = sprite.Tile.Bounds.Size.Height.Value;
        float bw = sprite.Bounds.Size.Width.Value;
        float bh = sprite.Bounds.Size.Height.Value;
        if (MathF.Abs(bw - tw) > 0.5f || MathF.Abs(bh - th) > 0.5f)
        {
            DrawScaledMonochrome(sprite, texture, alpha, color, target, x0, y0, x1, y1);
            return;
        }
        x1 = Math.Min(x1, ox + tw);
        y1 = Math.Min(y1, oy + th);
        x0 = Math.Max(x0, ox);
        y0 = Math.Max(y0, oy);
        if (x1 <= x0)
        {
            return;
        }
        for (int y = y0; y < y1; y++)
        {
            ReadOnlySpan<byte> coverage = alpha.AsSpan(((ty + y - oy) * texture.Size) + tx + (x0 - ox), x1 - x0);
            Blend.OverRowWithCoverage(target.Row(y).Slice(x0, x1 - x0), coverage, color);
        }
    }

    /// <summary>
    /// Draws a mask through its transformation (rotated/scaled SVGs), like the Vulkan shader: every
    /// pixel whose center maps back inside the sprite's bounds samples the tile bilinearly there,
    /// times the content mask's coverage.
    /// </summary>
    private static void DrawTransformedMonochrome(in MonochromeSprite sprite, AtlasTexture texture, byte[] alpha, Framebuffer target)
    {
        TransformationMatrix m = sprite.Transformation;
        float det = (m.M00 * m.M11) - (m.M01 * m.M10);
        float bw = sprite.Bounds.Size.Width.Value, bh = sprite.Bounds.Size.Height.Value;
        if (MathF.Abs(det) < 1e-12f || bw <= 0 || bh <= 0)
        {
            return;
        }
        Bounds<ScaledPixels> transformed = m.TransformBounds(sprite.Bounds);
        if (!PixelRect(transformed, sprite.ContentMask, target, out int x0, out int y0, out int x1, out int y1))
        {
            return;
        }
        // Inverse of the 2×3 affine matrix.
        float i00 = m.M11 / det, i01 = -m.M01 / det, i10 = -m.M10 / det, i11 = m.M00 / det;
        float itx = -((i00 * m.Tx) + (i01 * m.Ty)), ity = -((i10 * m.Tx) + (i11 * m.Ty));
        float bx = sprite.Bounds.Origin.X.Value, by = sprite.Bounds.Origin.Y.Value;
        int tx = sprite.Tile.Bounds.Origin.X.Value, ty = sprite.Tile.Bounds.Origin.Y.Value;
        int tw = sprite.Tile.Bounds.Size.Width.Value, th = sprite.Tile.Bounds.Size.Height.Value;
        float sx = tw / bw, sy = th / bh;
        int stride = texture.Size;
        ColorF color = ColorF.From(sprite.Color);
        int width = x1 - x0;
        byte[] rented = System.Buffers.ArrayPool<byte>.Shared.Rent(width);
        Span<byte> coverage = rented.AsSpan(0, width);
        try
        {
            for (int y = y0; y < y1; y++)
            {
                float py = y + 0.5f;
                bool any = false;
                for (int x = x0; x < x1; x++)
                {
                    float px = x + 0.5f;
                    float u = (i00 * px) + (i01 * py) + itx - bx;
                    float v = (i10 * px) + (i11 * py) + ity - by;
                    if (u < 0 || v < 0 || u >= bw || v >= bh)
                    {
                        coverage[x - x0] = 0;
                        continue;
                    }
                    // Texel space, sampled at texel centers and clamped to the tile (no atlas bleeding).
                    float fu = Math.Clamp((u * sx) - 0.5f, 0, tw - 1);
                    float fv = Math.Clamp((v * sy) - 0.5f, 0, th - 1);
                    int u0 = (int)fu, v0 = (int)fv;
                    int u1 = Math.Min(u0 + 1, tw - 1), v1 = Math.Min(v0 + 1, th - 1);
                    float au = fu - u0, av = fv - v0;
                    int r0 = ((ty + v0) * stride) + tx, r1 = ((ty + v1) * stride) + tx;
                    float top = alpha[r0 + u0] + ((alpha[r0 + u1] - alpha[r0 + u0]) * au);
                    float bottom = alpha[r1 + u0] + ((alpha[r1 + u1] - alpha[r1 + u0]) * au);
                    float sample = (top + ((bottom - top) * av)) * MaskCoverage(sprite.ContentMask, x, y);
                    coverage[x - x0] = (byte)Math.Clamp((int)MathF.Round(sample), 0, 255);
                    any = true;
                }
                if (any)
                {
                    Blend.OverRowWithCoverage(target.Row(y).Slice(x0, width), coverage, color);
                }
            }
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// Draws a mask whose tile size differs from its bounds (SVGs rasterize at 2× and scale
    /// down), box-filtering the texels each destination pixel covers.
    /// </summary>
    private static void DrawScaledMonochrome(in MonochromeSprite sprite, AtlasTexture texture, byte[] alpha, ColorF color, Framebuffer target, int x0, int y0, int x1, int y1)
    {
        float bx = sprite.Bounds.Origin.X.Value, by = sprite.Bounds.Origin.Y.Value;
        float bw = sprite.Bounds.Size.Width.Value, bh = sprite.Bounds.Size.Height.Value;
        if (bw <= 0 || bh <= 0)
        {
            return;
        }
        int tx = sprite.Tile.Bounds.Origin.X.Value, ty = sprite.Tile.Bounds.Origin.Y.Value;
        int tw = sprite.Tile.Bounds.Size.Width.Value, th = sprite.Tile.Bounds.Size.Height.Value;
        float sx = tw / bw, sy = th / bh;
        int width = x1 - x0;
        byte[] rented = System.Buffers.ArrayPool<byte>.Shared.Rent(width);
        Span<byte> coverage = rented.AsSpan(0, width);
        try
        {
            for (int y = y0; y < y1; y++)
            {
                int v0 = Math.Clamp((int)MathF.Floor((y - by) * sy), 0, th - 1);
                int v1 = Math.Clamp((int)MathF.Ceiling((y + 1 - by) * sy), v0 + 1, th);
                for (int x = x0; x < x1; x++)
                {
                    int u0 = Math.Clamp((int)MathF.Floor((x - bx) * sx), 0, tw - 1);
                    int u1 = Math.Clamp((int)MathF.Ceiling((x + 1 - bx) * sx), u0 + 1, tw);
                    int sum = 0;
                    for (int v = v0; v < v1; v++)
                    {
                        int row = ((ty + v) * texture.Size) + tx;
                        for (int u = u0; u < u1; u++)
                        {
                            sum += alpha[row + u];
                        }
                    }
                    coverage[x - x0] = (byte)(sum / ((v1 - v0) * (u1 - u0)));
                }
                Blend.OverRowWithCoverage(target.Row(y).Slice(x0, width), coverage, color);
            }
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private void DrawSubpixel(in SubpixelSprite sprite, Framebuffer target) =>
        DrawMonochrome(new MonochromeSprite { Tile = sprite.Tile, Bounds = sprite.Bounds, ContentMask = sprite.ContentMask, Color = sprite.Color, Transformation = sprite.Transformation }, target);

    private void DrawPolychrome(in PolychromeSprite sprite, Framebuffer target)
    {
        AtlasTexture texture = Atlas.Texture(sprite.Tile.TextureId);
        if (texture.Bgra is not { } pixels)
        {
            return;
        }
        if (!PixelRect(sprite.Bounds, sprite.ContentMask, target, out int x0, out int y0, out int x1, out int y1))
        {
            return;
        }
        float bw = sprite.Bounds.Size.Width.Value;
        float bh = sprite.Bounds.Size.Height.Value;
        int tw = sprite.Tile.Bounds.Size.Width.Value;
        int th = sprite.Tile.Bounds.Size.Height.Value;
        bool rounded = sprite.CornerRadii != default;
        for (int y = y0; y < y1; y++)
        {
            Span<uint> row = target.Row(y);
            // Nearest-neighbor sampling scaled from bounds to tile.
            int sy = Math.Clamp((int)((y + 0.5f - sprite.Bounds.Origin.Y.Value) * th / bh), 0, th - 1);
            for (int x = x0; x < x1; x++)
            {
                int sx = Math.Clamp((int)((x + 0.5f - sprite.Bounds.Origin.X.Value) * tw / bw), 0, tw - 1);
                uint src = pixels[((sprite.Tile.Bounds.Origin.Y.Value + sy) * texture.Size) + sprite.Tile.Bounds.Origin.X.Value + sx];
                float factor = sprite.Opacity * MaskCoverage(sprite.ContentMask, x, y);
                if (rounded)
                {
                    factor *= Shaders.Saturate(0.5f - Shaders.QuadSdf(new Vector2(x + 0.5f, y + 0.5f), sprite.Bounds, sprite.CornerRadii));
                }
                if (sprite.Grayscale)
                {
                    uint a = src >> 24;
                    uint l = (((src >> 16) & 0xFF) * 54 + ((src >> 8) & 0xFF) * 183 + (src & 0xFF) * 19) >> 8;
                    src = (a << 24) | (l << 16) | (l << 8) | l;
                }
                if (factor < 1f)
                {
                    src = Scale(src, factor);
                }
                row[x] = Blend.Over(src, row[x]);
            }
        }
    }

    private static uint Scale(uint premultiplied, float factor)
    {
        uint f = (uint)(Math.Clamp(factor, 0f, 1f) * 256f);
        uint rb = ((premultiplied & 0x00FF00FF) * f >> 8) & 0x00FF00FF;
        uint ag = (((premultiplied >> 8) & 0x00FF00FF) * f) & 0xFF00FF00;
        return rb | ag;
    }

    /// <summary>
    /// Fills a path with signed-area accumulation (as font rasterizers do): each edge adds its
    /// exact area coverage to a float buffer; a prefix sum per row gives winding coverage.
    /// </summary>
    private void DrawPath(Scene scene, in PaintedPath path, Framebuffer target)
    {
        if (!PixelRect(path.Bounds, path.ContentMask, target, out int x0, out int y0, out int x1, out int y1))
        {
            return;
        }
        int width = x1 - x0 + 2;
        int height = y1 - y0;
        _accumulation.Clear();
        _accumulation.EnsureCapacity(width * height);
        for (int i = 0; i < width * height; i++)
        {
            _accumulation.Add(0f);
        }
        Span<float> acc = _accumulation.AsSpan();
        ReadOnlySpan<Vector2> vertices = scene.PathVertices.AsReadOnlySpan().Slice(path.VertexStart, path.VertexCount);
        ReadOnlySpan<int> contours = scene.PathContourEnds.AsReadOnlySpan().Slice(path.ContourStart, path.ContourCount);
        int start = 0;
        var origin = new Vector2(x0, y0);
        foreach (int end in contours)
        {
            for (int i = start; i < end; i++)
            {
                Vector2 a = vertices[i] - origin;
                Vector2 b = vertices[i + 1 < end ? i + 1 : start] - origin;
                AccumulateLine(acc, width, height, a, b);
            }
            start = end;
        }

        _coverage.Clear();
        _coverage.EnsureCapacity(width);
        for (int i = 0; i < width; i++)
        {
            _coverage.Add(0);
        }
        Span<byte> coverage = _coverage.AsSpan();
        Shaders.PreparedBackground prepared = Shaders.Prepare(path.Color);
        bool solid = path.Color.Tag == BackgroundTag.Solid;
        ColorF solidColor = prepared.Color0;
        bool evenOdd = path.FillRule == FillRule.EvenOdd;
        for (int y = 0; y < height; y++)
        {
            Blend.AccumulationToCoverage(acc.Slice(y * width, width), coverage, evenOdd);
            Span<uint> row = target.Row(y0 + y);
            for (int x = 0; x < x1 - x0; x++)
            {
                byte c = coverage[x];
                if (c == 0)
                {
                    continue;
                }
                int px = x0 + x;
                ColorF color = solid ? solidColor : Shaders.BackgroundColor(prepared, path.Color, path.Bounds, new Vector2(px + 0.5f, y0 + y + 0.5f));
                float alpha = c / 255f * MaskCoverage(path.ContentMask, px, y0 + y);
                row[px] = Blend.Over(color.ToPremultiplied(alpha), row[px]);
            }
        }
    }

    /// <summary>Adds a line's signed area coverage (font-rs algorithm).</summary>
    internal static void AccumulateLine(Span<float> acc, int width, int height, Vector2 p0, Vector2 p1)
    {
        if (p0.Y == p1.Y)
        {
            return;
        }
        float dir = p0.Y < p1.Y ? 1f : -1f;
        if (dir < 0)
        {
            (p0, p1) = (p1, p0);
        }
        float dxdy = (p1.X - p0.X) / (p1.Y - p0.Y);
        float x = p0.X;
        if (p0.Y < 0)
        {
            x -= p0.Y * dxdy;
        }
        int yStart = Math.Max(0, (int)p0.Y);
        int yEnd = Math.Min(height, (int)MathF.Ceiling(p1.Y));
        for (int y = yStart; y < yEnd; y++)
        {
            int linestart = y * width;
            float dy = MathF.Min(y + 1f, p1.Y) - MathF.Max(y, p0.Y);
            float xnext = x + (dxdy * dy);
            float d = dy * dir;
            (float xa, float xb) = x < xnext ? (x, xnext) : (xnext, x);
            xa = Math.Clamp(xa, 0, width - 1);
            xb = Math.Clamp(xb, 0, width - 1);
            float x0floor = MathF.Floor(xa);
            int x0i = (int)x0floor;
            float x1ceil = MathF.Ceiling(xb);
            int x1i = (int)x1ceil;
            if (x1i <= x0i + 1)
            {
                float xmf = (0.5f * (x + xnext)) - x0floor;
                int i = linestart + x0i;
                acc[i] += d - (d * xmf);
                if (x0i + 1 < width)
                {
                    acc[i + 1] += d * xmf;
                }
            }
            else
            {
                float s = 1f / (xb - xa);
                float x0f = xa - x0floor;
                float a0 = 0.5f * s * (1f - x0f) * (1f - x0f);
                float x1f = xb - x1ceil + 1f;
                float am = 0.5f * s * x1f * x1f;
                int i = linestart + x0i;
                acc[i] += d * a0;
                if (x1i == x0i + 2)
                {
                    acc[i + 1] += d * (1f - a0 - am);
                }
                else
                {
                    float a1 = s * (1.5f - x0f);
                    acc[i + 1] += d * (a1 - a0);
                    for (int xi = x0i + 2; xi < x1i - 1; xi++)
                    {
                        acc[linestart + xi] += d * s;
                    }
                    float a2 = a1 + ((x1i - x0i - 3) * s);
                    acc[linestart + x1i - 1] += d * (1f - a2 - am);
                }
                if (x1i < width)
                {
                    acc[linestart + x1i] += d * am;
                }
            }
            x = xnext;
        }
    }
}
