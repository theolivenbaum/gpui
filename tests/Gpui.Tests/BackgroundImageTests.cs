using Gpui.Renderer.Software;
using Gpui.Svg;
using Gpui.Text;

namespace Gpui.Tests;

/// <summary>Port-only: CSS background images (<see cref="Style.BackgroundLayers"/>) and their geometry.</summary>
public sealed class BackgroundImageTests
{
    private static readonly Bounds<Pixels> Area = new(new Point<Pixels>(10, 20), new Size<Pixels>(100, 50));

    private static BackgroundTileGeometry Resolve(BackgroundLayer layer, float iw = 20, float ih = 10, Bounds<Pixels>? area = null) =>
        layer.Resolve(area ?? Area, new Size<Pixels>(iw, ih), new Pixels(16));

    private static readonly BackgroundLayer Layer = BackgroundLayer.FromImage("x.png");

    [Fact]
    public void AutoSizeIsTheImagesOwnSizeAtTheAreasOrigin()
    {
        BackgroundTileGeometry g = Resolve(Layer);
        Assert.Equal(new Point<Pixels>(10, 20), g.Origin);
        Assert.Equal(new Size<Pixels>(20, 10), g.Tile);
        Assert.Equal(new Size<Pixels>(20, 10), g.Step);
        Assert.True(g.RepeatX && g.RepeatY);
    }

    [Fact]
    public void PercentPositionsPlaceTheTileInTheFreeSpace()
    {
        // CSS: (area - tile) × p; a calc() adds pixels (`right 5px` = calc(100% - 5px)).
        BackgroundTileGeometry g = Resolve(Layer with { PositionX = DefiniteLength.Fraction(0.5f), PositionY = DefiniteLength.Calc(1, Px(-5)) });
        Assert.Equal(new Point<Pixels>(10 + 40, 20 + 40 - 5), g.Origin);
    }

    [Fact]
    public void CoverAndContainKeepTheRatio()
    {
        var area = new Bounds<Pixels>(default, new Size<Pixels>(100, 80));
        Assert.Equal(new Size<Pixels>(160, 80), Resolve(Layer with { Size = BackgroundSize.Cover }, area: area).Tile);
        Assert.Equal(new Size<Pixels>(100, 50), Resolve(Layer with { Size = BackgroundSize.Contain }, area: area).Tile);
        // One explicit side: the other from the ratio; fractions are of the area.
        Assert.Equal(new Size<Pixels>(30, 15), Resolve(Layer with { Size = BackgroundSize.Of(Px(30), Length.Auto) }).Tile);
        Assert.Equal(new Size<Pixels>(25, 25), Resolve(Layer with { Size = BackgroundSize.Of(DefiniteLength.Fraction(0.25f), DefiniteLength.Fraction(0.5f)) }).Tile);
    }

    [Fact]
    public void RoundFitsWholeCopiesAndRescalesAnAutoSide()
    {
        BackgroundTileGeometry g = Resolve(Layer with { Size = BackgroundSize.Of(Px(30), Length.Auto), RepeatX = BackgroundRepeatStyle.Round, RepeatY = BackgroundRepeatStyle.Repeat });
        Assert.Equal(100f / 3, g.Tile.Width.Value, 4);
        Assert.Equal(15 * (100f / 3) / 30, g.Tile.Height.Value, 4);
    }

    [Fact]
    public void SpaceSpreadsWholeCopiesFromEdgeToEdge()
    {
        BackgroundTileGeometry g = Resolve(Layer with { Size = BackgroundSize.Of(Px(30), Px(10)), RepeatX = BackgroundRepeatStyle.Space,
            RepeatY = BackgroundRepeatStyle.NoRepeat, PositionX = DefiniteLength.Fraction(0.5f) });
        Assert.Equal(10f, g.Origin.X.Value); // the position is ignored
        Assert.Equal(35f, g.Step.Width.Value);
        Assert.True(g.RepeatX);
        Assert.False(g.RepeatY);
        // Only one copy fits: placed by the position, not repeated.
        BackgroundTileGeometry one = Resolve(Layer with { Size = BackgroundSize.Of(Px(60), Px(10)), RepeatX = BackgroundRepeatStyle.Space, PositionX = DefiniteLength.Fraction(0.5f) });
        Assert.Equal(30f, one.Origin.X.Value);
        Assert.False(one.RepeatX);
    }

    [Fact]
    public void InnerBoxesShrinkTheRadii()
    {
        var border = new Bounds<Pixels>(default, new Size<Pixels>(100, 60));
        (Bounds<Pixels> padding, Corners<Pixels> radii) = Window.BoxOf(BackgroundBox.PaddingBox, border, new Edges<Pixels>(4, 4, 4, 4), new Edges<Pixels>(6, 6, 6, 6),
            new Corners<Pixels>(10, 2, 10, 10));
        Assert.Equal(new Bounds<Pixels>(new Point<Pixels>(4, 4), new Size<Pixels>(92, 52)), padding);
        Assert.Equal(new Corners<Pixels>(6, 0, 6, 6), radii);
        (Bounds<Pixels> content, Corners<Pixels> contentRadii) = Window.BoxOf(BackgroundBox.ContentBox, border, new Edges<Pixels>(4, 4, 4, 4), new Edges<Pixels>(6, 6, 6, 6),
            new Corners<Pixels>(10, 2, 10, 10));
        Assert.Equal(new Bounds<Pixels>(new Point<Pixels>(10, 10), new Size<Pixels>(80, 40)), content);
        Assert.Equal(new Corners<Pixels>(0, 0, 0, 0), contentRadii);
    }

