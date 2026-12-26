using Gpui.Renderer.Software;
using Gpui.Text;
using HarfBuzz.Collection;

namespace Gpui.Tests;

/// <summary>Renders real text through the OpenType text system and the software renderer.</summary>
public class TextRenderingTests
{
    private static OpenTypeTextSystem PlexOnly()
    {
        var fonts = new FontCollection();
        string path = Path.Combine(System.AppContext.BaseDirectory, "Fonts", "IBMPlexSans-Regular.ttf");
        fonts.AddFile(path);
        return new OpenTypeTextSystem(fonts);
    }

    private static OpenTypeTextSystem AbcPlexAndTofu()
    {
        var fonts = new FontCollection();
        foreach (string name in new[] { "NotoSans-VF.abc.ttf", "IBMPlexSans-Regular.ttf", "GpuiVisualTofu.ttf", "NotoSansHebrew-Regular.ttf" })
        {
            fonts.AddFile(Path.Combine(System.AppContext.BaseDirectory, "Fonts", name));
        }
        return new OpenTypeTextSystem(fonts);
    }

    private static Font FontWithFallbacks(string family, params string[] fallbacks) => new(family, FontFeatures.Default, FontWeight.Normal, FontStyle.Normal, fallbacks);

    // Rust tries a font's fallback families in order before any other font: a character the primary
    // font lacks comes from the first listed family that has it.
    [Theory]
    [InlineData("IBM Plex Sans", "GpuiVisualTofu")]
    [InlineData("GpuiVisualTofu", "IBM Plex Sans")]
    public void FallbackFamiliesAreTriedInOrder(string first, string second)
    {
        OpenTypeTextSystem system = AbcPlexAndTofu();
        FontId primary = system.FontId(FontWithFallbacks("Noto Sans", first, second));
        LineLayout layout = system.LayoutLine("x", Px(16), [new FontRun(1, primary)]);
        Assert.Equal(system.FontId(FontWithFallbacks(first)), Assert.Single(layout.Runs).FontId);
    }

    // Rust's line metrics come from the requested fonts only, not from fallback faces: Hebrew from
    // Noto Sans Hebrew (ascent 1.068 em) keeps IBM Plex Sans's ascent (1.025 em).
    [Fact]
    public void FallbackFacesDontChangeTheLinesAscent()
    {
        OpenTypeTextSystem system = AbcPlexAndTofu();
        FontId primary = system.FontId(FontWithFallbacks("IBM Plex Sans", "Noto Sans Hebrew"));
        LineLayout covered = system.LayoutLine("a", Px(16), [new FontRun(1, primary)]);
        LineLayout fallback = system.LayoutLine("a\u05E9", Px(16), [new FontRun(2, primary)]);
        Assert.Equal(2, fallback.Runs.Length);
        Assert.Equal(covered.Ascent, fallback.Ascent);
        Assert.Equal(covered.Descent, fallback.Descent);
    }

