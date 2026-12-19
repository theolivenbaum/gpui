using Gpui.Examples.MousePressure;
using Gpui.Examples.PathsBench;
using Gpui.Examples.WindowMovable;

namespace Gpui.Examples.Tests;

/// <summary>paths_bench, window_movable and mouse_pressure.</summary>
public class PlatformExampleTests
{
    [Fact]
    public void PathsBenchPaintsEveryStarEveryFrame()
    {
        (TestAppContext cx, var window) = ExampleHarness.Open(PathsBenchExample.Build, 1024, 768);
        Assert.Equal(PathsBenchExample.PathCount, window.Scene.Paths.Count);
        int renders = cx.Update(app => window.RootView.Read(app).Renders);

        // Each render asks for the next frame, so the view draws again with nothing notified.
        Assert.True(window.Window.IsDirty);
        window.DrawIfDirty();
        Assert.True(cx.Update(app => window.RootView.Read(app).Renders) > renders);
        Assert.Equal(PathsBenchExample.PathCount, window.Scene.Paths.Count);
    }

    [Fact]
    public void WindowMovableOpensFourWindowsWithTheirOptions()
    {
        var cx = new TestAppContext(0);
        cx.Update(WindowMovableExample.Launch);
        cx.RunUntilParked();
        Assert.Equal(4, cx.App.Windows.Count);
        Window[] windows = [.. cx.App.Windows.OrderBy(w => w.Id.Value)];
        Bounds<Pixels> first = windows[0].Bounds;
        for (int i = 0; i < 4; i++)
        {
            Window window = windows[i];
            var (label, isMovable, appearsTransparent, appOwnsDrag, col, row) = WindowMovableExample.Windows[i];
            Assert.Equal(isMovable, window.Options.IsMovable);
            Assert.Equal(appOwnsDrag, window.Options.AppOwnsTitlebarDrag);
            Assert.Equal(appearsTransparent, window.Options.Titlebar!.AppearsTransparent);
            Assert.StartsWith(label + "\nis_movable: " + (isMovable ? "true" : "false"), window.Options.Titlebar.Title);
            Assert.Equal(first.Origin + new Point<Pixels>(420 * col, 280 * row), window.Bounds.Origin);
            WindowMovableExample view = cx.Update(app => window.RootView.Entity.Downcast<WindowMovableExample>().Read(app));
            Assert.Equal(window.Options.Titlebar.Title, view.Label);
        }
    }

    [Fact]
    public void MousePressureShowsTheLastPressureEvent()
    {
        (TestAppContext cx, var window) = ExampleHarness.Open(MousePressureExample.Build, 500, 500);
        ExampleHarness.AssertPainted(window.Scene);
        Assert.Equal((PressureStage.Zero, 0f), cx.Update(app => (window.RootView.Read(app).PressureStage, window.RootView.Read(app).PressureAmount)));

        window.SimulateMouseMove(new Point<Pixels>(250, 250));
        window.SimulateInput(new MousePressureEvent(0.75f, PressureStage.Force, new Point<Pixels>(250, 250), Modifiers.None));
        Assert.Equal((PressureStage.Force, 0.75f), cx.Update(app => (window.RootView.Read(app).PressureStage, window.RootView.Read(app).PressureAmount)));

        // Outside the 500×500 box nothing is hovered, so the listener doesn't run.
        window.SimulateMouseMove(new Point<Pixels>(-10, -10));
        window.SimulateInput(new MousePressureEvent(0.25f, PressureStage.Normal, new Point<Pixels>(-10, -10), Modifiers.None));
        Assert.Equal(PressureStage.Force, cx.Update(app => window.RootView.Read(app).PressureStage));
    }

    [Fact]
    public void MousePressureDoesNotMoveTheMouse()
    {
        (TestAppContext cx, var window) = ExampleHarness.Open(MousePressureExample.Build, 500, 500);
        window.SimulateMouseMove(new Point<Pixels>(100, 100));
        window.SimulateInput(new MousePressureEvent(0.5f, PressureStage.Normal, new Point<Pixels>(300, 300), Modifiers.Shift));
        Assert.Equal(new Point<Pixels>(100, 100), window.Window.MousePosition);
        Assert.Equal(Modifiers.None, window.Window.Modifiers);
        Assert.Equal(PressureStage.Normal, cx.Update(app => window.RootView.Read(app).PressureStage));
    }
}
