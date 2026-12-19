using System.Runtime.Versioning;
using Gpui.LayerShell;
using static Gpui.Platform.Wayland.Tests.WaylandTestSupport;

namespace Gpui.Platform.Wayland.Tests;

using Anchor = Gpui.LayerShell.Anchor;

/// <summary>
/// <see cref="WindowKind.LayerShell"/> windows on <c>zwlr_layer_shell_v1</c>, against headless Sway (wlroots); the
/// output is 640×480. Tiled toplevels opened next to a layer surface show its exclusive zone.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class WaylandLayerShellTests(SwayFixture sway) : IClassFixture<SwayFixture>
{
    private static WindowOptions LayerOptions(LayerShellOptions layer) => new()
    {
        Kind = WindowKind.LayerShell,
        LayerShell = layer,
        Titlebar = null,
        WindowBackground = WindowBackgroundAppearance.Transparent,
    };

    private WaylandWindow Presented(WaylandPlatform platform, float width, float height, WindowOptions? options = null)
    {
        WaylandWindow window = OpenRawWindow(platform, width, height, options);
        var scene = new Scene();
        scene.Finish();
        window.Callbacks.RequestFrame = () => window.Draw(scene);
        window.Callbacks.Input = _ => new DispatchEventResult(true, false);
        window.RequestFrame();
        RunUntil(platform, () => window.CommittedFrames > 0, describe: sway.ReadLog);
        return window;
    }

    [Fact]
    public void ConfiguredSizePrefersTheRequestThenTheSuggestionThenTheCurrentSize()
    {
        var current = new Size<Pixels>(7, 9);
        Assert.Equal(new Size<Pixels>(500, 200), WaylandWindow.LayerConfiguredSize((500, 200), 640, 30, current));
        Assert.Equal(new Size<Pixels>(640, 200), WaylandWindow.LayerConfiguredSize((0, 200), 640, 30, current));
        Assert.Equal(new Size<Pixels>(7, 9), WaylandWindow.LayerConfiguredSize((0, 0), 0, 0, current));
    }

    [Fact]
    public void BindsTheLayerShell()
    {
        using WaylandPlatform platform = Connect(sway);
        Assert.NotEqual(0, platform.LayerShell);
    }

    [Fact]
    public void ARequestedSizeIsKeptAndAZeroAxisTakesTheCompositorsSize()
    {
        // The example's surface: 500×200 on the bottom edge, 40px above it.
        using WaylandPlatform platform = Connect(sway);
        WaylandWindow clock = Presented(platform, 500, 200, LayerOptions(new LayerShellOptions
        {
            Namespace = "gpui",
            Anchor = Anchor.Left | Anchor.Right | Anchor.Bottom,
            Margin = (Px(0), Px(0), Px(40), Px(0)),
            KeyboardInteractivity = KeyboardInteractivity.None,
        }));
        Assert.NotEqual(0, clock.LayerSurfaceHandle);
        Assert.Equal(new Size<Pixels>(500, 200), clock.ContentSize);

        // A width of zero leaves it to the compositor, which stretches the surface between its left and right anchors.
        WaylandWindow bar = Presented(platform, 0, 30, LayerOptions(new LayerShellOptions { Anchor = Anchor.Left | Anchor.Right | Anchor.Top }));
        Assert.Equal((0u, 30u), bar.LayerRequestedSize);
        Assert.Equal(new Size<Pixels>(SwayFixture.OutputWidth, 30), bar.ContentSize);
    }

    [Fact]
    public void TheExclusiveZoneKeepsTiledWindowsOut()
    {
        using WaylandPlatform platform = Connect(sway);
        WaylandWindow panel = Presented(platform, 0, 100, LayerOptions(new LayerShellOptions
        {
            Anchor = Anchor.Left | Anchor.Right | Anchor.Bottom,
            ExclusiveZone = Px(100),
            Layer = Layer.Top,
        }));
        WaylandWindow tiled = Presented(platform, 200, 100);
        RunUntil(platform, () => tiled.ContentSize.Height.Value == SwayFixture.OutputHeight - 100, describe: () => $"{tiled.ContentSize} {sway.ReadLog()}");

        // Changing the zone at run time moves the tiled window's edge.
        panel.SetExclusiveZone(Px(40));
        RunUntil(platform, () => tiled.ContentSize.Height.Value == SwayFixture.OutputHeight - 40, describe: () => $"{tiled.ContentSize} {sway.ReadLog()}");
    }

    [Fact]
    public void ResizingWaitsForTheCompositorsConfigure()
    {
        using WaylandPlatform platform = Connect(sway);
        WaylandWindow window = Presented(platform, 300, 120, LayerOptions(new LayerShellOptions { Anchor = Anchor.Top }));
        int resizes = 0;
        window.Callbacks.Resize = (_, _) => resizes++;
        window.Resize(new Size<Pixels>(320, 140));
        Assert.Equal(new Size<Pixels>(300, 120), window.ContentSize);
        RunUntil(platform, () => window.ContentSize == new Size<Pixels>(320, 140), describe: sway.ReadLog);
        Assert.Equal(1, resizes);
    }

    [Fact]
    public void XdgOnlyRequestsAreIgnoredOnALayerSurface()
    {
        using WaylandPlatform platform = Connect(sway);
        WaylandWindow window = Presented(platform, 200, 80, LayerOptions(new LayerShellOptions { Anchor = Anchor.Top }));
        window.SetTitle("ignored");
        window.Minimize();
        window.Zoom();
        window.ToggleFullscreen();
        window.StartWindowMove();
        window.StartWindowResize(ResizeEdge.Bottom);
        window.ShowWindowMenu(default);
        window.SetExclusiveEdge(Anchor.Bottom); // not anchored there: ignored rather than a protocol error
        window.SetExclusiveEdge(Anchor.Top);
        window.RequestFrame();
        // The scene is unchanged, so damage tracking may pace the frame without committing a buffer.
        int frames = window.CommittedFrames + window.SkippedFrames;
        RunUntil(platform, () => window.CommittedFrames + window.SkippedFrames > frames, describe: sway.ReadLog);
        window.Dispose();
        RunUntil(platform, () => true);
    }
}

/// <summary>Weston 13 has no layer shell: opening a layer-shell window fails as in Rust.</summary>
[SupportedOSPlatform("linux")]
public sealed class WestonLayerShellTests(HeadlessWeston weston) : IClassFixture<HeadlessWeston>
{
    [Fact]
    public void OpeningALayerShellWindowFailsWithoutTheProtocol()
    {
        using WaylandPlatform platform = Connect(weston);
        Assert.Equal(0, platform.LayerShell);
        Assert.Throws<LayerShellNotSupportedException>(() => OpenRawWindow(platform, options: new WindowOptions { Kind = WindowKind.LayerShell }));
    }
}
