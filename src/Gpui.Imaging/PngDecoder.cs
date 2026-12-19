using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Gpui.Imaging;

/// <summary>
/// PNG decoder: every color type and bit depth, Adam7 interlacing, PLTE/tRNS transparency.
/// 16-bit samples are reduced to their high byte. Ancillary chunks other than tRNS are ignored.
/// </summary>
public static class PngDecoder
{
    /// <summary>The eight-byte PNG file signature.</summary>
    public static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private enum ColorType : byte
    {
        Gray = 0,
        Rgb = 2,
        Palette = 3,
        GrayAlpha = 4,
        Rgba = 6,
    }

    private readonly record struct Header(int Width, int Height, int BitDepth, ColorType ColorType, bool Interlaced)
    {
        public int Channels => ColorType switch
        {
            ColorType.Gray => 1,
            ColorType.Rgb => 3,
            ColorType.Palette => 1,
            ColorType.GrayAlpha => 2,
            ColorType.Rgba => 4,
        };

        public int BitsPerPixel => Channels * BitDepth;

        /// <summary>Bytes per complete pixel for filtering (at least 1).</summary>
        public int FilterStride => Math.Max(1, BitsPerPixel / 8);

        public long RowBytes(int width) => ((((long)width * BitsPerPixel) + 7) / 8);
    }

    private static readonly (int X0, int Y0, int Dx, int Dy)[] s_adam7 =
    [
        (0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2),
    ];

    public static ImageFrame Decode(ReadOnlySpan<byte> data, ImageDecodeLimits limits)
    {
        if (!data.StartsWith(Signature))
        {
            throw new ImageFormatException("Not a PNG file.");
        }
        int pos = 8;
        Header? header = null;
        byte[]? palette = null; // RGBA entries
        int paletteCount = 0;
        ReadOnlySpan<byte> trns = default;
        var idat = new ArrayBufferWriter<byte>(data.Length);
        bool sawIend = false;
        while (pos + 8 <= data.Length)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(data[pos..]);
            ReadOnlySpan<byte> type = data.Slice(pos + 4, 4);
            if (length > int.MaxValue || pos + 12L + length > data.Length)
            {
                throw new ImageFormatException("Truncated PNG chunk.");
            }
            ReadOnlySpan<byte> body = data.Slice(pos + 8, (int)length);
            pos += 12 + (int)length;
            if (type.SequenceEqual("IHDR"u8))
            {
                header = ParseHeader(body, limits);
            }
            else if (header is null)
            {
                throw new ImageFormatException("PNG chunk before IHDR.");
            }
            else if (type.SequenceEqual("PLTE"u8))
            {
                if (body.Length % 3 != 0 || body.Length / 3 > 256 || body.Length == 0)
                {
                    throw new ImageFormatException("Invalid PNG palette.");
                }
                paletteCount = body.Length / 3;
                palette = new byte[256 * 4];
                for (int i = 0; i < paletteCount; i++)
                {
                    palette[(i * 4) + 0] = body[(i * 3) + 0];
                    palette[(i * 4) + 1] = body[(i * 3) + 1];
                    palette[(i * 4) + 2] = body[(i * 3) + 2];
                    palette[(i * 4) + 3] = 255;
                }
            }
            else if (type.SequenceEqual("tRNS"u8))
            {
                trns = body;
            }
            else if (type.SequenceEqual("IDAT"u8))
            {
                idat.Write(body);
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                sawIend = true;
                break;
            }
            else if ((type[0] & 0x20) == 0)
            {
                throw new ImageFormatException($"Unknown critical PNG chunk '{System.Text.Encoding.ASCII.GetString(type)}'.");
            }
        }
        if (header is not { } h)
        {
            throw new ImageFormatException("PNG has no IHDR.");
        }
        _ = sawIend; // Tolerate a missing IEND, as browsers do, when the data is complete.
        if (idat.WrittenCount == 0)
        {
            throw new ImageFormatException("PNG has no image data.");
        }
        if (h.ColorType == ColorType.Palette)
        {
            if (palette is null)
            {
                throw new ImageFormatException("Palette PNG without PLTE.");
            }
            for (int i = 0; i < Math.Min(trns.Length, paletteCount); i++)
            {
                palette[(i * 4) + 3] = trns[i];
            }
        }

