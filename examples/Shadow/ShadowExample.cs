namespace Gpui.Examples.Shadow;

/// <summary>A gallery of drop and inset shadows on circles, squares and rounded squares. (Named Shadow in Rust.)</summary>
public sealed class ShadowExample : IRender<ShadowExample>
{
    private static Div Base() => Div().Size16().Bg(Rgb(0xffffff)).RoundedFull().Border1().BorderColor(Hsla(0, 0, 0, 0.1f));

    private static Div Square() => Div().Size16().Bg(Rgb(0xffffff)).Border1().BorderColor(Hsla(0, 0, 0, 0.1f));

    private static Div Rounded(float radius) => Div().Size16().Bg(Rgb(0xffffff)).Rounded(Px(radius)).Border1().BorderColor(Hsla(0, 0, 0, 0.1f));

    private static Div RoundedSmall() => Rounded(4);

    private static Div RoundedMedium() => Rounded(8);

    private static Div RoundedLarge() => Rounded(12);

    /// <summary><c>BoxShadow::new(x, y, color).blur_radius(blur).spread_radius(spread)</c>, optionally <c>.inset()</c>.</summary>
    private static BoxShadow S(float x, float y, Hsla color, float blur = 0, float spread = 0, bool inset = false) =>
        new(color, new Point<Pixels>(Px(x), Px(y)), Px(blur), Px(spread), inset);

    private static IIntoElement Example(string label, IIntoElement example) =>
        Div()
            .Flex()
            .FlexCol()
            .JustifyCenter()
            .ItemsCenter()
            .W(Relative(1f / 6f))
            .BorderR1()
            .BorderColor(Hsla(0, 0, 0, 1))
            .Child(Div().Flex().ItemsCenter().JustifyCenter().Flex1().Py12().Child(example))
            .Child(Div().WFull().BorderT1().BorderColor(Hsla(0, 0, 0, 1)).P1().Flex().ItemsCenter().Child(label));

    private static Div Row(params IIntoElement[] examples) =>
        Div().BorderB1().BorderColor(Hsla(0, 0, 0, 1)).Flex().Children(examples);

    private static BoxShadow[] Multiple() =>
    [
        S(0, -12, Hsla(0f / 360f, 1, 0.5f, 0.3f), 8, 2),
        S(12, 0, Hsla(60f / 360f, 1, 0.5f, 0.3f), 8, 2),
        S(0, 12, Hsla(120f / 360f, 1, 0.5f, 0.3f), 8, 2),
        S(-12, 0, Hsla(240f / 360f, 1, 0.5f, 0.3f), 8, 2),
    ];

