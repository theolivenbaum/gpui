namespace Gpui.Tests;

/// <summary>Draw orders, layers and batching of <see cref="Scene"/> (GPUI's <c>scene.rs</c> tests and more).</summary>
public class SceneTests
{
    [Fact]
    public void UntransformedClipMatchesBoundsIntersect()
    {
        // The scene's clip spells out Bounds.Intersect on floats; it must agree bit for bit,
        // including NaN, infinities, signed zeros and negative sizes.
        float[] values = [float.NaN, float.NegativeInfinity, -5f, -1f, -0f, 0f, 0.5f, 1f, 3f, float.PositiveInfinity];
        var rng = new Random(7);
        float V() => values[rng.Next(values.Length)];
        for (int i = 0; i < 50_000; i++)
        {
            var bounds = new Bounds<ScaledPixels>(new(new(V()), new(V())), new(new(V()), new(V())));
            var mask = new ContentMask<ScaledPixels>(new(new(new(V()), new(V())), new(new(V()), new(V()))));
            Bounds<ScaledPixels> expected = bounds.Intersect(mask.Bounds);
            bool visible = Scene.TryClipUntransformed(bounds, mask, out Bounds<ScaledPixels> clipped);
            Assert.Equal(!expected.IsEmpty, visible);
            Assert.Equal(Bits(expected), Bits(clipped));
        }

        static (int, int, int, int) Bits(Bounds<ScaledPixels> b) => (
            BitConverter.SingleToInt32Bits(b.Origin.X.Value), BitConverter.SingleToInt32Bits(b.Origin.Y.Value),
            BitConverter.SingleToInt32Bits(b.Size.Width.Value), BitConverter.SingleToInt32Bits(b.Size.Height.Value));
    }

    private static Bounds<ScaledPixels> Square(float x, float y = 0) => new(new(new(x), new(y)), new(new(10), new(10)));

    private static Quad QuadAt(float x, float y = 0) => new() { Bounds = Square(x, y), ContentMask = new(Square(x, y)), Background = Hsla.Black };

    private static Underline UnderlineAt(float x, float y = 0) => new()
    {
        WaveThickness = new(1),
        Bounds = Square(x, y),
        ContentMask = new(Square(x, y)),
        Thickness = new(1),
    };

    private static List<string> BatchLabels(Scene scene)
    {
        scene.Finish();
        var labels = new List<string>();
        foreach (PrimitiveBatch batch in scene.Batches())
        {
            string kind = batch.Kind switch
            {
                PrimitiveKind.Shadow => "shadows",
                PrimitiveKind.Quad => "quads",
                PrimitiveKind.Path => "paths",
                PrimitiveKind.Underline => "underlines",
                PrimitiveKind.MonochromeSprite => "monochrome sprites",
                PrimitiveKind.SubpixelSprite => "subpixel sprites",
                PrimitiveKind.PolychromeSprite => "polychrome sprites",
                PrimitiveKind.Effect => "effects",
                PrimitiveKind.Backdrop => "backdrops",
            };
            labels.Add($"{kind} ({batch.Count})");
        }
        return labels;
    }

    private static uint[] QuadOrders(Scene scene) => [.. scene.Quads.AsSpan().ToArray().Select(q => q.Order.Value)];

    [Fact]
    public void NonOverlappingPrimitivesShareADrawOrderAndBatch()
    {
        var scene = new Scene();
        scene.Insert(QuadAt(0));
        scene.Insert(UnderlineAt(20));
        scene.Insert(QuadAt(40));
        scene.Insert(UnderlineAt(60));
        scene.Insert(QuadAt(80));
        Assert.Equal(["quads (3)", "underlines (2)"], BatchLabels(scene));
        Assert.Equal([1u, 1u, 1u], QuadOrders(scene));
        Assert.All(scene.Underlines.AsSpan().ToArray(), u => Assert.Equal(1u, u.Order.Value));
    }

