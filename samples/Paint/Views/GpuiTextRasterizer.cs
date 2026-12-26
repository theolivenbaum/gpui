namespace Gpui.Samples.Paint;

/// <summary>Rasterizes the text tool's lines with GPUI's text system (Inter Semibold), glyph by glyph, into one alpha mask.</summary>
public sealed class GpuiTextRasterizer(TextSystem textSystem) : ITextRasterizer
{
    private static readonly Font s_font = Font.Create(Theme.FontFamily) with { Weight = FontWeight.Semibold };

    public float LineHeight(float fontSize) => MathF.Round(fontSize * 1.25f);

    public TextMask? Rasterize(string text, float fontSize)
    {
        if (text.Length == 0)
        {
            return null;
        }
        FontId fontId = textSystem.ResolveFont(s_font);
        Pixels size = Px(fontSize);
        LineLayout layout = textSystem.LayoutLine(text, size, [new FontRun(text.Length, fontId)]);
        float ascent = layout.Ascent.Value, descent = layout.Descent.Value;
        float baseline = MathF.Round(((LineHeight(fontSize) - (ascent + descent)) / 2) + ascent);

        List<(int X, int Y, RasterizedTile Tile)> glyphs = [];
        int left = int.MaxValue, top = int.MaxValue, right = int.MinValue, bottom = int.MinValue;
        foreach (ShapedRun run in layout.Runs)
        {
            foreach (ShapedGlyph glyph in run.Glyphs)
            {
                float x = glyph.Position.X.Value;
                float quantized = MathF.Round(x * TextSystem.SubpixelVariantsX) / TextSystem.SubpixelVariantsX;
                byte variant = (byte)((quantized - MathF.Truncate(quantized)) * TextSystem.SubpixelVariantsX);
                RenderGlyphParams glyphParams = new(run.FontId, glyph.Id, size, variant, 0, 1f, glyph.IsEmoji);
                Bounds<DevicePixels> rasterBounds = textSystem.GlyphRasterBounds(glyphParams);
                if (rasterBounds.Size.Width.Value <= 0 || rasterBounds.Size.Height.Value <= 0
                    || textSystem.Platform.RasterizeGlyph(glyphParams, rasterBounds) is not { } tile)
                {
                    continue;
                }
                int gx = (int)MathF.Truncate(quantized) + rasterBounds.Origin.X.Value;
                int gy = (int)baseline + (int)MathF.Round(glyph.Position.Y.Value) + rasterBounds.Origin.Y.Value;
                glyphs.Add((gx, gy, tile));
                left = Math.Min(left, gx);
                top = Math.Min(top, gy);
                right = Math.Max(right, gx + tile.Size.Width.Value);
                bottom = Math.Max(bottom, gy + tile.Size.Height.Value);
            }
        }
        if (glyphs.Count == 0)
        {
            return null;
        }
        int width = right - left, height = bottom - top;
        byte[] alpha = new byte[width * height];
        foreach ((int gx, int gy, RasterizedTile tile) in glyphs)
        {
            int w = tile.Size.Width.Value, h = tile.Size.Height.Value;
            int bytesPerPixel = tile.Bytes.Length >= w * h * 4 ? 4 : 1;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    byte a = tile.Bytes[(((y * w) + x) * bytesPerPixel) + (bytesPerPixel - 1)];
                    ref byte target = ref alpha[((gy - top + y) * width) + (gx - left + x)];
                    target = Math.Max(target, a);
                }
            }
        }
        return new TextMask(left, top, width, height, alpha);
    }
}
