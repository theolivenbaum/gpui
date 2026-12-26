namespace Gpui.Samples.Paint.Tests;

public class PixelOpsTests
{
    [Fact]
    public void VectorRowsMatchScalarMath()
    {
        Random random = new(7);
        uint[] before = new uint[37];
        byte[] mask = new byte[37];
        for (int i = 0; i < before.Length; i++)
        {
            byte a = (byte)random.Next(256);
            before[i] = new PaintColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), a).Premultiplied;
            mask[i] = (byte)(i % 5 == 0 ? 0 : random.Next(256));
        }
        uint color = new PaintColor(200, 40, 90, 230).Premultiplied;
        uint[] painted = new uint[before.Length];
        PixelOps.PaintRow(before, mask, painted, color);
        uint[] erased = new uint[before.Length];
        PixelOps.EraseRow(before, mask, erased);
        uint[] over = (uint[])before.Clone();
        uint[] top = [.. before.Select((p, i) => PixelOps.Scale(color, mask[i]))];
        PixelOps.OverRow(top, over);
        for (int i = 0; i < before.Length; i++)
        {
            uint expected = mask[i] == 0 ? before[i] : PixelOps.Over(PixelOps.Scale(color, mask[i]), before[i]);
            Assert.Equal(expected, painted[i]);
            Assert.Equal(PixelOps.Scale(before[i], 255u - mask[i]), erased[i]);
            Assert.Equal(PixelOps.Over(top[i], before[i]), over[i]);
        }
    }

    [Fact]
    public void PremultipliedColorsRoundTrip()
    {
        PaintColor color = new(10, 200, 255, 128);
        PaintColor back = PaintColor.FromPremultiplied(color.Premultiplied);
        Assert.Equal(color.A, back.A);
        Assert.InRange(Math.Abs(color.R - back.R), 0, 2);
        Assert.InRange(Math.Abs(color.G - back.G), 0, 2);
        Assert.Equal(PaintColor.Transparent, PaintColor.FromPremultiplied(0));
        Assert.Equal(0xFFFF0000u, PaintColor.FromRgb(0xff0000).Premultiplied);
        Assert.Equal("#FF0000", PaintColor.FromRgb(0xff0000).Hex);
    }
}

public class RasterTests
{
    private static readonly PaintColor Red = PaintColor.FromRgb(0xff0000);

    private static Document Blank(int w = 40, int h = 30) => new(w, h);

    [Fact]
    public void HardSegmentCoversItsMiddleAndNothingFarAway()
    {
        Document doc = Blank();
        doc.Begin(Red);
        PixelRect changed = Raster.Segment(doc, new Vector2(5, 10.5f), new Vector2(30, 10.5f), 4, BrushTip.Hard);
        Assert.True(doc.Commit("Line"));
        Assert.Equal(Red.Premultiplied, doc.Pixels[15, 10]);
        Assert.Equal(0u, doc.Pixels[15, 20]);
        Assert.True(changed.Contains(new PixelRect(5, 9, 25, 3)));
        Assert.Equal(1, doc.History.UndoCount);
    }

    [Fact]
    public void OverlappingDabsDoNotBuildUp()
    {
        Document doc = Blank();
        PaintColor translucent = Red with { A = 128 };
        doc.Begin(translucent);
        for (int i = 0; i < 5; i++)
        {
            Raster.Segment(doc, new Vector2(20, 15), new Vector2(20.2f, 15), 6, BrushTip.Hard);
        }
        doc.Commit("Brush");
        Assert.Equal(translucent.Premultiplied, doc.Pixels[20, 15]);
    }

    [Fact]
    public void SoftBrushFadesTowardItsEdge()
    {
        Document doc = Blank();
        doc.Begin(Red);
        Raster.Segment(doc, new Vector2(20, 15), new Vector2(20, 15), 16, BrushTip.Soft);
        doc.Commit("Brush");
        uint center = doc.Pixels[19, 14] >> 24;
        uint mid = doc.Pixels[25, 14] >> 24;
        uint edge = doc.Pixels[27, 14] >> 24;
        Assert.Equal(255u, center);
        Assert.InRange(mid, 1u, 254u);
        Assert.True(edge < mid);
    }

    [Fact]
    public void PencilDrawsWholePixelsOnly()
    {
        Document doc = Blank();
        doc.Begin(Red);
        Raster.Segment(doc, new Vector2(2.5f, 2.5f), new Vector2(12.5f, 7.5f), 1, BrushTip.Pixel);
        doc.Commit("Pencil");
        int painted = 0;
        foreach (uint p in doc.Pixels.Pixels)
        {
            Assert.True(p == 0 || p == Red.Premultiplied);
            painted += p == 0 ? 0 : 1;
        }
        Assert.Equal(11, painted); // one per column of a shallow line
        Assert.Equal(Red.Premultiplied, doc.Pixels[2, 2]);
        Assert.Equal(Red.Premultiplied, doc.Pixels[12, 7]);
    }

