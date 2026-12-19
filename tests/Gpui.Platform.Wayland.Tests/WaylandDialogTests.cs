using System.Runtime.Versioning;
using static Gpui.Platform.Wayland.Tests.WaylandTestSupport;

namespace Gpui.Platform.Wayland.Tests;

/// <summary>
/// Rust's Wayland parenting: dialogs and floating windows belong to the window with keyboard focus (transient through
/// <c>xdg_toplevel.set_parent</c>), a dialog blocks its parent's input until it goes away (and is marked modal through
/// xdg-dialog where the compositor has it; Weston 13 and Sway 1.9 don't), and closing a window closes its children.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class WaylandDialogTests(SeatWeston weston) : IClassFixture<SeatWeston>
{
    private static WaylandWindow Open(WaylandPlatform platform, ulong id, WindowKind kind)
    {
        var window = (WaylandWindow)platform.OpenWindow(new WindowId(id), new WindowParams(
            new Bounds<Pixels>(default, new Size<Pixels>(200, 100)), new WindowOptions { Kind = kind }));
        var scene = new Scene();
        scene.Finish();
        window.Callbacks.RequestFrame = () => window.Draw(scene);
        window.RequestFrame();
        return window;
    }

    private static List<PlatformInput> Record(WaylandWindow window)
    {
        var inputs = new List<PlatformInput>();
        window.Callbacks.Input = input =>
        {
            inputs.Add(input);
            return new DispatchEventResult(true, false);
        };
        return inputs;
    }

    private static readonly MouseDownEvent Press = new(MouseButton.Left, new Point<Pixels>(10, 10), Modifiers.None);

    [Fact]
    public void ADialogBelongsToTheFocusedWindowAndBlocksItUntilItCloses()
    {
        using WaylandPlatform platform = Connect(weston);
        WaylandWindow parent = Open(platform, 1, WindowKind.Normal);
        RunUntil(platform, () => parent.CommittedFrames > 0 && parent.IsActive);
        List<PlatformInput> parentInputs = Record(parent);

        WaylandWindow dialog = Open(platform, 2, WindowKind.Dialog);
        RunUntil(platform, () => dialog.CommittedFrames > 0);
        Assert.Same(parent, dialog.Parent);
        Assert.True(parent.IsBlocked);
        Assert.Equal(platform.WmDialog != 0, dialog.DialogHandle != 0);

        parent.HandleInput(Press);
        Assert.Empty(parentInputs);

        // Closing the parent closes its dialog first.
        var closed = new List<string>();
        dialog.Callbacks.Close = () => closed.Add("dialog");
        parent.Callbacks.Close = () => closed.Add("parent");
        parent.Close();
        Assert.Equal(["dialog", "parent"], closed);

        dialog.Dispose();
        Assert.False(parent.IsBlocked);
        parent.HandleInput(Press);
        Assert.Single(parentInputs);
        parent.Dispose();
    }

    [Fact]
    public void FloatingWindowsAreTransientButDontBlock()
    {
        using WaylandPlatform platform = Connect(weston);
        WaylandWindow parent = Open(platform, 1, WindowKind.Normal);
        RunUntil(platform, () => parent.CommittedFrames > 0 && parent.IsActive);
        List<PlatformInput> parentInputs = Record(parent);

        WaylandWindow floating = Open(platform, 2, WindowKind.Floating);
        RunUntil(platform, () => floating.CommittedFrames > 0);
        Assert.Same(parent, floating.Parent);
        Assert.False(parent.IsBlocked);
        parent.HandleInput(Press);
        Assert.Single(parentInputs);
        floating.Dispose();
        parent.Dispose();
    }
}
