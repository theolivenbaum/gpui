using Gpui.Renderer.Software;

namespace Gpui.Tests;

/// <summary>Port-only: CSS gradients with any number of stops, and radial gradients.</summary>
public sealed class GradientStopTests
{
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

    private static (int R, int G, int B) Rgb8(uint pixel) => ((int)((pixel >> 16) & 0xff), (int)((pixel >> 8) & 0xff), (int)(pixel & 0xff));

    private static void Near((int R, int G, int B) expected, uint pixel, int tolerance = 3)
    {
        (int r, int g, int b) = Rgb8(pixel);
        Assert.True(Math.Abs(r - expected.R) <= tolerance && Math.Abs(g - expected.G) <= tolerance && Math.Abs(b - expected.B) <= tolerance,
            $"expected {expected}, got ({r}, {g}, {b})");
    }

    [Fact]
    public void AutoPositionsAreSpreadAndPositionsNeverDecrease()
    {
        Background b = Background.LinearGradient(90, [
            new LinearColorStop(Rgb(0xff0000), float.NaN),
            new LinearColorStop(Rgb(0x00ff00), float.NaN),
            new LinearColorStop(Rgb(0x0000ff), 0.8f),
            new LinearColorStop(Rgb(0xffff00), 0.5f),
            new LinearColorStop(Rgb(0x000000), float.NaN),
        ]);
        float[] positions = [.. b.Gradient!.Stops.ToArray().Select(s => s.Percentage)];
        Assert.Equal([0f, 0.4f, 0.8f, 0.8f, 1f], positions);
        Assert.Equal(Rgb(0xff0000), b.Colors[0].Color);
        Assert.Equal(Rgb(0x000000), b.Colors[1].Color);
    }

    [Fact]
    public void GpuisTwoStopGradientHasNoStopTable()
    {
        Background b = Background.LinearGradient(90, new LinearColorStop(Rgb(0xff0000), 0), new LinearColorStop(Rgb(0x0000ff), 1));
        Assert.Null(b.Gradient);
    }