    [Fact]
    public void RectangleOutlineIsCrispAndHollow()
    {
        Document doc = Blank();
        doc.Begin(Red);
        Raster.Rectangle(doc, new PixelRect(5, 5, 20, 10), 2, filled: false);
        doc.Commit("Rectangle");
        Assert.Equal(Red.Premultiplied, doc.Pixels[5, 5]);
        Assert.Equal(Red.Premultiplied, doc.Pixels[6, 10]);
        Assert.Equal(Red.Premultiplied, doc.Pixels[24, 14]);
        Assert.Equal(0u, doc.Pixels[7, 7]);
        Assert.Equal(0u, doc.Pixels[25, 10]);
    }

    [Fact]
    public void FilledEllipseCoversItsCenterNotItsCorners()
    {
        Document doc = Blank();
        doc.Begin(Red);
        Raster.Ellipse(doc, new PixelRect(4, 4, 30, 20), 1, filled: true);
        doc.Commit("Ellipse");
        Assert.Equal(Red.Premultiplied, doc.Pixels[19, 14]);
        Assert.Equal(0u, doc.Pixels[4, 4]);
        Assert.Equal(0u, doc.Pixels[33, 23]);
        // The ends of the axes are inside.
        Assert.Equal(Red.Premultiplied, doc.Pixels[5, 14]);
    }

    [Fact]
    public void EllipseOutlineLeavesItsInside()
    {
        Document doc = Blank();
        doc.Begin(Red);
        Raster.Ellipse(doc, new PixelRect(4, 4, 30, 20), 3, filled: false);
        doc.Commit("Ellipse");
        Assert.Equal(0u, doc.Pixels[19, 14]);
        Assert.Equal(Red.Premultiplied, doc.Pixels[5, 14]);
    }

    [Fact]
    public void FloodFillStaysInsideAnOutline()
    {
        Document doc = Blank();
        doc.Begin(PaintColor.Black);
        Raster.Rectangle(doc, new PixelRect(5, 5, 20, 15), 1, filled: false);
        doc.Commit("Rectangle");
        doc.Begin(Red);
        PixelRect filled = Raster.FloodFill(doc, 10, 10, 0);
        doc.Commit("Fill");
        Assert.Equal(new PixelRect(6, 6, 18, 13), filled);
        Assert.Equal(Red.Premultiplied, doc.Pixels[10, 10]);
        Assert.Equal(PaintColor.Black.Premultiplied, doc.Pixels[5, 5]);
        Assert.Equal(0u, doc.Pixels[1, 1]);
    }

    [Fact]
    public void FloodFillToleranceDecidesWhatCounts()
    {
        Document doc = Blank(10, 1);
        doc.Pixels.Fill(PaintColor.FromRgb(0x808080).Premultiplied);
        doc.Pixels[5, 0] = PaintColor.FromRgb(0x8a8a8a).Premultiplied;
        doc.Begin(Red);
        Raster.FloodFill(doc, 0, 0, 0);
        doc.Commit("Fill");
        Assert.Equal(Red.Premultiplied, doc.Pixels[4, 0]);
        Assert.NotEqual(Red.Premultiplied, doc.Pixels[6, 0]);
        doc.Undo();
        doc.Begin(Red);
        Raster.FloodFill(doc, 0, 0, 16);
        doc.Commit("Fill");
        Assert.Equal(Red.Premultiplied, doc.Pixels[9, 0]);
    }
}

public class DocumentTests
{
    private static readonly PaintColor Blue = PaintColor.FromRgb(0x0000ff);

    [Fact]
    public void UndoRestoresAndRedoReapplies()
    {
        Document doc = new(20, 20);
        doc.Begin(Blue);
        Raster.Segment(doc, new Vector2(2, 2), new Vector2(18, 18), 3, BrushTip.Hard);
        doc.Commit("Brush");
        Bitmap after = doc.Pixels.Clone();
        long version = doc.Version;
        Assert.True(doc.Undo());
        Assert.All(doc.Pixels.Pixels, p => Assert.Equal(0u, p));
        Assert.True(doc.Redo());
        Assert.True(doc.Pixels.SameAs(after));
        Assert.True(doc.Version > version);
        Assert.False(doc.Redo());
    }

