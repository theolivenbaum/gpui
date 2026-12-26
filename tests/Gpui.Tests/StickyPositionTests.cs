namespace Gpui.Tests;

/// <summary>Port-only: CSS <c>position: sticky</c> (<see cref="Position.Sticky"/>).</summary>
public sealed class StickyPositionTests
{
    private static readonly Hsla Header = Rgb(0x123456);
    private static readonly Hsla Footer = Rgb(0x654321);
    private static readonly Hsla Row = Rgb(0x00ff00);

    private static Div ScrollList(Func<Div, Div> header, bool footer = false)
    {
        Div list = Div().WithId("list").Flex().FlexCol().H(Px(100)).W(Px(100)).OverflowYScroll();
        list.Child(header(Div().H(Px(20)).FlexShrink0().Bg(Header)));
        for (int i = 0; i < 10; i++)
        {
            list.Child(Div().H(Px(30)).FlexShrink0().Bg(Row));
        }
        if (footer)
        {
            list.Child(Div().H(Px(10)).FlexShrink0().Bg(Footer).Sticky().Bottom(Px(5)));
        }
        return list;
    }

    private static Quad[] Quads(TestWindowHandle<RenderFn> window) => window.Scene.Quads.AsSpan().ToArray();

    private static float YOf(TestWindowHandle<RenderFn> window, Hsla color) => Quads(window).Single(q => q.Background.SolidColor == color).Bounds.Origin.Y.Value;

    [Fact]
    public void StickyHeaderStaysAtTheTopOfTheScrollport()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() => ScrollList(h => h.Sticky().Top(Px(4))))));
        Assert.Equal(4f, YOf(window, Header)); // in flow at 0, but sticks at top 4 already

        window.SimulateScroll(new Point<Pixels>(10, 10), new Point<Pixels>(0, -50));
        Assert.Equal(4f, YOf(window, Header));
        // Painted after the rows that scroll under it, and hit first.
        Assert.Equal(Header, Quads(window)[^1].Background.SolidColor);
        // The first row (20..50) scrolled out and is culled; the second is at 50 - 50.
        Assert.Equal(0f, Quads(window).First(q => q.Background.SolidColor == Row).Bounds.Origin.Y.Value);
    }

    [Fact]
    public void WithoutStickyTheHeaderScrollsAway()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() => ScrollList(h => h.Top(Px(4))))));
        Assert.Equal(4f, YOf(window, Header)); // relative offset
        window.SimulateScroll(new Point<Pixels>(10, 10), new Point<Pixels>(0, -15));
        Assert.Equal(-11f, YOf(window, Header));
        Assert.Equal(Header, Quads(window)[0].Background.SolidColor);
    }

    [Fact]
    public void StickyBottomPinsToTheScrollportBottom()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() => ScrollList(h => h, footer: true))));
        Assert.Equal(85f, YOf(window, Footer)); // 100 - 5 - 10, though its flow position is 320
        window.SimulateScroll(new Point<Pixels>(10, 10), new Point<Pixels>(0, -1000));
        // Fully scrolled (230 = 330 - 100): flow position 320 - 230 = 90 > 85, still pinned.
        Assert.Equal(85f, YOf(window, Footer));
    }

    [Fact]
    public void StickyHeadersStayInsideTheirSection()
    {
        var cx = new TestAppContext(0);
        Div Section(Hsla header) => Div().Flex().FlexCol().FlexShrink0()
            .Child(Div().H(Px(20)).FlexShrink0().Bg(header).Sticky().Top(Px(0)))
            .Child(Div().H(Px(80)).FlexShrink0().Bg(Row));
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() =>
            Div().WithId("list").Flex().FlexCol().H(Px(100)).W(Px(100)).OverflowYScroll()
                .Child(Section(Header)).Child(Section(Footer)).Child(Div().H(Px(200)).FlexShrink0()))));

        window.SimulateScroll(new Point<Pixels>(10, 10), new Point<Pixels>(0, -50));
        Assert.Equal(0f, YOf(window, Header));
        Assert.Equal(50f, YOf(window, Footer));

        // The first section ends at 100 - 90 = 10: its header is pushed up with it (10 - 20 = -10).
        window.SimulateScroll(new Point<Pixels>(10, 10), new Point<Pixels>(0, -40));
        Assert.Equal(-10f, YOf(window, Header));
        Assert.Equal(10f, YOf(window, Footer));
    }

    [Fact]
    public void StickyHeaderReceivesClicksOverScrolledContent()
    {
        // Its hitbox goes after the rows', so an occluding header blocks the row scrolled under it.
        var cx = new TestAppContext(0);
        int headerClicks = 0, rowClicks = 0;
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(() =>
        {
            Div list = Div().WithId("list").Flex().FlexCol().H(Px(100)).W(Px(100)).OverflowYScroll();
            list.Child(Div().WithId("header").H(Px(20)).FlexShrink0().Bg(Header).Sticky().Top(Px(0)).Occlude().OnClick((_, _, _) => headerClicks++));
            for (int i = 0; i < 10; i++)
            {
                list.Child(Div().WithId(i).H(Px(30)).FlexShrink0().Bg(Row).OnClick((_, _, _) => rowClicks++));
            }
            return list;
        })));
        window.SimulateScroll(new Point<Pixels>(10, 10), new Point<Pixels>(0, -50));
        window.SimulateClick(new Point<Pixels>(10, 10));
        Assert.Equal((1, 0), (headerClicks, rowClicks));
    }
}
