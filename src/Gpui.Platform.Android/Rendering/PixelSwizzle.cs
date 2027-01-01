using System.Runtime.Intrinsics;

namespace Gpui.Platform.Android.Rendering;

/// <summary>
/// Copies the software renderer's premultiplied BGRA pixels (<c>0xAARRGGBB</c> words) into an Android window buffer,
/// whose guaranteed format is <c>WINDOW_FORMAT_RGBA_8888</c> (bytes R, G, B, A): red and blue trade places.
/// </summary>
public static class PixelSwizzle
{
    /// <summary>Copies one row, swapping red and blue. <paramref name="destination"/> must be at least as long.</summary>
    public static void BgraToRgba(ReadOnlySpan<uint> source, Span<uint> destination)
    {
        if (destination.Length < source.Length)
        {
            throw new ArgumentException("The destination row is shorter than the source.", nameof(destination));
        }
        int i = 0;
        if (Vector128.IsHardwareAccelerated && source.Length >= Vector128<uint>.Count)
        {
            Vector128<byte> shuffle = Vector128.Create((byte)2, 1, 0, 3, 6, 5, 4, 7, 10, 9, 8, 11, 14, 13, 12, 15);
            ReadOnlySpan<byte> sourceBytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(source);
            Span<byte> destinationBytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(destination);
            for (; i <= source.Length - Vector128<uint>.Count; i += Vector128<uint>.Count)
            {
                Vector128<byte> pixels = Vector128.Create(sourceBytes.Slice(i * 4, 16));
                Vector128.Shuffle(pixels, shuffle).CopyTo(destinationBytes.Slice(i * 4, 16));
            }
        }
        for (; i < source.Length; i++)
        {
            uint p = source[i];
            destination[i] = (p & 0xFF00FF00u) | ((p >> 16) & 0xFFu) | ((p & 0xFFu) << 16);
        }
    }
}
