using System.Runtime.CompilerServices;
using Gpui.Text;
using HarfBuzz.Collection;
using static Gpui.Renderer.Vulkan.Tests.RenderComparison;

namespace Gpui.Renderer.Vulkan.Tests;

public sealed class RendererBehaviorTests(VulkanFixture fixture, ITestOutputHelper output)
{
    private readonly RenderComparison _compare = new(fixture, output);

    [Fact]
    public void ReportsDeviceAndValidation()
    {
        VulkanDevice device = fixture.Require();
        output.WriteLine($"device: {device.DeviceName} ({device.DeviceType}), validation: {device.ValidationEnabled}, swapchain: {device.SupportsSwapchain}");
        output.WriteLine($"instance extensions: {string.Join(", ", device.InstanceExtensions)}");
        foreach (string message in device.ValidationMessages)
        {
            output.WriteLine(message);
        }
        Assert.False(string.IsNullOrEmpty(device.DeviceName));
    }

    [Fact]
    public void InstanceStructsMatchShaderLayout()
    {
        // Sizes of the std430 structs in Shaders/common.glsl: vec4/uvec4 members only, no padding.
        Assert.Equal(GpuQuad.Size, Unsafe.SizeOf<GpuQuad>());
        Assert.Equal(GpuShadow.Size, Unsafe.SizeOf<GpuShadow>());
        Assert.Equal(GpuUnderline.Size, Unsafe.SizeOf<GpuUnderline>());
        Assert.Equal(GpuMonoSprite.Size, Unsafe.SizeOf<GpuMonoSprite>());
        Assert.Equal(GpuPolySprite.Size, Unsafe.SizeOf<GpuPolySprite>());
        Assert.Equal(GpuPath.Size, Unsafe.SizeOf<GpuPath>());
        // The push constants: viewport, subpixel BGR, batch depth, depth scale, quad count, padding (common.glsl Globals).
        Assert.Equal(32, Unsafe.SizeOf<GpuGlobals>());
        Assert.Equal(GpuGlobals.DepthOffset, (uint)System.Runtime.InteropServices.Marshal.OffsetOf<GpuGlobals>(nameof(GpuGlobals.Depth)));
    }

    private static OpenTypeTextSystem PlexOnly()
    {
        var fonts = new FontCollection();
        fonts.AddFile(Path.Combine(System.AppContext.BaseDirectory, "Fonts", "IBMPlexSans-Regular.ttf"));
        return new OpenTypeTextSystem(fonts);
    }

    private sealed class Labels : IRender<Labels>
    {
        public IIntoElement Render(Window window, Context<Labels> cx) =>
            Div().Flex().FlexCol().Size(Px(240)).Bg(White()).TextColor(Black()).FontFamily("IBM Plex Sans")
                .Child(Div().TextSize(Px(20)).Child("Hello, Vulkan!"))
                .Child(Div().TextSize(Px(13)).TextColor(Rgb(0x0055aa)).Child("The quick brown fox jumps over the lazy dog."))
                .Child(Div().TextSize(Px(16)).Underline().Child("underlined"));
    }

