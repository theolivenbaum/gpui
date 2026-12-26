using System.Numerics;

[assembly: AssemblyFixture(typeof(Gpui.Renderer.D3D11.Tests.D3D11Fixture))]

namespace Gpui.Renderer.D3D11.Tests;

/// <summary>One offscreen Direct3D 11 renderer for the assembly (Windows only; tests skip without one).</summary>
public sealed class D3D11Fixture : IDisposable
{
    public D3D11Fixture()
    {
        if (!OperatingSystem.IsWindows())
        {
            Error = "Direct3D 11 needs Windows";
            return;
        }
        if (D3D11OffscreenRenderer.TryCreate(out D3D11OffscreenRenderer? renderer, out string? error))
        {
            Renderer = renderer;
        }
        else
        {
            Error = error;
        }
    }

    public D3D11OffscreenRenderer? Renderer { get; }

    public string? Error { get; }

    /// <summary>Serializes use of the device's immediate context across test classes.</summary>
    public Lock Lock { get; } = new();

    public D3D11OffscreenRenderer Require()
    {
        Assert.SkipWhen(Renderer is null, $"No Direct3D 11 device: {Error}");
        return Renderer!;
    }

    public void Dispose()
    {
        if (OperatingSystem.IsWindows())
        {
            Renderer?.Dispose();
        }
    }
}

/// <summary>
/// The Direct3D 11 renderer must match the software renderer (the port's reference) within a level per channel
/// except along a few antialiased edges, as the Vulkan renderer's PixelParityTests require. Windows only.
/// </summary>
public sealed class RenderingTests(D3D11Fixture fixture, ITestOutputHelper output)
{
    private static Bounds<ScaledPixels> Rect(float x, float y, float w, float h) => new(new(new(x), new(y)), new(new(w), new(h)));

    private static ContentMask<ScaledPixels> Mask(float w, float h, float x = 0, float y = 0) => new(Rect(x, y, w, h));

    private void AssertMatches(string name, int width, int height, Action<Scene, IPlatformAtlas> build, int tolerance = 1, double maxDifferingFraction = 0.002,
        int? expectedOpaqueQuads = null)
    {
        D3D11OffscreenRenderer d3d11 = fixture.Require();
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        var software = new SoftwareRenderer();
        var expected = new Framebuffer();
        expected.Resize(width, height);
        var scene = new Scene();
        build(scene, software.Atlas);
        scene.Finish();
        software.Draw(scene, expected);

        var actual = new Framebuffer();
        actual.Resize(width, height);
        lock (fixture.Lock)
        {
            var gpuScene = new Scene();
            build(gpuScene, d3d11.Atlas);
            gpuScene.Finish();
            d3d11.Draw(gpuScene, actual);
            if (expectedOpaqueQuads is { } opaque)
            {
                Assert.Equal(opaque, d3d11.OpaqueQuadsDrawn);
            }
        }
        int differing = 0, max = 0;
        ReadOnlySpan<uint> e = expected.Pixels, a = actual.Pixels;
        for (int i = 0; i < e.Length; i++)
        {
            int delta = 0;
            for (int shift = 0; shift < 32; shift += 8)
            {
                delta = Math.Max(delta, Math.Abs((int)((e[i] >> shift) & 0xFF) - (int)((a[i] >> shift) & 0xFF)));
            }
            max = Math.Max(max, delta);
            if (delta > tolerance)
            {
                differing++;
            }
        }
        double fraction = differing / (double)e.Length;
        output.WriteLine($"{name}: {differing} of {e.Length} pixels differ by more than {tolerance} (max {max})");
        if (fraction > maxDifferingFraction || Environment.GetEnvironmentVariable("GPUI_SAVE_RENDERS") is not null)
        {
            string dir = Path.Combine(AppContext.BaseDirectory, "renders");
            Directory.CreateDirectory(dir);
            using (FileStream file = File.Create(Path.Combine(dir, $"{name}.software.png")))
            {
                PngWriter.Write(file, expected);
            }
            using (FileStream file = File.Create(Path.Combine(dir, $"{name}.d3d11.png")))
            {
                PngWriter.Write(file, actual);
            }
            output.WriteLine($"saved renders to {dir}");
        }
        Assert.True(fraction <= maxDifferingFraction, $"{name}: {differing} pixels differ (max delta {max})");
    }

