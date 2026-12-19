using System.Buffers.Binary;

namespace Gpui.Imaging.Tests;

/// <summary>
/// WebP features libwebp's encoder rarely emits for small fixtures, checked with streams built here:
/// every VP8L predictor mode, every ALPH filter, and blending animation frames over the canvas.
/// </summary>
public class WebPSyntheticTests
{
    /// <summary>VP8L's least-significant-bit-first writer; Huffman codes go most-significant bit first.</summary>
    private sealed class BitWriter
    {
        private readonly List<byte> _bytes = [];
        private int _bit;

        public void Bits(uint value, int count)
        {
            for (int i = 0; i < count; i++)
            {
                if (_bit == 0)
                {
                    _bytes.Add(0);
                }
                if (((value >> i) & 1) != 0)
                {
                    _bytes[^1] |= (byte)(1 << _bit);
                }
                _bit = (_bit + 1) & 7;
            }
        }

        /// <summary>An 8-bit canonical code (all 256 symbols of length 8: the code is the symbol).</summary>
        public void Symbol(int symbol)
        {
            for (int i = 7; i >= 0; i--)
            {
                Bits((uint)(symbol >> i) & 1, 1);
            }
        }

        public byte[] ToArray() => [.. _bytes];
    }

    private static void FlatCodeAll19(BitWriter w)
    {
        w.Bits(0, 1);                // normal code
        w.Bits(15, 4);               // 4 + 15 = 19 code length code lengths
        ReadOnlySpan<int> order = [17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];
        foreach (int symbol in order)
        {
            w.Bits(symbol == 8 ? 1u : 0u, 3); // only "8" is used: a one-symbol code, read without bits
        }
        w.Bits(1, 1);                // max_symbol is given
        w.Bits(3, 3);                // length_nbits = 2 + 2*3 = 8
        w.Bits(256 - 2, 8);          // max_symbol = 256: symbols 0..255 get length 8
    }

    private static void SingleSymbol(BitWriter w, int symbol)
    {
        w.Bits(1, 1);                // simple code
        w.Bits(0, 1);                // one symbol
        w.Bits(1, 1);                // 8-bit symbol
        w.Bits((uint)symbol, 8);
    }

    /// <summary>Writes an image stream (no color cache, no meta codes) of ARGB pixels with flat 8-bit codes.</summary>
    private static void ImageStream(BitWriter w, uint[] pixels, bool isArgbImage)
    {
        w.Bits(0, 1);                // no color cache
        if (isArgbImage)
        {
            w.Bits(0, 1);            // no meta Huffman codes
        }
        FlatCodeAll19(w);            // green (alphabet 280, symbols 0..255 used)
        FlatCodeAll19(w);            // red
        FlatCodeAll19(w);            // blue
        FlatCodeAll19(w);            // alpha
        SingleSymbol(w, 0);          // distance (unused)
        foreach (uint p in pixels)
        {
            w.Symbol((int)((p >> 8) & 0xFF));
            w.Symbol((int)((p >> 16) & 0xFF));
            w.Symbol((int)(p & 0xFF));
            w.Symbol((int)(p >> 24));
        }
    }

    private static byte Avg(byte a, byte b) => (byte)((a + b) / 2);

    /// <summary>The spec's predictors, channel by channel.</summary>
    private static byte[] Predict(int mode, byte[] l, byte[] t, byte[] tr, byte[] tl)
    {
        byte[] result = new byte[4];
        int SumAbs(byte[] a, byte[] b) => Enumerable.Range(0, 4).Sum(i => Math.Abs(a[i] - b[i]));
        for (int c = 0; c < 4; c++)
        {
            result[c] = mode switch
            {
                0 => c == 3 ? (byte)255 : (byte)0,
                1 => l[c],
                2 => t[c],
                3 => tr[c],
                4 => tl[c],
                5 => Avg(Avg(l[c], tr[c]), t[c]),
                6 => Avg(l[c], tl[c]),
                7 => Avg(l[c], t[c]),
                8 => Avg(tl[c], t[c]),
                9 => Avg(t[c], tr[c]),
                10 => Avg(Avg(l[c], tl[c]), Avg(t[c], tr[c])),
                11 => SumAbs(t, tl) < SumAbs(l, tl) ? l[c] : t[c],
                12 => (byte)Math.Clamp(l[c] + t[c] - tl[c], 0, 255),
                _ => (byte)Math.Clamp(Avg(l[c], t[c]) + ((Avg(l[c], t[c]) - tl[c]) / 2), 0, 255),
            };
        }
        return result;
    }

