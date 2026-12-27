using Gpui.Examples.Input;
using Gpui.Platform.Android.Input;
using Gpui.Platform.Android.Rendering;
using Gpui.Renderer.Software;
using static Gpui.Elements;

namespace Gpui.Platform.Android.Tests;

/// <summary>The activity, as the platform sees it: callbacks posted to a queue the test runs.</summary>
internal sealed class FakeHost : IAndroidHost
{
    private readonly Queue<Action> _posted = new();

    public List<(TimeSpan Delay, Action Callback)> Delayed { get; } = [];

    public int ApiLevel { get; set; } = 34;

    public AndroidDisplayMetrics DisplayMetrics { get; set; } = new(1080, 1920, 2, 60);

    public bool IsNightMode { get; set; }

    public float FontScale => 1;

    public bool VsyncRequested { get; set; }

    public bool? KeyboardVisible { get; private set; }

    public int Restarts { get; private set; }

    public List<(int, int, int, int)> Selections { get; } = [];

    public string? Clipboard { get; set; }

    public bool MovedToBack { get; set; }

    public bool Finished { get; private set; }

    public void Post(Action callback) => _posted.Enqueue(callback);

    public void PostDelayed(TimeSpan delay, Action callback) => Delayed.Add((delay, callback));

    public void RequestVsync() => VsyncRequested = true;

    public void SetSoftKeyboardVisible(bool visible) => KeyboardVisible = visible;

    public void RestartInput() => Restarts++;

    public void UpdateSelection(int selectionStart, int selectionEnd, int composingStart, int composingEnd) =>
        Selections.Add((selectionStart, selectionEnd, composingStart, composingEnd));

    public string? ReadClipboardText() => Clipboard;

    public void WriteClipboardText(string text) => Clipboard = text;

    public void OpenUrl(string url)
    {
    }

    public void MoveToBack() => MovedToBack = true;

    public void Finish() => Finished = true;

    /// <summary>Runs posted callbacks (the looper) until none are left.</summary>
    public void Pump()
    {
        for (int i = 0; i < 1000 && _posted.TryDequeue(out Action? callback); i++)
        {
            callback();
        }
    }
}

internal sealed class FakePresenter(AndroidRendererKind kind, SoftwareRenderer renderer) : IAndroidPresenter
{
    public AndroidRendererKind Kind => kind;

    public IPlatformAtlas Atlas => renderer.Atlas;

    public GpuSpecs GpuSpecs => new(true, "fake", kind.ToString(), "");

    public List<(int Width, int Height)> Frames { get; } = [];

    public PresentResult NextResult { get; set; } = PresentResult.Presented;

    public bool Disposed { get; private set; }

    public PresentResult Present(Scene scene, int width, int height)
    {
        Frames.Add((width, height));
        PresentResult result = NextResult;
        NextResult = PresentResult.Presented;
        return result;
    }

    public void Dispose() => Disposed = true;
}

internal sealed class FakeSurfaces : IAndroidSurfaceBackend
{
    public bool VulkanWorks { get; set; } = true;

    public List<FakePresenter> Presenters { get; } = [];

    public List<nint> Released { get; } = [];

    public IAndroidPresenter? CreateVulkan(nint nativeWindow, out string? error)
    {
        error = VulkanWorks ? null : "no Vulkan";
        if (!VulkanWorks)
        {
            return null;
        }
        var presenter = new FakePresenter(AndroidRendererKind.Vulkan, new SoftwareRenderer());
        Presenters.Add(presenter);
        return presenter;
    }

    public IAndroidPresenter CreateSoftware(nint nativeWindow, SoftwareRenderer renderer)
    {
        var presenter = new FakePresenter(AndroidRendererKind.Software, renderer);
        Presenters.Add(presenter);
        return presenter;
    }

    public void Release(nint nativeWindow) => Released.Add(nativeWindow);
}

public sealed class AndroidPlatformTests
{
    private sealed class DemoView : IRender<DemoView>
    {
        public required Entity<TextInput> Input { get; init; }
        public int Clicks;
        public int Presses;
        public int Pinches;
        public float Scrolled;
        public bool ConsumeEscape;
        public readonly List<string> Keys = [];
        public required FocusHandle Focus { get; init; }

