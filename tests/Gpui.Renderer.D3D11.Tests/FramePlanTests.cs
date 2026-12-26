using System.Numerics;
using Gpui.Renderer.Vulkan;
using Gpui.Renderer.D3D11.Interop;
using Gpui.Util.Pooling;

namespace Gpui.Renderer.D3D11.Tests;

/// <summary>
/// The device-free half of the renderer: for known scenes, the instance buffers, the opaque pass and the draws
/// (pipeline, buffer range, texture, depth, occlusion) the D3D11 executor submits.
/// </summary>
public sealed class FramePlanTests
{
    private static Bounds<ScaledPixels> Rect(float x, float y, float w, float h) => new(new(new(x), new(y)), new(new(w), new(h)));

    private static ContentMask<ScaledPixels> Mask(float w, float h) => new(Rect(0, 0, w, h));

    private static AtlasTile Tile(uint texture, AtlasTextureKind kind, int x, int y, int w, int h) =>
        new(new AtlasTextureId(texture, kind), new TileId(0), 1, new Bounds<DevicePixels>(new Point<DevicePixels>(x, y), new Size<DevicePixels>(w, h)));

    /// <summary>Six primitives, each overlapping the one before, so they keep their paint order.</summary>
    private static Scene Interleaved()
    {
        ContentMask<ScaledPixels> mask = Mask(100, 80);
        var s = new Scene();
        s.Insert(new Quad { Bounds = Rect(0, 0, 100, 80), ContentMask = mask, Background = Rgb(0xffffff) });
        s.Insert(new Shadow { Bounds = Rect(10, 10, 30, 30), ContentMask = mask, Color = Rgba(0x00000080), BlurRadius = new(4), ShapeBounds = Rect(14, 14, 22, 22) });
        s.Insert(new Quad { Bounds = Rect(20, 20, 10, 10), ContentMask = mask, Background = Rgba(0x0000ff80) });
        s.Insert(new MonochromeSprite { Tile = Tile(7, AtlasTextureKind.Monochrome, 1, 1, 8, 8), Bounds = Rect(22, 22, 8, 8), ContentMask = mask, Color = Rgb(0x000000), Transformation = TransformationMatrix.Unit });
        s.InsertPath([new(20, 20), new(40, 20), new(30, 35)], [3], Rgb(0xff0000), FillRule.NonZero, mask);
        s.Insert(new Quad { Bounds = Rect(25, 25, 30, 30), ContentMask = mask, Background = Rgb(0x00ff00) });
        s.Finish();
        return s;
    }

    [Fact]
    public void InstancesFollowTheScene()
    {
        var plan = new FramePlan();
        plan.Build(Interleaved(), 100, 80);

        Assert.Equal(3, plan.Quads.Count);
        Assert.Single(plan.Shadows.AsReadOnlySpan().ToArray());
        Assert.Single(plan.MonoSprites.AsReadOnlySpan().ToArray());
        Assert.Single(plan.Paths.AsReadOnlySpan().ToArray());
        Assert.Equal(0, plan.PolySprites.Count);
        Assert.Equal(3, plan.TotalQuads);
        // quad_depth_scale(3) = 1 / next_power_of_two(4).
        Assert.Equal(0.25f, plan.DepthScale);

        // Straight-alpha sRGB colors converted on the CPU, as the software renderer does.
        Assert.Equal(new Vector4(0, 0, 1, 128 / 255f), plan.Quads[1].Color0, new Vector4Comparer(1e-6f));
        Assert.Equal(new Vector4(20, 20, 10, 10), plan.Quads[1].Bounds);
        Assert.Equal(new Vector4(0, 0, 100, 80), plan.Quads[1].Clip);
        // An untransformed sprite of its tile's size samples texels 1:1.
        Assert.Equal(new Vector4(1, 1, 8, 8), plan.MonoSprites[0].Tile);
        Assert.Equal(1, plan.MonoSprites[0].Translation.Z);
        // The path's edges are binned into its rows (a band per row for a small path), one closed contour.
        UInt4 bands = plan.PathBandRanges[0];
        Assert.Equal(0u, bands.X);
        Assert.Equal(bands, plan.Paths[0].Bands);
        Assert.True(bands.Y > 0 && bands.W == 1, $"bands {bands}");
        Assert.Equal((int)bands.Y, plan.PathBands.Count);
        Assert.True(plan.PathEdges.Count >= 3);
    }

