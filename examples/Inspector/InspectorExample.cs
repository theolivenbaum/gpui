using System.Globalization;

namespace Gpui.Examples.InspectorDemo;

/// <summary>Opens or closes the window's inspector (bound to ctrl-i).</summary>
public sealed record ToggleInspector : IAction;

/// <summary>
/// A small app to inspect (a header and a row of cards with buttons) plus the inspector UI: GPUI's
/// <c>set_inspector_renderer</c> and <c>register_inspector_element</c> with a panel that shows the picked element's
/// source location, bounds and children's size, edits its style (padding, width, background), and shows the
/// window's frame profiler.
/// </summary>
public sealed class InspectorExample : IRender<InspectorExample>
{
    private static readonly Hsla[] s_cardColors = [Rgb(0x2f6f9f), Rgb(0x6f2f9f), Rgb(0x2f9f6f)];

    private readonly FocusHandle _focus;
    private readonly int[] _clicks = new int[3];

    private InspectorExample(FocusHandle focus) => _focus = focus;

    /// <summary>How often each card's button was clicked (picking swallows clicks).</summary>
    public IReadOnlyList<int> Clicks => _clicks;

    public IIntoElement Render(Window window, Context<InspectorExample> cx) =>
        Div().WithId("app").TrackFocus(_focus).KeyContext("InspectorExample")
            .OnAction<ToggleInspector>((_, w, _) => w.ToggleInspector())
            .SizeFull().Flex().FlexCol().Gap2().P4().Bg(Rgb(0xf4f4f5)).TextColor(Rgb(0x18181b))
            .Child(Div().TextXl().Child("Inspector demo"))
            .Child(Div().TextSm().TextColor(Rgb(0x52525b)).Child("ctrl-i toggles the inspector; while picking, hover and click to select, scroll to pick a parent."))
            .Child(Div().Flex().Gap3().Children(Enumerable.Range(0, 3).Select(i => (IIntoElement)Card(i, cx))));

    private Div Card(int index, Context<InspectorExample> cx) =>
        Div().Flex().FlexCol().Gap2().P3().W(Px(150)).RoundedMd().Bg(s_cardColors[index]).TextColor(Rgb(0xffffff))
            .Child($"Card {index + 1}")
            .Child(Div().WithId(ElementId.Named("button", (ulong)index)).Px2().Py1().RoundedSm().Bg(Rgb(0xffffff)).TextColor(Rgb(0x18181b))
                .CursorPointer()
                .OnClick(cx.Listener<ClickEvent>((view, _, _, ccx) =>
                {
                    view._clicks[index]++;
                    ccx.Notify();
                }))
                .Child($"Clicked {_clicks[index]}×"));

    /// <summary>The inspector panel (GPUI's <c>InspectorRenderer</c>).</summary>
    public static IIntoElement RenderInspector(Inspector inspector, Window window, Context<Inspector> cx)
    {
        Div panel = Div().WithId("inspector-panel").SizeFull().Flex().FlexCol().Gap2().P3()
            .Bg(Rgb(0x18181b)).TextColor(Rgb(0xe4e4e7)).TextSm()
            .Child(Div().TextBase().Child("Inspector"))
            .Child(Div().WithId("pick").Px2().Py1().RoundedSm().Bg(inspector.IsPicking ? Rgb(0x2563eb) : Rgb(0x3f3f46)).CursorPointer()
                .OnClick((_, w, app) => cx.Entity.Update(app, (state, icx) =>
                {
                    state.StartPicking();
                    w.Refresh();
                }))
                .Child(inspector.IsPicking ? "Picking: click an element" : "Pick an element"));
        if (inspector.ActiveElementId is { } id)
        {
            panel = panel
                .Child(Div().TextColor(Rgb(0xa1a1aa)).Child(Path.GetFileName(id.Path.SourceLocation.File) + ":" + id.Path.SourceLocation.Line.ToString(CultureInfo.InvariantCulture)))
                .Child(Div().TextColor(Rgb(0xa1a1aa)).Child($"instance {id.InstanceId}"));
        }
        panel = panel.Children(inspector.RenderInspectorStates(window, cx));
        return panel.Child(RenderProfiler(window));
    }

