namespace Gpui.Examples.Scrollable;

public sealed class ScrollableExample : IRender<ScrollableExample>
{
    public IIntoElement Render(Window window, Context<ScrollableExample> cx) =>
        Div()
            .SizeFull()
            .WithId("vertical")
            .P4()
            .OverflowScroll()
            .Bg(White())
            .Child("Example for test 2 way scroll in nested layout")
            .Child(
                Div()
                    .H(Px(5000))
                    .Border1()
                    .BorderColor(Blue())
                    .Bg(Blue().Opacity(0.05f))
                    .P4()
                    .Child(
                        Div()
                            .Mb5()
                            .WFull()
                            .WithId("horizontal")
                            .OverflowScroll()
                            .Child(
                                Div()
                                    .W(Px(2000))
                                    .H(Px(150))
                                    .Bg(Green().Opacity(0.1f))
                                    .Hover(s => s.Bg(Green().Opacity(0.2f)))
                                    .Border1()
                                    .BorderColor(Green())
                                    .P4()
                                    .Child("Scroll Horizontal")))
                    .Child("Scroll Vertical"));

    public static Entity<ScrollableExample> Build(Window window, App cx) => cx.New(() => new ScrollableExample());

    public static void Launch(App cx)
    {
        _ = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 500, 500), Build);
        cx.Activate(true);
    }
}
