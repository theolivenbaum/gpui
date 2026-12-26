using System.Globalization;

namespace Gpui.Examples.Opacity;

/// <summary>A panel whose opacity animates from 0 to 1 on click. (Named HelloWorld in Rust.)</summary>
public sealed class OpacityExample : IRender<OpacityExample>
{
    private static readonly string[] s_emoji = ["🎊", "✈️", "🎉", "🎈", "🎁", "🎂"];

    public float Opacity { get; private set; } = 0.5f;
    public bool Animating { get; private set; }

    private void StartAnimation(Context<OpacityExample> cx)
    {
        Opacity = 0;
        Animating = true;
        cx.Notify();
    }

    public IIntoElement Render(Window window, Context<OpacityExample> cx)
    {
        if (Animating)
        {
            Opacity += 0.005f;
            if (Opacity >= 1)
            {
                Animating = false;
                Opacity = 1;
            }
            else
            {
                window.RequestAnimationFrame();
            }
        }

        return Div()
            .Flex()
            .FlexRow()
            .SizeFull()
            .Bg(Rgb(0xe0e0e0))
            .TextXl()
            .Child(
                Div()
                    .Flex()
                    .SizeFull()
                    .JustifyCenter()
                    .ItemsCenter()
                    .Border1()
                    .TextColor(Blue())
                    .Child(Div().Child("This is background text.")))
            .Child(
                Div()
                    .WithId("panel")
                    .OnClick(cx.Listener<ClickEvent>((v, _, _, c) => v.StartAnimation(c)))
                    .Absolute()
                    .Top8()
                    .Left8()
                    .Right8()
                    .Bottom8()
                    .Opacity(Opacity)
                    .Flex()
                    .JustifyCenter()
                    .ItemsCenter()
                    .Bg(White())
                    .Border3()
                    .BorderColor(Red())
                    .TextColor(Yellow())
                    .Child(
                        Div()
                            .Flex()
                            .FlexCol()
                            .Gap2()
                            .JustifyCenter()
                            .ItemsCenter()
                            .Size(Px(300))
                            .Bg(Blue())
                            .Border3()
                            .BorderColor(Black())
                            .Shadow(new BoxShadow(Hsla(0, 0, 0, 0.5f), new Point<Pixels>(Px(10), Px(10)), Px(1), Px(5)))
                            .Child(Img("image/app-icon.png").Size8())
                            .Child("Opacity Panel (Click to test)")
                            .Child(
                                Div()
                                    .WithId("deep-level-text")
                                    .Flex()
                                    .JustifyCenter()
                                    .ItemsCenter()
                                    .P4()
                                    .Bg(Black())
                                    .TextColor(White())
                                    .TextDecoration2()
                                    .TextDecorationWavy()
                                    .TextDecorationColor(Red())
                                    .Child(string.Create(CultureInfo.InvariantCulture, $"opacity: {Opacity:F1}")))
                            .Child(Elements.Svg().Path("image/arrow_circle.svg").TextColor(Black()).Text2xl().Size8())
                            .Child(
                                Div()
                                    .Flex()
                                    .Children(s_emoji.Select(emoji =>
                                        (IIntoElement)Div().Child(emoji).Hover(s => s.Opacity(0.5f)))))
                            .Child(Img("image/black-cat-typing.gif").Size12())));
    }

    public static Entity<OpacityExample> Build(Window window, App cx) => cx.New(() => new OpacityExample());

    /// <summary>Serves the example's images from the output directory (Rust's <c>Assets { base }</c>).</summary>
    public static void Init(App cx) => cx.SetAssetSource(new FileSystemAssetSource(Path.Combine(AppContext.BaseDirectory, "Assets")));

    public static void Launch(App cx)
    {
        Init(cx);
        _ = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 500, 500), Build);
        cx.Activate(true);
    }
}