    // cosmic-text replaces every glyph of a cluster with a missing glyph by the fallback's glyphs for that cluster: a
    // mark the primary font lacks takes its base (one cluster with it) to the fallback face, so they stay together.
    [Fact]
    public void AMissingMarkTakesItsCoveredBaseToTheFallbackFace()
    {
        const string dejavu = "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf";
        Assert.SkipUnless(File.Exists(dejavu), "DejaVu Sans is not installed");
        var fonts = new FontCollection();
        fonts.AddFile(Path.Combine(System.AppContext.BaseDirectory, "Fonts", "IBMPlexSans-Regular.ttf"));
        fonts.AddFile(dejavu);
        var system = new OpenTypeTextSystem(fonts);
        FontId plex = system.FontId(FontWithFallbacks("IBM Plex Sans", "DejaVu Sans"));
        FontId dejavuId = system.FontId(FontWithFallbacks("DejaVu Sans"));
        // "x", then "a" + U+0305 COMBINING OVERLINE (Plex has "a" but not the overline), then "y".
        LineLayout layout = system.LayoutLine("xa\u0305y", Px(16), [new FontRun(4, plex)]);
        Assert.Equal([plex, dejavuId, plex], layout.Runs.Select(r => r.FontId));
        ShapedGlyph[] middle = layout.Runs[1].Glyphs;
        Assert.Equal([1, 1], middle.Select(g => g.Index));
        Assert.Equal(system.GlyphForChar(dejavuId, 'a'), middle[0].Id);
        Assert.All(layout.Runs.SelectMany(r => r.Glyphs), g => Assert.NotEqual(0u, g.Id.Value));
        Assert.Equal(4, layout.Runs.Sum(r => r.Glyphs.Length));

        // The fallback is looked up for the missing mark, not the base: a first fallback family with "a" but without the
        // overline (the a/b/c subset of Noto Sans) is passed over.
        fonts.AddFile(Path.Combine(System.AppContext.BaseDirectory, "Fonts", "NotoSans-VF.abc.ttf"));
        system = new OpenTypeTextSystem(fonts);
        plex = system.FontId(FontWithFallbacks("IBM Plex Sans", "Noto Sans", "DejaVu Sans"));
        dejavuId = system.FontId(FontWithFallbacks("DejaVu Sans"));
        layout = system.LayoutLine("xa\u0305y", Px(16), [new FontRun(4, plex)]);
        Assert.Equal([plex, dejavuId, plex], layout.Runs.Select(r => r.FontId));
        Assert.All(layout.Runs.SelectMany(r => r.Glyphs), g => Assert.NotEqual(0u, g.Id.Value));
    }

    // cosmic-text gives each cluster its own fallback in either direction: in a right-to-left run whose first fallback
    // face covers only some characters, the rest go on to the next fallback instead of drawing as .notdef.
    [Fact]
    public void RightToLeftFallbackRunsSplitWhereTheFallbackStopsCovering()
    {
        const string dejavu = "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf";
        string hebrew = Path.Combine(System.AppContext.BaseDirectory, "Fonts", "NotoSansHebrew-Regular.ttf");
        Assert.SkipUnless(File.Exists(dejavu) && File.Exists(hebrew), "DejaVu Sans or Noto Sans Hebrew is missing");
        var fonts = new FontCollection();
        fonts.AddFile(Path.Combine(System.AppContext.BaseDirectory, "Fonts", "IBMPlexSans-Regular.ttf"));
        fonts.AddFile(hebrew);
        fonts.AddFile(dejavu);
        var system = new OpenTypeTextSystem(fonts);
        FontId plex = system.FontId(FontWithFallbacks("IBM Plex Sans", "Noto Sans Hebrew", "DejaVu Sans"));
        FontId hebrewId = system.FontId(FontWithFallbacks("Noto Sans Hebrew"));
        FontId dejavuId = system.FontId(FontWithFallbacks("DejaVu Sans"));
        // Alef, WHITE SMILING FACE (DejaVu has it, Noto Sans Hebrew doesn't), bet: one right-to-left run.
        const string text = "\u05D0\u263A\u05D1";
        LineLayout layout = system.LayoutLine(text, Px(16), [new FontRun(text.Length, plex)]);
        Assert.All(layout.Runs.SelectMany(r => r.Glyphs), g => Assert.NotEqual(0u, g.Id.Value));
        // Visual order: bet, the smiley, alef.
        Assert.Equal([hebrewId, dejavuId, hebrewId], layout.Runs.Select(r => r.FontId));
        Assert.Equal([2, 1, 0], layout.Runs.SelectMany(r => r.Glyphs).Select(g => g.Index));
    }

    private sealed class Label : IRender<Label>
    {
        public IIntoElement Render(Window window, Context<Label> cx) =>
            Div().Size(Px(200)).Bg(White()).TextColor(Black()).TextSize(Px(20)).FontFamily("IBM Plex Sans").Child("Hello");
    }

