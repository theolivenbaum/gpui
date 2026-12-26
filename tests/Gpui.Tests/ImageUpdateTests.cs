using Gpui.Renderer.Software;

namespace Gpui.Tests;

/// <summary>
/// In-place pixel updates of a <see cref="RenderImage"/> (<see cref="RenderImage.WritePixels"/>): the window re-uploads only
/// the changed region into the atlas tile it already holds, instead of a new image per change.
/// </summary>
public sealed class ImageUpdateTests
{
    private sealed class FuncView(Func<IIntoElement> render) : IRender<FuncView>
    {
        public IIntoElement Render(Window window, Context<FuncView> cx) => render();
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

    private static Bounds<DevicePixels> Rect(int x, int y, int w, int h) => new(new Point<DevicePixels>(x, y), new Size<DevicePixels>(w, h));

    private static (TestWindowHandle<FuncView> Window, SoftwareRenderer Renderer) Open(RenderImage image)
    {
        var cx = new TestAppContext(0);
        var renderer = new SoftwareRenderer { ClearColor = 0xFFFFFFFF };
        TestWindowHandle<FuncView> window = cx.OpenWindow((_, app) => app.New(() => new FuncView(() => Div().Child(Img(image)))), new Size<Pixels>(64, 64));
        window.PlatformWindow.SpriteAtlas = renderer.Atlas;
        window.Refresh();
        return (window, renderer);
    }

    private static Framebuffer Rasterize(TestWindowHandle<FuncView> window, SoftwareRenderer renderer)
    {
        var fb = new Framebuffer();
        fb.Resize(64, 64);
        renderer.Draw(window.Scene, fb);
        return fb;
    }

    private static void Redraw(TestWindowHandle<FuncView> window)
    {
        window.Window.Refresh();
        window.DrawIfDirty();
    }

    [Fact]
    public void WritePixelsCopiesTheRegionAndBumpsTheVersion()
    {
        RenderImage image = RenderImage.FromBgra(4, 4, Solid(4, 4, 0xFF000000));
        Assert.Equal(0, image.PixelVersion(0));
        image.WritePixels(0, Rect(1, 2, 2, 1), Solid(2, 1, 0xFFFFFFFF), 8);
        Assert.Equal(1, image.PixelVersion(0));
        byte[] bytes = image.Bytes(0)!;
        uint At(int x, int y) => BitConverter.ToUInt32(bytes, ((y * 4) + x) * 4);
        Assert.Equal(0xFFFFFFFFu, At(1, 2));
        Assert.Equal(0xFFFFFFFFu, At(2, 2));
        Assert.Equal(0xFF000000u, At(0, 2));
        Assert.Equal(0xFF000000u, At(1, 1));
        // Clipped to the frame: only the inside part is written, from the matching source offset.
        image.WritePixels(0, Rect(3, 3, 2, 2), Solid(2, 2, 0xFF0000FF), 8);
        Assert.Equal(0xFF0000FFu, At(3, 3));
        Assert.True(image.ChangedSince(0, 1, out Bounds<DevicePixels> clipped));
        Assert.Equal(Rect(3, 3, 1, 1), clipped);
        Assert.Throws<ArgumentOutOfRangeException>(() => image.MarkPixelsChanged(1));
    }

    [Fact]
    public void ChangesAreMergedAndFallBackToTheWholeFrame()
    {
        RenderImage image = RenderImage.FromBgra(64, 64, new byte[64 * 64 * 4]);
        image.MarkPixelsChanged(0, Rect(0, 0, 4, 4));
        image.MarkPixelsChanged(0, Rect(10, 10, 2, 2));
        Assert.False(image.ChangedSince(0, 2, out _));
        Assert.True(image.ChangedSince(0, 0, out Bounds<DevicePixels> both));
        Assert.Equal(Rect(0, 0, 12, 12), both);
        Assert.True(image.ChangedSince(0, 1, out Bounds<DevicePixels> last));
        Assert.Equal(Rect(10, 10, 2, 2), last);
        for (int i = 0; i < RenderImage.ChangeHistory; i++)
        {
            image.MarkPixelsChanged(0, Rect(20, 20, 1, 1));
        }
        // A reader further behind than the remembered changes gets the whole frame.
        Assert.True(image.ChangedSince(0, 1, out Bounds<DevicePixels> all));
        Assert.Equal(Rect(0, 0, 64, 64), all);
    }

