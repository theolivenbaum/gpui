namespace Gpui;

// Port-only: CSS background layers (images and fills) and border images.
public sealed partial class Window
{
    /// <summary>
    /// Port-only: paints CSS background layers over an element's background color, bottom layer
    /// (<paramref name="layers"/>' last) first, as CSS lists them. Image layers that haven't loaded yet are skipped (the
    /// current view redraws once they have). Paint phase only.
    /// </summary>
    public void PaintBackgroundLayers(ReadOnlySpan<BackgroundLayer> layers, Bounds<Pixels> borderBox, Edges<Pixels> borderWidths, Edges<Pixels> padding,
        Corners<Pixels> radii, App cx)
    {
        AssertPhase(DrawPhase.Paint, nameof(PaintBackgroundLayers));
        for (int i = layers.Length - 1; i >= 0; i--)
        {
            BackgroundLayer layer = layers[i];
            (Bounds<Pixels> clip, Corners<Pixels> clipRadii) = BoxOf(layer.Clip, borderBox, borderWidths, padding, radii);
            if (clip.Size.Width.Value <= 0 || clip.Size.Height.Value <= 0)
            {
                continue;
            }
            if (layer.Image is { } source)
            {
                if (source.UseData(ResolveImageCache(null), this, cx) is not { Image: { } data } || data.FrameCount == 0)
                {
                    continue;
                }
                (Bounds<Pixels> area, _) = BoxOf(layer.Origin, borderBox, borderWidths, padding, radii);
                BackgroundTileGeometry geometry = layer.Resolve(area, data.RenderSize(0), RemSize);
                PaintTiledImage(clip, clipRadii, data, 0, geometry);
            }
            else if (layer.Fill is { IsTransparent: false } fill)
            {
                PaintQuad(new PaintQuad(clip, clipRadii, fill, default, default, BorderStyle.Solid));
            }
        }
    }

    /// <summary>
    /// Port-only: a box of the element's box model with its corner radii (CSS's inner radii: the outer radius less the
    /// border and padding, per corner the larger adjacent inset).
    /// </summary>
    public static (Bounds<Pixels> Box, Corners<Pixels> Radii) BoxOf(BackgroundBox box, Bounds<Pixels> borderBox, Edges<Pixels> borderWidths, Edges<Pixels> padding,
        Corners<Pixels> radii)
    {
        Edges<Pixels> inset = box switch
        {
            BackgroundBox.BorderBox => default,
            BackgroundBox.PaddingBox => borderWidths,
            BackgroundBox.ContentBox => new(borderWidths.Top + padding.Top, borderWidths.Right + padding.Right, borderWidths.Bottom + padding.Bottom,
                borderWidths.Left + padding.Left),
        };
        if (inset == default)
        {
            return (borderBox, radii);
        }
        var bounds = Bounds<Pixels>.FromCorners(
            new Point<Pixels>(borderBox.Origin.X + inset.Left, borderBox.Origin.Y + inset.Top),
            new Point<Pixels>(Pixels.Max(borderBox.BottomRight.X - inset.Right, borderBox.Origin.X + inset.Left),
                Pixels.Max(borderBox.BottomRight.Y - inset.Bottom, borderBox.Origin.Y + inset.Top)));
        static Pixels Inner(Pixels r, Pixels a, Pixels b) => Pixels.Max(r - Pixels.Max(a, b), 0);
        var inner = new Corners<Pixels>(Inner(radii.TopLeft, inset.Top, inset.Left), Inner(radii.TopRight, inset.Top, inset.Right),
            Inner(radii.BottomRight, inset.Bottom, inset.Right), Inner(radii.BottomLeft, inset.Bottom, inset.Left));
        return (bounds, inner);
    }

