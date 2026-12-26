using Gpui.Renderer.Software;
using Gpui.Text;
using HarfBuzz.Collection;

namespace Gpui.Tests;

/// <summary>Color emoji (polychrome sprites) and variable font instances through the OpenType text system.</summary>
public class ColorAndVariableFontTests
{
    private const string EmojiPath = "/usr/share/fonts/truetype/noto/NotoColorEmoji.ttf";

    private static string TestFont(string name) => Path.Combine(AppContext.BaseDirectory, "Fonts", name);

    private static OpenTypeTextSystem? WithEmoji()
    {
        if (!File.Exists(EmojiPath))
        {
            return null;
        }
        var fonts = new FontCollection();
        fonts.AddFile(TestFont("IBMPlexSans-Regular.ttf"));
        fonts.AddFile(EmojiPath);
        return new OpenTypeTextSystem(fonts);
    }

    private static ShapedGlyph[] Glyphs(LineLayout layout) => [.. layout.Runs.SelectMany(r => r.Glyphs)];

    [Fact]
    public void EmojiFallBackToTheColorFontAndAreMarked()
    {
        OpenTypeTextSystem? text = WithEmoji();
        if (text is null)
        {
            Assert.Skip("Noto Color Emoji is not installed (apt-get install fonts-noto-color-emoji).");
        }
        FontId plex = text.FontId(Font.Create("IBM Plex Sans"));
        const string line = "a\U0001F600b";
        LineLayout layout = text.LayoutLine(line, new Pixels(20), [new FontRun(line.Length, plex)]);
        ShapedGlyph[] glyphs = Glyphs(layout);
        Assert.Equal(3, glyphs.Length);
        Assert.False(glyphs[0].IsEmoji);
        Assert.True(glyphs[1].IsEmoji);
        Assert.False(glyphs[2].IsEmoji);
        Assert.Contains(layout.Runs, r => r.FontId != plex && r.Glyphs.Any(g => g.IsEmoji));
    }

    [Fact]
    public void EmojiPreferTheColorFontOverMonochromeFallbacks()
    {
        const string dejavu = "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf";
        if (!File.Exists(EmojiPath) || !File.Exists(dejavu))
        {
            Assert.Skip("Noto Color Emoji or DejaVu Sans is not installed.");
        }
        // DejaVu Sans has monochrome smileys and hearts and comes first among sans-serif fallbacks.
        var fonts = new FontCollection();
        fonts.AddFile(TestFont("IBMPlexSans-Regular.ttf"));
        fonts.AddFile(dejavu);
        fonts.AddFile(EmojiPath);
        var text = new OpenTypeTextSystem(fonts);
        FontId plex = text.FontId(Font.Create("IBM Plex Sans"));
        // Grinning face, rocket (not in DejaVu), heavy heart with VS16, then a plain text arrow.
        const string line = "\U0001F600\U0001F680\u2764\uFE0F\u2192";
        LineLayout layout = text.LayoutLine(line, new Pixels(20), [new FontRun(line.Length, plex)]);
        ShapedGlyph[] glyphs = Glyphs(layout);
        Assert.All(glyphs, g => Assert.NotEqual(0u, g.Id.Value));
        Assert.True(glyphs.Single(g => g.Index == 0).IsEmoji, "grinning face");
        Assert.True(glyphs.Single(g => g.Index == 2).IsEmoji, "rocket");
        Assert.True(glyphs.First(g => g.Index == 4).IsEmoji, "heart with VS16");
        Assert.False(glyphs.Single(g => g.Index == 6).IsEmoji, "arrow");
    }

    [Fact]
    public void EmojiZwjSequencesBecomeOneGlyph()
    {
        OpenTypeTextSystem? text = WithEmoji();
        if (text is null)
        {
            Assert.Skip("Noto Color Emoji is not installed (apt-get install fonts-noto-color-emoji).");
        }
        FontId plex = text.FontId(Font.Create("IBM Plex Sans"));
        // Man, ZWJ, woman, ZWJ, girl: one family glyph. Plex has the joiners, not the people.
        const string line = "a\U0001F468\u200D\U0001F469\u200D\U0001F467b";
        LineLayout layout = text.LayoutLine(line, new Pixels(20), [new FontRun(line.Length, plex)]);
        ShapedGlyph[] glyphs = Glyphs(layout);
        Assert.Equal([0, 1, line.Length - 1], glyphs.Select(g => g.Index));
        Assert.True(glyphs[1].IsEmoji);
    }

    [Fact]
    public void EmojiRasterizeToColorTiles()
    {
        OpenTypeTextSystem? text = WithEmoji();
        if (text is null)
        {
            Assert.Skip("Noto Color Emoji is not installed (apt-get install fonts-noto-color-emoji).");
        }
        FontId plex = text.FontId(Font.Create("IBM Plex Sans"));
        const string line = "\U0001F600";
        LineLayout layout = text.LayoutLine(line, new Pixels(32), [new FontRun(line.Length, plex)]);
        ShapedRun run = Assert.Single(layout.Runs);
        ShapedGlyph glyph = Assert.Single(run.Glyphs);
        var parameters = new RenderGlyphParams(run.FontId, glyph.Id, new Pixels(32), 0, 0, 1f, IsEmoji: true);
        Bounds<DevicePixels> bounds = text.GlyphRasterBounds(parameters);
        // About one em square, sitting on the baseline (y up to ~-0.9 em).
        Assert.InRange(bounds.Size.Width.Value, 28, 44);
        Assert.InRange(bounds.Size.Height.Value, 28, 44);
        Assert.True(bounds.Origin.Y.Value < -20);
        RasterizedTile? tile = text.RasterizeGlyph(parameters, bounds);
        Assert.NotNull(tile);
        Assert.Equal(bounds.Size.Width.Value * bounds.Size.Height.Value * 4, tile.Bytes.Length);
        // The grinning face is mostly yellow: opaque pixels with red and green well above blue.
        int yellow = 0;
        for (int i = 0; i < tile.Bytes.Length; i += 4)
        {
            byte b = tile.Bytes[i], g = tile.Bytes[i + 1], r = tile.Bytes[i + 2], a = tile.Bytes[i + 3];
            Assert.True(b <= a && g <= a && r <= a, "premultiplied");
            if (a == 255 && r > 200 && g > 150 && b < 100)
            {
                yellow++;
            }
        }
        Assert.True(yellow > tile.Bytes.Length / 4 / 4, $"{yellow} yellow pixels");
    }

