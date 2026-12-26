using System.Buffers.Binary;

namespace Gpui.Imaging;

/// <summary>
/// WebP decoding: the RIFF container, simple lossy (<c>VP8 </c>) and lossless (<c>VP8L</c>) images,
/// extended images (<c>VP8X</c>) with an alpha channel (<c>ALPH</c>, raw or lossless-compressed,
/// with its prediction filters), and animations (<c>ANIM</c>/<c>ANMF</c>), composited onto a
/// canvas like GIF frames. Frames come out as premultiplied BGRA.
/// </summary>
public static class WebPDecoder
{
    private readonly record struct Chunk(uint FourCc, int Offset, int Length);

    private static uint FourCc(ReadOnlySpan<byte> s) => BinaryPrimitives.ReadUInt32LittleEndian(s);

    private static readonly uint s_vp8 = FourCc("VP8 "u8), s_vp8l = FourCc("VP8L"u8), s_vp8x = FourCc("VP8X"u8),
        s_alph = FourCc("ALPH"u8), s_anim = FourCc("ANIM"u8), s_anmf = FourCc("ANMF"u8);

    public static DecodedImage Decode(ReadOnlySpan<byte> data, ImageDecodeLimits limits)
    {
        try
        {
            return DecodeCore(data, limits);
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or OverflowException)
        {
            // Corrupt sizes and codes can index past the decoders' tables; report them as corrupt data.
            throw new ImageFormatException("Corrupt WebP data.", e);
        }
    }

    private static DecodedImage DecodeCore(ReadOnlySpan<byte> data, ImageDecodeLimits limits)
    {
        if (data.Length < 12 || !data.StartsWith("RIFF"u8) || !data.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            throw new ImageFormatException("Not a WebP file.");
        }
        // Copy once: VP8 partitions are decoded from memory slices.
        byte[] bytes = data.ToArray();
        long riffEnd = Math.Min(bytes.Length, 8L + BinaryPrimitives.ReadUInt32LittleEndian(data[4..]));
        List<Chunk> chunks = ReadChunks(bytes, 12, (int)riffEnd);
        if (chunks.Count == 0)
        {
            throw new ImageFormatException("WebP file has no chunks.");
        }
        Chunk first = chunks[0];
        if (first.FourCc == s_vp8)
        {
            byte[] rgba = Vp8Decoder.DecodeRgba(bytes.AsMemory(first.Offset, first.Length), limits, out int w, out int h);
            return Still(w, h, rgba);
        }
        if (first.FourCc == s_vp8l)
        {
            uint[] argb = WebPLossless.Decode(bytes.AsSpan(first.Offset, first.Length), limits, out int w, out int h);
            return Still(w, h, ArgbToRgba(argb));
        }
        if (first.FourCc != s_vp8x || first.Length < 10)
        {
            throw new ImageFormatException("Unsupported WebP layout.");
        }
        ReadOnlySpan<byte> header = bytes.AsSpan(first.Offset, first.Length);
        bool animated = (header[0] & 0x02) != 0;
        int canvasWidth = Read24(header[4..]) + 1;
        int canvasHeight = Read24(header[7..]) + 1;
        limits.CheckImage(canvasWidth, canvasHeight);
        return animated
            ? DecodeAnimation(bytes, chunks, canvasWidth, canvasHeight, limits)
            : DecodeExtendedStill(bytes, chunks, canvasWidth, canvasHeight, limits);
    }

    private static int Read24(ReadOnlySpan<byte> s) => s[0] | (s[1] << 8) | (s[2] << 16);