    /// <summary>
    /// Port-only: paints copies of an image frame laid out by <paramref name="geometry"/> (logical pixels) inside
    /// <paramref name="clip"/> rounded by <paramref name="clipRadii"/> (CSS background images). A vector image is
    /// rasterized at the device size of one copy. Paint phase only.
    /// </summary>
    public void PaintTiledImage(Bounds<Pixels> clip, Corners<Pixels> clipRadii, RenderImage data, int frameIndex, in BackgroundTileGeometry geometry)
    {
        AssertPhase(DrawPhase.Paint, nameof(PaintTiledImage));
        if ((uint)frameIndex >= (uint)data.FrameCount || !(geometry.Tile.Width.Value > 0) || !(geometry.Tile.Height.Value > 0))
        {
            return;
        }
        Bounds<ScaledPixels> bounds = SnapBounds(clip);
        ContentMask<ScaledPixels> mask = ScaledContentMask();
        if (bounds.IsEmpty || bounds.Intersect(mask.Bounds).IsEmpty)
        {
            return;
        }
        float s = ScaleFactor;
        float tileWidth = geometry.Tile.Width.Value * s, tileHeight = geometry.Tile.Height.Value * s;
        AtlasTile? tile = data.Svg is not null
            ? BackgroundSvgTile(data, new Size<DevicePixels>(Math.Max(1, (int)MathF.Round(tileWidth)), Math.Max(1, (int)MathF.Round(tileHeight))))
            : ImageTile(data, frameIndex);
        if (tile is not { } t)
        {
            return;
        }
        InsertPolychromeSprite(new PolychromeSprite
        {
            Tile = t,
            Opacity = ElementOpacity,
            Bounds = bounds,
            ContentMask = mask,
            CornerRadii = SnapCornerRadii(clipRadii, clip.Size, bounds.Size),
            Tiling = new SpriteTiling(geometry.Origin.X.Value * s, geometry.Origin.Y.Value * s, tileWidth, tileHeight,
                geometry.Step.Width.Value * s, geometry.Step.Height.Value * s,
                (geometry.RepeatX ? SpriteTilingFlags.RepeatX : SpriteTilingFlags.None) | (geometry.RepeatY ? SpriteTilingFlags.RepeatY : SpriteTilingFlags.None)),
        });
    }

    /// <summary>
    /// A vector image rasterized at a background copy's device size, without the supersampling <see cref="Img"/> uses
    /// (Chromium rasterizes CSS images, filters such as <c>feTurbulence</c> included, at device resolution).
    /// </summary>
    private AtlasTile? BackgroundSvgTile(RenderImage data, Size<DevicePixels> size)
    {
        int maxDimension = PlatformWindow.SpriteAtlas.MaxTextureDimension;
        Size<DevicePixels> rasterSize = ImageLoading.SvgPaintRasterSize(size, maxDimension);
        data.SvgBackgroundRasterSizes.Add(rasterSize);
        Svg.SvgDocument document = data.Svg!;
        return PlatformWindow.SpriteAtlas.GetOrInsertWith(AtlasKey.ForSvgImage(data.Id.Value, rasterSize) with { Frame = BackgroundRasterFrame },
            _ => new RasterizedTile(rasterSize, document.RenderBgra(Math.Max(1, rasterSize.Width.Value), Math.Max(1, rasterSize.Height.Value))));
    }

    /// <summary>The atlas key frame of vector images rasterized for backgrounds and border images (no supersampling).</summary>
    private const int BackgroundRasterFrame = 1;