    private sealed class LineOverStackedQuads : IRender<LineOverStackedQuads>
    {
        public IIntoElement Render(Window window, Context<LineOverStackedQuads> cx)
        {
            Div root = Div().Relative().Size(Px(300)).Bg(White()).TextColor(Black()).TextSize(Px(20)).FontFamily("IBM Plex Sans");
            // Three glyphs stacked under the start of the line only.
            for (int i = 0; i < 3; i++)
            {
                root.Child(Div().Absolute().Top(Px(0)).Left(Px(0)).Child("W"));
            }
            return root.Child(Div().Absolute().Top(Px(0)).Left(Px(0)).Child("Hello world, hello"));
        }
    }

    [Fact]
    public void LinesPaintInALayerSoTheirGlyphsShareOneDrawOrder()
    {
        // Rust's `paint_line` paints a line inside `paint_layer`: the whole line is one bounds-tree
        // entry, so every glyph is drawn at one order above everything under any part of the line
        // (here the stacked glyphs under its first letters), not per glyph.
        var cx = new TestAppContext(0, PlexOnly());
        var renderer = new SoftwareRenderer();
        var window = cx.OpenWindow((_, app) => app.New(() => new LineOverStackedQuads()), new Size<Pixels>(300, 60));
        window.PlatformWindow.SpriteAtlas = renderer.Atlas;
        window.Window.Refresh();
        window.Window.Draw();

        Scene scene = window.Scene;
        Assert.True(scene.MonochromeSprites.Count > 10);
        uint top = 0;
        foreach (MonochromeSprite sprite in scene.MonochromeSprites.AsSpan())
        {
            top = Math.Max(top, sprite.Order.Value);
        }
        // The "W"s are three layers drawn above each other, and the line above them.
        Assert.Equal(4u, top);
        int rightOfTheStack = 0;
        foreach (MonochromeSprite sprite in scene.MonochromeSprites.AsSpan())
        {
            if (sprite.Bounds.Origin.X.Value > 60)
            {
                rightOfTheStack++;
                Assert.Equal(top, sprite.Order.Value);
            }
        }
        Assert.True(rightOfTheStack > 5);
    }