    [Fact]
    public void VectorImagesCannotBeUpdated()
    {
        var image = new RenderImage([new Imaging.ImageFrame(1, 1, new byte[4], TimeSpan.Zero)])
        {
            Svg = Svg.SvgDocument.Parse("<svg xmlns='http://www.w3.org/2000/svg' width='1' height='1'/>"),
        };
        Assert.Throws<InvalidOperationException>(() => image.MarkPixelsChanged(0));
    }

    [Fact]
    public void UpdatedPixelsAppearInTheNextFrameInTheSameTile()
    {
        RenderImage image = RenderImage.FromBgra(16, 16, Solid(16, 16, 0xFFFF0000));
        (var window, SoftwareRenderer renderer) = Open(image);
        AtlasTile before = Assert.Single(window.Scene.PolychromeSprites.AsSpan().ToArray()).Tile;
        Assert.Equal(0xFFFF0000u, Rasterize(window, renderer).GetPixel(5, 5));
        long uploaded = renderer.Atlas.BytesUploaded;

        image.WritePixels(0, Rect(4, 4, 3, 2), Solid(3, 2, 0xFF00FF00), 12);
        Redraw(window);

        AtlasTile after = Assert.Single(window.Scene.PolychromeSprites.AsSpan().ToArray()).Tile;
        Assert.Equal(before, after);
        Framebuffer fb = Rasterize(window, renderer);
        Assert.Equal(0xFF00FF00u, fb.GetPixel(5, 5));
        Assert.Equal(0xFFFF0000u, fb.GetPixel(3, 5));
        Assert.Equal(0xFFFF0000u, fb.GetPixel(5, 7));
        // Only the 3 × 2 region went into the atlas.
        Assert.Equal(3 * 2 * 4, renderer.Atlas.BytesUploaded - uploaded);

        // Nothing changed: nothing uploaded.
        uploaded = renderer.Atlas.BytesUploaded;
        Redraw(window);
        Assert.Equal(uploaded, renderer.Atlas.BytesUploaded);
    }

    [Fact]
    public void ChangesBetweenFramesAreUploadedTogether()
    {
        RenderImage image = RenderImage.FromBgra(16, 16, Solid(16, 16, 0xFF000000));
        var cx = new TestAppContext(0);
        var atlas = new TestAtlas();
        TestWindowHandle<FuncView> window = cx.OpenWindow((_, app) => app.New(() => new FuncView(() => Div().Child(Img(image)))), new Size<Pixels>(64, 64));
        window.PlatformWindow.SpriteAtlas = atlas;
        window.Refresh();
        image.MarkPixelsChanged(0, Rect(0, 0, 2, 2));
        image.MarkPixelsChanged(0, Rect(6, 6, 2, 2));
        Redraw(window);
        Assert.Equal([(AtlasKey.ForImage(image.Id.Value, 0), Rect(0, 0, 8, 8))], atlas.Updates);
    }

    [Fact]
    public void AnImagePaintedBeforeItsFirstChangeIsUpdatedToo()
    {
        RenderImage image = RenderImage.FromBgra(16, 16, Solid(16, 16, 0xFFFF0000));
        (var window, SoftwareRenderer renderer) = Open(image);
        // The tile was built at version 0; the change after it must still be uploaded.
        image.WritePixels(0, Rect(0, 0, 16, 16), Solid(16, 16, 0xFF0000FF), 64);
        Redraw(window);
        Assert.Equal(0xFF0000FFu, Rasterize(window, renderer).GetPixel(8, 8));
        image.WritePixels(0, Rect(8, 8, 1, 1), Solid(1, 1, 0xFFFFFF00), 4);
        Redraw(window);
        Assert.Equal(0xFFFFFF00u, Rasterize(window, renderer).GetPixel(8, 8));
    }

