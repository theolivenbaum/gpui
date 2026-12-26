using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Gpui.Imaging;

/// <summary>
/// GIF decoder: still and animated (GIF87a/89a), local/global palettes, transparency,
/// interlacing, frame delays, disposal methods and the NETSCAPE loop count. Every output frame
/// is a fully composited canvas, as browsers display it.
/// </summary>
public static class GifDecoder
{
    private enum Disposal : byte
    {
        None,
        Keep,
        Background,
        Previous,
    }

    /// <summary>Browsers clamp delays of 10 ms or less to 100 ms; so do we.</summary>
    private static readonly TimeSpan s_defaultDelay = TimeSpan.FromMilliseconds(100);

    public static DecodedImage Decode(ReadOnlySpan<byte> data, ImageDecodeLimits limits)
    {
        if (data.Length < 13 || !(data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8)))
        {
            throw new ImageFormatException("Not a GIF file.");
        }
        int width = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
        limits.CheckImage(width, height);
        int packed = data[10];
        int pos = 13;
        uint[]? globalPalette = null;
        if ((packed & 0x80) != 0)
        {
            globalPalette = ReadPalette(data, ref pos, 2 << (packed & 7));
        }

        var canvas = new uint[width * height];
        uint[]? saved = null;
        var frames = new List<ImageFrame>();
        long frameBytes = 0;
        int loopCount = 0;
        // Graphic control state for the next image.
        int transparentIndex = -1;
        TimeSpan delay = s_defaultDelay;
        Disposal disposal = Disposal.None;
        byte[]? indices = null;

