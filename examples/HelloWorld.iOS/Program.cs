// Port of crates/gpui_platform_ios/examples/ios.rs: the same entry point as desktop GPUI apps, on UIKit. Also exercises
// what the iOS backend adds: taps (synthesized clicks), touch scrolling with momentum, a text field with the soft
// keyboard, safe-area and keyboard insets, the back gesture, lifecycle and memory warnings, a tooltip on long press.
// "Port-only options" turns on what GPUI for .NET adds beyond Rust: two-finger pinch, coalesced and predicted touches,
// Chromium-like touch hover and keeping the focused field above the keyboard.
using Gpui.Platform;
using Gpui.Platform.iOS;

Application.Create().Run(cx =>
{
    StatusBar.SetStyle(StatusBarContentStyle.Light);
    _ = cx.OpenWindow(new WindowOptions(), (_, app) => app.New(() => new IosExample()));
    cx.Activate(true);
});

sealed class IosExample : IRender<IosExample>, IEntityInputHandler<IosExample>
{
    private readonly FocusHandle _focus = new();
    private readonly List<string> _log = [];
    private Subscription? _lifecycle;
    private Subscription? _memory;
    private int _taps;
    private string _text = "";
    private Range? _marked;
    private float _backProgress;
    private float _pinchScale = 1;
    private bool _portOnly;

    public IIntoElement Render(Window window, Context<IosExample> cx)
    {
        _lifecycle ??= cx.App.OnAppLifecycle((phase, app) => Log(app, $"lifecycle {phase}"));
        _memory ??= cx.App.OnMemoryWarning(app => Log(app, "memory warning"));
        WindowInsets insets = window.Insets;
        Edges<Pixels> safe = insets.Effective;
        return Div()
            .SizeFull()
            .Flex()
            .FlexCol()
            .Bg(Rgb(0x101622))
            .TextColor(Rgb(0xf5f7ff))
            // Content avoids the notch, home indicator and keyboard.
            .Pt(safe.Top).Pb(safe.Bottom).Pl(safe.Left).Pr(safe.Right)
            .OnBackGesture((e, _, _) =>
            {
                _backProgress = e.Phase is BackGesturePhase.Committed or BackGesturePhase.Cancelled ? 0 : e.Progress;
                Log(cx.App, $"back {e.Phase} {e.Progress:0.00}");
            })
            .Child(Div().P(Px(16)).Flex().FlexCol().ItemsCenter().Gap(Px(12))
                .Child(Div().TextXl().Child("GPUI on iOS"))
                .Child(Div()
                    .WithId("tap-counter")
                    .Px(Px(24)).Py(Px(12)).RoundedLg().Bg(Rgb(0x246bfd)).TextXl()
                    .OnClick((e, _, app) =>
                    {
                        _taps++;
                        Log(app, $"tap {e.ClickCount}");
                    })
                    // A long press shows the tooltip at once and claims the press (Rust's tooltip long-press handler).
                    .Tooltip((_, _) => Div().P(Px(8)).Rounded(Px(6)).Bg(Rgb(0x2a3550)).Child("Long press shows this"))
                    .Child($"Taps: {_taps}"))
                .Child(Div()
                    .WithId("port-only")
                    .Px(Px(16)).Py(Px(8)).RoundedLg().Bg(_portOnly ? Rgb(0x2e7d32) : Rgb(0x3a4a6b))
                    .OnClick((_, w, app) =>
                    {
                        _portOnly = !_portOnly;
                        w.TouchPinchEnabled = _portOnly;
                        w.TouchSampleReplay = _portOnly ? TouchSampleReplay.All : TouchSampleReplay.None;
                        w.TouchHover = _portOnly ? TouchHover.TappedElements : TouchHover.FollowsPointer;
                        w.KeepFocusedInputVisible = _portOnly;
                        Log(app, $"port-only options {(_portOnly ? "on" : "off")}");
                    })
                    .Child($"Port-only options: {(_portOnly ? "on" : "off")}"))
                .Child(Div()
                    .WithId("field")
                    .TrackFocus(_focus)
                    .W(Px(280)).H(Px(40)).Px(Px(8)).Rounded(Px(6)).Bg(Rgb(0x1d2638)).Border1().BorderColor(Rgb(0x3a4a6b))
                    .OnClick((_, w, _) =>
                    {
                        w.Focus(_focus);
                        w.RequestVirtualKeyboard();
                    })
                    .Child(_text.Length == 0 ? "Tap to type" : _text)
                    .Child(Canvas((bounds, w, _) => w.HandleInput(_focus, new ElementInputHandler<IosExample>(cx.Entity, bounds))).Absolute().SizeFull()))
                .Child(Div().Child($"Safe area {insets.SafeArea.Top.Value:0}/{insets.SafeArea.Bottom.Value:0}, keyboard {insets.Ime.Bottom.Value:0}"))
                .Child(Div().Child($"Back gesture {_backProgress:0.00}, pinch scale {_pinchScale:0.00}")))
            .Child(Div()
                .WithId("log")
                .OnPinch((e, _, app) =>
                {
                    _pinchScale *= 1 + e.Delta;
                    if (e.Phase != TouchPhase.Moved)
                    {
                        Log(app, $"pinch {e.Phase} {_pinchScale:0.00}");
                    }
                    app.Refresh();
                })
                .FlexGrow()
                .OverflowYScroll()
                .P(Px(16))
                .Flex()
                .FlexCol()
                .Gap(Px(4))
                // Tapped rows show hover: with the port-only TouchHover it stays on the tapped row as the log scrolls.
                .Children(Enumerable.Range(0, 60).Select(i => Div().WithId($"row{i}").H(Px(28)).Px(Px(4)).Hover(st => st.Background = Rgb(0x2a3550))
                    .OnClick((_, _, _) => { })
                    .Child(i < _log.Count ? _log[^(i + 1)] : $"row {i}"))));
    }