        public IIntoElement Render(Window window, Context<DemoView> cx) =>
            Div()
                .WithId("root")
                .TrackFocus(Focus)
                .Flex()
                .FlexCol()
                .SizeFull()
                .OnKeyDown((e, w, _) =>
                {
                    Keys.Add(e.Keystroke.ToString());
                    if (ConsumeEscape && e.Keystroke.Key == "escape")
                    {
                        w.StopPropagation();
                    }
                })
                .OnScrollWheel((e, _, _) => Scrolled += e.Delta.Y)
                .OnPinch((_, _, _) => Pinches++)
                .Child(Div().WithId("button").H(Units.Px(100)).WFull()
                    .OnClick((_, _, _) => Clicks++)
                    .OnMouseDown(MouseButton.Left, (_, _, _) => Presses++))
                .Child(Input.AsView());
    }

    private readonly FakeHost _host = new();
    private readonly FakeSurfaces _surfaces = new();
    private readonly AndroidPlatform _platform;
    private DemoView? _view;

    public AndroidPlatformTests()
    {
        _platform = new AndroidPlatform(new Gpui.Testing.TestTextSystem(), _host, _surfaces, AndroidRendererKind.Vulkan);
        ApplicationHandle.Launch(_platform, _ => { }, cx => _opening = cx.OpenWindow(new WindowOptions(), (window, app) =>
        {
            _app = app;
            Entity<TextInput> input = app.New(() => new TextInput { FocusHandle = app.FocusHandle() });
            Entity<DemoView> view = app.New(() => new DemoView { Input = input, Focus = app.FocusHandle() });
            window.Focus(view.Read(app).Focus);
            _view = view.Read(app);
            return view;
        }));
        _host.Pump();
        Assert.True(_opening!.IsCompletedSuccessfully);
    }

    private AndroidWindow Window => _platform.Windows[^1];

    private void Frame()
    {
        _host.VsyncRequested = false;
        _platform.OnVsync();
        _host.Pump();
    }

    private void ShowSurface()
    {
        _platform.OnSurfaceCreated(42, 1080, 1920);
        Assert.True(_host.VsyncRequested);
        Frame();
    }

    private void Tap(float x, float y, double ms = 0)
    {
        // Physical pixels; the density is 2.
        _platform.OnTouch(TouchAction.Down, 0, [new TouchPointer(0, new Point<Pixels>(x, y))], TimeSpan.FromMilliseconds(ms), AndroidMetaState.None);
        _platform.OnTouch(TouchAction.Up, 0, [new TouchPointer(0, new Point<Pixels>(x, y))], TimeSpan.FromMilliseconds(ms + 50), AndroidMetaState.None);
        _host.Pump();
    }

    [Fact]
    public void WindowFillsTheActivityInLogicalPixels()
    {
        Assert.Equal(new Size<Pixels>(540, 960), Window.ContentSize);
        Assert.Equal(2f, Window.ScaleFactor);
        Assert.Equal(WindowVisibility.Hidden, Window.Visibility);
        Assert.Equal(new Size<Pixels>(540, 960), _platform.PrimaryDisplay!.Bounds.Size);
    }

    [Fact]
    public void FramesWaitForTheSurfaceThenGoToVulkan()
    {
        Assert.Empty(_surfaces.Presenters);
        ShowSurface();
        FakePresenter presenter = Assert.Single(_surfaces.Presenters);
        Assert.Equal(AndroidRendererKind.Vulkan, presenter.Kind);
        Assert.Equal((1080, 1920), presenter.Frames[^1]);
        Assert.Equal(AndroidRendererKind.Vulkan, Window.Renderer);
        Assert.Equal(WindowVisibility.Visible, Window.Visibility);
        Assert.Same(presenter.Atlas, Window.SpriteAtlas);

        // Rotation: the surface changes size and GPUI lays out again.
        _platform.OnSurfaceChanged(1920, 1080);
        Frame();
        Assert.Equal(new Size<Pixels>(960, 540), Window.ContentSize);
        Assert.Equal((1920, 1080), presenter.Frames[^1]);
    }

    [Fact]
    public void IdleWindowsDoNotDraw()
    {
        ShowSurface();
        // The first Vulkan frame was painted against the software atlas, so one more frame follows it.
        Frame();
        int frames = _surfaces.Presenters[0].Frames.Count;
        Frame();
        Frame();
        Assert.Equal(frames, _surfaces.Presenters[0].Frames.Count);
        Assert.False(_host.VsyncRequested);
    }

    [Fact]
    public void WithoutVulkanTheSoftwareRendererDraws()
    {
        _surfaces.VulkanWorks = false;
        ShowSurface();
        Assert.Equal(AndroidRendererKind.Software, Assert.Single(_surfaces.Presenters).Kind);
    }

