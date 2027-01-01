using Gpui.Examples.Input;
using Gpui.Platform.Android.Accessibility;
using Gpui.Platform.Android.Storage;
using Gpui.Platform.Android.Ime;
using Gpui.Platform.Android.Input;
using Gpui.Platform.Android.Rendering;
using Gpui.Renderer.Software;
using static Gpui.Elements;

namespace Gpui.Platform.Android.Tests;

/// <summary>The activity, as the platform sees it: callbacks posted to a queue the test runs.</summary>
internal sealed class FakeHost : IAndroidHost
{
    private readonly Queue<Action> _posted = new();

    public int ApiLevel { get; set; } = 34;

    public AndroidDisplayMetrics DisplayMetrics { get; set; } = new(1080, 1920, 2, 60);

    public bool IsNightMode { get; set; }

    public int DisplayId { get; set; }

    public IReadOnlyList<AndroidDisplayInfo> Displays { get; set; } = [];

    public float FontScale => 1;

    public GestureTuning GestureTuning => AndroidGestures.DefaultTuning;

    public bool VsyncRequested { get; set; }

    public bool? KeyboardVisible { get; private set; }

    public int Restarts { get; private set; }

    public List<(int, int, int, int)> Selections { get; } = [];

    public string? Clipboard { get; set; }

    public bool MovedToBack { get; set; }

    public bool Finished { get; private set; }

    public void Post(Action callback) => _posted.Enqueue(callback);

    public void RequestVsync() => VsyncRequested = true;

    public void SetSoftKeyboardVisible(bool visible) => KeyboardVisible = visible;

    public void RestartInput() => Restarts++;

    public void UpdateSelection(int selectionStart, int selectionEnd, int composingStart, int composingEnd) =>
        Selections.Add((selectionStart, selectionEnd, composingStart, composingEnd));

    public string? ReadClipboardText() => Clipboard;

    public List<(int Token, ImeExtractedText Text)> ExtractedUpdates { get; } = [];

    public void UpdateExtractedText(int token, ImeExtractedText text) => ExtractedUpdates.Add((token, text));

    public List<ImeCursorAnchor> CursorAnchors { get; } = [];

    public void UpdateCursorAnchorInfo(ImeCursorAnchor anchor) => CursorAnchors.Add(anchor);

    /// <summary>An image clip: its URI's bytes (in <see cref="Documents"/>) and MIME types.</summary>
    public AndroidClip? Clip { get; set; }

    public AndroidClip? ReadClipboard() => Clip ?? (Clipboard is { } text ? new AndroidClip(text, null, ["text/plain"]) : null);

    public (byte[] Bytes, string MimeType, string? Text)? ClipboardImage { get; private set; }

    public void WriteClipboardImage(byte[] bytes, string mimeType, string? text)
    {
        ClipboardImage = (bytes, mimeType, text);
        string file = Path.Combine(CacheDirectory, $"clip-{Guid.NewGuid():N}");
        File.WriteAllBytes(file, bytes);
        Documents["content://gpui.clipboard/clip"] = ("clip", file);
        Clip = new AndroidClip(text, "content://gpui.clipboard/clip", [mimeType, .. text is null ? Array.Empty<string>() : ["text/plain"]]);
    }

    public void WriteClipboardText(string text)
    {
        Clipboard = text;
        Clip = null;
    }

    public void OpenUrl(string url)
    {
    }

    public void MoveToBack() => MovedToBack = true;

    public void Finish() => Finished = true;

    public (int X, int Y) ViewLocationOnScreen { get; set; }

    public List<AndroidA11yEvent> A11yEvents { get; } = [];

    public void SendAccessibilityEvent(AndroidA11yEvent e) => A11yEvents.Add(e);

    public List<AndroidDocumentRequest> DocumentRequests { get; } = [];

    public bool PickerAvailable { get; set; } = true;

    /// <summary>content:// URIs and the files behind them.</summary>
    public Dictionary<string, (string Name, string File)> Documents { get; } = [];

    public string CacheDirectory { get; set; } = Path.GetTempPath();

    public bool StartDocumentRequest(AndroidDocumentRequest request)
    {
        DocumentRequests.Add(request);
        return PickerAvailable;
    }

