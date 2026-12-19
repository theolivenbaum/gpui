using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Gpui.Imaging;

/// <summary>
/// BMP decoder: OS/2 core and Windows info headers (v1–v5), 1/4/8-bit palettes, RLE4/RLE8,
/// 16/24/32-bit (BI_RGB and BI_BITFIELDS, with an alpha mask when the header declares one),
/// bottom-up and top-down rows.
/// </summary>
public static class BmpDecoder
{
    private const int BiRgb = 0, BiRle8 = 1, BiRle4 = 2, BiBitfields = 3, BiAlphaBitfields = 6;

    public static ImageFrame Decode(ReadOnlySpan<byte> data, ImageDecodeLimits limits)
    {
        if (data.Length < 26 || data[0] != 'B' || data[1] != 'M')
        {
            throw new ImageFormatException("Not a BMP file.");
        }
        uint pixelOffset = BinaryPrimitives.ReadUInt32LittleEndian(data[10..]);
        int headerSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[14..]);
        if (headerSize < 12 || 14L + headerSize > data.Length)
        {
            throw new ImageFormatException("Invalid BMP header.");
        }
        ReadOnlySpan<byte> h = data.Slice(14, headerSize);
        int width, height, bitCount, compression = BiRgb, colorsUsed = 0;
        bool core = headerSize == 12;
        if (core)
        {
            width = BinaryPrimitives.ReadUInt16LittleEndian(h[4..]);
            height = BinaryPrimitives.ReadInt16LittleEndian(h[6..]);
            bitCount = BinaryPrimitives.ReadUInt16LittleEndian(h[10..]);
        }
        else
        {
            if (headerSize < 16)
            {
                throw new ImageFormatException("Invalid BMP header.");
            }
            width = BinaryPrimitives.ReadInt32LittleEndian(h[4..]);
            height = BinaryPrimitives.ReadInt32LittleEndian(h[8..]);
            bitCount = BinaryPrimitives.ReadUInt16LittleEndian(h[14..]);
            if (headerSize >= 20)
            {
                compression = (int)BinaryPrimitives.ReadUInt32LittleEndian(h[16..]);
            }
            if (headerSize >= 36)
            {
                colorsUsed = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(h[32..]), 256u);
            }
        }
        bool topDown = height < 0;
        if (height == int.MinValue)
        {
            throw new ImageFormatException("Invalid BMP height.");
        }
        height = Math.Abs(height);
        limits.CheckImage(width, height);

        // Channel masks for 16/32-bit images.
        uint rMask = 0, gMask = 0, bMask = 0, aMask = 0;
        int afterHeader = 14 + headerSize;
        if (bitCount is 16 or 32)
        {
            if (compression is BiBitfields or BiAlphaBitfields)
            {
                if (headerSize >= 52)
                {
                    rMask = BinaryPrimitives.ReadUInt32LittleEndian(h[40..]);
                    gMask = BinaryPrimitives.ReadUInt32LittleEndian(h[44..]);
                    bMask = BinaryPrimitives.ReadUInt32LittleEndian(h[48..]);
                    aMask = headerSize >= 56 ? BinaryPrimitives.ReadUInt32LittleEndian(h[52..]) : 0;
                }
                else
                {
                    int count = compression == BiAlphaBitfields ? 4 : 3;
                    if (afterHeader + (count * 4) > data.Length)
                    {
                        throw new ImageFormatException("Truncated BMP bit fields.");
                    }
                    rMask = BinaryPrimitives.ReadUInt32LittleEndian(data[afterHeader..]);
                    gMask = BinaryPrimitives.ReadUInt32LittleEndian(data[(afterHeader + 4)..]);
                    bMask = BinaryPrimitives.ReadUInt32LittleEndian(data[(afterHeader + 8)..]);
                    aMask = count == 4 ? BinaryPrimitives.ReadUInt32LittleEndian(data[(afterHeader + 12)..]) : 0;
                    afterHeader += count * 4;
                }
            }
            else if (compression == BiRgb)
            {
                (rMask, gMask, bMask) = bitCount == 16 ? (0x7C00u, 0x03E0u, 0x001Fu) : (0x00FF0000u, 0x0000FF00u, 0x000000FFu);
                // V3+ headers may declare an alpha mask even for BI_RGB; most writers leave the
                // alpha byte zero, so only honor it when the header says so.
                aMask = headerSize >= 56 && bitCount == 32 ? BinaryPrimitives.ReadUInt32LittleEndian(h[52..]) : 0;
            }
            else
            {
                throw new ImageFormatException($"Unsupported BMP compression {compression}.");
            }
        }
        else if (bitCount is 1 or 4 or 8)
        {
            if (compression is not (BiRgb or BiRle8 or BiRle4) || (compression == BiRle8 && bitCount != 8) || (compression == BiRle4 && bitCount != 4))
            {
                throw new ImageFormatException($"Unsupported BMP compression {compression}.");
            }
        }
        else if (bitCount != 24 || compression != BiRgb)
        {
            throw new ImageFormatException($"Unsupported BMP bit depth {bitCount}.");
        }

        uint[] palette = [];
        if (bitCount <= 8)
        {
            int entries = colorsUsed > 0 ? colorsUsed : 1 << bitCount;
            int entrySize = core ? 3 : 4;
            palette = new uint[256];
            for (int i = 0; i < entries; i++)
            {
                int o = afterHeader + (i * entrySize);
                if (o + 3 > data.Length)
                {
                    break;
                }
                palette[i] = 0xFF000000u | ((uint)data[o + 2] << 16) | ((uint)data[o + 1] << 8) | data[o];
            }
        }
        if (pixelOffset >= data.Length)
        {
            throw new ImageFormatException("BMP pixel data offset is out of range.");
        }
        ReadOnlySpan<byte> pixelsIn = data[(int)pixelOffset..];
        var pixels = new byte[width * height * 4];
        Span<uint> output = MemoryMarshal.Cast<byte, uint>(pixels);

        if (compression is BiRle8 or BiRle4)
        {
            DecodeRle(pixelsIn, compression == BiRle4, palette, output, width, height, topDown);
            return new ImageFrame(width, height, pixels, TimeSpan.Zero);
        }

        long rowBytes = (((long)width * bitCount) + 31) / 32 * 4;
        if (rowBytes * height > pixelsIn.Length)
        {
            // Tolerate a truncated final row set only if at least one row is present.
            if (pixelsIn.Length < rowBytes)
            {
                throw new ImageFormatException("Truncated BMP pixel data.");
            }
        }
        bool anyAlpha = false;
        for (int y = 0; y < height; y++)
        {
            long start = y * rowBytes;
            if (start + rowBytes > pixelsIn.Length)
            {
                break;
            }
            ReadOnlySpan<byte> row = pixelsIn.Slice((int)start, (int)rowBytes);
            int outY = topDown ? y : height - 1 - y;
            Span<uint> outRow = output.Slice(outY * width, width);
            switch (bitCount)
            {
                case 1 or 4 or 8:
                    for (int x = 0; x < width; x++)
                    {
                        int bit = x * bitCount;
                        int index = (row[bit >> 3] >> (8 - bitCount - (bit & 7))) & ((1 << bitCount) - 1);
                        outRow[x] = palette[index];
                    }
                    break;
                case 24:
                    for (int x = 0; x < width; x++)
                    {
                        outRow[x] = 0xFF000000u | ((uint)row[(x * 3) + 2] << 16) | ((uint)row[(x * 3) + 1] << 8) | row[x * 3];
                    }
                    break;
                case 16 or 32:
                    for (int x = 0; x < width; x++)
                    {
                        uint v = bitCount == 16 ? BinaryPrimitives.ReadUInt16LittleEndian(row[(x * 2)..]) : BinaryPrimitives.ReadUInt32LittleEndian(row[(x * 4)..]);
                        byte r = Extract(v, rMask), g = Extract(v, gMask), b = Extract(v, bMask);
                        byte a = aMask != 0 ? Extract(v, aMask) : (byte)255;
                        anyAlpha |= a != 0;
                        outRow[x] = ((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | b;
                    }
                    break;
            }
        }
        if (aMask != 0)
        {
            if (!anyAlpha)
            {
                // An all-zero alpha channel means the writer didn't use it.
                foreach (ref uint p in output)
                {
                    p |= 0xFF000000u;
                }
            }
            else
            {
                PixelOps.PremultiplyInPlace(pixels);
            }
        }
        return new ImageFrame(width, height, pixels, TimeSpan.Zero);
    }

    private static byte Extract(uint value, uint mask)
    {
        if (mask == 0)
        {
            return 0;
        }
        int shift = BitOperations.TrailingZeroCount(mask);
        int bits = BitOperations.PopCount(mask);
        uint v = (value & mask) >> shift;
        if (bits >= 8)
        {
            return (byte)(v >> (bits - 8));
        }
        uint max = (1u << bits) - 1;
        return (byte)(((v * 255) + (max / 2)) / max);
    }

    private static void DecodeRle(ReadOnlySpan<byte> src, bool rle4, uint[] palette, Span<uint> output, int width, int height, bool topDown)
    {
        int x = 0, y = 0, p = 0;
        void Put(Span<uint> o, int px, int py, int index)
        {
            if (px < width && py < height)
            {
                int row = topDown ? py : height - 1 - py;
                o[(row * width) + px] = palette[index];
            }
        }
        while (p + 1 < src.Length && y < height)
        {
            int count = src[p++];
            int value = src[p++];
            if (count > 0)
            {
                for (int i = 0; i < count; i++)
                {
                    int index = rle4 ? ((i & 1) == 0 ? value >> 4 : value & 15) : value;
                    Put(output, x++, y, index);
                }
                continue;
            }
            switch (value)
            {
                case 0:
                    x = 0;
                    y++;
                    break;
                case 1:
                    return;
                case 2:
                    if (p + 1 >= src.Length)
                    {
                        return;
                    }
                    x += src[p++];
                    y += src[p++];
                    break;
                default:
                {
                    int bytes = rle4 ? (value + 1) / 2 : value;
                    if (p + bytes > src.Length)
                    {
                        throw new ImageFormatException("Truncated BMP RLE data.");
                    }
                    for (int i = 0; i < value; i++)
                    {
                        int index = rle4 ? ((i & 1) == 0 ? src[p + (i / 2)] >> 4 : src[p + (i / 2)] & 15) : src[p + i];
                        Put(output, x++, y, index);
                    }
                    p += (bytes + 1) & ~1; // absolute runs are word-aligned
                    break;
                }
            }
        }
    }
}
