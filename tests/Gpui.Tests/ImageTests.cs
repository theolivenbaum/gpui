using Gpui.Renderer.Software;
using DecodedFrame = Gpui.Imaging.ImageFrame;

namespace Gpui.Tests;

public class ImageTests
{
    private sealed class FuncView(Func<IIntoElement> render) : IRender<FuncView>
    {
        public Func<IIntoElement> RenderFn { get; set; } = render;

        public IIntoElement Render(Window window, Context<FuncView> cx) => RenderFn();
    }

    private sealed class MemoryAssets : IAssetSource
    {
        public Dictionary<string, byte[]> Files { get; } = [];

        public int Loads;

        public byte[]? Load(string path)
        {
            Interlocked.Increment(ref Loads);
            return Files.GetValueOrDefault(path);
        }

        public IReadOnlyList<string> List(string path) => [.. Files.Keys];
    }

    private static byte[] Solid(int width, int height, uint bgra)
    {
        var bytes = new byte[width * height * 4];
        for (int i = 0; i < width * height; i++)
        {
            BitConverter.TryWriteBytes(bytes.AsSpan(i * 4), bgra);
        }
        return bytes;
    }

    private static byte[] Png(int width, int height, uint argb)
    {
        var fb = new Framebuffer();
        fb.Resize(width, height);
        fb.Clear(argb);
        using var stream = new MemoryStream();
        PngWriter.Write(stream, fb);
        return stream.ToArray();
    }

    private const string SquareSvg = "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 10 10'><rect width='10' height='10'/></svg>";
    private const string WideSvg = "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 20 10'><rect width='20' height='10'/></svg>";

    private static (TestAppContext Cx, TestWindowHandle<FuncView> Window, SoftwareRenderer Renderer) Open(Func<IIntoElement> render, MemoryAssets? assets = null, int size = 100)
    {
        var cx = new TestAppContext(0);
        if (assets is not null)
        {
            cx.Update(app => app.SetAssetSource(assets));
            cx.RunFrame();
        }
        var renderer = new SoftwareRenderer { ClearColor = 0xFFFFFFFF };
        TestWindowHandle<FuncView> window = cx.OpenWindow((_, app) => app.New(() => new FuncView(render)), new Size<Pixels>(size, size));
        window.PlatformWindow.SpriteAtlas = renderer.Atlas;
        window.Refresh();
        return (cx, window, renderer);
    }

    private static Framebuffer Rasterize(TestWindowHandle<FuncView> window, SoftwareRenderer renderer, int size = 100)
    {
        var fb = new Framebuffer();
        fb.Resize(size, size);
        renderer.Draw(window.Scene, fb);
        return fb;
    }