    /// <summary>
    /// Port-only: paints a CSS border image for an element's border box. Returns false, painting nothing, while the
    /// image hasn't loaded (the caller paints the regular border instead). Paint phase only.
    /// </summary>
    public bool PaintBorderImage(BorderImage borderImage, Bounds<Pixels> borderBox, Edges<Pixels> borderWidths, App cx)
    {
        AssertPhase(DrawPhase.Paint, nameof(PaintBorderImage));
        if (borderImage.Image.UseData(ResolveImageCache(null), this, cx) is not { Image: { } data } || data.FrameCount == 0)
        {
            return false;
        }
        Size<Pixels> intrinsic = data.RenderSize(0);
        BorderImageLayout layout = BorderImageLayout.Resolve(borderImage, borderBox, borderWidths, intrinsic);
        if (layout.IsEmpty)
        {
            return true;
        }
        float s = ScaleFactor;
        // Rasterize a vector image so one image pixel is as many device pixels as its most magnified part needs.
        float rasterScale = s * MathF.Max(1f, MathF.Min(layout.MaxMagnification, 8f));
        AtlasTile? tile = data.Svg is not null
            ? BackgroundSvgTile(data, new Size<DevicePixels>(Math.Max(1, (int)MathF.Round(intrinsic.Width.Value * rasterScale)),
                Math.Max(1, (int)MathF.Round(intrinsic.Height.Value * rasterScale))))
            : ImageTile(data, 0);
        if (tile is not { } t)
        {
            return true;
        }
        ContentMask<ScaledPixels> mask = ScaledContentMask();
        float texelsPerPixelX = t.Bounds.Size.Width.Value / intrinsic.Width.Value;
        float texelsPerPixelY = t.Bounds.Size.Height.Value / intrinsic.Height.Value;
        for (int p = 0; p < layout.Count; p++)
        {
            BorderImagePart part = layout[p];
            if (part.Destination.Size.Width.Value <= 0 || part.Destination.Size.Height.Value <= 0 || part.Source.Size.Width.Value <= 0
                || part.Source.Size.Height.Value <= 0)
            {
                continue;
            }
            int sx0 = (int)MathF.Round(part.Source.Origin.X.Value * texelsPerPixelX), sy0 = (int)MathF.Round(part.Source.Origin.Y.Value * texelsPerPixelY);
            int sx1 = (int)MathF.Round(part.Source.BottomRight.X.Value * texelsPerPixelX), sy1 = (int)MathF.Round(part.Source.BottomRight.Y.Value * texelsPerPixelY);
            sx1 = Math.Min(sx1, t.Bounds.Size.Width.Value);
            sy1 = Math.Min(sy1, t.Bounds.Size.Height.Value);
            if (sx1 <= sx0 || sy1 <= sy0)
            {
                continue;
            }
            AtlasTile slice = t with
            {
                Bounds = new Bounds<DevicePixels>(new Point<DevicePixels>(t.Bounds.Origin.X.Value + sx0, t.Bounds.Origin.Y.Value + sy0),
                    new Size<DevicePixels>(sx1 - sx0, sy1 - sy0)),
            };
            Bounds<ScaledPixels> bounds = SnapBounds(part.Destination);
            if (bounds.IsEmpty || bounds.Intersect(mask.Bounds).IsEmpty)
            {
                continue;
            }
            SpriteTiling tiling = default;
            if (part.Tiled)
            {
                // Tiles start at the snapped destination so a stretched-to-fit or whole-tile part lines up with its edges.
                float ox = part.TileOrigin.X.Value * s, oy = part.TileOrigin.Y.Value * s;
                tiling = new SpriteTiling(ox, oy, part.Tile.Width.Value * s, part.Tile.Height.Value * s, part.Step.Width.Value * s, part.Step.Height.Value * s,
                    (part.RepeatX ? SpriteTilingFlags.RepeatX : SpriteTilingFlags.None) | (part.RepeatY ? SpriteTilingFlags.RepeatY : SpriteTilingFlags.None));
            }
            InsertPolychromeSprite(new PolychromeSprite
            {
                Tile = slice,
                Opacity = ElementOpacity,
                Bounds = bounds,
                ContentMask = mask,
                Tiling = tiling,
            });
        }
        return true;
    }
}

/// <summary>Port-only: one of the nine parts of a <see cref="BorderImage"/>, in logical pixels.</summary>
public readonly record struct BorderImagePart(Bounds<Pixels> Source, Bounds<Pixels> Destination, bool Tiled, Point<Pixels> TileOrigin, Size<Pixels> Tile,
    Size<Pixels> Step, bool RepeatX, bool RepeatY);

/// <summary>Port-only: up to nine border image parts, stored inline (laying out a border image doesn't allocate).</summary>
[System.Runtime.CompilerServices.InlineArray(9)]
public struct BorderImageParts
{
    private BorderImagePart _element0;
}

/// <summary>Port-only: where a <see cref="BorderImage"/>'s parts go (CSS Backgrounds 3 §6.2-6.6), in logical pixels.</summary>
public struct BorderImageLayout
{
    private BorderImageParts _parts;

    /// <summary>How many parts are drawn (corners, edges, the middle with <see cref="BorderImage.Fill"/>).</summary>
    public int Count { get; private set; }

    /// <summary>The largest scale from image pixels to logical pixels among the parts (1 when nothing is drawn).</summary>
    public float MaxMagnification { get; private set; }

    public readonly bool IsEmpty => Count == 0;

    public readonly BorderImagePart this[int index] => (uint)index < (uint)Count ? _parts[index] : throw new ArgumentOutOfRangeException(nameof(index));

    private void Add(in BorderImagePart part) => _parts[Count++] = part;

