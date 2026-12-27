using static Gpui.Elements;

namespace Gpui.Tests;

/// <summary>
/// The platform-neutral mobile APIs iOS and Android backends drive: lifecycle and memory warnings, insets and the visual
/// viewport, the virtual keyboard, and the focused text input's configuration and state.
/// </summary>
public sealed class MobilePlatformTests
{
    private sealed class Field : IEntityInputHandler<Field>, IRender<Field>
    {
        public FocusHandle Focus { get; } = new();
        public string Text = "hello";
        public TextInputConfiguration Configuration;
        public bool Accepts = true;
        public Range? SelectedByPlatform;

        public IIntoElement Render(Window window, Context<Field> cx) =>
            Div().Size(Px(100)).TrackFocus(Focus).Child(Canvas((bounds, w, app) => w.HandleInput(Focus, new ElementInputHandler<Field>(cx.Entity, bounds))));

        public string? TextForRange(Range range, out Range? adjustedRange, Window window, Context<Field> cx)
        {
            adjustedRange = range;
            return Text[range];
        }

        public Utf16Selection? SelectedTextRange(bool ignoreDisabledInput, Window window, Context<Field> cx) => new(new Range(Text.Length, Text.Length), false);
        public Range? MarkedTextRange(Window window, Context<Field> cx) => null;
        public void UnmarkText(Window window, Context<Field> cx) { }
        public void ReplaceTextInRange(Range? range, string text, Window window, Context<Field> cx) => Text += text;
        public void ReplaceAndMarkTextInRange(Range? range, string newText, Range? newSelectedRange, Window window, Context<Field> cx) => Text += newText;
        public Bounds<Pixels>? BoundsForRange(Range rangeUtf16, Bounds<Pixels> elementBounds, Window window, Context<Field> cx) => null;
        public int? CharacterIndexForPoint(Point<Pixels> point, Window window, Context<Field> cx) => null;
        public TextInputConfiguration TextInputConfiguration(Window window, Context<Field> cx) => Configuration;
        public bool AcceptsTextInput(Window window, Context<Field> cx) => Accepts;
        public int? TextLengthUtf16(Window window, Context<Field> cx) => Text.Length;
        public Range? TextInputEditableRange(Window window, Context<Field> cx) => new Range(1, Text.Length);
        public void SetSelectedTextRange(Range rangeUtf16, Window window, Context<Field> cx) => SelectedByPlatform = rangeUtf16;
    }

    [Fact]
    public void LifecycleAndMemoryWarningsReachObserversUntilTheirSubscriptionIsDisposed()
    {
        var cx = new TestAppContext(0);
        var seen = new List<string>();
        Subscription lifecycle = cx.App.OnAppLifecycle((phase, _) => seen.Add(phase.ToString()));
        Subscription memory = cx.App.OnMemoryWarning(_ => seen.Add("memory"));
        cx.Platform.SimulateAppLifecycle(AppLifecyclePhase.Foreground);
        cx.Platform.SimulateAppLifecycle(AppLifecyclePhase.Active);
        cx.Platform.SimulateMemoryWarning();
        lifecycle.Dispose();
        memory.Dispose();
        cx.Platform.SimulateAppLifecycle(AppLifecyclePhase.Background);
        cx.Platform.SimulateMemoryWarning();
        Assert.Equal(["Foreground", "Active", "memory"], seen);
    }

