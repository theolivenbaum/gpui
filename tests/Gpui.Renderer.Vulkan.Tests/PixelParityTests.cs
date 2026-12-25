using System.Numerics;
using static Gpui.Renderer.Vulkan.Tests.RenderComparison;

namespace Gpui.Renderer.Vulkan.Tests;

/// <summary>
/// The Vulkan renderer (headless, on whatever device is present: lavapipe in CI) must match the
/// software renderer pixel for pixel within ±3 per channel, except for a small fraction of pixels
/// along antialiased edges.
/// </summary>
public sealed class PixelParityTests(VulkanFixture fixture, ITestOutputHelper output)
{
    private readonly RenderComparison _compare = new(fixture, output);

    [Fact]
    public void SolidQuads() => _compare.AssertMatches(nameof(SolidQuads), 96, 64, (s, _) =>
    {
        s.Insert(new Quad { Bounds = Rect(10, 10, 20, 20), ContentMask = Mask(96, 64), Background = Rgb(0xff0000) });
        s.Insert(new Quad { Bounds = Rect(20, 15, 40, 30), ContentMask = Mask(96, 64), Background = Rgba(0x0000ff80) });
        s.Insert(new Quad { Bounds = Rect(50.5f, 5.25f, 30.5f, 50.75f), ContentMask = Mask(96, 64), Background = Rgba(0x00aa00c0) });
    }, tolerance: 1, maxDifferingFraction: 0);

    // Opaque rectangles (solid, fully opaque, no corners or border) draw their fully covered pixels in an opaque pass
    // with depth first (Rust's `opaque_quads`), and everything painted before them is depth-tested away where they
    // cover it. The output must not change: interleaved kinds, layers, fractional bounds and masks, translucent quads
    // above and below, and sprites between quads.
    [Fact]
    public void OpaqueQuadsOccludeOnlyWhatWasPaintedBeforeThem() => _compare.AssertMatches(nameof(OpaqueQuadsOccludeOnlyWhatWasPaintedBeforeThem), 200, 160, (s, atlas) =>
    {
        ContentMask<ScaledPixels> mask = Mask(200, 160);
        AtlasTile ring = atlas.GetOrInsertWith(AtlasKey.ForSvg(2, new(new(24), new(24))), _ => RingCoverage(24))!.Value;
        s.Insert(new Quad { Bounds = Rect(0, 0, 200, 160), ContentMask = mask, Background = Rgb(0xf0f0f0) });
        s.Insert(new Shadow { Bounds = Rect(10, 10, 80, 60), ContentMask = mask, Color = Rgba(0x00000088), BlurRadius = new(6), ShapeBounds = Rect(20, 20, 60, 40) });
        s.Insert(new MonochromeSprite { Tile = ring, Bounds = Rect(30, 30, 24, 24), ContentMask = mask, Color = Rgb(0x0000ff), Transformation = TransformationMatrix.Unit });
        // Covers part of the sprite and shadow, with fractional edges.
        s.Insert(new Quad { Bounds = Rect(40.5f, 35.25f, 60.5f, 40.75f), ContentMask = mask, Background = Rgb(0xcc3300) });
        s.Insert(new Underline { Bounds = Rect(20, 50, 120, 4), ContentMask = mask, Color = Rgb(0x00aa00), Thickness = new(2), Wavy = true });
        s.PushLayer();
        // Opaque but clipped by a fractional mask, then translucent and rounded ones over it.
        s.Insert(new Quad { Bounds = Rect(90, 20, 100, 100), ContentMask = Mask(70.5f, 60.25f, 100.25f, 30.5f), Background = Rgb(0x336699) });
        s.Insert(new Quad { Bounds = Rect(120, 40, 50, 50), ContentMask = mask, Background = Rgba(0xffffff80) });
        s.Insert(new Quad { Bounds = Rect(100, 90, 60, 40), ContentMask = mask, Background = Rgb(0x445566), CornerRadii = Corners<ScaledPixels>.All(new(8)) });
        s.Insert(new MonochromeSprite { Tile = ring, Bounds = Rect(130.6f, 100.4f, 24, 24), ContentMask = mask, Color = Rgba(0xff000099), Transformation = TransformationMatrix.Unit });
        s.PopLayer();
        // Bordered (not opaque) and gradient (not opaque) quads over opaque ones.
        s.Insert(new Quad { Bounds = Rect(10, 100, 70, 50), ContentMask = mask, Background = Rgb(0x112233), BorderColor = Rgb(0xffcc00), BorderWidths = Edges<ScaledPixels>.All(new(3)) });
        s.Insert(new Quad { Bounds = Rect(5, 120, 190, 10), ContentMask = mask, Background = Rgb(0x00ffff) });
        s.Insert(new Quad { Bounds = Rect(0, 140, 200, 20), ContentMask = mask, Background = Background.LinearGradient(90, new LinearColorStop(Rgb(0xff0000), 0), new LinearColorStop(Rgb(0x0000ff), 1)) });
    }, tolerance: 1, maxDifferingFraction: 0.002, onDrawn: renderer => Assert.Equal(4, renderer.OpaqueQuadsDrawn));