    [Fact]
    public void VulkanFailureFallsBackToSoftwareAndRendersAgain()
    {
        ShowSurface();
        FakePresenter vulkan = _surfaces.Presenters[0];
        vulkan.NextResult = PresentResult.Failed;
        _view!.Clicks = 0;
        Tap(100, 100); // anything that redraws
        Frame();
        Assert.True(vulkan.Disposed);
        Assert.True(_host.VsyncRequested);
        Frame();
        FakePresenter software = _surfaces.Presenters[^1];
        Assert.Equal(AndroidRendererKind.Software, software.Kind);
        Assert.NotEmpty(software.Frames);
    }

    [Fact]
    public void SurfaceDestroyedReleasesTheWindowAndHidesIt()
    {
        ShowSurface();
        _platform.OnSurfaceDestroyed();
        Assert.True(_surfaces.Presenters[0].Disposed);
        Assert.Equal([42], _surfaces.Released);
        Assert.Equal(WindowVisibility.Hidden, Window.Visibility);

        // Back from the background: a new surface, a new presenter, everything drawn again.
        _platform.OnSurfaceCreated(43, 1080, 1920);
        Frame();
        Assert.Equal(2, _surfaces.Presenters.Count);
        Assert.NotEmpty(_surfaces.Presenters[1].Frames);
    }

    [Fact]
    public void InputIsDispatchedFromALooperMessageOfItsOwn()
    {
        ShowSurface();
        _platform.OnTouch(TouchAction.Down, 0, [new TouchPointer(0, new Point<Pixels>(100, 100))], TimeSpan.Zero, AndroidMetaState.None);
        _platform.OnTouch(TouchAction.Up, 0, [new TouchPointer(0, new Point<Pixels>(100, 100))], TimeSpan.FromMilliseconds(50), AndroidMetaState.None);
        // Not inside the Java callback...
        Assert.Equal(0, _view!.Clicks);
        _host.Pump();
        // ...but right after it.
        Assert.Equal(1, _view.Clicks);
        Assert.Equal(new Point<Pixels>(-1, -1), Window.MousePosition);
    }

    [Fact]
    public void LongPressPressesTheButton()
    {
        ShowSurface();
        _platform.OnTouch(TouchAction.Down, 0, [new TouchPointer(0, new Point<Pixels>(100, 100))], TimeSpan.Zero, AndroidMetaState.None);
        _host.Pump();
        Assert.Equal(0, _view!.Presses);
        (TimeSpan delay, Action longPress) = Assert.Single(_host.Delayed);
        Assert.Equal(TimeSpan.FromMilliseconds(400), delay);
        longPress();
        _host.Pump();
        Assert.Equal(1, _view.Presses);
    }

    [Fact]
    public void DraggingScrollsAndTwoFingersPinch()
    {
        ShowSurface();
        TimeSpan t = TimeSpan.Zero;
        _platform.OnTouch(TouchAction.Down, 0, [new TouchPointer(0, new Point<Pixels>(500, 1500))], t, AndroidMetaState.None);
        _platform.OnTouch(TouchAction.Move, 0, [new TouchPointer(0, new Point<Pixels>(500, 1300))], t, AndroidMetaState.None);
        _platform.OnTouch(TouchAction.Up, 0, [new TouchPointer(0, new Point<Pixels>(500, 1300))], t, AndroidMetaState.None);
        _host.Pump();
        Assert.Equal(-100f, _view!.Scrolled);
        Assert.Equal(0, _view.Clicks);

        _platform.OnTouch(TouchAction.Down, 0, [new TouchPointer(0, new Point<Pixels>(400, 1000))], t, AndroidMetaState.None);
        _platform.OnTouch(TouchAction.PointerDown, 1, [new TouchPointer(0, new Point<Pixels>(400, 1000)), new TouchPointer(1, new Point<Pixels>(600, 1000))], t, AndroidMetaState.None);
        _platform.OnTouch(TouchAction.Move, 0, [new TouchPointer(0, new Point<Pixels>(300, 1000)), new TouchPointer(1, new Point<Pixels>(700, 1000))], t, AndroidMetaState.None);
        _platform.OnTouch(TouchAction.Up, 0, [new TouchPointer(0, new Point<Pixels>(300, 1000))], t, AndroidMetaState.None);
        _host.Pump();
        Assert.True(_view.Pinches >= 2);
    }

    [Fact]
    public void HardwareKeysReachGpuiButSystemKeysStayWithAndroid()
    {
        ShowSurface();
        Assert.True(_platform.OnKey(true, AndroidKeyCode.A, AndroidMetaState.Ctrl, 0, 'a', 0));
        Assert.True(_platform.OnKey(false, AndroidKeyCode.A, AndroidMetaState.Ctrl, 0, 'a', 0));
        Assert.False(_platform.OnKey(true, AndroidKeyCode.VolumeUp, 0, 0, 0, 0));
        _host.Pump();
        Assert.Contains("ctrl-a", _view!.Keys);
    }