    [Fact]
    public void GlyphSpritesFromRealFont()
    {
        // The same window is painted once per atlas: glyph tiles are rasterized into each renderer's atlas.
        var cx = new TestAppContext(0, PlexOnly());
        var window = cx.OpenWindow((_, app) => app.New(() => new Labels()), new Size<Pixels>(240, 90));
        DiffStats stats = _compare.AssertMatchesScene(nameof(GlyphSpritesFromRealFont), 240, 90, atlas =>
        {
            window.PlatformWindow.SpriteAtlas = atlas;
            window.Window.Refresh();
            window.Window.Draw();
            Scene painted = window.Scene;
            Assert.True(painted.MonochromeSprites.Count > 30, $"only {painted.MonochromeSprites.Count} glyphs");
            return painted;
        }, tolerance: 1, maxDifferingFraction: 0);
        Assert.Equal(0, stats.Differing);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SubpixelGlyphsBlendPerChannelLikeSoftware(bool bgr)
    {
        // Dual-source blending (GPUI's subpixel_sprites pipeline) gives each channel its own coverage, as the software
        // renderer computes it; lavapipe has dualSrcBlend.
        Assert.SkipUnless(_compare.Renderer.SupportsSubpixelRendering, "the device lacks dualSrcBlend");
        var cx = new TestAppContext(0, PlexOnly());
        cx.Update(app => app.TextRenderingMode = TextRenderingMode.Subpixel);
        var window = cx.OpenWindow((_, app) => app.New(() => new Labels()), new Size<Pixels>(240, 90));
        window.PlatformWindow.IsSubpixelRenderingSupported = true;
        DiffStats stats = _compare.AssertMatchesScene(nameof(SubpixelGlyphsBlendPerChannelLikeSoftware) + (bgr ? "Bgr" : "Rgb"), 240, 90, atlas =>
        {
            window.PlatformWindow.SpriteAtlas = atlas;
            window.Window.Refresh();
            window.Window.Draw();
            Scene painted = window.Scene;
            Assert.True(painted.SubpixelSprites.Count > 30, $"only {painted.SubpixelSprites.Count} subpixel glyphs");
            Assert.Equal(0, painted.MonochromeSprites.Count);
            return painted;
        }, tolerance: 1, maxDifferingFraction: 0, subpixelBgr: bgr);
        Assert.Equal(0, stats.Differing);

        // The text has color fringes: some pixels' red and blue differ (grayscale text never does on black/white).
        var software = new SoftwareRenderer { SubpixelLayoutIsBgr = bgr };
        window.PlatformWindow.SpriteAtlas = software.Atlas;
        window.Window.Refresh();
        window.Window.Draw();
        var colored = new Framebuffer();
        colored.Resize(240, 90);
        software.Draw(window.Scene, colored);
        int fringes = 0;
        foreach (uint pixel in colored.Pixels)
        {
            fringes += ((pixel >> 16) & 0xFF) != (pixel & 0xFF) ? 1 : 0;
        }
        Assert.True(fringes > 50, $"only {fringes} pixels with color fringes");
    }

    [Fact]
    public void TransformedMonochromeSpritesSampleTheAtlas()
    {
        // Both renderers sample the tile through the sprite's matrix: a translation, then a rotation
        // and scale about the sprite's center (bilinear filtering, so allow a small difference).
        _compare.AssertMatches(nameof(TransformedMonochromeSpritesSampleTheAtlas), 96, 48, (s, atlas) =>
        {
            AtlasTile ring = atlas.GetOrInsertWith(AtlasKey.ForSvg(3, new(new(24), new(24))), _ => PixelParityTests.RingCoverage(24))!.Value;
            s.Insert(new MonochromeSprite
            {
                Tile = ring,
                Bounds = Rect(4, 8, 24, 24),
                ContentMask = Mask(96, 48),
                Color = Rgb(0x000000),
                Transformation = TransformationMatrix.Translation(26, 0),
            });
            TransformationMatrix spin = TransformationMatrix.Translation(70, 20)
                .Compose(TransformationMatrix.Rotation(new Radians(0.6f)))
                .Compose(TransformationMatrix.Scaling(1.3f, 0.8f))
                .Compose(TransformationMatrix.Translation(-70, -20));
            s.Insert(new MonochromeSprite { Tile = ring, Bounds = Rect(58, 8, 24, 24), ContentMask = Mask(96, 48), Color = Rgb(0x2244aa), Transformation = spin });
        }, tolerance: 8, maxDifferingFraction: 0.01);
    }

    [Fact]
    public void UntransformedSpritesWithLargerTilesScaleDown()
    {
        // SVG masks rasterize at 2×: a 24 px tile drawn into 12 px bounds must shrink, not draw 1:1.
        _compare.AssertMatches(nameof(UntransformedSpritesWithLargerTilesScaleDown), 48, 32, (s, atlas) =>
        {
            AtlasTile ring = atlas.GetOrInsertWith(AtlasKey.ForSvg(4, new(new(24), new(24))), _ => PixelParityTests.RingCoverage(24))!.Value;
            s.Insert(new MonochromeSprite { Tile = ring, Bounds = Rect(4, 4, 12, 12), ContentMask = Mask(48, 32), Color = Rgb(0x000000), Transformation = TransformationMatrix.Unit });
        }, tolerance: 3, maxDifferingFraction: 0);
    }

    [Fact]
    public void EvictedAtlasTexturesAreSkippedNotSampled()
    {
        fixture.Require();
        {
            using var renderer = new VulkanRenderer(fixture.Device!);
            AtlasTile tile = renderer.Atlas.GetOrInsertWith(AtlasKey.ForImage(9, 0), _ => PixelParityTests.Checker(8, 8))!.Value;
            var scene = new Scene();
            scene.Insert(new PolychromeSprite { Tile = tile, Bounds = Rect(0, 0, 16, 16), ContentMask = Mask(16, 16), Opacity = 1 });
            scene.Finish();
            var fb = new Framebuffer();
            fb.Resize(16, 16);
            renderer.Draw(scene, fb);
            Assert.NotEqual(0xFFFFFFFFu, fb.GetPixel(4, 4));

            // After eviction the scene still refers to the old texture id: the batch must miss.
            renderer.Atlas.Clear();
            Assert.Equal(0, renderer.Atlas.TextureCount);
            renderer.Draw(scene, fb);
            Assert.All(fb.Pixels.ToArray(), p => Assert.Equal(0xFFFFFFFFu, p));

            // A new tile gets a new texture id, never the evicted one.
            AtlasTile again = renderer.Atlas.GetOrInsertWith(AtlasKey.ForImage(9, 0), _ => PixelParityTests.Checker(8, 8))!.Value;
            Assert.NotEqual(tile.TextureId, again.TextureId);
        }
        fixture.AssertNoValidationErrors();
    }

    [Fact]
    public void TargetResizesAndBuffersGrow()
    {
        fixture.Require();
        foreach ((int w, int h, int count) in new[] { (40, 30, 10), (200, 150, 3000), (17, 9, 1) })
        {
            _compare.AssertMatches($"Resize{w}x{h}", w, h, (s, _) =>
            {
                for (int i = 0; i < count; i++)
                {
                    s.Insert(new Quad { Bounds = Rect(i % w, i * 7 % h, 3, 2), ContentMask = Mask(w, h), Background = Hsla(i % 13 / 13f, 1, 0.5f, 0.5f) });
                }
            });
        }
    }

    [Fact]
    public void SteadyStateFramesDoNotAllocate()
    {
        fixture.Require();
        {
            using var renderer = new VulkanRenderer(fixture.Device!);
            AtlasTile glyph = renderer.Atlas.GetOrInsertWith(AtlasKey.ForSvg(5, new(new(10), new(10))), _ => PixelParityTests.RingCoverage(10))!.Value;
            var scene = new Scene();
            for (int i = 0; i < 200; i++)
            {
                scene.Insert(new Quad { Bounds = Rect(i % 50, i % 40, 8, 8), ContentMask = Mask(64, 64), Background = Rgb(0x112233), CornerRadii = Corners<ScaledPixels>.All(new(2)) });
                scene.Insert(new MonochromeSprite { Tile = glyph, Bounds = Rect(i % 54, i % 30, 10, 10), ContentMask = Mask(64, 64), Color = Black(), Transformation = TransformationMatrix.Unit });
                if (i % 20 == 0)
                {
                    // Paths are binned into row bands every frame, into reused buffers.
                    using var tri = new PathBuilder();
                    tri.MoveTo(new(new(i % 40), new(i % 30))).LineTo(new(new((i % 40) + 20), new((i % 30) + 4))).LineTo(new(new((i % 40) + 6), new((i % 30) + 25))).Close();
                    scene.InsertPath(tri.Vertices.AsReadOnlySpan(), tri.ContourEnds.AsReadOnlySpan(), Rgba(0x9900ccaa), FillRule.NonZero, Mask(64, 64));
                }
            }
            scene.Finish();
            var fb = new Framebuffer();
            fb.Resize(64, 64);
            renderer.Draw(scene, fb);
            renderer.Draw(scene, fb);
            // One-time runtime allocations (tiered JIT recompiling a hot method, a thread's first pool
            // bucket) can land in any single window, so a steady state is any window that allocates nothing.
            long allocated = long.MaxValue;
            for (int attempt = 0; attempt < 5 && allocated != 0; attempt++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 10; i++)
                {
                    renderer.Draw(scene, fb);
                }
                allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            }
            Assert.Equal(0, allocated);
        }
    }

