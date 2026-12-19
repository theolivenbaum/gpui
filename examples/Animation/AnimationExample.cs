using System.Globalization;

namespace Gpui.Examples.Animation;

/// <summary>
/// A spring that clicks between three targets (redirecting its momentum when clicked mid-flight), a
/// damping slider, a spring-driven bar that morphs width and color, and a bouncing spinner.
/// </summary>
public sealed class AnimationExample : IRender<AnimationExample>
{
    private const float MinimumDamping = 2;
    private const float MaximumDamping = 32;
    private static readonly Pixels s_dampingSliderWidth = Px(224);

    public int SpringPhase { get; private set; }
    public float SpringDamping { get; private set; } = 14;
    private (Pixels Start, float Damping)? _dampingDrag;

    public IIntoElement Render(Window window, Context<AnimationExample> cx)
    {
        int phase = SpringPhase;
        Pixels springPosition = Px(98f * phase);
        var spring = new SpringConfig(170, SpringDamping, 1);
        (_, float dampingRatio) = spring.Canonical();
        float dampingFraction = (SpringDamping - MinimumDamping) / (MaximumDamping - MinimumDamping);

        Div slider = Div()
            .WithId("spring-damping")
            .Relative()
            .H(Px(20))
            .W(s_dampingSliderWidth)
            .CursorPointer()
            .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((view, e, w, _) =>
            {
                view._dampingDrag = (e.Position.X, view.SpringDamping);
                w.StopPropagation();
            }))
            .OnMouseMove(cx.Listener<MouseMoveEvent>((view, e, w, vcx) =>
            {
                if (view._dampingDrag is not { } drag)
                {
                    return;
                }
                float delta = (e.Position.X - drag.Start).Value / s_dampingSliderWidth.Value;
                view.SpringDamping = Math.Clamp(drag.Damping + (delta * (MaximumDamping - MinimumDamping)), MinimumDamping, MaximumDamping);
                w.StopPropagation();
                vcx.Notify();
            }))
            .OnMouseUp(MouseButton.Left, cx.Listener<MouseUpEvent>((view, _, w, _) =>
            {
                view._dampingDrag = null;
                w.StopPropagation();
            }))
            .OnMouseUpOut(MouseButton.Left, cx.Listener<MouseUpEvent>((view, _, w, _) =>
            {
                view._dampingDrag = null;
                w.StopPropagation();
            }))
            .Child(Div().Absolute().Top(Px(8)).H(Px(4)).WFull().RoundedFull().Bg(Rgba(0x00000030)))
            .Child(Div().Absolute().Top(Px(8)).H(Px(4)).W(Relative(dampingFraction)).RoundedFull().Bg(Rgba(0x3b82f6ff)))
            .Child(Div().Absolute().Top(Px(3)).Left(Relative(dampingFraction)).Ml(Px(-7)).Size(Px(14)).RoundedFull().Bg(Rgba(0x2563ebff)));

        Div springDemo = Div()
            .WithId("spring-demo")
            .Flex()
            .FlexCol()
            .Gap2()
            .P2()
            .W(Px(240))
            .RoundedMd()
            .Bg(Rgba(0x00000010))
            .CursorPointer()
            .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((view, _, _, vcx) =>
            {
                view.SpringPhase = (view.SpringPhase + 1) % 3;
                vcx.Notify();
            }))
            .Child($"Target phase {phase}: click rapidly to redirect momentum")
            .Child(Div()
                .WithId("spring-damping-controls")
                .Flex()
                .FlexCol()
                .Gap1()
                .TextSm()
                .OnClick((_, w, _) => w.StopPropagation())
                .Child(string.Create(CultureInfo.InvariantCulture, $"Drag damping: {SpringDamping:0.0} (ζ {dampingRatio:0.00})"))
                .Child(slider))
            .Child(Div().Relative().H(Px(32)).WFull().Child(
                Div()
                    .Absolute()
                    .Top1()
                    .Size(Px(24))
                    .RoundedFull()
                    .Bg(Rgba(0x3b82f6ff))
                    .CursorPointer()
                    .WithSpring("spring-position", SpringAnimation.New(spring).To(springPosition).WithEpsilon(0.25f), (div, left) => div.Left(left))))
            .Child(Div().H(Px(24)).RoundedSm().WithSpring(
                "spring-phase",
                SpringAnimation.New(spring).To(new AnimationPhase(phase)).WithEpsilon(0.001f),
                (div, p) =>
                {
                    (Pixels width, Rgba color) = p.Value <= 1
                        ? (p.InterpolateBetween(0, 1, Px(48), Px(224)), p.InterpolateBetweenClamped(0, 1, Rgba(0xf97316ff), Rgba(0x22c55eff)))
                        : (p.InterpolateBetween(1, 2, Px(224), Px(96)), p.InterpolateBetweenClamped(1, 2, Rgba(0x22c55eff), Rgba(0xa855f7ff)));
                    return div.W(width).Bg(color);
                }));

        return Div()
            .Flex()
            .FlexCol()
            .SizeFull()
            .Bg(White())
            .TextColor(Black())
            .JustifyAround()
            .Child(Div()
                .Flex()
                .FlexCol()
                .SizeFull()
                .JustifyAround()
                .Child(Div()
                    .WithId("content")
                    .Flex()
                    .FlexCol()
                    .H(Px(150))
                    .OverflowYScroll()
                    .WFull()
                    .Flex1()
                    .JustifyCenter()
                    .ItemsCenter()
                    .TextXl()
                    .Gap4()
                    .Child("Hello Animation")
                    .Child(springDemo)
                    .Child(Elements.Svg()
                        .Path("image/arrow_circle.svg")
                        .Size20()
                        .OverflowHidden()
                        .TextColor(Black())
                        .WithAnimation(
                            "image_circle",
                            new Gpui.Animation(TimeSpan.FromSeconds(2)).Repeat().WithEasing(Easing.Bounce(Easing.EaseInOut)),
                            (svg, delta) => svg.WithTransformation(Transformation.Rotation(Percentage(delta))))))
                .Child(Div()
                    .Flex()
                    .H(Px(64))
                    .WFull()
                    .P2()
                    .JustifyCenter()
                    .ItemsCenter()
                    .BorderT1()
                    .BorderColor(Black().Opacity(0.1f))
                    .Bg(Black().Opacity(0.05f))
                    .Child("Other Panel")));
    }

    public static Entity<AnimationExample> Build(Window window, App cx) => cx.New(() => new AnimationExample());

    public static void Init(App cx) => cx.SetAssetSource(new FileSystemAssetSource(Path.Combine(System.AppContext.BaseDirectory, "Assets")));

    public static void Launch(App cx)
    {
        Init(cx);
        _ = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 300, 300), Build);
    }
}