    [Fact]
    public void OpaqueRectanglesAndOcclusion()
    {
        var plan = new FramePlan();
        plan.Build(Interleaved(), 100, 80);
        // The white background and the green quad are opaque rectangles; the translucent blue one isn't.
        Assert.Equal(2, plan.OpaqueQuads);
        Assert.Equal(2, plan.LastOpaqueQuad);
        Assert.False(plan.HasEffects);

        BatchDraw[] draws = plan.Draws(0).ToArray();
        BatchDraw[] expected =
        [
            new(DrawPipeline.Quad, DrawSource.None, default, true, 0, 1, 0),
            // Above the one quad painted before it: depth (1 + 1) × 0.25.
            new(DrawPipeline.Shadow, DrawSource.None, default, true, 0, 1, 0.5f),
            new(DrawPipeline.Quad, DrawSource.None, default, true, 1, 1, 0),
            new(DrawPipeline.MonochromeSprite, DrawSource.Atlas, new AtlasTextureId(7, AtlasTextureKind.Monochrome), true, 0, 1, 0.75f),
            new(DrawPipeline.Path, DrawSource.None, default, true, 0, 1, 0.75f),
            // The last opaque quad: everything before it may be hidden by it, so all are occludable.
            new(DrawPipeline.Quad, DrawSource.None, default, true, 2, 1, 0),
        ];
        Assert.Equal(expected, draws);
    }

    [Fact]
    public void DrawsAfterTheLastOpaqueQuadAreNotOccluded()
    {
        ContentMask<ScaledPixels> mask = Mask(64, 64);
        var s = new Scene();
        s.Insert(new Quad { Bounds = Rect(0, 0, 64, 64), ContentMask = mask, Background = Rgb(0x202020) });
        s.Insert(new Underline { Bounds = Rect(4, 30, 40, 2), ContentMask = mask, Color = Rgb(0xffffff), Thickness = new(2) });
        s.Insert(new Quad { Bounds = Rect(2, 29, 50, 6), ContentMask = mask, Background = Rgba(0xff000080), CornerRadii = Corners<ScaledPixels>.All(new(2)) });
        s.Finish();
        var plan = new FramePlan();
        plan.Build(s, 64, 64);
        Assert.Equal(1, plan.OpaqueQuads);
        Assert.Equal(0, plan.LastOpaqueQuad);
        BatchDraw[] draws = plan.Draws(0).ToArray();
        Assert.Equal(3, draws.Length);
        // The background itself is in the opaque pass's depth; quad 0 is cursor 0 ≤ last opaque 0.
        Assert.True(draws[0].Occludable);
        // The underline and the rounded quad come after the last opaque rectangle: nothing can cover them.
        Assert.Equal(DrawPipeline.Underline, draws[1].Pipeline);
        Assert.False(draws[1].Occludable);
        // Above the one quad painted before it: (1 + 1) × quad_depth_scale(2) = 2 / 4.
        Assert.Equal(0.5f, draws[1].Depth);
        Assert.False(draws[2].Occludable);
        Assert.Equal(1, draws[2].First);
    }