    private static List<Chunk> ReadChunks(byte[] data, int start, int end)
    {
        var chunks = new List<Chunk>();
        int position = start;
        while (position + 8 <= end)
        {
            uint fourCc = FourCc(data.AsSpan(position));
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position + 4));
            int offset = position + 8;
            if (size > (uint)(end - offset))
            {
                throw new ImageFormatException("Truncated WebP chunk.");
            }
            chunks.Add(new Chunk(fourCc, offset, (int)size));
            position = offset + (int)size + (int)(size & 1);
        }
        return chunks;
    }

    private static DecodedImage Still(int width, int height, byte[] rgba) =>
        new(ImageFormat.WebP, [new ImageFrame(width, height, RgbaToPremultipliedBgra(rgba), TimeSpan.Zero)]);

    private static DecodedImage DecodeExtendedStill(byte[] bytes, List<Chunk> chunks, int width, int height, ImageDecodeLimits limits)
    {
        (byte[] rgba, int w, int h) = DecodeFrameChunks(bytes, chunks, 1, chunks.Count, limits);
        if (w != width || h != height)
        {
            throw new ImageFormatException("WebP image size doesn't match its canvas.");
        }
        return Still(w, h, rgba);
    }

    /// <summary>Decodes the image of a still image or one animation frame: [ALPH] VP8, or VP8L, among other chunks.</summary>
    private static (byte[] Rgba, int Width, int Height) DecodeFrameChunks(byte[] bytes, List<Chunk> chunks, int from, int to, ImageDecodeLimits limits)
    {
        Chunk? alpha = null;
        for (int i = from; i < to; i++)
        {
            Chunk chunk = chunks[i];
            if (chunk.FourCc == s_alph)
            {
                alpha ??= chunk;
            }
            else if (chunk.FourCc == s_vp8l)
            {
                uint[] argb = WebPLossless.Decode(bytes.AsSpan(chunk.Offset, chunk.Length), limits, out int w, out int h);
                return (ArgbToRgba(argb), w, h);
            }
            else if (chunk.FourCc == s_vp8)
            {
                byte[] rgba = Vp8Decoder.DecodeRgba(bytes.AsMemory(chunk.Offset, chunk.Length), limits, out int w, out int h);
                if (alpha is { } a)
                {
                    ApplyAlpha(bytes.AsSpan(a.Offset, a.Length), rgba, w, h, limits);
                }
                return (rgba, w, h);
            }
        }
        throw new ImageFormatException("WebP image has no VP8 or VP8L data.");
    }

    /// <summary>Decodes an ALPH chunk into the alpha bytes of <paramref name="rgba"/>, undoing its prediction filter.</summary>
    private static void ApplyAlpha(ReadOnlySpan<byte> chunk, byte[] rgba, int width, int height, ImageDecodeLimits limits)
    {
        if (chunk.Length < 1)
        {
            throw new ImageFormatException("Empty WebP alpha chunk.");
        }
        int info = chunk[0];
        int filtering = (info >> 2) & 3;
        int compression = info & 3;
        byte[] values;
        switch (compression)
        {
            case 0:
                if (chunk.Length - 1 < width * height)
                {
                    throw new ImageFormatException("Truncated WebP alpha data.");
                }
                values = chunk.Slice(1, width * height).ToArray();
                break;
            case 1:
                uint[] argb = WebPLossless.DecodeImplicit(chunk[1..], width, height, limits);
                values = new byte[width * height];
                for (int i = 0; i < values.Length; i++)
                {
                    values[i] = (byte)(argb[i] >> 8); // the green channel carries alpha
                }
                break;
            default:
                throw new ImageFormatException("Unsupported WebP alpha compression.");
        }
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = (y * width) + x;
                int predictor = filtering switch
                {
                    0 => 0,
                    1 => x > 0 ? rgba[((i - 1) * 4) + 3] : y > 0 ? rgba[((i - width) * 4) + 3] : 0,
                    2 => y > 0 ? rgba[((i - width) * 4) + 3] : x > 0 ? rgba[((i - 1) * 4) + 3] : 0,
                    _ => Gradient(rgba, x, y, width),
                };
                rgba[(i * 4) + 3] = (byte)(predictor + values[i]);
            }
        }
    }

    private static int Gradient(byte[] rgba, int x, int y, int width)
    {
        int i = (y * width) + x;
        if (x == 0 && y == 0)
        {
            return 0;
        }
        if (x == 0)
        {
            return rgba[((i - width) * 4) + 3];
        }
        if (y == 0)
        {
            return rgba[((i - 1) * 4) + 3];
        }
        int left = rgba[((i - 1) * 4) + 3], top = rgba[((i - width) * 4) + 3], topLeft = rgba[((i - width - 1) * 4) + 3];
        return Math.Clamp(left + top - topLeft, 0, 255);
    }

    private static DecodedImage DecodeAnimation(byte[] bytes, List<Chunk> chunks, int width, int height, ImageDecodeLimits limits)
    {
        int loopCount = 0;
        foreach (Chunk chunk in chunks)
        {
            if (chunk.FourCc == s_anim && chunk.Length >= 6)
            {
                loopCount = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(chunk.Offset + 4));
            }
        }
        // Straight-alpha RGBA canvas, transparent to start and where frames are disposed (as libwebp's
        // WebPAnimDecoder and browsers do; the ANIM background color is only a hint).
        byte[] canvas = new byte[width * height * 4];
        var frames = new List<ImageFrame>();
        long totalBytes = 0;
        (int X, int Y, int W, int H)? dispose = null;
        foreach (Chunk chunk in chunks)
        {
            if (chunk.FourCc != s_anmf)
            {
                continue;
            }
            if (chunk.Length < 16)
            {
                throw new ImageFormatException("Truncated WebP animation frame.");
            }
            ReadOnlySpan<byte> h = bytes.AsSpan(chunk.Offset, 16);
            int fx = Read24(h) * 2, fy = Read24(h[3..]) * 2;
            int fw = Read24(h[6..]) + 1, fh = Read24(h[9..]) + 1;
            int duration = Read24(h[12..]);
            bool blend = (h[15] & 0x02) == 0;
            bool disposeAfter = (h[15] & 0x01) != 0;
            if (fx + fw > width || fy + fh > height)
            {
                throw new ImageFormatException("WebP animation frame lies outside the canvas.");
            }
            if (dispose is { } d)
            {
                for (int y = d.Y; y < d.Y + d.H; y++)
                {
                    canvas.AsSpan(((y * width) + d.X) * 4, d.W * 4).Clear();
                }
            }
            List<Chunk> inner = ReadChunks(bytes, chunk.Offset + 16, chunk.Offset + chunk.Length);
            (byte[] rgba, int w, int hh) = DecodeFrameChunks(bytes, inner, 0, inner.Count, limits);
            if (w != fw || hh != fh)
            {
                throw new ImageFormatException("WebP animation frame size doesn't match its header.");
            }
            for (int y = 0; y < fh; y++)
            {
                for (int x = 0; x < fw; x++)
                {
                    int src = ((y * fw) + x) * 4;
                    int dst = (((fy + y) * width) + fx + x) * 4;
                    if (blend)
                    {
                        BlendOver(rgba.AsSpan(src, 4), canvas.AsSpan(dst, 4));
                    }
                    else
                    {
                        rgba.AsSpan(src, 4).CopyTo(canvas.AsSpan(dst, 4));
                    }
                }
            }
            totalBytes += (long)width * height * 4;
            if (totalBytes > limits.MaxFrameBytes)
            {
                throw new ImageFormatException("WebP animation exceeds the decode limit.");
            }
            frames.Add(new ImageFrame(width, height, RgbaToPremultipliedBgra(canvas), TimeSpan.FromMilliseconds(duration)));
            dispose = disposeAfter ? (fx, fy, fw, fh) : null;
        }
        if (frames.Count == 0)
        {
            throw new ImageFormatException("WebP animation has no frames.");
        }
        return new DecodedImage(ImageFormat.WebP, frames, loopCount);
    }

    /// <summary>Non-premultiplied "source over" (libwebp's <c>BlendPixelNonPremult</c>).</summary>
    private static void BlendOver(ReadOnlySpan<byte> src, Span<byte> dst)
    {
        int srcA = src[3];
        if (srcA == 255)
        {
            src.CopyTo(dst);
            return;
        }
        if (srcA == 0)
        {
            return;
        }
        int dstA = dst[3];
        int dstFactorA = DivBy255(dstA * (255 - srcA));
        int blendA = srcA + dstFactorA;
        uint scale = (1u << 24) / (uint)blendA + 1;
        for (int c = 0; c < 3; c++)
        {
            uint unscaled = ((uint)src[c] * (uint)srcA) + ((uint)dst[c] * (uint)dstFactorA);
            dst[c] = (byte)((unscaled * scale) >> 24);
        }
        dst[3] = (byte)blendA;
    }

    private static int DivBy255(int v) => (((v + 0x80) >> 8) + v + 0x80) >> 8;

    private static byte[] ArgbToRgba(uint[] argb)
    {
        byte[] rgba = new byte[argb.Length * 4];
        for (int i = 0; i < argb.Length; i++)
        {
            uint p = argb[i];
            rgba[i * 4] = (byte)(p >> 16);
            rgba[(i * 4) + 1] = (byte)(p >> 8);
            rgba[(i * 4) + 2] = (byte)p;
            rgba[(i * 4) + 3] = (byte)(p >> 24);
        }
        return rgba;
    }

    private static byte[] RgbaToPremultipliedBgra(byte[] rgba)
    {
        byte[] bgra = new byte[rgba.Length];
        for (int i = 0; i < rgba.Length; i += 4)
        {
            byte a = rgba[i + 3];
            bgra[i] = PixelOps.Div255(rgba[i + 2] * a);
            bgra[i + 1] = PixelOps.Div255(rgba[i + 1] * a);
            bgra[i + 2] = PixelOps.Div255(rgba[i] * a);
            bgra[i + 3] = a;
        }
        return bgra;
    }
}