    // Which quads the opaque pass draws: solid, alpha 1, no corners or border, and at least one pixel fully covered.
    [Fact]
    public void TheOpaquePassTakesOnlyRectanglesThatCoverAWholePixel()
    {
        static bool Opaque(Quad quad)
        {
            GpuQuad gpu = default;
            GpuConvert.Write(quad, ref gpu);
            return SceneRenderer.IsOpaqueRectangle(gpu, 100, 100);
        }
        ContentMask<ScaledPixels> mask = Mask(100, 100);
        Assert.True(Opaque(new Quad { Bounds = Rect(10, 10, 20, 20), ContentMask = mask, Background = Rgb(0xff0000) }));
        Assert.True(Opaque(new Quad { Bounds = Rect(10.5f, 10.5f, 2, 2), ContentMask = mask, Background = Rgb(0xff0000) }));
        Assert.False(Opaque(new Quad { Bounds = Rect(10.5f, 10.5f, 1, 1), ContentMask = mask, Background = Rgb(0xff0000) }));
        Assert.False(Opaque(new Quad { Bounds = Rect(10, 10, 20, 20), ContentMask = Mask(0.5f, 20, 10.25f, 0), Background = Rgb(0xff0000) }));
        Assert.False(Opaque(new Quad { Bounds = Rect(150, 10, 20, 20), ContentMask = Mask(200, 100), Background = Rgb(0xff0000) }));
        Assert.False(Opaque(new Quad { Bounds = Rect(10, 10, 20, 20), ContentMask = mask, Background = Rgba(0xff0000fe) }));
        Assert.False(Opaque(new Quad { Bounds = Rect(10, 10, 20, 20), ContentMask = mask, Background = Rgb(0xff0000), CornerRadii = Corners<ScaledPixels>.All(new(1)) }));
        Assert.False(Opaque(new Quad { Bounds = Rect(10, 10, 20, 20), ContentMask = mask, Background = Rgb(0xff0000), BorderWidths = new Edges<ScaledPixels>(new(0), new(0), new(1), new(0)) }));
        Assert.False(Opaque(new Quad { Bounds = Rect(10, 10, 20, 20), ContentMask = mask, Background = Background.LinearGradient(0, new LinearColorStop(Rgb(0), 0), new LinearColorStop(Rgb(0xffffff), 1)) }));
        // Depths are exact multiples of a power of two, the same in every shader.
        Assert.Equal(1f / 8, SceneRenderer.DepthScale(7));
        Assert.Equal(1f / 16, SceneRenderer.DepthScale(8));
        Assert.Equal(1f, SceneRenderer.DepthScale(0));
    }

    [Fact]
    public void RoundedAndBorderedQuads() => _compare.AssertMatches(nameof(RoundedAndBorderedQuads), 160, 120, (s, _) =>
    {
        ContentMask<ScaledPixels> mask = Mask(160, 120);
        s.Insert(new Quad { Bounds = Rect(4, 4, 60, 60), ContentMask = mask, Background = Rgb(0x223344), CornerRadii = Corners<ScaledPixels>.All(new(30)) });
        s.Insert(new Quad
        {
            Bounds = Rect(70, 4, 80, 50),
            ContentMask = mask,
            Background = Rgba(0xffcc0080),
            BorderColor = Rgb(0x000000),
            BorderWidths = new Edges<ScaledPixels>(new(1), new(4), new(8), new(2)),
            CornerRadii = new Corners<ScaledPixels>(new(0), new(12), new(20), new(6)),
        });
        s.Insert(new Quad
        {
            Bounds = Rect(10.5f, 70.5f, 140, 40),
            ContentMask = mask,
            Background = Hsla.TransparentBlack,
            BorderColor = Rgba(0x0066ffcc),
            BorderWidths = Edges<ScaledPixels>.All(new(3)),
            CornerRadii = Corners<ScaledPixels>.All(new(10)),
        });
    });

    // Port-only: per-side border colors, square and rounded, solid and dashed, with uneven widths.
    [Fact]
    public void PerSideBorderColors() => _compare.AssertMatches(nameof(PerSideBorderColors), 200, 120, (s, _) =>
    {
        ContentMask<ScaledPixels> mask = Mask(200, 120);
        var sides = new Edges<Hsla>(Rgb(0xff0000), Rgba(0x00aa00cc), Rgb(0x0000ff), Rgb(0x000000));
        s.Insert(new Quad { Bounds = Rect(4, 4, 60, 50), ContentMask = mask, Background = Rgb(0xffffff), BorderColors = sides, BorderWidths = new Edges<ScaledPixels>(new(4), new(8), new(4), new(8)) });
        s.Insert(new Quad { Bounds = Rect(70.5f, 4.25f, 60, 50), ContentMask = mask, Background = Rgba(0xffcc0080), BorderColors = sides, BorderWidths = new Edges<ScaledPixels>(new(2), new(6), new(10), new(3)), CornerRadii = new Corners<ScaledPixels>(new(0), new(12), new(20), new(6)) });
        s.Insert(new Quad { Bounds = Rect(136, 4, 60, 50), ContentMask = mask, Background = Hsla.TransparentBlack, BorderColors = sides with { Left = Hsla.TransparentBlack }, BorderWidths = Edges<ScaledPixels>.All(new(5)), CornerRadii = Corners<ScaledPixels>.All(new(16)) });
        s.Insert(new Quad { Bounds = Rect(10, 64, 180, 50), ContentMask = mask, Background = Rgb(0xeeeeee), BorderColors = sides, BorderStyle = BorderStyle.Dashed, BorderWidths = Edges<ScaledPixels>.All(new(4)), CornerRadii = Corners<ScaledPixels>.All(new(12)) });
    });

    // Port-only: CSS gradients with stop tables (linear, hard stops, Oklab, faded) and radial gradients, on quads and paths.
    [Fact]
    public void StopTableGradients() => _compare.AssertMatches(nameof(StopTableGradients), 220, 140, (s, _) =>
    {
        ContentMask<ScaledPixels> mask = Mask(220, 140);
        LinearColorStop[] rainbow = [new(Rgb(0xff0000), 0), new(Rgb(0xffff00), 0.25f), new(Rgb(0x00ff00), 0.5f), new(Rgb(0x00ffff), 0.75f), new(Rgb(0x0000ff), 1)];
        s.Insert(new Quad { Bounds = Rect(4, 4, 100, 30), ContentMask = mask, Background = Background.LinearGradient(90, rainbow) });
        s.Insert(new Quad { Bounds = Rect(110, 4, 100, 30), ContentMask = mask, Background = Background.LinearGradient(135, rainbow).WithColorSpace(ColorSpace.Oklab), CornerRadii = Corners<ScaledPixels>.All(new(8)) });
        s.Insert(new Quad { Bounds = Rect(4, 40, 100, 30), ContentMask = mask, Background = Background.LinearGradient(0, [new(Rgb(0x112233), 0), new(Rgb(0x112233), 0.5f), new(Rgba(0xff880080), 0.5f), new(Hsla.TransparentBlack, 1)]), BorderColor = Rgb(0), BorderWidths = Edges<ScaledPixels>.All(new(2)) });
        s.Insert(new Quad { Bounds = Rect(110, 40, 100, 60), ContentMask = mask, Background = Background.RadialGradient(RadialGradientShape.Ellipse, RadialGradientExtent.FarthestCorner, rainbow, 0.3f, 0.4f) });
        s.Insert(new Quad { Bounds = Rect(4, 76, 60, 60), ContentMask = mask, Background = Background.RadialGradient(RadialGradientShape.Circle, RadialGradientExtent.ClosestSide, [new(Rgb(0xffffff), 0), new(Rgb(0x0000ff), 0.6f), new(Hsla.TransparentBlack, 1)]).Opacity(0.7f), CornerRadii = Corners<ScaledPixels>.All(new(30)) });
        using var path = new PathBuilder();
        path.MoveTo(new Point<Pixels>(70, 136));
        path.LineTo(new Point<Pixels>(100, 80));
        path.LineTo(new Point<Pixels>(130, 136));
        path.Close();
        s.InsertPath(path.Vertices.AsReadOnlySpan(), path.ContourEnds.AsReadOnlySpan(), Background.LinearGradient(180, rainbow), FillRule.NonZero, mask);
    });

