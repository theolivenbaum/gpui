namespace Gpui.Tests;

/// <summary>
/// Hover after a key press (GPUI's keyboard input modality): a key press suppresses hover until the pointer moves,
/// for paint and, since upstream 3b15555 (#948), for styles applied during layout such as the text color.
/// </summary>
public sealed class HoverAfterKeyPressTests
{
    private static readonly Hsla Black = Rgb(0x000000), White = Rgb(0xffffff);

    /// <summary>White text on black, swapped while hovered. The underline takes the text color.</summary>
    private sealed class Row(bool group) : IRender<Row>
    {
        public IIntoElement Render(Window window, Context<Row> cx)
        {
            static void Swap(StyleRefinement style) => style.Bg(White).TextColor(Black);
            Div row = Div().WithId("row").SizeFull().Bg(Black).TextColor(White).Underline().Child("Row");
            return Div().SizeFull().Group("list").Child(group ? row.GroupHover("list", Swap) : row.Hover(Swap));
        }
    }

    private sealed class View(Entity<Row> row, bool cached) : IRender<View>
    {
        public IIntoElement Render(Window window, Context<View> cx)
        {
            AnyView view = AnyView.From(row);
            var size = new StyleRefinement().W(Px(100)).H(Px(40));
            return Div().SizeFull().Child(cached ? view.Cached(size) : Div().W(Px(100)).H(Px(40)).Child(view.IntoElement()));
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void HoverTextAndBackgroundAgreeAfterKeyPress(bool group, bool cached)
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new View(app.New(() => new Row(group)), cached)));
        (Hsla Background, Hsla Text) Painted()
        {
            window.DrawIfDirty();
            Quad[] quads = window.Scene.Quads.AsSpan().ToArray();
            Underline[] underlines = window.Scene.Underlines.AsSpan().ToArray();
            Assert.Single(quads);
            Assert.Single(underlines);
            return (quads[0].Background.SolidColor, underlines[0].Color);
        }
        (Hsla, Hsla) normal = (Black, White), hovered = (White, Black);
        Point<Pixels> inside = new(Px(10), Px(10)), outside = new(Px(300), Px(300));

        window.SimulateMouseMove(outside);
        window.Refresh();
        Assert.Equal(normal, Painted());
        window.SimulateMouseMove(inside);
        Assert.Equal(hovered, Painted());

        // The pointer rests on the row while a key goes down.
        window.SimulateKeystrokes("a");
        Assert.Equal(normal, Painted());

        // The next pointer movement brings the hover back.
        window.SimulateMouseMove(inside + new Point<Pixels>(Px(1), Px(0)));
        Assert.Equal(hovered, Painted());
    }
}
