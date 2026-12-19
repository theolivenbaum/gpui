using System.Buffers.Binary;
using System.IO.Compression;

namespace Gpui.Imaging.Tests;

internal static class Fixtures
{
    public static string Dir => Path.Combine(AppContext.BaseDirectory, "Fixtures");

    public static byte[] Bytes(string name) => File.ReadAllBytes(Path.Combine(Dir, name));

    /// <summary>Reference frames as straight RGBA, from <c>name.rgba.z</c>.</summary>
    public static (int Width, int Height, byte[][] Frames) Reference(string name, string suffix = ".rgba.z")
    {
        string stem = Path.GetFileNameWithoutExtension(name);
        using var input = File.OpenRead(Path.Combine(Dir, stem + suffix));
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var buffer = new MemoryStream();
        zlib.CopyTo(buffer);
        byte[] data = buffer.ToArray();
        int w = BinaryPrimitives.ReadInt32LittleEndian(data);
        int h = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        int n = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8));
        var frames = new byte[n][];
        for (int i = 0; i < n; i++)
        {
            frames[i] = data.AsSpan(12 + (i * w * h * 4), w * h * 4).ToArray();
        }
        return (w, h, frames);
    }

    /// <summary>Straight RGBA → premultiplied BGRA, the decoders' output format.</summary>
    public static byte[] ToPremultipliedBgra(byte[] rgba)
    {
        var result = new byte[rgba.Length];
        for (int i = 0; i < rgba.Length; i += 4)
        {
            uint p = PixelOps.PackPremultiplied(rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]);
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(i), p);
        }
        return result;
    }

    public static IEnumerable<string> All(params string[] extensions) =>
        Directory.EnumerateFiles(Dir).Select(Path.GetFileName).Where(f => extensions.Contains(Path.GetExtension(f)))!;
}

public class DecoderTests
{
    public static TheoryData<string> Lossless() => [.. Fixtures.All(".png", ".gif", ".bmp").Order()];

    public static TheoryData<string> Jpegs() => [.. Fixtures.All(".jpg").Order()];