    // Port-only: repeating gradients, pixel stops and tiles (CSS repeating-*-gradient, background-size/-position/-repeat).
    [Fact]
    public void RepeatingAndTiledGradients() => _compare.AssertMatches(nameof(RepeatingAndTiledGradients), 220, 140, (s, _) =>
    {
        ContentMask<ScaledPixels> mask = Mask(220, 140);
        LinearColorStop[] stripes = [new(Rgb(0x223344), 0), new(Rgb(0x223344), 3), new(Rgba(0xffcc0080), 3), new(Rgba(0xffcc0080), 8)];
        s.Insert(new Quad { Bounds = Rect(4, 4, 100, 40), ContentMask = mask, Background = Background.RepeatingLinearGradient(45, stripes, GradientStopUnits.Pixels).AtDeviceScale(1.5f) });
        s.Insert(new Quad { Bounds = Rect(110, 4, 100, 40), ContentMask = mask, CornerRadii = Corners<ScaledPixels>.All(new(10)),
            Background = Background.RepeatingLinearGradient(90, [new(Rgb(0xff0000), 0), new(Rgb(0x0000ff), 0.1f), new(Rgb(0xff0000), 0.2f)]) });
        Background half = Background.LinearGradient(180, [new(Rgb(0x00aa00), 0), new(Rgb(0x00aa00), 0.5f), new(Hsla.TransparentBlack, 0.5f), new(Hsla.TransparentBlack, 1)]);
        s.Insert(new Quad { Bounds = Rect(4, 50, 100, 40), ContentMask = mask, Background = half.WithTile(new GradientTile(Px(100), Px(12), Y: Px(3))) });
        s.Insert(new Quad { Bounds = Rect(110, 50, 100, 40), ContentMask = mask,
            Background = half.WithTile(new GradientTile(Px(20), Px(20), X: DefiniteLength.Fraction(0.5f), Y: DefiniteLength.Fraction(0.5f), Repeat: BackgroundRepeat.NoRepeat)) });
        s.Insert(new Quad { Bounds = Rect(4, 96, 100, 40), ContentMask = mask,
            Background = Background.RepeatingRadialGradient(RadialGradientShape.Circle, RadialGradientExtent.ClosestSide,
                [new(Rgb(0xffffff), 0), new(Rgb(0x8800ff), 4), new(Rgb(0xffffff), 8)], 0.5f, 0.5f, GradientStopUnits.Pixels)
                .WithTile(new GradientTile(Px(40), Px(40), Repeat: BackgroundRepeat.RepeatX)) });
        using var path = new PathBuilder();
        path.MoveTo(new Point<Pixels>(120, 136));
        path.LineTo(new Point<Pixels>(160, 96));
        path.LineTo(new Point<Pixels>(200, 136));
        path.Close();
        s.InsertPath(path.Vertices.AsReadOnlySpan(), path.ContourEnds.AsReadOnlySpan(), Background.RepeatingLinearGradient(0, stripes, GradientStopUnits.Pixels), FillRule.NonZero, mask);
    });

    // Port-only: outer shadows cut out of their box (BoxShadowClip.OutsideBorderBox), sharp and blurred, rounded and rotated.
    [Fact]
    public void ShadowsExcludingTheirBox() => _compare.AssertMatches(nameof(ShadowsExcludingTheirBox), 200, 120, (s, _) =>
    {
        ContentMask<ScaledPixels> mask = Mask(200, 120);
        s.Insert(new Shadow { Bounds = Rect(16, 16, 50, 40), ContentMask = mask, Color = Rgb(0x000000), ShapeBounds = Rect(16, 16, 50, 40),
            ExcludesBox = true, ExcludedBounds = Rect(10, 10, 50, 40) });
        s.Insert(new Shadow { Bounds = Rect(70, 0, 100, 80), ContentMask = mask, Color = Rgba(0x440088cc), BlurRadius = new(6), ShapeBounds = Rect(88, 18, 60, 40),
            ShapeCornerRadii = Corners<ScaledPixels>.All(new(12)), CornerRadii = Corners<ScaledPixels>.All(new(12)), ExcludesBox = true, ExcludedBounds = Rect(84, 14, 60, 40) });
        s.Insert(new Shadow { Bounds = Rect(-40, -30, 80, 60), ContentMask = mask, Color = Rgba(0x00000099), BlurRadius = new(4), ShapeBounds = Rect(-26, -16, 56, 36),
            ShapeCornerRadii = Corners<ScaledPixels>.All(new(6)), CornerRadii = Corners<ScaledPixels>.All(new(6)), ExcludesBox = true, ExcludedBounds = Rect(-30, -20, 56, 36),
            Transform = new RigidTransform(0.4f, 60, 85) });
    }, maxDifferingFraction: 0.01);

