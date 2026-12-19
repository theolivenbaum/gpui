using Gpui.Svg;
using Gpui.Text;
using HarfBuzz.Collection;

namespace Gpui.Tests;

/// <summary>Ports of the font tests in Rust's <c>svg_renderer.rs</c>: SVG text resolves fonts through the app's text system.</summary>
public sealed class SvgTextTests
{
    private static string Font(string file) => Path.Combine(AppContext.BaseDirectory, "Fonts", file);

    /// <summary>
    /// Rust's <c>TestFonts</c>: IBM Plex Sans and Lilex, ".SystemUIFont" is Plex, generic families map to
    /// Plex (monospace to Lilex), and fallbacks come from the real collection (or none at all).
    /// </summary>
    private sealed class TestPlatform(OpenTypeTextSystem inner, bool fallbacks = true) : IPlatformTextSystem
    {
        public List<Font> Requests { get; } = [];

        public void AddFonts(IEnumerable<ReadOnlyMemory<byte>> fonts) => inner.AddFonts(fonts);
        public IReadOnlyList<string> AllFontNames() => inner.AllFontNames();
        public FontId FontId(Font font) => inner.FontId(font);
        public FontMetrics FontMetrics(FontId fontId) => inner.FontMetrics(fontId);
        public Bounds<Pixels> TypographicBounds(FontId fontId, GlyphId glyphId) => inner.TypographicBounds(fontId, glyphId);
        public Size<Pixels> Advance(FontId fontId, GlyphId glyphId) => inner.Advance(fontId, glyphId);
        public GlyphId? GlyphForChar(FontId fontId, int codepoint) => inner.GlyphForChar(fontId, codepoint);
        public Bounds<DevicePixels> GlyphRasterBounds(in RenderGlyphParams glyph) => inner.GlyphRasterBounds(glyph);
        public RasterizedTile? RasterizeGlyph(in RenderGlyphParams glyph, Bounds<DevicePixels> rasterBounds) => inner.RasterizeGlyph(glyph, rasterBounds);
        public LineLayout LayoutLine(ReadOnlySpan<char> text, Pixels fontSize, ReadOnlySpan<FontRun> runs) => inner.LayoutLine(text, fontSize, runs);

        public FontId? FindFontId(Font font)
        {
            Requests.Add(font);
            return inner.FindFontId(font.Family == TextStyle.SystemUiFont ? font with { Family = "IBM Plex Sans" } : font);
        }

        public FontData? FontData(FontId fontId) => inner.FontData(fontId);

        public FontId? FallbackFont(FontId baseFont, int codepoint, IReadOnlyList<FontId> excluded) =>
            fallbacks ? inner.FallbackFont(baseFont, codepoint, excluded) : null;

        public string? GenericFontFamily(GenericFontFamily family) => family == Gpui.GenericFontFamily.Monospace ? "Lilex" : "IBM Plex Sans";
    }

    private static TestPlatform Platform(bool fallbacks = true, params string[] extra)
    {
        var fonts = new FontCollection();
        fonts.AddFile(Font("IBMPlexSans-Regular.ttf"));
        fonts.AddFile(Font("Lilex-Regular.ttf"));
        foreach (string file in extra)
        {
            fonts.AddFile(Font(file));
        }
        return new TestPlatform(new OpenTypeTextSystem(fonts), fallbacks);
    }

    private static byte[] Bytes(SvgFonts fonts, SvgFontKey? key) => Assert.NotNull(fonts.Load(Assert.NotNull(key))).Data.ToArray();

    [Fact]
    public void MissingFamilyRetainsWeightAndStyle()
    {
        TestPlatform platform = Platform();
        var fonts = new SvgFonts(platform);
        SvgFontKey? key = fonts.SelectFont(new SvgFont([SvgFontFamily.Named("Missing")], 700, SvgFontStyle.Italic, SvgFontStretch.Normal));
        Assert.Equal(File.ReadAllBytes(Font("IBMPlexSans-Regular.ttf")), Bytes(fonts, key));
        Font last = platform.Requests[^1];
        Assert.Equal(TextStyle.SystemUiFont, last.Family);
        Assert.Equal(700, last.Weight.Value);
        Assert.Equal(FontStyle.Italic, last.Style);
    }

