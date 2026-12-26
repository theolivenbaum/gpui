using Gpui.Svg;

namespace Gpui;

// Images, SVGs and asynchronously loaded assets (Rust: window.rs paint_image/paint_svg/use_asset).
public sealed partial class Window
{
    private readonly List<IImageCache> _imageCacheStack = [];

    /// <summary>Makes <paramref name="cache"/> the image cache of elements drawn until <see cref="PopImageCache"/>; false (nothing pushed) for null.</summary>
    internal bool PushImageCache(IImageCache? cache)
    {
        if (cache is null)
        {
            return false;
        }
        _imageCacheStack.Add(cache);
        return true;
    }

    internal void PopImageCache() => _imageCacheStack.RemoveAt(_imageCacheStack.Count - 1);

    /// <summary>Runs <paramref name="draw"/> with <paramref name="cache"/> as the image cache of the elements it draws (GPUI's <c>with_image_cache</c>).</summary>
    public void WithImageCache(IImageCache? cache, Action draw)
    {
        bool pushed = PushImageCache(cache);
        try
        {
            draw();
        }
        finally
        {
            if (pushed)
            {
                PopImageCache();
            }
        }
    }

    /// <summary>The cache an image loads through: its own, else the innermost one an ancestor provides, else none (GPUI's <c>resolve_image_cache</c>).</summary>
    internal IImageCache? ResolveImageCache(IImageCache? explicitCache) =>
        explicitCache ?? (_imageCacheStack.Count > 0 ? _imageCacheStack[^1] : null);

    /// <summary>The view being rendered (or the root view), which redraws when an asset it used finishes loading.</summary>
    public EntityId? CurrentView => _renderingViews.Count > 0 ? _renderingViews.Peek() : _rootView?.Entity.Id;

    /// <summary>
    /// Returns the asset if it has loaded, or default and starts loading it. The current view is
    /// notified, and so redrawn, when the load finishes. Concurrent uses share one load.
    /// </summary>
    public TOutput? UseAsset<TAsset, TSource, TOutput>(TSource source)
        where TAsset : IAsset<TSource, TOutput>
        where TSource : notnull =>
        _app.AssetCache().Entry<TAsset, TSource, TOutput>(source, _app).TryUse(CurrentView, out TOutput? result) ? result : default;

    /// <summary>Like <see cref="UseAsset{TAsset, TSource, TOutput}"/>, without redrawing when the load finishes.</summary>
    public TOutput? GetAsset<TAsset, TSource, TOutput>(TSource source)
        where TAsset : IAsset<TSource, TOutput>
        where TSource : notnull =>
        _app.AssetCache().Fetch<TAsset, TSource, TOutput>(source, _app);

