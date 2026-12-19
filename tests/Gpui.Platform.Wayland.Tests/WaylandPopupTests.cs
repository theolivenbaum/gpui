using System.Runtime.Versioning;
using Gpui.LayerShell;
using Gpui.Popup;
using static Gpui.Platform.Wayland.Tests.WaylandTestSupport;

namespace Gpui.Platform.Wayland.Tests;

/// <summary><see cref="WindowKind.AnchoredPopup"/> windows as <c>xdg_popup</c>s placed by an <c>xdg_positioner</c> (headless Sway).</summary>
[SupportedOSPlatform("linux")]
public sealed class WaylandPopupTests(SwayFixture sway) : IClassFixture<SwayFixture>
{
    private WaylandWindow Presented(WaylandPlatform platform, WindowId id, float width, float height, WindowOptions? options = null)
    {
        var window = (WaylandWindow)platform.OpenWindow(id, new WindowParams(new Bounds<Pixels>(default, new Size<Pixels>(width, height)), options ?? new WindowOptions()));
        var scene = new Scene();
        scene.Finish();
        window.Callbacks.RequestFrame = () => window.Draw(scene);
        window.Callbacks.Input = _ => new DispatchEventResult(true, false);
        window.RequestFrame();
        RunUntil(platform, () => window.CommittedFrames > 0, describe: sway.ReadLog);
        return window;
    }

    private static WindowOptions PopupOptions(WindowId parent, Bounds<Pixels> anchor, bool grab = false) => new()
    {
        Kind = WindowKind.AnchoredPopup,
        Titlebar = null,
        Popup = new PopupOptions(parent, anchor)
        {
            Anchor = PopupAnchor.BottomLeft,
            Gravity = PopupGravity.BottomRight,
            Offset = new Point<Pixels>(2, 3),
            Grab = grab,
        },
    };

    [Fact]
    public void APopupIsPlacedBelowItsAnchorRect()
    {
        using WaylandPlatform platform = Connect(sway);
        WaylandWindow parent = Presented(platform, new WindowId(1), 400, 300);
        WaylandWindow popup = Presented(platform, new WindowId(2), 120, 80, PopupOptions(new WindowId(1), new Bounds<Pixels>(new Point<Pixels>(20, 30), new Size<Pixels>(40, 10))));
        Assert.NotEqual(0, popup.PopupHandle);
        // A dropdown: the anchor rect's bottom left, plus the offset, relative to the parent's geometry.
        Assert.Equal(new Point<Pixels>(22, 43), popup.PopupPosition);
        Assert.Equal(new Size<Pixels>(120, 80), popup.ContentSize);
        // No press yet: no grab is requested (the compositor would dismiss the popup).
        Assert.False(popup.PopupGrabbed);
        GC.KeepAlive(parent);
    }

    [Fact]
    public void AnchorRectsOutsideTheParentAreClampedInside()
    {
        using WaylandPlatform platform = Connect(sway);
        Presented(platform, new WindowId(1), 400, 300);
        WaylandWindow popup = Presented(platform, new WindowId(2), 50, 50, PopupOptions(new WindowId(1), new Bounds<Pixels>(new Point<Pixels>(500, -20), new Size<Pixels>(0, 0))));
        // Clamped to the parent's last pixel column and first row: a protocol error otherwise.
        Assert.Equal(new Point<Pixels>(401, 4), popup.PopupPosition);
    }

    [Fact]
    public void ResizingAPopupRepositionsIt()
    {
        using WaylandPlatform platform = Connect(sway);
        Presented(platform, new WindowId(1), 400, 300);
        WaylandWindow popup = Presented(platform, new WindowId(2), 120, 80, PopupOptions(new WindowId(1), new Bounds<Pixels>(new Point<Pixels>(20, 30), new Size<Pixels>(40, 10))));
        PopupResize.Check(platform, popup, sway.ReadLog);
    }