    [Fact]
    public void OverlappingPrimitivesKeepPaintOrder()
    {
        var scene = new Scene();
        scene.Insert(QuadAt(0));
        // An underline may be drawn after a quad at the same order, since underlines draw after quads.
        scene.Insert(UnderlineAt(5));
        // A quad over the underline can't share its order: quads draw before underlines.
        scene.Insert(QuadAt(8));
        // A quad beside everything goes back to the first order.
        scene.Insert(QuadAt(40));
        Assert.Equal([1u, 2u, 1u], QuadOrders(scene));
        Assert.Equal(["quads (2)", "underlines (1)", "quads (1)"], BatchLabels(scene));
        Assert.Equal([1u, 1u, 2u], QuadOrders(scene));
        Assert.Equal(1u, scene.Underlines[0].Order.Value);
    }

    [Fact]
    public void SameKindOverlapsShareAnOrderInPaintOrder()
    {
        var scene = new Scene();
        scene.Insert(QuadAt(0) with { Background = Rgb(0xff0000) });
        scene.Insert(QuadAt(5) with { Background = Rgb(0x00ff00) });
        scene.Insert(QuadAt(8) with { Background = Rgb(0x0000ff) });
        Assert.Equal(["quads (3)"], BatchLabels(scene));
        Assert.Equal([1u, 1u, 1u], QuadOrders(scene));
        Assert.Equal([Square(0), Square(5), Square(8)], scene.Quads.AsSpan().ToArray().Select(q => q.Bounds));
    }

    [Fact]
    public void ClippedPrimitivesAreDropped()
    {
        var scene = new Scene();
        scene.Insert(QuadAt(0) with { ContentMask = new(Square(100)) });
        scene.Insert(UnderlineAt(0) with { ContentMask = new(Square(100)) });
        scene.Finish();
        Assert.Equal(0, scene.Count);
    }

    [Fact]
    public void CountsFinishedInstancesNotLayerCommandsOrBatches()
    {
        var scene = new Scene();
        scene.PushLayer();
        scene.Insert(QuadAt(0));
        scene.Insert(QuadAt(100));
        scene.Insert(UnderlineAt(200));
        scene.PopLayer();
        scene.Finish();
        Assert.Equal(2, scene.Quads.Count);
        Assert.Equal(1, scene.Underlines.Count);
        Assert.Equal(3, scene.Count);
        scene.Clear();
        Assert.Equal(0, scene.Count);
    }

    [Fact]
    public void LayersAreDrawnInPaintOrder()
    {
        // A quad painted after a layer goes above it.
        var scene = new Scene();
        scene.Insert(QuadAt(0));
        scene.PushLayer();
        scene.Insert(UnderlineAt(0));
        scene.Insert(UnderlineAt(5));
        scene.PopLayer();
        scene.Insert(QuadAt(5));
        Assert.Equal(["quads (1)", "underlines (2)", "quads (1)"], BatchLabels(scene));

        // A layer goes above the layer painted before it.
        scene = new Scene();
        scene.PushLayer();
        scene.Insert(UnderlineAt(0));
        scene.PopLayer();
        scene.PushLayer();
        scene.Insert(QuadAt(5));
        scene.PopLayer();
        Assert.Equal(["underlines (1)", "quads (1)"], BatchLabels(scene));
    }

    [Fact]
    public void NestedLayersAreDrawnAboveTheirParents()
    {
        // A layer has one draw order, so what it paints after a nested layer still goes below
        // that layer.
        var scene = new Scene();
        scene.PushLayer();
        scene.Insert(UnderlineAt(0));
        scene.PushLayer();
        scene.Insert(QuadAt(5));
        scene.PopLayer();
        scene.Insert(UnderlineAt(5));
        scene.PopLayer();
        Assert.Equal(["underlines (2)", "quads (1)"], BatchLabels(scene));

        // The same holds when the nested layer shares its parent's order.
        scene = new Scene();
        scene.PushLayer();
        scene.Insert(QuadAt(0));
        scene.PushLayer();
        scene.Insert(QuadAt(5));
        scene.PopLayer();
        scene.Insert(QuadAt(8));
        scene.PopLayer();
        Assert.Equal(["quads (3)"], BatchLabels(scene));
        Assert.Equal([Square(0), Square(8), Square(5)], scene.Quads.AsSpan().ToArray().Select(q => q.Bounds));

        // A layer goes above the layers nested in the layer before it.
        scene = new Scene();
        scene.PushLayer();
        scene.PushLayer();
        scene.Insert(UnderlineAt(0));
        scene.PopLayer();
        scene.PopLayer();
        scene.PushLayer();
        scene.Insert(QuadAt(5));
        scene.PopLayer();
        Assert.Equal(["underlines (1)", "quads (1)"], BatchLabels(scene));
    }

