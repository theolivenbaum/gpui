namespace Gpui.Examples.GridLayout;

/// <summary>
/// The holy grail layout (https://en.wikipedia.org/wiki/Holy_grail_(web_design)). Resize the window: the
/// layout is chosen by <c>ContainerQuery</c> from the container's measured size, collapsing to a single
/// stacked column when it becomes too narrow for the three-column grid.
/// </summary>
public sealed class HolyGrailExample : IRender<HolyGrailExample>
{
    private static Div Block(Hsla color) =>
        Div().SizeFull().Bg(color).Border1().BorderDashed().RoundedMd().BorderColor(White()).ItemsCenter();

    public IIntoElement Render(Window window, Context<HolyGrailExample> cx) =>
        ContainerQuery((containerSize, _, _) =>
        {
            Div header = Block(White()).Child($"Header — {containerSize.Width}");
            Div tableOfContents = Block(Red()).Child("Table of contents");
            Div content = Block(Green()).Child("Content");
            Div ad = Block(Blue()).Child("AD :(").TextColor(White());
            Div footer = Block(Black()).TextColor(White()).Child("Footer");
            Div container = Div().Gap1().Bg(Rgb(0x505050)).ShadowLg().SizeFull();
            return containerSize.Width < Px(400)
                ? container
                    .Flex()
                    .FlexCol()
                    .Child(header.H12().FlexNone())
                    .Child(tableOfContents.H20().FlexNone())
                    .Child(content.Flex1())
                    .Child(ad.H20().FlexNone())
                    .Child(footer.H12().FlexNone())
                : container
                    .Grid()
                    .GridCols(5)
                    .GridRows(5)
                    .Child(header.RowSpan(1).ColSpanFull())
                    .Child(tableOfContents.ColSpan(1).H56())
                    .Child(content.ColSpan(3).RowSpan(3))
                    .Child(ad.ColSpan(1).RowSpan(3))
                    .Child(footer.RowSpan(1).ColSpanFull());
        });

    public static Entity<HolyGrailExample> Build(Window window, App cx) => cx.New(() => new HolyGrailExample());

    public static void Launch(App cx)
    {
        _ = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 500, 500), Build);
        cx.Activate(true);
    }
}
