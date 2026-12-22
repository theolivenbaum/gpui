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

    /// <summary><c>#RRGGBB</c>, with <c>AA</c> appended when the color is translucent.</summary>
    public string Hex => A == 255
        ? string.Create(CultureInfo.InvariantCulture, $"#{R:X2}{G:X2}{B:X2}")
        : string.Create(CultureInfo.InvariantCulture, $"#{R:X2}{G:X2}{B:X2}{A:X2}");

    public Hsla ToHsla() => (Hsla)new Rgba(R / 255f, G / 255f, B / 255f, A / 255f);

    /// <summary>Perceived brightness 0..1, to pick a contrasting outline for a swatch.</summary>
    public float Luminance => ((0.2126f * R) + (0.7152f * G) + (0.0722f * B)) / 255f;

    public override string ToString() => Hex;
}
