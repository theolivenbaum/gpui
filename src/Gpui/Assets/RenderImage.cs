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

    /// <summary>Port-only: sizes this image's SVG was rasterized at for backgrounds and border images (no supersampling).</summary>
    internal HashSet<Size<DevicePixels>> SvgBackgroundRasterSizes { get; } = [];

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

    /// <summary>
    /// The frame's premultiplied BGRA bytes (rows of <c>4 × width</c> bytes, top to bottom), or null for a missing frame.
    /// They may be written in place; call <see cref="MarkPixelsChanged(int, Bounds{DevicePixels})"/> afterwards so the
    /// windows showing the image upload the change.
    /// </summary>
    public byte[]? Bytes(int frameIndex) => (uint)frameIndex < (uint)_frames.Length ? _frames[frameIndex].Pixels : null;

    // ---- In-place pixel updates (not in Rust GPUI, whose images are immutable) ----------------------------------

    /// <summary>How many recent changes each frame remembers; a window further behind uploads the whole frame.</summary>
    internal const int ChangeHistory = 8;

    private FrameChanges[]? _changes;

    [System.Runtime.CompilerServices.InlineArray(ChangeHistory)]
    private struct ChangeRing
    {
        private Bounds<DevicePixels> _element;
    }

    private struct FrameChanges
    {
        public int Version;
        public ChangeRing Regions;
    }

    /// <summary>
    /// How many times the frame's pixels were changed with <see cref="WritePixels"/> or
    /// <see cref="MarkPixelsChanged(int, Bounds{DevicePixels})"/> (0 for an image never changed).
    /// </summary>
    public int PixelVersion(int frameIndex) =>
        _changes is { } changes && (uint)frameIndex < (uint)changes.Length ? changes[frameIndex].Version : 0;

    /// <summary>
    /// Copies <paramref name="premultipliedBgra"/> (rows <paramref name="sourceStride"/> bytes apart, the first at the
    /// region's top-left pixel) into <paramref name="region"/> of the frame and marks it changed: every window that
    /// shows the image re-uploads just that region into the atlas tile it already holds, the next time it draws. The
    /// region is clipped to the frame. Foreground thread only; notify the view that paints the image to redraw it.
    /// </summary>
    public void WritePixels(int frameIndex, Bounds<DevicePixels> region, ReadOnlySpan<byte> premultipliedBgra, int sourceStride)
    {
        Bounds<DevicePixels> clipped = ClipToFrame(frameIndex, region);
        if (clipped.IsEmpty)
        {
            return;
        }
        int width = _frames[frameIndex].Width;
        byte[] pixels = _frames[frameIndex].Pixels;
        int rowBytes = clipped.Size.Width.Value * 4;
        int dx = clipped.Origin.X.Value - region.Origin.X.Value, dy = clipped.Origin.Y.Value - region.Origin.Y.Value;
        for (int row = 0; row < clipped.Size.Height.Value; row++)
        {
            int source = ((dy + row) * sourceStride) + (dx * 4);
            int target = (((clipped.Origin.Y.Value + row) * width) + clipped.Origin.X.Value) * 4;
            premultipliedBgra.Slice(source, rowBytes).CopyTo(pixels.AsSpan(target, rowBytes));
        }
        RecordChange(frameIndex, clipped);
    }

    /// <summary>
    /// Records that <paramref name="region"/> of the frame's <see cref="Bytes"/> was rewritten in place, so windows
    /// showing the image re-upload that region (clipped to the frame) the next time they draw. Foreground thread only.
    /// </summary>
    public void MarkPixelsChanged(int frameIndex, Bounds<DevicePixels> region)
    {
        Bounds<DevicePixels> clipped = ClipToFrame(frameIndex, region);
        if (!clipped.IsEmpty)
        {
            RecordChange(frameIndex, clipped);
        }
    }

    /// <summary>Records that the whole frame was rewritten in place.</summary>
    public void MarkPixelsChanged(int frameIndex) => MarkPixelsChanged(frameIndex, new Bounds<DevicePixels>(default, Size(frameIndex)));

    private Bounds<DevicePixels> ClipToFrame(int frameIndex, Bounds<DevicePixels> region)
    {
        if (Svg is not null)
        {
            throw new InvalidOperationException("A vector image is rasterized from its SVG; its pixels can't be updated.");
        }
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)frameIndex, (uint)_frames.Length, nameof(frameIndex));
        return region.Intersect(new Bounds<DevicePixels>(default, Size(frameIndex)));
    }

    private void RecordChange(int frameIndex, Bounds<DevicePixels> region)
    {
        _changes ??= new FrameChanges[_frames.Length];
        ref FrameChanges changes = ref _changes[frameIndex];
        changes.Version++;
        changes.Regions[changes.Version % ChangeHistory] = region;
    }

    /// <summary>
    /// The part of the frame changed since <paramref name="sinceVersion"/> (the union of the changes after it, or the
    /// whole frame when they are no longer remembered); false when nothing changed.
    /// </summary>
    internal bool ChangedSince(int frameIndex, int sinceVersion, out Bounds<DevicePixels> region)
    {
        int version = PixelVersion(frameIndex);
        region = default;
        if (version == sinceVersion)
        {
            return false;
        }
        if (sinceVersion > version || version - sinceVersion > ChangeHistory)
        {
            region = new Bounds<DevicePixels>(default, Size(frameIndex));
            return true;
        }
        ref FrameChanges changes = ref _changes![frameIndex];
        region = changes.Regions[version % ChangeHistory];
        for (int v = sinceVersion + 1; v < version; v++)
        {
            region = region.Union(changes.Regions[v % ChangeHistory]);
        }
        return true;
    }

    public override string ToString() => $"RenderImage({Id.Value}, {Size(0).Width.Value}×{Size(0).Height.Value}, {FrameCount} frames)";
}

