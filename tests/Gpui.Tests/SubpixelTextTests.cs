using Gpui.Renderer.Software;
using Gpui.Testing;
using Gpui.Text;
using HarfBuzz.Collection;

namespace Gpui.Tests;

/// <summary>
/// Subpixel (LCD) text, ported from GPUI's Linux path: <c>can_use_subpixel_rendering</c> and <c>prepare_glyph_run</c>
/// pick subpixel sprites, the text system rasterizes B/G/R coverage (swash's subpixel format over zeno), and the
/// renderers blend each channel with its own coverage (<c>fs_subpixel_sprite</c>).
/// </summary>
public class SubpixelTextTests
{
    private sealed class TextView : IRender<TextView>
    {
        public string Text = "Hello";

        public IIntoElement Render(Window window, Context<TextView> cx) =>
            Div().Size(Px(200)).Bg(Rgb(0xffffff)).TextColor(Rgb(0x000000)).TextSize(Px(16)).Child(Text);
    }

    private sealed class CachingRoot : IRender<CachingRoot>
    {
        public required Entity<TextView> Child;

        public IIntoElement Render(Window window, Context<CachingRoot> cx) =>
            Div().Size(Px(300)).Child(Child.Cached(new StyleRefinement().Size(Px(200))));
    }

    private static TestWindowHandle<TextView> Open(TestAppContext cx, bool supported, WindowBackgroundAppearance background = WindowBackgroundAppearance.Opaque)
    {
        TestWindowHandle<TextView> window = cx.OpenWindow((_, app) => app.New(() => new TextView()));
        window.PlatformWindow.IsSubpixelRenderingSupported = supported;
        window.PlatformWindow.SetBackgroundAppearance(background);
        cx.Update(app => window.Window.Refresh());
        window.DrawIfDirty();
        return window;
    }

    [Fact]
    public void GlyphsAreSubpixelSpritesOnlyWhereTheWindowSupportsItAndIsOpaque()
    {
        var cx = new TestAppContext(0);
        cx.Update(app => app.TextRenderingMode = TextRenderingMode.Subpixel);

        TestWindowHandle<TextView> unsupported = Open(cx, supported: false);
        Assert.Equal(0, unsupported.Scene.SubpixelSprites.Count);
        Assert.Equal(5, unsupported.Scene.MonochromeSprites.Count);

        TestWindowHandle<TextView> supported = Open(cx, supported: true);
        Assert.Equal(5, supported.Scene.SubpixelSprites.Count);
        Assert.Equal(0, supported.Scene.MonochromeSprites.Count);
        SubpixelSprite sprite = supported.Scene.SubpixelSprites[0];
        Assert.Equal(AtlasTextureKind.Subpixel, sprite.Tile.TextureId.Kind);
        Assert.Equal((Hsla)Rgb(0x000000), sprite.Color);

        // Subpixel text needs an opaque background to blend against.
        TestWindowHandle<TextView> transparent = Open(cx, supported: true, WindowBackgroundAppearance.Transparent);
        Assert.Equal(0, transparent.Scene.SubpixelSprites.Count);
        Assert.Equal(5, transparent.Scene.MonochromeSprites.Count);
    }

    [Fact]
    public void TheAppModeAndTheTextSystemsRecommendationDecide()
    {
        var cx = new TestAppContext(0, new RecommendingTextSystem(TextRenderingMode.Subpixel));
        TestWindowHandle<TextView> window = Open(cx, supported: true);
        // PlatformDefault follows the text system.
        Assert.Equal(TextRenderingMode.PlatformDefault, cx.Update(app => app.TextRenderingMode));
        Assert.Equal(5, window.Scene.SubpixelSprites.Count);

        cx.Update(app => app.TextRenderingMode = TextRenderingMode.Grayscale);
        cx.Update(app => window.Window.Invalidate());
        window.DrawIfDirty();
        Assert.Equal(0, window.Scene.SubpixelSprites.Count);
        Assert.Equal(5, window.Scene.MonochromeSprites.Count);

        // The test text system recommends grayscale, as Rust's NoopTextSystem does.
        var plain = new TestAppContext(0);
        Assert.Equal(0, Open(plain, supported: true).Scene.SubpixelSprites.Count);
    }