    [Fact]
    public void ShapesAndPaintsGlyphsWithRealFont()
    {
        var cx = new TestAppContext(0, PlexOnly());
        var renderer = new SoftwareRenderer();
        var window = cx.OpenWindow((_, app) => app.New(() => new Label()), new Size<Pixels>(200, 60));
        window.PlatformWindow.SpriteAtlas = renderer.Atlas;
        window.Window.Refresh();
        window.Window.Draw();

        Assert.Equal(5, window.Scene.MonochromeSprites.Count);
        var fb = new Framebuffer();
        fb.Resize(200, 60);
        renderer.Draw(window.Scene, fb);

        // Some pixels in the text's line box are dark; the area right of the text is still white.
        int dark = 0;
        for (int y = 0; y < 32; y++)
        {
            for (int x = 0; x < 60; x++)
            {
                if ((fb.GetPixel(x, y) & 0xFF) < 64)
                {
                    dark++;
                }
            }
        }
        Assert.True(dark > 50, $"only {dark} dark pixels");
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(150, 15));
    }

    [Fact]
    public void LayoutLineAdvancesAndKerns()
    {
        OpenTypeTextSystem text = PlexOnly();
        FontId font = text.FontId(Font.Create("IBM Plex Sans"));
        LineLayout layout = text.LayoutLine("AV", new Pixels(100), [new FontRun(2, font)]);
        LineLayout spaced = text.LayoutLine("AA", new Pixels(100), [new FontRun(2, font)]);
        Assert.Equal(2, layout.Runs[0].Glyphs.Length);
        // "AV" kerns tighter than the sum of advances suggests "AA" would.
        Assert.True(layout.Runs[0].Glyphs[1].Position.X < spaced.Runs[0].Glyphs[1].Position.X);
        Assert.True(layout.Ascent.Value > 0 && layout.Descent.Value > 0);
    }

    private static LineLayout Layout(OpenTypeTextSystem text, string family, string line) =>
        text.LayoutLine(line, new Pixels(100), [new FontRun(line.Length, text.FontId(Font.Create(family)))]);

    private static float[] GlyphXs(LineLayout layout) => [.. layout.Runs.SelectMany(run => run.Glyphs).Select(glyph => glyph.Position.X.Value)];

    // cosmic-text, GPUI's Linux text system, shapes each word between UAX #14 break opportunities on
    // its own. Plex kerns "…v", but a line may break after an ellipsis, so "v" comes after the
    // ellipsis's full advance, as wide as an ellipsis that ends the text.
    [Fact]
    public void WordsAreShapedApartAtLineBreakOpportunities()
    {
        OpenTypeTextSystem text = PlexOnly();
        float[] split = GlyphXs(Layout(text, "IBM Plex Sans", "f\u2026v"));
        LineLayout alone = Layout(text, "IBM Plex Sans", "f\u2026");
        Assert.Equal(3, split.Length);
        Assert.Equal(alone.Width.Value, split[2], 3);
        // Within a word, kerning applies: "AV" is narrower than "A" and "V" apart.
        float[] av = GlyphXs(Layout(text, "IBM Plex Sans", "AV"));
        Assert.True(av[1] < Layout(text, "IBM Plex Sans", "A").Width.Value);
    }

    private static OpenTypeTextSystem Lilex()
    {
        var fonts = new FontCollection();
        fonts.AddFile(Path.Combine(System.AppContext.BaseDirectory, "Fonts", "Lilex-Regular.ttf"));
        return new OpenTypeTextSystem(fonts);
    }

    // ...except where the break would split two ASCII punctuation characters that the font ligates or
    // substitutes, which cosmic-text finds by shaping the pair on its own: "->" stays one arrow.
    [Fact]
    public void PunctuationPairsThatLigateAreNotSplit()
    {
        OpenTypeTextSystem text = Lilex();
        LineLayout arrow = Layout(text, "Lilex", "a->b");
        LineLayout plain = Layout(text, "Lilex", "a-b");
        // Lilex draws "->" as two contextual alternates, unlike "-" and ">" shaped apart.
        Gpui.GlyphId[] ids = [.. arrow.Runs.SelectMany(run => run.Glyphs).Select(glyph => glyph.Id)];
        Gpui.GlyphId hyphen = plain.Runs.SelectMany(run => run.Glyphs).ElementAt(1).Id;
        Assert.NotEqual(hyphen, ids[1]);
    }

    private sealed class Rows : IRender<Rows>
    {
        public IIntoElement Render(Window window, Context<Rows> cx)
        {
            Div root = Div().Flex().FlexCol().SizeFull().FontFamily("IBM Plex Sans").TextSize(Px(14));
            for (int i = 0; i < 50; i++)
            {
                root.Child(Div().Flex().Gap2().Child("Row").Child("The quick brown fox jumps over the lazy dog."));
            }
            return root;
        }
    }

    [Fact]
    public void RedrawingTextAllocatesLittlePerFrame()
    {
        var cx = new TestAppContext(0, PlexOnly());
        var window = cx.OpenWindow((_, app) => app.New(() => new Rows()), new Size<Pixels>(800, 1200));
        Entity<Rows> view = window.RootView;
        void Frame() => cx.Update(app => view.Update(app, (_, vcx) => vcx.Notify()));
        for (int i = 0; i < 5; i++)
        {
            Frame();
        }

        // 100 labels: a per-label allocation (a runs array, a delegate) costs at least 3.2 KB a
        // frame. The bound leaves room for per-frame bookkeeping, as in the frame benchmarks.
        long best = long.MaxValue;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10; i++)
            {
                Frame();
            }
            best = Math.Min(best, (GC.GetAllocatedBytesForCurrentThread() - before) / 10);
        }
        Assert.True(best < 3_000, $"{best} bytes per frame");
    }
}
