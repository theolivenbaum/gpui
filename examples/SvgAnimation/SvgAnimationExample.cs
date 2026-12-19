using System.Globalization;

namespace Gpui.Examples.SvgAnimation;

/// <summary>How the example animates its SVGs.</summary>
public enum SvgAnimationMode
{
    /// <summary><see cref="SvgElement.WithTimedTransformation"/>: the transformation follows the shared animation clock.</summary>
    RetainedScene,

    /// <summary><c>WithAnimation</c> with <see cref="Animation.RepeatSynced"/>, rebuilding each SVG every frame.</summary>
    Rerender,
}

/// <summary>
/// Compares SVGs animated with timed transformations against the same SVGs animated with
/// <c>WithAnimation</c>: 100 spinners and 100 pulsing rings. The header counts renders of the view.
/// Rust's retained scene keeps that count still in timed mode; this port redraws the window each frame.
/// </summary>
public sealed class SvgAnimationExample(SvgAnimationMode mode, float? maxFps) : IRender<SvgAnimationExample>
{
    private static readonly byte[] s_ring = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"16\" height=\"16\" viewBox=\"0 0 16 16\"><circle cx=\"8\" cy=\"8\" r=\"5\" fill=\"none\" stroke=\"black\" stroke-width=\"1.5\"/></svg>"u8.ToArray();

    public const int SpinnerCount = 100;
    public const int PulseCount = 100;
    private static readonly TimeSpan s_spinPeriod = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan s_pulsePeriod = TimeSpan.FromMilliseconds(1750);

    public SvgAnimationMode Mode { get; private set; } = mode;

    public ulong RenderCount { get; private set; }

    private TimedTransformation Timed(TimedTransformation transformation) =>
        maxFps is { } fps ? transformation.WithMaxFps(fps) : transformation;

    private Div Pulse(int index)
    {
        SvgElement ring = Elements.Svg().Size4().Data(s_ring).TextColor(Rgb(0x16a34a));
        IIntoElement animated = Mode switch
        {
            SvgAnimationMode.RetainedScene => ring.WithTimedTransformation(Timed(
                new TimedTransformation(s_pulsePeriod)
                    .WithFrom(Transformation.Opacity(0.6f))
                    .WithTo(Transformation.Scale(1.5f, 1.5f).WithAlpha(0))
                    .WithScaleEasing(TransformationEasing.EaseOutQuint))),
            SvgAnimationMode.Rerender => ring.WithAnimation(
                $"pulse-{index}",
                new Animation(s_pulsePeriod).RepeatSynced(),
                (svg, delta) =>
                {
                    float scale = 1 + (0.5f * Easing.EaseOutQuint()(delta));
                    return svg.WithTransformation(Transformation.Scale(scale, scale).WithAlpha(0.6f * (1 - delta)));
                }),
        };
        return Div()
            .Size6()
            .Flex()
            .ItemsCenter()
            .JustifyCenter()
            .Child(Div().Absolute().Size1p5().RoundedFull().Bg(Rgb(0x16a34a)))
            .Child(animated);
    }

    private IIntoElement Spinner(int index)
    {
        SvgElement spinner = Elements.Svg().Size6().Path("image/arrow_circle.svg").TextColor(Rgb(0x3b82f6));
        return Mode switch
        {
            SvgAnimationMode.RetainedScene => spinner.WithTimedTransformation(Timed(TimedTransformation.Rotation(s_spinPeriod, Transformation.Identity))),
            SvgAnimationMode.Rerender => spinner.WithAnimation(
                $"spinner-{index}",
                new Animation(s_spinPeriod).RepeatSynced(),
                (svg, delta) => svg.WithTransformation(Transformation.Rotation(Percentage(delta)))),
        };
    }

    public IIntoElement Render(Window window, Context<SvgAnimationExample> cx)
    {
        RenderCount++;
        string modeLabel = Mode switch
        {
            SvgAnimationMode.RetainedScene => "retained scene (with_timed_transformation)",
            SvgAnimationMode.Rerender => "re-render (with_animation)",
        };
        return Div()
            .Flex()
            .FlexCol()
            .SizeFull()
            .Bg(White())
            .TextColor(Black())
            .P4()
            .Gap3()
            .Child(Div()
                .Flex()
                .FlexRow()
                .ItemsCenter()
                .Gap4()
                .Child(Div()
                    .WithId("toggle-mode")
                    .Px3()
                    .Py1()
                    .RoundedMd()
                    .Bg(Rgb(0xe5e7eb))
                    .CursorPointer()
                    .Child($"Mode: {modeLabel}")
                    .OnClick(cx.Listener<ClickEvent>((view, _, _, vcx) =>
                    {
                        view.Mode = view.Mode switch
                        {
                            SvgAnimationMode.RetainedScene => SvgAnimationMode.Rerender,
                            SvgAnimationMode.Rerender => SvgAnimationMode.RetainedScene,
                        };
                        vcx.Notify();
                    })))
                .Child(string.Create(CultureInfo.InvariantCulture, $"Renders: {RenderCount}")))
            .Child(Div().Flex().FlexRow().FlexWrap().Gap2().Children(Enumerable.Range(0, SpinnerCount).Select(Spinner)))
            .Child(Div().Flex().FlexRow().FlexWrap().Gap2().Children(Enumerable.Range(0, PulseCount).Select(Pulse)));
    }

    public static Entity<SvgAnimationExample> Build(Window window, App cx) => Build(window, cx, SvgAnimationMode.RetainedScene, null);

    public static Entity<SvgAnimationExample> Build(Window window, App cx, SvgAnimationMode mode, float? maxFps) =>
        cx.New(() => new SvgAnimationExample(mode, maxFps));

    public static void Init(App cx) => cx.SetAssetSource(new FileSystemAssetSource(Path.Combine(System.AppContext.BaseDirectory, "Assets")));

    /// <summary>Opens the window; <c>--rerender</c> starts in re-render mode, <c>--max-fps N</c> caps timed transformations.</summary>
    public static void Launch(App cx, string[] args)
    {
        Init(cx);
        SvgAnimationMode mode = args.Contains("--rerender") ? SvgAnimationMode.Rerender : SvgAnimationMode.RetainedScene;
        float? maxFps = float.TryParse(args.SkipWhile(a => a != "--max-fps").Skip(1).FirstOrDefault(), CultureInfo.InvariantCulture, out float fps) ? fps : null;
        _ = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 720, 480), (w, app) => Build(w, app, mode, maxFps));
    }
}
