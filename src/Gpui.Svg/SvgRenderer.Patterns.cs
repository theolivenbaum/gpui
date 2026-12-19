using System.Numerics;

namespace Gpui.Svg;

/// <summary>Patterns: usvg 0.51's pattern conversion (paint_server.rs) and resvg's tile pixmap (path.rs).</summary>
internal sealed partial class SvgRenderer
{
    private const long MaxPatternPixels = 1L << 24;

    /// <summary>Set by <see cref="ResolvePattern"/> when a valid pattern has no pixels (resvg paints nothing, without the fallback).</summary>
    private bool _patternPaintsNothing;

    /// <summary>A rendered pattern tile (premultiplied RGBA in 0..1, quantized to 8 bits) and the map from device pixels into it.</summary>
    private sealed record PatternTile(float[] Pixels, int Width, int Height, SvgTransform DeviceToTile);

    private static bool IsViewBox(string v) => SvgDocument.ParseViewBox(v) is not null;

    private static bool IsUnitsValue(string v) => v is "userSpaceOnUse" or "objectBoundingBox";

    /// <summary>An attribute of a pattern, taken from the patterns it references when it isn't valid there.</summary>
    private string? PatternAttr(SvgNode pattern, string name, Func<string, bool> valid)
    {
        foreach (SvgNode link in HrefChain(pattern))
        {
            if (link.Name != "pattern")
            {
                break;
            }
            if (link.Attr(name) is { } v && valid(v))
            {
                return v;
            }
        }
        return null;
    }

    /// <summary>
    /// Renders the tile of <paramref name="node"/> for a shape with object bounds <paramref name="bounds"/>
    /// drawn with <paramref name="ctm"/>; null when the pattern is invalid (the fallback applies) or, with
    /// <see cref="_patternPaintsNothing"/> set, when its tile has no pixels.
    /// </summary>
    private PatternTile? ResolvePattern(SvgNode node, (Vector2 Min, Vector2 Max)? bounds, SvgTransform ctm)
    {
        _patternPaintsNothing = false;
        SvgNode? withChildren = null;
        foreach (SvgNode link in HrefChain(node))
        {
            if (link.Name != "pattern")
            {
                return null;
            }
            if (link.Children.Any(c => !c.IsTextNode))
            {
                withChildren = link;
                break;
            }
        }
        if (withChildren is null)
        {
            return null;
        }
        var viewBox = SvgDocument.ParseViewBox(PatternAttr(node, "viewBox", IsViewBox));
        string? aspect = PatternAttr(node, "preserveAspectRatio", _ => true);
        bool bboxUnits = (PatternAttr(node, "patternUnits", IsUnitsValue) ?? "objectBoundingBox") == "objectBoundingBox";
        bool contentBbox = (PatternAttr(node, "patternContentUnits", IsUnitsValue) ?? "userSpaceOnUse") == "objectBoundingBox";
        SvgTransform patternTransform = PatternAttr(node, "patternTransform", _ => true) is { } pt ? TransformParser.Parse(pt) : SvgTransform.Identity;
        float Number(string name, float reference) =>
            TryUnitLength(PatternAttr(node, name, v => TryUnitLength(v, bboxUnits, reference, out _)), bboxUnits, reference, out float v) ? v : 0;
        var rect = new Filters.FilterRect(Number("x", _viewport.W), Number("y", _viewport.H), Number("width", _viewport.W), Number("height", _viewport.H));
        if (!(rect.Width > 0 && rect.Height > 0) || !float.IsFinite(rect.X + rect.Y + rect.Width + rect.Height))
        {
            return null;
        }
        SvgTransform content = SvgTransform.Identity;
        if (bboxUnits || contentBbox)
        {
            // Object-bounding-box units need a shape with a bounding box; otherwise the fallback applies.
            if (bounds is not { } b || !(b.Max.X - b.Min.X > 0) || !(b.Max.Y - b.Min.Y > 0))
            {
                return null;
            }
            float bw = b.Max.X - b.Min.X, bh = b.Max.Y - b.Min.Y;
            if (bboxUnits)
            {
                rect = new Filters.FilterRect(b.Min.X + (rect.X * bw), b.Min.Y + (rect.Y * bh), rect.Width * bw, rect.Height * bh);
            }
            if (contentBbox && viewBox is null)
            {
                content = SvgTransform.Scale(bw, bh); // No shift: content is relative to the tile.
            }
        }
        if (viewBox is { } vb)
        {
            content = ViewBoxTransform(vb, rect.Width, rect.Height, aspect);
        }
        SvgTransform full = ctm.Then(patternTransform);
        float sx = MathF.Sqrt((full.A * full.A) + (full.C * full.C)), sy = MathF.Sqrt((full.B * full.B) + (full.D * full.D));
        long w = RoundToU32(rect.Width * sx), h = RoundToU32(rect.Height * sy);
        if (w <= 0 || h <= 0 || w * h > MaxPatternPixels)
        {
            _patternPaintsNothing = true;
            return null;
        }
        float tx = w / rect.Width, ty = h / rect.Height;
        float[] pixels;
        if (!_active.Add(node))
        {
            return null; // A pattern that paints itself.
        }
        try
        {
            using var renderer = new SvgRenderer(this, (int)w, (int)h, _maxBbox);
            using var layer = new Layer((int)w, (int)h, 4);
            RenderState patternState = StateOf(withChildren);
            SvgTransform tileTransform = SvgTransform.Scale(tx, ty).Then(content);
            foreach (SvgNode child in withChildren.Children)
            {
                renderer.RenderNode(child, tileTransform, patternState, layer, 0);
            }
            byte[] rgba = ToRgba8(layer);
            pixels = new float[rgba.Length];
            for (int i = 0; i < rgba.Length; i++)
            {
                pixels[i] = rgba[i] / 255f;
            }
        }
        finally
        {
            _active.Remove(node);
        }
        SvgTransform ts = patternTransform.Then(SvgTransform.Translate(rect.X, rect.Y)).Then(SvgTransform.Scale(1 / tx, 1 / ty));
        SvgTransform deviceToTile = ctm.Then(ts);
        if (!deviceToTile.IsInvertible)
        {
            _patternPaintsNothing = true;
            return null;
        }
        return new PatternTile(pixels, (int)w, (int)h, deviceToTile.Invert());
    }