    private static byte[] Bytes(uint p) => [(byte)(p >> 16), (byte)(p >> 8), (byte)p, (byte)(p >> 24)];

    private static uint Pack(byte[] c) => ((uint)c[3] << 24) | ((uint)c[0] << 16) | ((uint)c[1] << 8) | c[2];

    private static byte[] Riff(params (string FourCc, byte[] Data)[] chunks)
    {
        var body = new List<byte>("WEBP"u8.ToArray());
        foreach ((string fourCc, byte[] data) in chunks)
        {
            body.AddRange(System.Text.Encoding.ASCII.GetBytes(fourCc));
            byte[] size = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(size, data.Length);
            body.AddRange(size);
            body.AddRange(data);
            if ((data.Length & 1) != 0)
            {
                body.Add(0);
            }
        }
        byte[] header = new byte[8];
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), body.Count);
        return [.. header, .. body];
    }

    [Fact]
    public void EveryPredictorModeReconstructsLikeTheSpec()
    {
        const int width = 16, height = 16, bits = 2; // 4×4 blocks: a 4×4 predictor image, one mode per block
        var random = new Random(5);
        uint[] residuals = new uint[width * height];
        for (int i = 0; i < residuals.Length; i++)
        {
            residuals[i] = (uint)random.Next() | ((uint)random.Next(256) << 24);
        }
        uint[] modes = new uint[16];
        for (int i = 0; i < 16; i++)
        {
            modes[i] = (uint)(i % 14) << 8 | 0xFF000000u;
        }
        var w = new BitWriter();
        w.Bits(0x2f, 8);
        w.Bits(width - 1, 14);
        w.Bits(height - 1, 14);
        w.Bits(1, 1);                // alpha used
        w.Bits(0, 3);                // version
        w.Bits(1, 1);                // a transform:
        w.Bits(0, 2);                // predictor
        w.Bits(bits - 2, 3);
        ImageStream(w, modes, isArgbImage: false);
        w.Bits(0, 1);                // no more transforms
        ImageStream(w, residuals, isArgbImage: true);
        DecodedImage image = ImageDecoder.Decode(Riff(("VP8L", w.ToArray())));

        // Expected: residual + prediction from already reconstructed neighbors.
        byte[][] expected = new byte[width * height][];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = (y * width) + x;
                byte[] prediction = (x, y) switch
                {
                    (0, 0) => [0, 0, 0, 255],
                    (_, 0) => expected[i - 1],
                    (0, _) => expected[i - width],
                    _ => Predict((int)((modes[((y >> bits) * (width >> bits)) + (x >> bits)] >> 8) & 0xF),
                        expected[i - 1], expected[i - width], expected[i - width + 1], expected[i - width - 1]),
                };
                byte[] residual = Bytes(residuals[i]);
                expected[i] = [.. Enumerable.Range(0, 4).Select(c => (byte)(residual[c] + prediction[c]))];
            }
        }
        byte[] rgba = [.. expected.SelectMany(p => p)];
        Assert.Equal(Fixtures.ToPremultipliedBgra(rgba), Assert.Single(image.Frames).Pixels);
    }

    /// <summary>The VP8 chunk of a lossy fixture, to pair with hand-made alpha.</summary>
    private static (byte[] Vp8, int Width, int Height) LossyChunk()
    {
        byte[] file = Fixtures.Bytes("webp_lossy.webp");
        int size = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(16));
        byte[] vp8 = file.AsSpan(20, size).ToArray();
        int width = BinaryPrimitives.ReadUInt16LittleEndian(vp8.AsSpan(6)) & 0x3FFF;
        int height = BinaryPrimitives.ReadUInt16LittleEndian(vp8.AsSpan(8)) & 0x3FFF;
        return (vp8, width, height);
    }

    private static byte[] Vp8x(int width, int height, byte flags)
    {
        byte[] data = new byte[10];
        data[0] = flags;
        data[4] = (byte)(width - 1);
        data[5] = (byte)((width - 1) >> 8);
        data[7] = (byte)(height - 1);
        data[8] = (byte)((height - 1) >> 8);
        return data;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void AlphaFiltersAreUndone(int filter)
    {
        (byte[] vp8, int width, int height) = LossyChunk();
        byte[] alpha = new byte[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                alpha[(y * width) + x] = (byte)((x * 5) + (y * 3) + ((x * y) % 7));
            }
        }
        // Encode: residual = alpha - prediction from the original alpha (what the decoder rebuilds).
        int At(int x, int y) => alpha[(y * width) + x];
        byte[] chunk = new byte[1 + alpha.Length];
        chunk[0] = (byte)(filter << 2); // raw, no preprocessing
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int prediction = filter switch
                {
                    0 => 0,
                    1 => x > 0 ? At(x - 1, y) : y > 0 ? At(x, y - 1) : 0,
                    2 => y > 0 ? At(x, y - 1) : x > 0 ? At(x - 1, y) : 0,
                    _ => (x, y) switch
                    {
                        (0, 0) => 0,
                        (0, _) => At(x, y - 1),
                        (_, 0) => At(x - 1, y),
                        _ => Math.Clamp(At(x - 1, y) + At(x, y - 1) - At(x - 1, y - 1), 0, 255),
                    },
                };
                chunk[1 + (y * width) + x] = (byte)(At(x, y) - prediction);
            }
        }
        DecodedImage image = ImageDecoder.Decode(Riff(("VP8X", Vp8x(width, height, 0x10)), ("ALPH", chunk), ("VP8 ", vp8)));
        ImageFrame frame = Assert.Single(image.Frames);
        for (int i = 0; i < alpha.Length; i++)
        {
            Assert.Equal(alpha[i], frame.Pixels[(i * 4) + 3]);
        }
    }

    [Fact]
    public void AnimationFramesBlendOverTheCanvasAndDispose()
    {
        // Frame 1: the opaque lossy image. Frame 2: the translucent lossless image at (2, 4), blended.
        // Frame 3: the lossless image again, not blended, at the origin, after frame 2 is disposed.
        (byte[] vp8, int width, int height) = LossyChunk();
        byte[] lossless = Fixtures.Bytes("webp_lossless.webp");
        byte[] vp8l = lossless.AsSpan(20, BinaryPrimitives.ReadInt32LittleEndian(lossless.AsSpan(16))).ToArray();
        ImageFrame opaque = ImageDecoder.Decode(Fixtures.Bytes("webp_lossy.webp")).Frames[0];
        ImageFrame translucent = ImageDecoder.Decode(lossless).Frames[0];
        byte[] Anmf(int x, int y, int w, int h, int duration, byte flags, string fourCc, byte[] data)
        {
            byte[] inner = Riff((fourCc, data))[12..];
            byte[] header = new byte[16];
            void Put24(int offset, int value)
            {
                header[offset] = (byte)value;
                header[offset + 1] = (byte)(value >> 8);
                header[offset + 2] = (byte)(value >> 16);
            }
            Put24(0, x / 2);
            Put24(3, y / 2);
            Put24(6, w - 1);
            Put24(9, h - 1);
            Put24(12, duration);
            header[15] = flags;
            return [.. header, .. inner];
        }
        byte[] anim = [0, 0, 0, 0, 0, 0];
        byte[] file = Riff(
            ("VP8X", Vp8x(width, height, 0x12)),
            ("ANIM", anim),
            ("ANMF", Anmf(0, 0, width, height, 10, 0b10, "VP8 ", vp8)),
            ("ANMF", Anmf(2, 4, translucent.Width, translucent.Height, 20, 0b01, "VP8L", vp8l)),
            ("ANMF", Anmf(0, 0, translucent.Width, translucent.Height, 30, 0b10, "VP8L", vp8l)));
        DecodedImage image = ImageDecoder.Decode(file);
        Assert.Equal(3, image.Frames.Count);
        Assert.Equal(opaque.Pixels, image.Frames[0].Pixels);

        // Frame 2 over frame 1: premultiplied "over" (the straight-alpha blend rounds within a level).
        ImageFrame second = image.Frames[1];
        for (int y = 0; y < translucent.Height; y++)
        {
            for (int x = 0; x < translucent.Width; x++)
            {
                int s = ((y * translucent.Width) + x) * 4, d = ((((y + 4) * width) + x + 2) * 4);
                int srcA = translucent.Pixels[s + 3];
                for (int c = 0; c < 4; c++)
                {
                    int expected = translucent.Pixels[s + c] + ((opaque.Pixels[d + c] * (255 - srcA)) + 127) / 255;
                    Assert.InRange(second.Pixels[d + c], expected - 2, expected + 2);
                }
            }
        }
        // Frame 3: frame 2's area went back to transparent, then the image was copied (no blend) at the origin.
        ImageFrame third = image.Frames[2];
        int px = ((translucent.Height + 2) * width) + translucent.Width + 1; // inside frame 2's area, outside frame 3's
        Assert.Equal(0, third.Pixels[(px * 4) + 3]);
        Assert.Equal(translucent.Pixels.AsSpan(0, translucent.Width * 4).ToArray(), third.Pixels.AsSpan(0, translucent.Width * 4).ToArray());
        int outside = (height - 1) * width; // bottom-left: frame 1 shows through
        Assert.Equal(opaque.Pixels.AsSpan(outside * 4, 4).ToArray(), third.Pixels.AsSpan(outside * 4, 4).ToArray());
        Assert.Equal([10, 20, 30], image.Frames.Select(f => (int)f.Delay.TotalMilliseconds));
    }

    // The vectorized YUV → RGBA rows match the scalar conversion everywhere, clamping included (every Y with extreme and
    // random chroma; widths that leave a scalar tail).
    [Fact]
    public void VectorizedColorConversionMatchesTheScalarOne()
    {
        var random = new Random(7);
        foreach (int width in new[] { 1, 7, 8, 9, 31, 256 })
        {
            byte[] y = new byte[width];
            int[] u = new int[width], v = new int[width];
            for (int trial = 0; trial < 64; trial++)
            {
                for (int x = 0; x < width; x++)
                {
                    y[x] = (byte)((trial * 4) + x);
                    u[x] = (trial & 3) switch { 0 => 0, 1 => 255, _ => random.Next(256) };
                    v[x] = (trial & 3) switch { 0 => 255, 1 => 0, _ => random.Next(256) };
                }
                byte[] vector = new byte[width * 4], scalar = new byte[width * 4];
                Vp8Decoder.FillRow(vector, y, u, v);
                for (int x = 0; x < width; x++)
                {
                    Vp8Decoder.SetPixel(scalar.AsSpan(x * 4), y[x], u[x], v[x]);
                }
                Assert.Equal(scalar, vector);
            }
        }
    }

    // The 8-lane loop filter changes exactly the pixels the scalar one does, across both edge directions, macroblock
    // and inner edges, every threshold regime (flat areas that filter, hev lanes, lanes over the interior limit).
    [Fact]
    public void VectorizedLoopFilterMatchesTheScalarOne()
    {
        var decoder = Vp8Decoder.ForFilterTests();
        var random = new Random(11);
        const int stride = 24;
        for (int trial = 0; trial < 4000; trial++)
        {
            byte[] image = new byte[stride * stride];
            int smooth = trial % 4;
            int baseline = random.Next(256);
            for (int i = 0; i < image.Length; i++)
            {
                // Mostly smooth content (so the filter runs), with jumps and noise of varying size.
                int noise = smooth switch { 0 => random.Next(3), 1 => random.Next(12), 2 => random.Next(40), _ => random.Next(256) };
                image[i] = (byte)Math.Clamp(baseline + noise - (noise / 2) + ((i % stride) >= 12 ? (trial % 7) * 9 : 0), 0, 255);
            }
            bool macroblock = (trial & 1) == 0;
            bool vertical = (trial & 2) == 0;
            int level = random.Next(64);
            int interior = Math.Max(1, random.Next(level + 1));
            int edgeLimit = macroblock ? ((level + 2) * 2) + interior : (level * 2) + interior;
            int hev = level >= 40 ? 2 : level >= 15 ? 1 : 0;
            int step = vertical ? 1 : stride, along = vertical ? stride : 1;
            int q0 = (8 * stride) + 8;
            byte[] scalar = (byte[])image.Clone(), vector = (byte[])image.Clone();
            for (int i = 0; i < 8; i++)
            {
                decoder.EdgeFilter(scalar, q0 + (i * along), step, edgeLimit, interior, hev, macroblock);
            }
            Vp8Decoder.EdgeFilter8(vector, q0, step, along, edgeLimit, interior, hev, macroblock);
            Assert.Equal(scalar, vector);
        }
    }
}
