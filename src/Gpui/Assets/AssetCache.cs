using Gpui.Svg;
using ImageDecoder = Gpui.Imaging.ImageDecoder;
using ImageFormatException = Gpui.Imaging.ImageFormatException;

namespace Gpui;

/// <summary>
/// An asset loaded asynchronously and cached by source (Rust's <c>Asset</c> trait). The load
/// starts on the foreground thread, where it can read app state, and should move its work to
/// the background executor.
/// </summary>
public interface IAsset<TSource, TOutput> where TSource : notnull
{
    static abstract Task<TOutput> Load(TSource source, App cx);
}

/// <summary>A load that runs once and remembers its result and the views waiting for it.</summary>
internal sealed class CachedLoad<T> : ICachedLoad
{
    private HashSet<EntityId>? _waiting = [];
    private T? _result;
    private bool _loaded;

    public CachedLoad(Task<T> load, App cx)
    {
        WeakReference<CachedLoad<T>> self = new(this);
        Task = cx.Spawn(async async =>
        {
            T result = await load;
            if (!self.TryGetTarget(out CachedLoad<T>? target))
            {
                return;
            }
            HashSet<EntityId> views = target._waiting!;
            target._result = result;
            target._loaded = true;
            target._waiting = null;
            if (target.Removed)
            {
                return;
            }
            async.Update(app =>
            {
                foreach (EntityId view in views)
                {
                    app.Notify(view);
                }
            });
        });
    }

    public Task Task { get; }

    /// <summary>Set when the cache dropped this load; its completion then notifies nobody.</summary>
    public bool Removed { get; set; }

    public bool IsLoaded => _loaded;

    public bool TryGet(out T? result)
    {
        result = _result;
        return _loaded;
    }

    /// <summary>The result, or default while loading, in which case <paramref name="view"/> is notified on completion.</summary>
    public bool TryUse(EntityId? view, out T? result)
    {
        if (_loaded)
        {
            result = _result;
            return true;
        }
        if (view is { } v)
        {
            _waiting!.Add(v);
        }
        result = default;
        return false;
    }

    public void MarkRemoved(App? cx)
    {
        Removed = true;
        if (_waiting is { Count: > 0 } views && cx is not null)
        {
            foreach (EntityId view in views)
            {
                cx.Notify(view);
            }
            views.Clear();
        }
    }
}

/// <summary>The app-wide cache of asynchronously loaded assets, keyed by loader type and source.</summary>
public sealed class AssetCache : IGlobal
{
    private readonly Dictionary<(Type Loader, object Source), object> _loads = [];

    internal CachedLoad<TOutput> Entry<TAsset, TSource, TOutput>(TSource source, App cx)
        where TAsset : IAsset<TSource, TOutput>
        where TSource : notnull
    {
        var key = (typeof(TAsset), (object)source);
        if (_loads.TryGetValue(key, out object? existing))
        {
            return (CachedLoad<TOutput>)existing;
        }
        var load = new CachedLoad<TOutput>(TAsset.Load(source, cx), cx);
        _loads[key] = load;
        return load;
    }

    /// <summary>The loaded asset, or default while it loads (starting the load if needed).</summary>
    public TOutput? Fetch<TAsset, TSource, TOutput>(TSource source, App cx)
        where TAsset : IAsset<TSource, TOutput>
        where TSource : notnull =>
        Entry<TAsset, TSource, TOutput>(source, cx).TryGet(out TOutput? result) ? result : default;

    /// <summary>Whether a load for <paramref name="source"/> is cached (loading or loaded).</summary>
    public bool Contains<TAsset, TSource>(TSource source) where TSource : notnull => _loads.ContainsKey((typeof(TAsset), source));

    /// <summary>Drops a cached load; views waiting for it are notified so they request it again.</summary>
    public void Remove<TAsset, TSource>(TSource source, App? cx = null) where TSource : notnull
    {
        if (_loads.Remove((typeof(TAsset), source), out object? load) && load is ICachedLoad cached)
        {
            cached.MarkRemoved(cx);
        }
    }
}

internal interface ICachedLoad
{
    void MarkRemoved(App? cx);
}