    public Stream? OpenDocument(string uri, bool write) => Documents.TryGetValue(uri, out var document)
        ? write ? File.Create(document.File) : File.OpenRead(document.File)
        : null;

    public string? DocumentName(string uri) => Documents.TryGetValue(uri, out var document) ? document.Name : null;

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
        public bool ClaimBack;
        public readonly List<BackGesturePhase> BackPhases = [];
        public readonly List<float> BackProgress = [];
        public readonly List<Point<Pixels>> BackStarts = [];
        public readonly List<string> Keys = [];
        public required FocusHandle Focus { get; init; }

        // An element with a back gesture listener claims the gestures that start over it.
        private Div WithBack(Div div) => !ClaimBack ? div : div.OnBackGesture((e, _, _) =>
        {
            BackPhases.Add(e.Phase);
            BackProgress.Add(e.Progress);
            BackStarts.Add(e.StartPosition);
        });

        public IIntoElement Render(Window window, Context<DemoView> cx) =>
            WithBack(Div())
                .WithId("root")
                .TrackFocus(Focus)
                .Flex()
                .FlexCol()
                .SizeFull()
                .OnKeyDown((e, _, _) => Keys.Add(e.Keystroke.ToString()))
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
        _handle = _opening.Result;
    }

    private readonly WindowHandle<DemoView> _handle;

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
        _platform.OnTouch(TouchAction.Down, 0, [new TouchPointer(0, new Point<Pixels>(x, y))], TimeSpan.Zero, AndroidMetaState.None);
        _platform.OnTouch(TouchAction.Up, 0, [new TouchPointer(0, new Point<Pixels>(x, y))], TimeSpan.Zero, AndroidMetaState.None);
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
    public void ExternalDisplaysAreListedAfterTheActivitysOwn()
    {
        Assert.Single(_platform.Displays);
        int changes = 0;
        int windowDisplayChanges = 0;
        _platform.OnDisplaysChanged(() => changes++);
        Window.Callbacks.DisplayChanged += () => windowDisplayChanges++;
        _host.Displays = [new(0, "Built-in", 1080, 1920, 2, 60), new(2, "HDMI", 3840, 2160, 1.5f, 30)];
        _platform.OnDisplaysChanged();
        Assert.Equal(0, changes);
        _host.Pump();
        Assert.Equal(1, changes);
        IReadOnlyList<IPlatformDisplay> displays = _platform.Displays;
        Assert.Equal([new DisplayId(0), new DisplayId(2)], displays.Select(d => d.Id));
        Assert.Same(_platform.PrimaryDisplay, displays[0]);
        Assert.Equal(new Size<Pixels>(2560, 1440), displays[1].Bounds.Size);
        Assert.Equal(1.5f, displays[1].ScaleFactor);
        Assert.Equal(TimeSpan.FromSeconds(1 / 30f), displays[1].RefreshInterval);
        Assert.Equal(0, windowDisplayChanges);

        // The activity moved to the external display: it is listed first, and the window's display changed.
        _host.DisplayId = 2;
        _platform.OnConfigurationChanged();
        _host.Pump();
        Assert.Equal(1, windowDisplayChanges);
        Assert.Equal([new DisplayId(2), new DisplayId(0)], _platform.Displays.Select(d => d.Id));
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
        _platform.OnTouch(TouchAction.Up, 0, [new TouchPointer(0, new Point<Pixels>(100, 100))], TimeSpan.Zero, AndroidMetaState.None);
        // Not inside the Java callback...
        Assert.Equal(0, _view!.Clicks);
        _host.Pump();
        // ...but right after it.
        Assert.Equal(1, _view.Clicks);
        Assert.Equal(new Point<Pixels>(-1, -1), Window.MousePosition);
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
        // The window's gesture recognizer turned the drag into a touch pan.
        Assert.True(_view!.Scrolled < 0);
        Assert.Equal(0, _view.Clicks);

        _platform.OnTouch(TouchAction.Down, 0, [new TouchPointer(0, new Point<Pixels>(400, 1000))], t, AndroidMetaState.None);
        _platform.OnTouch(TouchAction.PointerDown, 1, [new TouchPointer(0, new Point<Pixels>(400, 1000)), new TouchPointer(1, new Point<Pixels>(600, 1000))], t, AndroidMetaState.None);
        _platform.OnTouch(TouchAction.Move, 0, [new TouchPointer(0, new Point<Pixels>(300, 1000)), new TouchPointer(1, new Point<Pixels>(700, 1000))], t, AndroidMetaState.None);
        _platform.OnTouch(TouchAction.Up, 0, [new TouchPointer(0, new Point<Pixels>(300, 1000))], t, AndroidMetaState.None);
        _host.Pump();
        // The window's recognizer pinched (Android turns Window.TouchPinchEnabled on).
        Assert.True(_view.Pinches >= 2);
    }

    [Fact]
    public void BatchedSamplesBecomeMovesAndPredictionsRideOnTheLast()
    {
        ShowSurface();
        var touches = new List<TouchEvent>();
        Func<PlatformInput, DispatchEventResult> dispatch = Window.Callbacks.Input!;
        Window.Callbacks.Input = input =>
        {
            if (input is TouchEvent touch)
            {
                touches.Add(touch);
            }
            return dispatch(input);
        };
        _platform.OnTouch(TouchAction.Down, 0, [new TouchPointer(0, new Point<Pixels>(500, 1500))], TimeSpan.FromMilliseconds(30), AndroidMetaState.None);
        _platform.OnTouch(TouchAction.Move, 0, [new TouchPointer(0, new Point<Pixels>(500, 1200))], TimeSpan.Zero, AndroidMetaState.None,
            [new TouchHistorySample(new Point<Pixels>(500, 1400), TimeSpan.FromMilliseconds(20)), new TouchHistorySample(new Point<Pixels>(500, 1300), TimeSpan.FromMilliseconds(10))],
            new Point<Pixels>(500, 1100));
        _host.Pump();
        Assert.Equal([TouchPhase.Started, TouchPhase.Moved, TouchPhase.Moved, TouchPhase.Moved], touches.Select(t => t.Phase));
        // Logical pixels (density 2), dated oldest first, one touch.
        Assert.Equal([750f, 700f, 650f, 600f], touches.Select(t => t.Position.Y.Value));
        Assert.True(touches[1].Timestamp < touches[2].Timestamp && touches[2].Timestamp < touches[3].Timestamp);
        Assert.Single(touches.Select(t => t.Id).Distinct());
        Assert.Equal([null, null, null, new Point<Pixels>(250, 550)], touches.Select(t => t.PredictedPosition));

        // Two fingers (one raw touch each, pinched by the core recognizer): history and prediction are only for one finger.
        touches.Clear();
        _platform.OnTouch(TouchAction.PointerDown, 1, [new TouchPointer(0, new Point<Pixels>(500, 1200)), new TouchPointer(1, new Point<Pixels>(700, 1200))], TimeSpan.Zero, AndroidMetaState.None);
        _platform.OnTouch(TouchAction.Move, 0, [new TouchPointer(0, new Point<Pixels>(400, 1200)), new TouchPointer(1, new Point<Pixels>(800, 1200))], TimeSpan.Zero, AndroidMetaState.None,
            [new TouchHistorySample(new Point<Pixels>(450, 1200), TimeSpan.FromMilliseconds(5))], new Point<Pixels>(300, 1200));
        _host.Pump();
        Assert.Equal([TouchPhase.Started, TouchPhase.Moved, TouchPhase.Moved], touches.Select(t => t.Phase));
        Assert.Equal([200f, 400f], touches.Skip(1).Select(t => t.Position.X.Value).Order());
        Assert.All(touches, t => Assert.Null(t.PredictedPosition));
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
    public void UnclaimedBackSendsTheAppToTheBackground()
    {
        ShowSurface();
        _platform.OnBackInvoked(started: false);
        _host.Pump();
        Assert.True(_host.MovedToBack);
    }

    [Fact]
    public void ClaimedBackGestureFollowsProgressToTheOutcome()
    {
        _view!.ClaimBack = true;
        ShowSurface();
        _platform.OnBackStarted(new Point<Pixels>(0, 800));
        _platform.OnBackProgressed(0.4f);
        _platform.OnBackCancelled();
        _platform.OnBackStarted(null);
        _platform.OnBackInvoked(started: true);
        _host.Pump();
        Assert.False(_host.MovedToBack);
        Assert.Equal(
            [BackGesturePhase.Started, BackGesturePhase.Progressed, BackGesturePhase.Cancelled, BackGesturePhase.Started, BackGesturePhase.Committed],
            _view.BackPhases);
        Assert.Equal(0.4f, _view.BackProgress[1]);
        // Physical pixels at density 2; without a position, the leading edge halfway down.
        Assert.Equal(new Point<Pixels>(0, 400), _view.BackStarts[0]);
        Assert.Equal(new Point<Pixels>(0, 480), _view.BackStarts[3]);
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
        Assert.Equal(default, Window.Insets.CornerRadii);
        Assert.Equal(new Bounds<Pixels>(new(0, 30), new(540, 960 - 30 - 48)), _platform.PrimaryDisplay!.VisibleBounds);
        Assert.True(_host.VsyncRequested);
    }

    [Fact]
    public void FocusedTextInputShowsTheKeyboardAndTakesInputMethodText()
    {
        ShowSurface();
        Assert.Null(_host.KeyboardVisible);
        // Focus the input, then draw so the window publishes its input handler.
        _handle.Update(AppOf(), (window, app) => window.Focus(_view!.Input.Read(app).FocusHandle));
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

        // The input method moves the selection through the handler's SetSelectedTextRange.
        _platform.Ime.SetSelection(0, 5);
        _host.Pump();
        Assert.Equal(new Range(0, 5), _view.Input.Read(AppOf()).SelectedRange);
        Assert.Equal("hellox", _view.Input.Read(AppOf()).Content);

        // The field asked for sentence capitalization, corrections and a Done key.
        EditorAttributes attributes = EditorAttributes.For(_platform.TextInputConfiguration);
        Assert.Equal(EditorAttributes.TypeClassText | EditorAttributes.FlagCapSentences | EditorAttributes.FlagAutoCorrect, attributes.InputType);
        Assert.Equal(EditorAttributes.ActionDone, attributes.ImeOptions & 0xFF);

        // Focus moves away: the input session ends and the keyboard hides.
        _handle.Update(AppOf(), (window, app) => window.Focus(_view.Focus));
        Frame();
        Assert.False(_host.KeyboardVisible);
        Assert.False(_platform.Ime.IsActive);
    }

    private void FocusInput()
    {
        ShowSurface();
        _handle.Update(AppOf(), (window, app) => window.Focus(_view!.Input.Read(app).FocusHandle));
        Frame();
        Assert.True(_platform.Ime.IsActive);
    }

    [Fact]
    public void MonitoringInputMethodsHearExtractedTextChanges()
    {
        FocusInput();
        _platform.Ime.CommitText("ab", 1);
        _host.Pump();
        ImeExtractedText first = _platform.Ime.GetExtractedText(token: 7, monitor: true);
        Assert.Equal(new ImeExtractedText("ab", 0, 2, 2), first);
        Assert.Empty(_host.ExtractedUpdates);

        // The input method's own edit, then one it didn't make (a hardware key): both are reported.
        _platform.Ime.CommitText("c", 1);
        _host.Pump();
        Assert.Equal((7, new ImeExtractedText("abc", 0, 3, 3)), _host.ExtractedUpdates[^1]);
        _platform.OnKey(true, AndroidKeyCode.A + 3, AndroidMetaState.None, 'd', 'd', 0);
        _host.Pump();
        Assert.Equal((7, new ImeExtractedText("abcd", 0, 4, 4)), _host.ExtractedUpdates[^1]);
        int reports = _host.ExtractedUpdates.Count;
        // Nothing changed: nothing reported.
        _platform.OnTouch(TouchAction.Down, 0, [new TouchPointer(0, new Point<Pixels>(1000, 1800))], TimeSpan.Zero, AndroidMetaState.None);
        _host.Pump();
        Assert.Equal(reports, _host.ExtractedUpdates.Count);

        // A new input session forgets the monitor.
        _handle.Update(AppOf(), (window, _) => window.Focus(_view!.Focus));
        Frame();
        Assert.Null(_platform.Ime.ExtractedTextMonitor);
    }

    [Fact]
    public void CursorAnchorsFollowTheCaretForMonitoringInputMethods()
    {
        FocusInput();
        Assert.True(_platform.Ime.RequestCursorUpdates(ImeCursorUpdates.Immediate | ImeCursorUpdates.Monitor));
        _host.Pump();
        ImeCursorAnchor empty = Assert.Single(_host.CursorAnchors);
        Assert.Equal((0, 0, -1), (empty.SelectionStart, empty.SelectionEnd, empty.ComposingStart));

        _host.ViewLocationOnScreen = (0, 48);
        _platform.Ime.SetComposingText("hel", 1);
        _host.Pump();
        Frame();
        ImeCursorAnchor composing = _host.CursorAnchors[^1];
        Assert.Equal((3, 3, 0, "hel"), (composing.SelectionStart, composing.SelectionEnd, composing.ComposingStart, composing.ComposingText));
        Assert.Equal([0, 1, 2], composing.Characters.Select(c => c.Index));
        Assert.Equal((0, 48), composing.ViewOrigin);
        // In physical pixels (density 2), left to right, the caret after the composition.
        Bounds<Pixels> caret = Window.InputHandler!.BoundsForRange(new Range(3, 3))!.Value;
        Assert.Equal(caret.Left.Value * 2, composing.InsertionMarker!.Value.X);
        Assert.True(composing.Characters[0].Bounds.Left < composing.Characters[2].Bounds.Left);
        Assert.Single(composing.VisibleLines);

        // Unchanged: no new report.
        int reports = _host.CursorAnchors.Count;
        Frame();
        Assert.Equal(reports, _host.CursorAnchors.Count);

        // A frame that moves the text without editing it (here: the view moved on screen) reports it.
        _host.ViewLocationOnScreen = (0, 100);
        _handle.Update(AppOf(), (window, _) => window.Refresh());
        Frame();
        Assert.Equal((0, 100), _host.CursorAnchors[^1].ViewOrigin);

        // Stopping the monitor stops the reports.
        reports = _host.CursorAnchors.Count;
        _platform.Ime.RequestCursorUpdates(ImeCursorUpdates.None);
        _platform.Ime.CommitText("hello", 1);
        _host.Pump();
        Frame();
        Assert.Equal(reports, _host.CursorAnchors.Count);
    }

    [Fact]
    public void AppRequestsShowAndHideTheKeyboard()
    {
        ShowSurface();
        _handle.Update(AppOf(), (window, _) => window.RequestVirtualKeyboard());
        _host.Pump();
        Assert.True(_host.KeyboardVisible);
        _handle.Update(AppOf(), (window, _) => window.DismissVirtualKeyboard());
        _host.Pump();
        Assert.False(_host.KeyboardVisible);
    }

    [Fact]
    public void LifecycleAndMemoryWarningsReachTheApp()
    {
        var phases = new List<AppLifecyclePhase>();
        int warnings = 0;
        AppOf().OnAppLifecycle((phase, _) => phases.Add(phase));
        AppOf().OnMemoryWarning(_ => warnings++);
        _platform.OnResumed(false);
        _platform.OnVisibilityChanged(false);
        _platform.OnLowMemory();
        _platform.OnVisibilityChanged(true);
        _platform.OnResumed(true);
        _platform.OnDestroyed(finishing: false);
        _host.Pump();
        Assert.Equal([AppLifecyclePhase.Inactive, AppLifecyclePhase.Background, AppLifecyclePhase.Foreground, AppLifecyclePhase.Active, AppLifecyclePhase.Disconnected], phases);
        Assert.Equal(1, warnings);
    }

    [Fact]
    public void DisplayCornerRadiiAreLogical()
    {
        ShowSurface();
        WindowInsets? announced = null;
        Window.Callbacks.InsetsChanged += insets => announced = insets;
        _platform.OnInsetsChanged(default, default, default, new AndroidCornerRadii(96, 96, 80, 0));
        _host.Pump();
        Assert.Equal(new Corners<Pixels>(48, 48, 40, 0), Window.Insets.CornerRadii);
        Assert.Equal(new Corners<Pixels>(48, 48, 40, 0), announced?.CornerRadii);
    }

    [Fact]
    public void InsetChangesAreAnnouncedToTheWindow()
    {
        ShowSurface();
        WindowInsets? announced = null;
        Window.Callbacks.InsetsChanged += insets => announced = insets;
        _platform.OnInsetsChanged(default, default, new AndroidInsets(0, 0, 0, 500));
        _host.Pump();
        Assert.Equal(new Edges<Pixels>(0, 0, 250, 0), announced?.Ime);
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
