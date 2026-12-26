namespace Gpui.Examples.TextLayout;

/// <summary>Text alignment, underline, strikethrough, nowrap clipping and highlighted runs. (Named HelloWorld in Rust.)</summary>
public sealed class TextLayoutExample : IRender<TextLayoutExample>
{
    public IIntoElement Render(Window window, Context<TextLayoutExample> cx) =>
        Div()
            .Bg(White())
            .Flex()
            .FlexCol()
            .Gap2()
            .P4()
            .SizeFull()
            .Child(Div().Child("Text left"))
            .Child(Div().TextCenter().Child("Text center"))
            .Child(Div().TextRight().Child("Text right"))
            .Child(Div().TextDecoration1().Child("Text left (underline)"))
            .Child(Div().TextCenter().TextDecoration1().Child("Text center (underline)"))
            .Child(Div().TextRight().TextDecoration1().Child("Text right (underline)"))
            .Child(Div().LineThrough().Child("Text left (line_through)"))
            .Child(Div().TextCenter().LineThrough().Child("Text center (line_through)"))
            .Child(Div().TextRight().LineThrough().Child("Text right (line_through)"))
            .Child(
                Div()
                    .Flex()
                    .Gap2()
                    .JustifyBetween()
                    .Child(
                        Div()
                            .W(Px(400))
                            .Border1()
                            .BorderColor(Blue())
                            .P1()
                            .WhitespaceNowrap()
                            .OverflowHidden()
                            .TextCenter()
                            .Child("A long non-wrapping text align center"))
                    .Child(
                        Div()
                            .W32()
                            .Border1()
                            .BorderColor(Blue())
                            .P1()
                            .WhitespaceNowrap()
                            .OverflowHidden()
                            .TextRight()
                            .Child("100%")))
            .Child(Div().Flex().Gap2().JustifyBetween().Child(
                StyledText("ABCD").WithHighlights(
                [
                    (new Range(0, 1), new HighlightStyle(FontWeight: FontWeight.ExtraBold)),
                    (new Range(2, 3), new HighlightStyle(FontStyle: FontStyle.Italic)),
                ])));

    public static Entity<TextLayoutExample> Build(Window window, App cx) => cx.New(() => new TextLayoutExample());

    public static void Launch(App cx)
    {
        _ = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 800, 600), Build);
        cx.Activate(true);
    }
}