    [Fact]
    public void ALayerTakesOneOrderForItsUnionBounds()
    {
        var scene = new Scene();
        scene.Insert(QuadAt(50));
        scene.PushLayer();
        // Neither quad overlaps the first, but the layer's union (0..110) does.
        scene.Insert(QuadAt(0));
        scene.Insert(QuadAt(100));
        scene.PopLayer();
        scene.Finish();
        // Quads at an overlapped quad's order may share it (same kind, drawn in list order).
        Assert.Equal([1u, 1u, 1u], QuadOrders(scene));
        Assert.Equal([Square(50), Square(0), Square(100)], scene.Quads.AsSpan().ToArray().Select(q => q.Bounds));
    }

    /// <summary>
    /// Whatever orders the tree assigns, drawing the batches in sequence must draw every pair of
    /// overlapping primitives in the order they were painted.
    /// </summary>
    [Fact]
    public void BatchesDrawOverlappingPrimitivesInPaintOrder()
    {
        for (int seed = 0; seed < 50; seed++)
        {
            var rng = new Random(seed);
            var scene = new Scene();
            var mask = new ContentMask<ScaledPixels>(new(default, new(new(400), new(400))));
            var painted = new List<(PrimitiveKind Kind, Bounds<ScaledPixels> Bounds)>();
            int count = rng.Next(1, 200);
            for (int i = 0; i < count; i++)
            {
                var bounds = new Bounds<ScaledPixels>(new(new(rng.Next(380)), new(rng.Next(380))), new(new(rng.Next(1, 60)), new(rng.Next(1, 60))));
                // Each primitive's paint index is stored in a field the scene doesn't read.
                var tag = new Hsla(i, 0, 0, 1);
                var tile = new AtlasTile(new AtlasTextureId((uint)rng.Next(3), AtlasTextureKind.Monochrome), new TileId(0), 0, default);
                var kind = (PrimitiveKind)rng.Next(7);
                switch (kind)
                {
                    case PrimitiveKind.Shadow: scene.Insert(new Shadow { Bounds = bounds, ContentMask = mask, Color = tag }); break;
                    case PrimitiveKind.Quad: scene.Insert(new Quad { Bounds = bounds, ContentMask = mask, BorderColor = tag }); break;
                    case PrimitiveKind.Path:
                        System.Numerics.Vector2 o = new(bounds.Origin.X.Value, bounds.Origin.Y.Value);
                        System.Numerics.Vector2 s = new(bounds.Size.Width.Value, bounds.Size.Height.Value);
                        scene.InsertPath([o, o + new System.Numerics.Vector2(s.X, 0), o + s, new(i, -1)], [4], tag, FillRule.NonZero, mask);
                        // Bounds come from the vertices; the last vertex encodes the paint index.
                        bounds = Bounds<ScaledPixels>.FromCorners(new(new(Math.Min(o.X, i)), new(-1)), new(new(Math.Max(o.X + s.X, i)), new(o.Y + s.Y)));
                        break;
                    case PrimitiveKind.Underline: scene.Insert(new Underline { Bounds = bounds, ContentMask = mask, Color = tag }); break;
                    case PrimitiveKind.MonochromeSprite: scene.Insert(new MonochromeSprite { Bounds = bounds, ContentMask = mask, Color = tag, Tile = tile, Transformation = TransformationMatrix.Unit }); break;
                    case PrimitiveKind.SubpixelSprite: scene.Insert(new SubpixelSprite { Bounds = bounds, ContentMask = mask, Color = tag, Tile = tile with { TextureId = tile.TextureId with { Kind = AtlasTextureKind.Subpixel } }, Transformation = TransformationMatrix.Unit }); break;
                    case PrimitiveKind.PolychromeSprite: scene.Insert(new PolychromeSprite { Bounds = bounds, ContentMask = mask, Opacity = i, Tile = tile with { TextureId = tile.TextureId with { Kind = AtlasTextureKind.Polychrome } } }); break;
                }
                painted.Add((kind, bounds.Intersect(mask.Bounds)));
            }
            scene.Finish();

            // The position at which each painted primitive is drawn.
            int[] drawn = new int[count];
            int position = 0;
            int batches = 0;
            foreach (PrimitiveBatch batch in scene.Batches())
            {
                batches++;
                for (int i = batch.Start; i < batch.Start + batch.Count; i++)
                {
                    int paintIndex = batch.Kind switch
                    {
                        PrimitiveKind.Shadow => (int)scene.Shadows[i].Color.H,
                        PrimitiveKind.Quad => (int)scene.Quads[i].BorderColor.H,
                        PrimitiveKind.Path => (int)scene.PathVertices[scene.Paths[i].VertexStart + 3].X,
                        PrimitiveKind.Underline => (int)scene.Underlines[i].Color.H,
                        PrimitiveKind.MonochromeSprite => (int)scene.MonochromeSprites[i].Color.H,
                        PrimitiveKind.SubpixelSprite => (int)scene.SubpixelSprites[i].Color.H,
                        PrimitiveKind.PolychromeSprite => (int)scene.PolychromeSprites[i].Opacity,
                        PrimitiveKind.Effect or PrimitiveKind.Backdrop => throw new InvalidOperationException("not generated"),
                    };
                    drawn[paintIndex] = position++;
                }
            }
            Assert.Equal(count, position);
            Assert.True(batches <= count);
            for (int i = 0; i < count; i++)
            {
                for (int j = i + 1; j < count; j++)
                {
                    if (painted[i].Bounds.Intersects(painted[j].Bounds))
                    {
                        Assert.True(drawn[i] < drawn[j], $"seed {seed}: {painted[i].Kind} #{i} is drawn after the {painted[j].Kind} #{j} painted over it");
                    }
                }
            }
        }
    }