    /// <summary>
    /// Paints <paramref name="data"/>'s frame into <paramref name="imageBounds"/>, showing only the
    /// part inside <paramref name="bounds"/>, with <paramref name="cornerRadii"/> applied to
    /// <paramref name="bounds"/>. Paint phase only.
    /// </summary>
    public void PaintImage(Bounds<Pixels> bounds, Bounds<Pixels> imageBounds, Corners<Pixels> cornerRadii, RenderImage data, int frameIndex, bool grayscale)
    {
        AssertPhase(DrawPhase.Paint, nameof(PaintImage));
        Bounds<Pixels> visible = bounds.Intersect(imageBounds);
        if (visible.Size.Width.Value <= 0 || visible.Size.Height.Value <= 0
            || imageBounds.Size.Width.Value <= 0 || imageBounds.Size.Height.Value <= 0
            || (uint)frameIndex >= (uint)data.FrameCount)
        {
            return;
        }
        // Vector images are rasterized at the device-pixel size they're painted at.
        Bounds<ScaledPixels>? svgBounds = data.Svg is not null ? SnapBounds(imageBounds) : null;
        Bounds<ScaledPixels> visibleSnapped = svgBounds is { } sb ? SnapBounds(bounds).Intersect(sb) : SnapBounds(visible);
        ContentMask<ScaledPixels> mask = ScaledContentMask();
        if (visibleSnapped.Intersect(mask.Bounds).IsEmpty)
        {
            return;
        }
        Size<DevicePixels>? svgSize = svgBounds is { } b ? ToDevice(b.Size) : null;
        if ((svgSize is { } size && size.Width.Value > 0 && size.Height.Value > 0 ? SvgImageTile(data, size) : ImageTile(data, frameIndex)) is not { } tile)
        {
            return;
        }
        AtlasTile subTile = tile;
        if (visible != imageBounds && svgBounds is { } svgSnapped && svgSize is { } paintSize && tile.Bounds.Size == paintSize)
        {
            // Crop at the device-pixel edges the sprite is drawn at, so the raster stays texel for texel.
            var offset = new Point<DevicePixels>(
                (int)MathF.Round(visibleSnapped.Origin.X.Value - svgSnapped.Origin.X.Value),
                (int)MathF.Round(visibleSnapped.Origin.Y.Value - svgSnapped.Origin.Y.Value));
            subTile = tile with
            {
                Bounds = new Bounds<DevicePixels>(
                    new Point<DevicePixels>(tile.Bounds.Origin.X.Value + offset.X.Value, tile.Bounds.Origin.Y.Value + offset.Y.Value),
                    ToDevice(visibleSnapped.Size)),
            };
        }
        else if (visible != imageBounds)
        {
            // Show the part of the tile that corresponds to the visible region.
            float xRatio = (visible.Origin.X.Value - imageBounds.Origin.X.Value) / imageBounds.Size.Width.Value;
            float yRatio = (visible.Origin.Y.Value - imageBounds.Origin.Y.Value) / imageBounds.Size.Height.Value;
            float wRatio = visible.Size.Width.Value / imageBounds.Size.Width.Value;
            float hRatio = visible.Size.Height.Value / imageBounds.Size.Height.Value;
            int tx = tile.Bounds.Origin.X.Value, ty = tile.Bounds.Origin.Y.Value;
            int tw = tile.Bounds.Size.Width.Value, th = tile.Bounds.Size.Height.Value;
            int maxX = tx + tw, maxY = ty + th;
            int x = Math.Clamp(tx + (int)MathF.Round(xRatio * tw), tx, maxX - 1);
            int y = Math.Clamp(ty + (int)MathF.Round(yRatio * th), ty, maxY - 1);
            int w = Math.Clamp((int)MathF.Round(wRatio * tw), 1, maxX - x);
            int h = Math.Clamp((int)MathF.Round(hRatio * th), 1, maxY - y);
            subTile = tile with { Bounds = new Bounds<DevicePixels>(new Point<DevicePixels>(x, y), new Size<DevicePixels>(w, h)) };
        }
        InsertPolychromeSprite(new PolychromeSprite
        {
            Tile = subTile,
            Grayscale = grayscale,
            Opacity = ElementOpacity,
            Bounds = visibleSnapped,
            ContentMask = mask,
            CornerRadii = cornerRadii.Scale(ScaleFactor).ClampRadiiForQuadSize(visibleSnapped.Size),
        });
    }

    /// <summary>
    /// Image frames whose pixels were changed in place (<see cref="RenderImage.WritePixels"/>), with the
    /// <see cref="RenderImage.PixelVersion"/> this window's atlas tile holds. Synced before every present, so a frame
    /// painted by a cached view that didn't render again still shows its new pixels.
    /// </summary>
    private readonly Dictionary<(ImageId Image, int Frame), (RenderImage Data, int Version)> _changedImages = [];
    private bool _imageTileBuilt;

    /// <summary>The atlas tile holding an image frame, uploading it on first use.</summary>
    private AtlasTile? ImageTile(RenderImage data, int frameIndex)
    {
        data.BitmapPainted = true;
        _imageTileBuilt = false;
        AtlasTile? tile = PlatformWindow.SpriteAtlas.GetOrInsertWith(AtlasKey.ForImage(data.Id.Value, frameIndex), _ =>
        {
            _imageTileBuilt = true;
            return data.Bytes(frameIndex) is { } bytes ? new RasterizedTile(data.Size(frameIndex), bytes) : null;
        });
        int version = data.PixelVersion(frameIndex);
        if (version != 0 && tile is not null)
        {
            ref (RenderImage Data, int Version) entry = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(
                _changedImages, (data.Id, frameIndex), out bool tracked);
            if (!tracked)
            {
                // A tile built now holds the current pixels; one built earlier may predate every change.
                entry = (data, _imageTileBuilt ? version : 0);
            }
        }
        return tile;
    }

    /// <summary>Uploads the regions of changed image frames into the tiles this window's atlas already holds for them.</summary>
    private void SyncChangedImages()
    {
        if (_changedImages.Count == 0)
        {
            return;
        }
        IPlatformAtlas atlas = PlatformWindow.SpriteAtlas;
        foreach ((ImageId Image, int Frame) key in _changedImages.Keys)
        {
            ref (RenderImage Data, int Version) entry = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrNullRef(_changedImages, key);
            RenderImage data = entry.Data;
            int version = data.PixelVersion(key.Frame);
            if (!data.ChangedSince(key.Frame, entry.Version, out Bounds<DevicePixels> region))
            {
                continue;
            }
            entry.Version = version;
            int width = data.Size(key.Frame).Width.Value;
            byte[] bytes = data.Bytes(key.Frame)!;
            int start = ((region.Origin.Y.Value * width) + region.Origin.X.Value) * 4;
            AtlasKey atlasKey = AtlasKey.ForImage(data.Id.Value, key.Frame);
            if (!atlas.UpdateTile(atlasKey, region, bytes.AsSpan(start), width * 4))
            {
                // Not cached (an atlas that was cleared or replaced) or not updatable: insert it again when painted.
                atlas.Remove(atlasKey);
            }
        }
    }