    /// <summary>A 4×2 image: a red pixel then three blue ones per row.</summary>
    internal static RenderImage Stripe()
    {
        byte[] bgra = new byte[4 * 2 * 4];
        for (int y = 0; y < 2; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                int i = ((y * 4) + x) * 4;
                (bgra[i], bgra[i + 1], bgra[i + 2], bgra[i + 3]) = x == 0 ? ((byte)0, (byte)0, (byte)255, (byte)255) : ((byte)255, (byte)0, (byte)0, (byte)255);
            }
        }
        return RenderImage.FromBgra(4, 2, bgra);
    }

    private static char At(Framebuffer fb, int x, int y)
    {
        uint p = fb.GetPixel(x, y);
        int r = (int)((p >> 16) & 0xff), g = (int)((p >> 8) & 0xff), b = (int)(p & 0xff);
        return (r, g, b) switch
        {
            ( > 240, < 10, < 10) => 'r',
            ( < 10, < 10, > 240) => 'b',
            ( > 240, > 240, > 240) => 'w',
            _ => '?',
        };
    }

    private static string Row(Framebuffer fb, int y, int x0, int x1) => new([.. Enumerable.Range(x0, x1 - x0).Select(x => At(fb, x, y))]);

    [Fact]
    public void ImageLayersRepeatInsideTheBorderBox()
    {
        RenderImage stripe = Stripe();
        var snapshots = new SnapshotRenderer(new OpenTypeTextSystem());
        Framebuffer fb = snapshots.Render((_, _) => Div().M(Px(2)).W(Px(16)).H(Px(4)).BackgroundImage(stripe), new Size<Pixels>(20, 8));
        Assert.Equal("wwrbbbrbbbrbbbrbbbww", Row(fb, 3, 0, 20));
        // Without layers nothing is drawn, as before.
        Framebuffer none = snapshots.Render((_, _) => Div().M(Px(2)).W(Px(16)).H(Px(4)), new Size<Pixels>(20, 8));
        Assert.Equal("wwwwwwwwwwwwwwwwwwww", Row(none, 3, 0, 20));
    }

    [Fact]
    public void SpacedCopiesLeaveGapsAndNoRepeatPaintsOne()
    {
        RenderImage stripe = Stripe();
        var snapshots = new SnapshotRenderer(new OpenTypeTextSystem());
        // 4 px copies across 19 px: four copies, 1 px gaps.
        Framebuffer spaced = snapshots.Render((_, _) => Div().W(Px(19)).H(Px(2)).BackgroundLayers(BackgroundLayer.FromImage(stripe) with
        {
            RepeatX = BackgroundRepeatStyle.Space,
            RepeatY = BackgroundRepeatStyle.NoRepeat,
        }), new Size<Pixels>(20, 4));
        Assert.Equal("rbbbwrbbbwrbbbwrbbbw", Row(spaced, 1, 0, 20));
        Framebuffer single = snapshots.Render((_, _) => Div().W(Px(18)).H(Px(2)).BackgroundLayers(BackgroundLayer.FromImage(stripe) with
        {
            RepeatX = BackgroundRepeatStyle.NoRepeat,
            PositionX = DefiniteLength.Fraction(1),
        }), new Size<Pixels>(20, 4));
        Assert.Equal("wwwwwwwwwwwwwwrbbbww", Row(single, 1, 0, 20));
    }

    [Fact]
    public void SvgLayersRasterizeAtTheCopysDeviceSize()
    {
        RenderImage svg = ImageLoading.RenderSvg(SvgDocument.Parse(
            """<svg xmlns="http://www.w3.org/2000/svg" width="4" height="2"><rect width="1" height="2" fill="#f00"/><rect x="1" width="3" height="2" fill="#00f"/></svg>"""),
            ImageLoading.SvgImageScale);
        var snapshots = new SnapshotRenderer(new OpenTypeTextSystem());
        Framebuffer fb = snapshots.Render((_, _) => Div().W(Px(8)).H(Px(2)).BackgroundImage(svg), new Size<Pixels>(8, 2), new SnapshotOptions(2));
        // At 2x each image pixel is two device pixels.
        Assert.Equal("rrbbbbbbrrbbbbbb", Row(fb, 1, 0, 16));
    }

    [Fact]
    public void LayersStackTopFirstAndClipToTheRoundedBox()
    {
        RenderImage stripe = Stripe();
        var snapshots = new SnapshotRenderer(new OpenTypeTextSystem());
        // A red fill on top of the image covers it.
        Framebuffer fb = snapshots.Render((_, _) => Div().W(Px(16)).H(Px(16)).BackgroundLayers(BackgroundLayer.FromFill(Rgb(0xff0000)), BackgroundLayer.FromImage(stripe)),
            new Size<Pixels>(16, 16));
        Assert.Equal("rrrrrrrrrrrrrrrr", Row(fb, 8, 0, 16));
        // Rounded corners clip the image.
        Framebuffer rounded = snapshots.Render((_, _) => Div().W(Px(16)).H(Px(16)).Rounded(Px(8)).BackgroundImage(stripe), new Size<Pixels>(16, 16));
        Assert.Equal('w', At(rounded, 0, 0));
        Assert.Equal('b', At(rounded, 7, 0));
        Assert.Equal('r', At(rounded, 4, 8));
    }
}
