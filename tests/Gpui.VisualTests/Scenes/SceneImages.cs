using Gpui.Imaging;

namespace Gpui.VisualTests;

/// <summary>Images scenes draw, generated or decoded from bytes so they load without waiting (port of <c>scenes/images.rs</c>).</summary>
public static class SceneImages
{
    /// <summary>A monochrome icon drawn with strokes.</summary>
    public static byte[] ArrowSvg { get; } = File.ReadAllBytes(SceneRenderer.AssetPath("arrow_circle.svg"));

    /// <summary>A multi-colored SVG.</summary>
    public static byte[] ColorSvg { get; } = File.ReadAllBytes(SceneRenderer.AssetPath("color.svg"));

    /// <summary>SVG text in the bundled fonts (the port's SVG renderer doesn't draw <c>&lt;text&gt;</c> yet).</summary>
    public static byte[] TextSvg { get; } = """
        <svg xmlns="http://www.w3.org/2000/svg" width="344" height="40"
            font-family="IBM Plex Sans, Lilex" font-size="16" text-anchor="middle">
            <text x="40" y="13">WiMi 012</text>
            <text x="128" y="13" font-weight="600">WiMi 012</text>
            <text x="216" y="13" font-style="italic">WiMi 012</text>
            <text x="304" y="13" font-family="Lilex">WiMi 012</text>
            <text x="40" y="34" font-size="12">Wi<tspan font-family="Lilex" font-weight="700">012</tspan>Wi</text>
            <text x="128" y="34" font-size="20">Wi<tspan font-family="Lilex" font-weight="700">012</tspan>Wi</text>
            <text x="216" y="33">Å│Å</text>
            <text x="304" y="33">Å<tspan font-family="Lilex">│</tspan>Å</text>
        </svg>
        """u8.ToArray();

    /// <summary>An arrow pointing right, which looks different at every angle it is turned to.</summary>
    public static byte[] PointerSvg { get; } = "<svg width=\"16\" height=\"16\" viewBox=\"0 0 16 16\" xmlns=\"http://www.w3.org/2000/svg\"><path d=\"M2 6.5H9V3L14 8L9 13V9.5H2Z\" fill=\"black\"/></svg>"u8.ToArray();

    /// <summary>An image from straight-alpha RGBA pixels produced by <paramref name="pixel"/>.</summary>
    private static RenderImage FromFn(int width, int height, Func<int, int, (byte R, byte G, byte B, byte A)> pixel)
    {
        byte[] bgra = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                (byte r, byte g, byte b, byte a) = pixel(x, y);
                int i = ((y * width) + x) * 4;
                bgra[i] = PixelOps.Div255(b * a);
                bgra[i + 1] = PixelOps.Div255(g * a);
                bgra[i + 2] = PixelOps.Div255(r * a);
                bgra[i + 3] = a;
            }
        }
        return RenderImage.FromBgra(width, height, bgra);
    }

    /// <summary>Eight vertical bars of saturated colors, 8 by 8 pixels; the bottom row is half transparent.</summary>
    public static RenderImage ColorBars() => FromFn(8, 8, (x, y) =>
    {
        (byte r, byte g, byte b)[] bars = [(255, 255, 255), (255, 255, 0), (0, 255, 255), (0, 255, 0), (255, 0, 255), (255, 0, 0), (0, 0, 255), (0, 0, 0)];
        (byte r, byte g, byte b) = bars[x];
        return (r, g, b, y == 7 ? (byte)128 : (byte)255);
    });

    /// <summary>Concentric rings that get finer toward the edge, 256 px square: aliasing shows as false rings.</summary>
    public static RenderImage ZonePlate() => FromFn(256, 256, (x, y) =>
    {
        float dx = x - 127.5f, dy = y - 127.5f;
        float phase = ((dx * dx) + (dy * dy)) * MathF.PI / 512f;
        byte value = (byte)MathF.Round(127.5f + (127.5f * MathF.Cos(phase)));
        return (value, value, value, 255);
    });

    /// <summary>Every hue from left to right, light at the top and dark at the bottom, 64 px square.</summary>
    public static RenderImage HueField() => FromFn(64, 64, (x, y) =>
    {
        Rgba color = Hsla(x / 64f, 0.9f, 0.85f - (0.7f * y / 63f), 1).ToRgba();
        static byte Channel(float value) => (byte)MathF.Round(value * 255);
        return (Channel(color.R), Channel(color.G), Channel(color.B), 255);
    });

    /// <summary>A 64×48 target with distinct corners for cropping and a circle for spotting distortion.</summary>
    public static RenderImage FitTarget() => FromFn(64, 48, (x, y) =>
    {
        float dx = x - 31.5f, dy = y - 23.5f;
        if ((dx * dx) + (dy * dy) < 16 * 16)
        {
            return (255, 255, 255, 255);
        }
        return (x < 32, y < 24) switch
        {
            (true, true) => (225, 60, 65, 255),
            (false, true) => (245, 180, 30, 255),
            (true, false) => (40, 100, 220, 255),
            (false, false) => (20, 160, 105, 255),
        };
    });

    /// <summary>The GPUI example app icon, a photo-like image with transparency.</summary>
    public static RenderImage AppIcon()
    {
        ImageFrame frame = ImageDecoder.Decode(File.ReadAllBytes(SceneRenderer.AssetPath("app-icon.png"))).Frames[0];
        return RenderImage.FromBgra(frame.Width, frame.Height, frame.Pixels);
    }
}