        while (pos < data.Length)
        {
            byte block = data[pos++];
            if (block == 0x3B)
            {
                break;
            }
            if (block == 0x21)
            {
                if (pos >= data.Length)
                {
                    break;
                }
                byte label = data[pos++];
                if (label == 0xF9 && pos < data.Length && data[pos] >= 4 && pos + 5 <= data.Length)
                {
                    byte flags = data[pos + 1];
                    int centiseconds = BinaryPrimitives.ReadUInt16LittleEndian(data[(pos + 2)..]);
                    transparentIndex = (flags & 1) != 0 ? data[pos + 4] : -1;
                    disposal = (Disposal)Math.Min((flags >> 2) & 7, 3);
                    delay = centiseconds <= 1 ? s_defaultDelay : TimeSpan.FromMilliseconds(centiseconds * 10);
                }
                else if (label == 0xFF && pos + 12 <= data.Length && data[pos] == 11
                    && (data.Slice(pos + 1, 11).SequenceEqual("NETSCAPE2.0"u8) || data.Slice(pos + 1, 11).SequenceEqual("ANIMEXTS1.0"u8)))
                {
                    int sub = pos + 12;
                    if (sub + 4 <= data.Length && data[sub] >= 3 && data[sub + 1] == 1)
                    {
                        loopCount = BinaryPrimitives.ReadUInt16LittleEndian(data[(sub + 2)..]);
                    }
                }
                SkipSubBlocks(data, ref pos);
                continue;
            }
            if (block != 0x2C)
            {
                // Garbage between blocks: stop, keeping the frames decoded so far.
                if (frames.Count > 0)
                {
                    break;
                }
                throw new ImageFormatException($"Unexpected GIF block 0x{block:X2}.");
            }
            if (pos + 9 > data.Length)
            {
                throw new ImageFormatException("Truncated GIF image descriptor.");
            }
            int left = BinaryPrimitives.ReadUInt16LittleEndian(data[pos..]);
            int top = BinaryPrimitives.ReadUInt16LittleEndian(data[(pos + 2)..]);
            int fw = BinaryPrimitives.ReadUInt16LittleEndian(data[(pos + 4)..]);
            int fh = BinaryPrimitives.ReadUInt16LittleEndian(data[(pos + 6)..]);
            int imagePacked = data[pos + 8];
            pos += 9;
            uint[]? palette = globalPalette;
            if ((imagePacked & 0x80) != 0)
            {
                palette = ReadPalette(data, ref pos, 2 << (imagePacked & 7));
            }
            bool interlaced = (imagePacked & 0x40) != 0;
            if (pos >= data.Length)
            {
                throw new ImageFormatException("Truncated GIF image data.");
            }
            int minCodeSize = data[pos++];
            if (minCodeSize is < 1 or > 11)
            {
                throw new ImageFormatException("Invalid GIF LZW code size.");
            }
            int count = fw * fh;
            if (indices is null || indices.Length < count)
            {
                indices = new byte[Math.Max(count, 1)];
            }
            int decoded = DecodeLzw(data, ref pos, minCodeSize, indices.AsSpan(0, count));
            palette ??= s_grayPalette;

            if (disposal == Disposal.Previous)
            {
                saved ??= new uint[canvas.Length];
                canvas.CopyTo(saved, 0);
            }
            // Composite the decoded rows onto the canvas.
            for (int i = 0; i < decoded; i++)
            {
                int row = i / fw;
                int col = i % fw;
                int y = top + (interlaced ? InterlacedRow(row, fh) : row);
                int x = left + col;
                if ((uint)x >= (uint)width || (uint)y >= (uint)height)
                {
                    continue;
                }
                int index = indices[i];
                if (index == transparentIndex || index >= palette.Length)
                {
                    continue;
                }
                canvas[(y * width) + x] = palette[index];
            }

            frameBytes += (long)width * height * 4;
            if (frameBytes > limits.MaxFrameBytes)
            {
                throw new ImageFormatException("GIF animation exceeds the decode limit.");
            }
            byte[] pixels = MemoryMarshal.AsBytes(canvas.AsSpan()).ToArray();
            frames.Add(new ImageFrame(width, height, pixels, delay));

            switch (disposal)
            {
                case Disposal.None:
                case Disposal.Keep:
                    break;
                case Disposal.Background:
                    for (int y = Math.Max(top, 0); y < Math.Min(top + fh, height); y++)
                    {
                        int x0 = Math.Min(left, width);
                        int x1 = Math.Min(left + fw, width);
                        canvas.AsSpan((y * width) + x0, x1 - x0).Clear();
                    }
                    break;
                case Disposal.Previous:
                    saved!.CopyTo(canvas, 0);
                    break;
            }
            transparentIndex = -1;
            delay = s_defaultDelay;
            disposal = Disposal.None;
        }
        if (frames.Count == 0)
        {
            throw new ImageFormatException("GIF has no frames.");
        }
        return new DecodedImage(ImageFormat.Gif, frames, loopCount);
    }

    private static readonly uint[] s_grayPalette = CreateGrayPalette();

    private static uint[] CreateGrayPalette()
    {
        var palette = new uint[256];
        for (int i = 0; i < 256; i++)
        {
            palette[i] = 0xFF000000u | ((uint)i * 0x010101u);
        }
        return palette;
    }

    private static uint[] ReadPalette(ReadOnlySpan<byte> data, ref int pos, int entries)
    {
        if (pos + (entries * 3) > data.Length)
        {
            throw new ImageFormatException("Truncated GIF color table.");
        }
        var palette = new uint[entries];
        for (int i = 0; i < entries; i++)
        {
            int o = pos + (i * 3);
            palette[i] = 0xFF000000u | ((uint)data[o] << 16) | ((uint)data[o + 1] << 8) | data[o + 2];
        }
        pos += entries * 3;
        return palette;
    }

    private static void SkipSubBlocks(ReadOnlySpan<byte> data, ref int pos)
    {
        while (pos < data.Length)
        {
            int size = data[pos++];
            if (size == 0)
            {
                return;
            }
            pos += size;
        }
    }

    private static int InterlacedRow(int row, int height)
    {
        int pass1 = (height + 7) / 8;
        if (row < pass1)
        {
            return row * 8;
        }
        row -= pass1;
        int pass2 = (height + 3) / 8;
        if (row < pass2)
        {
            return 4 + (row * 8);
        }
        row -= pass2;
        int pass3 = (height + 1) / 4;
        if (row < pass3)
        {
            return 2 + (row * 4);
        }
        row -= pass3;
        return 1 + (row * 2);
    }

    /// <summary>Decodes LZW sub-blocks into <paramref name="output"/>; returns how many indices were produced.</summary>
    internal static int DecodeLzw(ReadOnlySpan<byte> data, ref int pos, int minCodeSize, Span<byte> output)
    {
        const int MaxCodes = 4096;
        Span<short> prefix = stackalloc short[MaxCodes];
        Span<byte> suffix = stackalloc byte[MaxCodes];
        Span<byte> first = stackalloc byte[MaxCodes];
        Span<byte> stack = stackalloc byte[MaxCodes + 1];
        int clear = 1 << minCodeSize;
        int end = clear + 1;
        for (int i = 0; i < clear; i++)
        {
            prefix[i] = -1;
            suffix[i] = (byte)i;
            first[i] = (byte)i;
        }
        int codeSize = minCodeSize + 1;
        int next = clear + 2;
        int previous = -1;
        int written = 0;
        uint bits = 0;
        int bitCount = 0;
        int blockRemaining = 0;
        bool ended = false;
        while (!ended && written < output.Length)
        {
            // Refill from sub-blocks.
            while (bitCount < codeSize)
            {
                if (blockRemaining == 0)
                {
                    if (pos >= data.Length)
                    {
                        ended = true;
                        break;
                    }
                    blockRemaining = data[pos++];
                    if (blockRemaining == 0)
                    {
                        ended = true;
                        pos--; // leave the terminator for the skip below
                        break;
                    }
                }
                if (pos >= data.Length)
                {
                    ended = true;
                    break;
                }
                bits |= (uint)data[pos++] << bitCount;
                bitCount += 8;
                blockRemaining--;
            }
            if (bitCount < codeSize)
            {
                break;
            }
            int code = (int)(bits & ((1u << codeSize) - 1));
            bits >>= codeSize;
            bitCount -= codeSize;
            if (code == clear)
            {
                codeSize = minCodeSize + 1;
                next = clear + 2;
                previous = -1;
                continue;
            }
            if (code == end)
            {
                break;
            }
            int top = 0;
            int current;
            if (previous < 0)
            {
                if (code >= clear)
                {
                    break; // Corrupt: the first code must be a literal.
                }
                output[written++] = (byte)code;
                previous = code;
                continue;
            }
            if (code < next)
            {
                current = code;
            }
            else if (code == next)
            {
                // KwKwK: the string is previous + first(previous).
                stack[top++] = first[previous];
                current = previous;
            }
            else
            {
                break; // Corrupt code.
            }
            byte firstChar = first[current];
            while (current >= 0 && top < stack.Length)
            {
                stack[top++] = suffix[current];
                current = prefix[current];
            }
            while (top > 0 && written < output.Length)
            {
                output[written++] = stack[--top];
            }
            if (next < MaxCodes)
            {
                prefix[next] = (short)previous;
                suffix[next] = firstChar;
                first[next] = first[previous];
                next++;
                if (next == 1 << codeSize && codeSize < 12)
                {
                    codeSize++;
                }
            }
            previous = code;
        }
        // Skip any remaining sub-blocks of this image.
        if (blockRemaining > 0)
        {
            pos = Math.Min(pos + blockRemaining, data.Length);
        }
        SkipSubBlocks(data, ref pos);
        return written;
    }
}