    private static long RoundToU32(float v)
    {
        float r = MathF.Round(v, MidpointRounding.AwayFromZero);
        return float.IsNaN(r) || r <= 0 ? 0 : r >= uint.MaxValue ? uint.MaxValue : (long)r;
    }

    /// <summary>Composites the current coverage painted with a repeating pattern, sampled bicubically as tiny-skia does.</summary>
    private void CompositePattern(Layer target, int minY, int maxY, PatternTile tile, float opacity)
    {
        float[] d = target.Data;
        int w = _width;
        // tiny-skia samples the nearest texel when the pattern is only translated.
        SvgTransform m = tile.DeviceToTile;
        bool nearest = m.A == 1 && m.B == 0 && m.C == 0 && m.D == 1;
        for (int y = minY; y <= maxY; y++)
        {
            for (int x = 0; x < w; x++)
            {
                float c = _coverage[(y * w) + x];
                if (c <= 0)
                {
                    continue;
                }
                Vector2 p = tile.DeviceToTile.Apply(new Vector2(x + 0.5f, y + 0.5f));
                Vector4 px = (nearest ? NearestRepeat(tile, p.X, p.Y) : BicubicRepeat(tile, p.X, p.Y)) * (opacity * c);
                float k = 1 - px.W;
                if (target.Channels == 1)
                {
                    d[(y * w) + x] = px.W + (d[(y * w) + x] * k);
                }
                else
                {
                    int i = ((y * w) + x) * 4;
                    d[i] = px.X + (d[i] * k);
                    d[i + 1] = px.Y + (d[i + 1] * k);
                    d[i + 2] = px.Z + (d[i + 2] * k);
                    d[i + 3] = px.W + (d[i + 3] * k);
                }
            }
        }
    }

    private static int RepeatIndex(float v, int limit)
    {
        v -= MathF.Floor(v * (1f / limit)) * limit;
        return Math.Clamp((int)v, 0, limit - 1);
    }

    private static Vector4 NearestRepeat(PatternTile tile, float x, float y)
    {
        int o = ((RepeatIndex(y, tile.Height) * tile.Width) + RepeatIndex(x, tile.Width)) * 4;
        return new Vector4(tile.Pixels[o], tile.Pixels[o + 1], tile.Pixels[o + 2], tile.Pixels[o + 3]);
    }

    /// <summary>tiny-skia's bicubic sampler with the repeat spread mode applied to every tap.</summary>
    private static Vector4 BicubicRepeat(PatternTile tile, float x, float y)
    {
        static float Near(float t) => (((((-21f / 18) * t) + (27f / 18)) * t) + (9f / 18)) * t + (1f / 18);
        static float Far(float t) => t * t * (((7f / 18) * t) - (6f / 18));
        static float Fract(float v) => v - MathF.Floor(v);
        float fx = Fract(x + 0.5f), fy = Fract(y + 0.5f);
        Span<float> wx = [Far(1 - fx), Near(1 - fx), Near(fx), Far(fx)];
        Span<float> wy = [Far(1 - fy), Near(1 - fy), Near(fy), Far(fy)];
        Vector4 sum = Vector4.Zero;
        float[] px = tile.Pixels;
        for (int j = 0; j < 4; j++)
        {
            int ty = RepeatIndex(y - 1.5f + j, tile.Height);
            for (int i = 0; i < 4; i++)
            {
                int tx = RepeatIndex(x - 1.5f + i, tile.Width);
                int o = ((ty * tile.Width) + tx) * 4;
                sum += new Vector4(px[o], px[o + 1], px[o + 2], px[o + 3]) * (wx[i] * wy[j]);
            }
        }
        float a = Math.Clamp(sum.W, 0, 1);
        return new Vector4(Math.Clamp(sum.X, 0, a), Math.Clamp(sum.Y, 0, a), Math.Clamp(sum.Z, 0, a), a);
    }
}
