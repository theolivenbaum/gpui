using System.Numerics;
using Gpui.Text.OpenType.Raster;
using Gpui.Text.OpenType.Shaping;

namespace Gpui.Text.OpenType.Tests;

/// <summary>Corrupted fonts must fail to load with <see cref="FontFormatException"/> or degrade, never crash.</summary>
public sealed class RobustnessTests
{
    [Theory]
    [InlineData("ibm-plex-sans/IBMPlexSans-Regular.ttf")]
    [InlineData("lilex/Lilex-Regular.ttf")]
    [InlineData("inter/Inter-Regular-subset.otf")]
    public void CorruptedFontsDoNotThrowUnexpectedly(string font)
    {
        byte[] original = File.ReadAllBytes(TestFonts.PathOf(font));
        var random = new Random(font.Length * 7919);
        int loaded = 0;
        for (int round = 0; round < 40; round++)
        {
            byte[] data = (byte[])original.Clone();
            int mutations = 1 + random.Next(64);
            for (int m = 0; m < mutations; m++)
            {
                data[random.Next(data.Length)] = (byte)random.Next(256);
            }
            if (!FontFace.TryLoad(data, 0, out var face))
            {
                continue;
            }
            loaded++;
            _ = TextShaper.Shared.Shape("The office => AVATAR x\u0302 ¿ü?", face, 16);
            for (int g = 0; g < Math.Min(face.GlyphCount, 160); g++)
            {
                var glyph = new GlyphId((ushort)g);
                var bounds = GlyphRasterizer.Shared.GetRasterBounds(face, glyph, 24, new Vector2(0.5f, 0));
                if (!bounds.IsEmpty && bounds.Width < 4096 && bounds.Height < 4096)
                {
                    var mask = new byte[bounds.Width * bounds.Height];
                    GlyphRasterizer.Shared.Rasterize(face, glyph, 24, new Vector2(0.5f, 0), bounds, mask, bounds.Width);
                }
                face.TryGetGlyphBounds(glyph, out _);
                _ = face.GetKerning(glyph, new GlyphId(1));
            }
        }
        Assert.True(loaded > 0);
    }
}