public static class AssetCacheExtensions
{
    public static AssetCache AssetCache(this AppContextBase cx) => cx.DefaultGlobal<AssetCache>();
}

/// <summary>Loads and decodes images from resources: asset paths, files and <c>file://</c> URIs.</summary>
public sealed class ImageResourceLoader : IAsset<Resource, ImageResult>
{
    public static Task<ImageResult> Load(Resource source, App cx)
    {
        IAssetSource assets = cx.AssetSource();
        return cx.BackgroundExecutor.Run(() =>
        {
            byte[]? bytes;
            try
            {
                bytes = source switch
                {
                    Resource.Embedded e => assets.Load(e.Value),
                    Resource.FilePath p => File.Exists(p.Value) ? File.ReadAllBytes(p.Value) : null,
                    Resource.Uri u => System.Uri.TryCreate(u.Value, UriKind.Absolute, out System.Uri? uri) && uri.IsFile
                        ? (File.Exists(uri.LocalPath) ? File.ReadAllBytes(uri.LocalPath) : null)
                        : throw new ImageCacheException(ImageCacheErrorKind.Unsupported, $"No HTTP client to load {u.Value}."),
                    _ => throw new System.Diagnostics.UnreachableException(),
                };
            }
            catch (ImageCacheException e)
            {
                return ImageResult.Fail(e);
            }
            catch (IOException e)
            {
                return ImageResult.Fail(new ImageCacheException(ImageCacheErrorKind.Io, e.Message, e));
            }
            catch (UnauthorizedAccessException e)
            {
                return ImageResult.Fail(new ImageCacheException(ImageCacheErrorKind.Io, e.Message, e));
            }
            if (bytes is null)
            {
                return ImageResult.Fail(new ImageCacheException(ImageCacheErrorKind.NotFound, $"Image not found: {source}"));
            }
            return ImageLoading.Decode(bytes, null);
        });
    }
}

/// <summary>Decodes <see cref="Image"/>s (encoded bytes held in memory).</summary>
public sealed class MemoryImageLoader : IAsset<Image, ImageResult>
{
    public static Task<ImageResult> Load(Image source, App cx) =>
        cx.BackgroundExecutor.Run(() => ImageLoading.Decode(source.Bytes, source.Format));
}

/// <summary>Shared decoding: raster formats via Gpui.Imaging, otherwise SVG via Gpui.Svg.</summary>
public static class ImageLoading
{
    /// <summary>SVGs shown as images rasterize at this multiple of their intrinsic size.</summary>
    public const float SvgImageScale = 2f;

    public static ImageResult Decode(byte[] bytes, ImageFormat? format)
    {
        try
        {
            if (format is not ImageFormat.Svg && ImageDecoder.TryDecode(bytes) is { } decoded)
            {
                return ImageResult.Ok(RenderImage.From(decoded));
            }
            if (format is ImageFormat.Svg or null && SvgDocument.LooksLikeSvg(bytes))
            {
                return ImageResult.Ok(RenderSvg(SvgDocument.Parse(bytes), SvgImageScale));
            }
            return ImageResult.Fail(new ImageCacheException(ImageCacheErrorKind.Decode, "Unrecognized image format."));
        }
        catch (ImageFormatException e)
        {
            return ImageResult.Fail(new ImageCacheException(ImageCacheErrorKind.Decode, e.Message, e));
        }
        catch (SvgFormatException e)
        {
            return ImageResult.Fail(new ImageCacheException(ImageCacheErrorKind.Decode, e.Message, e));
        }
    }

    /// <summary>Rasterizes an SVG to a color image at <paramref name="scale"/> × its intrinsic size.</summary>
    public static RenderImage RenderSvg(SvgDocument document, float scale)
    {
        int width = Math.Clamp((int)MathF.Ceiling(document.Width * scale), 1, 8192);
        int height = Math.Clamp((int)MathF.Ceiling(document.Height * scale), 1, 8192);
        byte[] pixels = document.RenderBgra(width, height);
        return new RenderImage([new Imaging.ImageFrame(width, height, pixels, TimeSpan.Zero)], width / document.Width);
    }
}
