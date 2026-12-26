namespace Gpui.Renderer.Metal.Tests;

/// <summary>The renderer-neutral frame builder: instance arrays, draw calls in paint order, depths, the opaque pass.</summary>
public sealed class SceneInstancesTests
{
    private static Bounds<ScaledPixels> Rect(float x, float y, float w, float h) => new(new(new(x), new(y)), new(new(w), new(h)));

    private static ContentMask<ScaledPixels> Mask(float w, float h) => new(Rect(0, 0, w, h));

    private static AtlasTile Tile(uint texture, AtlasTextureKind kind, int size = 8) =>
        new(new AtlasTextureId(texture, kind), new TileId(texture), 1, new Bounds<DevicePixels>(new Point<DevicePixels>(1, 1), new Size<DevicePixels>(size, size)));

    [Fact]
    public void DrawsFollowPaintOrderWithEachKindsInstances()
    {
        var scene = new Scene();
        ContentMask<ScaledPixels> mask = Mask(100, 100);
        scene.Insert(new Quad { Bounds = Rect(0, 0, 100, 100), ContentMask = mask, Background = Rgb(0x112233) });
        scene.Insert(new Shadow { Bounds = Rect(10, 10, 30, 30), ShapeBounds = Rect(15, 15, 20, 20), ContentMask = mask, Color = Rgba(0x00000080), BlurRadius = new(3) });
        scene.Insert(new Quad { Bounds = Rect(15, 15, 20, 20), ContentMask = mask, Background = Rgb(0xff0000) });
        scene.Insert(new MonochromeSprite { Tile = Tile(7, AtlasTextureKind.Monochrome), Bounds = Rect(20, 20, 8, 8), ContentMask = mask, Color = Rgb(0xffffff), Transformation = TransformationMatrix.Unit });
        scene.Insert(new SubpixelSprite { Tile = Tile(9, AtlasTextureKind.Subpixel), Bounds = Rect(40, 20, 8, 8), ContentMask = mask, Color = Rgb(0xffffff), Transformation = TransformationMatrix.Unit });
        scene.Insert(new PolychromeSprite { Tile = Tile(8, AtlasTextureKind.Polychrome), Bounds = Rect(60, 60, 8, 8), ContentMask = mask, Opacity = 1 });
        scene.Insert(new Underline { Bounds = Rect(0, 90, 50, 2), ContentMask = mask, Color = Rgb(0x0000ff), Thickness = new(2) });
        scene.Finish();

        var instances = new SceneInstances();
        instances.Build(scene, 100, 100);

        Assert.Equal(2, instances.Quads.Count);
        Assert.Single(instances.Shadows.AsReadOnlySpan().ToArray());
        Assert.Single(instances.Underlines.AsReadOnlySpan().ToArray());
        Assert.Single(instances.PolySprites.AsReadOnlySpan().ToArray());
        // Subpixel sprites follow the monochrome ones in one array.
        Assert.Equal(2, instances.MonoSprites.Count);
        // Both quads are opaque rectangles (solid, alpha 1, no corners or border).
        Assert.Equal(2, instances.OpaqueQuads);
        Assert.Equal(1f / 4, instances.DepthScale);
        Assert.Equal(new Vector4(0, 0, 100, 100), instances.Quads[0].Bounds);

        // Every primitive is drawn exactly once, as many draws as the scene has batches.
        DrawCommand[] draws = instances.Draws.AsReadOnlySpan().ToArray();
        int batches = 0;
        foreach (PrimitiveBatch _ in scene.Batches())
        {
            batches++;
        }
        Assert.Equal(batches, draws.Length);
        Assert.Equal(7, draws.Sum(d => d.Count));

        // The subpixel draw starts after the monochrome sprites; sprite draws name their textures.
        DrawCommand subpixel = Assert.Single(draws, d => d.Kind == PrimitiveKind.SubpixelSprite);
        Assert.Equal(1, subpixel.First);
        Assert.Equal(9u, subpixel.TextureId.Index);
        Assert.Equal(7u, Assert.Single(draws, d => d.Kind == PrimitiveKind.MonochromeSprite).TextureId.Index);

        // Non-quad batches sit at the depth of the next quad painted after them (quad i is at (i + 1) * scale), above
        // the quads painted before them: the shadow follows quad 0 (depth 1/4) and shares quad 1's depth.
        float shadowDepth = Assert.Single(draws, d => d.Kind == PrimitiveKind.Shadow).Depth;
        Assert.Equal(2f / 4, shadowDepth);
        int quadsBefore = 0;
        foreach (DrawCommand draw in draws)
        {
            if (draw.Kind == PrimitiveKind.Quad)
            {
                Assert.Equal(quadsBefore, draw.First);
                quadsBefore += draw.Count;
            }
            else
            {
                Assert.Equal((quadsBefore + 1) * instances.DepthScale, draw.Depth);
            }
        }
    }