    [Fact]
    public void RenderImageSizesToIntrinsicSizeAndPaintsItsPixels()
    {
        RenderImage image = RenderImage.FromBgra(8, 6, Solid(8, 6, 0xFFFF0000));
        (_, var window, var renderer) = Open(() => Div().Child(Img(image)));
        PolychromeSprite sprite = Assert.Single(window.Scene.PolychromeSprites.AsSpan().ToArray());
        Assert.Equal(new Bounds<ScaledPixels>(default, new(new(8), new(6))), sprite.Bounds);
        Framebuffer fb = Rasterize(window, renderer);
        Assert.Equal(0xFFFF0000u, fb.GetPixel(3, 3));
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(9, 3));
    }

    [Fact]
    public void ImageWithOneDimensionKeepsItsAspectRatio()
    {
        RenderImage image = RenderImage.FromBgra(20, 10, Solid(20, 10, 0xFF00FF00));
        (_, var window, _) = Open(() => Div().Child(Img(image).W(Px(40))));
        PolychromeSprite sprite = Assert.Single(window.Scene.PolychromeSprites.AsSpan().ToArray());
        Assert.Equal(40, sprite.Bounds.Size.Width.Value);
        Assert.Equal(20, sprite.Bounds.Size.Height.Value);
    }

    [Theory]
    [InlineData(ObjectFit.Fill, 0, 0, 100, 50)]
    [InlineData(ObjectFit.Contain, 25, 0, 50, 50)]
    [InlineData(ObjectFit.Cover, 0, -25, 100, 100)]
    [InlineData(ObjectFit.None, 0, 0, 20, 20)] // Rust keeps the unscaled image at the top left
    [InlineData(ObjectFit.ScaleDown, 40, 15, 20, 20)]
    public void ObjectFitPlacesTheImage(ObjectFit fit, float x, float y, float w, float h)
    {
        var bounds = new Bounds<Pixels>(default, new Size<Pixels>(100, 50));
        Bounds<Pixels> result = fit.GetBounds(bounds, new Size<DevicePixels>(20, 20));
        Assert.Equal(new Bounds<Pixels>(new Point<Pixels>(x, y), new Size<Pixels>(w, h)), result);
    }

    [Fact]
    public void CoverCropsTheTileToTheVisibleRegion()
    {
        RenderImage image = RenderImage.FromBgra(20, 20, Solid(20, 20, 0xFF0000FF));
        (_, var window, _) = Open(() => Div().Child(Img(image).W(Px(40)).H(Px(20)).ObjectFit(ObjectFit.Cover)));
        PolychromeSprite sprite = Assert.Single(window.Scene.PolychromeSprites.AsSpan().ToArray());
        Assert.Equal(new Bounds<ScaledPixels>(default, new(new(40), new(20))), sprite.Bounds);
        // The middle half of the 20×20 tile rows.
        Assert.Equal(20, sprite.Tile.Bounds.Size.Width.Value);
        Assert.Equal(10, sprite.Tile.Bounds.Size.Height.Value);
    }

    [Fact]
    public void RoundedImageCornersComeFromTheStyle()
    {
        RenderImage image = RenderImage.FromBgra(40, 40, Solid(40, 40, 0xFF000000));
        (_, var window, var renderer) = Open(() => Div().Child(Img(image).RoundedFull()));
        PolychromeSprite sprite = Assert.Single(window.Scene.PolychromeSprites.AsSpan().ToArray());
        Assert.Equal(20, sprite.CornerRadii.TopLeft.Value);
        Framebuffer fb = Rasterize(window, renderer);
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(0, 0));
        Assert.Equal(0xFF000000u, fb.GetPixel(20, 20));
    }

    [Fact]
    public void GrayscaleAndOpacityReachTheSprite()
    {
        RenderImage image = RenderImage.FromBgra(4, 4, Solid(4, 4, 0xFFFF0000));
        (_, var window, var renderer) = Open(() => Div().Opacity(0.5f).Child(Img(image).Grayscale()));
        PolychromeSprite sprite = Assert.Single(window.Scene.PolychromeSprites.AsSpan().ToArray());
        Assert.True(sprite.Grayscale);
        Assert.Equal(0.5f, sprite.Opacity);
        uint p = Rasterize(window, renderer).GetPixel(1, 1);
        Assert.Equal((p >> 16) & 0xFF, p & 0xFF); // gray: red == blue
    }

    [Fact]
    public void AssetImageLoadsOnTheBackgroundAndRedrawsWhenReady()
    {
        var assets = new MemoryAssets();
        assets.Files["images/red.png"] = Png(6, 4, 0xFFFF0000);
        var cx = new TestAppContext(0);
        cx.Update(app => app.SetAssetSource(assets));
        cx.RunFrame();
        var renderer = new SoftwareRenderer();
        var window = cx.OpenWindow((_, app) => app.New(() => new FuncView(() => Div().Child(Img("images/red.png")))), new Size<Pixels>(100, 100));
        window.PlatformWindow.SpriteAtlas = renderer.Atlas;
        Assert.Equal(0, window.Scene.PolychromeSprites.Count); // the first frame doesn't wait for the decode
        int frames = window.Window.FrameCount;
        cx.RunUntilParkedWithFrame();
        Assert.True(window.Window.FrameCount > frames); // the load notified the view, which redrew
        PolychromeSprite sprite = Assert.Single(window.Scene.PolychromeSprites.AsSpan().ToArray());
        Assert.Equal(6, sprite.Bounds.Size.Width.Value);
        Assert.Equal(0xFFFF0000u, Rasterize(window, renderer).GetPixel(2, 2));

        // Cached: another frame neither reloads nor waits.
        window.Refresh();
        Assert.Equal(1, assets.Loads);
        Assert.Single(window.Scene.PolychromeSprites.AsSpan().ToArray());
    }

    [Fact]
    public void ConcurrentUsesShareOneLoad()
    {
        var assets = new MemoryAssets();
        assets.Files["a.png"] = Png(2, 2, 0xFF00FF00);
        (var cx, var window, _) = Open(() => Div().Child(Img("a.png")).Child(Img("a.png")).Child(Img("a.png")), assets);
        cx.RunUntilParked();
        window.DrawIfDirty();
        Assert.Equal(3, window.Scene.PolychromeSprites.Count);
        Assert.Equal(1, assets.Loads);
    }

    [Fact]
    public void MissingImageShowsTheFallback()
    {
        (var cx, var window, _) = Open(() => Div().Child(Img("missing.png").WithFallback(() => Div().Size(Px(10)).Bg(Rgb(0x00ff00)))), new MemoryAssets());
        cx.RunUntilParked();
        window.DrawIfDirty();
        Assert.Equal(0, window.Scene.PolychromeSprites.Count);
        Assert.Equal(1, window.Scene.Quads.Count);
    }

    [Fact]
    public void CorruptImageShowsTheFallback()
    {
        var assets = new MemoryAssets();
        byte[] png = Png(4, 4, 0xFF000000);
        assets.Files["bad.png"] = png[..30];
        (var cx, var window, _) = Open(() => Div().Child(Img("bad.png").WithFallback(() => Div().Size(Px(10)).Bg(Rgb(0xff0000)))), assets);
        cx.RunUntilParked();
        window.DrawIfDirty();
        Assert.Equal(1, window.Scene.Quads.Count);
    }

    [Fact]
    public void LoadingElementAppearsOnlyAfterTheDelay()
    {
        // A custom source that never finishes loading.
        var source = new ImageSource.Custom((_, _) => null);
        (var cx, var window, _) = Open(() => Div().Child(new Img(source).WithId("img").WithLoading(() => Div().Size(Px(10)).Bg(Rgb(0x0000ff)))));
        Assert.Equal(0, window.Scene.Quads.Count);
        cx.AdvanceClock(TimeSpan.FromMilliseconds(100));
        window.DrawIfDirty();
        Assert.Equal(0, window.Scene.Quads.Count);
        cx.AdvanceClock(TimeSpan.FromMilliseconds(150));
        window.DrawIfDirty();
        Assert.Equal(1, window.Scene.Quads.Count);
    }

    [Fact]
    public void AnimatedImagesAdvanceFramesWithTheClock()
    {
        var frames = new[]
        {
            new DecodedFrame(4, 4, Solid(4, 4, 0xFFFF0000), TimeSpan.FromMilliseconds(50)),
            new DecodedFrame(4, 4, Solid(4, 4, 0xFF00FF00), TimeSpan.FromMilliseconds(50)),
            new DecodedFrame(4, 4, Solid(4, 4, 0xFF0000FF), TimeSpan.FromMilliseconds(50)),
        };
        var image = new RenderImage(frames);
        (var cx, var window, var renderer) = Open(() => Div().Child(Img(image).WithId("gif")));
        Assert.Equal(0xFFFF0000u, Rasterize(window, renderer).GetPixel(1, 1));
        Assert.True(window.Window.IsDirty); // the animation requested another frame
        cx.AdvanceClock(TimeSpan.FromMilliseconds(60));
        window.Refresh();
        Assert.Equal(0xFF00FF00u, Rasterize(window, renderer).GetPixel(1, 1));
        cx.AdvanceClock(TimeSpan.FromMilliseconds(50));
        window.Refresh();
        Assert.Equal(0xFF0000FFu, Rasterize(window, renderer).GetPixel(1, 1));
        cx.AdvanceClock(TimeSpan.FromMilliseconds(50));
        window.Refresh();
        Assert.Equal(0xFFFF0000u, Rasterize(window, renderer).GetPixel(1, 1));
    }

    [Fact]
    public void ImagesWithoutAnIdDoNotAnimate()
    {
        var image = new RenderImage([
            new DecodedFrame(2, 2, Solid(2, 2, 0xFFFF0000), TimeSpan.FromMilliseconds(10)),
            new DecodedFrame(2, 2, Solid(2, 2, 0xFF00FF00), TimeSpan.FromMilliseconds(10)),
        ]);
        (_, var window, _) = Open(() => Div().Child(Img(image)));
        Assert.False(window.Window.IsDirty);
    }

    [Fact]
    public void ZeroFrameImagePaintsNothing()
    {
        (_, var window, _) = Open(() => Div().Child(Img(new RenderImage([]))));
        Assert.Equal(0, window.Scene.PolychromeSprites.Count);
    }

    [Fact]
    public void SvgFilesLoadAsColorImages()
    {
        var assets = new MemoryAssets();
        assets.Files["logo.svg"] = "<svg xmlns='http://www.w3.org/2000/svg' width='10' height='5'><rect width='10' height='5' fill='#ff0000'/></svg>"u8.ToArray();
        (var cx, var window, var renderer) = Open(() => Div().Child(Img("logo.svg")), assets);
        cx.RunUntilParked();
        window.DrawIfDirty();
        PolychromeSprite sprite = Assert.Single(window.Scene.PolychromeSprites.AsSpan().ToArray());
        Assert.Equal(10, sprite.Bounds.Size.Width.Value); // laid out at intrinsic size
        Assert.Equal(10, sprite.Tile.Bounds.Size.Width.Value); // rasterized again at the paint size (supersampled)
        Assert.Equal(0xFFFF0000u, Rasterize(window, renderer).GetPixel(5, 2));
    }

    [Fact]
    public void RetainAllImageCacheLoadsThroughTheEntity()
    {
        var assets = new MemoryAssets();
        assets.Files["c.png"] = Png(3, 3, 0xFF123456);
        Entity<RetainAllImageCache>? cache = null;
        (var cx, var window, _) = Open(() => cache is { } c ? Div().Child(Img("c.png").ImageCache(c)) : Div(), assets);
        cache = cx.New(() => new RetainAllImageCache());
        window.Refresh();
        cx.RunUntilParked();
        window.DrawIfDirty();
        Assert.Single(window.Scene.PolychromeSprites.AsSpan().ToArray());
        Assert.Equal(1, cx.App.Read(cache.Value).Count);
        Assert.False(cx.App.AssetCache().Contains<ImageResourceLoader, Resource>(new Resource.Embedded("c.png")));
    }

    [Fact]
    public void ImageCacheElementGivesItsSubtreesImagesTheCache()
    {
        var assets = new MemoryAssets();
        assets.Files["c.png"] = Png(3, 3, 0xFF123456);
        assets.Files["d.png"] = Png(2, 2, 0xFF654321);
        Entity<RetainAllImageCache>? cache = null;
        (var cx, var window, _) = Open(() => cache is { } c
            ? Div().Child(ImageCache(c).Child(Div().Child(Img("c.png"))).Child(Img("d.png"))).Child(Img("d.png"))
            : Div(), assets);
        cache = cx.New(() => new RetainAllImageCache());
        window.Refresh();
        cx.RunUntilParked();
        window.DrawIfDirty();
        Assert.Equal(3, window.Scene.PolychromeSprites.Count);
        Assert.Equal(2, cx.App.Read(cache.Value).Count);
        // The image outside the cache element loaded through the app's asset cache.
        Assert.False(cx.App.AssetCache().Contains<ImageResourceLoader, Resource>(new Resource.Embedded("c.png")));
        Assert.True(cx.App.AssetCache().Contains<ImageResourceLoader, Resource>(new Resource.Embedded("d.png")));
    }

    [Fact]
    public void ImageCacheOnADivAndAnExplicitCacheOnTheImageWins()
    {
        var assets = new MemoryAssets();
        assets.Files["c.png"] = Png(3, 3, 0xFF123456);
        Entity<RetainAllImageCache>? outer = null;
        Entity<RetainAllImageCache>? own = null;
        (var cx, var window, _) = Open(() => outer is { } o && own is { } i
            ? Div().ImageCache(o).Child(Img("c.png").ImageCache(i))
            : Div(), assets);
        outer = cx.New(() => new RetainAllImageCache());
        own = cx.New(() => new RetainAllImageCache());
        window.Refresh();
        cx.RunUntilParked();
        window.DrawIfDirty();
        Assert.Equal(0, cx.App.Read(outer.Value).Count);
        Assert.Equal(1, cx.App.Read(own.Value).Count);
    }

    [Fact]
    public void RetainAllProviderKeepsOneCachePerElementIdAcrossFrames()
    {
        var assets = new MemoryAssets();
        assets.Files["c.png"] = Png(3, 3, 0xFF123456);
        (var cx, var window, _) = Open(() => Div().Child(ImageCache(Gpui.ImageCaches.RetainAll("images")).Child(Img("c.png"))), assets);
        cx.RunUntilParked();
        window.DrawIfDirty();
        window.Refresh();
        cx.RunUntilParked();
        window.DrawIfDirty();
        Assert.Single(window.Scene.PolychromeSprites.AsSpan().ToArray());
        Assert.Equal(1, assets.Loads);
        Assert.False(cx.App.AssetCache().Contains<ImageResourceLoader, Resource>(new Resource.Embedded("c.png")));
    }

    [Fact]
    public void RemovingAnAssetReloadsIt()
    {
        var assets = new MemoryAssets();
        assets.Files["r.png"] = Png(2, 2, 0xFF000000);
        ImageSource source = "r.png";
        (var cx, var window, _) = Open(() => Div().Child(Img(source)), assets);
        cx.RunUntilParked();
        window.DrawIfDirty();
        cx.Update(app => source.RemoveAsset(app));
        cx.RunFrame();
        window.Refresh();
        cx.RunUntilParked();
        window.DrawIfDirty();
        Assert.Equal(2, assets.Loads);
        Assert.Single(window.Scene.PolychromeSprites.AsSpan().ToArray());
    }

    [Fact]
    public void SvgPaintsAMonochromeSpriteTintedWithTheTextColor()
    {
        var assets = new MemoryAssets();
        assets.Files["icons/square.svg"] = System.Text.Encoding.UTF8.GetBytes(SquareSvg);
        (_, var window, var renderer) = Open(() => Div().P(Px(10)).Child(Elements.Svg().Path("icons/square.svg").Size(Px(16)).TextColor(Rgb(0x0000ff))), assets);
        MonochromeSprite sprite = Assert.Single(window.Scene.MonochromeSprites.AsSpan().ToArray());
        Assert.Equal(new Bounds<ScaledPixels>(new(new(10), new(10)), new(new(16), new(16))), sprite.Bounds);
        Assert.Equal(32, sprite.Tile.Bounds.Size.Width.Value); // rasterized at 2×
        Framebuffer fb = Rasterize(window, renderer);
        Assert.Equal(0xFF0000FFu, fb.GetPixel(18, 18));
        Assert.Equal(0xFF0000FFu, fb.GetPixel(10, 10));
        Assert.Equal(0xFFFFFFFFu, fb.GetPixel(26, 18));
    }

    [Fact]
    public void SvgKeepsItsAspectRatioCenteredVertically()
    {
        var assets = new MemoryAssets();
        assets.Files["wide.svg"] = System.Text.Encoding.UTF8.GetBytes(WideSvg);
        (_, var window, _) = Open(() => Div().Child(Elements.Svg().Path("wide.svg").Size(Px(20)).TextColor(Rgb(0))), assets);
        MonochromeSprite sprite = Assert.Single(window.Scene.MonochromeSprites.AsSpan().ToArray());
        Assert.Equal(new Bounds<ScaledPixels>(new(new(0), new(5)), new(new(20), new(10))), sprite.Bounds);
    }

    [Fact]
    public void SvgWithoutTextColorOrAssetPaintsNothing()
    {
        var assets = new MemoryAssets();
        assets.Files["s.svg"] = System.Text.Encoding.UTF8.GetBytes(SquareSvg);
        (_, var window, _) = Open(() => Div()
            .Child(Elements.Svg().Path("s.svg").Size(Px(16)))
            .Child(Elements.Svg().Path("missing.svg").Size(Px(16)).TextColor(Rgb(0)))
            .Child(Elements.Svg().Data("not svg"u8.ToArray()).Size(Px(16)).TextColor(Rgb(0))), assets);
        Assert.Equal(0, window.Scene.MonochromeSprites.Count);
    }

    [Fact]
    public void SvgDataIsRasterizedOncePerSize()
    {
        byte[] data = System.Text.Encoding.UTF8.GetBytes(SquareSvg);
        (_, var window, _) = Open(() => Div().Child(Elements.Svg().Data(data).Size(Px(8)).TextColor(Rgb(0))).Child(Elements.Svg().Data(data).Size(Px(8)).TextColor(Rgb(0))));
        MonochromeSprite[] sprites = window.Scene.MonochromeSprites.AsSpan().ToArray();
        Assert.Equal(2, sprites.Length);
        Assert.Equal(sprites[0].Tile, sprites[1].Tile);
    }

    [Fact]
    public void SvgTransformationProducesAMatrix()
    {
        var assets = new MemoryAssets();
        assets.Files["s.svg"] = System.Text.Encoding.UTF8.GetBytes(SquareSvg);
        (_, var window, _) = Open(() => Div().Child(Elements.Svg().Path("s.svg").Size(Px(10)).TextColor(Rgb(0)).WithTransformation(Transformation.Scale(2, 2))), assets);
        MonochromeSprite sprite = Assert.Single(window.Scene.MonochromeSprites.AsSpan().ToArray());
        Assert.Equal(2, sprite.Transformation.M00);
        Assert.Equal(-5, sprite.Transformation.Tx); // scale around the center (5, 5)
    }

    [Fact]
    public void FileSystemAssetSourceStaysInsideItsRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "gpui-assets-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "icons"));
        try
        {
            File.WriteAllText(Path.Combine(root, "icons", "a.svg"), SquareSvg);
            var source = new FileSystemAssetSource(root);
            Assert.NotNull(source.Load("icons/a.svg"));
            Assert.Null(source.Load("../secret"));
            Assert.Equal(["icons/a.svg"], source.List("icons"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void EmbeddedResourceAssetSourceFindsResourcesByPath()
    {
        var source = new EmbeddedResourceAssetSource(typeof(ImageTests).Assembly);
        Assert.NotNull(source.Load("Assets/check.svg"));
        Assert.Null(source.Load("Assets/none.svg"));
    }
}
