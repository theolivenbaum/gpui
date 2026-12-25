using Gpui.Renderer.Software;

namespace Gpui.Tests;

/// <summary>Port-only: repeating gradients, pixel stop positions and gradient tiles (CSS background-size/-position/-repeat).</summary>
public sealed class RepeatingGradientTests
{
    private static readonly Hsla Red = Rgb(0xff0000);
    private static readonly Hsla Blue = Rgb(0x0000ff);

    private static Bounds<ScaledPixels> Rect(float x, float y, float w, float h) => new(new(new(x), new(y)), new(new(w), new(h)));

    private static Framebuffer Fill(Background background, int width = 100, int height = 20)
    {
        var scene = new Scene();
        scene.Insert(new Quad { Bounds = Rect(0, 0, width, height), ContentMask = new(Rect(0, 0, width, height)), Background = background });
        scene.Finish();
        var target = new Framebuffer();
        target.Resize(width, height);
        new SoftwareRenderer { ClearColor = 0xFFFFFFFF }.Draw(scene, target);
        return target;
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

    private static string Row(Framebuffer fb, int y, params int[] xs) => new([.. xs.Select(x => At(fb, x, y))]);

    private static LinearColorStop[] Stripes(float a, float b) => [new(Red, 0), new(Red, a), new(Blue, a), new(Blue, b)];

    [Fact]
    public void RepeatingLinearGradientRepeatsItsStops()
    {
        Framebuffer fb = Fill(Background.RepeatingLinearGradient(90, Stripes(0.1f, 0.2f)));
        Assert.Equal("rbrbrb", Row(fb, 10, 5, 15, 25, 35, 85, 95));
        // Without repeating, the last stop's color continues.
        Framebuffer plain = Fill(Background.LinearGradient(90, Stripes(0.1f, 0.2f)));
        Assert.Equal("rbbbbb", Row(plain, 10, 5, 15, 25, 35, 85, 95));
    }

    [Fact]
    public void PixelStopsRepeatInLogicalPixels()
    {
        Background stripes = Background.RepeatingLinearGradient(90, Stripes(4, 8), GradientStopUnits.Pixels);
        Assert.Equal("rbrbr", Row(Fill(stripes), 10, 2, 6, 10, 14, 98));
        // At scale 2 a 4px stripe is 8 device pixels.
        Assert.Equal("rrbbr", Row(Fill(stripes.AtDeviceScale(2)), 10, 2, 6, 10, 14, 18));
        // Diagonal stripes: the period along a 45° line in 100x100.
        Framebuffer diagonal = Fill(Background.RepeatingLinearGradient(135, Stripes(5, 10), GradientStopUnits.Pixels), 100, 100);
        Assert.Equal(At(diagonal, 10, 10), At(diagonal, 17, 17)); // 7·√2 ≈ 9.9 ≈ one period apart
    }

    [Fact]
    public void TilesRepeatTheGradient()
    {
        Background half = Background.LinearGradient(90, Stripes(0.5f, 1));
        Framebuffer tiled = Fill(half.WithTile(new GradientTile(Px(20), Px(10))));
        Assert.Equal("rbrbrb", Row(tiled, 3, 5, 15, 25, 35, 85, 95));
        Assert.Equal("rbrbrb", Row(tiled, 17, 5, 15, 25, 35, 85, 95));

        // An offset moves the first tile; tiles repeat both ways from it.
        Framebuffer shifted = Fill(half.WithTile(new GradientTile(Px(20), Px(10), X: Px(10))));
        Assert.Equal("brbr", Row(shifted, 3, 5, 15, 25, 35));

        // A fraction size: two tiles across.
        Framebuffer fraction = Fill(half.WithTile(new GradientTile(DefiniteLength.Fraction(0.5f), DefiniteLength.Fraction(1))));
        Assert.Equal("rbrb", Row(fraction, 10, 10, 40, 60, 90));
    }

    [Fact]
    public void NonRepeatingTilesLeaveTheRestTransparent()
    {
        Background half = Background.LinearGradient(90, Stripes(0.5f, 1));
        Framebuffer single = Fill(half.WithTile(new GradientTile(Px(20), Px(10), X: Px(10), Y: Px(5), Repeat: BackgroundRepeat.NoRepeat)));
        Assert.Equal("wrbw", Row(single, 8, 5, 15, 25, 35));
        Assert.Equal("wwww", Row(single, 2, 5, 15, 25, 35));

        Framebuffer row = Fill(half.WithTile(new GradientTile(Px(20), Px(10), Repeat: BackgroundRepeat.RepeatX)));
        Assert.Equal("rbrb", Row(row, 5, 5, 15, 65, 75));
        Assert.Equal("wwww", Row(row, 15, 5, 15, 65, 75));

        // Percent positions follow CSS: (box - tile) × fraction; 100% puts the tile at the far edge.
        Framebuffer end = Fill(half.WithTile(new GradientTile(Px(20), Px(20), X: DefiniteLength.Fraction(1), Repeat: BackgroundRepeat.NoRepeat)));
        Assert.Equal("wrb", Row(end, 10, 75, 85, 95));
    }

    [Fact]
    public void RepeatingRadialGradientDrawsRings()
    {
        Background rings = Background.RepeatingRadialGradient(RadialGradientShape.Circle, RadialGradientExtent.ClosestSide,
            Stripes(5, 10), units: GradientStopUnits.Pixels);
        Framebuffer fb = Fill(rings, 100, 100);
        // From the center (50, 50): radius 2 red, 7 blue, 12 red, 17 blue.
        Assert.Equal("rbrb", Row(fb, 50, 52, 57, 62, 67));
    }

    [Fact]
    public void TilingRequiresAStopTable()
    {
        Background twoStop = Background.LinearGradient(90, new LinearColorStop(Red, 0), new LinearColorStop(Blue, 1));
        Assert.Throws<InvalidOperationException>(() => twoStop.WithTile(new GradientTile(Px(1), Px(1))));
        Assert.Throws<InvalidOperationException>(() => Background.LinearGradient(90, Stripes(0.5f, 1)).WithTile(new GradientTile(Rems(1), Px(1))));
        // Equality sees the new properties.
        Background a = Background.RepeatingLinearGradient(90, Stripes(0.5f, 1));
        Assert.NotEqual(a, Background.LinearGradient(90, Stripes(0.5f, 1)));
        Assert.NotEqual(a, a.WithTile(new GradientTile(Px(1), Px(1))));
        Assert.Equal(a.WithTile(new GradientTile(Px(1), Px(1))), a.WithTile(new GradientTile(Px(1), Px(1))));
    }

    [Fact]
    public void WindowRecordsTheDeviceScaleOnlyForDeviceLengthGradients()
    {
        Background px = Background.LinearGradient(90, Stripes(4, 8), GradientStopUnits.Pixels);
        Background fraction = Background.LinearGradient(90, Stripes(0.4f, 0.8f));
        Assert.Equal(2f, px.AtDeviceScale(2).DeviceScale);
        Assert.Equal(fraction, fraction.AtDeviceScale(2));
        Assert.Equal(1f, fraction.AtDeviceScale(2).DeviceScale);
    }
}
