using Gpui.Examples.DragDrop;
using Gpui.Examples.FocusVisible;
using Gpui.Examples.Painting;
using Gpui.Examples.Popover;
using Gpui.Examples.TabStop;

namespace Gpui.Examples.Tests;

/// <summary>Drives the interactive examples through simulated input.</summary>
public class InteractionTests
{
    [Fact]
    public void TabStopCyclesThroughTabIndexOrder()
    {
        (TestAppContext cx, TestWindowHandle<TabStopExample> window) = ExampleHarness.Open(TabStopExample.Build, 800, 600, TabStopExample.BindKeys);
        TabStopExample view = window.RootView.Read(cx.App);
        window.SimulateKeystrokes("tab");
        Assert.Equal("You have pressed `Tab`.", view.Message);
        Assert.True(view.Items[0].IsFocused(window.Window));
        window.SimulateKeystrokes("tab");
        // Two handles have tab index 2; the first in paint order wins.
        Assert.True(view.Items[1].IsFocused(window.Window));
        window.SimulateKeystrokes("shift-tab");
        Assert.Equal("You have pressed `Shift-Tab`.", view.Message);
        Assert.True(view.Items[0].IsFocused(window.Window));
    }

    [Fact]
    public void FocusVisibleOnlyShowsForKeyboardFocus()
    {
        (TestAppContext cx, TestWindowHandle<FocusVisibleExample> window) = ExampleHarness.Open(FocusVisibleExample.Build, 800, 600, FocusVisibleExample.BindKeys);
        FocusVisibleExample view = window.RootView.Read(cx.App);
        window.SimulateKeystrokes("tab tab");
        Assert.True(view.Items[1].Handle.IsFocused(window.Window));
        Assert.True(window.Window.LastInputWasKeyboard);
        Assert.Equal("Pressed Tab - focus-visible border should appear!", view.Message);
    }

    [Fact]
    public void DraggingAnItemOntoTheTargetDropsIt()
    {
        (TestAppContext cx, TestWindowHandle<DragDropExample> window) = ExampleHarness.Open(DragDropExample.Build, 800, 600);
        // Layout: three 128px items centered in a row, the 512x128 drop target below them.
        var item = new Point<Pixels>(Px(400 - 64 - 16 - 64), Px(232));
        var target = new Point<Pixels>(Px(400), Px(420));
        window.SimulateMouseMove(item);
        window.SimulateInput(new MouseDownEvent(MouseButton.Left, item, Modifiers.None));
        window.SimulateInput(new MouseMoveEvent(item + new Point<Pixels>(Px(10), Px(10)), MouseButton.Left, Modifiers.None));
        Assert.True(cx.App.HasActiveDrag);
        window.SimulateInput(new MouseMoveEvent(target, MouseButton.Left, Modifiers.None));
        window.SimulateInput(new MouseUpEvent(MouseButton.Left, target, Modifiers.None));
        DragDropExample view = window.RootView.Read(cx.App);
        Assert.NotNull(view.DropOn);
        Assert.Equal(0, view.DropOn!.Ix);
    }

    [Fact]
    public void PopoverOpensOnClickAndClosesOnClickOutside()
    {
        (TestAppContext cx, TestWindowHandle<PopoverExample> window) = ExampleHarness.Open(PopoverExample.Build, 1024, 700);
        PopoverExample view = window.RootView.Read(cx.App);
        // "Open Popover" is the second button in the centered row; find it by clicking across the row.
        for (int x = 520; x < 700 && !view.Open; x += 10)
        {
            window.SimulateClick(new Point<Pixels>(Px(x), Px(290)));
        }
        Assert.True(view.Open);
        window.SimulateClick(new Point<Pixels>(Px(20), Px(680)));
        Assert.False(view.Open);
    }

    [Fact]
    public void DrawingWithTheMouseAddsAStroke()
    {
        (TestAppContext cx, TestWindowHandle<PaintingViewer> window) = ExampleHarness.Open(PaintingViewer.Build, 1024, 700);
        int paths = window.Scene.Paths.Count;
        var start = new Point<Pixels>(Px(300), Px(550));
        window.SimulateMouseMove(start);
        window.SimulateInput(new MouseDownEvent(MouseButton.Left, start, Modifiers.None));
        window.SimulateInput(new MouseMoveEvent(new Point<Pixels>(Px(400), Px(600)), MouseButton.Left, Modifiers.Shift));
        window.SimulateInput(new MouseUpEvent(MouseButton.Left, new Point<Pixels>(Px(400), Px(600)), Modifiers.None));
        PaintingViewer view = window.RootView.Read(cx.App);
        Assert.Single(view.Lines);
        // Shift constrains the line to the dominant axis.
        Assert.Equal(start.Y, view.Lines[0][^1].Y);
        Assert.Equal(paths + 1, window.Scene.Paths.Count);
    }
}