    [Fact]
    public void UnhandledBackSendsTheAppToTheBackground()
    {
        ShowSurface();
        _platform.OnBackPressed();
        _host.Pump();
        Assert.Contains("escape", _view!.Keys);
        Assert.True(_host.MovedToBack);

        // An app that handles escape keeps the back gesture.
        _host.MovedToBack = false;
        _view.ConsumeEscape = true;
        _platform.OnBackPressed();
        _host.Pump();
        Assert.False(_host.MovedToBack);
    }

    [Fact]
    public void InsetsAreLogicalAndCombineBarsAndCutout()
    {
        ShowSurface();
        _platform.OnInsetsChanged(new AndroidInsets(0, 48, 0, 96), new AndroidInsets(0, 60, 0, 0), new AndroidInsets(0, 0, 0, 600));
        _host.Pump();
        Assert.Equal(new Edges<Pixels>(30, 0, 48, 0), Window.Insets.SafeArea);
        Assert.Equal(new Edges<Pixels>(0, 0, 300, 0), Window.Insets.Ime);
        Assert.Equal(new Edges<Pixels>(30, 0, 300, 0), Window.Insets.Effective);
        Assert.Equal(new Bounds<Pixels>(new(0, 30), new(540, 960 - 30 - 48)), _platform.PrimaryDisplay!.VisibleBounds);
        Assert.True(_host.VsyncRequested);
    }

    [Fact]
    public void FocusedTextInputShowsTheKeyboardAndTakesInputMethodText()
    {
        ShowSurface();
        Assert.Null(_host.KeyboardVisible);
        // Focus the input, then draw so the window publishes its input handler.
        _opening!.Result.Update(AppOf(), (window, app) => window.Focus(_view!.Input.Read(app).FocusHandle));
        Frame();
        Assert.True(_host.KeyboardVisible);
        Assert.True(_platform.Ime.IsActive);
        Assert.Equal(1, _host.Restarts);

        _platform.Ime.SetComposingText("he", 1);
        _platform.Ime.CommitText("hello", 1);
        _host.Pump();
        Assert.Equal("hello", _view!.Input.Read(AppOf()).Content);
        // The input method hears where the caret went.
        Assert.Equal((5, 5, -1, -1), _host.Selections[^1]);

        // A hardware key that types: the input method is told the text changed under it.
        int restarts = _host.Restarts;
        _platform.OnKey(true, AndroidKeyCode.A + 23, AndroidMetaState.None, 'x', 'x', 0);
        _host.Pump();
        Assert.Equal("hellox", _view.Input.Read(AppOf()).Content);
        Assert.Equal(restarts + 1, _host.Restarts);
    }

    [Fact]
    public void ClipboardAppearanceAndQuitGoThroughTheHost()
    {
        _platform.WriteClipboard(ClipboardKind.Standard, new ClipboardItem("copied"));
        Assert.Equal("copied", _host.Clipboard);
        Assert.Equal("copied", _platform.ReadClipboard(ClipboardKind.Standard)?.Text);
        Assert.Null(_platform.ReadClipboard(ClipboardKind.Primary));

        Assert.Equal(WindowAppearance.Light, _platform.WindowAppearance);
        _host.IsNightMode = true;
        _platform.OnConfigurationChanged();
        _host.Pump();
        Assert.Equal(WindowAppearance.Dark, Window.Appearance);

        _platform.Quit();
        Assert.True(_host.Finished);
    }

    [Fact]
    public void FinishingTheActivityClosesTheWindows()
    {
        _platform.OnDestroyed(finishing: true);
        _host.Pump();
        Assert.Empty(_platform.Windows);
        Assert.True(_host.Finished);
    }

    [Fact]
    public void NewerWindowsTakeTheSurfaceUntilTheyClose()
    {
        ShowSurface();
        AndroidWindow first = Window;
        AndroidWindow second = (AndroidWindow)_platform.OpenWindow(new WindowId(99), new WindowParams(default, new WindowOptions()));
        Assert.Equal(WindowVisibility.Hidden, first.Visibility);
        Assert.Equal(WindowVisibility.Visible, second.Visibility);
        second.Dispose();
        Assert.Same(first, Window);
        Assert.Equal(WindowVisibility.Visible, first.Visibility);
    }

    private Task<WindowHandle<DemoView>>? _opening;

    private App? _app;

    private App AppOf() => _app ?? throw new InvalidOperationException("The window wasn't built.");
}