    [Fact]
    public void SubpixelSpritesFollowTheMonochromeOnesInTheSameBuffer()
    {
        ContentMask<ScaledPixels> mask = Mask(64, 32);
        var s = new Scene();
        AtlasTile mono = Tile(3, AtlasTextureKind.Monochrome, 1, 1, 6, 6);
        AtlasTile subpixel = Tile(4, AtlasTextureKind.Subpixel, 1, 1, 6, 6);
        s.Insert(new MonochromeSprite { Tile = mono, Bounds = Rect(2, 2, 6, 6), ContentMask = mask, Color = Rgb(0), Transformation = TransformationMatrix.Unit });
        s.Insert(new MonochromeSprite { Tile = mono, Bounds = Rect(10, 2, 6, 6), ContentMask = mask, Color = Rgb(0), Transformation = TransformationMatrix.Unit });
        s.Insert(new SubpixelSprite { Tile = subpixel, Bounds = Rect(20, 2, 6, 6), ContentMask = mask, Color = Rgb(0), Transformation = TransformationMatrix.Unit });
        s.Finish();
        var plan = new FramePlan();
        plan.Build(s, 64, 32);
        Assert.Equal(3, plan.MonoSprites.Count);
        Assert.Equal(new Vector4(20, 2, 6, 6), plan.MonoSprites[2].Bounds);
        BatchDraw[] draws = plan.Draws(0).ToArray();
        Assert.Equal(2, draws.Length);
        // Without quads the depth scale is 1 and every batch is at (0 + 1) × 1.
        Assert.Equal(new BatchDraw(DrawPipeline.MonochromeSprite, DrawSource.Atlas, mono.TextureId, false, 0, 2, 1), draws[0]);
        Assert.Equal(new BatchDraw(DrawPipeline.SubpixelSprite, DrawSource.Atlas, subpixel.TextureId, false, 2, 1, 1), draws[1]);
        Assert.Equal(0, plan.OpaqueQuads);
    }

    [Fact]
    public void EffectLayersAndBackdropsArePlannedAsCompositedSprites()
    {
        ContentMask<ScaledPixels> mask = Mask(120, 80);
        ElementFilter blur = ElementFilter.Of(FilterFunction.Blur(new Pixels(2)));
        var s = new Scene();
        s.Insert(new Quad { Bounds = Rect(0, 0, 120, 80), ContentMask = mask, Background = Rgb(0xffffff) });
        s.PushEffect(new EffectParams(blur, 1, mask));
        s.Insert(new Quad { Bounds = Rect(20, 20, 30, 20), ContentMask = mask, Background = Rgb(0x3366cc) });
        s.PopEffect();
        s.Insert(new BackdropFilter { Bounds = Rect(60, 10, 40, 40), ContentMask = mask, Filter = blur, Scale = 1, CornerRadii = Corners<ScaledPixels>.All(new(4)) });
        s.Finish();
        var plan = new FramePlan();
        plan.Build(s, 120, 80);

        Assert.True(plan.HasEffects);
        // Effects reorder what's drawn: no opaque pass.
        Assert.Equal(0, plan.OpaqueQuads);
        Assert.Equal(2, plan.Scenes.Count);
        Assert.Equal(2, plan.TotalQuads);
        // The layer's slot: its content (20..50 × 20..40) grown by the blur's 3σ = 6 pixels, then the backdrop's slot
        // beside it on the same shelf of the results image.
        EffectSlot layer = plan.LayerSlots[0];
        Assert.Equal(new EffectSlot(14, 14, 42, 32, 0, 0, 0), layer);
        int taps = (2 * ElementFilter.BlurExtent(2)) + 1;
        EffectSlot backdrop = plan.BackdropSlot(0, 0);
        Assert.Equal(new EffectSlot(60, 10, 40, 40, 42, 0, taps), backdrop);
        Assert.Equal(2 * taps, plan.FilterParams.Count);
        Assert.Equal(40, plan.ResultHeight);

        // Root: background quad, the layer composite and the backdrop composite (polychrome sprites after the scene's
        // own: the root has none), then the layer content's quad after the root's in the quad buffer.
        Assert.Equal(2, plan.PolySprites.Count);
        Assert.Equal(new Vector4(layer.ResultX, layer.ResultY, layer.Width, layer.Height), plan.PolySprites[0].Tile);
        Assert.Equal(new Vector4(42, 0, 40, 40), plan.PolySprites[1].Tile);
        Assert.Equal(1, plan.PolySprites[1].Params.Z); // rounded backdrop
        BatchDraw[] root = plan.Draws(0).ToArray();
        Assert.Equal(3, root.Length);
        Assert.Equal(DrawPipeline.Quad, root[0].Pipeline);
        Assert.Equal(new BatchDraw(DrawPipeline.PolychromeSprite, DrawSource.EffectResults, default, false, 0, 1, 0.5f), root[1]);
        Assert.Equal(new BatchDraw(DrawPipeline.PolychromeSprite, DrawSource.Backdrop, default, false, 1, 1, 0, 0), root[2]);
        BatchDraw[] content = plan.Draws(1).ToArray();
        Assert.Equal([new BatchDraw(DrawPipeline.Quad, DrawSource.None, default, false, 1, 1, 0)], content);
    }

