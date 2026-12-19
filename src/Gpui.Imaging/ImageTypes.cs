namespace Gpui.Imaging;

/// <summary>Encoded image formats the decoders recognize.</summary>
public enum ImageFormat : byte
{
    Png,
    Jpeg,
    Gif,
    Bmp,
    WebP,
}

/// <summary>
/// Thrown when encoded image data is malformed, truncated, or uses a feature the decoders
/// don't support. Corrupt input always surfaces as this exception, never as a crash or hang.
/// </summary>
public sealed class ImageFormatException : FormatException
{
    public ImageFormatException(string message) : base(message)
    {
    }

    public ImageFormatException(string message, Exception inner) : base(message, inner)
    {
    }

    public ImageFormatException()
    {
    }
}

/// <summary>Allocation limits a decoder enforces before allocating pixel buffers.</summary>
/// <param name="MaxImageBytes">Maximum bytes for the decoded pixels of a still image, or the canvas of an animation.</param>
/// <param name="MaxFrameBytes">Maximum total bytes for all frames of an animation (every frame is retained).</param>
public readonly record struct ImageDecodeLimits(long MaxImageBytes, long MaxFrameBytes)
{
    public static ImageDecodeLimits Default => new(512L * 1024 * 1024, 1024L * 1024 * 1024);

    internal void CheckImage(long width, long height)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ImageFormatException($"Invalid image dimensions {width}×{height}.");
        }
        if (width > 65535 * 4 || height > 65535 * 4 || width * height * 4 > MaxImageBytes)
        {
            throw new ImageFormatException($"Image dimensions {width}×{height} exceed the decode limit.");
        }
    }
}

/// <summary>
/// One decoded frame: tightly packed <b>premultiplied</b> BGRA8 pixels, top row first, which is
/// what GPUI's polychrome atlas tiles and the software renderer consume.
/// </summary>
public sealed class ImageFrame
{
    public ImageFrame(int width, int height, byte[] pixels, TimeSpan delay)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (pixels.Length != (long)width * height * 4)
        {
            throw new ArgumentException("Frames require exactly four bytes per pixel.", nameof(pixels));
        }
        Width = width;
        Height = height;
        Pixels = pixels;
        Delay = delay;
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Premultiplied BGRA8, <c>Width * Height * 4</c> bytes.</summary>
    public byte[] Pixels { get; }

    /// <summary>How long the frame is shown in an animation.</summary>
    public TimeSpan Delay { get; }

    /// <summary>Reads one pixel as (B, G, R, A), premultiplied.</summary>
    public (byte B, byte G, byte R, byte A) GetPixel(int x, int y)
    {
        int i = ((y * Width) + x) * 4;
        return (Pixels[i], Pixels[i + 1], Pixels[i + 2], Pixels[i + 3]);
    }
}

/// <summary>A decoded still image or animation.</summary>
public sealed class DecodedImage(ImageFormat format, IReadOnlyList<ImageFrame> frames, int loopCount = 0)
{
    public ImageFormat Format { get; } = format;

    /// <summary>Frames in playback order; a still image has one.</summary>
    public IReadOnlyList<ImageFrame> Frames { get; } = frames;

    /// <summary>Animation repetitions; 0 means forever.</summary>
    public int LoopCount { get; } = loopCount;

    public int Width => Frames.Count > 0 ? Frames[0].Width : 0;

    public int Height => Frames.Count > 0 ? Frames[0].Height : 0;
}

/// <summary>Detects and decodes PNG, JPEG, GIF, BMP and WebP (lossless, lossy, alpha, animated) into premultiplied BGRA.</summary>
public static class ImageDecoder
{
    /// <summary>File extensions (no dot) of the raster formats this decoder reads.</summary>
    public static IReadOnlyList<string> Extensions { get; } = ["png", "jpg", "jpeg", "gif", "bmp", "webp"];

    /// <summary>Recognizes a format from its magic bytes, or returns null.</summary>
    public static ImageFormat? DetectFormat(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith(PngDecoder.Signature))
        {
            return ImageFormat.Png;
        }
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
        {
            return ImageFormat.Jpeg;
        }
        if (data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8))
        {
            return ImageFormat.Gif;
        }
        if (data.StartsWith("BM"u8) && data.Length >= 14)
        {
            return ImageFormat.Bmp;
        }
        if (data.Length >= 12 && data.StartsWith("RIFF"u8) && data.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            return ImageFormat.WebP;
        }
        return null;
    }

    /// <summary>
    /// Decodes <paramref name="data"/>. Returns null when the bytes aren't a recognized raster
    /// format (so callers can try SVG); throws <see cref="ImageFormatException"/> when they are
    /// recognized but invalid or unsupported.
    /// </summary>
    public static DecodedImage? TryDecode(ReadOnlySpan<byte> data, ImageDecodeLimits? limits = null) =>
        DetectFormat(data) is { } format ? Decode(data, format, limits) : null;

    /// <summary>Decodes data of a known format.</summary>
    public static DecodedImage Decode(ReadOnlySpan<byte> data, ImageFormat format, ImageDecodeLimits? limits = null)
    {
        ImageDecodeLimits l = limits ?? ImageDecodeLimits.Default;
        try
        {
            return format switch
            {
                ImageFormat.Png => new DecodedImage(format, [PngDecoder.Decode(data, l)]),
                ImageFormat.Jpeg => new DecodedImage(format, [JpegDecoder.Decode(data, l)]),
                ImageFormat.Gif => GifDecoder.Decode(data, l),
                ImageFormat.Bmp => new DecodedImage(format, [BmpDecoder.Decode(data, l)]),
                ImageFormat.WebP => WebPDecoder.Decode(data, l),
            };
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or InvalidDataException or OverflowException or EndOfStreamException)
        {
            // Bounds violations from malformed headers are format errors, not crashes.
            throw new ImageFormatException($"Malformed {format} data: {e.Message}", e);
        }
    }

    /// <summary>Decodes data of any recognized format, throwing if it isn't recognized.</summary>
    public static DecodedImage Decode(ReadOnlySpan<byte> data, ImageDecodeLimits? limits = null) =>
        TryDecode(data, limits) ?? throw new ImageFormatException("Unrecognized image format.");
}