    [Fact]
    public void PathsAreBinnedAndGradientStopsCollected()
    {
        var scene = new Scene();
        ContentMask<ScaledPixels> mask = Mask(64, 64);
        Vector2[] square = [new(8, 8), new(40, 8), new(40, 40), new(8, 40)];
        scene.InsertPath(square, [4], Rgb(0x00ff00), FillRule.NonZero, mask);
        scene.Insert(new Quad
        {
            Bounds = Rect(0, 48, 64, 16),
            ContentMask = mask,
            Background = Background.LinearGradient(90, [new(Rgb(0xff0000), 0), new(Rgb(0x00ff00), 0.5f), new(Rgb(0x0000ff), 1)]),
        });
        scene.Finish();

        var instances = new SceneInstances();
        instances.Build(scene, 64, 64);

        GpuPath path = Assert.Single(instances.Paths.AsReadOnlySpan().ToArray());
        // Bands: (first band, band count, first row, rows per band); the square's rows 8..40 plus a row of margin.
        Assert.True(path.Bands.Y > 0);
        Assert.Equal((uint)instances.Binning.Bands.Count, path.Bands.X + path.Bands.Y);
        Assert.True(instances.Binning.Edges.Count >= 2);
        // A three-stop gradient: two vectors per stop, and the quad points at its first stop.
        Assert.Equal(6, instances.GradientStops.Count);
        Assert.Equal(new UInt4(0, 0, 3, 0), instances.Quads[0].Extra);
        Assert.Equal(0, instances.OpaqueQuads);
    }