    [Fact]
    public void BlurRunsHorizontallyThenVerticallyAndEndsWhereItStarted()
    {
        var slot = new EffectSlot(14, 14, 42, 32, 0, 0, 5);
        var passes = new PooledList<FilterPass>();
        int result = FramePlan.AppendFilterPasses(slot, ElementFilter.Of(FilterFunction.Blur(new Pixels(2))), 1, mirror: true, passes);
        Assert.Equal(0, result);
        uint radius = (uint)ElementFilter.BlurExtent(2);
        FilterPass[] expected =
        [
            new(FilterKind.Blur, EffectImage.Scratch1, EffectImage.Scratch0, EffectImage.Scratch0, 14, 14, new(5, radius, 1 | 2, 0), default),
            new(FilterKind.Blur, EffectImage.Scratch0, EffectImage.Scratch1, EffectImage.Scratch1, 14, 14, new(5, radius, 2, 0), default),
        ];
        Assert.Equal(expected, passes.AsReadOnlySpan().ToArray());

        // A pass into the results image writes the slot's place there and reads the viewport rectangle.
        FilterPassParams store = FramePlan.PassParams(new FilterPass(FilterKind.Copy, EffectImage.Results, EffectImage.Scratch0, EffectImage.Scratch0, 14, 14, default, default),
            slot with { ResultX = 100, ResultY = 7 }, 200, 100, 200, 64);
        Assert.Equal(new Vector4(100, 7, 42, 32), store.DstRect);
        Assert.Equal(new Vector2(200, 64), store.DstSize);
        Assert.Equal((-86, 7), (store.SrcDeltaX, store.SrcDeltaY));
        Assert.Equal((14, 14, 56, 46), (store.SrcX0, store.SrcY0, store.SrcX1, store.SrcY1));
    }

    [Fact]
    public void DropShadowsAndColorMatricesPingPong()
    {
        var slot = new EffectSlot(0, 0, 10, 10, 0, 0, 0);
        var passes = new PooledList<FilterPass>();
        ElementFilter filter = ElementFilter.Of(FilterFunction.Grayscale(), FilterFunction.Invert(),
            FilterFunction.DropShadow(new Point<Pixels>(new(2), new(3)), new Pixels(0), Rgb(0xff0000)));
        int result = FramePlan.AppendFilterPasses(slot, filter, 1, mirror: false, passes);
        FilterPass[] actual = passes.AsReadOnlySpan().ToArray();
        // Two color matrices in one pass (0 → 1), then the shadow of image 1 offset by (2, 3) into 2, image 1 over it into 0.
        Assert.Equal(3, actual.Length);
        Assert.Equal(new FilterPass(FilterKind.Matrix, EffectImage.Scratch1, EffectImage.Scratch0, EffectImage.Scratch0, 0, 0, new(0, 2, 0, 0), default), actual[0]);
        Assert.Equal(FilterKind.Shadow, actual[1].Kind);
        Assert.Equal((EffectImage.Scratch2, EffectImage.Scratch1, -2, -3), (actual[1].Destination, actual[1].Source, actual[1].SourceX, actual[1].SourceY));
        Assert.Equal(new Vector4(1, 0, 0, 1), actual[1].Color);
        Assert.Equal(new FilterPass(FilterKind.Over, EffectImage.Scratch0, EffectImage.Scratch1, EffectImage.Scratch2, 0, 0, default, default), actual[2]);
        Assert.Equal(0, result);
    }

