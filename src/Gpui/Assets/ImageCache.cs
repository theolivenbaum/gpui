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
