using Gpui.Examples.NativeView;
using Gpui.Examples.NativeViewAppKitField;

namespace Gpui.Examples.Tests;

/// <summary>
/// native_view and native_view_appkit_field: the fallback every C# backend shows today, and the GPUI side around a
/// native view on the test platform, which attaches native views like Rust's test window.
/// </summary>
public class NativeViewExampleTests
{
    private const nint FakeView = 0x1234;

    [Fact]
    public void WithoutNativeViewsThePageAreaSaysSo()
    {
        (TestAppContext cx, var window) = ExampleHarness.Open(NativeViewExample.Build, 1024, 700, NativeViewExample.BindKeys);
        ExampleHarness.AssertPainted(window.Scene);
        Assert.Null(cx.Update(app => window.RootView.Read(app).WebView));
        Assert.Empty(window.Scene.NativeViews);

        // The GPUI side still works: the palette opens (from the focused text box) and closes.
        window.SimulateClick(new Point<Pixels>(120, 80));
        window.SimulateKeystrokes("cmd-shift-p");
        Assert.True(cx.Update(app => window.RootView.Read(app).PaletteOpen));
        window.SimulateKeystrokes("escape");
        Assert.False(cx.Update(app => window.RootView.Read(app).PaletteOpen));
    }

    [Fact]
    public void TheWebViewFillsThePageAreaAndReservesThePaletteKey()
    {
        (TestAppContext cx, var window) = ExampleHarness.Open((w, app) => NativeViewExample.Build(w, app, FakeView), 1024, 700, NativeViewExample.BindKeys);
        Gpui.NativeView webView = cx.Update(app => window.RootView.Read(app).WebView)!;
        PaintNativeView painted = Assert.Single(window.Scene.NativeViews);
        // Right of the 240px sidebar and the 6px divider.
        Assert.Equal(246, painted.Bounds.Origin.X.Value);
        Assert.Equal(webView.Id, window.PlatformWindow.HitTestNativeView(new Point<Pixels>(600, 400)));

        // With the page focused, the reserved palette key is GPUI's before the page sees it; other keys are the page's.
        cx.Update(_ => window.Window.Focus(webView.FocusHandle));
        window.Refresh();
        Assert.Equal(webView.Id, window.PlatformWindow.FocusedNativeView);
        Assert.False(window.PlatformWindow.SimulateKeyDownBeforeNativeView(new KeyDownEvent(Keystroke.Parse("a"))));
        Assert.True(window.PlatformWindow.SimulateKeyDownBeforeNativeView(new KeyDownEvent(Keystroke.Parse("cmd-shift-p"))));
        Assert.True(cx.Update(app => window.RootView.Read(app).PaletteOpen));
        window.Refresh();
        // The palette is over the page: where it is, the mouse doesn't reach the page.
        Assert.Null(window.PlatformWindow.HitTestNativeView(new Point<Pixels>(300, 140)));
        // Escape returns the keyboard to the page.
        window.SimulateKeystrokes("escape");
        Assert.False(cx.Update(app => window.RootView.Read(app).PaletteOpen));
        Assert.Equal(webView.Id, window.PlatformWindow.FocusedNativeView);

        // A key the page leaves for GPUI is listed.
        window.SimulateKeystrokes("ctrl-x");
        Assert.Equal(["ctrl-x"], cx.Update(app => window.RootView.Read(app).KeysLeftByPage));
    }

    [Fact]
    public void TheDividerResizesTheSidebarAndTheWebViewCanBeHidden()
    {
        (TestAppContext cx, var window) = ExampleHarness.Open((w, app) => NativeViewExample.Build(w, app, FakeView), 1024, 700, NativeViewExample.BindKeys);
        window.SimulateInput(new MouseDownEvent(MouseButton.Left, new Point<Pixels>(243, 300), Modifiers.None));
        window.SimulateInput(new MouseMoveEvent(new Point<Pixels>(400, 300), MouseButton.Left, Modifiers.None));
        window.SimulateInput(new MouseUpEvent(MouseButton.Left, new Point<Pixels>(400, 300), Modifiers.None));
        Assert.Equal(Px(400), cx.Update(app => window.RootView.Read(app).SidebarWidth));
        Assert.Equal(406, Assert.Single(window.Scene.NativeViews).Bounds.Origin.X.Value);

        Point<Pixels> toggle = default;
        foreach (Quad quad in window.Scene.Quads.AsSpan())
        {
            if (quad.Background.SolidColor == (Hsla)ColorFunctions.Rgb(0xd9e2ec))
            {
                toggle = new Point<Pixels>(quad.Bounds.Origin.X.Value + 10, quad.Bounds.Origin.Y.Value + 10);
                break;
            }
        }
        window.SimulateClick(toggle);
        Assert.False(cx.Update(app => window.RootView.Read(app).WebViewVisible));
        Assert.Empty(window.Scene.NativeViews);
    }

    [Fact]
    public void AppKitFieldExampleReportsWhichViewHasKeyboardInput()
    {
        (TestAppContext cx, var fallback) = ExampleHarness.Open(NativeViewAppKitFieldExample.Build, 800, 600);
        ExampleHarness.AssertPainted(fallback.Scene);
        Assert.Equal(KeyboardInput.Gpui, cx.Update(app => fallback.RootView.Read(app).KeyboardInput));

        (cx, var window) = ExampleHarness.Open((w, app) => NativeViewAppKitFieldExample.Build(w, app, FakeView), 800, 600);
        // The web view takes the focus when the window opens; the watch notices within a quarter second.
        cx.AdvanceClock(TimeSpan.FromMilliseconds(250));
        cx.RunUntilParked();
        Assert.Equal(KeyboardInput.Page, cx.Update(app => window.RootView.Read(app).KeyboardInput));
        Assert.Single(window.Scene.NativeViews);
    }
}
