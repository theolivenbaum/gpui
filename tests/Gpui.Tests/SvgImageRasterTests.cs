using Gpui.Svg;
using static Gpui.Elements;

namespace Gpui.Tests;

/// <summary>
/// Vector images are rasterized again at the size they're painted at (Rust's
/// <c>rasterize_for_paint</c> and the SVG tests in <c>img.rs</c>/<c>svg_renderer.rs</c>).
/// </summary>
public sealed class SvgImageRasterTests
{
    private sealed class FuncView(Func<IIntoElement> render) : IRender<FuncView>
    {
        public Func<IIntoElement> RenderFn { get; set; } = render;

        public IIntoElement Render(Window window, Context<FuncView> cx) => RenderFn();
    }

    private static RenderImage TestSvgImage() => ImageLoading.RenderSvg(
        SvgDocument.Parse("""<svg xmlns="http://www.w3.org/2000/svg" width="24" height="24"><rect x="4" y="4" width="16" height="16" fill="#f00"/></svg>"""),
        ImageLoading.SvgImageScale);

    private static TestWindowHandle<FuncView> Open(Func<IIntoElement> render, float scale = 1, int size = 200)
    {
        var cx = new TestAppContext(0);
        TestWindowHandle<FuncView> window = cx.OpenWindow((_, app) => app.New(() => new FuncView(render)), new Size<Pixels>(size, size));
        window.PlatformWindow.ScaleFactor = scale;
        window.Refresh();
        return window;
    }

    private static IIntoElement Images(RenderImage image, params float[] sizes) =>
        Div().Flex().Children(sizes.Select(s => (IIntoElement)Img(image).W(Px(s)).H(Px(s)).ObjectFit(ObjectFit.Fill)));

    // Upstream 16d3468 (#929): object-fit uses the size an SVG is displayed at (24 px), not its raster (48 px).
    [Theory]
    [InlineData(ObjectFit.None, 0f, 1f)]
    [InlineData(ObjectFit.ScaleDown, 3f, 1f)]
    [InlineData(ObjectFit.None, 0f, 2f)]
    [InlineData(ObjectFit.ScaleDown, 3f, 2f)]
    public void SvgImageObjectFitUsesTheDisplaySize(ObjectFit fit, float origin, float scale)
    {
        RenderImage image = TestSvgImage();
        Assert.Equal(new Size<DevicePixels>(48, 48), image.Size(0));
        var window = Open(() => Img(image).Size(Px(30)).ObjectFit(fit), scale);
        window.Refresh();
        PolychromeSprite sprite = window.Scene.PolychromeSprites.AsSpan()[^1];
        Assert.Equal(new Bounds<ScaledPixels>(new(new(origin * scale), new(origin * scale)), new(new(24 * scale), new(24 * scale))), sprite.Bounds);
    }

    [Fact]
    public void SvgRasterAveragesColorsByCoverage()
    {
        // Red and blue each cover a quarter of the one pixel; the rest is transparent.
        var document = SvgDocument.Parse("""<svg xmlns="http://www.w3.org/2000/svg" width="2" height="2"><rect width="1" height="1" fill="#ff0000"/><rect x="1" width="1" height="1" fill="#0000ff"/></svg>""");
        byte[] pixel = ImageLoading.SvgRasterForPaint(document, new Size<DevicePixels>(1, 1)).Bytes;
        // An even mix of red and blue at half alpha, not darkened by the transparent half. The port's
        // atlas takes premultiplied BGRA (Rust's straight 128, 0, 128, 128).
        Assert.Equal(128, pixel[3]);
        Assert.InRange(pixel[0] * 255 / pixel[3], 127, 129);
        Assert.Equal(0, pixel[1]);
        Assert.InRange(pixel[2] * 255 / pixel[3], 127, 129);
    }

    [Fact]
    public void WideSvgSupersamplesWithinThePixelBudget()
    {
        var document = SvgDocument.Parse("""<svg xmlns="http://www.w3.org/2000/svg" width="512" height="128"><rect width=".5" height=".5"/><rect x=".5" y=".5" width=".5" height=".5"/></svg>""");
        RasterizedTile tile = ImageLoading.SvgRasterForPaint(document, new Size<DevicePixels>(512, 128));
        Assert.Equal(new Size<DevicePixels>(512, 128), tile.Size);
        Assert.Equal(128, tile.Bytes[3]);
    }

    [Fact]
    public void LargeSvgRasterHasTheRequestedSize()
    {
        // Large rasters skip supersampling, so they take a different path than icons.
        var document = SvgDocument.Parse("""<svg xmlns="http://www.w3.org/2000/svg" width="2" height="2"><rect width="1" height="2" fill="#ff0000"/></svg>""");
        RasterizedTile tile = ImageLoading.SvgRasterForPaint(document, new Size<DevicePixels>(257, 300));
        Assert.Equal(new Size<DevicePixels>(257, 300), tile.Size);
        Assert.Equal([0, 0, 255, 255], tile.Bytes[..4]);
    }

    [Theory]
    [InlineData(1, 10_000, 1, 8192)]
    [InlineData(10_000, 1, 8192, 1)]
    [InlineData(5120, 5120, 4096, 4096)] // at most 4096² pixels
    [InlineData(40, 30, 40, 30)]
    public void PaintRasterSizeCapsPixelsAndSides(int width, int height, int expectedWidth, int expectedHeight) =>
        Assert.Equal(new Size<DevicePixels>(expectedWidth, expectedHeight), ImageLoading.SvgPaintRasterSize(new Size<DevicePixels>(width, height), int.MaxValue));

