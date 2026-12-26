namespace Gpui.Platform.MacOS.Tests;

// Ports of the tests in Rust's gpui_platform_macos/src/window/native_views.rs.
public sealed class NativeViewRoutingTests
{
    private static Bounds<ScaledPixels> Scaled(float x, float y, float width, float height) =>
        new(new Point<ScaledPixels>(new(x), new(y)), new Size<ScaledPixels>(new(width), new(height)));

    private static NativeViewId Id(ulong id) => new(id);

    private static FocusedNativeView? Focused(ulong view, bool shown) => new FocusedNativeView(Id(view), shown, Declined: false);

    [Fact]
    public void PlacementClipsAViewToItsContentMask()
    {
        // A 400 by 300 point GPUI view at twice the scale, 10 points above the bottom of the content view.
        var gpuiFrame = new CGRectValue(0, 10, 400, 300);
        Bounds<ScaledPixels> bounds = Scaled(100, 40, 200, 400);

        Assert.Equal(
            new NativeViewPlacement(new CGRectValue(50, 90, 100, 200), new CGRectValue(0, 0, 100, 200)),
            NativeViewPlacement.Create(bounds, Scaled(0, 0, 800, 600), 2, gpuiFrame));

        // Clipping the top 60 and left 20 pixels shrinks the container; the view keeps its size and stays where it was.
        Assert.Equal(
            new NativeViewPlacement(new CGRectValue(60, 90, 90, 170), new CGRectValue(-10, 0, 100, 200)),
            NativeViewPlacement.Create(bounds, Scaled(120, 100, 800, 600), 2, gpuiFrame));

        Assert.Null(NativeViewPlacement.Create(bounds, Scaled(0, 500, 800, 100), 2, gpuiFrame));
    }

    [Fact]
    public void KeyboardInputFollowsGpuiFocusExceptFromViewsGpuiDidNotAttach()
    {
        FocusedNativeView? shown = Focused(1, true);
        FocusedNativeView? hidden = Focused(1, false);
        InputTarget? toView = new InputTarget(Id(1));
        InputTarget? toGpui = new InputTarget(null);
        (FocusedNativeView? Focused, InputHolder Current, InputTarget? MovesTo)[] cases =
        [
            // Focusing a native view gives it keyboard input, wherever that was.
            (shown, InputHolder.GpuiView, toView),
            (shown, InputHolder.Window, toView),
            (shown, InputHolder.NativeView(Id(2)), toView),
            (shown, InputHolder.NativeView(Id(1)), null),
            // Focusing GPUI's own content takes it back.
            (null, InputHolder.NativeView(Id(1)), toGpui),
            (null, InputHolder.Window, toGpui),
            (null, InputHolder.GpuiView, null),
            // So does hiding the focused view.
            (hidden, InputHolder.NativeView(Id(1)), toGpui),
            (hidden, InputHolder.GpuiView, null),
            // A control GPUI knows nothing about keeps it either way.
            (shown, InputHolder.Other, null),
            (null, InputHolder.Other, null),
        ];
        foreach ((FocusedNativeView? focused, InputHolder current, InputTarget? movesTo) in cases)
        {
            Assert.True(movesTo == NativeViewRouting.InputTargetForFocus(focused, current), $"focused: {focused}, current: {current}");
        }
    }