    [Fact]
    public void CachedViewsRenderAgainWhenTheModeChanges()
    {
        var cx = new TestAppContext(0);
        cx.Update(app => app.TextRenderingMode = TextRenderingMode.Subpixel);
        TestWindowHandle<CachingRoot> window = cx.OpenWindow((_, app) => app.New(() => new CachingRoot { Child = app.New(() => new TextView()) }));
        Assert.Equal(5, window.Scene.MonochromeSprites.Count);

        // The window gains support; only the root is notified, yet the cached child mustn't replay grayscale glyphs.
        window.PlatformWindow.IsSubpixelRenderingSupported = true;
        cx.Update(app => window.RootView.Update(app, (_, vcx) => vcx.Notify()));
        window.DrawIfDirty();
        Assert.Equal(5, window.Scene.SubpixelSprites.Count);
        Assert.Equal(0, window.Scene.MonochromeSprites.Count);

        // The desktop's setting changing redraws the window with every view rendered again.
        var system = new RecommendingTextSystem(TextRenderingMode.Subpixel);
        var cx2 = new TestAppContext(0, system);
        TestWindowHandle<CachingRoot> window2 = cx2.OpenWindow((_, app) => app.New(() => new CachingRoot { Child = app.New(() => new TextView()) }));
        window2.PlatformWindow.IsSubpixelRenderingSupported = true;
        cx2.Update(app => window2.Window.Refresh());
        window2.DrawIfDirty();
        Assert.Equal(5, window2.Scene.SubpixelSprites.Count);
        system.Mode = TextRenderingMode.Grayscale;
        window2.PlatformWindow.SimulateTextRenderingChange();
        window2.DrawIfDirty();
        Assert.Equal(0, window2.Scene.SubpixelSprites.Count);
        Assert.Equal(5, window2.Scene.MonochromeSprites.Count);
    }

    private static OpenTypeTextSystem Plex()
    {
        var fonts = new FontCollection();
        fonts.AddFile(Path.Combine(System.AppContext.BaseDirectory, "Fonts", "IBMPlexSans-Regular.ttf"));
        return new OpenTypeTextSystem(fonts);
    }

    [Fact]
    public void SubpixelMasksAreTheOutlineShiftedPerChannelLikeZeno()
    {
        OpenTypeTextSystem text = Plex();
        FontId font = text.FontId(Font.Create("IBM Plex Sans"));
        GlyphId glyph = text.GlyphForChar(font, 'W')!.Value;
        var gray = new RenderGlyphParams(font, glyph, new Pixels(15), 1, 0, 1f, IsEmoji: false);
        RenderGlyphParams lcd = gray with { SubpixelRendering = true };
        Bounds<DevicePixels> bounds = text.GlyphRasterBounds(lcd);
        Assert.Equal(text.GlyphRasterBounds(gray), bounds);
        byte[] mask = text.RasterizeGlyph(gray, bounds)!.Bytes;
        byte[] bgra = text.RasterizeGlyph(lcd, bounds)!.Bytes;
        int count = bounds.Size.Width.Value * bounds.Size.Height.Value;
        Assert.Equal(count * 4, bgra.Length);

        // Green is the grayscale mask; red is the glyph moved 0.3 px right, blue 0.3 px left.
        var raster = new HarfBuzz.Raster.RasterBounds(bounds.Origin.X.Value, bounds.Origin.Y.Value, bounds.Size.Width.Value, bounds.Size.Height.Value);
        HarfBuzz.FontFace face = HarfBuzz.FontFace.Load(text.FontData(font)!.Value.Data, text.FontData(font)!.Value.Index);
        byte[] right = new byte[count], left = new byte[count];
        float px = 15f;
        var offset = new System.Numerics.Vector2(0.25f, 0);
        HarfBuzz.Raster.GlyphRasterizer.Shared.Rasterize(face, new HarfBuzz.GlyphId((ushort)glyph.Value), px, offset + new System.Numerics.Vector2(0.3f, 0), HarfBuzz.Raster.Hinting.GlyphHinting.Smooth, raster, right, raster.Width);
        HarfBuzz.Raster.GlyphRasterizer.Shared.Rasterize(face, new HarfBuzz.GlyphId((ushort)glyph.Value), px, offset - new System.Numerics.Vector2(0.3f, 0), HarfBuzz.Raster.Hinting.GlyphHinting.Smooth, raster, left, raster.Width);
        bool channelsDiffer = false;
        for (int i = 0; i < count; i++)
        {
            Assert.Equal(left[i], bgra[i * 4]);
            Assert.Equal(mask[i], bgra[(i * 4) + 1]);
            Assert.Equal(right[i], bgra[(i * 4) + 2]);
            Assert.Equal(0, bgra[(i * 4) + 3]);
            channelsDiffer |= bgra[i * 4] != bgra[(i * 4) + 2];
        }
        Assert.True(channelsDiffer, "the red and blue coverage are offset from each other");
    }

