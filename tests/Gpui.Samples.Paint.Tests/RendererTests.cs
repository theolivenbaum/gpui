namespace Gpui.Samples.Paint.Tests;

public class RendererTests
{
    private static readonly Bounds<Pixels> Clip = new(new Point<Pixels>(Px(0), Px(0)), new Size<Pixels>(Px(600), Px(600)));

    private static void Refresh(CanvasRenderer renderer, Document document, float zoom = 1) =>
        renderer.Refresh(1, document, zoom, new Point<Pixels>(Px(0), Px(0)), Clip, pixelGrid: false, dark: false);

    [Fact]
    public void RedrawingATileWritesOnlyTheDirtyRectIntoTheSameImage()
    {
        CanvasRenderer renderer = new();
        Document document = new(600, 600);
        Refresh(renderer, document);
        Assert.Equal(9, renderer.TileCount);
        Assert.Equal(9, renderer.ImagesCreated);
        RenderImage image = renderer.TileImage(1, 1)!;
        int version = image.PixelVersion(0);
        long pixels = renderer.PixelsRendered;

        document.Pixels[300, 300] = PaintColor.Black.Premultiplied;
        document.MarkDirty(new PixelRect(300, 300, 1, 1));
        Refresh(renderer, document);

        Assert.Same(image, renderer.TileImage(1, 1));
        Assert.Equal(version + 1, image.PixelVersion(0));
        // The dot and a device pixel around it, not the 65,536 of the tile.
        Assert.InRange(renderer.PixelsRendered - pixels, 1, 16);
        uint shown = BitConverter.ToUInt32(image.Bytes(0)!, ((44 * CanvasRenderer.TileSize) + 44) * 4);
        Assert.Equal(PaintColor.Black.Premultiplied, shown);
        Assert.Equal(9, renderer.ImagesCreated);
    }

    [Fact]
    public void RedrawingATileAllocatesNothingInSteadyState()
    {
        CanvasRenderer renderer = new();
        Document document = new(600, 600);
        Refresh(renderer, document);
        void Dot(int x)
        {
            document.Pixels[x, 300] = PaintColor.Black.Premultiplied;
            document.MarkDirty(new PixelRect(x, 300, 4, 4));
            Refresh(renderer, document);
        }
        // Warm up (the first change of an image sets up its change history).
        for (int i = 0; i < 3; i++)
        {
            Dot(280 + i);
        }
        int rendered = renderer.TilesRendered;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++)
        {
            Dot(290 + i);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.Equal(rendered + 20, renderer.TilesRendered);
    }

    [Fact]
    public void AZoomChangeRendersTheVisibleTilesWholeAndReusesImages()
    {
        CanvasRenderer renderer = new();
        Document document = new(600, 600);
        Refresh(renderer, document);
        long pixels = renderer.PixelsRendered;
        Refresh(renderer, document, zoom: 0.5f);
        // 300 × 300 device pixels now: two by two tiles, rendered whole; the other five images wait in the pool.
        Assert.Equal(4, renderer.TileCount);
        Assert.Equal(4L * CanvasRenderer.TileSize * CanvasRenderer.TileSize, renderer.PixelsRendered - pixels);
        Refresh(renderer, document);
        Assert.Equal(9, renderer.TileCount);
        Assert.Equal(9, renderer.ImagesCreated);
    }
}