    private void Log(App app, string message)
    {
        _log.Add(message);
        app.Refresh();
    }

    public string? TextForRange(Range range, out Range? adjustedRange, Window window, Context<IosExample> cx)
    {
        (int start, int end) = (Math.Min(range.Start.Value, _text.Length), Math.Min(range.End.Value, _text.Length));
        adjustedRange = new Range(start, end);
        return _text[start..end];
    }

    public Utf16Selection? SelectedTextRange(bool ignoreDisabledInput, Window window, Context<IosExample> cx) => new(new Range(_text.Length, _text.Length), false);

    public Range? MarkedTextRange(Window window, Context<IosExample> cx) => _marked;

    public void UnmarkText(Window window, Context<IosExample> cx) => _marked = null;

    public void ReplaceTextInRange(Range? range, string text, Window window, Context<IosExample> cx)
    {
        Range r = range ?? _marked ?? new Range(_text.Length, _text.Length);
        _text = _text[..r.Start.Value] + text + _text[r.End.Value..];
        _marked = null;
        cx.Notify();
    }

    public void ReplaceAndMarkTextInRange(Range? range, string newText, Range? newSelectedRange, Window window, Context<IosExample> cx)
    {
        Range r = range ?? _marked ?? new Range(_text.Length, _text.Length);
        _text = _text[..r.Start.Value] + newText + _text[r.End.Value..];
        _marked = new Range(r.Start.Value, r.Start.Value + newText.Length);
        cx.Notify();
    }

    public Bounds<Pixels>? BoundsForRange(Range rangeUtf16, Bounds<Pixels> elementBounds, Window window, Context<IosExample> cx) =>
        new Bounds<Pixels>(elementBounds.Origin + new Point<Pixels>(8 + (rangeUtf16.Start.Value * 9), 10), new Size<Pixels>(9 * (rangeUtf16.End.Value - rangeUtf16.Start.Value), 20));

    public int? CharacterIndexForPoint(Point<Pixels> point, Window window, Context<IosExample> cx) => Math.Clamp((int)((point.X.Value - 8) / 9), 0, _text.Length);

    public int? TextLengthUtf16(Window window, Context<IosExample> cx) => _text.Length;

    public TextInputConfiguration TextInputConfiguration(Window window, Context<IosExample> cx) =>
        new(Autocorrect: true, Autocapitalize.Sentences, Suggestions: true, TextInputAction.Done);
}