    [Fact]
    public void SubpixelVariantOffsetsAreDividedByTheScaleFactorLikeGpui()
    {
        // GPUI's render_glyph_image hands swash `variant / SUBPIXEL_VARIANTS / scale_factor`, so at 2x
        // variant 2 of 4 shifts the (hinted) outline by 0.25 device pixels, not 0.5.
        OpenTypeTextSystem text = Plex();
        FontId font = text.FontId(Font.Create("IBM Plex Sans"));
        GlyphId glyph = text.GlyphForChar(font, 'W')!.Value;
        var parameters = new RenderGlyphParams(font, glyph, new Pixels(15), 2, 0, 2f, IsEmoji: false);
        Bounds<DevicePixels> bounds = text.GlyphRasterBounds(parameters);
        byte[] mask = text.RasterizeGlyph(parameters, bounds)!.Bytes;

        var raster = new HarfBuzz.Raster.RasterBounds(bounds.Origin.X.Value, bounds.Origin.Y.Value, bounds.Size.Width.Value, bounds.Size.Height.Value);
        HarfBuzz.FontFace face = HarfBuzz.FontFace.Load(text.FontData(font)!.Value.Data, text.FontData(font)!.Value.Index);
        byte[] expected = new byte[raster.Width * raster.Height];
        Assert.True(HarfBuzz.Raster.GlyphRasterizer.Shared.Rasterize(face, new HarfBuzz.GlyphId((ushort)glyph.Value), 30f,
            new System.Numerics.Vector2(0.25f, 0), HarfBuzz.Raster.Hinting.GlyphHinting.Smooth, raster, expected, raster.Width));
        Assert.Equal(expected, mask);
    }