    // Port-only: primitives inside rotated elements (rigid transforms) shade in their own space.
    [Fact]
    public void RigidlyTransformedPrimitives() => _compare.AssertMatches(nameof(RigidlyTransformedPrimitives), 200, 160, (s, atlas) =>
    {
        ContentMask<ScaledPixels> mask = Mask(200, 160);
        AtlasTile tile = atlas.GetOrInsertWith(AtlasKey.ForImage(7, 0), _ => Checker(16, 12))!.Value;
        static RigidTransform About(float angle, float cx, float cy)
        {
            // Rotation about (cx, cy) for geometry given around the origin.
            return new RigidTransform(angle, cx, cy);
        }
        s.Insert(new Shadow { Bounds = Rect(-40, -30, 80, 60), ContentMask = mask, Color = Rgba(0x00000088), BlurRadius = new(4), ShapeBounds = Rect(-30, -20, 60, 40), ShapeCornerRadii = Corners<ScaledPixels>.All(new(6)), Transform = About(0.5f, 50, 45) });
        s.Insert(new Quad { Bounds = Rect(-30, -20, 60, 40), ContentMask = mask, Background = Rgb(0x3366cc), BorderColor = Rgb(0xffcc00), BorderWidths = Edges<ScaledPixels>.All(new(3)), CornerRadii = Corners<ScaledPixels>.All(new(6)), Transform = About(0.5f, 50, 45) });
        s.Insert(new Quad { Bounds = Rect(-20, -20, 40, 40), ContentMask = mask, Background = Background.LinearGradient(90, [new(Rgb(0xff0000), 0), new(Rgb(0x00ff00), 0.5f), new(Rgb(0x0000ff), 1)]), Transform = About(MathF.PI / 4, 140, 45) });
        s.Insert(new Underline { Bounds = Rect(-50, -3, 100, 6), ContentMask = mask, Color = Rgb(0xaa0000), Thickness = new(2), WaveThickness = new(2), Wavy = true, Transform = About(-0.3f, 60, 120) });
        s.Insert(new Underline { Bounds = Rect(-40, -1, 80, 2), ContentMask = mask, Color = Rgb(0x006600), Thickness = new(2), Transform = About(0.2f, 60, 140) });
        s.Insert(new PolychromeSprite { Tile = tile, Bounds = Rect(-24, -18, 48, 36), ContentMask = Mask(70, 50, 120, 100), Opacity = 1, CornerRadii = Corners<ScaledPixels>.All(new(5)), Transform = About(1.1f, 150, 125) });
    }, maxDifferingFraction: 0.01);

    [Fact]
    public void DashedBorders() => _compare.AssertMatches(nameof(DashedBorders), 200, 120, (s, _) =>
    {
        ContentMask<ScaledPixels> mask = Mask(200, 120);
        s.Insert(new Quad
        {
            Bounds = Rect(8, 8, 80, 50),
            ContentMask = mask,
            Background = Rgb(0xf0f0f0),
            BorderStyle = BorderStyle.Dashed,
            BorderColor = Rgb(0xcc0000),
            BorderWidths = Edges<ScaledPixels>.All(new(2)),
        });
        s.Insert(new Quad
        {
            Bounds = Rect(100, 8, 90, 100),
            ContentMask = mask,
            Background = Rgb(0xeeeeff),
            BorderStyle = BorderStyle.Dashed,
            BorderColor = Rgb(0x0000aa),
            BorderWidths = new Edges<ScaledPixels>(new(2), new(4), new(2), new(4)),
            CornerRadii = Corners<ScaledPixels>.All(new(16)),
        });
    });

    [Fact]
    public void Gradients() => _compare.AssertMatches(nameof(Gradients), 200, 140, (s, _) =>
    {
        ContentMask<ScaledPixels> mask = Mask(200, 140);
        s.Insert(new Quad { Bounds = Rect(4, 4, 90, 60), ContentMask = mask, Background = LinearGradient(90, LinearColorStop(Rgb(0xff0000), 0), LinearColorStop(Rgb(0x0000ff), 1)) });
        s.Insert(new Quad
        {
            Bounds = Rect(100, 4, 90, 60),
            ContentMask = mask,
            Background = LinearGradient(45, LinearColorStop(Rgb(0x00ff00), 0.2f), LinearColorStop(Rgba(0x000000ff), 0.8f)).WithColorSpace(ColorSpace.Oklab),
            CornerRadii = Corners<ScaledPixels>.All(new(12)),
        });
        s.Insert(new Quad { Bounds = Rect(4, 70, 90, 60), ContentMask = mask, Background = PatternSlash(Rgb(0x884400), 2, 4) });
        s.Insert(new Quad { Bounds = Rect(100, 70, 90, 60), ContentMask = mask, Background = Checkerboard(Rgba(0x00000080), 8) });
    });

    /// <summary>
    /// The slash pattern packs width and gap into one float; decoding it must give the software
    /// renderer's stripes exactly (fractional widths antialias the same), including shifted boxes.
    /// </summary>
    [Fact]
    public void SlashPatternsDecodeExactly() => _compare.AssertMatches(nameof(SlashPatternsDecodeExactly), 330, 150, (s, _) =>
    {
        ContentMask<ScaledPixels> mask = Mask(330, 150);
        (float Width, float Interval)[] patterns = [(1, 3), (2.5f, 4.5f), (6, 2), (0.75f, 1.25f), (12.5f, 7)];
        for (int i = 0; i < patterns.Length; i++)
        {
            Background bg = PatternSlash(Rgb(0x2255cc), patterns[i].Width, patterns[i].Interval);
            s.Insert(new Quad { Bounds = Rect(4 + (i * 64), 4, 60, 64), ContentMask = mask, Background = bg });
            s.Insert(new Quad { Bounds = Rect(7.5f + (i * 64), 78.25f, 60, 64), ContentMask = mask, Background = bg, CornerRadii = Corners<ScaledPixels>.All(new(12)) });
        }
    }, tolerance: 3, maxDifferingFraction: 0);

    [Fact]
    public void Shadows() => _compare.AssertMatches(nameof(Shadows), 200, 120, (s, _) =>
    {
        ContentMask<ScaledPixels> mask = Mask(200, 120);
        foreach ((float x, float blur, float radius, bool inset) in new[] { (10f, 0f, 0f, false), (70f, 6f, 8f, false), (130f, 4f, 12f, true) })
        {
            Bounds<ScaledPixels> shape = Rect(x + 10, 25, 40, 50);
            Bounds<ScaledPixels> bounds = inset ? shape : shape.Dilate(new(blur * 3));
            s.Insert(new Shadow
            {
                Bounds = bounds,
                ContentMask = mask,
                Color = Rgba(0x00000099),
                BlurRadius = new(blur),
                CornerRadii = Corners<ScaledPixels>.All(new(radius)),
                ShapeBounds = shape,
                ShapeCornerRadii = Corners<ScaledPixels>.All(new(radius)),
                Inset = inset,
            });
        }
    });

