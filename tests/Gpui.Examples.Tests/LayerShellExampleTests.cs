using Gpui.Examples.LayerShell;
using Gpui.LayerShell;

namespace Gpui.Examples.Tests;

/// <summary>layer_shell's view and options (the Wayland surface itself is tested in <c>WaylandLayerShellTests</c>).</summary>
public class LayerShellExampleTests
{
    [Fact]
    public void TheClockShowsTheUtcTimeAndRefreshesTwiceASecond()
    {
        var cx = new TestAppContext(0);
        DateTimeOffset now = new(2026, 12, 19, 13, 4, 5, TimeSpan.Zero);
        var window = cx.OpenWindow((_, app) => app.New<LayerShellExample>(c => new LayerShellExample(c, () => now)), new Size<Pixels>(500, 200));
        cx.RunUntilParked();
        window.DrawIfDirty();
        ExampleHarness.AssertPainted(window.Scene);
        Assert.Equal("13:04:05", cx.Update(app => window.RootView.Read(app).Time));

        int draws = window.PlatformWindow.DrawCount;
        cx.AdvanceClock(TimeSpan.FromMilliseconds(500));
        cx.RunUntilParked();
        window.DrawIfDirty();
        Assert.Equal(draws + 1, window.PlatformWindow.DrawCount);
    }

    [Fact]
    public void TheWindowIsATransparentLayerSurfaceOnTheBottomEdge()
    {
        WindowOptions options = LayerShellExample.Options;
        Assert.Equal(WindowKind.LayerShell, options.Kind);
        Assert.Equal(WindowBackgroundAppearance.Transparent, options.WindowBackground);
        Assert.Null(options.Titlebar);
        Assert.Equal(new LayerShellOptions
        {
            Namespace = "gpui",
            Anchor = Gpui.LayerShell.Anchor.Left | Gpui.LayerShell.Anchor.Right | Gpui.LayerShell.Anchor.Bottom,
            Margin = (Px(0), Px(0), Px(40), Px(0)),
            KeyboardInteractivity = KeyboardInteractivity.None,
        }, options.LayerShell);

        // The test platform has no layer shell: the window opens as a normal one, as on X11.
        var cx = new TestAppContext(0);
        cx.Update(LayerShellExample.Launch);
        Window window = Assert.Single(cx.App.Windows);
        Assert.Equal(new Size<Pixels>(500, 200), window.Bounds.Size);
    }
}