    [Fact]
    public void ReportsTheAdapter()
    {
        D3D11OffscreenRenderer d3d11 = fixture.Require();
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        GpuSpecs specs = d3d11.GpuSpecs;
        output.WriteLine($"{specs.DeviceName} ({specs.DriverName}, {specs.DriverInfo}, software: {specs.IsSoftwareEmulated})");
        Assert.False(string.IsNullOrEmpty(specs.DeviceName));
    }

    [Fact]
    public void SolidQuads() => AssertMatches(nameof(SolidQuads), 96, 64, (s, _) =>
    {
        s.Insert(new Quad { Bounds = Rect(10, 10, 20, 20), ContentMask = Mask(96, 64), Background = Rgb(0xff0000) });
        s.Insert(new Quad { Bounds = Rect(20, 15, 40, 30), ContentMask = Mask(96, 64), Background = Rgba(0x0000ff80) });
        s.Insert(new Quad { Bounds = Rect(50.5f, 5.25f, 30.5f, 50.75f), ContentMask = Mask(96, 64), Background = Rgba(0x00aa00c0) });
    }, maxDifferingFraction: 0);

    [Fact]
    public void OpaqueQuadsOccludeOnlyWhatWasPaintedBeforeThem() => AssertMatches(nameof(OpaqueQuadsOccludeOnlyWhatWasPaintedBeforeThem), 200, 160, (s, atlas) =>
    {
        ContentMask<ScaledPixels> mask = Mask(200, 160);
        AtlasTile ring = atlas.GetOrInsertWith(AtlasKey.ForSvg(2, new(new(24), new(24))), _ => RingCoverage(24))!.Value;
        s.Insert(new Quad { Bounds = Rect(0, 0, 200, 160), ContentMask = mask, Background = Rgb(0xf0f0f0) });
        s.Insert(new Shadow { Bounds = Rect(10, 10, 80, 60), ContentMask = mask, Color = Rgba(0x00000088), BlurRadius = new(6), ShapeBounds = Rect(20, 20, 60, 40) });
        s.Insert(new MonochromeSprite { Tile = ring, Bounds = Rect(30, 30, 24, 24), ContentMask = mask, Color = Rgb(0x0000ff), Transformation = TransformationMatrix.Unit });
        s.Insert(new Quad { Bounds = Rect(40.5f, 35.25f, 60.5f, 40.75f), ContentMask = mask, Background = Rgb(0xcc3300) });
        s.Insert(new Underline { Bounds = Rect(20, 50, 120, 4), ContentMask = mask, Color = Rgb(0x00aa00), Thickness = new(2), Wavy = true });
        s.Insert(new Quad { Bounds = Rect(100, 90, 60, 40), ContentMask = mask, Background = Rgb(0x445566), CornerRadii = Corners<ScaledPixels>.All(new(8)) });
        s.Insert(new Quad { Bounds = Rect(10, 100, 70, 50), ContentMask = mask, Background = Rgb(0x112233), BorderColor = Rgb(0xffcc00), BorderWidths = Edges<ScaledPixels>.All(new(3)) });
        s.Insert(new Quad { Bounds = Rect(0, 140, 200, 20), ContentMask = mask, Background = Background.LinearGradient(90, new LinearColorStop(Rgb(0xff0000), 0), new LinearColorStop(Rgb(0x0000ff), 1)) });
    }, expectedOpaqueQuads: 2);

    [Fact]
    public void PathsWithBothFillRules() => AssertMatches(nameof(PathsWithBothFillRules), 120, 80, (s, _) =>
    {
        ContentMask<ScaledPixels> mask = Mask(120, 80);
        // A star (self-intersecting): its center is filled with nonzero, empty with even-odd.
        Vector2[] star = [new(30, 5), new(42, 70), new(5, 28), new(55, 28), new(18, 70)];
        s.InsertPath(star, [5], Rgb(0x8844cc), FillRule.NonZero, mask);
        Vector2[] shifted = Array.ConvertAll(star, p => p + new Vector2(60, 0));
        s.InsertPath(shifted, [5], Rgba(0x2288cccc), FillRule.EvenOdd, mask);
    });