    [Fact]
    public void BuildingTheSceneEveryFrameDoesNotAllocate()
    {
        var scene = new Scene();
        var mask = new ContentMask<ScaledPixels>(new(default, new(new(2000), new(2000))));
        int batches = 0;

        void BuildFrame()
        {
            scene.Clear();
            for (int i = 0; i < 1000; i++)
            {
                var bounds = new Bounds<ScaledPixels>(new(new(i % 40 * 26), new(i / 40 * 26)), new(new(24), new(24)));
                scene.Insert(new Quad { Bounds = bounds, ContentMask = mask });
                if (i % 3 == 0)
                {
                    scene.Insert(new Underline { Bounds = bounds, ContentMask = mask });
                }
                // Overlapping sprites climb in order along a row, so sorting has work to do.
                var tile = new AtlasTile(new AtlasTextureId((uint)(i % 2), AtlasTextureKind.Monochrome), new TileId(0), 0, default);
                scene.Insert(new MonochromeSprite { Bounds = bounds with { Size = new(new(30), new(10)) }, ContentMask = mask, Tile = tile, Transformation = TransformationMatrix.Unit });
                if (i % 50 == 0)
                {
                    scene.PushLayer();
                    scene.Insert(new Shadow { Bounds = bounds, ContentMask = mask });
                    scene.PushLayer();
                    scene.Insert(new Quad { Bounds = bounds, ContentMask = mask });
                    scene.PopLayer();
                    scene.PopLayer();
                }
            }
            scene.Finish();
            batches = 0;
            foreach (PrimitiveBatch _ in scene.Batches())
            {
                batches++;
            }
        }

        // Warm up: grow the page arrays and the array pools.
        for (int i = 0; i < 3; i++)
        {
            BuildFrame();
        }

        // One-time runtime allocations (tiered JIT, a thread's first ArrayPool bucket when the test
        // runner moves us to a new thread) can land in any single window, so a steady state is any
        // window that allocates nothing.
        long allocated = long.MaxValue;
        for (int attempt = 0; attempt < 5 && allocated != 0; attempt++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10; i++)
            {
                BuildFrame();
            }
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Assert.Equal(0, allocated);
        Assert.True(batches < 200, $"{batches} batches");
    }
}