    [Fact]
    public void Underlines() => _compare.AssertMatches(nameof(Underlines), 160, 60, (s, _) =>
    {
        ContentMask<ScaledPixels> mask = Mask(160, 60);
        s.Insert(new Underline { Bounds = Rect(10, 10, 140, 2), ContentMask = mask, Color = Rgb(0x0000ff), Thickness = new(2) });
        s.Insert(new Underline { Bounds = Rect(10, 30, 140, 8), ContentMask = mask, Color = Rgb(0xcc0000), Thickness = new(2), Wavy = true });
        s.Insert(new Underline { Bounds = Rect(10.5f, 45.5f, 100, 1.5f), ContentMask = mask, Color = Rgba(0x00000080), Thickness = new(1.5f) });
    });

    [Fact]
    public void ContentMasks() => _compare.AssertMatches(nameof(ContentMasks), 120, 120, (s, _) =>
    {
        s.Insert(new Quad { Bounds = Rect(0, 0, 120, 120), ContentMask = Mask(50, 50, 10, 10), Background = Rgb(0x00ff00) });
        // Fractional masks antialias their edges.
        s.Insert(new Quad { Bounds = Rect(0, 0, 120, 120), ContentMask = Mask(40.5f, 30.25f, 70.25f, 60.5f), Background = Rgba(0xff000099), CornerRadii = Corners<ScaledPixels>.All(new(20)) });
        s.Insert(new Underline { Bounds = Rect(0, 100, 120, 6), ContentMask = Mask(60.5f, 120, 30), Color = Rgb(0x0000ff), Thickness = new(3), Wavy = true });
        s.Insert(new Shadow
        {
            Bounds = Rect(0, 60, 60, 60),
            ContentMask = Mask(30, 30, 5, 65),
            Color = Rgba(0x000000aa),
            BlurRadius = new(5),
            ShapeBounds = Rect(15, 75, 30, 30),
        });
    });

    [Fact]
    public void PathsNonZeroAndEvenOdd() => _compare.AssertMatches(nameof(PathsNonZeroAndEvenOdd), 220, 120, (s, _) =>
    {
        foreach ((float ox, FillRule rule) in new[] { (0f, FillRule.NonZero), (110f, FillRule.EvenOdd) })
        {
            using var star = new PathBuilder { FillRule = rule };
            // A five-pointed star (self-intersecting) and a circle with a same-direction inner circle.
            for (int i = 0; i < 5; i++)
            {
                float a = (-MathF.PI / 2) + (i * 4 * MathF.PI / 5);
                var p = new Point<Pixels>(ox + 55 + (45 * MathF.Cos(a)), 55 + (45 * MathF.Sin(a)));
                if (i == 0)
                {
                    star.MoveTo(p);
                }
                else
                {
                    star.LineTo(p);
                }
            }
            star.Close();
            s.InsertPath(star.Vertices.AsReadOnlySpan(), star.ContourEnds.AsReadOnlySpan(), Rgba(0x3355ffcc), rule, Mask(220, 120));

            using var rings = new PathBuilder { FillRule = rule };
            Circle(rings, ox + 30, 100, 15);
            Circle(rings, ox + 30, 100, 8);
            s.InsertPath(rings.Vertices.AsReadOnlySpan(), rings.ContourEnds.AsReadOnlySpan(), Rgb(0xdd2200), rule, Mask(220, 120));
        }
    });

    [Fact]
    public void PathsWithGradientAndClip() => _compare.AssertMatches(nameof(PathsWithGradientAndClip), 120, 120, (s, _) =>
    {
        using var path = new PathBuilder();
        path.MoveTo(new(new(10), new(110)));
        path.CubicTo(new(new(10), new(-20)), new(new(110), new(-20)), new(new(110), new(110)));
        path.QuadTo(new(new(60), new(60)), new(new(10), new(110)));
        path.Close();
        s.InsertPath(path.Vertices.AsReadOnlySpan(), path.ContourEnds.AsReadOnlySpan(),
            LinearGradient(180, LinearColorStop(Rgb(0xffaa00), 0), LinearColorStop(Rgb(0x8800ff), 1)), FillRule.NonZero, Mask(80.5f, 90, 5, 10));
    });

    [Fact]
    public void PolychromeSprites() => _compare.AssertMatches(nameof(PolychromeSprites), 128, 96, (s, atlas) =>
    {
        AtlasTile tile = atlas.GetOrInsertWith(AtlasKey.ForImage(1, 0), _ => Checker(16, 12))!.Value;
        ContentMask<ScaledPixels> mask = Mask(128, 96);
        s.Insert(new PolychromeSprite { Tile = tile, Bounds = Rect(4, 4, 16, 12), ContentMask = mask, Opacity = 1 });
        s.Insert(new PolychromeSprite { Tile = tile, Bounds = Rect(30, 4, 64, 48), ContentMask = mask, Opacity = 0.6f });
        s.Insert(new PolychromeSprite { Tile = tile, Bounds = Rect(4, 56, 48, 36), ContentMask = mask, Opacity = 1, Grayscale = true, CornerRadii = Corners<ScaledPixels>.All(new(10)) });
        s.Insert(new PolychromeSprite { Tile = tile, Bounds = Rect(60, 56, 64, 36), ContentMask = Mask(40.5f, 30, 70, 60), Opacity = 1 });
    });

