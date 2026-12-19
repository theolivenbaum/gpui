using static Gpui.VisualTests.Cells;

namespace Gpui.VisualTests;

/// <summary>Ports of <c>scenes/draw_order.rs</c> and <c>scenes/path_geometry.rs</c>.</summary>
public static class GeometryScenes
{
    public static SceneSpec DrawOrder() => SceneSpec.Elements(
        "draw_order",
        "Both rows show dark GPUI lettering over an orange pennant and a soft shadow over the right half of a color-bar sprite. In the top row, the blue band is behind everything: the lettering and bars are unbroken, and the shadow darkens the blue where they meet. In the bottom row, the blue band is in front: it cuts through the pennant, lettering, bars, and shadow without a break or any darkening.",
        408, 280,
        (palette, _) =>
        {
            RenderImage bars = SceneImages.ColorBars();
            return (_, _) => SceneRoot(palette, "draw order · top: blue behind / bottom: blue in front")
                .Child(Div().W(Px(376)).H(Px(192)).Child(Painted((bounds, window, cx) =>
                {
                    Point<Pixels> top = bounds.Origin;
                    Point<Pixels> bottom = top + new Point<Pixels>(0, 104);
                    PaintQuad Band(Point<Pixels> origin) => PaintQuad.Fill(new Bounds<Pixels>(origin + new Point<Pixels>(0, 36), new Size<Pixels>(376, 16)), palette.Accent);
                    Font bold = Font.Create(SceneRenderer.UiFont) with { Weight = FontWeight.Bold };
                    ShapedLine text = cx.TextSystem.ShapeLine("GPUI", Px(48), [new TextRun(4, bold, Rgb(0x231508), null, null, null)]);
                    window.PaintQuad(Band(top));
                    PaintStack(top, text, bars, window);
                    PaintStack(bottom, text, bars, window);
                    window.PaintQuad(Band(bottom));
                })));
        });

    private static void PaintStack(Point<Pixels> origin, ShapedLine text, RenderImage bars, Window window)
    {
        Point<Pixels> At(float x, float y) => origin + new Point<Pixels>(x, y);
        window.PaintPath(PathBuilder.Fill().MoveTo(At(12, 8)).LineTo(At(144, 8)).LineTo(At(192, 44)).LineTo(At(144, 80)).LineTo(At(12, 80)).Close(), Rgb(0xfbbf60));
        text.Paint(At(24, 12), Px(64), window);
        var image = new Bounds<Pixels>(At(216, 12), new Size<Pixels>(128, 64));
        window.PaintImage(image, image, default, bars, 0, false);
        window.PaintDropShadows(new Bounds<Pixels>(At(280, 20), new Size<Pixels>(72, 48)), Corners<Pixels>.All(Px(8)),
            [new BoxShadow(((Hsla)Rgb(0x000000)).Opacity(0.6f), default, Px(5), Px(0))]);
    }

    public static SceneSpec PathGeometry() => SceneSpec.Elements(
        "path_geometry",
        "Stroke caps on identical lines; joins on the same acute corner at miter limits 5 and 2. At limit 2, Miter bevels (this port has no MiterClip join; that column repeats Miter). The same cubic is stroked, dashed with the repeating 18,9,5 pattern, and filled. EvenOdd leaves holes in the star and both nested contours. NonZero fills the star center and the same-winding contours but leaves a hole for opposite windings.",
        624, 688,
        (palette, _) => (_, _) => SceneRoot(palette, "path_geometry")
            .Child(StrokeCaps(palette))
            .Child(StrokeJoins(palette))
            .Child(CubicPaths(palette))
            .Child(FillRules(palette)));

    private static Canvas PathCell(Hsla color, Func<Point<Pixels>, PathBuilder> build) =>
        Painted((bounds, window, _) => window.PaintPath(build(bounds.Origin), color));

    private static Point<Pixels> P(Point<Pixels> origin, float x, float y) => origin + new Point<Pixels>(x, y);

    private static Div StrokeCaps(Palette palette)
    {
        LineCap[] caps = [LineCap.Butt, LineCap.Round, LineCap.Square];
        return Grid(palette, new Size<Pixels>(104, 48), ["Butt", "Round", "Square"],
            [("Stroke caps", caps.Select(cap => (IIntoElement)PathCell(palette.Accent, o =>
                PathBuilder.Fill().WithStyle(new StrokeOptions(16, LineCap: cap)).MoveTo(P(o, 24, 24)).LineTo(P(o, 80, 24)))))]);
    }

    private static Div StrokeJoins(Palette palette)
    {
        // Rust's fourth join, MiterClip, has no counterpart in the port's stroker: drawn as Miter.
        LineJoin[] joins = [LineJoin.Miter, LineJoin.Miter, LineJoin.Round, LineJoin.Bevel];
        return Grid(palette, new Size<Pixels>(104, 96), ["Miter", "MiterClip", "Round", "Bevel"],
            new[] { ("Miter limit 5", 5f), ("Miter limit 2", 2f) }.Select(row => (row.Item1, joins.Select(join => (IIntoElement)PathCell(palette.Accent, o =>
                PathBuilder.Fill().WithStyle(new StrokeOptions(16, join, LineCap.Butt, row.Item2)).MoveTo(P(o, 40, 84)).LineTo(P(o, 52, 42)).LineTo(P(o, 64, 84)))))));
    }

    private static PathBuilder Cubic(PathBuilder path, Point<Pixels> o) =>
        path.MoveTo(P(o, 10, 36)).CubicTo(P(o, 34, -12), P(o, 70, 84), P(o, 94, 36));

    private static Div CubicPaths(Palette palette) =>
        Grid(palette, new Size<Pixels>(104, 72), ["Solid", "Dash 18,9,5", "Fill"],
            [("Cubic Bézier", (IEnumerable<IIntoElement>)
            [
                PathCell(palette.Accent, o => Cubic(PathBuilder.Stroke(Px(6)), o)),
                PathCell(palette.Accent, o => Cubic(PathBuilder.Stroke(Px(6)).DashArray(Px(18), Px(9), Px(5)), o)),
                PathCell(palette.Accent, o => Cubic(PathBuilder.Fill(), o)),
            ])]);

    private static Div FillRules(Palette palette) =>
        Grid(palette, new Size<Pixels>(104, 80), ["Star", "Same winding", "Opposite winding"],
            new[] { ("EvenOdd", FillRule.EvenOdd), ("NonZero", FillRule.NonZero) }.Select(row => (row.Item1, (IEnumerable<IIntoElement>)
            [
                PathCell(palette.Accent, o => PathBuilder.Fill().WithFillRule(row.Item2).AddPolygon([P(o, 52, 8), P(o, 72, 70), P(o, 20, 32), P(o, 84, 32), P(o, 32, 70)], true)),
                PathCell(palette.Accent, o => NestedContours(o, row.Item2, opposite: false)),
                PathCell(palette.Accent, o => NestedContours(o, row.Item2, opposite: true)),
            ])));

    private static PathBuilder NestedContours(Point<Pixels> o, FillRule rule, bool opposite)
    {
        Point<Pixels>[] inner = [P(o, 36, 24), P(o, 68, 24), P(o, 68, 56), P(o, 36, 56)];
        if (opposite)
        {
            Array.Reverse(inner);
        }
        return PathBuilder.Fill().WithFillRule(rule)
            .AddPolygon([P(o, 20, 8), P(o, 84, 8), P(o, 84, 72), P(o, 20, 72)], true)
            .AddPolygon(inner, true);
    }
}
