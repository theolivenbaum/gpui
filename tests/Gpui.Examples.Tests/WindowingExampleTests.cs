using Gpui.Examples.MoveEntityBetweenWindows;
using Gpui.Examples.OnWindowCloseQuit;
using Gpui.Examples.OwnershipPost;
using Gpui.Examples.SetMenus;
using Gpui.Examples.WindowPositioning;

namespace Gpui.Examples.Tests;

/// <summary>The examples that needed <c>OnWindowClosed</c>, window bounds and the <c>In</c> callback family.</summary>
public class WindowingExampleTests
{
    [Fact]
    public void OnWindowCloseQuitQuitsAfterTheLastWindowCloses()
    {
        var cx = new TestAppContext(0);
        cx.Update(OnWindowCloseQuitExample.Init);
        var first = cx.OpenWindow(OnWindowCloseQuitExample.Build);
        var second = cx.OpenWindow(OnWindowCloseQuitExample.Build);
        ExampleHarness.AssertPainted(first.Scene);

        first.SimulateKeystrokes("ctrl-w");
        Assert.Single(cx.App.Windows);
        Assert.False(cx.Platform.QuitRequested);
        second.SimulateKeystrokes("ctrl-w");
        Assert.Empty(cx.App.Windows);
        Assert.True(cx.Platform.QuitRequested);
    }

    [Fact]
    public void OwnershipPostSubscriberDoublesTheIncrement()
    {
        (TestAppContext cx, var window) = ExampleHarness.Open(OwnershipPostExample.Build, 300, 300);
        ExampleHarness.AssertPainted(window.Scene);
        (Entity<Counter> counter, Entity<Counter> subscriber) = cx.Update(OwnershipPostExample.Run);
        Assert.Equal(2, cx.Update(app => counter.Read(app).Count));
        Assert.Equal(4, cx.Update(app => subscriber.Read(app).Count));
    }

    [Fact]
    public void MovedEntityKeepsReceivingCallbacksInItsNewWindow()
    {
        var cx = new TestAppContext(0);
        cx.App.QuitMode = QuitMode.Explicit;
        var first = cx.OpenWindow(MoveEntityBetweenWindowsExample.Build, new Size<Pixels>(500, 500));
        Entity<MoveEntityBetweenWindowsExample> entity = first.RootView;
        cx.AdvanceClock(TimeSpan.FromSeconds(1));
        cx.RunUntilParked();

        // The button is centered below the labels; press it.
        first.SimulateInput(new MouseDownEvent(MouseButton.Left, new Point<Pixels>(250, 338), Modifiers.None));
        cx.RunUntilParked();
        Window moved = Assert.Single(cx.App.Windows);
        Assert.NotEqual(first.Window.Id, moved.Id);
        Assert.Equal(entity.ToAny(), moved.RootView.Entity);

        cx.AdvanceClock(TimeSpan.FromSeconds(1));
        cx.RunUntilParked();
        MoveEntityBetweenWindowsExample view = cx.Update(app => entity.Read(app));
        Assert.Equal(1, view.MoveCount);
        Assert.Equal(2, view.TickCount);
        Assert.Equal([first.Window.Id, first.Window.Id, moved.Id], view.Log);
    }

    [Fact]
    public void WindowPositioningOpensNinePopUpsPerDisplayAtTheirBounds()
    {
        var cx = new TestAppContext(0);
        cx.Update(WindowPositioningExample.Launch);
        Assert.Equal(9 * cx.App.Displays.Count, cx.App.Windows.Count);
        foreach (Window window in cx.App.Windows)
        {
            WindowPositioningExample view = cx.Update(app => window.RootView.Entity.Downcast<WindowPositioningExample>().Read(app));
            Assert.Equal(view.RequestedBounds, window.Bounds);
            Assert.Equal(WindowKind.PopUp, window.Options.Kind);
        }
    }

    [Fact]
    public void SetMenusTogglesTheCheckedMode()
    {
        var cx = new TestAppContext(0);
        cx.Update(SetMenusExample.Init);
        var window = cx.OpenWindow(SetMenusExample.Build);
        ExampleHarness.AssertPainted(window.Scene);
        Assert.Equal("set_menus", Assert.Single(cx.Platform.InstalledMenus!).Name);
        static bool ListChecked(TestAppContext cx) =>
            cx.Platform.InstalledMenus![0].Items.OfType<MenuItem.ActionItem>().Single(i => i.Name == "List Mode").Checked;
        Assert.True(ListChecked(cx));

        cx.Platform.AppMenuCallbacks!.OnAction(new ToggleCheck());
        cx.RunUntilParked();
        Assert.False(ListChecked(cx));
        Assert.Equal(ViewMode.Grid, cx.Update(app => app.Global<AppState>()).ViewMode);
    }
}