    [Fact]
    public void ViewsTakeKeyboardInputOnlyWhenGpuiFocusAClickOrVoiceOverAllows()
    {
        InputHolder view = InputHolder.NativeView(Id(1)), view2 = InputHolder.NativeView(Id(2)), gpui = InputHolder.GpuiView;
        FocusedNativeView? shown = Focused(1, true), hidden = Focused(1, false);
        NativeViewId? click = Id(1), click2 = Id(2);

        // A page asking on its own is refused, as is a view other than the focused or clicked one.
        Assert.False(NativeViewRouting.MayTakeInput(view, gpui, null, null, false));
        Assert.False(NativeViewRouting.MayTakeInput(view2, gpui, shown, null, false));
        Assert.False(NativeViewRouting.MayTakeInput(view, gpui, null, click2, false));
        // GPUI's focus allows it, even before the view is shown; so do a click on the view and VoiceOver's cursor.
        Assert.True(NativeViewRouting.MayTakeInput(view, gpui, shown, null, false));
        Assert.True(NativeViewRouting.MayTakeInput(view, gpui, hidden, null, false));
        Assert.True(NativeViewRouting.MayTakeInput(view, gpui, null, click, false));
        Assert.True(NativeViewRouting.MayTakeInput(view, gpui, null, null, true));

        // AppKit offers the GPUI view every press inside it, refused while the focused view is shown and has input.
        Assert.False(NativeViewRouting.MayTakeInput(gpui, view, shown, null, false));
        // Accepted once GPUI's focus has left the view, while it is being hidden, and from a view that isn't focused.
        Assert.True(NativeViewRouting.MayTakeInput(gpui, view, null, null, false));
        Assert.True(NativeViewRouting.MayTakeInput(gpui, view, hidden, null, false));
        Assert.True(NativeViewRouting.MayTakeInput(gpui, view2, shown, null, false));

        // A control GPUI did not attach takes it freely.
        Assert.True(NativeViewRouting.MayTakeInput(InputHolder.Other, view, shown, null, false));
    }

    [Fact]
    public void AViewThatDeclinesKeyboardInputLeavesItWithTheGpuiView()
    {
        FocusedNativeView? declined = new FocusedNativeView(Id(1), Shown: true, Declined: true);
        // AppKit leaves the window itself with keyboard input when a view declines; asking again would never end.
        Assert.Equal(new InputTarget(null), NativeViewRouting.InputTargetForFocus(declined, InputHolder.Window));
        Assert.Null(NativeViewRouting.InputTargetForFocus(declined, InputHolder.GpuiView));
        // The view can still take keyboard input itself, such as on a click.
        Assert.True(NativeViewRouting.MayTakeInput(InputHolder.NativeView(Id(1)), InputHolder.GpuiView, declined, Id(1), false));
    }

    [Fact]
    public void GpuiIsOwedTheReleaseOfEachButtonPressedInANativeView()
    {
        var buttons = new ButtonsPressedInView();
        buttons.NotePressed(0);
        buttons.NotePressed(1);
        // Releasing one button leaves the other held.
        Assert.True(buttons.TakePressed(0));
        Assert.False(buttons.TakePressed(0));
        Assert.True(buttons.TakePressed(1));
        // A button pressed elsewhere reaches GPUI the usual way.
        Assert.False(buttons.TakePressed(2));
    }

    [Fact]
    public void StackingPutsShownViewsBetweenTheGpuiViewAndEverythingElse()
    {
        // The views are only compared by address.
        nint gpuiView = 100, front = 101, back = 102, hidden = 103, behind = 104, above = 105;
        // AppKit draws later subviews in front, and sorts ascending.
        List<nint> current = [front, behind, gpuiView, hidden, above, back];
        List<nint> frontToBack = [front, back];
        List<nint> attached = [hidden, back, front];

        List<nint> sorted = [.. current];
        sorted.Sort((a, b) => (int)NativeViewRouting.CompareStacking(a, b, gpuiView, frontToBack, attached, current));

        // Views that aren't native views stay on their side of the GPUI view.
        Assert.Equal([behind, hidden, back, front, gpuiView, above], sorted);
    }

    [Fact]
    public void SceneStackingListsEachViewOnceInPaintOrder()
    {
        PaintNativeView Paint(ulong id) => new(Id(id), default, Scaled(0, 0, 1, 1), new ContentMask<ScaledPixels>(Scaled(0, 0, 1, 1)), default);
        var stacking = new List<NativeViewId> { Id(9) };
        NativeViewRouting.SceneStacking([Paint(2), Paint(1), Paint(2), Paint(3)], stacking);
        Assert.Equal([Id(2), Id(1), Id(3)], stacking);
    }
}