        long expected = 0;
        if (h.Interlaced)
        {
            foreach ((int x0, int y0, int dx, int dy) in s_adam7)
            {
                int pw = (h.Width - x0 + dx - 1) / dx;
                int ph = (h.Height - y0 + dy - 1) / dy;
                if (pw > 0 && ph > 0)
                {
                    expected += ph * (1 + h.RowBytes(pw));
                }
            }
        }
        else
        {
            expected = h.Height * (1 + h.RowBytes(h.Width));
        }
        if (expected > int.MaxValue)
        {
            throw new ImageFormatException("PNG too large.");
        }
        byte[] raw = ArrayPool<byte>.Shared.Rent((int)expected);
        try
        {
            Inflate(idat.WrittenMemory, raw.AsSpan(0, (int)expected));
            var pixels = new byte[h.Width * h.Height * 4];
            Span<uint> output = MemoryMarshal.Cast<byte, uint>(pixels);
            if (h.Interlaced)
            {
                int offset = 0;
                foreach ((int x0, int y0, int dx, int dy) in s_adam7)
                {
                    int pw = (h.Width - x0 + dx - 1) / dx;
                    int ph = (h.Height - y0 + dy - 1) / dy;
                    if (pw <= 0 || ph <= 0)
                    {
                        continue;
                    }
                    int size = ph * (1 + (int)h.RowBytes(pw));
                    DecodePass(h, raw.AsSpan(offset, size), pw, ph, palette, trns, output, x0, y0, dx, dy);
                    offset += size;
                }
            }
            else
            {
                DecodePass(h, raw.AsSpan(0, (int)expected), h.Width, h.Height, palette, trns, output, 0, 0, 1, 1);
            }
            return new ImageFrame(h.Width, h.Height, pixels, TimeSpan.Zero);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(raw);
        }
    }

    private static Header ParseHeader(ReadOnlySpan<byte> body, ImageDecodeLimits limits)
    {
        if (body.Length != 13)
        {
            throw new ImageFormatException("Invalid IHDR length.");
        }
        uint width = BinaryPrimitives.ReadUInt32BigEndian(body);
        uint height = BinaryPrimitives.ReadUInt32BigEndian(body[4..]);
        limits.CheckImage(width, height);
        int depth = body[8];
        var color = (ColorType)body[9];
        bool valid = color switch
        {
            ColorType.Gray => depth is 1 or 2 or 4 or 8 or 16,
            ColorType.Palette => depth is 1 or 2 or 4 or 8,
            ColorType.Rgb or ColorType.GrayAlpha or ColorType.Rgba => depth is 8 or 16,
            _ => false,
        };
        if (!valid)
        {
            throw new ImageFormatException($"Invalid PNG color type {body[9]} with bit depth {depth}.");
        }
        if (body[10] != 0 || body[11] != 0 || body[12] > 1)
        {
            throw new ImageFormatException("Unsupported PNG compression, filter or interlace method.");
        }
        return new Header((int)width, (int)height, depth, color, body[12] == 1);
    }

    private static void Inflate(ReadOnlyMemory<byte> compressed, Span<byte> destination)
    {
        using var input = new MemoryStream(MemoryMarshal.TryGetArray(compressed, out ArraySegment<byte> segment)
            ? segment.Array! : compressed.ToArray(), segment.Offset, compressed.Length, writable: false);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        int total = 0;
        try
        {
            while (total < destination.Length)
            {
                int read = zlib.Read(destination[total..]);
                if (read == 0)
                {
                    throw new ImageFormatException("PNG image data is truncated.");
                }
                total += read;
            }
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            // Corrupt deflate data (ZLibException derives from IOException).
            throw new ImageFormatException($"PNG image data is corrupt: {e.Message}");
        }
    }

    private static void DecodePass(
        in Header h, Span<byte> raw, int width, int height, byte[]? palette, ReadOnlySpan<byte> trns,
        Span<uint> output, int x0, int y0, int dx, int dy)
    {
        int rowBytes = (int)h.RowBytes(width);
        int bpp = h.FilterStride;
        Span<byte> previous = raw.Slice(1, 0);
        byte[] zero = ArrayPool<byte>.Shared.Rent(rowBytes);
        Array.Clear(zero, 0, rowBytes);
        try
        {
            for (int y = 0; y < height; y++)
            {
                int start = y * (rowBytes + 1);
                byte filter = raw[start];
                Span<byte> row = raw.Slice(start + 1, rowBytes);
                Unfilter(filter, row, y == 0 ? zero.AsSpan(0, rowBytes) : previous, bpp);
                previous = row;
                ConvertRow(h, row, width, palette, trns, output, ((y0 + (y * dy)) * h.Width) + x0, dx);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(zero);
        }
    }

    internal static void Unfilter(byte filter, Span<byte> row, ReadOnlySpan<byte> prior, int bpp)
    {
        switch (filter)
        {
            case 0:
                break;
            case 1: // Sub
                for (int i = bpp; i < row.Length; i++)
                {
                    row[i] += row[i - bpp];
                }
                break;
            case 2: // Up
            {
                int i = 0;
                if (Vector128.IsHardwareAccelerated)
                {
                    ref byte r = ref MemoryMarshal.GetReference(row);
                    ref byte p = ref MemoryMarshal.GetReference(prior);
                    for (; i <= row.Length - 16; i += 16)
                    {
                        (Vector128.LoadUnsafe(ref r, (nuint)i) + Vector128.LoadUnsafe(ref p, (nuint)i)).StoreUnsafe(ref r, (nuint)i);
                    }
                }
                for (; i < row.Length; i++)
                {
                    row[i] += prior[i];
                }
                break;
            }
            case 3: // Average
                for (int i = 0; i < bpp && i < row.Length; i++)
                {
                    row[i] += (byte)(prior[i] >> 1);
                }
                for (int i = bpp; i < row.Length; i++)
                {
                    row[i] += (byte)((row[i - bpp] + prior[i]) >> 1);
                }
                break;
            case 4: // Paeth
                for (int i = 0; i < bpp && i < row.Length; i++)
                {
                    row[i] += prior[i];
                }
                for (int i = bpp; i < row.Length; i++)
                {
                    row[i] += Paeth(row[i - bpp], prior[i], prior[i - bpp]);
                }
                break;
            default:
                throw new ImageFormatException($"Invalid PNG filter type {filter}.");
        }
    }

    private static byte Paeth(byte a, byte b, byte c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a);
        int pb = Math.Abs(p - b);
        int pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static int Sample(ReadOnlySpan<byte> row, int index, int depth) => depth switch
    {
        8 => row[index],
        16 => row[index * 2],
        _ => (row[(index * depth) >> 3] >> (8 - depth - ((index * depth) & 7))) & ((1 << depth) - 1),
    };

    private static int Sample16(ReadOnlySpan<byte> row, int index) => (row[index * 2] << 8) | row[(index * 2) + 1];

    private static void ConvertRow(
        in Header h, ReadOnlySpan<byte> row, int width, byte[]? palette, ReadOnlySpan<byte> trns,
        Span<uint> output, int outStart, int dx)
    {
        int depth = h.BitDepth;
        switch (h.ColorType)
        {
            case ColorType.Gray:
            {
                int max = (1 << depth) - 1;
                int key = trns.Length >= 2 ? (trns[0] << 8) | trns[1] : -1;
                for (int x = 0; x < width; x++)
                {
                    int raw = depth == 16 ? Sample16(row, x) : Sample(row, x, depth);
                    int g = depth == 16 ? raw >> 8 : raw * 255 / max;
                    output[outStart + (x * dx)] = raw == key ? 0 : 0xFF000000u | ((uint)g * 0x010101u);
                }
                break;
            }
            case ColorType.Rgb:
            {
                bool hasKey = trns.Length >= 6;
                int kr = hasKey ? (trns[0] << 8) | trns[1] : -1;
                int kg = hasKey ? (trns[2] << 8) | trns[3] : -1;
                int kb = hasKey ? (trns[4] << 8) | trns[5] : -1;
                if (depth == 8 && dx == 1 && !hasKey)
                {
                    PixelOps.RgbToBgra(row[..(width * 3)], MemoryMarshal.AsBytes(output.Slice(outStart, width)));
                    break;
                }
                for (int x = 0; x < width; x++)
                {
                    int r, g, b;
                    bool transparent;
                    if (depth == 16)
                    {
                        int r16 = Sample16(row, x * 3), g16 = Sample16(row, (x * 3) + 1), b16 = Sample16(row, (x * 3) + 2);
                        transparent = r16 == kr && g16 == kg && b16 == kb;
                        (r, g, b) = (r16 >> 8, g16 >> 8, b16 >> 8);
                    }
                    else
                    {
                        (r, g, b) = (row[x * 3], row[(x * 3) + 1], row[(x * 3) + 2]);
                        transparent = r == kr && g == kg && b == kb;
                    }
                    output[outStart + (x * dx)] = transparent ? 0 : 0xFF000000u | ((uint)r << 16) | ((uint)g << 8) | (uint)b;
                }
                break;
            }
            case ColorType.Palette:
            {
                for (int x = 0; x < width; x++)
                {
                    int index = Sample(row, x, depth);
                    int o = index * 4;
                    output[outStart + (x * dx)] = PixelOps.PackPremultiplied(palette![o], palette[o + 1], palette[o + 2], palette[o + 3]);
                }
                break;
            }
            case ColorType.GrayAlpha:
                for (int x = 0; x < width; x++)
                {
                    byte g = (byte)Sample(row, x * 2, depth);
                    byte a = (byte)Sample(row, (x * 2) + 1, depth);
                    output[outStart + (x * dx)] = PixelOps.PackPremultiplied(g, g, g, a);
                }
                break;
            case ColorType.Rgba:
                if (depth == 8 && dx == 1)
                {
                    PixelOps.RgbaToBgraPremultiplied(row[..(width * 4)], MemoryMarshal.AsBytes(output.Slice(outStart, width)));
                    break;
                }
                for (int x = 0; x < width; x++)
                {
                    output[outStart + (x * dx)] = PixelOps.PackPremultiplied(
                        (byte)Sample(row, x * 4, depth), (byte)Sample(row, (x * 4) + 1, depth),
                        (byte)Sample(row, (x * 4) + 2, depth), (byte)Sample(row, (x * 4) + 3, depth));
                }
                break;
        }
    }
}
