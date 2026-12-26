using Gpui.Renderer.Software;
using Gpui.Text;

namespace Gpui.Tests;

/// <summary>Port-only: CSS <c>filter</c> (effect layers) and <c>backdrop-filter</c>.</summary>
public sealed class FilterTests
{
    private static Bounds<ScaledPixels> Rect(float x, float y, float w, float h) => new(new(new(x), new(y)), new(new(w), new(h)));

    private static readonly ContentMask<ScaledPixels> All = new(Rect(0, 0, 200, 100));

    private static Framebuffer Draw(Scene scene, int width = 200, int height = 100)
    {
        scene.Finish();
        var target = new Framebuffer();
        target.Resize(width, height);
        new SoftwareRenderer { ClearColor = 0xFFFFFFFF }.Draw(scene, target);
        return target;
    }

    private static int Red(uint p) => (int)((p >> 16) & 0xff);

    private static int Green(uint p) => (int)((p >> 8) & 0xff);

    [Fact]
    public void ColorMatricesFollowFilterEffects()
    {
        Span<float> m = stackalloc float[20];
        FilterFunction.Grayscale().WriteColorMatrix(m);
        Assert.Equal(0.2126f, m[0], 4);
        // Pure red through grayscale(1): 0.2126 × 255 ≈ 54 in every channel.
        Assert.Equal(0xFF363636u, Filters.ColorMatrixPixel(0xFFFF0000, m, 1));
        FilterFunction.Invert(1).WriteColorMatrix(m);
        Assert.Equal(0xFF00FFFFu, Filters.ColorMatrixPixel(0xFFFF0000, m, 1));
        FilterFunction.Opacity(0.5f).WriteColorMatrix(m);
        Assert.Equal(0x80800000u, Filters.ColorMatrixPixel(0xFFFF0000, m, 1));
        // Transparent pixels stay transparent whatever the offsets (contrast adds 0.5 - 0.5a).
        FilterFunction.Contrast(0).WriteColorMatrix(m);
        Assert.Equal(0u, Filters.ColorMatrixPixel(0, m, 1));
        // Hue rotation by 0 is the identity.
        FilterFunction.HueRotate(0).WriteColorMatrix(m);
        Assert.Equal(0xFF3366CCu, Filters.ColorMatrixPixel(0xFF3366CC, m, 1));
    }

    [Fact]
    public void BlurIsAGaussianWithSigmaTheRadius()
    {
        // A black half plane: the blurred edge follows the normal CDF.
        const int w = 64;
        uint[] image = new uint[w * w];
        for (int i = 0; i < image.Length; i++)
        {
            image[i] = i % w < 32 ? 0xFF000000 : 0;
        }
        Filters.Blur(image, w, w, 5, FilterEdge.Transparent);
        int row = 32 * w;
        static double Phi(double z) => 0.5 * (1 + Erf(z / Math.Sqrt(2)));
        for (int x = 20; x < 44; x++)
        {
            double expected = 255 * (Phi((32 - (x + 0.5)) / 5) - Phi((0 - (x + 0.5)) / 5));
            Assert.InRange(image[row + x] >> 24, expected - 1.5, expected + 1.5);
        }
        Assert.Equal(15, ElementFilter.BlurExtent(5));
    }

    private static double Erf(double x)
    {
        // Abramowitz-Stegun 7.1.26 (|error| < 1.5e-7).
        double t = 1 / (1 + (0.3275911 * Math.Abs(x)));
        double y = 1 - (((((((((1.061405429 * t) - 1.453152027) * t) + 1.421413741) * t) - 0.284496736) * t) + 0.254829592) * t * Math.Exp(-x * x));
        return x >= 0 ? y : -y;
    }