    [Fact]
    public void ARevertedSessionRecordsNothing()
    {
        Document doc = new(20, 20);
        doc.Begin(Blue);
        Raster.Segment(doc, new Vector2(2, 2), new Vector2(18, 18), 3, BrushTip.Hard);
        doc.Revert();
        Assert.False(doc.Commit("Nothing"));
        Assert.False(doc.History.CanUndo);
        Assert.All(doc.Pixels.Pixels, p => Assert.Equal(0u, p));
    }

    [Fact]
    public void RevertClearsCoverageSoTheNextShapeStartsClean()
    {
        Document doc = new(20, 20);
        doc.Begin(Blue);
        Raster.Segment(doc, new Vector2(2, 2), new Vector2(18, 18), 3, BrushTip.Hard);
        doc.Revert();
        Raster.Segment(doc, new Vector2(2, 18), new Vector2(3, 18), 1, BrushTip.Hard);
        doc.ApplyCoverage(doc.Bounds);
        doc.Commit("Line");
        Assert.Equal(0u, doc.Pixels[10, 10]);
    }

    [Fact]
    public void DirtyRegionCoversChangesUntilTaken()
    {
        Document doc = new(50, 50);
        doc.TakeDirty();
        doc.Begin(Blue);
        Raster.Segment(doc, new Vector2(10, 10), new Vector2(10, 10), 4, BrushTip.Hard);
        PixelRect dirty = doc.TakeDirty();
        Assert.True(dirty.Contains(new PixelRect(8, 8, 4, 4)));
        Assert.True(dirty.Width < 10);
        Assert.True(doc.TakeDirty().IsEmpty);
        doc.Commit("Dot");
    }

    [Fact]
    public void ResizeKeepsTheTopLeftAndUndoesWhole()
    {
        Document doc = new(10, 10);
        doc.Pixels.Fill(Blue.Premultiplied);
        int generation = doc.Generation;
        doc.Resize(20, 5);
        Assert.Equal((20, 5), (doc.Width, doc.Height));
        Assert.Equal(Blue.Premultiplied, doc.Pixels[9, 4]);
        Assert.Equal(0u, doc.Pixels[10, 0]);
        Assert.True(doc.Generation > generation);
        doc.Undo();
        Assert.Equal((10, 10), (doc.Width, doc.Height));
        Assert.All(doc.Pixels.Pixels, p => Assert.Equal(Blue.Premultiplied, p));
        doc.Redo();
        Assert.Equal((20, 5), (doc.Width, doc.Height));
    }

    [Fact]
    public void HistoryDropsTheOldestStepsPastItsLimit()
    {
        History history = new();
        for (int i = 0; i < History.MaxSteps + 5; i++)
        {
            history.Record(new Change { Label = $"{i}", Rect = new PixelRect(0, 0, 1, 1), Before = [0], After = [1], SizeBefore = (1, 1), SizeAfter = (1, 1) });
        }
        Assert.Equal(History.MaxSteps, history.UndoCount);
        Assert.Equal($"{History.MaxSteps + 4}", history.UndoLabel);
    }
}

public class ImageCodecTests
{
    [Fact]
    public void PngRoundTripsPixelsAndAlpha()
    {
        Bitmap bitmap = new(17, 9);
        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                bitmap[x, y] = new PaintColor((byte)(x * 15), (byte)(y * 28), (byte)(x * y), (byte)(x % 3 == 0 ? 255 : 255 - (y * 20))).Premultiplied;
            }
        }
        byte[] png = ImageCodec.EncodePng(bitmap);
        Assert.Equal(0x89, png[0]);
        Bitmap? decoded = ImageCodec.Decode(png);
        Assert.NotNull(decoded);
        Assert.Equal((17, 9), (decoded.Width, decoded.Height));
        for (int i = 0; i < bitmap.Pixels.Length; i++)
        {
            PaintColor expected = PaintColor.FromPremultiplied(bitmap.Pixels[i]);
            PaintColor actual = PaintColor.FromPremultiplied(decoded.Pixels[i]);
            Assert.Equal(expected.A, actual.A);
            Assert.InRange(Math.Abs(expected.R - actual.R), 0, 2);
            Assert.InRange(Math.Abs(expected.B - actual.B), 0, 2);
        }
    }

    [Fact]
    public void GarbageIsNotAnImage() => Assert.Null(ImageCodec.Decode([1, 2, 3, 4, 5]));
}

public class ViewportTests
{
    [Fact]
    public void FitCentersTheCanvasAtMostAtActualSize()
    {
        Viewport viewport = new();
        viewport.SetSize(new Vector2(1000, 800), 400, 300);
        viewport.Fit(400, 300);
        Assert.Equal(1, viewport.Zoom);
        Assert.Equal(new Vector2(300, 250), viewport.Offset);
        viewport.Fit(4000, 3000);
        Assert.True(viewport.Zoom < 0.25f);
        Assert.Equal(500, viewport.FromCanvas(new Vector2(2000, 1500)).X, 1);
    }