    /// <summary>The selected div's state (GPUI's <c>register_inspector_element::&lt;DivInspectorState&gt;</c>).</summary>
    public static InspectorElementRenderer<DivInspectorState> DivStateRenderer(Window window, App cx) => (id, state, w, app) =>
        Div().Flex().FlexCol().Gap1()
            .Child($"bounds {Format(state.Bounds.Origin.X)},{Format(state.Bounds.Origin.Y)} {Format(state.Bounds.Size.Width)}×{Format(state.Bounds.Size.Height)}")
            .Child($"content {Format(state.ContentSize.Width)}×{Format(state.ContentSize.Height)}")
            .Child(Div().Flex().Gap1()
                .Child(Edit("padding +4", w, state, style => style.P(Px((style.PaddingTop is { } p ? PaddingPixels(p) : 0) + 4))))
                .Child(Edit("width 200", w, state, style => style.W(Px(200))))
                .Child(Edit("highlight", w, state, style => style.Bg(Rgb(0xf59e0b)))));

    private static float PaddingPixels(DefiniteLength length) => length.ToPixels(new Pixels(0), new Pixels(16)).Value;

    private static Div Edit(string label, Window window, DivInspectorState state, Action<StyleRefinement> edit) =>
        Div().WithId(label).Px1().RoundedSm().Bg(Rgb(0x3f3f46)).CursorPointer()
            .OnClick((_, w, _) =>
            {
                edit(state.BaseStyle);
                // Inspector edits apply when the element renders again.
                w.Refresh();
            })
            .Child(label);

    private static IIntoElement RenderProfiler(Window window)
    {
        FrameTiming? frame = window.Profiler.PendingFrame;
        FrameDurationSnapshot snapshot = window.Profiler.FrameDurationSnapshot();
        Div profiler = Div().Flex().FlexCol().Gap1().Pt2()
            .Child(Div().TextBase().Child("Frames"))
            .Child($"drawn {snapshot.DrawDuration.Len}");
        if (frame is { } last)
        {
            profiler = profiler
                .Child($"last draw {Ms(last.DrawDuration)} ms")
                .Child($"layout {Ms(last.Phases.RequestLayout)} · prepaint {Ms(last.Phases.Prepaint)} · paint {Ms(last.Phases.Paint)} ms");
        }
        ulong[] buckets = Profiler.HistogramBucketCounts(snapshot.DrawDuration, BucketBoundsNanos());
        return profiler.Child("draw ≤1/2/4/8/16/33 ms: " + string.Join(" ", buckets.Take(6)));
    }

    private static ulong[] BucketBoundsNanos()
    {
        ReadOnlySpan<ulong> bounds = Profiler.FrameDurationBucketsMs;
        var nanos = new ulong[bounds.Length];
        for (int i = 0; i < bounds.Length; i++)
        {
            nanos[i] = bounds[i] * 1_000_000;
        }
        return nanos;
    }

    private static string Ms(TimeSpan duration) => duration.TotalMilliseconds.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Format(Pixels value) => value.Value.ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>Installs the inspector UI and the ctrl-i binding.</summary>
    public static void Init(App cx)
    {
        cx.SetInspectorRenderer(RenderInspector);
        cx.RegisterInspectorElement<DivInspectorState>(DivStateRenderer);
        cx.BindKeys(KeyBinding.Create("ctrl-i", new ToggleInspector(), "InspectorExample"));
    }

    public static Entity<InspectorExample> Build(Window window, App cx)
    {
        var focus = new FocusHandle();
        window.Focus(focus);
        return cx.New(() => new InspectorExample(focus));
    }

    public static void Launch(App cx)
    {
        Init(cx);
        _ = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 1000, 420), (window, app) =>
        {
            Entity<InspectorExample> view = Build(window, app);
            // Opened at startup, so a screenshot shows it.
            window.ToggleInspector();
            return view;
        });
    }
}