    // Port-only: CSS background tiling of images (repeat, space gaps, no-repeat, rounded clip, rotated).
    [Fact]
    public void TiledPolychromeSprites() => _compare.AssertMatches(nameof(TiledPolychromeSprites), 200, 140, (s, atlas) =>
    {
        AtlasTile tile = atlas.GetOrInsertWith(AtlasKey.ForImage(1, 0), _ => Checker(16, 12))!.Value;
        ContentMask<ScaledPixels> mask = Mask(200, 140);
        const SpriteTilingFlags both = SpriteTilingFlags.RepeatX | SpriteTilingFlags.RepeatY;
        s.Insert(new PolychromeSprite { Tile = tile, Bounds = Rect(4, 4, 60, 50), ContentMask = mask, Opacity = 1, Tiling = new(7.5f, 3, 13.3f, 10, 13.3f, 10, both) });
        s.Insert(new PolychromeSprite { Tile = tile, Bounds = Rect(70, 4, 60, 50), ContentMask = mask, Opacity = 0.8f, CornerRadii = Corners<ScaledPixels>.All(new(14)),
            Tiling = new(70, 4, 12, 9, 15.6f, 13.7f, both) });
        s.Insert(new PolychromeSprite { Tile = tile, Bounds = Rect(136, 4, 60, 50), ContentMask = Mask(50, 40, 140, 10), Opacity = 1, Grayscale = true,
            Tiling = new(150.3f, 12.7f, 30, 22.5f, 30, 22.5f, SpriteTilingFlags.None) });
        s.Insert(new PolychromeSprite { Tile = tile, Bounds = Rect(20, 70, 70, 50), ContentMask = mask, Opacity = 1, Transform = new RigidTransform(0.3f, 30, -5),
            Tiling = new(20, 70, 16, 12, 20, 12, SpriteTilingFlags.RepeatX) });
        s.Insert(new PolychromeSprite { Tile = tile with { Bounds = new(new(tile.Bounds.Origin.X.Value + 4, tile.Bounds.Origin.Y.Value + 2), new(new(8), new(6))) },
            Bounds = Rect(110, 70, 80, 60), ContentMask = mask, Opacity = 1, Tiling = new(110, 70, 8, 6, 8, 6, SpriteTilingFlags.RepeatY) });
    });

    private static Background RedToBlue => Background.LinearGradient(90, [new LinearColorStop(Rgb(0xee3333), 0), new LinearColorStop(Rgb(0xffcc33), 0.5f), new LinearColorStop(Rgb(0x3366cc), 1)]);

    // Port-only: conic gradients (from/at, hard stops, repeating, tiled, on a path).
    [Fact]
    public void ConicGradients() => _compare.AssertMatches(nameof(ConicGradients), 220, 140, (s, _) =>
    {
        ContentMask<ScaledPixels> all = Mask(220, 140);
        LinearColorStop S(uint rgb, float p = float.NaN) => new(Rgb(rgb), p);
        s.Insert(new Quad { Bounds = Rect(4, 4, 100, 60), ContentMask = all, Background = Background.ConicGradient(30, [S(0xee3333), S(0xffcc33), S(0x3366cc), S(0xee3333)], 0.3f, 0.6f) });
        s.Insert(new Quad { Bounds = Rect(110, 4, 60, 60), ContentMask = all, CornerRadii = Corners<ScaledPixels>.All(new(30)),
            Background = Background.ConicGradient(0, [S(0xee3333, 0), S(0xee3333, 0.3f), S(0x22aa88, 0.3f), S(0x22aa88, 0.7f), S(0x3366cc, 0.7f)]) });
        s.Insert(new Quad { Bounds = Rect(4, 70, 100, 66), ContentMask = all, Background = Background.RepeatingConicGradient(0,
            [S(0x333333, 0), S(0x333333, 0.25f), S(0xeeeeee, 0.25f), S(0xeeeeee, 0.5f)]).WithTile(new GradientTile(Px(16), Px(16))).AtDeviceScale(1) });
        s.Insert(new Quad { Bounds = Rect(110, 70, 106, 66), ContentMask = all, Background = Background.RepeatingConicGradient(-20, [S(0xaa33cc, 0), S(0xffcc33, 0.05f), S(0xaa33cc, 0.1f)]) });
    });

    // Port-only: effect layers (CSS filter) with every filter function, nested layers and a layer clipped by its mask.
    [Fact]
    public void FilteredEffectLayers() => _compare.AssertMatches(nameof(FilteredEffectLayers), 260, 180, (s, atlas) =>
    {
        ContentMask<ScaledPixels> all = Mask(260, 180);
        AtlasTile tile = atlas.GetOrInsertWith(AtlasKey.ForImage(1, 0), _ => Checker(16, 12))!.Value;
        ElementFilter[] filters =
        [
            ElementFilter.Of(FilterFunction.Blur(Px(3))), ElementFilter.Of(FilterFunction.Grayscale(), FilterFunction.Contrast(1.4f)),
            ElementFilter.Of(FilterFunction.Sepia(0.7f), FilterFunction.HueRotate(140), FilterFunction.Saturate(2)),
            ElementFilter.Of(FilterFunction.Invert(0.8f), FilterFunction.Brightness(1.3f), FilterFunction.Opacity(0.7f)),
            ElementFilter.Of(FilterFunction.DropShadow(new Point<Pixels>(3, 4), Px(2.5f), Rgba(0x10104099))),
            ElementFilter.Of(FilterFunction.Blur(Px(1.5f)), FilterFunction.DropShadow(new Point<Pixels>(-2, 2), Px(0), Rgb(0x009900))),
        ];
        for (int i = 0; i < filters.Length; i++)
        {
            float x = 10 + ((i % 3) * 84), y = 10 + ((i / 3) * 80);
            ContentMask<ScaledPixels> mask = i == 5 ? Mask(50, 40, x + 10, y + 5) : all;
            s.PushEffect(new EffectParams(filters[i], 1, mask));
            s.Insert(new Quad { Bounds = Rect(x, y, 60, 50), ContentMask = mask, Background = RedToBlue, CornerRadii = Corners<ScaledPixels>.All(new(10)),
                BorderWidths = Edges<ScaledPixels>.All(new(3)), BorderColor = Rgb(0x11aa55) });
            s.Insert(new PolychromeSprite { Tile = tile, Bounds = Rect(x + 14, y + 12, 32, 24), ContentMask = mask, Opacity = 0.8f });
            if (i == 2)
            {
                // A nested layer.
                s.PushEffect(new EffectParams(ElementFilter.Of(FilterFunction.Blur(Px(2))), 1, all));
                s.Insert(new Quad { Bounds = Rect(x + 40, y + 30, 16, 16), ContentMask = all, Background = Rgb(0x000000) });
                s.PopEffect();
            }
            s.PopEffect();
        }
    });

