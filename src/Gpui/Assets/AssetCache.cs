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

/// <summary>The cancellation of the asset load being started, for loaders that do I/O (e.g. HTTP image requests).</summary>
public static class AssetLoad
{
    [ThreadStatic] private static CancellationToken t_cancellation;

    /// <summary>
    /// Cancelled when the cache drops the load being started. Valid during the synchronous part of
    /// <see cref="IAsset{TSource, TOutput}.Load"/>: read it before the first await.
    /// </summary>
    public static CancellationToken CancellationToken => t_cancellation;

    internal static Task<T> Start<T>(Func<Task<T>> start, CancellationToken cancellation)
    {
        CancellationToken previous = t_cancellation;
        t_cancellation = cancellation;
        try
        {
            return start();
        }
        finally
        {
            t_cancellation = previous;
        }
    }
}

/// <summary>A load that runs once and remembers its result and the views waiting for it.</summary>
internal sealed class CachedLoad<T> : ICachedLoad
{
    private readonly CancellationTokenSource _cancellation = new();
    private HashSet<EntityId>? _waiting = [];
    private T? _result;
    private bool _loaded;

    public CachedLoad(Task<T> load, App cx)
        : this(() => load, cx)
    {
    }

    /// <summary>Starts <paramref name="start"/> with <see cref="AssetLoad.CancellationToken"/> set to this load's cancellation.</summary>
    public CachedLoad(Func<Task<T>> start, App cx)
    {
        Task<T> load = AssetLoad.Start(start, _cancellation.Token);
        WeakReference<CachedLoad<T>> self = new(this);
        Task = cx.Spawn(async async =>
        {
            T result;
            try
            {
                result = await load;
            }
            catch (OperationCanceledException)
            {
                return;
            }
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

    /// <summary>Whether the load was cancelled (its cache entry was dropped before it finished).</summary>
    public bool IsCancelled => _cancellation.IsCancellationRequested;

    public void MarkRemoved(App? cx)
    {
        Removed = true;
        if (!_loaded)
        {
            _cancellation.Cancel();
        }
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
        var load = new CachedLoad<TOutput>(() => TAsset.Load(source, cx), cx);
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

/// <summary>Loads and decodes images from resources: asset paths, files, <c>file://</c> and <c>http(s)://</c> URIs.</summary>
public sealed class ImageResourceLoader : IAsset<Resource, ImageResult>
{
    /// <summary>Remote images larger than this fail (Rust's <c>MAX_REMOTE_IMAGE_BYTES</c>).</summary>
    public const long MaxRemoteImageBytes = 32 * 1024 * 1024;

    private const int MaxErrorBodyBytes = 1024;

    public static Task<ImageResult> Load(Resource source, App cx)
    {
        if (source is Resource.Uri remote && System.Uri.TryCreate(remote.Value, UriKind.Absolute, out System.Uri? web)
            && web.Scheme is "http" or "https")
        {
            System.Net.Http.HttpClient client = cx.HttpClient;
            SvgOptions remoteSvgOptions = cx.SvgRenderer().Options(cx);
            CancellationToken cancellation = AssetLoad.CancellationToken;
            return cx.BackgroundExecutor.Spawn(async () =>
            {
                try
                {
                    byte[] bytes = await FetchAsync(client, web, cancellation).ConfigureAwait(false);
                    return ImageLoading.Decode(bytes, null, remoteSvgOptions);
                }
                catch (ImageCacheException e)
                {
                    return ImageResult.Fail(e);
                }
                catch (OperationCanceledException e) when (cancellation.IsCancellationRequested)
                {
                    return ImageResult.Fail(new ImageCacheException(ImageCacheErrorKind.Cancelled, $"Loading {web} was cancelled.", e));
                }
                catch (Exception e) when (e is System.Net.Http.HttpRequestException or IOException or OperationCanceledException)
                {
                    // A timeout surfaces as a cancellation that isn't ours.
                    return ImageResult.Fail(new ImageCacheException(ImageCacheErrorKind.Network, $"Loading {web} failed: {e.Message}", e));
                }
            });
        }
        IAssetSource assets = cx.AssetSource();
        SvgOptions svgOptions = cx.SvgRenderer().Options(cx);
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
                        : throw new ImageCacheException(ImageCacheErrorKind.Unsupported, $"Unsupported URI scheme: {u.Value}."),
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
            // SVG files may reference images next to them (Rust's `load_svg`).
            string? file = source switch
            {
                Resource.FilePath p => p.Value,
                Resource.Uri u when System.Uri.TryCreate(u.Value, UriKind.Absolute, out System.Uri? fileUri) && fileUri.IsFile => fileUri.LocalPath,
                _ => null,
            };
            SvgOptions options = file is not null && Path.GetDirectoryName(Path.GetFullPath(file)) is { } directory
                ? svgOptions with { ImageResolver = new SvgFileImages(directory) }
                : svgOptions;
            return ImageLoading.Decode(bytes, null, options);
        });
    }

    /// <summary>
    /// GETs <paramref name="uri"/> following redirects (Rust's <c>fetch_remote_image</c>): a non-success status
    /// fails with the first line of its body; bodies over <see cref="MaxRemoteImageBytes"/> fail, whatever the
    /// Content-Length says.
    /// </summary>
    internal static async Task<byte[]> FetchAsync(System.Net.Http.HttpClient client, System.Uri uri, CancellationToken cancellation)
    {
        using var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, uri);
        using System.Net.Http.HttpResponseMessage response = await client.SendAsync(request, System.Net.Http.HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        await using Stream body = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            byte[] start = new byte[MaxErrorBodyBytes];
            int read = await body.ReadAtLeastAsync(start, start.Length, throwOnEndOfStream: false, cancellation).ConfigureAwait(false);
            string text = System.Text.Encoding.UTF8.GetString(start, 0, read);
            int newline = text.IndexOfAny(['\r', '\n']);
            string firstLine = (newline < 0 ? text : text[..newline]).TrimEnd();
            throw new ImageCacheException(ImageCacheErrorKind.BadStatus, $"Unexpected HTTP status for {uri}: {(int)response.StatusCode}, body: {firstLine}")
            {
                StatusCode = response.StatusCode,
                Body = firstLine,
            };
        }
        if (response.Content.Headers.ContentLength is > MaxRemoteImageBytes)
        {
            throw new ImageCacheException(ImageCacheErrorKind.Network, $"The image at {uri} exceeds the limit of {MaxRemoteImageBytes} bytes.");
        }
        using var buffer = new MemoryStream();
        byte[] chunk = System.Buffers.ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            int n;
            while ((n = await body.ReadAsync(chunk, cancellation).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + n > MaxRemoteImageBytes)
                {
                    throw new ImageCacheException(ImageCacheErrorKind.Network, $"The image at {uri} exceeds the limit of {MaxRemoteImageBytes} bytes.");
                }
                buffer.Write(chunk, 0, n);
            }
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(chunk);
        }
        return buffer.ToArray();
    }
}

/// <summary>Decodes <see cref="Image"/>s (encoded bytes held in memory).</summary>
public sealed class MemoryImageLoader : IAsset<Image, ImageResult>
{
    public static Task<ImageResult> Load(Image source, App cx)
    {
        SvgOptions svgOptions = cx.SvgRenderer().Options(cx);
        return cx.BackgroundExecutor.Run(() => ImageLoading.Decode(source.Bytes, source.Format, svgOptions));
    }
}

/// <summary>Shared decoding: raster formats via Gpui.Imaging, otherwise SVG via Gpui.Svg.</summary>
public static class ImageLoading
{
    /// <summary>SVGs shown as images rasterize at this multiple of their intrinsic size.</summary>
    public const float SvgImageScale = 2f;

