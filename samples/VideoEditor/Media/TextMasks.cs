namespace Gpui.Samples.VideoEditor.Media;

/// <summary>
/// Title text rasterized by GPUI's own text system (HarfBuzz shaping and glyph rasterization, the Inter font the app
/// embeds) into coverage masks the compositor draws. Foreground only (the text system is the app's); export asks for
/// its masks up front and hands them to its background worker.
/// </summary>
public sealed class TextMasks(TextSystem textSystem)
{
    private readonly Dictionary<(string Text, int Size), AlphaMask?> _cache = [];

    public const int MaxEntries = 96;

    public TextSystem TextSystem => textSystem;

    /// <summary>Mask sizes are whole pixels, 4..512.</summary>
    public static int Quantize(float pixelSize) => Math.Clamp((int)MathF.Round(pixelSize), 4, 512);

    public static Font TitleFont => new(Theme.FontFamily, FontFeatures.Default, FontWeight.Bold, FontStyle.Normal);

    public AlphaMask? Get(string text, float pixelSize)
    {
        int size = Quantize(pixelSize);
        if (_cache.TryGetValue((text, size), out AlphaMask? mask))
        {
            return mask;
        }
        if (_cache.Count >= MaxEntries)
        {
            _cache.Clear();
        }
        mask = Rasterize(textSystem, text, size);
        _cache[(text, size)] = mask;
        return mask;
    }

    /// <summary>Shapes <paramref name="text"/> on one line at <paramref name="size"/> pixels and rasterizes its glyphs.</summary>
    public static AlphaMask? Rasterize(TextSystem textSystem, string text, int size)
    {
        if (text.Length == 0)
        {
            return null;
        }
        FontId font = textSystem.ResolveFont(TitleFont);
        Pixels fontSize = Px(size);
        LineLayout layout = textSystem.Platform.LayoutLine(text, fontSize, [new FontRun(text.Length, font)]);
        int ascent = (int)MathF.Ceiling(layout.Ascent.Value), descent = (int)MathF.Ceiling(MathF.Abs(layout.Descent.Value));
        int pad = Math.Max(2, size / 8);
        int width = (int)MathF.Ceiling(layout.Width.Value) + (2 * pad);
        int height = ascent + descent + (2 * pad);
        if (width <= 0 || height <= 0)
        {
            return null;
        }
        byte[] coverage = new byte[width * height];
        int baseline = pad + ascent;
        foreach (ShapedRun run in layout.Runs)
        {
            foreach (ShapedGlyph glyph in run.Glyphs)
            {
                var param = new RenderGlyphParams(run.FontId, glyph.Id, fontSize, 0, 0, 1f, IsEmoji: false);
                Bounds<DevicePixels> bounds = textSystem.GlyphRasterBounds(param);
                if (bounds.Size.Width.Value <= 0 || bounds.Size.Height.Value <= 0 || glyph.IsEmoji)
                {
                    continue;
                }
                if (textSystem.Platform.RasterizeGlyph(param, bounds) is not { } tile || tile.Bytes.Length < tile.Size.Width.Value * tile.Size.Height.Value)
                {
                    continue;
                }
                int gx = pad + (int)MathF.Round(glyph.Position.X.Value) + bounds.Origin.X.Value;
                int gy = baseline + (int)MathF.Round(glyph.Position.Y.Value) + bounds.Origin.Y.Value;
                int tw = tile.Size.Width.Value, th = tile.Size.Height.Value;
                for (int y = 0; y < th; y++)
                {
                    int dy = gy + y;
                    if ((uint)dy >= (uint)height)
                    {
                        continue;
                    }
                    for (int x = 0; x < tw; x++)
                    {
                        int dx = gx + x;
                        if ((uint)dx < (uint)width)
                        {
                            ref byte dst = ref coverage[(dy * width) + dx];
                            dst = (byte)Math.Min(255, dst + tile.Bytes[(y * tw) + x]);
                        }
                    }
                }
            }
        }
        return new AlphaMask(width, height, coverage, baseline);
    }
}
