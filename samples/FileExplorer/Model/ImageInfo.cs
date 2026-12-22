using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Gpui.Samples.FileExplorer.Model;

/// <summary>Reads an image's pixel size from its header (PNG, GIF, BMP, JPEG, SVG) without decoding it.</summary>
public static partial class ImageInfo
{
    private const int HeaderBytes = 64 * 1024;

    /// <summary>Width and height, or null when the file isn't an image this understands.</summary>
    public static (int Width, int Height)? ReadDimensions(string path)
    {
        byte[] buffer = new byte[HeaderBytes];
        int read;
        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        return Parse(buffer.AsSpan(0, read));
    }

    public static (int Width, int Height)? Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 24 && data.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G']))
        {
            return (BinaryPrimitives.ReadInt32BigEndian(data[16..]), BinaryPrimitives.ReadInt32BigEndian(data[20..]));
        }
        if (data.Length >= 10 && (data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8)))
        {
            return (BinaryPrimitives.ReadUInt16LittleEndian(data[6..]), BinaryPrimitives.ReadUInt16LittleEndian(data[8..]));
        }
        if (data.Length >= 26 && data.StartsWith("BM"u8))
        {
            return (BinaryPrimitives.ReadInt32LittleEndian(data[18..]), Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(data[22..])));
        }
        if (data.Length >= 4 && data[0] == 0xFF && data[1] == 0xD8)
        {
            return Jpeg(data);
        }
        return Svg(data);
    }

    /// <summary>Walks JPEG segments to the first start-of-frame marker.</summary>
    private static (int, int)? Jpeg(ReadOnlySpan<byte> data)
    {
        int i = 2;
        while (i + 9 < data.Length)
        {
            if (data[i] != 0xFF)
            {
                i++;
                continue;
            }
            byte marker = data[i + 1];
            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7) or 0xFF)
            {
                i += marker == 0xFF ? 1 : 2;
                continue;
            }
            int length = BinaryPrimitives.ReadUInt16BigEndian(data[(i + 2)..]);
            bool startOfFrame = marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC;
            if (startOfFrame)
            {
                return (BinaryPrimitives.ReadUInt16BigEndian(data[(i + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(data[(i + 5)..]));
            }
            i += 2 + length;
        }
        return null;
    }

    /// <summary>An SVG's width/height attributes, else its viewBox.</summary>
    private static (int, int)? Svg(ReadOnlySpan<byte> data)
    {
        string text = System.Text.Encoding.UTF8.GetString(data[..Math.Min(data.Length, 4096)]);
        Match root = SvgRoot().Match(text);
        if (!root.Success)
        {
            return null;
        }
        string tag = root.Value;
        if (Number(Attribute().Match(tag), "width") is { } w && Number(Attribute().Match(tag), "height") is { } h)
        {
            return (w, h);
        }
        Match viewBox = ViewBox().Match(tag);
        if (viewBox.Success
            && double.TryParse(viewBox.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double vw)
            && double.TryParse(viewBox.Groups[4].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double vh))
        {
            return ((int)Math.Round(vw), (int)Math.Round(vh));
        }
        return null;

        int? Number(Match first, string name)
        {
            for (Match m = first; m.Success; m = m.NextMatch())
            {
                if (m.Groups[1].Value == name && double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                {
                    return (int)Math.Round(value);
                }
            }
            return null;
        }
    }

    [GeneratedRegex(@"<svg\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex SvgRoot();

    [GeneratedRegex(@"\s(width|height)\s*=\s*[""']\s*([0-9.]+)(?:px)?\s*[""']")]
    private static partial Regex Attribute();

    [GeneratedRegex(@"viewBox\s*=\s*[""']\s*([-0-9.]+)[\s,]+([-0-9.]+)[\s,]+([0-9.]+)[\s,]+([0-9.]+)")]
    private static partial Regex ViewBox();
}