    [Fact]
    public void SteadyStateUpdatesDoNotAllocate()
    {
        var renderer = new SoftwareRenderer { ClearColor = 0xFFFFFFFF };
        RenderImage image = RenderImage.FromBgra(64, 64, Solid(64, 64, 0xFF000000));
        AtlasKey key = AtlasKey.ForImage(image.Id.Value, 0);
        AtlasTile tile = renderer.Atlas.GetOrInsertWith(key, _ => new RasterizedTile(image.Size(0), image.Bytes(0)!))!.Value;
        var scene = new Scene();
        scene.Insert(new PolychromeSprite
        {
            Tile = tile,
            Bounds = new(default, new(new(64), new(64))),
            ContentMask = new ContentMask<ScaledPixels>(new(default, new(new(64), new(64)))),
            Opacity = 1,
        });
        scene.Finish();
        var fb = new Framebuffer();
        fb.Resize(64, 64);
        byte[] patch = Solid(8, 8, 0xFF00FF00);
        void Update(int i)
        {
            var region = Rect(i % 56, (i * 3) % 56, 8, 8);
            image.WritePixels(0, region, patch, 32);
            Assert.True(image.ChangedSince(0, image.PixelVersion(0) - 1, out Bounds<DevicePixels> changed));
            int start = ((changed.Origin.Y.Value * 64) + changed.Origin.X.Value) * 4;
            Assert.True(renderer.Atlas.UpdateTile(key, changed, image.Bytes(0).AsSpan(start), 64 * 4));
            renderer.Draw(scene, fb);
        }
        Update(0);
        Update(1);
        long allocated = long.MaxValue;
        for (int attempt = 0; attempt < 5 && allocated != 0; attempt++)
        {
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10; i++)
            {
                Update(i);
            }
            allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        }
        Assert.Equal(0, allocated);
        Assert.Equal(0xFF00FF00u, fb.GetPixel(9 % 56 + 1, (27 % 56) + 1));
    }

    [Fact]
    public void DroppingAnImageFreesItsTileForReuse()
    {
        var atlas = new SoftwareAtlas();
        AtlasTile first = atlas.GetOrInsertWith(AtlasKey.ForImage(1, 0), _ => new RasterizedTile(new(new(256), new(256)), Solid(256, 256, 0xFFFF0000)))!.Value;
        atlas.Remove(AtlasKey.ForImage(1, 0));
        AtlasTile second = atlas.GetOrInsertWith(AtlasKey.ForImage(2, 0), _ => new RasterizedTile(new(new(256), new(256)), Solid(256, 256, 0xFF0000FF)))!.Value;
        // The freed slot is handed to the next tile of its size instead of growing the atlas.
        Assert.Equal(first.Bounds, second.Bounds);
        Assert.Equal(first.TextureId, second.TextureId);
        Assert.Single(atlas.Textures);
        // The slot was cleared: its padding doesn't keep the old pixels.
        AtlasTexture texture = atlas.Texture(second.TextureId);
        int x = second.Bounds.Origin.X.Value, y = second.Bounds.Origin.Y.Value;
        Assert.Equal(0u, texture.Bgra![((y - 1) * texture.Size) + x]);
        Assert.Equal(0xFF0000FFu, texture.Bgra![(y * texture.Size) + x]);
    }

    [Fact]
    public void WindowDropImageFreesTheTile()
    {
        RenderImage image = RenderImage.FromBgra(16, 16, Solid(16, 16, 0xFFFF0000));
        (var window, SoftwareRenderer renderer) = Open(image);
        AtlasTile tile = Assert.Single(window.Scene.PolychromeSprites.AsSpan().ToArray()).Tile;
        image.MarkPixelsChanged(0);
        window.Window.DropImage(image);
        // The slot goes to the next tile of its size.
        AtlasTile next = renderer.Atlas.GetOrInsertWith(AtlasKey.ForImage(999_999, 0), _ => new RasterizedTile(new(new(16), new(16)), Solid(16, 16, 0)))!.Value;
        Assert.Equal(tile.Bounds, next.Bounds);
    }
}
