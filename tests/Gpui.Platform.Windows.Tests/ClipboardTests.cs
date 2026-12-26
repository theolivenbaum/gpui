using System.Buffers.Binary;
using Gpui.Imaging;

namespace Gpui.Platform.Windows.Tests;

public sealed class ClipboardTests
{
    /// <summary>A 1x1 24-bit BITMAPINFOHEADER DIB whose pixel is blue 30, green 20, red 10 (Rust's test bitmap).</summary>
    private static byte[] OnePixelDib()
    {
        byte[] dib = new byte[44];
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(0), 40);
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(14), 24);
        dib[40] = 30;
        dib[41] = 20;
        dib[42] = 10;
        return dib;
    }

    [Fact]
    public void DibBecomesADecodableBmp()
    {
        byte[] bmp = Win32Clipboard.DibToBmp(OnePixelDib())!;
        Assert.Equal("BM"u8.ToArray(), bmp[..2]);
        Assert.Equal((uint)bmp.Length, BinaryPrimitives.ReadUInt32LittleEndian(bmp.AsSpan(2)));
        Assert.Equal(54u, BinaryPrimitives.ReadUInt32LittleEndian(bmp.AsSpan(10)));
        DecodedImage image = ImageDecoder.Decode(bmp, Gpui.Imaging.ImageFormat.Bmp);
        // Premultiplied BGRA of an opaque pixel.
        Assert.Equal(new byte[] { 30, 20, 10, 255 }, image.Frames[0].Pixels[..4]);
    }

    // Port of Rust's rejects_overflowing_dib_pixel_offsets (e78bede).
    [Fact]
    public void RejectsOverflowingDibPixelOffsets()
    {
        byte[] dib = new byte[40];
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(0), 40);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(14), 8);
        // A palette of u32::MAX colours: its size overflows.
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(32), uint.MaxValue);
        Assert.Null(Win32Clipboard.DibToBmp(dib));

        // A header size that overflows the pixel offset.
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(32), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(0), uint.MaxValue);
        Assert.Null(Win32Clipboard.DibToBmp(dib));
    }

    [Fact]
    public void RejectsDibsShorterThanAnInfoHeader() => Assert.Null(Win32Clipboard.DibToBmp(new byte[39]));
}
