using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Gpui.Imaging;

namespace Gpui.Samples.Paint;

/// <summary>
/// Reads images into bitmaps (any format <see cref="ImageDecoder"/> knows: PNG, JPEG, GIF, BMP, WebP) and writes PNG.
/// GPUI decodes but doesn't encode, so this has a small PNG encoder: 8-bit RGBA, zlib-compressed, each row filtered
/// with whichever of the basic filters gives the smallest sum of residuals (the usual heuristic).
/// </summary>
public static class ImageCodec
{
    private static readonly uint[] s_crcTable = BuildCrcTable();

    /// <summary>Decodes an image file's first frame, or returns null when the data isn't a supported image.</summary>
    public static Bitmap? Decode(ReadOnlySpan<byte> data)
    {
        DecodedImage? image;
        try
        {
            image = ImageDecoder.TryDecode(data);
        }
        catch (ImageFormatException)
        {
            return null;
        }
        if (image is null || image.Frames.Count == 0)
        {
            return null;
        }
        ImageFrame frame = image.Frames[0];
        if (frame.Width > Document.MaxSide || frame.Height > Document.MaxSide)
        {
            return null;
        }
        uint[] pixels = new uint[frame.Width * frame.Height];
        frame.Pixels.AsSpan(0, pixels.Length * 4).CopyTo(MemoryMarshal.AsBytes(pixels.AsSpan()));
        return new Bitmap(frame.Width, frame.Height, pixels);
    }

    /// <summary>Encodes <paramref name="bitmap"/> as a PNG with straight (unpremultiplied) alpha.</summary>
    public static byte[] EncodePng(Bitmap bitmap)
    {
        int width = bitmap.Width, height = bitmap.Height;
        int stride = width * 4;
        using MemoryStream output = new();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        header[8] = 8; // bit depth
        header[9] = 6; // RGBA
        header[10] = 0; // deflate
        header[11] = 0; // adaptive filtering
        header[12] = 0; // not interlaced
        WriteChunk(output, "IHDR"u8, header);

        using MemoryStream compressed = new();
        using (ZLibStream zlib = new(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            byte[] previous = new byte[stride];
            byte[] current = new byte[stride];
            byte[] best = new byte[stride + 1];
            byte[] candidate = new byte[stride + 1];
            for (int y = 0; y < height; y++)
            {
                Span<uint> row = bitmap.Row(y);
                for (int x = 0; x < width; x++)
                {
                    PaintColor color = PaintColor.FromPremultiplied(row[x]);
                    int o = x * 4;
                    current[o] = color.R;
                    current[o + 1] = color.G;
                    current[o + 2] = color.B;
                    current[o + 3] = color.A;
                }
                long bestScore = long.MaxValue;
                for (byte filter = 0; filter <= 4; filter++)
                {
                    long score = Filter(filter, current, previous, candidate);
                    if (score < bestScore)
                    {
                        bestScore = score;
                        (best, candidate) = (candidate, best);
                    }
                }
                zlib.Write(best);
                (previous, current) = (current, previous);
            }
        }
        WriteChunk(output, "IDAT"u8, compressed.GetBuffer().AsSpan(0, (int)compressed.Length));
        WriteChunk(output, "IEND"u8, []);
        return output.ToArray();
    }

    /// <summary>Filters a row into <paramref name="output"/> (filter byte first) and returns the sum of its residuals.</summary>
    private static long Filter(byte filter, ReadOnlySpan<byte> row, ReadOnlySpan<byte> above, Span<byte> output)
    {
        output[0] = filter;
        long score = 0;
        for (int i = 0; i < row.Length; i++)
        {
            int left = i >= 4 ? row[i - 4] : 0;
            int up = above[i];
            int upLeft = i >= 4 ? above[i - 4] : 0;
            int predicted = filter switch
            {
                0 => 0,
                1 => left,
                2 => up,
                3 => (left + up) >> 1,
                _ => Paeth(left, up, upLeft),
            };
            byte value = (byte)(row[i] - predicted);
            output[i + 1] = value;
            score += value < 128 ? value : 256 - value;
        }
        return score;
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(word, data.Length);
        output.Write(word);
        output.Write(type);
        output.Write(data);
        uint crc = Crc(Crc(0xFFFFFFFFu, type), data) ^ 0xFFFFFFFFu;
        BinaryPrimitives.WriteUInt32BigEndian(word, crc);
        output.Write(word);
    }

    private static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte b in data)
        {
            crc = s_crcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }
        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        uint[] table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }
            table[n] = c;
        }
        return table;
    }
}