    [Theory]
    [MemberData(nameof(Lossless))]
    public void LosslessFixturesMatchReferenceExactly(string name)
    {
        DecodedImage image = ImageDecoder.Decode(Fixtures.Bytes(name));
        (int w, int h, byte[][] frames) = Fixtures.Reference(name);
        Assert.Equal(frames.Length, image.Frames.Count);
        for (int f = 0; f < frames.Length; f++)
        {
            ImageFrame frame = image.Frames[f];
            Assert.Equal((w, h), (frame.Width, frame.Height));
            byte[] expected = Fixtures.ToPremultipliedBgra(frames[f]);
            for (int i = 0; i < expected.Length; i++)
            {
                if (expected[i] != frame.Pixels[i])
                {
                    int p = i / 4;
                    Assert.Fail($"{name} frame {f}: pixel ({p % w},{p / w}) channel {i % 4}: expected {expected[i]}, got {frame.Pixels[i]}");
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(Jpegs))]
    public void JpegFixturesMatchLibjpegWithinTolerance(string name)
    {
        DecodedImage image = ImageDecoder.Decode(Fixtures.Bytes(name));
        (int w, int h, byte[][] frames) = Fixtures.Reference(name);
        ImageFrame frame = Assert.Single(image.Frames);
        Assert.Equal((w, h), (frame.Width, frame.Height));
        byte[] expected = Fixtures.ToPremultipliedBgra(frames[0]);
        int max = 0;
        long sum = 0;
        for (int i = 0; i < expected.Length; i++)
        {
            int d = Math.Abs(expected[i] - frame.Pixels[i]);
            max = Math.Max(max, d);
            sum += d;
        }
        double mean = (double)sum / expected.Length;
        // The decoder follows zune-jpeg (exact, below), whose chroma upsampling rounds differently from libjpeg's fancy
        // upsampling (both 3:1 triangle filters) and whose IDCT is a different integer transform; at even right and
        // bottom edges zune takes the MCU padding as the neighbor where libjpeg repeats the edge sample.
        Assert.True(max <= 10 && mean < 0.35, $"{name}: max diff {max}, mean {mean:F3}");
    }

    /// <summary>
    /// JPEGs decode exactly as zune-jpeg 0.5.15 does them for GPUI (through image 0.25.10: `Fixtures/generate_zune.py`
    /// and the imgoracle tool): its integer IDCT, its row-wise chroma upsampling over the MCU-padded planes, and its
    /// 14-bit fixed-point YCbCr conversion. EXIF orientation is applied here as GPUI applies it after decoding.
    /// </summary>
    [Theory]
    [MemberData(nameof(Jpegs))]
    public void JpegFixturesMatchZuneJpegExactly(string name)
    {
        DecodedImage image = ImageDecoder.Decode(Fixtures.Bytes(name));
        (int w, int h, byte[][] frames) = Fixtures.Reference(name, ".zune.z");
        int orientation = name.Contains("exif3", StringComparison.Ordinal) ? 3 : name.Contains("exif6", StringComparison.Ordinal) ? 6 : 1;
        byte[] rgba = PixelOps.ApplyOrientation(frames[0], ref w, ref h, orientation);
        ImageFrame frame = Assert.Single(image.Frames);
        Assert.Equal((w, h), (frame.Width, frame.Height));
        byte[] expected = Fixtures.ToPremultipliedBgra(rgba);
        int differing = 0;
        string? first = null;
        for (int i = 0; i < expected.Length; i++)
        {
            if (expected[i] != frame.Pixels[i])
            {
                differing++;
                int p = i / 4;
                first ??= $"pixel ({p % w},{p / w}) channel {i % 4}: expected {expected[i]}, got {frame.Pixels[i]}";
            }
        }
        Assert.True(differing == 0, $"{name}: {differing} channels differ, first {first}");
    }

    [Fact]
    public void GifCarriesDelaysAndLoopCount()
    {
        DecodedImage animated = ImageDecoder.Decode(Fixtures.Bytes("gif_animated.gif"));
        Assert.Equal([50, 120, 200, 80], animated.Frames.Select(f => (int)f.Delay.TotalMilliseconds));
        Assert.Equal(0, animated.LoopCount);
        DecodedImage keep = ImageDecoder.Decode(Fixtures.Bytes("gif_keep.gif"));
        Assert.Equal(3, keep.LoopCount);
    }

    [Fact]
    public void DetectsFormatsFromMagicBytes()
    {
        Assert.Equal(ImageFormat.Png, ImageDecoder.DetectFormat(Fixtures.Bytes("png_rgb8.png")));
        Assert.Equal(ImageFormat.Jpeg, ImageDecoder.DetectFormat(Fixtures.Bytes("jpeg_420.jpg")));
        Assert.Equal(ImageFormat.Gif, ImageDecoder.DetectFormat(Fixtures.Bytes("gif_still.gif")));
        Assert.Equal(ImageFormat.Bmp, ImageDecoder.DetectFormat(Fixtures.Bytes("bmp_24.bmp")));
        Assert.Null(ImageDecoder.DetectFormat("<svg xmlns='http://www.w3.org/2000/svg'/>"u8));
        Assert.Null(ImageDecoder.TryDecode("<svg/>"u8));
    }

    [Fact]
    public void ExifOrientationSwapsDimensions()
    {
        DecodedImage image = ImageDecoder.Decode(Fixtures.Bytes("jpeg_exif6.jpg"));
        Assert.Equal((31, 45), (image.Width, image.Height));
    }

    /// <summary>
    /// zune-jpeg 0.5 (what the image crate GPUI uses decodes JPEGs with) handles 8-bit baseline,
    /// extended (SOF1) and progressive JPEGs only: 12-bit precision, arithmetic coding, lossless
    /// and hierarchical processes are errors, so they are here too.
    /// </summary>
    [Theory]
    [InlineData(0xC1, 8, true)]
    [InlineData(0xC1, 12, false)]
    [InlineData(0xC0, 12, false)]
    [InlineData(0xC3, 8, false)]
    [InlineData(0xC5, 8, false)]
    [InlineData(0xC9, 8, false)]
    [InlineData(0xCA, 8, false)]
    public void JpegProcessesMatchZuneJpeg(int marker, int precision, bool decodes)
    {
        byte[] jpeg = Fixtures.Bytes("jpeg_444.jpg");
        int sof = jpeg.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xFF, 0xC0]);
        jpeg[sof + 1] = (byte)marker;
        jpeg[sof + 4] = (byte)precision;
        if (decodes)
        {
            DecodedImage image = ImageDecoder.Decode(jpeg);
            DecodedImage baseline = ImageDecoder.Decode(Fixtures.Bytes("jpeg_444.jpg"));
            Assert.Equal(baseline.Frames[0].Pixels, image.Frames[0].Pixels);
        }
        else
        {
            Assert.Throws<ImageFormatException>(() => ImageDecoder.Decode(jpeg));
        }
    }

    [Fact]
    public void LimitsRejectHugeImagesBeforeAllocating()
    {
        byte[] png = Fixtures.Bytes("png_rgb8.png");
        // Patch IHDR to 60000×60000 and fix its CRC, so the limit is what rejects it.
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(16), 60000);
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(20), 60000);
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(29), ApngTests.Crc(png.AsSpan(12, 17).ToArray()));
        Assert.Throws<ImageFormatException>(() => ImageDecoder.Decode(png, new ImageDecodeLimits(64 << 20, 64 << 20)));
    }
}

/// <summary>Corrupt input must throw <see cref="ImageFormatException"/> (or decode), never crash or hang.</summary>
public class RobustnessTests
{
    public static TheoryData<string> AllFixtures() => [.. Fixtures.All(".png", ".gif", ".bmp", ".jpg").Order()];

