using System.Runtime.Versioning;
using static Gpui.Platform.Wayland.Tests.WaylandTestSupport;

namespace Gpui.Platform.Wayland.Tests;

/// <summary>Client-side decorations on a compositor without xdg-decoration (Weston 13's desktop shell).</summary>
[SupportedOSPlatform("linux")]
public sealed class WaylandDecorationTests(DesktopWeston weston) : IClassFixture<DesktopWeston>
{
    private WaylandWindow PresentedWindow(WaylandPlatform platform, float width = 300, float height = 200, WindowOptions? options = null)
    {
        WaylandWindow window = OpenRawWindow(platform, width, height, options);
        var scene = new Scene();
        scene.Finish();
        window.Callbacks.RequestFrame = () => window.Draw(scene);
        window.RequestFrame();
        RunUntil(platform, () => window.CommittedFrames > 0, describe: weston.ReadLog);
        return window;
    }

    [Fact]
    public void WithoutXdgDecorationWindowsDrawTheirOwnWithAlpha()
    {
        using WaylandPlatform platform = Connect(weston);
        Assert.Equal(0, platform.DecorationManager);
        WaylandWindow window = PresentedWindow(platform, options: new WindowOptions { WindowDecorations = WindowDecorations.Server });
        // Server-side ones were asked for, but nobody can draw them.
        Assert.Equal(Decorations.Client(default), window.Decorations);
        Assert.Equal(new Size<Pixels>(300, 200), window.ContentSize);
        // Shadows and rounded corners need alpha, and no opaque region is promised.
        Assert.Equal(ShmFormat.Argb8888, window.LastCommittedBuffer!.Format);
        Assert.False(window.HasOpaqueRegion);
    }

    [Fact]
    public void ClientInsetIsLeftOutOfTheWindowGeometryUntilTheWindowIsTiled()
    {
        using WaylandPlatform platform = Connect(weston);
        WaylandWindow window = PresentedWindow(platform);
        Assert.Equal((0, 0, 300, 200), window.WindowGeometry);
        window.SetClientInset(new Pixels(10));
        Assert.Equal((10, 10, 280, 180), window.WindowGeometry);
        Assert.Equal(new Bounds<Pixels>(new Point<Pixels>(10, 10), new Size<Pixels>(280, 180)), window.WindowBounds.Bounds);

        // Maximized: every edge is tiled, so the inset goes and the surface is the configured size.
        window.Zoom();
        RunUntil(platform, () => window.IsMaximized, describe: weston.ReadLog);
        Assert.True(window.Decorations.Tiling is { Top: true, Left: true, Right: true, Bottom: true });
        Assert.Equal((0, 0, (int)window.ContentSize.Width.Value, (int)window.ContentSize.Height.Value), window.WindowGeometry);
        Assert.Equal(WestonFixture.OutputWidth, (int)window.ContentSize.Width.Value);

        // Restored: Weston sends the saved geometry (280×180); the surface adds the inset back.
        window.Zoom();
        RunUntil(platform, () => !window.IsMaximized, describe: weston.ReadLog);
        Assert.Equal(new Size<Pixels>(300, 200), window.ContentSize);
        Assert.Equal((10, 10, 280, 180), window.WindowGeometry);
    }

    [Theory]
    [InlineData(false, false, false, false, 10, 10, 280, 180)]
    [InlineData(true, false, false, false, 10, 0, 280, 190)]
    [InlineData(false, true, true, false, 0, 10, 300, 180)]
    [InlineData(true, true, true, true, 0, 0, 300, 200)]
    public void InsetByTilingMatchesRust(bool top, bool left, bool right, bool bottom, int x, int y, int width, int height)
    {
        var tiling = new Tiling(top, left, right, bottom);
        Assert.Equal((x, y, width, height), WaylandWindow.InsetByTiling(new Size<Pixels>(300, 200), new Pixels(10), tiling));
        // And back: a geometry of that size becomes the full surface.
        Assert.Equal(new Size<Pixels>(300, 200), WaylandWindow.WindowedSize(width, height, new Pixels(10), tiling));
    }
}

/// <summary>Resizing from a client-side decoration's edge: the compositor's sizes are window geometry.</summary>
[SupportedOSPlatform("linux")]
public sealed class WaylandInteractiveResizeTests(DesktopSeatWeston weston) : IClassFixture<DesktopSeatWeston>
{
    private (int, string) Xdotool(WaylandPlatform platform, params string[] args) =>
        RunUntilCompleted(platform, () => weston.RunToolAsync("xdotool", args));

    [Fact]
    public void ResizingFromTheEdgeKeepsTheInsetOutsideTheGeometry()
    {
        if (WestonFixture.FindOnPath("xdotool") is null)
        {
            Assert.Skip("xdotool is not installed.");
        }
        using WaylandPlatform platform = Connect(weston);
        WaylandWindow window = OpenRawWindow(platform, 300, 200);
        var scene = new Scene();
        scene.Finish();
        window.Callbacks.RequestFrame = () => window.Draw(scene);
        var downs = new List<MouseDownEvent>();
        window.Callbacks.Input = input =>
        {
            if (input is MouseDownEvent down)
            {
                downs.Add(down);
            }
            return new DispatchEventResult(true, false);
        };
        window.SetClientInset(new Pixels(10));
        window.RequestFrame();
        RunUntil(platform, () => window.CommittedFrames > 0, describe: weston.ReadLog);

        // The shell places new windows itself: find the surface by moving the pointer until it enters.
        (int X, int Y)? origin = null;
        for (int y = 20; y < WestonFixture.OutputHeight && origin is null; y += 40)
        {
            for (int x = 20; x < WestonFixture.OutputWidth && origin is null; x += 40)
            {
                Xdotool(platform, "mousemove", x.ToString(System.Globalization.CultureInfo.InvariantCulture), y.ToString(System.Globalization.CultureInfo.InvariantCulture));
                platform.PumpOnce(50);
                platform.ProcessPendingEvents();
                if (window.IsHovered)
                {
                    origin = (x - (int)window.MousePosition.X.Value, y - (int)window.MousePosition.Y.Value);
                }
            }
        }
        Assert.NotNull(origin);
        var (ox, oy) = origin.Value;
        // Press just inside the geometry's bottom-right corner, then hand the press to the compositor.
        Xdotool(platform, "mousemove", $"{ox + 287}", $"{oy + 187}", "mousedown", "1");
        RunUntil(platform, () => downs.Count > 0);
        window.StartWindowResize(ResizeEdge.BottomRight);
        // Several small steps, as a pointer moves.
        for (int step = 1; step <= 5; step++)
        {
            Xdotool(platform, "mousemove", $"{ox + 287 + (step * 10)}", $"{oy + 187 + (step * 6)}");
        }
        Xdotool(platform, "mouseup", "1");
        // Weston resized the geometry by (50, 30); the surface keeps 10 px of inset on every side.
        RunUntil(platform, () => window.ContentSize == new Size<Pixels>(350, 230),
            describe: () => $"size {window.ContentSize}, geometry {window.WindowGeometry}\n{weston.ReadLog()}");
        Assert.Equal((10, 10, 330, 210), window.WindowGeometry);
    }
}
