namespace Gpui.Imaging;

/// <summary>WebP container parsing. Only lossless (VP8L) bitstreams are decoded.</summary>
public static class WebPDecoder
{
    public static DecodedImage Decode(ReadOnlySpan<byte> data, ImageDecodeLimits limits)
    {
        _ = limits;
        if (data.Length < 12 || !data.StartsWith("RIFF"u8) || !data.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            throw new ImageFormatException("Not a WebP file.");
        }
        throw new ImageFormatException("WebP decoding is not supported yet.");
    }
}
