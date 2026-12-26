namespace Gpui.VisualTests;

/// <summary>Labelled grids of cells, the layout most scenes share (port of <c>cells.rs</c>).</summary>
public static class Cells
{
    /// <summary>The side of the checkerboard's squares.</summary>
    private const float Checker = 8;

    /// <summary>How long the tick marks at a cell's corners are.</summary>
    private const float Tick = 6;

    /// <summary>The width of the column of row labels.</summary>
    private const float RowLabelWidth = 120;

    /// <summary>The root of a scene: its title above its content.</summary>
    public static Div SceneRoot(Palette palette, string title) =>
        Div().Flex().FlexCol().Gap3().P4().SizeFull().Child(
            Div().TextSize(Px(12)).FontWeight(FontWeight.Semibold).TextColor(palette.MutedText).Child(title));

    /// <summary>A small label, such as a grid's row and column headers.</summary>
    public static Div Label(Palette palette, string text) =>
        Div().TextSize(Px(10)).LineHeight(Px(14)).TextColor(palette.MutedText).Child(text);

    /// <summary>A row of a table: <paramref name="rowLabel"/> in the label column, then <paramref name="content"/>.</summary>
    public static Div LabeledRow(Palette palette, string rowLabel, IIntoElement content) =>
        Div().Flex().Gap2().ItemsCenter()
            .Child(Div().W(Px(RowLabelWidth)).FlexNone().Child(Label(palette, rowLabel)))
            .Child(content);

    /// <summary>A header row for <see cref="LabeledRow"/>s whose content is columns <paramref name="width"/> wide, 16 px apart.</summary>
    public static Div HeaderRow(Palette palette, IEnumerable<string> columns, float width) =>
        LabeledRow(palette, "", Div().Flex().Gap4().Children(columns.Select(column => (IIntoElement)Div().W(Px(width)).FlexNone().Child(Label(palette, column)))));

    /// <summary>A canvas filling its parent that paints with <paramref name="paint"/>.</summary>
    public static Canvas Painted(Action<Bounds<Pixels>, Window, App> paint) => Canvas(paint).SizeFull();

    /// <summary>A grid whose rows and columns are labelled with the input each varies.</summary>
    public static Div Grid(Palette palette, Size<Pixels> cellSize, IEnumerable<string> columns, IEnumerable<(string Label, IEnumerable<IIntoElement> Cells)> rows)
    {
        Div header = Div().Flex().Gap2()
            .Child(Div().W(Px(RowLabelWidth)).FlexNone())
            .Children(columns.Select(column => (IIntoElement)Div().W(cellSize.Width).FlexNone().Flex().JustifyCenter().Child(Label(palette, column))));
        return Div().Flex().FlexCol().Gap2().Child(header).Children(rows.Select(row => (IIntoElement)Div().Flex().Gap2().ItemsCenter()
            .Child(Div().W(Px(RowLabelWidth)).FlexNone().Child(Label(palette, row.Label)))
            .Children(row.Cells.Select(content => (IIntoElement)Cell(palette, cellSize, content)))));
    }

    /// <summary>A cell: <paramref name="content"/> centered on a checkerboard, with tick marks at its corners.</summary>
    public static Div Cell(Palette palette, Size<Pixels> cellSize, IIntoElement content) =>
        Div().Relative().FlexNone().W(cellSize.Width).H(cellSize.Height)
            .Child(Div().Absolute().Inset0().Child(Painted((bounds, window, _) => PaintCheckerboard(bounds, palette.CheckerDark, palette.CheckerLight, window))))
            .Child(Div().Absolute().Inset0().Flex().ItemsCenter().JustifyCenter().Child(content))
            .Child(Div().Absolute().Inset0().Child(Painted((bounds, window, _) => PaintCornerTicks(bounds, palette.Tick, window))));

    /// <summary>Paints a checkerboard over <paramref name="bounds"/>.</summary>
    public static void PaintCheckerboard(Bounds<Pixels> bounds, Hsla dark, Hsla light, Window window)
    {
        window.PaintQuad(PaintQuad.Fill(bounds, light));
        int columns = (int)MathF.Ceiling(bounds.Size.Width.Value / Checker);
        int rows = (int)MathF.Ceiling(bounds.Size.Height.Value / Checker);
        for (int row = 0; row < rows; row++)
        {
            for (int column = row % 2; column < columns; column += 2)
            {
                var square = new Bounds<Pixels>(bounds.Origin + new Point<Pixels>(Px(Checker * column), Px(Checker * row)), new Size<Pixels>(Checker, Checker));
                window.PaintQuad(PaintQuad.Fill(square.Intersect(bounds), dark));
            }
        }
    }

    /// <summary>Paints a one device pixel wide L at each corner of <paramref name="bounds"/>, inside it.</summary>
    private static void PaintCornerTicks(Bounds<Pixels> bounds, Hsla color, Window window)
    {
        float hairline = 1f / window.ScaleFactor;
        float ox = bounds.Origin.X.Value, oy = bounds.Origin.Y.Value;
        float right = ox + bounds.Size.Width.Value - hairline;
        float bottom = oy + bounds.Size.Height.Value - hairline;
        foreach ((float x, float y, float towardX, float towardY) in new[] { (ox, oy, 1f, 1f), (right, oy, -1f, 1f), (ox, bottom, 1f, -1f), (right, bottom, -1f, -1f) })
        {
            float horizontalX = towardX > 0 ? x : x + hairline - Tick;
            float verticalY = towardY > 0 ? y : y + hairline - Tick;
            window.PaintQuad(PaintQuad.Fill(new Bounds<Pixels>(new Point<Pixels>(horizontalX, y), new Size<Pixels>(Tick, hairline)), color));
            window.PaintQuad(PaintQuad.Fill(new Bounds<Pixels>(new Point<Pixels>(x, verticalY), new Size<Pixels>(hairline, Tick)), color));
        }
    }

    /// <summary>A box <paramref name="width"/> by <paramref name="height"/> logical pixels painted by <paramref name="paint"/>.</summary>
    public static Div Shape(float width, float height, Action<Bounds<Pixels>, Window, App> paint) =>
        Div().FlexNone().W(Px(width)).H(Px(height)).Child(Painted(paint));

    /// <summary>A quad with no border.</summary>
    public static PaintQuad Filled(Bounds<Pixels> bounds, Corners<Pixels> radii, Background background) =>
        new(bounds, radii, background, default, Hsla.TransparentBlack, BorderStyle.Solid);

    /// <summary>A font of <paramref name="family"/> with a weight and style.</summary>
    public static Font Face(string family, FontWeight weight, FontStyle style) => Font.Create(family) with { Weight = weight, Style = style };

    /// <summary>Sets every font property of a styled element (Rust's <c>.font(font)</c>).</summary>
    public static T WithFont<T>(this T styled, Font font) where T : IStyled
    {
        TextStyleRefinement text = styled.Style.TextMut;
        text.FontFamily = font.Family;
        text.FontWeight = font.Weight;
        text.FontStyle = font.Style;
        text.FontFeatures = font.Features;
        text.FontFallbacks = font.Fallbacks;
        return styled;
    }

    /// <summary>Sets a path's fill rule (Rust's <c>with_style(PathStyle::Fill(FillOptions { fill_rule }))</c>).</summary>
    public static PathBuilder WithFillRule(this PathBuilder path, FillRule rule)
    {
        path.FillRule = rule;
        return path;
    }
}