    [Fact]
    public void EqualStopTablesAreEqualBackgrounds()
    {
        Background a = Background.LinearGradient(45, [new LinearColorStop(Rgb(0xff0000), 0), new LinearColorStop(Rgb(0x00ff00), 0.5f), new LinearColorStop(Rgb(0x0000ff), 1)]);
        Background b = Background.LinearGradient(45, [new LinearColorStop(Rgb(0xff0000), 0), new LinearColorStop(Rgb(0x00ff00), 0.5f), new LinearColorStop(Rgb(0x0000ff), 1)]);
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, a.Opacity(0.5f));
        Assert.Equal(0.5f, a.Opacity(0.5f).GradientOpacity);
    }

    // Three stops left to right: red at 0, green at 50 %, blue at 100 % (sRGB, no Oklab).
    [Fact]
    public void ThreeStopLinearGradientPassesThroughTheMiddleStop()
    {
        Framebuffer fb = Fill(Background.LinearGradient(90, [new LinearColorStop(Rgb(0xff0000), 0), new LinearColorStop(Rgb(0x00ff00), 0.5f), new LinearColorStop(Rgb(0x0000ff), 1)]));
        Near((250, 5, 0), fb.GetPixel(1, 10), 6);
        Near((0, 255, 0), fb.GetPixel(50, 10), 6);
        Near((128, 128, 0), fb.GetPixel(25, 10), 6);
        Near((0, 128, 128), fb.GetPixel(75, 10), 6);
        Near((0, 5, 250), fb.GetPixel(98, 10), 6);
    }

    // Stops at the same position switch colors without a blend (CSS hard stops).
    [Fact]
    public void HardStopsDoNotBlend()
    {
        Framebuffer fb = Fill(Background.LinearGradient(90, [new LinearColorStop(Rgb(0xff0000), 0), new LinearColorStop(Rgb(0xff0000), 0.5f), new LinearColorStop(Rgb(0x0000ff), 0.5f), new LinearColorStop(Rgb(0x0000ff), 1)]));
        Near((255, 0, 0), fb.GetPixel(48, 10));
        Near((0, 0, 255), fb.GetPixel(51, 10));
    }

    // CSS interpolates premultiplied: from transparent to blue there is no gray fringe.
    [Fact]
    public void StopTablesInterpolatePremultiplied()
    {
        Framebuffer fb = Fill(Background.LinearGradient(90, [new LinearColorStop(Hsla.TransparentBlack, 0), new LinearColorStop(Rgb(0x0000ff), 1)]));
        (int r, int g, int b) = Rgb8(fb.GetPixel(50, 10));
        Assert.True(r >= 120 && g >= 120 && b >= 250, $"({r}, {g}, {b})");
    }

    // A closest-side circle centered in a 100×100 box: radius 50, the last color beyond it.
    [Fact]
    public void RadialGradientsReachTheirEndingShape()
    {
        Background radial = Background.RadialGradient(RadialGradientShape.Circle, RadialGradientExtent.ClosestSide,
            [new LinearColorStop(Rgb(0xffffff), 0), new LinearColorStop(Rgb(0x000000), 1)]);
        Framebuffer fb = Fill(radial, 100, 100);
        Near((255, 255, 255), fb.GetPixel(50, 50), 8);
        Near((128, 128, 128), fb.GetPixel(75, 50), 6); // half the closest side
        Near((0, 0, 0), fb.GetPixel(99, 50), 6);
        Near((0, 0, 0), fb.GetPixel(2, 2), 6);       // beyond the shape: the last color
    }

    [Fact]
    public void RadialExtentsFollowCss()
    {
        GradientStops Shape(RadialGradientShape shape, RadialGradientExtent extent) =>
            Background.RadialGradient(shape, extent, [new LinearColorStop(Rgb(0), 0), new LinearColorStop(Rgb(0), 1)]).Gradient!;
        // A 200×100 box with the center at (50, 25).
        Assert.Equal((50f, 25f), Shape(RadialGradientShape.Ellipse, RadialGradientExtent.ClosestSide).Radii(200, 100, 50, 25));
        Assert.Equal((150f, 75f), Shape(RadialGradientShape.Ellipse, RadialGradientExtent.FarthestSide).Radii(200, 100, 50, 25));
        Assert.Equal((25f, 25f), Shape(RadialGradientShape.Circle, RadialGradientExtent.ClosestSide).Radii(200, 100, 50, 25));
        (float rx, float ry) = Shape(RadialGradientShape.Circle, RadialGradientExtent.FarthestCorner).Radii(200, 100, 50, 25);
        Assert.Equal(MathF.Sqrt((150 * 150) + (75 * 75)), rx, 3);
        Assert.Equal(rx, ry);
        (rx, ry) = Shape(RadialGradientShape.Ellipse, RadialGradientExtent.FarthestCorner).Radii(200, 100, 50, 25);
        Assert.Equal(150 * MathF.Sqrt(2), rx, 3);
        Assert.Equal(75 * MathF.Sqrt(2), ry, 3);
    }

    [Fact]
    public void DivsPaintStopTableGradients()
    {
        Background b = ColorFunctions.LinearGradient(180, LinearColorStop(Rgb(0xff0000), 0), LinearColorStop(Rgb(0x00ff00), 0.5f), LinearColorStop(Rgb(0x0000ff), 1));
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() => Div().Size(Px(20)).Bg(b).Opacity(0.5f))));
        Quad quad = Assert.Single(window.Scene.Quads.AsSpan().ToArray());
        Assert.Equal(3, quad.Background.Gradient!.Stops.Length);
        Assert.Equal(0.5f, quad.Background.GradientOpacity);
    }

    [Fact]
    public void ConicProgressSweepsClockwiseFromUp()
    {
        Assert.Equal(0f, Background.ConicProgress(50, 0, 50, 50, 0), 4);
        Assert.Equal(0.25f, Background.ConicProgress(100, 50, 50, 50, 0), 4);
        Assert.Equal(0.5f, Background.ConicProgress(50, 100, 50, 50, 0), 4);
        Assert.Equal(0.75f, Background.ConicProgress(0, 50, 50, 50, 0), 4);
        // `from 90deg` starts at the right.
        Assert.Equal(0f, Background.ConicProgress(100, 50, 50, 50, 90), 4);
        Assert.Equal(0.75f, Background.ConicProgress(50, 0, 50, 50, 90), 4);
        Background conic = Background.ConicGradient(0, [new LinearColorStop(Rgb(0xff0000), float.NaN), new LinearColorStop(Rgb(0x0000ff), float.NaN)]);
        Assert.Equal(BackgroundTag.ConicGradient, conic.Tag);
        Assert.False(conic.IsTransparent);
    }

    /// <summary>
    /// The progress is the correctly rounded angle, not whatever the C library's atan2f returns: glibc's and Apple's
    /// libm differ in its last bit (glibc's atan2f gives the progress below each of these points), which moved hard
    /// stops on the center's axes by a pixel between Linux and macOS (seen under Darling).
    /// </summary>
    [Theory]
    [InlineData(17.869501f, 6.422559f, 0x3e9c1dbd)]
    [InlineData(17.95113f, -12.319675f, 0x3e1df9f8)]
    [InlineData(0.00036894006f, 3.3048894f, 0x3efffdac)]
    public void ConicProgressDoesNotDependOnTheCLibrarysAtan2f(float x, float y, int expectedBits) =>
        Assert.Equal(expectedBits, BitConverter.SingleToInt32Bits(Background.ConicProgress(x, y, 0, 0, 0)));
}
