using System.Globalization;

namespace Gpui.Samples.Paint;

/// <summary>A straight (not premultiplied) 8-bit RGBA paint color.</summary>
public readonly record struct PaintColor(byte R, byte G, byte B, byte A = 255)
{
    public static PaintColor Black => new(0, 0, 0);
    public static PaintColor White => new(255, 255, 255);
    public static PaintColor Transparent => new(0, 0, 0, 0);

    /// <summary>A color from <c>0xRRGGBB</c>.</summary>
    public static PaintColor FromRgb(uint rgb) => new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    /// <summary>This color as a premultiplied BGRA pixel (<c>0xAARRGGBB</c> in a little-endian <see cref="uint"/>).</summary>
    public uint Premultiplied => PixelOps.Pack(PixelOps.Mul255(B, A), PixelOps.Mul255(G, A), PixelOps.Mul255(R, A), A);

    /// <summary>The straight color of a premultiplied BGRA pixel.</summary>
    public static PaintColor FromPremultiplied(uint pixel)
    {
        byte a = (byte)(pixel >> 24);
        if (a == 0)
        {
            return Transparent;
        }
        byte Unmul(uint c) => (byte)Math.Min(255, ((c & 0xFF) * 255 + (a / 2u)) / a);
        return new(Unmul(pixel >> 16), Unmul(pixel >> 8), Unmul(pixel), a);
    }

    public bool IsOpaque => A == 255;

    /// <summary>An opaque color from hue (degrees), saturation and value (0–1).</summary>
    public static PaintColor FromHsv(float hue, float saturation, float value)
    {
        hue = ((hue % 360) + 360) % 360;
        saturation = Math.Clamp(saturation, 0, 1);
        value = Math.Clamp(value, 0, 1);
        float c = value * saturation;
        float x = c * (1 - MathF.Abs((hue / 60 % 2) - 1));
        float m = value - c;
        (float r, float g, float b) = (int)(hue / 60) switch
        {
            0 => (c, x, 0f),
            1 => (x, c, 0f),
            2 => (0f, c, x),
            3 => (0f, x, c),
            4 => (x, 0f, c),
            _ => (c, 0f, x),
        };
        static byte Channel(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255), 0, 255);
        return new(Channel(r + m), Channel(g + m), Channel(b + m));
    }

    /// <summary>Hue (degrees), saturation and value (0–1) of the color, ignoring alpha.</summary>
    public (float Hue, float Saturation, float Value) ToHsv()
    {
        float r = R / 255f, g = G / 255f, b = B / 255f;
        float max = MathF.Max(r, MathF.Max(g, b)), min = MathF.Min(r, MathF.Min(g, b));
        float delta = max - min;
        float hue = delta == 0 ? 0
            : max == r ? 60 * ((g - b) / delta % 6)
            : max == g ? 60 * (((b - r) / delta) + 2)
            : 60 * (((r - g) / delta) + 4);
        return ((hue + 360) % 360, max == 0 ? 0 : delta / max, max);
    }

    /// <summary>Parses <c>#RGB</c>, <c>#RRGGBB</c> or <c>#RRGGBBAA</c> (the <c>#</c> is optional).</summary>
    public static bool TryParseHex(string text, out PaintColor color)
    {
        color = default;
        ReadOnlySpan<char> hex = text.AsSpan().Trim().TrimStart('#');
        if (hex.Length == 3)
        {
            Span<char> wide = [hex[0], hex[0], hex[1], hex[1], hex[2], hex[2]];
            return TryParseHex(new string(wide), out color);
        }
        if ((hex.Length != 6 && hex.Length != 8) || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint value))
        {
            return false;
        }
        color = hex.Length == 6
            ? FromRgb(value)
            : new PaintColor((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value);
        return true;
    }

    /// <summary><c>#RRGGBB</c>, with <c>AA</c> appended when the color is translucent.</summary>
    public string Hex => A == 255
        ? string.Create(CultureInfo.InvariantCulture, $"#{R:X2}{G:X2}{B:X2}")
        : string.Create(CultureInfo.InvariantCulture, $"#{R:X2}{G:X2}{B:X2}{A:X2}");

    public Hsla ToHsla() => (Hsla)new Rgba(R / 255f, G / 255f, B / 255f, A / 255f);

    /// <summary>Perceived brightness 0..1, to pick a contrasting outline for a swatch.</summary>
    public float Luminance => ((0.2126f * R) + (0.7152f * G) + (0.0722f * B)) / 255f;

    public override string ToString() => Hex;
}