    [Fact]
    public void TheSoftwareRendererBlendsEachChannelWithItsOwnCoverage()
    {
        var atlas = new SoftwareAtlas();
        // One texel each: full red coverage only, full green only, full blue only, and all three at half.
        uint[] texels = [0x00FF0000, 0x0000FF00, 0x000000FF, 0x00808080];
        byte[] bytes = new byte[texels.Length * 4];
        Buffer.BlockCopy(texels, 0, bytes, 0, bytes.Length);
        AtlasTile tile = atlas.GetOrInsertWith(AtlasKey.ForGlyph(new RenderGlyphParams(new FontId(1), new GlyphId(1), new Pixels(10), 0, 0, 1, false, SubpixelRendering: true)),
            _ => new RasterizedTile(new Size<DevicePixels>(4, 1), bytes))!.Value;
        Assert.Equal(AtlasTextureKind.Subpixel, tile.TextureId.Kind);

        uint[] Render(Hsla color, bool bgr)
        {
            var scene = new Scene();
            scene.Insert(new SubpixelSprite
            {
                Tile = tile,
                Bounds = new Bounds<ScaledPixels>(new(new(0), new(0)), new(new(4), new(1))),
                ContentMask = new ContentMask<ScaledPixels>(new Bounds<ScaledPixels>(new(new(0), new(0)), new(new(4), new(1)))),
                Color = color,
                Transformation = TransformationMatrix.Unit,
            });
            scene.Finish();
            var renderer = new SoftwareRenderer(atlas) { ClearColor = 0xFF808080, SubpixelLayoutIsBgr = bgr };
            var target = new Framebuffer();
            target.Resize(4, 1);
            renderer.Draw(scene, target);
            return target.Row(0).ToArray();
        }

        // White text on gray: each channel moves to white only where its own coverage is.
        uint[] white = Render(Rgb(0xffffff), bgr: false);
        Assert.Equal(0xFFFF8080u, white[0]);
        Assert.Equal(0xFF80FF80u, white[1]);
        Assert.Equal(0xFF8080FFu, white[2]);
        // Half coverage is corrected per channel (light text gets no contrast boost) and alpha is kept.
        Assert.Equal(white[3] >> 16 & 0xFF, white[3] >> 8 & 0xFF);
        Assert.Equal(0xFFu, white[3] >> 24);
        // 128 → 0.696 after the gamma correction for white: 255 × 0.696 + 128 × 0.304.
        Assert.Equal(217u, white[3] & 0xFF);

        // A BGR panel swaps which coverage drives red and blue.
        uint[] swapped = Render(Rgb(0xffffff), bgr: true);
        Assert.Equal(0xFF8080FFu, swapped[0]);
        Assert.Equal(0xFFFF8080u, swapped[2]);

        // Black text darkens only the covered channels; transparent text does nothing.
        Assert.Equal(0xFF008080u, Render(Rgb(0x000000), bgr: false)[0]);
        Assert.Equal(0xFF808080u, Render(((Hsla)Rgb(0x000000)).Opacity(0), bgr: false)[0]);
    }

    /// <summary>The test text system with a configurable recommendation, standing in for the platform's.</summary>
    private sealed class RecommendingTextSystem(TextRenderingMode mode) : IPlatformTextSystem
    {
        private readonly TestTextSystem _inner = new();

        public TextRenderingMode Mode { get; set; } = mode;

        public void AddFonts(IEnumerable<ReadOnlyMemory<byte>> fonts) => _inner.AddFonts(fonts);

        public IReadOnlyList<string> AllFontNames() => _inner.AllFontNames();

        public FontId FontId(Font font) => _inner.FontId(font);

        public FontMetrics FontMetrics(FontId fontId) => _inner.FontMetrics(fontId);

        public Bounds<Pixels> TypographicBounds(FontId fontId, GlyphId glyphId) => _inner.TypographicBounds(fontId, glyphId);

        public Size<Pixels> Advance(FontId fontId, GlyphId glyphId) => _inner.Advance(fontId, glyphId);

        public GlyphId? GlyphForChar(FontId fontId, int codepoint) => _inner.GlyphForChar(fontId, codepoint);

        public Bounds<DevicePixels> GlyphRasterBounds(in RenderGlyphParams glyph) => _inner.GlyphRasterBounds(glyph);

        public RasterizedTile? RasterizeGlyph(in RenderGlyphParams glyph, Bounds<DevicePixels> rasterBounds) => _inner.RasterizeGlyph(glyph, rasterBounds);

        public LineLayout LayoutLine(ReadOnlySpan<char> text, Pixels fontSize, ReadOnlySpan<FontRun> runs) => _inner.LayoutLine(text, fontSize, runs);

        public TextRenderingMode RecommendedRenderingMode(FontId fontId, Pixels fontSize) => Mode;
    }
}