    [Fact]
    public void VectorImagesKeepTheirDocumentAndRasterImagesDont()
    {
        Assert.NotNull(TestSvgImage().Svg);
        Assert.Null(RenderImage.FromBgra(1, 1, [0, 0, 0, 255]).Svg);
    }

    [Fact]
    public void SvgImageIsRasterizedAtEachPaintSize()
    {
        RenderImage image = TestSvgImage(); // a 48×48 bitmap for layout
        float[] sizes = [12, 13, 14, 15, 16, 17, 18, 19, 20];
        foreach (float scale in new[] { 1f, 2f })
        {
            TestWindowHandle<FuncView> window = Open(() => Images(image, sizes), scale);
            PolychromeSprite[] first = window.Scene.PolychromeSprites.AsSpan().ToArray();
            Assert.Equal(sizes.Length, first.Length);
            foreach (PolychromeSprite sprite in first)
            {
                Assert.Equal(new Size<DevicePixels>((int)sprite.Bounds.Size.Width.Value, (int)sprite.Bounds.Size.Height.Value), sprite.Tile.Bounds.Size);
            }
            window.Refresh();
            Assert.Equal(first.Select(s => s.Tile), window.Scene.PolychromeSprites.AsSpan().ToArray().Select(s => s.Tile));
        }
    }

    [Fact]
    public void LargeSvgRasterCapsPixelsWithoutChangingLayout()
    {
        RenderImage image = TestSvgImage();
        TestWindowHandle<FuncView> window = Open(() => Images(image, 1280), scale: 4, size: 1300);
        PolychromeSprite sprite = window.Scene.PolychromeSprites.AsSpan()[0];
        Assert.Equal(5120, sprite.Bounds.Size.Width.Value);
        Assert.Equal(new Size<DevicePixels>(4096, 4096), sprite.Tile.Bounds.Size);
    }

    [Fact]
    public void DroppingSvgImageDropsItsPaintedRasters()
    {
        RenderImage image = TestSvgImage();
        TestWindowHandle<FuncView> window = Open(() => Images(image, 40));
        var atlas = (TestAtlas)window.PlatformWindow.SpriteAtlas;
        AtlasKey key = AtlasKey.ForSvgImage(image.Id.Value, new Size<DevicePixels>(40, 40));
        Assert.True(atlas.Contains(key));
        window.Window.DropImage(image);
        Assert.False(atlas.Contains(key));
    }

    [Fact]
    public void ClippedSvgImageIsCroppedAtItsSnappedEdges()
    {
        RenderImage image = TestSvgImage();
        // A square image centered in and clipped by a shorter box, as ObjectFit.Cover does.
        TestWindowHandle<FuncView> window = Open(() => Div().Child(Img(image).W(Px(20)).H(Px(13)).ObjectFit(ObjectFit.Cover)), scale: 1.5f);
        PolychromeSprite sprite = Assert.Single(window.Scene.PolychromeSprites.AsSpan().ToArray());
        // The image is 30×30 device pixels, shifted up by 5.25 px → snapped; the visible part is 30×19.5 → 20 rows.
        Assert.Equal((int)sprite.Bounds.Size.Width.Value, sprite.Tile.Bounds.Size.Width.Value);
        Assert.Equal((int)sprite.Bounds.Size.Height.Value, sprite.Tile.Bounds.Size.Height.Value);
    }

    private const string Gif = "data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw==";

    private static int Alpha(byte[] bgra) => bgra.Where((_, i) => i % 4 == 3).Max();

    [Fact]
    public void SvgImagesOnlyResolveInlineDataByDefault()
    {
        // Rust's svg_images_only_resolve_inline_data: parse_svg ignores file references.
        string Document(string href) => $"""<svg xmlns="http://www.w3.org/2000/svg" width="10" height="10"><image href="{href}" width="10" height="10"/></svg>""";
        string file = Path.Combine(Path.GetTempPath(), $"gpui-svg-{Guid.NewGuid():N}.gif");
        File.WriteAllBytes(file, Convert.FromBase64String(Gif[(Gif.IndexOf(',') + 1)..]));
        try
        {
            Assert.True(Alpha(SvgDocument.Parse(Document(Gif)).RenderBgra(10, 10)) > 0);
            Assert.Equal(0, Alpha(SvgDocument.Parse(Document(file)).RenderBgra(10, 10)));
            // Loaded from a path, relative files resolve next to the document (Rust's load_svg).
            var options = new SvgOptions { ImageResolver = new SvgFileImages(Path.GetDirectoryName(file)!) };
            Assert.True(Alpha(SvgDocument.Parse(Document(Path.GetFileName(file)), options).RenderBgra(10, 10)) > 0);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData($"""<g opacity=".8"><image width="8" height="8" href="{Gif}"/></g>""")]
    [InlineData($"""<defs><mask id="c"><image width="8" height="8" href="{Gif}"/></mask></defs><rect width="8" height="8" mask="url(#c)"/>""")]
    public void SvgWithEmbeddedBitmapReusesTheLoadedFrame(string content)
    {
        RenderImage image = ImageLoading.RenderSvg(SvgDocument.Parse($"""<svg xmlns="http://www.w3.org/2000/svg" width="8" height="8">{content}</svg>"""), 1);
        Assert.Null(image.Svg);
        TestWindowHandle<FuncView> window = Open(() => Images(image, 32, 64));
        PolychromeSprite[] sprites = window.Scene.PolychromeSprites.AsSpan().ToArray();
        Assert.Equal(2, sprites.Length);
        Assert.Equal(image.Size(0), sprites[0].Tile.Bounds.Size);
        Assert.Equal(sprites[0].Tile, sprites[1].Tile);
    }
}
