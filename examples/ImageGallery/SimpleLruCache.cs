namespace Gpui.Examples.ImageGallery;

/// <summary>
/// An image cache that keeps the <c>maxItems</c> most recently used images and drops the oldest from the atlases
/// when it is full (the example's own <see cref="IImageCache"/>).
/// </summary>
public sealed class SimpleLruCache : IImageCache
{
    private readonly List<Resource> _usages;
    private readonly Dictionary<Resource, ImageCacheItem> _cache;

    private SimpleLruCache(int maxItems)
    {
        MaxItems = maxItems;
        _usages = new List<Resource>(maxItems);
        _cache = new Dictionary<Resource, ImageCacheItem>(maxItems);
    }

    public int MaxItems { get; }

    public int Count => _cache.Count;

    /// <summary>The cached resources, most recently used first.</summary>
    public IReadOnlyList<Resource> Usages => _usages;

    public static Entity<SimpleLruCache> New(int maxItems, App cx)
    {
        Entity<SimpleLruCache> entity = cx.New(() => new SimpleLruCache(maxItems));
        cx.ObserveRelease(entity, static (cache, app) =>
        {
            foreach (ImageCacheItem item in cache._cache.Values)
            {
                if (item.Get() is { Image: { } image })
                {
                    app.DropImage(image);
                }
                item.Cancel(app);
            }
            cache._cache.Clear();
            cache._usages.Clear();
        });
        return entity;
    }

    public ImageResult? Load(Resource resource, Window window, App cx)
    {
        if (_usages.Count != _cache.Count || _cache.Count > MaxItems)
        {
            throw new InvalidOperationException("cache and usages must stay in sync");
        }
        if (_cache.TryGetValue(resource, out ImageCacheItem? cached))
        {
            int currentIndex = _usages.IndexOf(resource);
            _usages.RemoveAt(currentIndex);
            _usages.Insert(0, resource);
            return cached.UseImage(window);
        }
        if (_usages.Count == MaxItems)
        {
            Resource oldest = _usages[^1];
            _usages.RemoveAt(_usages.Count - 1);
            if (!_cache.Remove(oldest, out ImageCacheItem? evicted))
            {
                throw new InvalidOperationException("cache and usages must be in sync");
            }
            if (evicted.Get() is { Image: { } image })
            {
                cx.DropImage(image, window);
            }
            evicted.Cancel(cx);
        }
        var item = new ImageCacheItem(resource, cx);
        ImageResult? result = item.UseImage(window);
        _cache[resource] = item;
        _usages.Insert(0, resource);
        return result;
    }
}

/// <summary>Keeps a <see cref="SimpleLruCache"/> in the element state of <c>id</c>, recreating it when <c>maxItems</c> changes.</summary>
public sealed class SimpleLruCacheProvider(ElementId id, int maxItems) : IImageCacheProvider
{
    private sealed class Holder
    {
        public Entity<SimpleLruCache>? Cache;
    }

    public IImageCache Provide(Window window, App cx) =>
        window.WithGlobalId(id, globalId => window.WithElementState<Holder, IImageCache>(globalId, holder =>
        {
            holder ??= new Holder();
            Entity<SimpleLruCache> cache = holder.Cache ?? SimpleLruCache.New(maxItems, cx);
            if (cache.Read(cx).MaxItems != maxItems)
            {
                cache = SimpleLruCache.New(maxItems, cx);
            }
            holder.Cache = cache;
            return (ImageCaches.FromEntity(cache), holder);
        }));
}