    // Port-only: effect layers, masks, backdrop filters, tiled sprites and conic gradients reuse their images and buffers.
    [Fact]
    public void SteadyStateEffectFramesDoNotAllocate()
    {
        fixture.Require();
        using var renderer = new VulkanRenderer(fixture.Device!);
        Scene scene = EffectScene(renderer.Atlas);
        var fb = new Framebuffer();
        fb.Resize(96, 64);
        renderer.Draw(scene, fb);
        renderer.Draw(scene, fb);
        long allocated = long.MaxValue;
        for (int attempt = 0; attempt < 5 && allocated != 0; attempt++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10; i++)
            {
                renderer.Draw(scene, fb);
            }
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Assert.Equal(0, allocated);
        fixture.AssertNoValidationErrors();
    }

    internal static Scene EffectScene(IPlatformAtlas atlas)
    {
        AtlasTile tile = atlas.GetOrInsertWith(AtlasKey.ForImage(9, 0), _ => PixelParityTests.Checker(8, 6))!.Value;
        ContentMask<ScaledPixels> all = Mask(96, 64);
        var scene = new Scene();
        scene.Insert(new Quad { Bounds = Rect(0, 0, 96, 64), ContentMask = all, Background = Background.ConicGradient(20, [new LinearColorStop(Rgb(0xff0000), float.NaN), new LinearColorStop(Rgb(0x0000ff), float.NaN)]) });
        scene.Insert(new PolychromeSprite { Tile = tile, Bounds = Rect(4, 4, 40, 30), ContentMask = all, Opacity = 1, Tiling = new(4, 4, 8, 6, 10, 6, SpriteTilingFlags.RepeatX | SpriteTilingFlags.RepeatY) });
        scene.PushEffect(new EffectParams(ElementFilter.Of(FilterFunction.Blur(Px(2)), FilterFunction.Grayscale(), FilterFunction.DropShadow(new Point<Pixels>(2, 2), Px(1), Rgb(0x000000))), 1, all));
        scene.Insert(new Quad { Bounds = Rect(50, 10, 30, 30), ContentMask = all, Background = Rgb(0x22aa88) });
        scene.BeginEffectMask();
        scene.Insert(new Quad { Bounds = Rect(40, 0, 56, 64), ContentMask = all, Background = Rgba(0x00000080) });
        scene.EndEffectMask();
        scene.PopEffect();
        scene.Insert(new BackdropFilter { Bounds = Rect(10, 30, 40, 30), ContentMask = all, Filter = ElementFilter.Of(FilterFunction.Blur(Px(3))), Scale = 1 });
        scene.Finish();
        return scene;
    }