    [Fact]
    public void AnInsetsChangeRedrawsAndFullyVisibleBoundsAvoidTheSafeAreaAndKeyboard()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new Field()));
        window.DrawIfDirty();
        Size<Pixels> viewport = window.Window.ViewportSize;
        Assert.Equal(new Bounds<Pixels>(default, viewport), window.Window.FullyVisibleBounds);
        var insets = new WindowInsets(new Edges<Pixels>(47, 0, 34, 0), new Edges<Pixels>(0, 0, 300, 0), default);
        window.PlatformWindow.SimulateInsetsChange(insets);
        Assert.True(window.Window.IsDirty);
        Assert.Equal(insets, window.Window.Insets);
        Assert.Equal(new Bounds<Pixels>(new Point<Pixels>(0, 47), new Size<Pixels>(viewport.Width, viewport.Height - 47 - 300)), window.Window.FullyVisibleBounds);
        // The visual viewport narrows it further.
        window.DrawIfDirty();
        window.PlatformWindow.SimulateVisualViewportChange(new Bounds<Pixels>(new Point<Pixels>(10, 0), new Size<Pixels>(100, 100)));
        Assert.True(window.Window.IsDirty);
        Assert.Equal(new Bounds<Pixels>(new Point<Pixels>(10, 47), new Size<Pixels>(100, 53)), window.Window.FullyVisibleBounds);
    }

    [Fact]
    public void VirtualKeyboardRequestsReachThePlatformWindow()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new Field()));
        window.Window.RequestVirtualKeyboard();
        window.Window.DismissVirtualKeyboard();
        Assert.Equal([true, false], window.PlatformWindow.SoftKeyboardRequests);
    }

    [Fact]
    public void FocusingATextInputReportsFocusAndForwardsItsConfigurationOnlyWhenItChanges()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new Field()));
        Field field = window.RootView.Read(cx.App);
        window.DrawIfDirty();
        // Without a text input the default configuration is forwarded once.
        Assert.Equal([default(TextInputConfiguration)], window.PlatformWindow.TextInputConfigurations);
        Assert.Empty(window.PlatformWindow.TextInputStateChanges);

        field.Configuration = new TextInputConfiguration(Autocorrect: true, Autocapitalize.Sentences, Suggestions: true, TextInputAction.Search);
        window.Window.Focus(field.Focus);
        window.Refresh();
        Assert.Equal([TextInputStateChange.FocusGained], window.PlatformWindow.TextInputStateChanges);
        Assert.Equal(field.Configuration, window.PlatformWindow.TextInputConfigurations[^1]);
        int forwarded = window.PlatformWindow.TextInputConfigurations.Count;
        window.Refresh();
        Assert.Equal(forwarded, window.PlatformWindow.TextInputConfigurations.Count);

        // App-driven edits and selection moves are reported for the focused field only.
        window.Window.NotifyTextInputChanged(field.Focus);
        window.Window.NotifyTextSelectionChanged(field.Focus);
        window.Window.NotifyTextInputChanged(new FocusHandle());
        Assert.Equal([TextInputStateChange.FocusGained, TextInputStateChange.ContentChanged, TextInputStateChange.SelectionChanged],
            window.PlatformWindow.TextInputStateChanges);

        // Blurring reports the loss, and the default configuration replaces the field's.
        window.Window.Blur();
        window.Refresh();
        Assert.Equal(TextInputStateChange.FocusLost, window.PlatformWindow.TextInputStateChanges[^1]);
        Assert.Equal(default, window.PlatformWindow.TextInputConfigurations[^1]);
    }

    [Fact]
    public void AFieldThatDoesNotAcceptTextIsNotAFocusedTextInput()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new Field { Accepts = false }));
        Field field = window.RootView.Read(cx.App);
        window.Window.Focus(field.Focus);
        window.Refresh();
        Assert.Empty(window.PlatformWindow.TextInputStateChanges);
        Assert.False(window.PlatformWindow.InputHandler!.QueryAcceptsFocusedTextInput());
    }

    [Fact]
    public void ThePlatformInputHandlerExposesTheFieldsDocumentAndFocus()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new Field()));
        Field field = window.RootView.Read(cx.App);
        window.Window.Focus(field.Focus);
        window.Refresh();
        IPlatformInputHandler handler = window.PlatformWindow.InputHandler!;
        Assert.Equal(field.Focus.Id, handler.FocusId);
        Assert.Equal(5, handler.TextLengthUtf16());
        Assert.Equal(new Range(1, 5), handler.TextInputEditableRange());
        Assert.True(handler.QueryAcceptsFocusedTextInput());
        handler.SetSelectedTextRange(new Range(1, 3));
        Assert.Equal(new Range(1, 3), field.SelectedByPlatform);
        Assert.Empty(handler.SelectionBoundsForRange(new Range(0, 1)));
        // Once focus moves away the handler stops accepting text even before the next frame registers another.
        window.Window.Blur();
        Assert.False(handler.QueryAcceptsFocusedTextInput());
    }

    private sealed class TightGestures : IPlatformGestures
    {
        public GestureTuning Tuning => GestureTuning.Default with { LongPressDuration = TimeSpan.FromMilliseconds(100) };
    }

    private sealed class LongPressRecorder : IRender<LongPressRecorder>
    {
        public int LongPresses;

        public IIntoElement Render(Window window, Context<LongPressRecorder> cx) =>
            Canvas((_, w, _) => w.OnMouseEvent<LongPressEvent>((e, phase, _, _) =>
            {
                if (phase == DispatchPhase.Bubble && e.Phase == TouchPhase.Started)
                {
                    LongPresses++;
                }
            })).SizeFull();
    }

    [Fact]
    public void ThePlatformsGestureTuningDrivesTheRecognizer()
    {
        var cx = new TestAppContext(0);
        cx.Platform.Gestures = new TightGestures();
        LongPressRecorder? view = null;
        var window = cx.OpenWindow((_, app) => app.New(() => view = new LongPressRecorder()));
        window.SimulateInput(new TouchEvent(new TouchId(1), TouchPhase.Started, new Point<Pixels>(10, 10)));
        cx.AdvanceClock(TimeSpan.FromMilliseconds(100));
        cx.RunUntilParked();
        Assert.Equal(1, view!.LongPresses);
    }
}