    [Fact]
    public void ALayerShellSurfaceCanParentAPopup()
    {
        using WaylandPlatform platform = Connect(sway);
        Assert.SkipWhen(platform.LayerShell == 0, "The compositor has no layer shell.");
        Presented(platform, new WindowId(1), 300, 40, new WindowOptions
        {
            Kind = WindowKind.LayerShell,
            LayerShell = new LayerShellOptions { Anchor = Gpui.LayerShell.Anchor.Top | Gpui.LayerShell.Anchor.Left },
            Titlebar = null,
        });
        WaylandWindow popup = Presented(platform, new WindowId(2), 100, 60, PopupOptions(new WindowId(1), new Bounds<Pixels>(new Point<Pixels>(10, 0), new Size<Pixels>(30, 40))));
        Assert.Equal(new Point<Pixels>(12, 43), popup.PopupPosition);
    }

    [Fact]
    public void APopupNeedsAKnownParent()
    {
        using WaylandPlatform platform = Connect(sway);
        Assert.Throws<InvalidOperationException>(() => platform.OpenWindow(new WindowId(2),
            new WindowParams(new Bounds<Pixels>(default, new Size<Pixels>(10, 10)), PopupOptions(new WindowId(9), new Bounds<Pixels>(default, new Size<Pixels>(1, 1))))));
    }
}

[SupportedOSPlatform("linux")]
internal static class PopupResize
{
    /// <summary>Resizing re-runs the positioner with xdg_popup.reposition (v3); like Rust, older popups don't resize.</summary>
    public static void Check(WaylandPlatform platform, WaylandWindow popup, Func<string> log)
    {
        uint version = Gpui.Platform.Linux.Wayland.Wl.wl_proxy_get_version(popup.PopupHandle);
        Size<Pixels>? resized = null;
        popup.Callbacks.Resize = (size, _) => resized = size;
        popup.Resize(new Size<Pixels>(150, 90));
        if (version < 3)
        {
            Assert.Equal(new Size<Pixels>(120, 80), popup.ContentSize);
            Assert.Skip($"The compositor's xdg_popup is version {version}; reposition needs 3.");
        }
        RunUntil(platform, () => resized is not null, describe: log);
        Assert.Equal(new Size<Pixels>(150, 90), popup.ContentSize);
    }
}

/// <summary>The same popups on Weston's desktop shell.</summary>
[SupportedOSPlatform("linux")]
public sealed class WestonPopupTests(DesktopWeston weston) : IClassFixture<DesktopWeston>
{
    private WaylandWindow Presented(WaylandPlatform platform, WindowId id, float width, float height, WindowOptions? options = null)
    {
        var window = (WaylandWindow)platform.OpenWindow(id, new WindowParams(new Bounds<Pixels>(default, new Size<Pixels>(width, height)), options ?? new WindowOptions()));
        var scene = new Scene();
        scene.Finish();
        window.Callbacks.RequestFrame = () => window.Draw(scene);
        window.Callbacks.Input = _ => new DispatchEventResult(true, false);
        window.RequestFrame();
        RunUntil(platform, () => window.CommittedFrames > 0, describe: weston.ReadLog);
        return window;
    }

    [Fact]
    public void APopupIsPlacedAndResizedOnWeston()
    {
        using WaylandPlatform platform = Connect(weston);
        Presented(platform, new WindowId(1), 400, 300, new WindowOptions { WindowDecorations = WindowDecorations.Server });
        WaylandWindow popup = Presented(platform, new WindowId(2), 120, 80, new WindowOptions
        {
            Kind = WindowKind.AnchoredPopup,
            Titlebar = null,
            Popup = new PopupOptions(new WindowId(1), new Bounds<Pixels>(new Point<Pixels>(20, 30), new Size<Pixels>(40, 10)))
            {
                Anchor = PopupAnchor.BottomLeft,
                Gravity = PopupGravity.BottomRight,
            },
        });
        Assert.Equal(new Size<Pixels>(120, 80), popup.ContentSize);
        PopupResize.Check(platform, popup, weston.ReadLog);
    }
}