    // Port-only: masked effect layers (CSS mask-image): gradient and tiled-image masks, with and without a filter.
    [Fact]
    public void MaskedEffectLayers() => _compare.AssertMatches(nameof(MaskedEffectLayers), 260, 100, (s, atlas) =>
    {
        ContentMask<ScaledPixels> all = Mask(260, 100);
        AtlasTile tile = atlas.GetOrInsertWith(AtlasKey.ForImage(1, 0), _ => Checker(16, 12))!.Value;
        Background fade = Background.LinearGradient(90, [new LinearColorStop(Rgba(0x000000ff), 0.4f), new LinearColorStop(Rgba(0x00000000), 1)]);
        for (int i = 0; i < 3; i++)
        {
            float x = 10 + (i * 84);
            s.PushEffect(new EffectParams(i == 2 ? ElementFilter.Of(FilterFunction.Blur(Px(2)), FilterFunction.Sepia()) : null, 1, all));
            s.Insert(new Quad { Bounds = Rect(x, 10, 70, 80), ContentMask = all, Background = RedToBlue, CornerRadii = Corners<ScaledPixels>.All(new(8)) });
            s.BeginEffectMask();
            if (i == 1)
            {
                s.Insert(new PolychromeSprite { Tile = tile, Bounds = Rect(x, 10, 70, 80), ContentMask = all, Opacity = 1,
                    Tiling = new(x + 3, 12, 20, 15, 24, 18, SpriteTilingFlags.RepeatX | SpriteTilingFlags.RepeatY) });
            }
            else
            {
                s.Insert(new Quad { Bounds = Rect(x, 10, 70, 80), ContentMask = all, Background = fade });
            }
            s.EndEffectMask();
            s.PopEffect();
        }
    });

    // Port-only: backdrop filters (blurs mirror at the box edges) in the root and inside an effect layer.
    [Fact]
    public void BackdropFilters() => _compare.AssertMatches(nameof(BackdropFilters), 260, 140, (s, _) =>
    {
        ContentMask<ScaledPixels> all = Mask(260, 140);
        s.Insert(new Quad { Bounds = Rect(0, 0, 260, 140), ContentMask = all, Background = Background.RepeatingLinearGradient(60,
            [new LinearColorStop(Rgb(0xee3333), 0), new LinearColorStop(Rgb(0xee3333), 8), new LinearColorStop(Rgb(0xffcc33), 8), new LinearColorStop(Rgb(0xffcc33), 16),
                new LinearColorStop(Rgb(0x3366cc), 16), new LinearColorStop(Rgb(0x3366cc), 24)], GradientStopUnits.Pixels) });
        s.Insert(new BackdropFilter { Bounds = Rect(10, 10, 70, 70), CornerRadii = Corners<ScaledPixels>.All(new(14)), ContentMask = all,
            Filter = ElementFilter.Of(FilterFunction.Blur(Px(5))), Scale = 1 });
        s.Insert(new Quad { Bounds = Rect(10, 10, 70, 70), ContentMask = all, Background = Rgba(0xffffff33), CornerRadii = Corners<ScaledPixels>.All(new(14)) });
        s.Insert(new BackdropFilter { Bounds = Rect(95, 10, 70, 70), ContentMask = Mask(60, 50, 100, 20), Filter = ElementFilter.Of(FilterFunction.Grayscale(), FilterFunction.Blur(Px(2))), Scale = 1 });
        // Inside a layer: the backdrop is the layer's own drawing.
        s.PushEffect(new EffectParams(ElementFilter.Of(FilterFunction.Opacity(0.9f)), 1, all));
        s.Insert(new Quad { Bounds = Rect(180, 10, 70, 120), ContentMask = all, Background = RedToBlue });
        s.Insert(new BackdropFilter { Bounds = Rect(190, 40, 50, 50), ContentMask = all, Filter = ElementFilter.Of(FilterFunction.Invert(), FilterFunction.Blur(Px(3))), Scale = 1 });
        s.PopEffect();
        // Painted after: unfiltered.
        s.Insert(new Quad { Bounds = Rect(30, 95, 120, 30), ContentMask = all, Background = Rgb(0x222222) });
    });

    [Fact]
    public void MonochromeSpritesFromAtlas() => _compare.AssertMatches(nameof(MonochromeSpritesFromAtlas), 96, 64, (s, atlas) =>
    {
        AtlasTile ring = atlas.GetOrInsertWith(AtlasKey.ForSvg(1, new(new(24), new(24))), _ => RingCoverage(24))!.Value;
        ContentMask<ScaledPixels> mask = Mask(96, 64);
        s.Insert(new MonochromeSprite { Tile = ring, Bounds = Rect(4, 4, 24, 24), ContentMask = mask, Color = Rgb(0x000000), Transformation = TransformationMatrix.Unit });
        s.Insert(new MonochromeSprite { Tile = ring, Bounds = Rect(30.6f, 4.4f, 24, 24), ContentMask = mask, Color = Rgba(0xff000099), Transformation = TransformationMatrix.Unit });
        s.Insert(new MonochromeSprite { Tile = ring, Bounds = Rect(60, 30, 24, 24), ContentMask = Mask(12, 30, 66, 30), Color = Rgb(0x0000ff), Transformation = TransformationMatrix.Unit });
    }, tolerance: 1, maxDifferingFraction: 0);