    [Fact]
    public void SpritesSampleTheAtlas() => AssertMatches(nameof(SpritesSampleTheAtlas), 96, 64, (s, atlas) =>
    {
        AtlasTile ring = atlas.GetOrInsertWith(AtlasKey.ForSvg(1, new(new(24), new(24))), _ => RingCoverage(24))!.Value;
        ContentMask<ScaledPixels> mask = Mask(96, 64);
        s.Insert(new MonochromeSprite { Tile = ring, Bounds = Rect(4, 4, 24, 24), ContentMask = mask, Color = Rgb(0x000000), Transformation = TransformationMatrix.Unit });
        s.Insert(new MonochromeSprite { Tile = ring, Bounds = Rect(30.6f, 4.4f, 24, 24), ContentMask = mask, Color = Rgba(0xff000099), Transformation = TransformationMatrix.Unit });
        s.Insert(new MonochromeSprite { Tile = ring, Bounds = Rect(60, 30, 24, 24), ContentMask = Mask(12, 30, 66, 30), Color = Rgb(0x0000ff), Transformation = TransformationMatrix.Unit });
        AtlasTile image = atlas.GetOrInsertWith(AtlasKey.ForImage(9, 0), _ => Checker(16))!.Value;
        s.Insert(new PolychromeSprite { Tile = image, Bounds = Rect(4, 34, 32, 24), ContentMask = mask, Opacity = 1, CornerRadii = Corners<ScaledPixels>.All(new(4)) });
    }, maxDifferingFraction: 0.004);

    [Fact]
    public void EffectLayerBlurAndBackdrop() => AssertMatches(nameof(EffectLayerBlurAndBackdrop), 160, 100, (s, _) =>
    {
        ContentMask<ScaledPixels> mask = Mask(160, 100);
        ElementFilter blur = ElementFilter.Of(FilterFunction.Blur(new Pixels(3)));
        s.Insert(new Quad { Bounds = Rect(0, 0, 160, 100), ContentMask = mask, Background = Rgb(0xffffff) });
        s.Insert(new Quad { Bounds = Rect(70, 20, 60, 60), ContentMask = mask, Background = Background.LinearGradient(45, new LinearColorStop(Rgb(0xff8800), 0), new LinearColorStop(Rgb(0x0088ff), 1)) });
        s.PushEffect(new EffectParams(ElementFilter.Of(FilterFunction.Blur(new Pixels(2)), FilterFunction.Grayscale()), 1, mask));
        s.Insert(new Quad { Bounds = Rect(10, 20, 40, 30), ContentMask = mask, Background = Rgb(0x3366cc), CornerRadii = Corners<ScaledPixels>.All(new(6)) });
        s.PopEffect();
        s.Insert(new BackdropFilter { Bounds = Rect(90, 30, 50, 40), ContentMask = mask, Filter = blur, Scale = 1, CornerRadii = Corners<ScaledPixels>.All(new(5)) });
    }, maxDifferingFraction: 0.004);

    internal static RasterizedTile RingCoverage(int size)
    {
        var bytes = new byte[size * size];
        float c = size / 2f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float d = Vector2.Distance(new(x + 0.5f, y + 0.5f), new(c, c));
                float coverage = Math.Clamp(0.5f - MathF.Abs(d - (size * 0.35f)) + (size * 0.08f), 0, 1);
                bytes[(y * size) + x] = (byte)(coverage * 255);
            }
        }
        return new RasterizedTile(new(new(size), new(size)), bytes);
    }

    /// <summary>A premultiplied BGRA checkerboard with a translucent cell.</summary>
    private static RasterizedTile Checker(int size)
    {
        var bytes = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int i = ((y * size) + x) * 4;
                bool dark = ((x / 4) + (y / 4)) % 2 == 0;
                (byte b, byte g, byte r, byte a) = dark ? ((byte)0x40, (byte)0x20, (byte)0x10, (byte)0xff) : ((byte)0x40, (byte)0x80, (byte)0x80, (byte)0x80);
                (bytes[i], bytes[i + 1], bytes[i + 2], bytes[i + 3]) = (b, g, r, a);
            }
        }
        return new RasterizedTile(new(new(size), new(size)), bytes);
    }
}
