namespace Gpui.Examples.ActiveStateBug;

/// <summary>A button with hover and active styles: pressing it must show the active background until release.</summary>
public sealed class ActiveStateBugExample : IRender<ActiveStateBugExample>
{
    public static readonly Hsla Background = Hsla(215f / 360, 0.12f, 0.15f, 1);
    public static readonly Hsla Text = Hsla(221f / 360, 0.11f, 0.86f, 1);
    public static readonly Hsla HoverBackground = Hsla(225f / 360, 0.118f, 0.267f, 1);
    public static readonly Hsla ActiveBackground = Hsla(220f / 360, 0.118f, 0.20f, 1);

    public IIntoElement Render(Window window, Context<ActiveStateBugExample> cx) =>
        Div().Bg(Background).SizeFull().P1().Child(
            Div()
                .WithId("button")
                .Px2()
                .Py0p5()
                .RoundedMd()
                .TextSm()
                .TextColor(Text)
                .Hover(s => s.Bg(HoverBackground))
                .Active(s => s.Bg(ActiveBackground))
                .OnClick((_, _, _) => { })
                .Child("Click me"));

    public static Entity<ActiveStateBugExample> Build(Window window, App cx) => cx.New(() => new ActiveStateBugExample());

    public static void Launch(App cx)
    {
        _ = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 200, 60), Build);
        cx.Activate(true);
    }
}