/// <summary>
/// The MIME type of an encoded image, independent of the installed decoders (Rust's open-ended <c>ImageFormat</c>):
/// the built-in formats are static members, and any concrete <c>image/*</c> type is a format of its own.
/// </summary>
public readonly record struct ImageFormat
{
    private readonly string? _mimeType;

    private ImageFormat(string mimeType) => _mimeType = mimeType;

    /// <summary>The canonical MIME type without parameters (<c>image/png</c> for <c>default</c>).</summary>
    public string MimeType => _mimeType ?? "image/png";

    public static readonly ImageFormat Png = new("image/png");
    public static readonly ImageFormat Jpeg = new("image/jpeg");
    public static readonly ImageFormat WebP = new("image/webp");
    public static readonly ImageFormat Gif = new("image/gif");
    public static readonly ImageFormat Svg = new("image/svg+xml");
    public static readonly ImageFormat Bmp = new("image/bmp");
    public static readonly ImageFormat Tiff = new("image/tiff");
    public static readonly ImageFormat Ico = new("image/ico");
    public static readonly ImageFormat Pnm = new("image/x-portable-anymap");

    /// <summary>GPUI's built-in formats (not what a particular decoder supports), in Rust's order.</summary>
    public static IReadOnlyList<ImageFormat> BuiltIns { get; } = [Png, Jpeg, WebP, Gif, Svg, Bmp, Tiff, Ico, Pnm];

    /// <summary>
    /// Parses an image media type, ignoring parameters and normalizing case and aliases (<c>image/jpg</c>,
    /// <c>image/tif</c>, <c>image/x-icon</c>). The subtype must be a concrete RFC 6838 restricted name.
    /// </summary>
    public static ImageFormat? FromMimeType(string value)
    {
        int semicolon = value.IndexOf(';', StringComparison.Ordinal);
        string essence = (semicolon < 0 ? value : value[..semicolon]).Trim();
        int slash = essence.IndexOf('/', StringComparison.Ordinal);
        if (slash < 0 || !essence.AsSpan(0, slash).Equals("image", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        ReadOnlySpan<char> subtype = essence.AsSpan(slash + 1);
        if (subtype.Length is 0 or > 127 || !char.IsAsciiLetterOrDigit(subtype[0]))
        {
            return null;
        }
        foreach (char c in subtype)
        {
            if (!char.IsAsciiLetterOrDigit(c) && "!#$&-^_.+".IndexOf(c, StringComparison.Ordinal) < 0)
            {
                return null;
            }
        }
        string mime = essence.ToLowerInvariant();
        return mime switch
        {
            "image/jpg" => Jpeg,
            "image/tif" => Tiff,
            "image/x-icon" or "image/vnd.microsoft.icon" => Ico,
            _ => new ImageFormat(mime),
        };
    }

    public override string ToString() => MimeType;
}

/// <summary>
/// Preference order when the clipboard offers several representations of an image (Rust's
/// <c>ClipboardImagePreferences</c>); formats outside the list stay eligible, after it, in the order offered.
/// </summary>
public sealed class ClipboardImagePreferences
{
    private readonly ImageFormat[] _formats;

    /// <summary>The built-in formats, in their default order.</summary>
    public ClipboardImagePreferences() => _formats = [.. ImageFormat.BuiltIns];

    /// <summary>Prioritizes <paramref name="formats"/>, keeping the built-in formats as fallbacks.</summary>
    public ClipboardImagePreferences(IEnumerable<ImageFormat> formats)
    {
        var ordered = new List<ImageFormat>();
        foreach (ImageFormat format in formats.Concat(ImageFormat.BuiltIns))
        {
            if (!ordered.Contains(format))
            {
                ordered.Add(format);
            }
        }
        _formats = [.. ordered];
    }

    public static ClipboardImagePreferences Default { get; } = new();

    /// <summary>The preferred formats followed by the built-in fallbacks.</summary>
    public IReadOnlyList<ImageFormat> Formats => _formats;

    /// <summary>Lower ranks are preferred; unlisted formats share the last rank.</summary>
    public int Rank(ImageFormat format)
    {
        int index = Array.IndexOf(_formats, format);
        return index < 0 ? _formats.Length : index;
    }

    /// <summary>
    /// The image representations among <paramref name="offered"/> MIME types (in the source's order), best first: what a
    /// clipboard read tries, in turn (a stable sort by <see cref="Rank"/>).
    /// </summary>
    public List<(ImageFormat Format, string MimeType)> Candidates(IEnumerable<string> offered)
    {
        var candidates = new List<(ImageFormat Format, string MimeType)>();
        foreach (string mime in offered)
        {
            if (ImageFormat.FromMimeType(mime) is { } format)
            {
                candidates.Add((format, mime));
            }
        }
        // List.Sort isn't stable: order by rank, then by position offered.
        (ImageFormat Format, string MimeType, int Index)[] indexed = [.. candidates.Select((c, i) => (c.Format, c.MimeType, i))];
        Array.Sort(indexed, (a, b) => Rank(a.Format) != Rank(b.Format) ? Rank(a.Format).CompareTo(Rank(b.Format)) : a.Index.CompareTo(b.Index));
        return [.. indexed.Select(c => (c.Format, c.MimeType))];
    }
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
        hasher.Add(format.MimeType);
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