    private sealed class EmojiLabel : IRender<EmojiLabel>
    {
        public IIntoElement Render(Window window, Context<EmojiLabel> cx) =>
            Div().Size(Px(200)).Bg(White()).TextColor(Black()).TextSize(Px(32)).FontFamily("IBM Plex Sans").Child("x\U0001F600");
    }

    [Fact]
    public void EmojiPaintAsPolychromeSprites()
    {
        OpenTypeTextSystem? text = WithEmoji();
        if (text is null)
        {
            Assert.Skip("Noto Color Emoji is not installed (apt-get install fonts-noto-color-emoji).");
        }
        var cx = new TestAppContext(0, text);
        var renderer = new SoftwareRenderer();
        var window = cx.OpenWindow((_, app) => app.New(() => new EmojiLabel()), new Size<Pixels>(200, 60));
        window.PlatformWindow.SpriteAtlas = renderer.Atlas;
        window.Window.Refresh();
        window.Window.Draw();
        Assert.Equal(1, window.Scene.PolychromeSprites.Count);
        Assert.Equal(1, window.Scene.MonochromeSprites.Count);
        var fb = new Framebuffer();
        fb.Resize(200, 60);
        renderer.Draw(window.Scene, fb);
        int yellow = 0;
        for (int y = 0; y < 60; y++)
        {
            for (int x = 0; x < 200; x++)
            {
                uint p = fb.GetPixel(x, y);
                byte r = (byte)(p >> 16), g = (byte)(p >> 8), b = (byte)p;
                if (r > 200 && g > 150 && b < 100)
                {
                    yellow++;
                }
            }
        }
        Assert.True(yellow > 100, $"{yellow} yellow pixels");
    }

    private static OpenTypeTextSystem VariableNoto()
    {
        var fonts = new FontCollection();
        fonts.AddFile(TestFont("NotoSans-VF.abc.ttf"));
        return new OpenTypeTextSystem(fonts);
    }

    [Fact]
    public void WeightsOfAVariableFamilyAreInstances()
    {
        OpenTypeTextSystem text = VariableNoto();
        FontId regular = text.FontId(Font.Create("Noto Sans"));
        FontId black = text.FontId(Font.Create("Noto Sans") with { Weight = FontWeight.Black });
        FontId thin = text.FontId(Font.Create("Noto Sans") with { Weight = FontWeight.Thin });
        Assert.NotEqual(regular, black);
        Assert.NotEqual(regular, thin);
        Assert.Equal(black, text.FontId(Font.Create("Noto Sans") with { Weight = FontWeight.Black }));
        GlyphId a = text.GlyphForChar(regular, 'a')!.Value;
        Assert.True(text.Advance(black, a).Width > text.Advance(regular, a).Width);
        Assert.True(text.Advance(thin, a).Width < text.Advance(regular, a).Width);
        LineLayout regularLine = text.LayoutLine("abc", new Pixels(40), [new FontRun(3, regular)]);
        LineLayout blackLine = text.LayoutLine("abc", new Pixels(40), [new FontRun(3, black)]);
        Assert.True(blackLine.Width > regularLine.Width);
        // The outline varies too: the black 'a' is wider.
        Bounds<Pixels> rb = text.TypographicBounds(regular, a);
        Bounds<Pixels> bb = text.TypographicBounds(black, a);
        Assert.True(bb.Size.Width > rb.Size.Width);
        var parameters = new RenderGlyphParams(black, a, new Pixels(40), 0, 0, 1f, IsEmoji: false);
        Bounds<DevicePixels> raster = text.GlyphRasterBounds(parameters);
        var regularRaster = text.GlyphRasterBounds(parameters with { FontId = regular });
        Assert.True(raster.Size.Width.Value > regularRaster.Size.Width.Value);
    }

    [Fact]
    public void ItalicRequestsDoNotSetTheSlantAxisLikeGpui()
    {
        // GPUI's cosmic-text system draws a variable face at its weight only (coords_of passes wght
        // alone): asking an upright family with a slnt axis for italic gives the upright instance.
        var fonts = new FontCollection();
        fonts.AddFile(TestFont("RobotoFlex-VF.ABC.ttf"));
        var text = new OpenTypeTextSystem(fonts);
        FontId upright = text.FontId(Font.Create("Roboto Flex"));
        FontId italic = text.FontId(Font.Create("Roboto Flex") with { Style = FontStyle.Italic });
        FontId oblique = text.FontId(Font.Create("Roboto Flex") with { Style = FontStyle.Oblique });
        GlyphId a = text.GlyphForChar(upright, 'A')!.Value;
        Assert.Equal(text.TypographicBounds(upright, a), text.TypographicBounds(italic, a));
        Assert.Equal(text.TypographicBounds(upright, a), text.TypographicBounds(oblique, a));
    }
}