    [Fact]
    public void GenericFamilyUsesThePlatformMapping()
    {
        var fonts = new SvgFonts(Platform());
        SvgFontKey? key = fonts.SelectFont(new SvgFont([SvgFontFamily.Named("Missing"), SvgFontFamily.Of(SvgGenericFamily.Monospace)], 400, SvgFontStyle.Normal, SvgFontStretch.Normal));
        Assert.Equal(File.ReadAllBytes(Font("Lilex-Regular.ttf")), Bytes(fonts, key));
    }

    [Fact]
    public void LaterFamiliesAreTheFirstFallbacks()
    {
        // "IBM Plex Sans, Lilex": Plex lacks U+2502, which Lilex has (the sprites scene's Å│Å); so does
        // the tofu font, which the collection-wide fallback would pick.
        var fonts = new SvgFonts(Platform(true, "GpuiVisualTofu.ttf"));
        var font = new SvgFont([SvgFontFamily.Named("IBM Plex Sans"), SvgFontFamily.Named("Lilex")], 400, SvgFontStyle.Normal, SvgFontStretch.Normal);
        SvgFontKey primary = Assert.NotNull(fonts.SelectFont(font));
        SvgFontKey? fallback = fonts.SelectFallback(0x2502, font, [primary]);
        Assert.Equal(File.ReadAllBytes(Font("Lilex-Regular.ttf")), Bytes(fonts, fallback));
    }

    private static byte[] RenderText(IPlatformTextSystem platform, string svgText)
    {
        string svg = $"""<svg xmlns="http://www.w3.org/2000/svg" width="100" height="50"><text y="35" font-family="IBM Plex Sans" font-size="30">{svgText}</text></svg>""";
        return SvgDocument.Parse(svg, new SvgOptions { FontResolver = new SvgFonts(platform) }).RenderAlphaMask(100, 50);
    }

    [Fact]
    public void SvgTextFallsBackToFormat13Glyphs()
    {
        // Only the format 13 font covers U+E000: with fallbacks it replaces Plex's .notdef box.
        byte[] withFallback = RenderText(Platform(true, "GpuiTestFormat13.ttf"), "&#xC5;&#xE000;");
        byte[] without = RenderText(Platform(false, "GpuiTestFormat13.ttf"), "&#xC5;&#xE000;");
        byte[] plexOnly = RenderText(Platform(true, "GpuiTestFormat13.ttf"), "&#xC5;");
        Assert.Contains(withFallback, b => b > 0);
        Assert.NotEqual(without, withFallback);
        Assert.NotEqual(plexOnly, withFallback);
    }

    [Fact]
    public void TextWithSplitGlyphClustersInMixedFontsDoesNotThrow()
    {
        const string zalgo = "e\u0301\u0302\u0303\u0304\u0306\u0307\u0308\u030a";
        string svg = $"""<svg viewBox="0 0 200 200" xmlns="http://www.w3.org/2000/svg"><text font-family="Lilex" font-size="32" y="100">{zalgo}<tspan font-family="IBM Plex Sans">{zalgo}</tspan></text></svg>""";
        byte[] mask = SvgDocument.Parse(svg, new SvgOptions { FontResolver = new SvgFonts(Platform()) }).RenderAlphaMask(200, 200);
        Assert.Contains(mask, b => b > 0);
    }

    [Fact]
    public void TextIsDrawnOnlyWithAFontResolver()
    {
        const string svg = """<svg xmlns="http://www.w3.org/2000/svg" width="100" height="50"><text y="35" font-family="IBM Plex Sans" font-size="30">Hi</text></svg>""";
        Assert.DoesNotContain(SvgDocument.Parse(svg).RenderAlphaMask(100, 50), b => b > 0);
        Assert.Contains(SvgDocument.Parse(svg, new SvgOptions { FontResolver = new SvgFonts(Platform()) }).RenderAlphaMask(100, 50), b => b > 0);
    }
}
