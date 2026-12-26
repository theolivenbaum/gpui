using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Gpui.Imaging;

/// <summary>
/// PNG decoder: every color type and bit depth, Adam7 interlacing, PLTE/tRNS transparency.
/// 16-bit samples are rounded to 8 bits as the <c>image</c> crate's <c>into_rgba8</c> does
/// (<c>round(c · 255 / 65535)</c>). Ancillary chunks other than tRNS (and APNG's) are ignored,
/// gamma and ICC profiles included, as GPUI's decoding through <c>image</c> ignores them.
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

    /// <summary>An APNG frame control (<c>fcTL</c>).</summary>
    private readonly record struct FrameControl(int Width, int Height, int X, int Y, ushort DelayNum, ushort DelayDen, byte Dispose, byte Blend);

    /// <summary>Compressed image data with the frame control that precedes it.</summary>
    private sealed class FrameData(FrameControl? control)
    {
        public FrameControl? Control { get; } = control;

        public ArrayBufferWriter<byte> Data { get; } = new();
    }

    /// <summary>The chunks of a PNG as the png crate (0.18) reads them.</summary>
    private sealed class PngFile
    {
        public Header Header;
        public byte[]? Palette; // RGBA entries
        public int PaletteCount;
        public byte[] Trns = [];
        public (uint Frames, uint Plays)? AnimationControl;
        public FrameData? DefaultImage;
        public List<FrameData> Frames { get; } = [];

        /// <summary>The error that stopped reading after the default image, if any.</summary>
        public ImageFormatException? Error;
    }

    private static uint s_crcReady;
    private static readonly uint[] s_crcTable = new uint[256];

    private static uint Crc32(ReadOnlySpan<byte> type, ReadOnlySpan<byte> body)
    {
        if (Volatile.Read(ref s_crcReady) == 0)
        {
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++)
                {
                    c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                }
                s_crcTable[n] = c;
            }
            Volatile.Write(ref s_crcReady, 1);
        }
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in type)
        {
            crc = s_crcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }
        foreach (byte b in body)
        {
            crc = s_crcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }
        return crc ^ 0xFFFFFFFFu;
    }

    /// <summary>
    /// Reads the chunks as the png crate does: CRCs checked (a bad critical chunk is an error, a bad
    /// ancillary one is skipped), data chunk sequences, and APNG's <c>acTL</c>/<c>fcTL</c>/<c>fdAT</c>
    /// with their sequence numbers and bounds. With <paramref name="all"/> false, reading stops after
    /// the default image, as a still-image decode does; otherwise errors after it are kept in
    /// <see cref="PngFile.Error"/>.
    /// </summary>
    private static PngFile Parse(ReadOnlySpan<byte> data, ImageDecodeLimits limits, bool all)
    {
        if (!data.StartsWith(Signature))
        {
            throw new ImageFormatException("Not a PNG file.");
        }
        var file = new PngFile();
        bool haveHeader = false, haveIdat = false, readyForIdat = true, readyForFdat = false;
        uint? sequence = null;
        FrameControl? frameControl = null;
        string previousType = "";
        int pos = 8;
        while (true)
        {
            if (pos + 8 > data.Length)
            {
                if (file.DefaultImage is null)
                {
                    throw new ImageFormatException("PNG has no image data.");
                }
                break; // Tolerate a missing IEND once the data is complete.
            }
            uint length = BinaryPrimitives.ReadUInt32BigEndian(data[pos..]);
            ReadOnlySpan<byte> type = data.Slice(pos + 4, 4);
            string name = System.Text.Encoding.ASCII.GetString(type);
            if (length > int.MaxValue || pos + 12L + length > data.Length)
            {
                throw new ImageFormatException("Truncated PNG chunk.");
            }
            ReadOnlySpan<byte> body = data.Slice(pos + 8, (int)length);
            uint crc = BinaryPrimitives.ReadUInt32BigEndian(data[(pos + 8 + (int)length)..]);
            pos += 12 + (int)length;
            bool critical = (type[0] & 0x20) == 0;
            // A data chunk sequence ends with the first chunk of another type.
            if (previousType is "IDAT" or "fdAT" && name != previousType)
            {
                readyForIdat = false;
                readyForFdat = false;
                if (!all && previousType == "IDAT")
                {
                    break; // A still image is read up to the end of its data.
                }
            }
            previousType = name;
            if (Crc32(type, body) != crc)
            {
                if (critical)
                {
                    throw new ImageFormatException($"CRC mismatch in PNG chunk '{name}'.");
                }
                if (name != "fdAT")
                {
                    continue; // A corrupt ancillary chunk is skipped.
                }
            }
            try
            {
                if (name == "IHDR")
                {
                    if (haveHeader)
                    {
                        throw new ImageFormatException("Duplicate IHDR.");
                    }
                    file.Header = ParseHeader(body, limits);
                    haveHeader = true;
                    continue;
                }
                if (!haveHeader)
                {
                    throw new ImageFormatException("PNG chunk before IHDR.");
                }
                switch (name)
                {
                    case "PLTE":
                        if (file.Palette is not null || body.Length % 3 != 0 || body.Length / 3 > 256 || body.Length == 0)
                        {
                            throw new ImageFormatException("Invalid PNG palette.");
                        }
                        file.PaletteCount = body.Length / 3;
                        file.Palette = new byte[256 * 4];
                        for (int i = 0; i < file.PaletteCount; i++)
                        {
                            file.Palette[(i * 4) + 0] = body[(i * 3) + 0];
                            file.Palette[(i * 4) + 1] = body[(i * 3) + 1];
                            file.Palette[(i * 4) + 2] = body[(i * 3) + 2];
                            file.Palette[(i * 4) + 3] = 255;
                        }
                        break;
                    case "tRNS":
                        if (!haveIdat)
                        {
                            file.Trns = body.ToArray();
                        }
                        break;
                    case "IDAT":
                        if (!readyForIdat)
                        {
                            throw new ImageFormatException("A PNG IDAT sequence restarts.");
                        }
                        haveIdat = true;
                        file.DefaultImage ??= new FrameData(frameControl);
                        file.DefaultImage.Data.Write(body);
                        break;
                    case "acTL":
                        // Malformed or misplaced acTL chunks are ignored (benign ancillary errors).
                        if (!haveIdat && file.AnimationControl is null && body.Length == 8)
                        {
                            uint frames = BinaryPrimitives.ReadUInt32BigEndian(body), plays = BinaryPrimitives.ReadUInt32BigEndian(body[4..]);
                            if (frames != 0 && frames <= 0x7FFFFFFF && plays <= 0x7FFFFFFF)
                            {
                                file.AnimationControl = (frames, plays);
                            }
                        }
                        break;
                    case "fcTL":
                    {
                        if (body.Length != 26)
                        {
                            throw new ImageFormatException("Invalid fcTL length.");
                        }
                        uint number = BinaryPrimitives.ReadUInt32BigEndian(body);
                        if (number != (sequence is { } s ? s + 1 : 0))
                        {
                            throw new ImageFormatException("APNG chunks are out of order.");
                        }
                        sequence = number;
                        readyForFdat = haveIdat;
                        uint w = BinaryPrimitives.ReadUInt32BigEndian(body[4..]), h = BinaryPrimitives.ReadUInt32BigEndian(body[8..]);
                        uint x = BinaryPrimitives.ReadUInt32BigEndian(body[12..]), y = BinaryPrimitives.ReadUInt32BigEndian(body[16..]);
                        byte dispose = body[24], blend = body[25];
                        if (dispose > 2 || blend > 1)
                        {
                            throw new ImageFormatException("Invalid APNG dispose or blend operation.");
                        }
                        uint iw = (uint)file.Header.Width, ih = (uint)file.Header.Height;
                        if (w == 0 || h == 0 || x > iw || w > iw - x || y > ih || h > ih - y)
                        {
                            throw new ImageFormatException("APNG frame outside the image.");
                        }
                        // The default image's frame control must cover the whole image.
                        if (!haveIdat && (x != 0 || y != 0 || w != iw || h != ih))
                        {
                            throw new ImageFormatException("APNG default image frame doesn't cover the image.");
                        }
                        var control = new FrameControl((int)w, (int)h, (int)x, (int)y,
                            BinaryPrimitives.ReadUInt16BigEndian(body[20..]), BinaryPrimitives.ReadUInt16BigEndian(body[22..]), dispose, blend);
                        frameControl = control;
                        if (haveIdat)
                        {
                            file.Frames.Add(new FrameData(control));
                        }
                        break;
                    }
                    case "fdAT":
                    {
                        if (!readyForFdat)
                        {
                            throw new ImageFormatException("An fdAT sequence without fcTL.");
                        }
                        if (body.Length < 4)
                        {
                            throw new ImageFormatException("fdAT chunk shorter than four bytes.");
                        }
                        uint number = BinaryPrimitives.ReadUInt32BigEndian(body);
                        if (sequence is not { } s || number != s + 1)
                        {
                            throw new ImageFormatException("APNG chunks are out of order.");
                        }
                        sequence = number;
                        file.Frames[^1].Data.Write(body[4..]);
                        break;
                    }
                    case "IEND":
                        if (file.DefaultImage is null)
                        {
                            throw new ImageFormatException("PNG has no image data.");
                        }
                        return file;
                    default:
                        if (critical)
                        {
                            throw new ImageFormatException($"Unknown critical PNG chunk '{name}'.");
                        }
                        break;
                }
            }
            catch (ImageFormatException e) when (all && file.DefaultImage is not null && !readyForIdat)
            {
                file.Error = e; // Past the default image: the frames read so far stay valid.
                return file;
            }
        }
        return file;
    }

    /// <summary>Decodes the image (for an APNG, its default image, as GPUI's still-image decoding does).</summary>
    public static ImageFrame Decode(ReadOnlySpan<byte> data, ImageDecodeLimits limits)
    {
        PngFile file = Parse(data, limits, all: false);
        Header h = file.Header;
        byte[] pixels = DecodeImage(file, h, file.DefaultImage!, straight: false);
        return new ImageFrame(h.Width, h.Height, pixels, TimeSpan.Zero);
    }

    /// <summary>
    /// The frames of an APNG as the <c>image</c> crate's <c>ApngDecoder</c> composes them: each frame is
    /// the canvas after blending (source or over, in straight RGBA8) and disposing (none, background,
    /// previous) the frame regions, with its delay; a default image outside the animation is skipped.
    /// A PNG without <c>acTL</c> has no frames. Frames decode until the first error (16-bit images are
    /// an error, as in <c>image</c>); the loop count is 0 (forever) or <c>num_plays</c>.
    /// </summary>
    public static DecodedImage DecodeAnimation(ReadOnlySpan<byte> data, ImageDecodeLimits limits)
    {
        PngFile file = Parse(data, limits, all: true);
        Header h = file.Header;
        var frames = new List<ImageFrame>();
        if (file.AnimationControl is not { } actl)
        {
            return new DecodedImage(ImageFormat.Png, frames);
        }
        // The frames of the animation: the default image when an fcTL precedes it, then the fdAT frames.
        var sources = new List<FrameData>();
        if (file.DefaultImage!.Control is not null)
        {
            sources.Add(file.DefaultImage);
        }
        sources.AddRange(file.Frames);
        int canvasBytes = h.Width * h.Height * 4;
        byte[] current = new byte[canvasBytes], previous = new byte[canvasBytes];
        byte dispose = 1; // background
        (int X, int Y, int W, int H)? disposeRegion = null;
        long total = 0;
        ImageFormatException? error = file.Error;
        for (int index = 0; index < actl.Frames; index++)
        {
            if (h.BitDepth == 16)
            {
                error ??= new ImageFormatException("16-bit APNG frames are not supported.");
                break;
            }
            if (index >= sources.Count)
            {
                error ??= new ImageFormatException("APNG image data is missing.");
                break;
            }
            switch (dispose)
            {
                case 0:
                    current.CopyTo(previous, 0);
                    break;
                case 1:
                    current.CopyTo(previous, 0);
                    if (disposeRegion is { } r)
                    {
                        for (int y = r.Y; y < r.Y + r.H; y++)
                        {
                            Array.Clear(current, ((y * h.Width) + r.X) * 4, r.W * 4);
                        }
                    }
                    else
                    {
                        Array.Clear(current); // The first frame is always a background frame.
                    }
                    break;
                case 2:
                {
                    (int x0, int y0, int w0, int h0) = disposeRegion!.Value;
                    for (int y = y0; y < y0 + h0; y++)
                    {
                        Array.Copy(previous, ((y * h.Width) + x0) * 4, current, ((y * h.Width) + x0) * 4, w0 * 4);
                    }
                    break;
                }
                default:
                    break;
            }
            FrameData source = sources[index];
            FrameControl fc = source.Control!.Value;
            byte[] rgba;
            try
            {
                rgba = DecodeImage(file, h with { Width = fc.Width, Height = fc.Height }, source, straight: true);
            }
            catch (ImageFormatException e)
            {
                error ??= e;
                break;
            }
            dispose = fc.Dispose;
            disposeRegion = (fc.X, fc.Y, fc.Width, fc.Height);
            for (int y = 0; y < fc.Height; y++)
            {
                for (int x = 0; x < fc.Width; x++)
                {
                    int s = ((y * fc.Width) + x) * 4, d = (((fc.Y + y) * h.Width) + fc.X + x) * 4;
                    if (fc.Blend == 0)
                    {
                        current[d] = rgba[s];
                        current[d + 1] = rgba[s + 1];
                        current[d + 2] = rgba[s + 2];
                        current[d + 3] = rgba[s + 3];
                    }
                    else
                    {
                        BlendOver(current.AsSpan(d, 4), rgba.AsSpan(s, 4));
                    }
                }
            }
            total += canvasBytes;
            if (total > limits.MaxFrameBytes)
            {
                throw new ImageFormatException("APNG frames exceed the decode limit.");
            }
            byte[] bgra = new byte[canvasBytes];
            PixelOps.RgbaToBgraPremultiplied(current, bgra);
            // Delays are a fraction of seconds; a zero denominator means 100.
            uint numerator = fc.DelayNum * 1000u, denominator = fc.DelayDen == 0 ? 100u : fc.DelayDen;
            long ticks = (numerator / denominator * TimeSpan.TicksPerMillisecond) + ((long)(numerator % denominator) * 1_000_000 / denominator / 100);
            frames.Add(new ImageFrame(h.Width, h.Height, bgra, TimeSpan.FromTicks(ticks)));
        }
        if (frames.Count == 0 && error is not null)
        {
            throw error;
        }
        return new DecodedImage(ImageFormat.Png, frames, (int)actl.Plays);
    }

    /// <summary><c>image</c>'s straight-alpha <c>Rgba::blend</c> in f32, truncating.</summary>
    private static void BlendOver(Span<byte> bg, ReadOnlySpan<byte> fg)
    {
        if (fg[3] == 0)
        {
            return;
        }
        if (fg[3] == 255)
        {
            fg.CopyTo(bg);
            return;
        }
        const float Max = 255f;
        float bgR = bg[0] / Max, bgG = bg[1] / Max, bgB = bg[2] / Max, bgA = bg[3] / Max;
        float fgR = fg[0] / Max, fgG = fg[1] / Max, fgB = fg[2] / Max, fgA = fg[3] / Max;
        float alpha = bgA + fgA - (bgA * fgA);
        if (alpha == 0)
        {
            return;
        }
        float r = ((fgR * fgA) + ((bgR * bgA) * (1 - fgA))) / alpha;
        float g = ((fgG * fgA) + ((bgG * bgA) * (1 - fgA))) / alpha;
        float b = ((fgB * fgA) + ((bgB * bgA) * (1 - fgA))) / alpha;
        static byte Cast(float v) => (byte)Math.Clamp(v, 0, 255); // NumCast: truncation
        bg[0] = Cast(Max * r);
        bg[1] = Cast(Max * g);
        bg[2] = Cast(Max * b);
        bg[3] = Cast(Max * alpha);
    }

    /// <summary>Inflates and unfilters one image (the default image or an APNG subframe of <paramref name="h"/>'s size).</summary>
    private static byte[] DecodeImage(PngFile file, Header h, FrameData frame, bool straight)
    {
        byte[]? palette = file.Palette;
        ReadOnlySpan<byte> trns = file.Trns;
        if (h.ColorType == ColorType.Palette)
        {
            if (palette is null)
            {
                throw new ImageFormatException("Palette PNG without PLTE.");
            }
            palette = (byte[])palette.Clone();
            for (int i = 0; i < Math.Min(trns.Length, file.PaletteCount); i++)
            {
                palette[(i * 4) + 3] = trns[i];
            }
        }
        if (frame.Data.WrittenCount == 0)
        {
            throw new ImageFormatException("PNG has no image data.");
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
            Inflate(frame.Data.WrittenMemory, raw.AsSpan(0, (int)expected));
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
                    DecodePass(h, raw.AsSpan(offset, size), pw, ph, palette, trns, output, x0, y0, dx, dy, straight);
                    offset += size;
                }
            }
            else
            {
                DecodePass(h, raw.AsSpan(0, (int)expected), h.Width, h.Height, palette, trns, output, 0, 0, 1, 1, straight);
            }
            return pixels;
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
        Span<uint> output, int x0, int y0, int dx, int dy, bool straight)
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
                if (straight)
                {
                    ConvertRowStraight(h, row, width, palette, trns, output, ((y0 + (y * dy)) * h.Width) + x0, dx);
                }
                else
                {
                    ConvertRow(h, row, width, palette, trns, output, ((y0 + (y * dy)) * h.Width) + x0, dx);
                }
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
        16 => To8(Sample16(row, index)),
        _ => (row[(index * depth) >> 3] >> (8 - depth - ((index * depth) & 7))) & ((1 << depth) - 1),
    };

    private static int Sample16(ReadOnlySpan<byte> row, int index) => (row[index * 2] << 8) | row[(index * 2) + 1];

    /// <summary>image's <c>FromPrimitive&lt;u16&gt; for u8</c>: <c>round(c · 255 / 65535)</c>.</summary>
    internal static int To8(int c16) => (c16 + 128) / 257;

    /// <summary>One row as straight RGBA8 (the png crate's EXPAND output, then <c>into_rgba8</c>), for APNG composition.</summary>
    private static void ConvertRowStraight(
        in Header h, ReadOnlySpan<byte> row, int width, byte[]? palette, ReadOnlySpan<byte> trns,
        Span<uint> output, int outStart, int dx)
    {
        int depth = h.BitDepth;
        static uint Pack(int r, int g, int b, int a) => (uint)r | ((uint)g << 8) | ((uint)b << 16) | ((uint)a << 24);
        for (int x = 0; x < width; x++)
        {
            uint pixel;
            switch (h.ColorType)
            {
                case ColorType.Gray:
                {
                    int raw = depth == 16 ? Sample16(row, x) : Sample(row, x, depth);
                    int key = trns.Length >= 2 ? (trns[0] << 8) | trns[1] : -1;
                    int g = depth == 16 ? To8(raw) : raw * 255 / ((1 << depth) - 1);
                    pixel = Pack(g, g, g, raw == key ? 0 : 255);
                    break;
                }
                case ColorType.Rgb:
                {
                    int r = Sample(row, x * 3, depth), g = Sample(row, (x * 3) + 1, depth), b = Sample(row, (x * 3) + 2, depth);
                    bool transparent = trns.Length >= 6 && (depth == 16
                        ? Sample16(row, x * 3) == ((trns[0] << 8) | trns[1]) && Sample16(row, (x * 3) + 1) == ((trns[2] << 8) | trns[3]) && Sample16(row, (x * 3) + 2) == ((trns[4] << 8) | trns[5])
                        : r == ((trns[0] << 8) | trns[1]) && g == ((trns[2] << 8) | trns[3]) && b == ((trns[4] << 8) | trns[5]));
                    pixel = Pack(r, g, b, transparent ? 0 : 255);
                    break;
                }
                case ColorType.Palette:
                {
                    int o = Sample(row, x, depth) * 4;
                    pixel = Pack(palette![o], palette[o + 1], palette[o + 2], palette[o + 3]);
                    break;
                }
                case ColorType.GrayAlpha:
                {
                    int g = Sample(row, x * 2, depth);
                    pixel = Pack(g, g, g, Sample(row, (x * 2) + 1, depth));
                    break;
                }
                case ColorType.Rgba:
                    pixel = Pack(Sample(row, x * 4, depth), Sample(row, (x * 4) + 1, depth), Sample(row, (x * 4) + 2, depth), Sample(row, (x * 4) + 3, depth));
                    break;
                default:
                    throw new ImageFormatException("Invalid PNG color type.");
            }
            output[outStart + (x * dx)] = pixel;
        }
    }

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
                    int g = depth == 16 ? To8(raw) : raw * 255 / max;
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
                        (r, g, b) = (To8(r16), To8(g16), To8(b16));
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
