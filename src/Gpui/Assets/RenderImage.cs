using Gpui.Util.Collections;
using DecodedFrame = Gpui.Imaging.ImageFrame;

namespace Gpui;

/// <summary>Identifies a decoded image in the sprite atlas.</summary>
public readonly record struct ImageId(ulong Value)
{
    private static long s_next;

    internal static ImageId Next() => new((ulong)Interlocked.Increment(ref s_next));
}

/// <summary>
/// A decoded image ready to paint: one or more frames of premultiplied BGRA pixels. SVGs
/// rasterized for display carry a <see cref="ScaleFactor"/> so they lay out at their intrinsic
/// size while being sharp on high-DPI displays.
/// </summary>
public sealed class RenderImage
{
    private readonly DecodedFrame[] _frames;

    public RenderImage(IEnumerable<DecodedFrame> frames, float scaleFactor = 1f)
    {
        _frames = [.. frames];
        ScaleFactor = scaleFactor > 0 ? scaleFactor : 1f;
    }

    public ImageId Id { get; } = ImageId.Next();

    public float ScaleFactor { get; }

    /// <summary>
    /// The parsed SVG behind a vector-only image, which is rasterized again at the size it's painted
    /// at (Rust's <c>RenderImage::svg</c>); null for raster images and SVGs that embed raster images.
    /// </summary>
    public Svg.SvgDocument? Svg { get; init; }

    /// <summary>Paint sizes this image's SVG was rasterized at, so dropping the image drops them too.</summary>
    internal HashSet<Size<DevicePixels>> SvgRasterSizes { get; } = [];

    /// <summary>Whether the decoded frames themselves were painted (always, for raster images).</summary>
    internal bool BitmapPainted { get; set; }

    public int FrameCount => _frames.Length;

    public IReadOnlyList<DecodedFrame> Frames => _frames;

    /// <summary>Creates a single-frame image from premultiplied BGRA pixels.</summary>
    public static RenderImage FromBgra(int width, int height, byte[] premultipliedBgra) =>
        new([new DecodedFrame(width, height, premultipliedBgra, TimeSpan.Zero)]);

    internal static RenderImage From(Imaging.DecodedImage image) => new(image.Frames);

    /// <summary>The frame's pixel size (zero for a missing frame).</summary>
    public Size<DevicePixels> Size(int frameIndex) =>
        (uint)frameIndex < (uint)_frames.Length ? new(_frames[frameIndex].Width, _frames[frameIndex].Height) : default;

    /// <summary>The size to lay the frame out at, in logical pixels.</summary>
    public Size<Pixels> RenderSize(int frameIndex)
    {
        Size<DevicePixels> size = Size(frameIndex);
        return new(new Pixels(size.Width.Value / ScaleFactor), new Pixels(size.Height.Value / ScaleFactor));
    }

    /// <summary>How long the frame shows in an animation (100 ms when unknown).</summary>
    public TimeSpan FrameDuration(int frameIndex) =>
        (uint)frameIndex < (uint)_frames.Length && _frames[frameIndex].Delay > TimeSpan.Zero ? _frames[frameIndex].Delay : TimeSpan.FromMilliseconds(100);

    /// <summary>The frame's premultiplied BGRA bytes, or null for a missing frame.</summary>
    public byte[]? Bytes(int frameIndex) => (uint)frameIndex < (uint)_frames.Length ? _frames[frameIndex].Pixels : null;

    public override string ToString() => $"RenderImage({Id.Value}, {Size(0).Width.Value}×{Size(0).Height.Value}, {FrameCount} frames)";
}

/// <summary>Encoded image formats GPUI can load.</summary>
public enum ImageFormat : byte
{
    Png,
    Jpeg,
    Gif,
    Bmp,
    WebP,
    Svg,
}

/// <summary>Encoded image bytes with a known format, e.g. from the clipboard (Rust's <c>Image</c>).</summary>
public sealed class Image(ImageFormat format, byte[] bytes)
{
    public ImageFormat Format { get; } = format;

    public byte[] Bytes { get; } = bytes;

    /// <summary>A content hash: equal bytes share one decoded image.</summary>
    public ulong Id { get; } = Hash(format, bytes);

    public override bool Equals(object? obj) => obj is Image other && other.Id == Id && other.Format == Format && other.Bytes.AsSpan().SequenceEqual(Bytes);

    public override int GetHashCode() => Id.GetHashCode();

    private static ulong Hash(ImageFormat format, byte[] bytes)
    {
        FxHasher hasher = default;
        hasher.Add((uint)format);
        hasher.Add(bytes);
        return hasher.Finish();
    }
}

public enum ImageCacheErrorKind : byte
{
    /// <summary>The asset or file doesn't exist.</summary>
    NotFound,

    /// <summary>Reading the bytes failed.</summary>
    Io,

    /// <summary>The bytes aren't a supported image.</summary>
    Decode,

    /// <summary>Loading this kind of resource isn't supported (an unknown URI scheme).</summary>
    Unsupported,

    /// <summary>The server answered a remote image request with a non-success status (Rust's <c>BadStatus</c>).</summary>
    BadStatus,

