using Gpui.Text;
using HarfBuzz.Collection;

namespace Gpui.Tests;

/// <summary>Font features reach shaping, and fallback families are searched face by face, as GPUI's cosmic-text system does.</summary>
public class FontFeatureAndFaceFallbackTests
{
    private static string TestFont(string name) => Path.Combine(AppContext.BaseDirectory, "Fonts", name);

    private static OpenTypeTextSystem With(params string[] files)
    {
        var fonts = new FontCollection();
        foreach (string file in files)
        {
            fonts.AddFile(TestFont(file));
        }
        return new OpenTypeTextSystem(fonts);
    }

    [Fact]
    public void DisablingCaltKeepsLilexArrowsApart()
    {
        // Rust's FontFeatures::disable_ligatures() is calt=0; Lilex joins "=>" through calt.
        OpenTypeTextSystem text = With("Lilex-Regular.ttf");
        FontId on = text.FontId(Font.Create("Lilex"));
        FontId off = text.FontId(Font.Create("Lilex") with { Features = new FontFeatures([("calt", 0)]) });
        Assert.NotEqual(on, off);
        Assert.Equal(off, text.FontId(Font.Create("Lilex") with { Features = new FontFeatures([("calt", 0)]) }));
        LineLayout joined = text.LayoutLine("=>", new Pixels(18), [new FontRun(2, on)]);
        LineLayout apart = text.LayoutLine("=>", new Pixels(18), [new FontRun(2, off)]);
        uint[] Glyphs(LineLayout line) => [.. line.Runs.SelectMany(r => r.Glyphs).Select(g => g.Id.Value)];
        Assert.NotEqual(Glyphs(joined), Glyphs(apart));
        Assert.Equal(text.GlyphForChar(off, '=')!.Value.Value, Glyphs(apart)[0]);
    }

    [Fact]
    public void AFallbackFamilyLendsAnyOfItsFacesThatHasTheCharacter()
    {
        // GPUI's text_shaping "face fallback" row: GpuiTestFallback's Regular face lacks "x" and its Bold face has
        // it. Rust's fallback chain lists every face of the family (matching style first, then nearest weight), so
        // a regular-weight request still draws "x" with the Bold face rather than a later fallback.
        OpenTypeTextSystem text = With("GpuiTestColor.ttf", "GpuiTestFallback-Regular.ttf", "GpuiTestFallback-Bold.ttf", "IBMPlexSans-Regular.ttf");
        FontId primary = text.FontId(Font.Create("GpuiTestColor") with { Fallbacks = ["GpuiTestFallback"] });
        FontId bold = text.FontId(Font.Create("GpuiTestFallback") with { Weight = FontWeight.Bold });
        Assert.Equal(bold, text.FallbackFont(primary, 'x', []));
    }

    [Fact]
    public void TheLastResortFaceMatchesTheRequestedWeight()
    {
        // No requested, generic or system UI family installed (Wine's prefix with DejaVu linked in, whose first face
        // is DejaVuSans-Bold): the last resort used to be the collection's first face, so all text came out bold.
        OpenTypeTextSystem text = With("GpuiTestFallback-Bold.ttf", "GpuiTestFallback-Regular.ttf");
        FontId regular = text.FontId(Font.Create("GpuiTestFallback"));
        Assert.Equal(regular, text.FontId(Font.Create("No Such Family")));
        Assert.Equal(regular, text.FontId(Font.Create(TextStyle.SystemUiFont)));
    }
}
