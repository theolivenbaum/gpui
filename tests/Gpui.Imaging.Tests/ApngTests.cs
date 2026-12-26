using System.Buffers.Binary;
using System.IO.Compression;

namespace Gpui.Imaging.Tests;

/// <summary>
/// APNG as the <c>image</c> crate's ApngDecoder composes it (references from image 0.25.10, see
/// Fixtures/generate_apng.py); still decoding gives the default image, as GPUI decodes PNGs.
/// </summary>
public class ApngTests
{
    public static TheoryData<string> Animations() => [.. Fixtures.All(".png").Where(f => f.StartsWith("apng_", StringComparison.Ordinal)).Order()];

    /// <summary>The oracle's frames: delay in whole milliseconds (uint.MaxValue for a frame that failed) and straight RGBA.</summary>
    private static (int Width, int Height, List<(uint DelayMs, byte[] Rgba)> Frames) Reference(string name)
    {
        using var input = File.OpenRead(Path.Combine(Fixtures.Dir, Path.GetFileNameWithoutExtension(name) + ".apng.z"));
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var buffer = new MemoryStream();
        zlib.CopyTo(buffer);
        byte[] data = buffer.ToArray();
        int w = BinaryPrimitives.ReadInt32LittleEndian(data), h = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        int n = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8));
        var frames = new List<(uint, byte[])>();
        int offset = 12;
        for (int i = 0; i < n; i++)
        {
            uint delay = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
            frames.Add((delay, data.AsSpan(offset + 4, w * h * 4).ToArray()));
            offset += 4 + (w * h * 4);
        }
        return (w, h, frames);
    }

    [Theory]
    [MemberData(nameof(Animations))]
    public void FramesMatchTheImageCrate(string name)
    {
        (int w, int h, List<(uint DelayMs, byte[] Rgba)> expected) = Reference(name);
        // Frames decode up to the first error, which ends image's iterator.
        int valid = expected.FindIndex(f => f.DelayMs == uint.MaxValue) is var e && e >= 0 ? e : expected.Count;
        DecodedImage image = PngDecoder.DecodeAnimation(Fixtures.Bytes(name), ImageDecodeLimits.Default);
        Assert.Equal(valid, image.Frames.Count);
        for (int f = 0; f < valid; f++)
        {
            ImageFrame frame = image.Frames[f];
            Assert.Equal((w, h), (frame.Width, frame.Height));
            Assert.Equal(expected[f].DelayMs, (uint)Math.Floor(frame.Delay.TotalMilliseconds));
            byte[] bgra = Fixtures.ToPremultipliedBgra(expected[f].Rgba);
            for (int i = 0; i < bgra.Length; i++)
            {
                if (bgra[i] != frame.Pixels[i])
                {
                    Assert.Fail($"{name} frame {f}: pixel ({i / 4 % w},{i / 4 / w}) channel {i % 4}: expected {bgra[i]}, got {frame.Pixels[i]}");
                }
            }
        }
    }

    [Fact]
    public void LoopCountComesFromNumPlays()
    {
        Assert.Equal(3, PngDecoder.DecodeAnimation(Fixtures.Bytes("apng_ops.png"), ImageDecodeLimits.Default).LoopCount);
        Assert.Equal(0, PngDecoder.DecodeAnimation(Fixtures.Bytes("apng_palette.png"), ImageDecodeLimits.Default).LoopCount);
    }

    [Fact]
    public void StillDecodingGivesTheDefaultImage()
    {
        // GPUI decodes PNGs as still images, so an APNG shows its default image, even one outside the animation.
        DecodedImage image = ImageDecoder.Decode(Fixtures.Bytes("apng_ops.png"));
        ImageFrame frame = Assert.Single(image.Frames);
        Assert.Equal((255, 255, 255, 255), frame.GetPixel(5, 5));
    }

    private static byte[] Chunk(string type, byte[] data)
    {
        byte[] t = System.Text.Encoding.ASCII.GetBytes(type);
        var result = new byte[12 + data.Length];
        BinaryPrimitives.WriteInt32BigEndian(result, data.Length);
        t.CopyTo(result, 4);
        data.CopyTo(result, 8);
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(8 + data.Length), Crc(t.Concat(data).ToArray()));
        return result;
    }

    internal static uint Crc(byte[] bytes)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in bytes)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            }
        }
        return ~crc;
    }

    private static byte[] Png(params byte[][] chunks) =>
        [.. PngDecoder.Signature.ToArray(), .. chunks.SelectMany(c => c), .. Chunk("IEND", [])];

    private static byte[] Ihdr(int w, int h) =>
        Chunk("IHDR", [0, 0, 0, (byte)w, 0, 0, 0, (byte)h, 8, 2, 0, 0, 0]);

    private static byte[] Idat(int w, int h)
    {
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            for (int y = 0; y < h; y++)
            {
                z.WriteByte(0);
                z.Write(new byte[w * 3]);
            }
        }
        return Chunk("IDAT", output.ToArray());
    }

    private static byte[] Fctl(uint sequence, int w, int h, int x, int y)
    {
        var data = new byte[26];
        BinaryPrimitives.WriteUInt32BigEndian(data, sequence);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4), w);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(8), h);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(12), x);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(16), y);
        return Chunk("fcTL", data);
    }

    [Fact]
    public void AnInvalidDefaultImageFrameControlFailsEvenAStillDecode()
    {
        // png checks an fcTL before IDAT against the image size, so GPUI's still decode fails too.
        byte[] png = Png(Ihdr(4, 4), Fctl(0, 3, 4, 0, 0), Idat(4, 4));
        Assert.Throws<ImageFormatException>(() => ImageDecoder.Decode(png));
    }

    [Fact]
    public void ErrorsAfterTheImageDataDontAffectAStillDecode()
    {
        // A frame outside the image after IDAT is never read by a still decode.
        byte[] png = Png(Ihdr(4, 4), Idat(4, 4), Fctl(0, 8, 8, 0, 0));
        Assert.Single(ImageDecoder.Decode(png).Frames);
    }

    [Fact]
    public void CorruptCriticalChunksAreErrorsAndCorruptAncillaryChunksAreSkipped()
    {
        byte[] ihdr = Ihdr(4, 4);
        ihdr[^1] ^= 1;
        Assert.Throws<ImageFormatException>(() => ImageDecoder.Decode(Png(ihdr, Idat(4, 4))));
        // A tRNS with a bad CRC is skipped: the black pixels stay opaque.
        byte[] trns = Chunk("tRNS", [0, 0, 0, 0, 0, 0]);
        trns[^1] ^= 1;
        ImageFrame frame = ImageDecoder.Decode(Png(Ihdr(4, 4), trns, Idat(4, 4))).Frames[0];
        Assert.Equal(255, frame.GetPixel(0, 0).A);
    }

    [Fact]
    public void SixteenBitAnimationsAreUnsupported()
    {
        byte[] ihdr = Chunk("IHDR", [0, 0, 0, 2, 0, 0, 0, 2, 16, 0, 0, 0, 0]);
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            z.Write(new byte[2 * 5]);
        }
        byte[] actl = Chunk("acTL", [0, 0, 0, 1, 0, 0, 0, 0]);
        byte[] png = Png(ihdr, actl, Fctl(0, 2, 2, 0, 0), Chunk("IDAT", output.ToArray()));
        Assert.Throws<ImageFormatException>(() => PngDecoder.DecodeAnimation(png, ImageDecodeLimits.Default));
        Assert.Single(ImageDecoder.Decode(png).Frames);
    }
}