    [Fact]
    public void ZoomKeepsTheAnchorStill()
    {
        Viewport viewport = new();
        viewport.SetSize(new Vector2(800, 600), 2000, 2000);
        viewport.ScrollBy(new Vector2(-300, -300), 2000, 2000);
        Vector2 anchor = new(200, 150);
        Vector2 under = viewport.ToCanvas(anchor);
        viewport.ZoomTo(viewport.Step(1), anchor, 2000, 2000);
        Assert.Equal(1.5f, viewport.Zoom);
        Vector2 after = viewport.ToCanvas(anchor);
        Assert.Equal(under.X, after.X, 2);
        Assert.Equal(under.Y, after.Y, 2);
    }

    [Fact]
    public void StepsWalkTheLevels()
    {
        Viewport viewport = new();
        Assert.Equal(2, viewport.Step(2));
        Assert.Equal(0.75f, viewport.Step(-1));
        Assert.Equal(Viewport.MaxZoom, viewport.Step(100));
    }

    [Fact]
    public void ScrollingStopsAtTheMargin()
    {
        Viewport viewport = new();
        viewport.SetSize(new Vector2(500, 500), 2000, 300);
        viewport.ScrollBy(new Vector2(10_000, 0), 2000, 300);
        Assert.Equal(Viewport.Margin, viewport.Offset.X);
        viewport.ScrollBy(new Vector2(-100_000, 0), 2000, 300);
        Assert.Equal(500 - Viewport.Margin - 2000, viewport.Offset.X);
        // The short axis stays centered.
        Assert.Equal(100, viewport.Offset.Y);
    }
}

public class ColorTests
{
    [Theory]
    [InlineData(0xff0000u)]
    [InlineData(0x3d8bd9u)]
    [InlineData(0x808080u)]
    [InlineData(0x000000u)]
    [InlineData(0xf8cf45u)]
    public void HsvRoundTrips(uint rgb)
    {
        PaintColor color = PaintColor.FromRgb(rgb);
        (float h, float s, float v) = color.ToHsv();
        Assert.Equal(color, PaintColor.FromHsv(h, s, v));
    }

    [Fact]
    public void ParsesHex()
    {
        Assert.True(PaintColor.TryParseHex("#3D8BD9", out PaintColor c));
        Assert.Equal(PaintColor.FromRgb(0x3d8bd9), c);
        Assert.True(PaintColor.TryParseHex("f80", out c));
        Assert.Equal(PaintColor.FromRgb(0xff8800), c);
        Assert.True(PaintColor.TryParseHex("#11223344", out c));
        Assert.Equal(new PaintColor(0x11, 0x22, 0x33, 0x44), c);
        Assert.False(PaintColor.TryParseHex("#12345", out _));
        Assert.False(PaintColor.TryParseHex("zzzzzz", out _));
    }
}

public class CanvasRendererTests
{
    [Fact]
    public void ShrinkingAveragesAndEnlargingRepeatsPixels()
    {
        Bitmap bitmap = new(4, 2);
        for (int x = 0; x < 4; x++)
        {
            for (int y = 0; y < 2; y++)
            {
                bitmap[x, y] = (x + y) % 2 == 0 ? 0xFF000000 : 0xFFFFFFFF;
            }
        }
        uint[] output = new uint[CanvasRenderer.TileSize * CanvasRenderer.TileSize];
        CanvasRenderer.RenderReduced(output, 0, 0, 2, 1, bitmap, 0.5f, 8, 0xFFFFFFFF, 0xFFE6E6E9);
        Assert.Equal(0xFF808080u, output[0]);
        Assert.Equal(0xFF808080u, output[1]);

        CanvasRenderer.RenderEnlarged(output, 0, 0, 12, 2, bitmap, 3, grid: false, 8, 0xFFFFFFFF, 0xFFE6E6E9);
        Assert.Equal(0xFF000000u, output[0]);
        Assert.Equal(0xFF000000u, output[2]);
        Assert.Equal(0xFFFFFFFFu, output[3]);
        // Transparent pixels show the checkerboard.
        bitmap[0, 0] = 0;
        CanvasRenderer.RenderEnlarged(output, 0, 0, 1, 1, bitmap, 1, grid: false, 8, 0xFFFFFFFF, 0xFFE6E6E9);
        Assert.Equal(0xFFFFFFFFu, output[0]);
    }
}