    public IIntoElement Render(Window window, Context<ShadowExample> cx)
    {
        Hsla tinted = Hsla(0, 0.5f, 0.5f, 0.3f);
        Hsla black30 = Hsla(0, 0, 0, 0.3f);
        return Div()
            .WithId("shadow-example")
            .OverflowYScroll()
            .Bg(Rgb(0xffffff))
            .SizeFull()
            .TextXs()
            .Child(Div().Flex().FlexCol().WFull().Children(
                Row(
                    Example("Square", Square().Shadow(S(0, 8, tinted, 8))),
                    Example("Rounded 4", RoundedSmall().Shadow(S(0, 8, tinted, 8))),
                    Example("Rounded 8", RoundedMedium().Shadow(S(0, 8, tinted, 8))),
                    Example("Rounded 16", RoundedLarge().Shadow(S(0, 8, tinted, 8))),
                    Example("Circle", Base().Shadow(S(0, 8, tinted, 8)))),
                Row(
                    Example("None", Base()),
                    // 2Xsmall shadow
                    Example("2X Small", Base().Shadow2xs()),
                    // Xsmall shadow
                    Example("Extra Small", Base().ShadowXs()),
                    // Small shadow
                    Example("Small", Base().ShadowSm()),
                    // Medium shadow
                    Example("Medium", Base().ShadowMd()),
                    // Large shadow
                    Example("Large", Base().ShadowLg()),
                    Example("Extra Large", Base().ShadowXl()),
                    Example("2X Large", Base().Shadow2xl())).WFull(),
                // Horizontal list of increasing blur radii
                Row(
                    Example("Blur 0", Base().Shadow(S(0, 8, black30))),
                    Example("Blur 2", Base().Shadow(S(0, 8, black30, 2))),
                    Example("Blur 4", Base().Shadow(S(0, 8, black30, 4))),
                    Example("Blur 8", Base().Shadow(S(0, 8, black30, 8))),
                    Example("Blur 16", Base().Shadow(S(0, 8, black30, 16)))),
                // Horizontal list of increasing spread radii
                Row(
                    Example("Spread 0", Base().Shadow(S(0, 8, black30, 8))),
                    Example("Spread 2", Base().Shadow(S(0, 8, black30, 8, 2))),
                    Example("Spread 4", Base().Shadow(S(0, 8, black30, 8, 4))),
                    Example("Spread 8", Base().Shadow(S(0, 8, black30, 8, 8))),
                    Example("Spread 16", Base().Shadow(S(0, 8, black30, 8, 16)))),
                // Square spread examples
                Row(
                    Example("Square Spread 0", Square().Shadow(S(0, 8, black30, 8))),
                    Example("Square Spread 8", Square().Shadow(S(0, 8, black30, 8, 8))),
                    Example("Square Spread 16", Square().Shadow(S(0, 8, black30, 8, 16)))),
                // Rounded large spread examples
                Row(
                    Example("Rounded Large Spread 0", RoundedLarge().Shadow(S(0, 8, black30, 8))),
                    Example("Rounded Large Spread 8", RoundedLarge().Shadow(S(0, 8, black30, 8, 8))),
                    Example("Rounded Large Spread 16", RoundedLarge().Shadow(S(0, 8, black30, 8, 16)))),
                // Directional shadows
                Row(
                    Example("Left", Base().Shadow(S(-8, 0, tinted, 8))),
                    Example("Right", Base().Shadow(S(8, 0, tinted, 8))),
                    Example("Top", Base().Shadow(S(0, -8, tinted, 8))),
                    Example("Bottom", Base().Shadow(S(0, 8, tinted, 8)))),
                // Square directional shadows
                Row(
                    Example("Square Left", Square().Shadow(S(-8, 0, tinted, 8))),
                    Example("Square Right", Square().Shadow(S(8, 0, tinted, 8))),
                    Example("Square Top", Square().Shadow(S(0, -8, tinted, 8))),
                    Example("Square Bottom", Square().Shadow(S(0, 8, tinted, 8)))),
                // Rounded large directional shadows
                Row(
                    Example("Rounded Large Left", RoundedLarge().Shadow(S(-8, 0, tinted, 8))),
                    Example("Rounded Large Right", RoundedLarge().Shadow(S(8, 0, tinted, 8))),
                    Example("Rounded Large Top", RoundedLarge().Shadow(S(0, -8, tinted, 8))),
                    Example("Rounded Large Bottom", RoundedLarge().Shadow(S(0, 8, tinted, 8)))),
                // Multiple shadows for different shapes
                Row(
                    Example("Circle Multiple", Base().Shadow(Multiple())),
                    Example("Square Multiple", Square().Shadow(Multiple())),
                    Example("Rounded Large Multiple", RoundedLarge().Shadow(Multiple()))),
                // Inset shadows (CSS `box-shadow: inset ...`).
                Row(
                    Example("Inset basic", Base().Shadow(S(0, 0, Hsla(0, 0, 0, 0.5f), 12, inset: true))),
                    Example("Inset offset", Base().Shadow(S(6, 6, Hsla(0, 0, 0, 0.5f), 8, inset: true))),
                    Example("Inset spread", Base().Shadow(S(0, 0, Hsla(0, 0, 0, 0.5f), 4, 8, inset: true))),
                    Example("Inset rounded", RoundedLarge().Shadow(S(0, 4, Hsla(0, 0, 0, 0.5f), 10, 2, inset: true))),
                    Example("Inset sharp", Square().Shadow(S(0, 0, Hsla(0, 0, 0, 0.6f), spread: 6, inset: true)))).WFull(),
                // Combined: drop + inset shadows on the same element.
                Row(
                    Example("Drop + Inset", RoundedMedium().Shadow(
                        S(0, 8, Hsla(0, 0, 0, 0.25f), 12),
                        S(0, 2, Hsla(0, 0, 0, 0.4f), 4, inset: true)))).WFull()));
    }

    public static Entity<ShadowExample> Build(Window window, App cx) => cx.New(() => new ShadowExample());

    public static void Launch(App cx)
    {
        _ = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 1000, 800), Build);
        cx.Activate(true);
    }
}
