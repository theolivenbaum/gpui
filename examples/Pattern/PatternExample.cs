namespace Gpui.Examples.Pattern;

public sealed class PatternExample : IRender<PatternExample>
{
    private static Div Slash(float width, float height, Hsla color, float stripe, float gap) =>
        Div().W(Px(width)).H(Px(height)).Bg(PatternSlash(color, stripe, gap));

    public IIntoElement Render(Window window, Context<PatternExample> cx) =>
        Div()
            .Flex()
            .FlexCol()
            .Gap3()
            .Bg(Rgb(0xffffff))
            .Size(Px(600))
            .JustifyCenter()
            .ItemsCenter()
            .ShadowLg()
            .TextXl()
            .TextColor(Rgb(0x000000))
            .Child("Pattern Example")
            .Child(
                Div()
                    .Flex()
                    .FlexCol()
                    .Border1()
                    .BorderColor(Blue())
                    .Child(Slash(54, 18, Red(), 18f / 4f, 18f / 4f))
                    .Child(Slash(54, 18, Red(), 18f / 4f, 18f / 4f))
                    .Child(Slash(54, 18, Red(), 18f / 4f, 18f / 4f))
                    .Child(Slash(54, 18, Red(), 18f / 4f, 18f / 2f)))
            .Child(
                Div()
                    .Flex()
                    .FlexCol()
                    .Border1()
                    .BorderColor(Blue())
                    .Bg(Green().Opacity(0.16f))
                    .Child("Elements the same height should align")
                    .Child(Slash(256, 56, Red(), 56f / 6f, 56f / 6f))
                    .Child(Slash(256, 56, Green(), 56f / 6f, 56f / 6f))
                    .Child(Slash(256, 56, Blue(), 56f / 6f, 56f / 6f))
                    .Child(Slash(256, 26, Yellow(), 56f / 6f, 56f / 6f)))
            .Child(Div().Border1().BorderColor(Blue()).W(Px(240)).H(Px(40)).Bg(Red()))
            .Child(
                Div()
                    .Border1()
                    .BorderColor(Blue())
                    .W(Px(240))
                    .H(Px(40))
                    .Bg(LinearGradient(45, LinearColorStop(Red(), 0), LinearColorStop(Blue(), 1))));

    public static Entity<PatternExample> Build(Window window, App cx) => cx.New(() => new PatternExample());

    public static void Launch(App cx)
    {
        _ = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 600, 600), Build);
        cx.Activate(true);
    }
}