    /// <summary>The parts of <paramref name="image"/> (<paramref name="intrinsic"/> its size) for an element's border box.</summary>
    public static BorderImageLayout Resolve(BorderImage image, Bounds<Pixels> borderBox, Edges<Pixels> borderWidths, Size<Pixels> intrinsic)
    {
        float iw = intrinsic.Width.Value, ih = intrinsic.Height.Value;
        var layout = new BorderImageLayout { MaxMagnification = 1 };
        if (!(iw > 0) || !(ih > 0))
        {
            return layout;
        }
        // Slices, clamped to the image (§6.2).
        float Slice(float value, float size) => Math.Clamp(image.SliceInFractions ? value * size : value, 0, size);
        float st = Slice(image.Slice.Top, ih), sr = Slice(image.Slice.Right, iw), sb = Slice(image.Slice.Bottom, ih), sl = Slice(image.Slice.Left, iw);
        // The border image area: the border box grown by the outsets (§6.5).
        static float Outset(BorderImageLength length, float border) => length.Kind switch
        {
            BorderImageLengthKind.Number => length.Value * border,
            BorderImageLengthKind.Pixels => length.Value,
            BorderImageLengthKind.Fraction or BorderImageLengthKind.Auto => 0,
        };
        float ot = Outset(image.Outset.Top, borderWidths.Top.Value), or = Outset(image.Outset.Right, borderWidths.Right.Value);
        float ob = Outset(image.Outset.Bottom, borderWidths.Bottom.Value), ol = Outset(image.Outset.Left, borderWidths.Left.Value);
        float ax = borderBox.Origin.X.Value - ol, ay = borderBox.Origin.Y.Value - ot;
        float aw = borderBox.Size.Width.Value + ol + or, ah = borderBox.Size.Height.Value + ot + ob;
        if (aw <= 0 || ah <= 0)
        {
            return layout;
        }
        // Edge widths (§6.3), scaled down together when opposite ones overlap.
        static float Width(BorderImageLength length, float border, float area, float slice) => length.Kind switch
        {
            BorderImageLengthKind.Number => length.Value * border,
            BorderImageLengthKind.Pixels => length.Value,
            BorderImageLengthKind.Fraction => length.Value * area,
            BorderImageLengthKind.Auto => slice,
        };
        float wt = Width(image.Width.Top, borderWidths.Top.Value, ah, st), wr = Width(image.Width.Right, borderWidths.Right.Value, aw, sr);
        float wb = Width(image.Width.Bottom, borderWidths.Bottom.Value, ah, sb), wl = Width(image.Width.Left, borderWidths.Left.Value, aw, sl);
        float f = MathF.Min(1, MathF.Min(wl + wr > 0 ? aw / (wl + wr) : 1, wt + wb > 0 ? ah / (wt + wb) : 1));
        (wt, wr, wb, wl) = (wt * f, wr * f, wb * f, wl * f);

        float sMidW = iw - sl - sr, sMidH = ih - st - sb;
        float dMidW = aw - wl - wr, dMidH = ah - wt - wb;
        float maxMagnification = 0;
        void Corner(float sx, float sy, float sw, float sh, float dx, float dy, float dw, float dh)
        {
            if (sw > 0 && sh > 0 && dw > 0 && dh > 0)
            {
                maxMagnification = MathF.Max(maxMagnification, MathF.Max(dw / sw, dh / sh));
                layout.Add(new(Rect(sx, sy, sw, sh), Rect(dx, dy, dw, dh), false, default, default, default, false, false));
            }
        }
        Corner(0, 0, sl, st, ax, ay, wl, wt);
        Corner(iw - sr, 0, sr, st, ax + aw - wr, ay, wr, wt);
        Corner(iw - sr, ih - sb, sr, sb, ax + aw - wr, ay + ah - wb, wr, wb);
        Corner(0, ih - sb, sl, sb, ax, ay + ah - wb, wl, wb);
        // Edge parts keep the ratio of their slice across (scale = width / slice) unless stretched along (§6.6).
        static float Scale(float width, float slice) => slice > 0 && width > 0 ? width / slice : 0;
        float scaleTop = Scale(wt, st), scaleBottom = Scale(wb, sb), scaleLeft = Scale(wl, sl), scaleRight = Scale(wr, sr);
        void Edge(float sx, float sy, float sw, float sh, float dx, float dy, float dw, float dh, bool horizontal, float across)
        {
            if (sw <= 0 || sh <= 0 || dw <= 0 || dh <= 0)
            {
                return;
            }
            BorderImageRepeat repeat = horizontal ? image.RepeatX : image.RepeatY;
            // Tile length along the edge before repeat rounding.
            float tileX = horizontal ? sw * across : dw, tileY = horizontal ? dh : sh * across;
            layout.Add(Tiled(Rect(sx, sy, sw, sh), Rect(dx, dy, dw, dh), horizontal ? repeat : BorderImageRepeat.Stretch,
                horizontal ? BorderImageRepeat.Stretch : repeat, tileX, tileY));
            float magnification = repeat == BorderImageRepeat.Stretch ? MathF.Max(dw / sw, dh / sh) : across;
            maxMagnification = MathF.Max(maxMagnification, magnification);
        }
        Edge(sl, 0, sMidW, st, ax + wl, ay, dMidW, wt, true, scaleTop);
        Edge(sl, ih - sb, sMidW, sb, ax + wl, ay + ah - wb, dMidW, wb, true, scaleBottom);
        Edge(0, st, sl, sMidH, ax, ay + wt, wl, dMidH, false, scaleLeft);
        Edge(iw - sr, st, sr, sMidH, ax + aw - wr, ay + wt, wr, dMidH, false, scaleRight);
        if (image.Fill && sMidW > 0 && sMidH > 0 && dMidW > 0 && dMidH > 0)
        {
            // The middle scales like the top (else bottom) edge across and the left (else right) edge down (§6.6).
            float sx = scaleTop > 0 ? scaleTop : scaleBottom > 0 ? scaleBottom : 1;
            float sy = scaleLeft > 0 ? scaleLeft : scaleRight > 0 ? scaleRight : 1;
            float tileX = image.RepeatX == BorderImageRepeat.Stretch ? dMidW : sMidW * sx;
            float tileY = image.RepeatY == BorderImageRepeat.Stretch ? dMidH : sMidH * sy;
            layout.Add(Tiled(Rect(sl, st, sMidW, sMidH), Rect(ax + wl, ay + wt, dMidW, dMidH), image.RepeatX, image.RepeatY, tileX, tileY));
        }
        layout.MaxMagnification = maxMagnification > 0 ? maxMagnification : 1;
        return layout;
    }