    private static RasterizedTile SolidTile(int w, int h, uint bgra)
    {
        var bytes = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++)
        {
            BitConverter.TryWriteBytes(bytes.AsSpan(i * 4), bgra);
        }
        return new RasterizedTile(new(new(w), new(h)), bytes);
    }

    private static Bounds<DevicePixels> DeviceRect(int x, int y, int w, int h) => new(new Point<DevicePixels>(x, y), new Size<DevicePixels>(w, h));

    private static Scene SpriteScene(AtlasTile tile, float w, float h)
    {
        var scene = new Scene();
        scene.Insert(new PolychromeSprite { Tile = tile, Bounds = Rect(0, 0, w, h), ContentMask = Mask(w, h), Opacity = 1 });
        scene.Finish();
        return scene;
    }

    [Fact]
    public void UpdatedTileRegionIsUploadedAloneAndShowsInTheNextFrame()
    {
        fixture.Require();
        {
            using var renderer = new VulkanRenderer(fixture.Device!);
            AtlasKey key = AtlasKey.ForImage(21, 0);
            AtlasTile tile = renderer.Atlas.GetOrInsertWith(key, _ => SolidTile(32, 32, 0xFFFF0000))!.Value;
            Scene scene = SpriteScene(tile, 32, 32);
            var fb = new Framebuffer();
            fb.Resize(32, 32);
            renderer.Draw(scene, fb);
            Assert.Equal(0xFFFF0000u, fb.GetPixel(10, 10));

            long uploaded = renderer.Atlas.BytesUploaded;
            byte[] green = SolidTile(4, 3, 0xFF00FF00).Bytes;
            Assert.True(renderer.Atlas.UpdateTile(key, DeviceRect(8, 9, 4, 3), green, 16));
            Assert.Equal(4 * 3 * 4, renderer.Atlas.BytesUploaded - uploaded);
            // Outside the tile, or for a key with no tile: refused, nothing queued.
            Assert.False(renderer.Atlas.UpdateTile(key, DeviceRect(30, 30, 4, 4), new byte[64], 16));
            Assert.False(renderer.Atlas.UpdateTile(AtlasKey.ForImage(22, 0), DeviceRect(0, 0, 1, 1), new byte[4], 4));
            Assert.Equal(4 * 3 * 4, renderer.Atlas.BytesUploaded - uploaded);

            renderer.Draw(scene, fb);
            Assert.Equal(0xFF00FF00u, fb.GetPixel(9, 10));
            Assert.Equal(0xFF00FF00u, fb.GetPixel(11, 11));
            Assert.Equal(0xFFFF0000u, fb.GetPixel(7, 10));
            Assert.Equal(0xFFFF0000u, fb.GetPixel(9, 12));
        }
        fixture.AssertNoValidationErrors();
    }

    [Fact]
    public void RemovedTilesFreeTheirSlotForTheNextTile()
    {
        fixture.Require();
        {
            using var renderer = new VulkanRenderer(fixture.Device!);
            AtlasTile red = renderer.Atlas.GetOrInsertWith(AtlasKey.ForImage(31, 0), _ => SolidTile(16, 16, 0xFFFF0000))!.Value;
            var fb = new Framebuffer();
            fb.Resize(16, 16);
            renderer.Draw(SpriteScene(red, 16, 16), fb);
            renderer.Atlas.Remove(AtlasKey.ForImage(31, 0));
            AtlasTile blue = renderer.Atlas.GetOrInsertWith(AtlasKey.ForImage(32, 0), _ => SolidTile(12, 12, 0xFF0000FF))!.Value;
            Assert.Equal(red.TextureId, blue.TextureId);
            Assert.Equal(red.Bounds.Origin, blue.Bounds.Origin);
            Assert.Equal(1, renderer.Atlas.TextureCount);
            // Sample the new tile with its padding: the old red pixels there were cleared.
            AtlasTile padded = blue with { Bounds = DeviceRect(blue.Bounds.Origin.X.Value - 1, blue.Bounds.Origin.Y.Value - 1, 14, 14) };
            fb.Resize(14, 14);
            renderer.Draw(SpriteScene(padded, 14, 14), fb);
            Assert.Equal(0xFFFFFFFFu, fb.GetPixel(0, 0));
            Assert.Equal(0xFFFFFFFFu, fb.GetPixel(13, 7));
            Assert.Equal(0xFF0000FFu, fb.GetPixel(1, 1));
            Assert.Equal(0xFF0000FFu, fb.GetPixel(12, 12));
        }
        fixture.AssertNoValidationErrors();
    }

    [Fact]
    public void SteadyStateTileUpdatesDoNotAllocate()
    {
        fixture.Require();
        {
            using var renderer = new VulkanRenderer(fixture.Device!);
            AtlasKey key = AtlasKey.ForImage(41, 0);
            RasterizedTile source = SolidTile(64, 64, 0xFF000000);
            AtlasTile tile = renderer.Atlas.GetOrInsertWith(key, _ => source)!.Value;
            Scene scene = SpriteScene(tile, 64, 64);
            var fb = new Framebuffer();
            fb.Resize(64, 64);
            byte[] patch = SolidTile(8, 8, 0xFF00FF00).Bytes;
            void Update(int i)
            {
                Assert.True(renderer.Atlas.UpdateTile(key, DeviceRect(i * 5 % 56, i * 3 % 56, 8, 8), patch, 32));
                renderer.Draw(scene, fb);
            }
            Update(0);
            Update(1);
            long allocated = long.MaxValue;
            for (int attempt = 0; attempt < 5 && allocated != 0; attempt++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 10; i++)
                {
                    Update(i);
                }
                allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            }
            Assert.Equal(0, allocated);
            Assert.Equal(0xFF00FF00u, fb.GetPixel((9 * 5 % 56) + 1, (9 * 3 % 56) + 1));
        }
        fixture.AssertNoValidationErrors();
    }
}
