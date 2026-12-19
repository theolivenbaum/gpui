namespace Gpui.Platform.Wayland.Tests;

/// <summary>Ports of Rust's <c>rounded_rect_tests</c> (wayland/window.rs): the blur region of a window with rounded corners.</summary>
public sealed class WaylandRoundedRectTests
{
    private static List<(int, int, int, int)> Rectangles((int X, int Y, int Width, int Height) area, Corners<Pixels> radii)
    {
        var rectangles = new List<(int, int, int, int)>();
        WaylandWindow.AddRoundedRect(area, radii, (x, y, w, h) => rectangles.Add((x, y, w, h)));
        return rectangles;
    }

    [Fact]
    public void SquareCorners() => Assert.Equal([(10, 20, 8, 8)], Rectangles((10, 20, 8, 8), default));

    [Fact]
    public void IndependentCorners()
    {
        var radii = new Corners<Pixels>(new Pixels(4), new Pixels(0), new Pixels(4), new Pixels(0));
        Assert.Equal(
            [(12, 20, 6, 1), (11, 21, 7, 1), (10, 22, 8, 1), (10, 23, 8, 1), (10, 27, 6, 1), (10, 26, 7, 1), (10, 25, 8, 1), (10, 24, 8, 1)],
            Rectangles((10, 20, 8, 8), radii));
    }

    [Fact]
    public void ClampsRadii()
    {
        Assert.Equal(Rectangles((10, 20, 10, 6), Corners<Pixels>.All(new Pixels(3))), Rectangles((10, 20, 10, 6), Corners<Pixels>.All(new Pixels(100))));
        Assert.Equal(Rectangles((10, 20, 10, 6), default), Rectangles((10, 20, 10, 6), Corners<Pixels>.All(new Pixels(-1))));
    }

    [Fact]
    public void EmptyArea()
    {
        foreach ((int w, int h) in ((int, int)[])[(0, 10), (10, 0), (-1, 10), (10, -1)])
        {
            Assert.Empty(Rectangles((10, 20, w, h), Corners<Pixels>.All(new Pixels(4))));
        }
    }
}