    [Fact]
    public void PlansAreReusedWithoutStaleState()
    {
        var plan = new FramePlan();
        plan.Build(Interleaved(), 100, 80);
        var empty = new Scene();
        empty.Finish();
        plan.Build(empty, 100, 80);
        Assert.Equal(0, plan.Quads.Count);
        Assert.Equal(0, plan.PathEdges.Count);
        Assert.Equal(0, plan.GradientStops.Count);
        Assert.Equal(0, plan.Draws(0).Length);
        Assert.Equal(-1, plan.LastOpaqueQuad);
        Assert.Equal(1f, plan.DepthScale);
    }

    [Fact]
    public void BlendAndDepthStatesMatchTheShadersPremultipliedOutput()
    {
        D3D11_BLEND_DESC premultiplied = D3D11SceneRenderer.BlendDesc(PipelineBlend.Premultiplied);
        Assert.Equal(1, premultiplied.RenderTarget[0].BlendEnable);
        Assert.Equal(Interop.D3D11Const.BlendOne, premultiplied.RenderTarget[0].SrcBlend);
        Assert.Equal(Interop.D3D11Const.BlendInvSrcAlpha, premultiplied.RenderTarget[0].DestBlend);
        D3D11_BLEND_DESC subpixel = D3D11SceneRenderer.BlendDesc(PipelineBlend.Subpixel);
        Assert.Equal(Interop.D3D11Const.BlendSrc1Color, subpixel.RenderTarget[0].SrcBlend);
        Assert.Equal(Interop.D3D11Const.BlendInvSrc1Color, subpixel.RenderTarget[0].DestBlend);
        // Subpixel text keeps the target's alpha, as Rust's create_blend_state_for_subpixel_rendering.
        Assert.Equal(Interop.D3D11Const.ColorWriteEnableRgb, subpixel.RenderTarget[0].RenderTargetWriteMask);
        Assert.Equal(0, D3D11SceneRenderer.BlendDesc(PipelineBlend.Opaque).RenderTarget[0].BlendEnable);

        Assert.Equal(0, D3D11SceneRenderer.DepthDesc(DepthTest.Off).DepthEnable);
        D3D11_DEPTH_STENCIL_DESC test = D3D11SceneRenderer.DepthDesc(DepthTest.Greater);
        Assert.Equal((1, Interop.D3D11Const.DepthWriteMaskZero, Interop.D3D11Const.ComparisonGreater), (test.DepthEnable, test.DepthWriteMask, test.DepthFunc));
        Assert.Equal(Interop.D3D11Const.DepthWriteMaskAll, D3D11SceneRenderer.DepthDesc(DepthTest.GreaterWrite).DepthWriteMask);
    }

    [Fact]
    public void GammaRatiosAreRusts()
    {
        // get_gamma_correction_ratios(1.8): the table row times NORM13/NORM24.
        const float Norm13 = (float)(0x10000 / (255.0 * 255.0) * 4.0);
        const float Norm24 = (float)(0x100 / 255.0 * 4.0);
        Assert.Equal(new Vector4(0.1469f / 4 * Norm13, -0.8911f / 4 * Norm24, 1.4644f / 4 * Norm13, -0.3234f / 4 * Norm24), FontRenderingParams.Default.GammaRatios);
        Assert.Equal(Vector4.Zero, FontRenderingParams.GammaCorrectionRatios(0.5f));
        Assert.Equal(new Vector4(0.2031f / 4 * Norm13, -1.3864f / 4 * Norm24, 1.9851f / 4 * Norm13, -0.3501f / 4 * Norm24), FontRenderingParams.GammaCorrectionRatios(3f));
        Assert.Equal((1f, 0.5f, false), (FontRenderingParams.Default.GrayscaleEnhancedContrast, FontRenderingParams.Default.SubpixelEnhancedContrast, FontRenderingParams.Default.IsBgr));
    }

    private sealed class Vector4Comparer(float epsilon) : IEqualityComparer<Vector4>
    {
        public bool Equals(Vector4 a, Vector4 b) => Vector4.Abs(a - b) is { } d && d.X <= epsilon && d.Y <= epsilon && d.Z <= epsilon && d.W <= epsilon;

        public int GetHashCode(Vector4 v) => 0;
    }
}
