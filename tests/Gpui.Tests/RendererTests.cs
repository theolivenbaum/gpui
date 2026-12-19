using Gpui.Renderer.Software;

namespace Gpui.Tests;

public class RendererTests
{
    private static Framebuffer Render(Action<Scene> build, int width = 64, int height = 64)
    {
        var scene = new Scene();
        build(scene);
        scene.Finish();
        var target = new Framebuffer();
        target.Resize(width, height);
        new SoftwareRenderer { ClearColor = 0xFFFFFFFF }.Draw(scene, target);
        return target;
    }

    private static ContentMask<ScaledPixels> Mask(int w = 64, int h = 64) => new(new Bounds<ScaledPixels>(default, new Size<ScaledPixels>(new(w), new(h))));

    private static Bounds<ScaledPixels> Rect(float x, float y, float w, float h) => new(new(new(x), new(y)), new(new(w), new(h)));

    [Fact]
    public void TransformedMonochromeSpritesSampleTheTileThroughTheMatrix()
    {
        // An 8×8 mask, opaque on its left half, rotated half a turn about its center and moved 24 px right:
        // the opaque half ends up on the right, at x 44..48.
        var renderer = new SoftwareRenderer { ClearColor = 0xFFFFFFFF };
        AtlasTile tile = renderer.Atlas.GetOrInsertWith(AtlasKey.ForSvg(1, new(new(8), new(8))), _ =>
        {
            byte[] bytes = new byte[64];
            for (int i = 0; i < 64; i++)
            {
                bytes[i] = (i % 8) < 4 ? (byte)255 : (byte)0;
            }
            return new RasterizedTile(new(new(8), new(8)), bytes);
        })!.Value;
        TransformationMatrix matrix = TransformationMatrix.Translation(24 + 20, 20)
            .Compose(TransformationMatrix.Rotation(new Radians(MathF.PI)))
            .Compose(TransformationMatrix.Translation(-20, -20));
        var scene = new Scene();
        scene.Insert(new MonochromeSprite { Tile = tile, Bounds = Rect(16, 16, 8, 8), ContentMask = Mask(), Color = Rgb(0x000000), Transformation = matrix });
        scene.Finish();
        var fb = new Framebuffer();
        fb.Resize(64, 64);
        renderer.Draw(scene, fb);
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(17, 20)); // nothing at the untransformed spot
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(41, 20)); // the rotated sprite's clear half
        Assert.Equal(0xFF000000u, fb.GetPixel(46, 20)); // its opaque half
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(49, 20)); // past its right edge
    }

    // The original samples images through a linear sampler (no mipmaps), clamped to the tile's outer
    // texel centers: magnified images blend between texels instead of showing hard blocks.
    [Fact]
    public void MagnifiedImagesAreSampledBilinearly()
    {
        var renderer = new SoftwareRenderer { ClearColor = 0xFFFFFFFF };
        AtlasTile tile = renderer.Atlas.GetOrInsertWith(AtlasKey.ForImage(1, 0), _ =>
            new RasterizedTile(new(new(2), new(1)), [0, 0, 0, 255, 255, 255, 255, 255]))!.Value;
        var scene = new Scene();
        scene.Insert(new PolychromeSprite { Tile = tile, Bounds = Rect(0, 0, 8, 1), ContentMask = Mask(), Opacity = 1 });
        scene.Finish();
        var fb = new Framebuffer();
        fb.Resize(8, 1);
        renderer.Draw(scene, fb);
        Assert.Equal(0xFF000000u, fb.GetPixel(0, 0)); // clamped to the first texel center
        Assert.Equal(0xFF606060u, fb.GetPixel(3, 0)); // 37.5% of the way to white
        Assert.Equal(0xFF9F9F9Fu, fb.GetPixel(4, 0)); // 62.5%
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(7, 0)); // clamped to the last texel center
    }

    // The original's wave: amplitude 0.8 × the wave thickness, two half-periods per wave thickness
    // of height. A 2 px wave in a 6 px box crests 1.6 px below the middle at x = 4.5.
    [Fact]
    public void WavyUnderlinesFollowTheOriginalsWave()
    {
        Framebuffer fb = Render(s => s.Insert(new Underline
        {
            Bounds = Rect(0, 0, 40, 6),
            ContentMask = Mask(),
            Color = Rgb(0x000000),
            Thickness = new(2),
            WaveThickness = new(2),
            Wavy = true,
        }), 40, 6);
        Assert.Equal(0xFF000000u, fb.GetPixel(4, 4)); // on the crest
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(4, 1)); // above it
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(13, 4)); // the trough is above the middle there
    }

    // The original corrects monochrome sprite coverage for contrast and gamma like DirectWrite
    // (`apply_contrast_and_gamma_correction`, gamma 1.8): half coverage draws black at 118/255 and
    // white at 178/255.
    [Theory]
    [InlineData(0x000000u, 0xFFFFFFFFu, 0xFF898989u)]
    [InlineData(0xFFFFFFu, 0xFF000000u, 0xFFB2B2B2u)]
    public void GlyphCoverageIsGammaCorrected(uint color, uint background, uint expected)
    {
        var renderer = new SoftwareRenderer { ClearColor = background };
        AtlasTile tile = renderer.Atlas.GetOrInsertWith(AtlasKey.ForSvg(7, new(new(2), new(1))), _ =>
            new RasterizedTile(new(new(2), new(1)), [128, 128]))!.Value;
        var scene = new Scene();
        scene.Insert(new MonochromeSprite { Tile = tile, Bounds = Rect(0, 0, 2, 1), ContentMask = Mask(), Color = Rgb(color), Transformation = TransformationMatrix.Unit });
        scene.Finish();
        var fb = new Framebuffer();
        fb.Resize(2, 1);
        renderer.Draw(scene, fb);
        Assert.Equal(expected, fb.GetPixel(0, 0));
    }

    [Fact]
    public void SolidQuadFillsExactPixels()
    {
        Framebuffer fb = Render(s => s.Insert(new Quad { Bounds = Rect(10, 10, 20, 20), ContentMask = Mask(), Background = Rgb(0xff0000) }));
        Assert.Equal(0xFFFF0000u, fb.GetPixel(10, 10));
        Assert.Equal(0xFFFF0000u, fb.GetPixel(29, 29));
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(30, 30));
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(9, 10));
    }

    [Fact]
    public void TranslucentQuadBlendsWithSimdRowPath()
    {
        Framebuffer fb = Render(s => s.Insert(new Quad { Bounds = Rect(0, 0, 64, 1), ContentMask = Mask(), Background = Rgba(0x00000080) }));
        // 50% black over white: every channel ≈ 127.
        for (int x = 0; x < 64; x++)
        {
            uint p = fb.GetPixel(x, 0);
            Assert.InRange((int)(p & 0xFF), 126, 128);
            Assert.Equal(0xFFu, p >> 24);
        }
    }

    [Fact]
    public void RoundedCornersAreTransparentOutsideRadius()
    {
        Framebuffer fb = Render(s => s.Insert(new Quad
        {
            Bounds = Rect(0, 0, 40, 40),
            ContentMask = Mask(),
            Background = Rgb(0x000000),
            CornerRadii = Corners<ScaledPixels>.All(new(20)),
        }));
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(0, 0));     // corner: outside the circle
        Assert.Equal(0xFF000000u, fb.GetPixel(20, 20));   // center
        Assert.Equal(0xFF000000u, fb.GetPixel(20, 1));    // top middle
    }

    [Fact]
    public void BorderPaintsOnlyTheEdge()
    {
        Framebuffer fb = Render(s => s.Insert(new Quad
        {
            Bounds = Rect(0, 0, 20, 20),
            ContentMask = Mask(),
            Background = Hsla.TransparentBlack,
            BorderColor = Hsla.Black,
            BorderWidths = Edges<ScaledPixels>.All(new(2)),
        }));
        Assert.Equal(0xFF000000u, fb.GetPixel(0, 10));
        Assert.Equal(0xFF000000u, fb.GetPixel(1, 10));
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(10, 10));
    }

    [Fact]
    public void ContentMaskClips()
    {
        Framebuffer fb = Render(s => s.Insert(new Quad { Bounds = Rect(0, 0, 40, 40), ContentMask = Mask(10, 10), Background = Rgb(0x00ff00) }));
        Assert.Equal(0xFF00FF00u, fb.GetPixel(9, 9));
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(10, 9));
    }

    [Fact]
    public void ShadowIsSoftAroundShape()
    {
        Framebuffer fb = Render(s => s.Insert(new Shadow
        {
            Bounds = Rect(0, 0, 64, 64),
            ContentMask = Mask(),
            Color = Hsla.Black,
            BlurRadius = new(4),
            ShapeBounds = Rect(16, 16, 32, 32),
        }));
        uint center = fb.GetPixel(32, 32) & 0xFF;
        uint edge = fb.GetPixel(16, 32) & 0xFF;
        uint outside = fb.GetPixel(4, 32) & 0xFF;
        Assert.True(center < 10, $"center {center}");
        Assert.InRange((int)edge, 100, 160);  // ≈ half intensity on the edge
        Assert.True(outside > 250, $"outside {outside}");
    }

    [Fact]
    public void PathFillsTriangleWithAntialiasing()
    {
        Framebuffer fb = Render(s =>
        {
            System.Numerics.Vector2[] triangle = [new(0, 0), new(40, 0), new(0, 40)];
            s.InsertPath(triangle, [3], Hsla.Black, FillRule.NonZero, Mask());
        });
        Assert.Equal(0xFF000000u, fb.GetPixel(5, 5));
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(35, 35));
        uint diagonal = fb.GetPixel(20, 19) & 0xFF;
        Assert.InRange((int)diagonal, 1, 254);
    }

    [Fact]
    public void BatchesFollowPaintOrderAcrossKinds()
    {
        var scene = new Scene();
        scene.Insert(new Quad { Bounds = Rect(0, 0, 10, 10), ContentMask = Mask(), Background = Hsla.Black });
        scene.Insert(new Quad { Bounds = Rect(0, 0, 10, 10), ContentMask = Mask(), Background = Hsla.Black });
        scene.Insert(new Shadow { Bounds = Rect(0, 0, 10, 10), ContentMask = Mask(), ShapeBounds = Rect(0, 0, 10, 10) });
        scene.Insert(new Quad { Bounds = Rect(0, 0, 10, 10), ContentMask = Mask(), Background = Hsla.Black });
        scene.Finish();
        var batches = new List<(PrimitiveKind, int)>();
        foreach (PrimitiveBatch batch in scene.Batches())
        {
            batches.Add((batch.Kind, batch.Count));
        }
        Assert.Equal([(PrimitiveKind.Quad, 2), (PrimitiveKind.Shadow, 1), (PrimitiveKind.Quad, 1)], batches);
    }

    [Fact]
    public void WindowSceneRendersThroughSoftwareRenderer()
    {
        var cx = new TestAppContext(0);
        var renderer = new SoftwareRenderer();
        var fb = new Framebuffer();
        var window = cx.OpenWindow((w, app) =>
        {
            return app.New(() => new Swatch());
        }, new Size<Pixels>(50, 50));
        window.PlatformWindow.SpriteAtlas = renderer.Atlas;
        window.Window.Refresh();
        window.Window.Draw();
        fb.Resize(50, 50);
        renderer.Draw(window.Scene, fb);
        Assert.Equal(0xFF0000FFu, fb.GetPixel(5, 5));
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(30, 30));
    }

    private sealed class Swatch : IRender<Swatch>
    {
        public IIntoElement Render(Window window, Context<Swatch> cx) => Div().Size(Px(20)).Bg(Rgb(0x0000ff));
    }
}
