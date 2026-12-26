namespace Gpui.Examples.TextWrapper;

/// <summary>Wrapping, ellipsis, truncation, line clamping and nowrap on mixed-script text. (Named HelloWorld in Rust.)</summary>
public sealed class TextWrapperExample : IRender<TextWrapperExample>
{
    public const string Sample =
        "The longest word 你好世界这段是中文，こんにちはこの段落は日本語です in any of the major " +
        "English language dictionaries is pneumonoultramicroscopicsilicovolcanoconiosis, a word that " +
        "refers to a lung disease contracted from the inhalation of very fine silica particles, " +
        "a url https://github.com/zed-industries/zed/pull/35724?query=foo&bar=2, " +
        "specifically from a volcano; medically, it is the same as silicosis.";

    public IIntoElement Render(Window window, Context<TextWrapperExample> cx) =>
        Div()
            .WithId("page")
            .SizeFull()
            .Flex()
            .FlexCol()
            .P2()
            .Gap2()
            .Bg(White())
            .Child(
                Div()
                    .Flex()
                    .FlexRow()
                    .FlexShrink0()
                    .Gap2()
                    .Child(Div().Flex().Border1().BorderColor(Red()).TextEllipsis().Child("longer text in flex 1"))
                    .Child(Div().Flex().Border1().BorderColor(Red()).TextEllipsis().Child("short flex"))
                    .Child(Div().OverflowHidden().Border1().BorderColor(Red()).TextEllipsis().WFull().Child("A short text in normal div")))
            .Child(Div().FlexShrink0().TextXl().Truncate().Border1().BorderColor(Blue()).Child("ELLIPSIS: " + Sample))
            .Child(Div().FlexShrink0().TextXl().OverflowHidden().TextEllipsis().LineClamp(2).Border1().BorderColor(Blue()).Child("ELLIPSIS 2 lines: " + Sample))
            .Child(Div().FlexShrink0().TextXl().OverflowHidden().TextOverflow(Gpui.TextOverflow.Truncate("")).Border1().BorderColor(Green()).Child("TRUNCATE: " + Sample))
            .Child(Div().FlexShrink0().TextXl().OverflowHidden().TextOverflow(Gpui.TextOverflow.Truncate("")).LineClamp(3).Border1().BorderColor(Green()).Child("TRUNCATE 3 lines: " + Sample))
            .Child(Div().FlexShrink0().TextXl().WhitespaceNowrap().OverflowHidden().Border1().BorderColor(Black()).Child("NOWRAP: " + Sample))
            .Child(Div().TextXl().WFull().Child(Sample));

    public static Entity<TextWrapperExample> Build(Window window, App cx) => cx.New(() => new TextWrapperExample());

    public static void Launch(App cx)
    {
        _ = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 800, 600), Build);
        cx.Activate(true);
    }
}
