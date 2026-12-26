namespace Gpui.Tests;

/// <summary>Keyboard layout / text scale / button layout notifications, input regions, bells, pinch gestures and reveal-path plumbing.</summary>
public class PlatformSettingsTests
{
    private sealed class PinchView : IRender<PinchView>
    {
        public readonly List<string> Log = [];

        public IIntoElement Render(Window window, Context<PinchView> cx) =>
            Div().SizeFull().CapturePinch((e, _, _) => Log.Add($"capture {e.Delta}"))
                .Child(Div().Size(Px(100)).OnPinch((e, _, _) => Log.Add($"inner {e.Delta} {e.Phase}")));
    }

    [Fact]
    public void PinchReachesTheHoveredElementAndCaptureListeners()
    {
        var cx = new TestAppContext(0);
        PinchView? view = null;
        var window = cx.OpenWindow((_, app) => app.New(() => view = new PinchView()));
        window.SimulateInput(new PinchEvent(new Point<Pixels>(50, 50), 0.25f, Modifiers.None, TouchPhase.Moved));
        window.SimulateInput(new PinchEvent(new Point<Pixels>(300, 300), 0.5f, Modifiers.None, TouchPhase.Ended));
        Assert.Equal(["capture 0.25", "inner 0.25 Moved", "capture 0.5"], view!.Log);
        Assert.Equal(new Point<Pixels>(300, 300), window.Window.MousePosition);
    }

    [Fact]
    public void KeyboardLayoutChangeNotifiesObserversWithTheNewLayout()
    {
        var cx = new TestAppContext(0);
        var seen = new List<string>();
        Subscription subscription = cx.App.OnKeyboardLayoutChange(app => seen.Add(app.KeyboardLayout.Name));
        cx.Platform.SimulateKeyboardLayoutChange(new KeyboardLayout("de", "German"));
        Assert.Equal(["German"], seen);
        subscription.Dispose();
        cx.Platform.SimulateKeyboardLayoutChange(new KeyboardLayout("fr", "French"));
        Assert.Equal(["German"], seen);
    }

    [Fact]
    public void TextScaleAndButtonLayoutChangesNotifyAndRefreshWindows()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new PinchView()));
        var scales = new List<float>();
        var layouts = new List<string?>();
        using Subscription a = cx.App.OnTextScaleFactorChange(app => scales.Add(app.TextScaleFactor));
        using Subscription b = cx.App.OnButtonLayoutChange(app => layouts.Add(app.ButtonLayout?.ToString()));
        int draws = window.PlatformWindow.FrameRequests;
        cx.Platform.SimulateTextScaleFactorChange(1.5f);
        Assert.True(WindowButtonLayout.TryParse("close:minimize", out WindowButtonLayout layout));
        cx.Platform.SimulateButtonLayoutChange(layout);
        Assert.Equal([1.5f], scales);
        Assert.Equal(["close:minimize"], layouts);
        Assert.True(window.Window.IsDirty || window.PlatformWindow.FrameRequests > draws);
    }

    [Fact]
    public void InputRegionBellAndRevealPathReachThePlatform()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new PinchView()));
        Bounds<Pixels> rect = new(new Point<Pixels>(1, 2), new Size<Pixels>(3, 4));
        window.Window.SetInputRegion([rect]);
        Assert.Equal([rect], window.PlatformWindow.InputRegion);
        window.Window.SetInputRegion(null);
        Assert.Null(window.PlatformWindow.InputRegion);
        window.Window.PlaySystemBell();
        Assert.Equal(1, window.PlatformWindow.SystemBells);
        cx.App.RevealPath("/tmp/a");
        cx.App.OpenWithSystem("/tmp/b");
        Assert.Equal(["/tmp/a"], cx.Platform.RevealedPaths);
        Assert.Equal(["/tmp/b"], cx.Platform.OpenedPaths);
    }

    [Theory]
    [InlineData("close,minimize:maximize", "close,minimize:maximize")]
    [InlineData("minimize,maximize,close", ":minimize,maximize,close")]
    [InlineData("close,minimize,maximize:", "close,minimize,maximize:")]
    [InlineData(" close , minimize : maximize ", "close,minimize:maximize")]
    [InlineData("", ":")]
    [InlineData(":", ":")]
    [InlineData("close,invalid,minimize:maximize,foo", "close,minimize:maximize")]
    [InlineData("close,close,minimize", ":close,minimize")]
    [InlineData("close:maximize,close,minimize", "close:maximize,minimize")]
    [InlineData("appmenu:close", ":close")]
    public void ButtonLayoutParsesLikeGnome(string input, string formatted)
    {
        Assert.True(WindowButtonLayout.TryParse(input, out WindowButtonLayout layout));
        Assert.Equal(formatted, layout.ToString());
    }

    [Fact]
    public void ButtonLayoutWithOnlyUnknownNamesIsRejected()
    {
        Assert.False(WindowButtonLayout.TryParse("foo,bar:baz", out _));
        Assert.Equal(":minimize,maximize,close", WindowButtonLayout.LinuxDefault.ToString());
    }

    [Fact]
    public void ClipboardItemsCanHoldImages()
    {
        var image = new Image(ImageFormat.Png, [1, 2, 3]);
        ClipboardItem item = ClipboardItem.FromImage(image);
        Assert.Equal("", item.Text);
        Assert.Same(image, item.Image);
        Assert.Null(new ClipboardItem("x").Image);
    }
}
