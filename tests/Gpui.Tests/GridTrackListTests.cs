namespace Gpui.Tests;

/// <summary>Port-only: CSS grid track lists, auto tracks, auto flow and justify-items/self on <see cref="Style"/>.</summary>
public sealed class GridTrackListTests
{
    private static (float X, float Y, float W, float H)[] Layout(Func<Div> build)
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RenderFn(build)));
        return [.. window.Scene.Quads.AsSpan().ToArray()
            .Select(q => (q.Bounds.Origin.X.Value, q.Bounds.Origin.Y.Value, q.Bounds.Size.Width.Value, q.Bounds.Size.Height.Value))];
    }

    private static Div Cell(int i) => Div().H(Px(20)).Bg(Hsla(i / 16f, 1, 0.5f, 1));

    private static Div Cells(Div grid, int count)
    {
        for (int i = 0; i < count; i++)
        {
            grid.Child(Cell(i));
        }
        return grid;
    }

    [Fact]
    public void FixedAndFractionalTracks()
    {
        var columns = GridTrackList.Of(Px(200), GridTrack.Fr(1), GridTrack.Fr(2));
        var quads = Layout(() => Cells(Div().Grid().W(Px(500)).GridTemplateColumns(columns), 3));
        Assert.Equal([(0f, 200f), (200f, 100f), (300f, 200f)], quads.Select(q => (q.X, q.W)));
    }

    [Fact]
    public void TemplateTakesPrecedenceOverGridCols()
    {
        var columns = GridTrackList.Of(Px(50), Px(60));
        var quads = Layout(() => Cells(Div().Grid().W(Px(500)).GridCols(4).GridTemplateColumns(columns), 2));
        Assert.Equal([50f, 60f], quads.Select(q => q.W));
    }

    [Fact]
    public void AutoFillRepeatsAsManyTracksAsFit()
    {
        // repeat(auto-fill, minmax(100px, 1fr)) in 350px with 10px gaps: three 110px columns.
        var columns = GridTrackList.Repeat(GridRepetition.AutoFill, GridTrack.MinMax(Px(100), GridTrackBreadth.Fr(1)));
        var quads = Layout(() => Cells(Div().Grid().W(Px(350)).Gap(Px(10)).GridTemplateColumns(columns), 4));
        Assert.Equal([(0f, 0f, 110f), (120f, 0f, 110f), (240f, 0f, 110f), (0f, 30f, 110f)], quads.Select(q => (q.X, q.Y, q.W)));
    }

    [Fact]
    public void AutoFitCollapsesEmptyTracks()
    {
        var columns = GridTrackList.Repeat(GridRepetition.AutoFit, GridTrack.MinMax(Px(100), GridTrackBreadth.Fr(1)));
        var quads = Layout(() => Cells(Div().Grid().W(Px(350)).Gap(Px(10)).GridTemplateColumns(columns), 2));
        Assert.Equal([(0f, 170f), (180f, 170f)], quads.Select(q => (q.X, q.W)));
    }

    [Fact]
    public void RepeatCountMixedWithSingleTracksAndRems()
    {
        // 2rem repeat(2, 10% 50px) at a 16px rem in 400px: 32, 40, 50, 40, 50.
        var columns = GridTrackList.Of(Rems(2), GridTrackEntry.Repeat(2, GridTrack.Percent(10), Px(50)));
        var quads = Layout(() => Cells(Div().Grid().W(Px(400)).GridTemplateColumns(columns), 5));
        Assert.Equal([(0f, 32f), (32f, 40f), (72f, 50f), (122f, 40f), (162f, 50f)], quads.Select(q => (q.X, q.W)));
    }

    [Fact]
    public void ContentSizedTracks()
    {
        // max-content fits the 70px child, fit-content(40px) clamps the 70px child's track to 40, auto takes the rest.
        var columns = GridTrackList.Of(GridTrack.MaxContent, GridTrack.FitContent(Px(40)), GridTrack.Auto);
        var quads = Layout(() => Div().Grid().W(Px(300)).GridTemplateColumns(columns)
            .Child(Div().W(Px(70)).H(Px(10)).Bg(Red()))
            .Child(Div().MinW(Px(0)).H(Px(10)).Bg(Green()).Child(Div().W(Px(70)).H(Px(10))))
            .Child(Div().H(Px(10)).Bg(Blue())));
        Assert.Equal([(0f, 70f), (70f, 40f), (110f, 190f)], quads.Select(q => (q.X, q.W)));
    }

    [Fact]
    public void AutoRowsAndColumnFlow()
    {
        // Two 30px explicit rows, column flow: items fill the first column top to bottom, then implicit columns
        // of 40px (grid-auto-columns), and a third row would be implicit 15px (grid-auto-rows).
        var quads = Layout(() => Cells(Div().Grid()
            .GridTemplateRows(GridTrackList.Of(Px(30), Px(30)))
            .GridAutoColumns(GridTrackList.Of(Px(40)))
            .GridAutoFlow(GridAutoFlow.Column), 3));
        Assert.Equal([(0f, 0f, 40f), (0f, 30f, 40f), (40f, 0f, 40f)], quads.Select(q => (q.X, q.Y, q.W)));

        var rows = Layout(() => Div().Grid().W(Px(100))
            .GridTemplateColumns(GridTrackList.Of(GridTrack.Fr(1)))
            .GridTemplateRows(GridTrackList.Of(Px(30)))
            .GridAutoRows(GridTrackList.Of(Px(15), Px(25)))
            .Children(Div().Bg(Red()), Div().Bg(Green()), Div().Bg(Blue())));
        Assert.Equal([(0f, 30f), (30f, 15f), (45f, 25f)], rows.Select(q => (q.Y, q.H)));
    }

    [Fact]
    public void DenseFlowFillsEarlierHoles()
    {
        var columns = GridTrackList.Repeat(3, GridTrack.Fr(1));
        Div Build(GridAutoFlow? flow)
        {
            Div grid = Div().Grid().W(Px(300)).GridTemplateColumns(columns);
            if (flow is { } f)
            {
                grid = grid.GridAutoFlow(f);
            }
            return grid.Children(Cell(0), Cell(1).ColSpan(3), Cell(2));
        }

        Assert.Equal([(0f, 0f), (0f, 20f), (0f, 40f)], Layout(() => Build(null)).Select(q => (q.X, q.Y)));
        Assert.Equal([(0f, 0f), (0f, 20f), (100f, 0f)], Layout(() => Build(GridAutoFlow.RowDense)).Select(q => (q.X, q.Y)));
    }

    [Fact]
    public void LinePlacementAndSpans()
    {
        var columns = GridTrackList.Repeat(4, Px(50));
        var quads = Layout(() => Div().Grid().GridTemplateColumns(columns)
            .Child(Cell(0).GridColumn(GridPlacement.Line(2), GridPlacement.Span(2)))
            .Child(Cell(1).GridColumn(GridPlacement.Line(-2), GridPlacement.Line(-1)).GridRow(GridPlacement.Line(2), GridPlacement.Auto)));
        Assert.Equal([(50f, 0f, 100f), (150f, 20f, 50f)], quads.Select(q => (q.X, q.Y, q.W)));
    }

    [Fact]
    public void JustifyItemsAndSelf()
    {
        var columns = GridTrackList.Of(Px(100), Px(100));
        var quads = Layout(() => Div().Grid().GridTemplateColumns(columns).JustifyItems(AlignItems.Center)
            .Child(Cell(0).W(Px(40)))
            .Child(Cell(1).W(Px(40)).JustifySelf(AlignItems.End)));
        Assert.Equal([(30f, 40f), (160f, 40f)], quads.Select(q => (q.X, q.W)));
    }

    [Fact]
    public void ListsCompareByValueAndMinimumsRejectFr()
    {
        Assert.Equal(GridTrackList.Of(Px(1), GridTrack.Fr(2)), GridTrackList.Of(Px(1), GridTrack.Fr(2)));
        Assert.NotEqual(GridTrackList.Of(Px(1)), GridTrackList.Of(Px(2)));
        Assert.Throws<ArgumentException>(() => GridTrack.MinMax(GridTrackBreadth.Fr(1), Px(1)));
        Assert.Equal("200px minmax(0px, 1fr) repeat(auto-fill, 10%)",
            GridTrackList.Of(Px(200), GridTrack.MinMax(Px(0), GridTrackBreadth.Fr(1)), GridTrackEntry.Repeat(GridRepetition.AutoFill, GridTrack.Percent(10))).ToString());
    }
}