    private static Bounds<Pixels> Rect(float x, float y, float w, float h) => new(new Point<Pixels>(x, y), new Size<Pixels>(w, h));

    /// <summary>A part tiled along each axis per its repeat mode, tiles of <paramref name="tileX"/> × <paramref name="tileY"/> before rounding.</summary>
    private static BorderImagePart Tiled(Bounds<Pixels> source, Bounds<Pixels> destination, BorderImageRepeat repeatX, BorderImageRepeat repeatY, float tileX, float tileY)
    {
        (float ox, float tw, float stepX, bool rx) = Axis(repeatX, destination.Origin.X.Value, destination.Size.Width.Value, tileX);
        (float oy, float th, float stepY, bool ry) = Axis(repeatY, destination.Origin.Y.Value, destination.Size.Height.Value, tileY);
        if (!(tw > 0) || !(th > 0))
        {
            // `space` with no whole tile fitting: nothing is drawn.
            return new(source, new Bounds<Pixels>(destination.Origin, default), false, default, default, default, false, false);
        }
        bool tiled = rx || ry || tw != destination.Size.Width.Value || th != destination.Size.Height.Value || ox != destination.Origin.X.Value
            || oy != destination.Origin.Y.Value;
        return new(source, destination, tiled, new Point<Pixels>(ox, oy), new Size<Pixels>(tw, th), new Size<Pixels>(stepX, stepY), rx, ry);
    }

    private static (float Origin, float Tile, float Step, bool Repeat) Axis(BorderImageRepeat repeat, float start, float length, float tile)
    {
        if (!(tile > 0))
        {
            return (start, length, length, false);
        }
        switch (repeat)
        {
            case BorderImageRepeat.Stretch:
                return (start, length, length, false);
            case BorderImageRepeat.Repeat:
                // Centered: one tile's middle at the area's middle.
                return (start + ((length - tile) / 2), tile, tile, true);
            case BorderImageRepeat.Round:
            {
                float rounded = length / MathF.Max(1, MathF.Round(length / tile, MidpointRounding.AwayFromZero));
                return (start, rounded, rounded, true);
            }
            case BorderImageRepeat.Space:
            {
                float count = MathF.Floor(length / tile);
                if (count < 1)
                {
                    // Not even one whole tile fits: nothing is drawn.
                    return (start, 0, length, false);
                }
                float gap = (length - (count * tile)) / (count + 1);
                return (start + gap, tile, tile + gap, true);
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(repeat));
        }
    }
}
