namespace Gpui.Tests;

/// <summary>Port-only: <see cref="UniformListItemMeasure.ListWidth"/>, and Rust's <c>with_width_from_item</c>.</summary>
public sealed class UniformListMeasureTests
{
    // A row of three 40px cards that wraps onto two lines in a 100px list (one line at max-content width).
    private static Div Cards(int row)
    {
        Div div = Div().Flex().FlexWrap();
        for (int i = 0; i < 3; i++)
        {
            div.Child(Div().W(Px(40)).H(Px(20)).FlexShrink0().Bg(Rgb((uint)(0x100000 + (row * 16) + i))));
        }
        return div;
    }

    private static float RowTop(TestWindowHandle<RenderFn> window, int row) =>
        window.Scene.Quads.AsSpan().ToArray().Where(q => q.Background.SolidColor == Rgb((uint)(0x100000 + (row * 16)))).Single().Bounds.Origin.Y.Value;

    private static TestWindowHandle<RenderFn> Open(Func<UniformList, UniformList> configure, Func<int, Div>? item = null)
    {
        var cx = new TestAppContext(0);
        item ??= Cards;
        return cx.OpenWindow((_, app) => app.New(() => new RenderFn(() => Div().Size(Px(300)).Child(
            configure(UniformList("list", 10, (range, _, _) =>
                Enumerable.Range(range.Start.Value, range.End.Value - range.Start.Value).Select(i => (IIntoElement)item(i)))).W(Px(100)).H(Px(200))))));
    }

    [Fact]
    public void RowsAreMeasuredAtMaxContentWidthByDefault()
    {
        var window = Open(list => list);
        Assert.Equal(20f, RowTop(window, 1));
    }

    [Fact]
    public void ListWidthMeasuresRowsAsTheyWrap()
    {
        var window = Open(list => list.MeasureItemAt(UniformListItemMeasure.ListWidth));
        Assert.Equal(40f, RowTop(window, 1));
        Assert.Equal(80f, RowTop(window, 2));
    }

    [Fact]
    public void WidthFromItemMeasuresThatItem()
    {
        Div Item(int i) => Div().H(Px(i == 3 ? 30 : i == 9 ? 25 : 10)).Bg(Rgb((uint)(0x100000 + (i * 16))));
        Assert.Equal(10f, RowTop(Open(list => list, Item), 1));
        Assert.Equal(30f, RowTop(Open(list => list.WithWidthFromItem(3), Item), 1));
        Assert.Equal(175f, RowTop(Open(list => list.WithWidthFromItem(99), Item), 7)); // clamped to the last item
    }
}