    private static Size<DevicePixels> ToDevice(Size<ScaledPixels> size) =>
        new((int)MathF.Round(size.Width.Value), (int)MathF.Round(size.Height.Value));

    /// <summary>The atlas tile of a vector image rasterized for a paint size (Rust's <c>svg_raster</c>).</summary>
    private AtlasTile? SvgImageTile(RenderImage data, Size<DevicePixels> size)
    {
        int maxDimension = PlatformWindow.SpriteAtlas.MaxTextureDimension;
        Size<DevicePixels> rasterSize = ImageLoading.SvgPaintRasterSize(size, maxDimension);
        data.SvgRasterSizes.Add(rasterSize);
        Svg.SvgDocument document = data.Svg!;
        return PlatformWindow.SpriteAtlas.GetOrInsertWith(AtlasKey.ForSvgImage(data.Id.Value, rasterSize),
            _ => ImageLoading.SvgRasterForPaint(document, rasterSize, maxDimension));
    }

    /// <summary>Removes an image's frames from the atlas, e.g. when the image is dropped.</summary>
    public void DropImage(RenderImage data)
    {
        // A vector image painted only at paint sizes never put its bitmap in the atlas.
        for (int i = 0; i < (data.Svg is null || data.BitmapPainted ? data.FrameCount : 0); i++)
        {
            PlatformWindow.SpriteAtlas.Remove(AtlasKey.ForImage(data.Id.Value, i));
            _changedImages.Remove((data.Id, i));
        }
        foreach (Size<DevicePixels> size in data.SvgRasterSizes)
        {
            PlatformWindow.SpriteAtlas.Remove(AtlasKey.ForSvgImage(data.Id.Value, size));
        }
        foreach (Size<DevicePixels> size in data.SvgBackgroundRasterSizes)
        {
            PlatformWindow.SpriteAtlas.Remove(AtlasKey.ForSvgImage(data.Id.Value, size) with { Frame = BackgroundRasterFrame });
        }
    }

    /// <summary>
    /// Paints a monochrome SVG tinted with <paramref name="color"/>. <paramref name="path"/> names
    /// an asset in the app's <see cref="IAssetSource"/>, or caches <paramref name="data"/> when
    /// given. The SVG keeps its aspect ratio: it fills the width of <paramref name="bounds"/> and
    /// is centered vertically. Paint phase only.
    /// </summary>
    public void PaintSvg(Bounds<Pixels> bounds, string path, byte[]? data, TransformationMatrix transformation, Hsla color)
    {
        AssertPhase(DrawPhase.Paint, nameof(PaintSvg));
        Bounds<ScaledPixels> snapped = SnapBounds(bounds);
        if (snapped.IsEmpty)
        {
            return;
        }
        SvgRenderer renderer = _app.SvgRenderer();
        SvgDocument? document = renderer.Document(path, data, _app);
        if (document is null)
        {
            return;
        }
        var maskSize = new Size<DevicePixels>(
            (int)MathF.Ceiling(snapped.Size.Width.Value * SvgRenderer.SmoothScaleFactor),
            (int)MathF.Ceiling(snapped.Size.Height.Value * SvgRenderer.SmoothScaleFactor));
        AtlasTile? tile = PlatformWindow.SpriteAtlas.GetOrInsertWith(
            AtlasKey.ForSvg(SvgRenderer.PathHash(path), maskSize),
            _ => SvgRenderer.RenderAlphaMask(document, maskSize));
        if (tile is not { } t)
        {
            return;
        }
        float width = snapped.Size.Width.Value;
        float height = (float)((double)width * document.Height / document.Width);
        var centered = Bounds<ScaledPixels>.CenteredAt(snapped.Center, new Size<ScaledPixels>(new(width), new(height)));
        var final = new Bounds<ScaledPixels>(
            new(new(RoundHalfTowardZero(centered.Origin.X.Value)), new(RoundHalfTowardZero(centered.Origin.Y.Value))),
            new(new(MathF.Ceiling(centered.Size.Width.Value)), new(MathF.Ceiling(centered.Size.Height.Value))));
        InsertMonochromeSprite(new MonochromeSprite
        {
            Tile = t,
            Bounds = final,
            ContentMask = ScaledContentMask(),
            Color = color.Opacity(ElementOpacity),
            Transformation = transformation,
        });
    }
}