    // Port-only: monochrome sprites filled with a background spanning their text element (background-clip: text).
    [Fact]
    public void FilledMonochromeSprites() => _compare.AssertMatches(nameof(FilledMonochromeSprites), 120, 64, (s, atlas) =>
    {
        AtlasTile ring = atlas.GetOrInsertWith(AtlasKey.ForSvg(1, new(new(24), new(24))), _ => RingCoverage(24))!.Value;
        ContentMask<ScaledPixels> mask = Mask(120, 64);
        var rainbow = new SpriteFill(Background.LinearGradient(90, [new(Rgb(0xff0000), 0), new(Rgb(0x00ff00), 0.5f), new(Rgb(0x0000ff), 1)]), Rect(4, 4, 84, 24));
        for (int i = 0; i < 3; i++)
        {
            s.Insert(new MonochromeSprite { Tile = ring, Bounds = Rect(4 + (i * 30), 4, 24, 24), ContentMask = mask, Color = Rgb(0xff0000), Transformation = TransformationMatrix.Unit, Fill = s.AddSpriteFill(rainbow) });
        }
        var twoStop = new SpriteFill(Background.LinearGradient(0, new LinearColorStop(Rgb(0x112233), 0), new LinearColorStop(Rgba(0xff880080), 1)), Rect(4, 34, 24, 24));
        s.Insert(new MonochromeSprite { Tile = ring, Bounds = Rect(4, 34, 24, 24), ContentMask = mask, Color = Rgb(0x112233), Transformation = TransformationMatrix.Unit, Fill = s.AddSpriteFill(twoStop) });
        var rings = new SpriteFill(Background.RepeatingRadialGradient(RadialGradientShape.Circle, RadialGradientExtent.ClosestSide,
            [new(Rgb(0x000000), 0), new(Rgb(0x000000), 2), new(Rgb(0xff00ff), 2), new(Rgb(0xff00ff), 4)], units: GradientStopUnits.Pixels), Rect(34, 34, 24, 24));
        s.Insert(new MonochromeSprite { Tile = ring, Bounds = Rect(34, 34, 24, 24), ContentMask = Mask(14, 30, 40, 30), Color = Rgb(0x000000), Transformation = TransformationMatrix.Unit, Fill = s.AddSpriteFill(rings) });
        s.Insert(new MonochromeSprite { Tile = ring, Bounds = Rect(64, 34, 24, 24), ContentMask = mask, Color = Rgb(0x0000ff), Transformation = TransformationMatrix.Unit });
    }, tolerance: 2, maxDifferingFraction: 0.002);

    [Fact]
    public void ManyPrimitivesWithInterleavedBatches() => _compare.AssertMatches(nameof(ManyPrimitivesWithInterleavedBatches), 320, 240, (s, atlas) =>
    {
        AtlasTile glyph = atlas.GetOrInsertWith(AtlasKey.ForSvg(2, new(new(10), new(10))), _ => RingCoverage(10))!.Value;
        AtlasTile image = atlas.GetOrInsertWith(AtlasKey.ForImage(2, 0), _ => Checker(8, 8))!.Value;
        ContentMask<ScaledPixels> mask = Mask(320, 240);
        var random = new Random(1234);
        for (int i = 0; i < 400; i++)
        {
            float x = random.Next(0, 300), y = random.Next(0, 220);
            switch (i % 6)
            {
                case 0:
                    s.Insert(new Quad { Bounds = Rect(x, y, 20, 14), ContentMask = mask, Background = Hsla((i % 37) / 37f, 0.7f, 0.5f, 0.8f), CornerRadii = Corners<ScaledPixels>.All(new(i % 7)), BorderColor = Black(), BorderWidths = Edges<ScaledPixels>.All(new(i % 3)) });
                    break;
                case 1:
                    s.Insert(new MonochromeSprite { Tile = glyph, Bounds = Rect(x, y, 10, 10), ContentMask = mask, Color = Hsla((i % 11) / 11f, 1, 0.3f, 1), Transformation = TransformationMatrix.Unit });
                    break;
                case 2:
                    s.Insert(new Underline { Bounds = Rect(x, y, 30, 4), ContentMask = mask, Color = Rgb(0x006600), Thickness = new(1), Wavy = i % 4 == 0 });
                    break;
                case 3:
                    s.Insert(new PolychromeSprite { Tile = image, Bounds = Rect(x, y, 8, 8), ContentMask = mask, Opacity = 0.9f });
                    break;
                case 4:
                    s.Insert(new Shadow { Bounds = Rect(x - 6, y - 6, 28, 28), ContentMask = mask, Color = Rgba(0x00000040), BlurRadius = new(2), ShapeBounds = Rect(x, y, 16, 16), ShapeCornerRadii = Corners<ScaledPixels>.All(new(3)) });
                    break;
                default:
                    using (var tri = new PathBuilder())
                    {
                        tri.MoveTo(new(new(x), new(y))).LineTo(new(new(x + 18), new(y + 3))).LineTo(new(new(x + 6), new(y + 16))).Close();
                        s.InsertPath(tri.Vertices.AsReadOnlySpan(), tri.ContourEnds.AsReadOnlySpan(), Rgba(0x9900ccaa), FillRule.NonZero, mask);
                    }
                    break;
            }
        }
    });

    [Fact]
    public void TranslucentClearColor() => _compare.AssertMatches(nameof(TranslucentClearColor), 32, 32, (s, _) =>
        s.Insert(new Quad { Bounds = Rect(4, 4, 20, 20), ContentMask = Mask(32, 32), Background = Rgba(0xffffff80), CornerRadii = Corners<ScaledPixels>.All(new(6)) }),
        clearColor: 0x80000040);

    private static void Circle(PathBuilder path, float cx, float cy, float r)
    {
        const float k = 0.5522848f;
        path.MoveTo(new(new(cx + r), new(cy)));
        path.CubicTo(new(new(cx + r), new(cy + (k * r))), new(new(cx + (k * r)), new(cy + r)), new(new(cx), new(cy + r)));
        path.CubicTo(new(new(cx - (k * r)), new(cy + r)), new(new(cx - r), new(cy + (k * r))), new(new(cx - r), new(cy)));
        path.CubicTo(new(new(cx - r), new(cy - (k * r))), new(new(cx - (k * r)), new(cy - r)), new(new(cx), new(cy - r)));
        path.CubicTo(new(new(cx + (k * r)), new(cy - r)), new(new(cx + r), new(cy - (k * r))), new(new(cx + r), new(cy)));
        path.Close();
    }

    /// <summary>A premultiplied BGRA checkerboard with translucent cells.</summary>
    internal static RasterizedTile Checker(int w, int h)
    {
        var bytes = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = ((y * w) + x) * 4;
                bool odd = ((x / 2) + (y / 2)) % 2 == 1;
                byte a = odd ? (byte)255 : (byte)128;
                (byte r, byte g, byte b) = odd ? ((byte)200, (byte)30, (byte)(x * 255 / w)) : ((byte)0, (byte)(y * 128 / h), (byte)100);
                bytes[i + 0] = b;
                bytes[i + 1] = g;
                bytes[i + 2] = r;
                bytes[i + 3] = a;
            }
        }
        return new RasterizedTile(new(new(w), new(h)), bytes);
    }

    /// <summary>Antialiased ring coverage, standing in for a rasterized glyph or SVG.</summary>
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
}