    /// <summary>The request failed (network error, timeout), or the image is larger than the limit.</summary>
    Network,

    /// <summary>The load was cancelled because its cache entry was dropped.</summary>
    Cancelled,

    /// <summary>Any other failure, e.g. from a custom loader (Rust's <c>ImageCacheError::Other</c>).</summary>
    Other,
}

/// <summary>Why an image failed to load (Rust's <c>ImageCacheError</c>).</summary>
public sealed class ImageCacheException(ImageCacheErrorKind kind, string message, Exception? inner = null) : Exception(message, inner)
{
    public ImageCacheErrorKind Kind { get; } = kind;

    /// <summary>For <see cref="ImageCacheErrorKind.BadStatus"/>: the HTTP status.</summary>
    public System.Net.HttpStatusCode? StatusCode { get; init; }

    /// <summary>For <see cref="ImageCacheErrorKind.BadStatus"/>: the first line of the response body (at most 1 KiB read).</summary>
    public string? Body { get; init; }
}

/// <summary>The outcome of a finished image load: an image or an error.</summary>
public readonly record struct ImageResult(RenderImage? Image, ImageCacheException? Error)
{
    public bool IsOk => Image is not null;

    public static ImageResult Ok(RenderImage image) => new(image, null);

    public static ImageResult Fail(ImageCacheException error) => new(null, error);
}

/// <summary>Where a resource lives (Rust's <c>Resource</c>).</summary>
public abstract record Resource
{
    private Resource()
    {
    }

    /// <summary>A URI: <c>http(s)://</c> loads through <see cref="App.HttpClient"/>, <c>file://</c> from disk.</summary>
    public sealed record Uri(string Value) : Resource;

    /// <summary>A file system path.</summary>
    public sealed record FilePath(string Value) : Resource;

    /// <summary>A path in the app's <see cref="IAssetSource"/>.</summary>
    public sealed record Embedded(string Value) : Resource;
}

/// <summary>What an <see cref="Img"/> shows (Rust's <c>ImageSource</c>).</summary>
public abstract record ImageSource
{
    private ImageSource()
    {
    }

    public sealed record FromResource(Resource Resource) : ImageSource;

    public sealed record FromRender(RenderImage Image) : ImageSource;

    public sealed record FromImage(Image Image) : ImageSource;

    /// <summary>A custom loader: returns null while loading.</summary>
    public sealed record Custom(Func<Window, App, ImageResult?> Load) : ImageSource;

    /// <summary>A URI if the string has a scheme (<c>https://</c>, <c>file://</c>), otherwise an asset path.</summary>
    public static implicit operator ImageSource(string value) =>
        new FromResource(System.Uri.TryCreate(value, UriKind.Absolute, out System.Uri? uri) && uri.Scheme.Length > 1
            ? new Resource.Uri(value)
            : new Resource.Embedded(value));

    public static implicit operator ImageSource(RenderImage image) => new FromRender(image);

    public static implicit operator ImageSource(Image image) => new FromImage(image);

    public static ImageSource File(string path) => new FromResource(new Resource.FilePath(path));

    /// <summary>The image if loaded (registering the current view for a redraw when it finishes), or null while loading.</summary>
    internal ImageResult? UseData(IImageCache? cache, Window window, App cx) => this switch
    {
        FromResource r => cache is not null ? cache.Load(r.Resource, window, cx) : window.UseAsset<ImageResourceLoader, Resource, ImageResult>(r.Resource),
        FromRender r => ImageResult.Ok(r.Image),
        FromImage i => window.UseAsset<MemoryImageLoader, Image, ImageResult>(i.Image),
        Custom c => c.Load(window, cx),
        _ => throw new System.Diagnostics.UnreachableException(),
    };

    /// <summary>Removes this source's cached image so the next use loads it again.</summary>
    public void RemoveAsset(App cx)
    {
        switch (this)
        {
            case FromResource r:
                cx.AssetCache().Remove<ImageResourceLoader, Resource>(r.Resource);
                break;
            case FromImage i:
                cx.AssetCache().Remove<MemoryImageLoader, Image>(i.Image);
                break;
            case FromRender or Custom:
                break;
        }
    }
}

/// <summary>Tightly packed, straight-alpha BGRA8 pixels in top-to-bottom row order (Rust's <c>BgraImage</c>).</summary>
public sealed class BgraImage(Size<DevicePixels> size, byte[] pixels)
{
    /// <summary>Dimensions in device pixels.</summary>
    public Size<DevicePixels> Size { get; } = size;

    /// <summary>The BGRA8 bytes, row-major.</summary>
    public byte[] Bytes { get; } = pixels;

    /// <summary>The pixel at (<paramref name="x"/>, <paramref name="y"/>) as (B, G, R, A).</summary>
    public (byte B, byte G, byte R, byte A) Pixel(int x, int y)
    {
        int i = ((y * Size.Width.Value) + x) * 4;
        return (Bytes[i], Bytes[i + 1], Bytes[i + 2], Bytes[i + 3]);
    }
}