    [Fact]
    public void EffectLayersDrawTheirContentOffscreenAndComposite()
    {
        var scene = new Scene();
        ElementFilter grayscale = ElementFilter.Of(FilterFunction.Grayscale());
        scene.PushEffect(new EffectParams(grayscale, 1, All));
        scene.Insert(new Quad { Bounds = Rect(10, 10, 20, 20), ContentMask = All, Background = Rgb(0xff0000) });
        scene.PopEffect();
        scene.Insert(new Quad { Bounds = Rect(50, 10, 20, 20), ContentMask = All, Background = Rgb(0xff0000) });
        Assert.Equal(1, scene.Quads.Count); // the first quad went to the layer
        Assert.Single(scene.EffectLayers);
        Assert.Equal(1, scene.EffectLayers[0].Content.Quads.Count);
        Assert.Equal(Rect(10, 10, 20, 20), scene.Effects[0].Bounds);
        Framebuffer fb = Draw(scene);
        Assert.Equal(0xFF363636u, fb.GetPixel(20, 20));
        Assert.Equal(0xFFFF0000u, fb.GetPixel(60, 20));
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(5, 5));
    }

    [Fact]
    public void BlurredLayersGrowByThreeSigmaAndNestedLayersComposite()
    {
        var scene = new Scene();
        scene.PushEffect(new EffectParams(ElementFilter.Of(FilterFunction.Invert()), 1, All));
        scene.PushEffect(new EffectParams(ElementFilter.Of(FilterFunction.Blur(Px(2))), 2, All));
        scene.Insert(new Quad { Bounds = Rect(40, 40, 20, 20), ContentMask = All, Background = Rgb(0x000000) });
        scene.PopEffect();
        scene.PopEffect();
        Assert.Equal(2, scene.EffectLayers.Count);
        // σ = 2 px × scale 2 = 4 device px: 12 px around the content.
        Assert.Equal(Rect(28, 28, 44, 44), scene.EffectLayers[1].Bounds);
        Assert.Equal(1, scene.EffectLayers[0].Content.Effects.Count);
        Framebuffer fb = Draw(scene);
        // Inverted black is white, inverted transparent stays transparent: the page shows.
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(50, 50));
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(5, 5));
        // Near the blurred edge the inverted layer is partly white over white.
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(39, 50));
    }

    [Fact]
    public void BackdropFiltersReadWhatWasDrawnBeforeThem()
    {
        var scene = new Scene();
        scene.Insert(new Quad { Bounds = Rect(0, 0, 100, 100), ContentMask = All, Background = Rgb(0xff0000) });
        scene.Insert(new BackdropFilter { Bounds = Rect(20, 20, 40, 40), ContentMask = All, Filter = ElementFilter.Of(FilterFunction.Grayscale()), Scale = 1 });
        // Painted after the backdrop: not filtered.
        scene.Insert(new Quad { Bounds = Rect(30, 30, 10, 10), ContentMask = All, Background = Rgb(0x00ff00) });
        Framebuffer fb = Draw(scene);
        Assert.Equal(0xFF363636u, fb.GetPixel(25, 25));
        Assert.Equal(0xFF00FF00u, fb.GetPixel(35, 35));
        Assert.Equal(0xFFFF0000u, fb.GetPixel(10, 10));
        Assert.True(scene.Quads[1].Order.Value > scene.Backdrops[0].Order.Value);
    }

    [Fact]
    public void ReplayRepeatsEffectLayers()
    {
        var previous = new Scene();
        previous.PushEffect(new EffectParams(ElementFilter.Of(FilterFunction.Grayscale()), 1, All));
        previous.Insert(new Quad { Bounds = Rect(10, 10, 20, 20), ContentMask = All, Background = Rgb(0xff0000) });
        previous.PopEffect();
        previous.Finish();
        var next = new Scene();
        next.Replay(previous, 0, previous.PaintOperationCount);
        Assert.Single(next.EffectLayers);
        Assert.Equal(1, next.EffectLayers[0].Content.Quads.Count);
        Assert.Equal(0xFF363636u, Draw(next).GetPixel(20, 20));
    }

    [Fact]
    public void DivFiltersAndBackdropsAreOptIn()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() => Div().Size(Px(100)).Bg(Rgb(0xff0000))
            .Child(Div().Size(Px(40)).Bg(Rgb(0x00ff00)).Filter(ElementFilter.Of(FilterFunction.Blur(Px(3)))))
            .Child(Div().Size(Px(40)).BackdropFilter(ElementFilter.Of(FilterFunction.Blur(Px(3))))))));
        Assert.Single(window.Scene.EffectLayers);
        Assert.Equal(1, window.Scene.Backdrops.Count);
        var plain = new TestAppContext(0).OpenWindow((_, app) => app.New(() => new RenderFn(() => Div().Size(Px(100)).Bg(Rgb(0xff0000)))));
        Assert.Empty(plain.Scene.EffectLayers);
        Assert.Equal(0, plain.Scene.Backdrops.Count);

        var snapshots = new SnapshotRenderer(new OpenTypeTextSystem());
        Framebuffer fb = snapshots.Render((_, _) => Div().Size(Px(60)).Bg(Rgb(0xffffff)).Child(Div().M(Px(20)).Size(Px(20)).Bg(Rgb(0x000000))
            .Filter(ElementFilter.Of(FilterFunction.Blur(Px(3))))), new Size<Pixels>(60, 60));
        // Blurred: grey just outside the box, not black inside its edge.
        Assert.InRange(Red(fb.GetPixel(18, 30)), 100, 250);
        Assert.InRange(Green(fb.GetPixel(20, 30)), 50, 200);
    }

    [Fact]
    public void MasksMultiplyTheLayerByTheirAlpha()
    {
        var scene = new Scene();
        scene.PushEffect(new EffectParams(null, 1, All));
        scene.Insert(new Quad { Bounds = Rect(0, 0, 100, 20), ContentMask = All, Background = Rgb(0xff0000) });
        scene.BeginEffectMask();
        // Opaque on the left half, half transparent beyond; nothing outside 0..80.
        scene.Insert(new Quad { Bounds = Rect(0, 0, 40, 20), ContentMask = All, Background = Rgb(0x000000) });
        scene.Insert(new Quad { Bounds = Rect(40, 0, 40, 20), ContentMask = All, Background = Rgba(0x00000080) });
        scene.EndEffectMask();
        scene.PopEffect();
        Assert.True(scene.EffectLayers[0].HasMask);
        Framebuffer fb = Draw(scene);
        Assert.Equal(0xFFFF0000u, fb.GetPixel(20, 10));
        Assert.InRange(Green(fb.GetPixel(60, 10)), 125, 129); // half red over white
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(90, 10));
        Assert.Throws<InvalidOperationException>(() => new Scene().BeginEffectMask());
    }

    [Fact]
    public void DivMasksAreOptInAndIgnoreTheElementsOpacity()
    {
        var cx = new TestAppContext(0);
        Background fade = Background.LinearGradient(90, [new LinearColorStop(Rgba(0x000000ff), 0), new LinearColorStop(Rgba(0x00000000), 1)]);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() => Div().Size(Px(100)).Opacity(0.5f).Bg(Rgb(0xff0000)).MaskImage(fade))));
        EffectLayer layer = Assert.Single(window.Scene.EffectLayers);
        Assert.True(layer.HasMask);
        Assert.Null(layer.Filter);
        // The mask quad is painted at full opacity (the opacity fades the content only).
        Assert.Equal(1f, layer.Mask!.Quads[0].Background.GradientOpacity);
        Assert.Equal(0.5f, layer.Content.Quads[0].Background.SolidColor.A, 3);
    }

    [Fact]
    public void SteadyStateEffectFramesDoNotAllocate()
    {
        ElementFilter filter = ElementFilter.Of(FilterFunction.Blur(Px(2)), FilterFunction.Sepia(), FilterFunction.DropShadow(new Point<Pixels>(2, 2), Px(1), Rgb(0x000000)));
        ElementFilter backdropFilter = ElementFilter.Of(FilterFunction.Blur(Px(3)));
        var scene = new Scene();
        void Build()
        {
            scene.Clear();
            scene.PushEffect(new EffectParams(filter, 1, All));
            scene.Insert(new Quad { Bounds = Rect(50, 10, 30, 30), ContentMask = All, Background = Rgb(0x22aa88) });
            scene.BeginEffectMask();
            scene.Insert(new Quad { Bounds = Rect(40, 0, 56, 64), ContentMask = All, Background = Rgba(0x00000080) });
            scene.EndEffectMask();
            scene.PopEffect();
            scene.Insert(new BackdropFilter { Bounds = Rect(10, 30, 40, 30), ContentMask = All, Filter = backdropFilter, Scale = 1 });
            scene.Finish();
        }
        var renderer = new SoftwareRenderer();
        var target = new Framebuffer();
        target.Resize(200, 100);
        for (int i = 0; i < 3; i++)
        {
            Build();
            renderer.Draw(scene, target);
        }
        long allocated = long.MaxValue;
        for (int attempt = 0; attempt < 5 && allocated != 0; attempt++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10; i++)
            {
                Build();
                renderer.Draw(scene, target);
            }
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Assert.Equal(0, allocated);
    }
}