    public static ImageResult Decode(byte[] bytes, ImageFormat? format) => Decode(bytes, format, null);

    /// <summary>Decodes an image; SVGs get <paramref name="svgOptions"/> (fonts for text, files for images).</summary>
    public static ImageResult Decode(byte[] bytes, ImageFormat? format, SvgOptions? svgOptions)
    {
        try
        {
            if (format != ImageFormat.Svg && ImageDecoder.TryDecode(bytes) is { } decoded)
            {
                return ImageResult.Ok(RenderImage.From(decoded));
            }
            if ((format is null || format == ImageFormat.Svg) && SvgDocument.LooksLikeSvg(bytes))
            {
                return ImageResult.Ok(RenderSvg(SvgDocument.Parse(bytes, svgOptions), SvgImageScale));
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
        // Vector-only SVGs are rasterized again at their painted size; SVGs with raster images keep
        // this bitmap, to avoid decoding them during paint (Rust's `into_image`).
        return new RenderImage([new Imaging.ImageFrame(width, height, pixels, TimeSpan.Zero)], width / document.Width)
        {
            Svg = document.ContainsRasterImage ? null : document,
        };
    }

    /// <summary>
    /// The atlas tile size for painting an SVG image at <paramref name="requested"/> device pixels:
    /// at most 4096² pixels and <paramref name="maxDimension"/> per side (Rust's <c>paint_raster_size</c>).
    /// </summary>
    public static Size<DevicePixels> SvgPaintRasterSize(Size<DevicePixels> requested, int maxDimension)
    {
        const double MaxPaintPixels = 4096.0 * 4096.0;
        double pixels = (double)requested.Width.Value * requested.Height.Value;
        float width = requested.Width.Value, height = requested.Height.Value;
        if (pixels > MaxPaintPixels)
        {
            double scale = Math.Sqrt(MaxPaintPixels / pixels);
            width = (int)Math.Max(requested.Width.Value * scale, 1.0);
            height = (int)Math.Max(requested.Height.Value * scale, 1.0);
        }
        float limit = Math.Min(8192, maxDimension);
        if (Math.Max(width, height) > limit && width > 0 && height > 0)
        {
            (width, height) = width >= height
                ? (limit, MathF.Max(MathF.Floor(height / width * limit), 1))
                : (MathF.Max(MathF.Floor(width / height * limit), 1), limit);
        }
        return new Size<DevicePixels>((int)width, (int)height);
    }

    /// <summary>
    /// Rasterizes an SVG image stretched to a paint size in premultiplied BGRA (Rust's
    /// <c>rasterize_for_paint</c>): rasters up to 256² pixels are rendered at 2× and averaged down.
    /// </summary>
    public static RasterizedTile SvgRasterForPaint(SvgDocument document, Size<DevicePixels> requested, int maxDimension = 8192)
    {
        const long MaxSupersampledPixels = 256 * 256;
        Size<DevicePixels> size = SvgPaintRasterSize(requested, maxDimension);
        int w = Math.Max(1, size.Width.Value), h = Math.Max(1, size.Height.Value);
        bool supersample = (long)w * h <= MaxSupersampledPixels && Math.Max(w, h) <= 8192 / 2;
        if (!supersample)
        {
            return new RasterizedTile(new Size<DevicePixels>(w, h), document.RenderBgra(w, h));
        }
        byte[] big = document.RenderBgra(w * 2, h * 2);
        byte[] small = new byte[w * h * 4];
        int row = w * 2 * 4;
        for (int y = 0; y < h; y++)
        {
            int top = y * 2 * row, bottom = top + row;
            for (int x = 0; x < w; x++)
            {
                int s = x * 8, d = ((y * w) + x) * 4;
                for (int c = 0; c < 4; c++)
                {
                    int sum = big[top + s + c] + big[top + s + 4 + c] + big[bottom + s + c] + big[bottom + s + 4 + c];
                    small[d + c] = (byte)((sum + 2) / 4);
                }
            }
        }
        return new RasterizedTile(new Size<DevicePixels>(w, h), small);
    }
}
