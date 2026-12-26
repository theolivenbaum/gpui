using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection;
using Gpui.Imaging;

namespace Gpui.VisualTests;

/// <summary>How two images differ, per channel.</summary>
public readonly record struct ImageDiff(int Pixels, int Differing, int MaxChannelDelta, bool SizeMismatch)
{
    public double DifferingFraction => Pixels == 0 ? 0 : (double)Differing / Pixels;

    public override string ToString() => SizeMismatch
        ? "the images have different sizes"
        : $"{Differing}/{Pixels} pixels ({DifferingFraction:P3}) differ by more than the tolerance; max channel delta {MaxChannelDelta}";
}

/// <summary>
/// The committed reference PNGs under <c>tests/Gpui.VisualTests/References</c>, and the comparisons
/// against them. Set <c>GPUI_UPDATE_VISUAL_REFERENCES=1</c> to (re)write the references from the
/// software renderer instead of comparing; failures write the actual image and a difference image
/// under <c>bin/.../visual-failures</c> (or <c>GPUI_VISUAL_OUTPUT</c>).
/// </summary>
public static class ReferenceImages
{
    /// <summary>The largest per-channel difference that still counts as a match (Rust's daily comparison uses 2).</summary>
    public const int Tolerance = 2;

    public static bool Updating => Environment.GetEnvironmentVariable("GPUI_UPDATE_VISUAL_REFERENCES") is "1" or "true";

    public static string Directory { get; } = Path.Combine(
        typeof(ReferenceImages).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "ProjectDirectory").Value!,
        "References");

    public static string OutputDirectory { get; } = Environment.GetEnvironmentVariable("GPUI_VISUAL_OUTPUT") is { Length: > 0 } dir
        ? dir
        : Path.Combine(System.AppContext.BaseDirectory, "visual-failures");

    public static string PathFor(string stem) => Path.Combine(Directory, stem + ".png");

    public static Framebuffer? Load(string stem)
    {
        string path = PathFor(stem);
        if (!File.Exists(path))
        {
            return null;
        }
        DecodedImage decoded = ImageDecoder.Decode(File.ReadAllBytes(path));
        ImageFrame frame = decoded.Frames[0];
        var framebuffer = new Framebuffer();
        framebuffer.Resize(frame.Width, frame.Height);
        frame.Pixels.AsSpan().CopyTo(framebuffer.Bytes);
        return framebuffer;
    }

    public static ImageDiff Compare(Framebuffer expected, Framebuffer actual, int tolerance, Framebuffer? difference = null)
    {
        if (expected.Width != actual.Width || expected.Height != actual.Height)
        {
            return new ImageDiff(Math.Max(expected.Pixels.Length, actual.Pixels.Length), 0, 255, true);
        }
        difference?.Resize(actual.Width, actual.Height);
        ReadOnlySpan<uint> a = expected.Pixels, b = actual.Pixels;
        int differing = 0, max = 0;
        for (int i = 0; i < a.Length; i++)
        {
            int worst = 0;
            for (int shift = 0; shift < 32; shift += 8)
            {
                worst = Math.Max(worst, Math.Abs((int)((a[i] >> shift) & 0xFF) - (int)((b[i] >> shift) & 0xFF)));
            }
            max = Math.Max(max, worst);
            bool differs = worst > tolerance;
            if (differs)
            {
                differing++;
            }
            if (difference is not null)
            {
                // Differences in red over a faded copy of the expected image.
                uint gray = (((a[i] >> 16) & 0xFF) + ((a[i] >> 8) & 0xFF) + (a[i] & 0xFF)) / 3;
                uint faded = 192 + (gray / 4);
                difference.Pixels[i] = differs ? 0xFFFF0000 : 0xFF000000 | (faded << 16) | (faded << 8) | faded;
            }
        }
        return new ImageDiff(a.Length, differing, max, false);
    }

    /// <summary>Writes the actual image and, when the sizes match, a difference image, for a failed comparison.</summary>
    public static string SaveFailure(string name, Framebuffer actual, Framebuffer? expected)
    {
        System.IO.Directory.CreateDirectory(OutputDirectory);
        string actualPath = Path.Combine(OutputDirectory, name + ".actual.png");
        Write(actualPath, actual);
        if (expected is not null && expected.Width == actual.Width && expected.Height == actual.Height)
        {
            var difference = new Framebuffer();
            Compare(expected, actual, Tolerance, difference);
            Write(Path.Combine(OutputDirectory, name + ".diff.png"), difference);
        }
        return actualPath;
    }

    /// <summary>
    /// Writes an opaque image as a compact RGB PNG: adaptive per-row filters (the one with the
    /// smallest sum of absolute values) and the smallest deflate setting, so references stay small.
    /// </summary>
    public static void Write(string path, Framebuffer framebuffer)
    {
        int width = framebuffer.Width, height = framebuffer.Height, stride = width * 3;
        byte[] previous = new byte[stride], current = new byte[stride];
        byte[][] filtered = [new byte[stride], new byte[stride], new byte[stride], new byte[stride], new byte[stride]];
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            for (int y = 0; y < height; y++)
            {
                ReadOnlySpan<uint> row = framebuffer.Row(y);
                for (int x = 0; x < width; x++)
                {
                    uint p = row[x];
                    current[x * 3] = (byte)(p >> 16);
                    current[(x * 3) + 1] = (byte)(p >> 8);
                    current[(x * 3) + 2] = (byte)p;
                }
                int best = 0;
                long bestScore = long.MaxValue;
                for (int filter = 0; filter < 5; filter++)
                {
                    long score = 0;
                    for (int i = 0; i < stride; i++)
                    {
                        int left = i >= 3 ? current[i - 3] : 0, up = previous[i], upLeft = i >= 3 ? previous[i - 3] : 0;
                        int predictor = filter switch
                        {
                            0 => 0,
                            1 => left,
                            2 => up,
                            3 => (left + up) / 2,
                            _ => Paeth(left, up, upLeft),
                        };
                        byte value = (byte)(current[i] - predictor);
                        filtered[filter][i] = value;
                        score += value < 128 ? value : 256 - value;
                    }
                    if (score < bestScore)
                    {
                        bestScore = score;
                        best = filter;
                    }
                }
                zlib.WriteByte((byte)best);
                zlib.Write(filtered[best]);
                (previous, current) = (current, previous);
            }
        }
        using FileStream output = File.Create(path);
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        header[8] = 8; // bit depth
        header[9] = 2; // RGB
        WriteChunk(output, "IHDR"u8, header);
        WriteChunk(output, "IDAT"u8, compressed.GetBuffer().AsSpan(0, (int)compressed.Length));
        WriteChunk(output, "IEND"u8, []);
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        output.Write(length);
        output.Write(type);
        output.Write(data);
        uint crc = Crc32.Update(Crc32.Update(0xFFFFFFFF, type), data) ^ 0xFFFFFFFF;
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        output.Write(crcBytes);
    }
}

/// <summary>CRC-32 (IEEE), as PNG chunks require.</summary>
internal static class Crc32
{
    private static readonly uint[] s_table = BuildTable();

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            }
            table[n] = c;
        }
        return table;
    }

    public static uint Update(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte b in data)
        {
            crc = s_table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }
        return crc;
    }
}
