namespace Gpui;

public static partial class Elements
{
    /// <summary>An image element showing <paramref name="source"/>: an asset path, file, URI, <see cref="RenderImage"/> or <see cref="Image"/>.</summary>
    public static Img Img(ImageSource source) => new(source);

    /// <summary>
    /// A container whose subtree's images load through the cache <paramref name="provider"/> gives
    /// (GPUI's <c>image_cache</c> element), e.g. <c>ImageCache(ImageCaches.RetainAll("gallery"))</c>.
    /// Images that name their own cache keep it.
    /// </summary>
    public static Div ImageCache(IImageCacheProvider provider) => Div().ImageCache(provider);

    /// <summary>A container whose subtree's images load through <paramref name="cache"/>.</summary>
    public static Div ImageCache<TCache>(Entity<TCache> cache) where TCache : class, IImageCache => Div().ImageCache(cache);

    /// <summary>An SVG icon element; set <c>.Path(...)</c> and <c>.TextColor(...)</c>.</summary>
    public static SvgElement Svg() => new();
}
