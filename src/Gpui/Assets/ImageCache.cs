namespace Gpui;

/// <summary>
/// A cache an <see cref="Img"/> loads resources through instead of the app-wide asset cache
/// (Rust's <c>ImageCache</c>), so a view can control how long its images are retained.
/// </summary>
public interface IImageCache
{
    /// <summary>The image if loaded, or null while it loads (the current view is redrawn when it finishes).</summary>
    ImageResult? Load(Resource resource, Window window, App cx);
}

/// <summary>
/// Owns one image load and its cached result (Rust's <c>ImageCacheItem</c>), for custom <see cref="IImageCache"/>s.
/// Forgetting an item doesn't cancel its load; call <see cref="Cancel"/>. Caches must drop the images they
/// forget from the windows' atlases with <see cref="App.DropImage"/>.
/// </summary>
public sealed class ImageCacheItem
{
    private readonly CachedLoad<ImageResult> _load;

    /// <summary>Starts loading <paramref name="resource"/> into a new cache entry.</summary>
    public ImageCacheItem(Resource resource, App cx) =>
        _load = new CachedLoad<ImageResult>(() => ImageResourceLoader.Load(resource, cx), cx);

    /// <summary>The result if loaded, without asking to be notified when it is.</summary>
    public ImageResult? Get() => _load.TryGet(out ImageResult result) ? result : null;

    /// <summary>The result if loaded; otherwise null, and the view being drawn is notified when it is.</summary>
    public ImageResult? UseImage(Window window) => _load.TryUse(window.CurrentView, out ImageResult result) ? result : null;

    /// <summary>Cancels the load if it hasn't finished, and stops it notifying anyone.</summary>
    public void Cancel(App? cx = null) => _load.MarkRemoved(cx);
}

/// <summary>
/// An image cache that keeps every image it loaded until it is cleared or released (Rust's
/// <c>RetainAllImageCache</c>). Create it with <see cref="New"/> and pass it to <see cref="Img.ImageCache"/>.
/// </summary>
public sealed class RetainAllImageCache : IImageCache
{
    private readonly Dictionary<Resource, ImageCacheItem> _items = [];

    public int Count => _items.Count;

    /// <summary>
    /// Creates the cache as an entity that drops its images from every window's atlas when it is released
    /// (Rust's <c>RetainAllImageCache::new</c>).
    /// </summary>
    public static Entity<RetainAllImageCache> New(App cx)
    {
        Entity<RetainAllImageCache> entity = cx.New(() => new RetainAllImageCache());
        cx.ObserveRelease(entity, static (cache, app) => cache.Clear(null, app));
        return entity;
    }

    public ImageResult? Load(Resource resource, Window window, App cx)
    {
        if (!_items.TryGetValue(resource, out ImageCacheItem? item))
        {
            item = new ImageCacheItem(resource, cx);
            _items[resource] = item;
        }
        return item.UseImage(window);
    }

    /// <summary>Forgets one image, dropping it from the atlases; it loads again on next use.</summary>
    public void Remove(Resource resource, App? cx = null) => Remove(resource, null, cx);

    /// <summary>Forgets one image, dropping it from the atlases (Rust's <c>remove</c>); it loads again on next use.</summary>
    public void Remove(Resource resource, Window? window, App? cx)
    {
        if (_items.Remove(resource, out ImageCacheItem? item))
        {
            Forget(item, window, cx);
        }
    }

    /// <summary>Forgets every image, dropping them from the atlases.</summary>
    public void Clear(App? cx = null) => Clear(null, cx);

    /// <summary>Forgets every image, dropping them from the atlases (Rust's <c>clear</c>).</summary>
    public void Clear(Window? window, App? cx)
    {
        ImageCacheItem[] items = [.. _items.Values];
        _items.Clear();
        foreach (ImageCacheItem item in items)
        {
            Forget(item, window, cx);
        }
    }

    private static void Forget(ImageCacheItem item, Window? window, App? cx)
    {
        if (item.Get() is { Image: { } image } && cx is not null)
        {
            cx.DropImage(image, window);
        }
        item.Cancel(cx);
    }
}

/// <summary>Adapts an image cache entity for <see cref="Img"/>.</summary>
internal sealed class EntityImageCache<T>(Entity<T> entity) : IImageCache where T : class, IImageCache
{
    public ImageResult? Load(Resource resource, Window window, App cx) =>
        cx.Update(entity, (cache, _) => cache.Load(resource, window, cx));
}

/// <summary>Gives an <see cref="IImageCache"/> to a subtree while it's drawn (GPUI's <c>ImageCacheProvider</c>).</summary>
public interface IImageCacheProvider
{
    /// <summary>Called while the element that owns the provider is laid out.</summary>
    IImageCache Provide(Window window, App cx);
}

/// <summary>Image cache providers.</summary>
public static class ImageCaches
{
    /// <summary>
    /// A <see cref="RetainAllImageCache"/> kept in the element state of <paramref name="id"/> (GPUI's
    /// <c>retain_all</c>): created the first frame, released once no element with that id is drawn.
    /// </summary>
    public static IImageCacheProvider RetainAll(ElementId id) => new RetainAllImageCacheProvider(id);

    /// <summary>An image cache that loads through <paramref name="entity"/>, updating it (Rust's <c>AnyImageCache::from</c>).</summary>
    public static IImageCache FromEntity<T>(Entity<T> entity) where T : class, IImageCache => new EntityImageCache<T>(entity);
}

internal sealed class EntityImageCacheProvider<T>(Entity<T> entity) : IImageCacheProvider where T : class, IImageCache
{
    public IImageCache Provide(Window window, App cx) => new EntityImageCache<T>(entity);
}

internal sealed class RetainAllImageCacheProvider(ElementId id) : IImageCacheProvider
{
    private sealed class Holder
    {
        public Entity<RetainAllImageCache>? Cache;
        public IImageCache? Adapter;
    }

    public IImageCache Provide(Window window, App cx)
    {
        window.PushElementId(id);
        try
        {
            Holder holder = window.ElementState<Holder>(window.CurrentGlobalId);
            if (holder.Cache is not { } cache)
            {
                cache = RetainAllImageCache.New(cx);
                holder.Cache = cache;
                holder.Adapter = new EntityImageCache<RetainAllImageCache>(cache);
            }
            return holder.Adapter!;
        }
        finally
        {
            window.PopElementId();
        }
    }
}