    [Fact]
    public void EffectLayersAndBackdropsArePlannedAsTheVulkanRendererDoes()
    {
        var scene = new Scene();
        ContentMask<ScaledPixels> mask = Mask(100, 60);
        scene.Insert(new Quad { Bounds = Rect(0, 0, 100, 60), ContentMask = mask, Background = Rgb(0x223344) });
        scene.PushEffect(new EffectParams(ElementFilter.Of(FilterFunction.Blur(Px(2)), FilterFunction.Grayscale()), 1, mask));
        scene.Insert(new Quad { Bounds = Rect(10, 10, 30.5f, 20), ContentMask = mask, Background = Rgb(0xff0000) });
        scene.Insert(new BackdropFilter { Bounds = Rect(12, 12, 8, 8), ContentMask = mask, Filter = ElementFilter.Of(FilterFunction.Invert(1)), Scale = 1 });
        scene.PopEffect();
        scene.Insert(new BackdropFilter { Bounds = Rect(50, 10, 40, 40), ContentMask = mask, Filter = ElementFilter.Of(FilterFunction.Blur(Px(1))), Scale = 1 });
        scene.Finish();

        var instances = new SceneInstances();
        instances.Build(scene, 100, 60);

        Assert.True(instances.HasEffects);
        // Effects reorder what's drawn: no opaque pass.
        Assert.Equal(0, instances.OpaqueQuads);
        // The root and the layer's content.
        Assert.Equal(2, instances.Scenes.Count);
        Assert.Equal([-1], instances.MaskScenes.AsReadOnlySpan().ToArray());
        // The layer's slot: its bounds in whole pixels (the blur widens them), first in the results texture.
        EffectSlot layer = Assert.Single(instances.LayerSlots.AsReadOnlySpan().ToArray());
        Assert.Equal((0, 0), (layer.ResultX, layer.ResultY));
        Assert.False(layer.IsEmpty);
        // Backdrops: the root's, then the layer content's, each with its filter; shelves left to right.
        Assert.Equal(2, instances.BackdropSlots.Count);
        Assert.Equal(FilterFunctionKind.Invert, instances.BackdropFilters[1].Filter!.Functions[0].Kind);
        EffectSlot rootBackdrop = instances.BackdropSlots[0];
        Assert.Equal((50, 10, 40, 40), (rootBackdrop.X, rootBackdrop.Y, rootBackdrop.Width, rootBackdrop.Height));
        Assert.True(instances.ResultsHeight >= 40);
        // Filter parameters: the layer's blur weights and grayscale matrix, then the backdrops' (blur, invert matrix).
        Assert.Equal(layer.ParamOffset + (2 * ElementFilter.BlurExtent(2)) + 1 + 20, rootBackdrop.ParamOffset);
        Assert.Equal(rootBackdrop.ParamOffset + (2 * ElementFilter.BlurExtent(1)) + 1, instances.BackdropSlots[1].ParamOffset);
        Assert.Equal(instances.BackdropSlots[1].ParamOffset + 20, instances.FilterParams.Count);

        DrawCommand[] root = instances.Draws.AsReadOnlySpan().Slice(instances.Scenes[0].First, instances.Scenes[0].Count).ToArray();
        DrawCommand composite = Assert.Single(root, d => d.Kind == PrimitiveKind.Effect);
        GpuPolySprite sprite = instances.PolySprites[composite.First];
        // The composite samples the layer's slot of the results texture over the slot's pixels.
        Assert.Equal(new Vector4(layer.ResultX, layer.ResultY, layer.Width, layer.Height), sprite.Tile);
        Assert.Equal(new Vector4(layer.X, layer.Y, layer.Width, layer.Height), sprite.Bounds);
        DrawCommand backdrop = Assert.Single(root, d => d.Kind == PrimitiveKind.Backdrop);
        Assert.Equal(0, backdrop.Backdrop);
        Assert.Equal(new Vector4(50, 10, 40, 40), instances.PolySprites[backdrop.First].Bounds);
        DrawCommand[] content = instances.Draws.AsReadOnlySpan().Slice(instances.Scenes[1].First, instances.Scenes[1].Count).ToArray();
        Assert.Equal(1, Assert.Single(content, d => d.Kind == PrimitiveKind.Backdrop).Backdrop);
        // The layer's quad follows the root's in the shared array.
        Assert.Equal(1, Assert.Single(content, d => d.Kind == PrimitiveKind.Quad).First);
    }

    [Fact]
    public void RebuildingReusesTheLists()
    {
        var scene = new Scene();
        scene.Insert(new Quad { Bounds = Rect(0, 0, 10, 10), ContentMask = Mask(10, 10), Background = Rgb(0xff0000) });
        scene.Finish();
        var instances = new SceneInstances();
        instances.Build(scene, 10, 10);
        instances.Build(scene, 10, 10);
        long before = GC.GetAllocatedBytesForCurrentThread();
        instances.Build(scene, 10, 10);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Single(instances.Quads.AsReadOnlySpan().ToArray());
        Assert.Single(instances.Draws.AsReadOnlySpan().ToArray());
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void OpaqueRectanglesCoverAWholePixel()
    {
        static bool Opaque(Quad quad)
        {
            GpuQuad gpu = default;
            GpuConvert.Write(quad, ref gpu);
            return SceneInstances.IsOpaqueRectangle(gpu, 100, 100);
        }
        ContentMask<ScaledPixels> mask = Mask(100, 100);
        Assert.True(Opaque(new Quad { Bounds = Rect(10.5f, 10.5f, 2, 2), ContentMask = mask, Background = Rgb(0xff0000) }));
        Assert.False(Opaque(new Quad { Bounds = Rect(10.5f, 10.5f, 1, 1), ContentMask = mask, Background = Rgb(0xff0000) }));
        Assert.False(Opaque(new Quad { Bounds = Rect(10, 10, 20, 20), ContentMask = mask, Background = Rgba(0xff0000fe) }));
        Assert.False(Opaque(new Quad { Bounds = Rect(150, 10, 20, 20), ContentMask = Mask(200, 100), Background = Rgb(0xff0000) }));
        Assert.Equal(1f, SceneInstances.DepthScaleFor(0));
        Assert.Equal(1f / 16, SceneInstances.DepthScaleFor(8));
    }
}
