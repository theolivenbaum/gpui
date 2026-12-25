using Gpui.Renderer.Software;
using Gpui.Text;

namespace Gpui.Tests;

/// <summary>Port-only: CSS <c>border-image</c> (<see cref="Style.BorderImage"/>).</summary>
public sealed class BorderImageTests
{
    private static readonly Bounds<Pixels> Box = new(default, new Size<Pixels>(120, 60));

    private static Bounds<Pixels> Rect(float x, float y, float w, float h) => new(new Point<Pixels>(x, y), new Size<Pixels>(w, h));

    [Fact]
    public void GraustufeEdgeLaysOutCornersAndCenteredRepeats()
    {
        // url() 4 / 4px / 0 3px 3px 0 repeat on a 12×12 image and a 1 px border.
        BorderImage image = BorderImage.FromImage("edge.svg", 4, BorderImageRepeat.Repeat) with
        {
            Width = new(Px(4), Px(4), Px(4), Px(4)),
            Outset = new(Px(0), Px(3), Px(3), Px(0)),
        };
        BorderImageLayout layout = BorderImageLayout.Resolve(image, Box, new Edges<Pixels>(1, 1, 1, 1), new Size<Pixels>(12, 12));
        Assert.Equal(8, layout.Parts.Length); // no fill: four corners, four edges
        Assert.Equal(Rect(0, 0, 4, 4), layout.Parts[0].Destination);
        Assert.Equal(Rect(119, 0, 4, 4), layout.Parts[1].Destination);
        Assert.Equal(Rect(119, 59, 4, 4), layout.Parts[2].Destination);
        Assert.Equal(Rect(8, 0, 4, 4), layout.Parts[1].Source);
        BorderImagePart top = layout.Parts[4];
        Assert.Equal(Rect(4, 0, 115, 4), top.Destination);
        Assert.True(top.Tiled && top.RepeatX && !top.RepeatY);
        Assert.Equal(new Size<Pixels>(4, 4), top.Tile);
        Assert.Equal(4 + ((115 - 4) / 2f), top.TileOrigin.X.Value); // centered
        Assert.Equal(1f, layout.MaxMagnification);
    }

    [Fact]
    public void WidthsScaleDownTogetherAndSpaceRoundFit()
    {
        BorderImage image = BorderImage.FromImage("nine.svg", 10, BorderImageRepeat.Round) with { Width = new(Px(40), Px(40), Px(40), Px(40)), Fill = true };
        BorderImageLayout layout = BorderImageLayout.Resolve(image, Box, new Edges<Pixels>(10, 10, 10, 10), new Size<Pixels>(30, 30));
        // 40 + 40 > 60: every width × 60/80.
        Assert.Equal(Rect(0, 0, 30, 30), layout.Parts[0].Destination);
        BorderImagePart top = layout.Parts[4];
        Assert.Equal(60f, top.Destination.Size.Width.Value);
        // A 10 px slice at 3× is 30 px; round fits two across 60.
        Assert.Equal(30f, top.Tile.Width.Value, 4);
        Assert.Equal(6, layout.Parts.Length); // the box is only as tall as two edges: no side or middle parts

        BorderImageLayout spaced = BorderImageLayout.Resolve(BorderImage.FromImage("nine.svg", 10, BorderImageRepeat.Space), Box, new Edges<Pixels>(10, 10, 10, 10),
            new Size<Pixels>(30, 30));
        BorderImagePart spacedTop = spaced.Parts[4];
        // 100 px edge, 10 px tiles: ten tiles, no space left.
        Assert.Equal(10f, spacedTop.Step.Width.Value, 4);
    }

    [Fact]
    public void LoadedImageReplacesTheBorder()
    {
        RenderImage red = RenderImage.FromBgra(3, 3, [.. Enumerable.Range(0, 9).SelectMany(_ => new byte[] { 0, 0, 255, 255 })]);
        var snapshots = new SnapshotRenderer(new OpenTypeTextSystem());
        Framebuffer fb = snapshots.Render((_, _) => Div().M(Px(2)).Size(Px(12)).BorderW(Px(2)).BorderColor(Rgb(0x0000ff)).BorderImage(BorderImage.FromImage(red, 1)),
            new Size<Pixels>(16, 16));
        uint edge = fb.GetPixel(3, 8), inside = fb.GetPixel(8, 8);
        Assert.Equal(0xFFFF0000u, edge);
        Assert.Equal(0xFFFFFFFFu, inside); // no fill
        // Without a border image: the blue border.
        Framebuffer plain = snapshots.Render((_, _) => Div().M(Px(2)).Size(Px(12)).BorderW(Px(2)).BorderColor(Rgb(0x0000ff)), new Size<Pixels>(16, 16));
        Assert.Equal(0xFF0000FFu, plain.GetPixel(3, 8));
    }
}
