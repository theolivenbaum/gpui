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
/// An image cache that keeps every image it loaded until it is cleared or released (Rust's
/// <c>RetainAllImageCache</c>). Create it as an entity and pass it to <see cref="Img.ImageCache"/>.
/// </summary>
public sealed class RetainAllImageCache : IImageCache
{
    private readonly Dictionary<Resource, CachedLoad<ImageResult>> _loads = [];

    public int Count => _loads.Count;

    public ImageResult? Load(Resource resource, Window window, App cx)
    {
        if (!_loads.TryGetValue(resource, out CachedLoad<ImageResult>? load))
        {
            load = new CachedLoad<ImageResult>(() => ImageResourceLoader.Load(resource, cx), cx);
            _loads[resource] = load;
        }
        return load.TryUse(window.CurrentView, out ImageResult result) ? result : null;
    }

    /// <summary>Forgets one image; it loads again on next use.</summary>
    public void Remove(Resource resource, App? cx = null)
    {
        if (_loads.Remove(resource, out CachedLoad<ImageResult>? load))
        {
            load.MarkRemoved(cx);
        }
    }

    /// <summary>Forgets every image.</summary>
    public void Clear(App? cx = null)
    {
        foreach (CachedLoad<ImageResult> load in _loads.Values)
        {
            load.MarkRemoved(cx);
        }
        _loads.Clear();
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
                cache = cx.New(() => new RetainAllImageCache());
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
