namespace Gpui.Samples.FileExplorer.Tests;

public class ImageInfoTests
{
    [Fact]
    public void ReadsPngSizeFromTheHeader()
    {
        using MemoryStream png = new();
        PngWriter.Write(png, 7, 3, new byte[7 * 3 * 3]);
        Assert.Equal((7, 3), ImageInfo.Parse(png.ToArray()));
        Assert.Equal(7, Gpui.Imaging.ImageDecoder.Decode(png.ToArray()).Width);
    }

    [Fact]
    public void ReadsGifBmpAndJpegSizes()
    {
        byte[] gif = [.. "GIF89a"u8, 0x40, 0x01, 0xF0, 0x00, 0, 0, 0];
        Assert.Equal((320, 240), ImageInfo.Parse(gif));

        byte[] bmp = new byte[30];
        "BM"u8.CopyTo(bmp);
        BitConverter.TryWriteBytes(bmp.AsSpan(18), 64);
        BitConverter.TryWriteBytes(bmp.AsSpan(22), -32);
        Assert.Equal((64, 32), ImageInfo.Parse(bmp));

        // SOI, an APP0 segment, then a baseline SOF0 with height 0x01E0 (480) and width 0x0280 (640).
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0x00, 0x00, 0xFF, 0xC0, 0x00, 0x11, 0x08, 0x01, 0xE0, 0x02, 0x80, 0x03, 0, 0, 0, 0];
        Assert.Equal((640, 480), ImageInfo.Parse(jpeg));
    }

    [Fact]
    public void ReadsSvgSizeFromAttributesOrViewBox()
    {
        Assert.Equal((24, 16), ImageInfo.Parse("<svg xmlns='http://www.w3.org/2000/svg' width='24px' height=\"16\">"u8));
        Assert.Equal((200, 120), ImageInfo.Parse("<?xml version='1.0'?><svg viewBox=\"0 0 200 120\"></svg>"u8));
        Assert.Null(ImageInfo.Parse("hello"u8));
    }
}
