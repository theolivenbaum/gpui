using System.Text.Json;
using Gpui.Text;
using HarfBuzz.Collection;

namespace Gpui.Tests;

/// <summary>
/// Port-only <see cref="FontVariations"/> (CSS <c>font-variation-settings</c>) and <see cref="FontOpticalSizing"/>
/// (<c>font-optical-sizing</c>), against Chromium's widths of the same text in <c>Data/Chromium/variable-widths.json</c>
/// (regenerate with <c>scripts/chromium-text-metrics.js</c>): Zeitung Serif's <c>opsz</c> axis (8-60, default 20) and
/// Literata's <c>wght</c> axis.
/// </summary>
public sealed class FontVariationTests
{
    private static readonly Lazy<OpenTypeTextSystem> s_fonts = new(() =>
    {
        var system = new OpenTypeTextSystem(new FontCollection());
        system.AddFonts(new[] { "ZeitungSerif-opsz.ascii.ttf", "Literata-VF.ascii.ttf" }
            .Select(f => (ReadOnlyMemory<byte>)File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fonts", f))));
        return system;
    });

    private static FontVariations? ParseVariations(string css)
    {
        if (css == "normal")
        {
            return null;
        }
        // '"opsz" 40'
        string[] parts = css.Split(' ');
        return new FontVariations([(parts[0].Trim('"'), float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture))]);
    }

    private static Pixels Width(TextSystem text, Font font, float size, string s)
    {
        TextRun run = new(s.Length, font, Hsla.Black, null, null, null);
        return text.ShapeLine(s, Px(size), [run]).Width;
    }

    [Fact]
    public void WidthsMatchChromium()
    {
        var text = new TextSystem(s_fonts.Value);
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "Chromium", "variable-widths.json")));
        var mismatches = new List<string>();
        float worst = 0;
        int count = 0;
        foreach (JsonElement c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            count++;
            float size = c.GetProperty("size").GetSingle();
            Font font = Font.Create(c.GetProperty("family").GetString()!) with
            {
                Weight = new FontWeight(c.GetProperty("weight").GetSingle()),
                OpticalSizing = c.GetProperty("opticalSizing").GetString() == "auto" ? FontOpticalSizing.Auto : FontOpticalSizing.None,
                Variations = ParseVariations(c.GetProperty("variations").GetString()!),
            };
            string s = c.GetProperty("text").GetString()!;
            float expected = c.GetProperty("width").GetSingle();
            // Skia sets FreeType's size in 26.6 fixed point: Chromium's advances are those of the size floored to 1/64 px
            // (14.56 px shapes as 14.546875 px).
            float actual = Width(text, font, MathF.Floor(size * 64) / 64, s).Value;
            worst = MathF.Max(worst, MathF.Abs(actual - expected));
            // Chromium snaps an inline box's width to its 1/64 px layout unit; with axes off their defaults its advances
            // carry unrounded variation deltas where HarfBuzz rounds each to a font unit (as HarfBuzz itself does), a
            // hundredth of a percent over a line.
            if (MathF.Abs(actual - expected) > (1f / 64) + (expected * 0.0002f))
            {
                mismatches.Add($"{font.Family} {size}px wght {font.Weight.Value} {font.OpticalSizing} {c.GetProperty("variations").GetString()} '{s}': Chromium {expected}, ours {actual}");
            }
        }
        Assert.Equal(160, count);
        Assert.True(mismatches.Count == 0, $"{mismatches.Count} mismatches (worst {worst}):\n" + string.Join('\n', mismatches.Take(40)));
    }

    [Fact]
    public void OpticalSizingFollowsTheFontSize()
    {
        var text = new TextSystem(s_fonts.Value);
        Font zeitung = Font.Create("Zeitung Serif");
        Font auto = zeitung with { OpticalSizing = FontOpticalSizing.Auto };
        const string s = "Hamburgefonstiv";
        // opsz defaults to 20: at 20 px auto is the default instance, at 8 px the wide caption design, at 60 px the display one.
        Assert.Equal(Width(text, zeitung, 20, s), Width(text, auto, 20, s));
        Assert.True(Width(text, auto, 8, s) > Width(text, zeitung, 8, s) * 1.1f);
        Assert.True(Width(text, auto, 60, s) < Width(text, zeitung, 60, s) * 0.95f);
        // Explicit settings win over optical sizing: opsz 20 at 8 px is the default design again.
        Font pinned = auto with { Variations = new FontVariations([("opsz", 20)]) };
        Assert.Equal(Width(text, zeitung, 8, s), Width(text, pinned, 8, s));
        // Each optical size is its own face (and atlas key); equal requests share one.
        Assert.NotEqual(text.ResolveFont(auto, Px(8)), text.ResolveFont(auto, Px(9)));
        Assert.Equal(text.ResolveFont(auto, Px(8)), text.ResolveFont(zeitung with { Variations = new FontVariations([("opsz", 8)]) }));
        Assert.Equal(text.ResolveFont(zeitung), text.ResolveFont(zeitung, Px(8)));
    }

    [Fact]
    public void VariationsOverrideTheWeightAndAreComparedByValue()
    {
        var text = new TextSystem(s_fonts.Value);
        Font literata = Font.Create("Literata");
        Assert.Equal(text.ResolveFont(literata with { Weight = new FontWeight(650) }),
            text.ResolveFont(literata with { Variations = new FontVariations([("wght", 650)]) }));
        Assert.Equal(text.ResolveFont(literata with { Weight = new FontWeight(300) }),
            text.ResolveFont(literata with { Weight = FontWeight.Black, Variations = new FontVariations([("wght", 300)]) }));
        Assert.Equal(new FontVariations([("wght", 650)]), new FontVariations([("wght", 650)]));
        Assert.Throws<ArgumentException>(() => new FontVariations([("wdth", 1), ("opsz ", 2)]));
    }

    [Fact]
    public void GlyphsAreRasterizedAtTheirAxes()
    {
        var platform = s_fonts.Value;
        var text = new TextSystem(platform);
        Font zeitung = Font.Create("Zeitung Serif");
        FontId caption = text.ResolveFont(zeitung with { Variations = new FontVariations([("opsz", 8)]) });
        FontId display = text.ResolveFont(zeitung with { Variations = new FontVariations([("opsz", 60)]) });
        GlyphId a = platform.GlyphForChar(caption, 'a')!.Value;
        byte[] Raster(FontId id)
        {
            var glyph = new RenderGlyphParams(id, a, Px(40), 0, 0, 1f, IsEmoji: false);
            return platform.RasterizeGlyph(glyph, platform.GlyphRasterBounds(glyph))!.Bytes;
        }
        Assert.NotEqual(Raster(caption), Raster(display));
    }
}