    [Theory]
    [MemberData(nameof(AllFixtures))]
    public void TruncatedInputThrowsFormatExceptionOrDecodes(string name)
    {
        byte[] data = Fixtures.Bytes(name);
        for (int length = 0; length < data.Length; length += Math.Max(1, data.Length / 97))
        {
            TryDecode(data.AsSpan(0, length).ToArray());
        }
    }

    [Theory]
    [MemberData(nameof(AllFixtures))]
    public void MutatedInputThrowsFormatExceptionOrDecodes(string name)
    {
        byte[] original = Fixtures.Bytes(name);
        // A stable seed: string.GetHashCode differs between processes.
        int seed = 0x5eed;
        foreach (char c in name)
        {
            seed = (seed * 31) + c;
        }
        var random = new Random(seed);
        for (int iteration = 0; iteration < 2000; iteration++)
        {
            byte[] data = (byte[])original.Clone();
            int flips = 1 + random.Next(8);
            for (int i = 0; i < flips; i++)
            {
                int at = random.Next(data.Length);
                data[at] = random.Next(3) switch
                {
                    0 => (byte)random.Next(256),
                    1 => (byte)(data[at] ^ (1 << random.Next(8))),
                    _ => 0xFF,
                };
            }
            TryDecode(data);
        }
    }

    [Fact]
    public void CorruptDeflateStreamThrowsFormatException() =>
        // Found by fuzzing: a mutated IDAT made zlib fail with ZLibException instead of a format error.
        Assert.Throws<ImageFormatException>(() => ImageDecoder.TryDecode(Fixtures.Bytes("corrupt/deflate.png"), new ImageDecodeLimits(32 << 20, 64 << 20)));

    [Fact]
    public void RandomBytesWithValidMagicThrowFormatException()
    {
        var random = new Random(42);
        byte[][] magics = [PngDecoder.Signature.ToArray(), [0xFF, 0xD8, 0xFF], "GIF89a"u8.ToArray(), "BM"u8.ToArray(), "RIFF\0\0\0\0WEBP"u8.ToArray()];
        foreach (byte[] magic in magics)
        {
            for (int i = 0; i < 200; i++)
            {
                byte[] data = new byte[magic.Length + random.Next(600)];
                random.NextBytes(data);
                magic.CopyTo(data, 0);
                TryDecode(data);
            }
        }
    }

    private static void TryDecode(byte[] data)
    {
        try
        {
            DecodedImage? image = ImageDecoder.TryDecode(data, new ImageDecodeLimits(32 << 20, 64 << 20));
            if (image is not null)
            {
                foreach (ImageFrame frame in image.Frames)
                {
                    Assert.Equal(frame.Width * frame.Height * 4, frame.Pixels.Length);
                }
            }
        }
        catch (ImageFormatException)
        {
        }
    }
}

public class PixelOpsTests
{
    [Fact]
    public void SimdPremultiplyMatchesScalarRounding()
    {
        var random = new Random(7);
        byte[] pixels = new byte[4 * 1031];
        random.NextBytes(pixels);
        for (int i = 0; i < 64; i += 4)
        {
            pixels[i + 3] = 255; // an opaque run
        }
        byte[] expected = (byte[])pixels.Clone();
        for (int i = 0; i < expected.Length; i += 4)
        {
            int a = expected[i + 3];
            for (int c = 0; c < 3; c++)
            {
                expected[i + c] = (byte)Math.Round(expected[i + c] * a / 255.0, MidpointRounding.AwayFromZero);
            }
        }
        PixelOps.PremultiplyInPlace(pixels);
        Assert.Equal(expected, pixels);
    }

    [Fact]
    public void RgbToBgraHandlesEveryTailLength()
    {
        for (int n = 0; n < 20; n++)
        {
            byte[] rgb = [.. Enumerable.Range(0, n * 3).Select(i => (byte)(i * 7))];
            byte[] bgra = new byte[n * 4];
            PixelOps.RgbToBgra(rgb, bgra);
            for (int i = 0; i < n; i++)
            {
                Assert.Equal(rgb[(i * 3) + 2], bgra[i * 4]);
                Assert.Equal(rgb[(i * 3) + 1], bgra[(i * 4) + 1]);
                Assert.Equal(rgb[i * 3], bgra[(i * 4) + 2]);
                Assert.Equal(255, bgra[(i * 4) + 3]);
            }
        }
    }

    [Fact]
    public void YCbCrSimdMatchesScalar()
    {
        var random = new Random(3);
        int n = 101;
        byte[] y = new byte[n], cb = new byte[n], cr = new byte[n];
        random.NextBytes(y);
        random.NextBytes(cb);
        random.NextBytes(cr);
        uint[] simd = new uint[n];
        JpegDecoder.YCbCrToBgra(y, cb, cr, simd);
        for (int i = 0; i < n; i++)
        {
            uint[] one = new uint[1];
            JpegDecoder.YCbCrToBgra(y.AsSpan(i, 1), cb.AsSpan(i, 1), cr.AsSpan(i, 1), one);
            Assert.Equal(one[0], simd[i]);
        }
    }
}
