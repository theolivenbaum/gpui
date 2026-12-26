using System.Globalization;
using static Gpui.VisualTests.Cells;

namespace Gpui.VisualTests;

/// <summary>Scenes of the renderer's primitives: quads, shadows, paths, underlines and sprites (port of <c>scenes/primitives.rs</c>).</summary>
public static class PrimitiveScenes
{
    private static string F(float value) => value.ToString(CultureInfo.InvariantCulture);

    private static Corners<Pixels> All(float radius) => Corners<Pixels>.All(Px(radius));

    private static Bounds<Pixels> Resized(Bounds<Pixels> bounds, float width, float height) => new(bounds.Origin, new Size<Pixels>(width, height));

    public static SceneSpec QuadCorners() => SceneSpec.Elements(
        "quad_corners",
        "Filled quads in the accent color. Columns set the corner radius: 0, 0.5, 1 and 4 px; half the shorter side, which makes a circle or a pill; the whole side; and mixed radii of 0, a quarter, a half and an eighth of the side, clockwise from the top left. Rows set the quad's size. Radii are clamped to half the shorter side, as divs do. The last column paints the whole-side radius unclamped, which draws a diamond. Corners must be smooth and symmetric, and no quad may extend past its size.",
        760, 400,
        (palette, _) => (_, _) =>
        {
            (string Name, bool Clamp, Func<float, Corners<Pixels>> Radii)[] radii =
            [
                ("0", true, _ => All(0)),
                ("0.5", true, _ => All(0.5f)),
                ("1", true, _ => All(1)),
                ("4", true, _ => All(4)),
                ("half", true, side => All(side / 2)),
                ("over", true, side => All(side)),
                ("mixed", true, side => new Corners<Pixels>(Px(0), Px(side / 4), Px(side / 2), Px(side / 8))),
                ("unclamped", false, side => All(side)),
            ];
            var rows = new[] { (4f, 4f), (17f, 17f), (48f, 48f), (48f, 24f) }.Select(size => (
                $"{F(size.Item1)}×{F(size.Item2)}",
                radii.Select(r => (IIntoElement)Shape(size.Item1, size.Item2, (bounds, window, _) =>
                {
                    float side = MathF.Min(bounds.Size.Width.Value, bounds.Size.Height.Value);
                    Corners<Pixels> corners = r.Clamp ? r.Radii(side).ClampRadiiForQuadSize(bounds.Size) : r.Radii(side);
                    window.PaintQuad(Filled(bounds, corners, palette.Accent));
                }))));
            return SceneRoot(palette, "quad_corners").Child(Grid(palette, new Size<Pixels>(64, 64), radii.Select(r => r.Name), rows));
        });

    public static SceneSpec QuadBorders() => SceneSpec.Elements(
        "quad_borders",
        "48 px squares with an accent border over a surface fill. Columns set the border width: 0.5, 1, 1.5 and 3 px on every side, then 1, 2, 3 and 4 px on the top, right, bottom and left. Rows set the style and corner radius; the last row has no fill. Borders must sit inside the square, follow the rounded corners without gaps, and dashes must be evenly spaced around the whole outline.",
        540, 540,
        (palette, _) => (_, _) =>
        {
            (string Name, Edges<Pixels> Widths)[] widths =
            [
                ("0.5", Edges<Pixels>.All(Px(0.5f))),
                ("1", Edges<Pixels>.All(Px(1))),
                ("1.5", Edges<Pixels>.All(Px(1.5f))),
                ("3", Edges<Pixels>.All(Px(3))),
                ("1/2/3/4", new Edges<Pixels>(Px(1), Px(2), Px(3), Px(4))),
            ];
            (string Name, BorderStyle Style, float Radius, Hsla Background)[] styles =
            [
                ("solid", BorderStyle.Solid, 0, palette.Surface),
                ("solid r=8", BorderStyle.Solid, 8, palette.Surface),
                ("solid r=24", BorderStyle.Solid, 24, palette.Surface),
                ("dashed", BorderStyle.Dashed, 0, palette.Surface),
                ("dashed r=8", BorderStyle.Dashed, 8, palette.Surface),
                ("solid r=8, no fill", BorderStyle.Solid, 8, Hsla.TransparentBlack),
            ];
            var rows = styles.Select(row => (row.Name, widths.Select(w => (IIntoElement)Shape(48, 48, (bounds, window, _) =>
                window.PaintQuad(new PaintQuad(bounds, All(row.Radius), row.Background, w.Widths, palette.Accent, row.Style))))));
            return SceneRoot(palette, "quad_borders").Child(Grid(palette, new Size<Pixels>(64, 64), widths.Select(w => w.Name), rows));
        });

    public static SceneSpec SubpixelPosition() => SceneSpec.Elements(
        "subpixel_position",
        "The same shape placed at fractional offsets from the cell's top left corner (columns: 0, 0.25, 0.5 and 0.75 px, horizontally, or both ways where the row says (x,y)). Edges must stay sharp: no partially covered, blurred or doubled edge pixels. A shape whose size is a whole number of device pixels must keep that size in every column.",
        420, 440,
        (palette, _) => (_, _) =>
        {
            float[] offsets = [0, 0.25f, 0.5f, 0.75f];
            (string Name, bool Diagonal, Action<Bounds<Pixels>, Window> Paint)[] rows =
            [
                ("fill 10×10", false, (b, w) => w.PaintQuad(Filled(Resized(b, 10, 10), default, palette.Accent))),
                ("fill 10×10 (x,y)", true, (b, w) => w.PaintQuad(Filled(Resized(b, 10, 10), default, palette.Accent))),
                ("fill 10.5×10.5", false, (b, w) => w.PaintQuad(Filled(Resized(b, 10.5f, 10.5f), default, palette.Accent))),
                ("hairline 1×20", false, (b, w) => w.PaintQuad(Filled(Resized(b, 1, 20), default, palette.Accent))),
                ("border 1, 20×20", false, (b, w) => w.PaintQuad(new PaintQuad(Resized(b, 20, 20), default, Hsla.TransparentBlack, Edges<Pixels>.All(Px(1)), palette.Accent, BorderStyle.Solid))),
                ("rounded r=4, 20×20", true, (b, w) => w.PaintQuad(Filled(Resized(b, 20, 20), All(4), palette.Accent))),
            ];
            var gridRows = rows.Select(row => (row.Name, offsets.Select(offset => (IIntoElement)Shape(48, 48, (bounds, window, _) =>
            {
                var shift = new Point<Pixels>(Px(12 + offset), Px(row.Diagonal ? 12 + offset : 12));
                row.Paint(new Bounds<Pixels>(bounds.Origin + shift, bounds.Size), window);
            }))));
            return SceneRoot(palette, "subpixel_position").Child(Grid(palette, new Size<Pixels>(48, 48), offsets.Select(o => "+" + F(o)), gridRows));
        });

    public static SceneSpec Patterns() => SceneSpec.Elements(
        "patterns",
        "Pattern fills. Slash rows give stripe width and gap; checker rows give square size. The first two columns must start at the same phase relative to the box, even when shifted. Stripes run from bottom left to top right and the top left checker is clear. Rounding clips the pattern without moving it; half opacity fades only the ink.",
        600, 510,
        (palette, _) => (_, _) =>
        {
            Hsla ink = palette.Accent;
            (string Name, Background Background)[] rows =
            [
                ("slash 1 / 3", PatternSlash(ink, 1, 3)),
                ("slash 2.5 / 4.5", PatternSlash(ink, 2.5f, 4.5f)),
                ("slash 6 / 2", PatternSlash(ink, 6, 2)),
                ("checker 2", Checkerboard(ink, 2)),
                ("checker 4.5", Checkerboard(ink, 4.5f)),
                ("checker 9", Checkerboard(ink, 9)),
            ];
            var gridRows = rows.Select(row =>
            {
                Div Sample() => Div().W(Px(72)).H(Px(40)).Bg(row.Background);
                return (row.Name, (IEnumerable<IIntoElement>)[Sample(), Sample().Relative().Left(Px(3)).Top(Px(5)), Sample().Rounded(Px(12)), Sample().Opacity(0.5f)]);
            });
            return SceneRoot(palette, "patterns").Child(Grid(palette, new Size<Pixels>(96, 60), ["plain", "shift 3, 5", "r=12", "50%"], gridRows));
        });

    private static Background TwoStop(float angle, Hsla from, Hsla to, ColorSpace space) =>
        LinearGradient(angle, LinearColorStop(from, 0), LinearColorStop(to, 1)).WithColorSpace(space);

    public static SceneSpec Gradients() => SceneSpec.Elements(
        "gradients",
        "Linear gradients. Columns set the angle in degrees: 0 runs bottom to top, 90 left to right, as in CSS. Rows: red to blue mixed in sRGB, the same in Oklab, sRGB inside a 16 px corner radius, two alpha ramps, then moved stops (narrow, asymmetric, inset, hard). The last two rows repeat the sRGB ramp in wide and tall rectangles. Below the grid, long strips reveal banding; red to green has a muddy brown middle in sRGB and a yellow one in Oklab.",
        780, 1114,
        (palette, _) => (_, _) =>
        {
            float[] angles = [0, 45, 90, 135, 180, 225, 270, 315];
            Hsla red = Rgb(0xff0000), blue = Rgb(0x0000ff), green = Rgb(0x00ff00), accent = palette.Accent;
            (string Name, Hsla From, Hsla To, float Start, float End, ColorSpace Space, float Radius)[] rows =
            [
                ("sRGB", red, blue, 0, 1, ColorSpace.Srgb, 0),
                ("Oklab", red, blue, 0, 1, ColorSpace.Oklab, 0),
                ("sRGB r=16", red, blue, 0, 1, ColorSpace.Srgb, 16),
                ("transparent → accent", accent.Opacity(0), accent, 0, 1, ColorSpace.Srgb, 0),
                ("translucent red → blue", red.Opacity(0.25f), blue.Opacity(0.7f), 0, 1, ColorSpace.Srgb, 0),
                ("narrow", red, blue, 0.45f, 0.55f, ColorSpace.Srgb, 0),
                ("asymmetric", red, blue, 0.1f, 0.6f, ColorSpace.Srgb, 0),
                ("inset", red, blue, 0.25f, 0.75f, ColorSpace.Srgb, 0),
                ("hard", red, blue, 0.5f, 0.5f, ColorSpace.Srgb, 0),
            ];
            var gridRows = rows.Select(row => (row.Name, angles.Select(angle => (IIntoElement)Shape(56, 56, (bounds, window, _) =>
                window.PaintQuad(Filled(bounds, All(row.Radius), LinearGradient(angle, LinearColorStop(row.From, row.Start), LinearColorStop(row.To, row.End)).WithColorSpace(row.Space)))))))
                .Concat(new[] { ("wide", 56f, 24f), ("tall", 24f, 56f) }.Select(row => (row.Item1, angles.Select(angle => (IIntoElement)Shape(row.Item2, row.Item3, (bounds, window, _) =>
                    window.PaintQuad(Filled(bounds, default, TwoStop(angle, red, blue, ColorSpace.Srgb))))))));
            Div Strip(string name, Background background) => Div().Flex().FlexCol().Gap1().Child(Label(palette, name))
                .Child(Shape(720, 28, (bounds, window, _) => window.PaintQuad(Filled(bounds, default, background))));
            return SceneRoot(palette, "gradients")
                .Child(Grid(palette, new Size<Pixels>(64, 64), angles.Select(a => F(a) + "°"), gridRows))
                .Child(Strip("#101010 → #1c1c1c, sRGB", TwoStop(90, Rgb(0x101010), Rgb(0x1c1c1c), ColorSpace.Srgb)))
                .Child(Strip("#e8e8e8 → #f6f6f6, sRGB", TwoStop(90, Rgb(0xe8e8e8), Rgb(0xf6f6f6), ColorSpace.Srgb)))
                .Child(Strip("red → green, sRGB", TwoStop(90, red, green, ColorSpace.Srgb)))
                .Child(Strip("red → green, Oklab", TwoStop(90, red, green, ColorSpace.Oklab)));
        });

    private enum ShadowCase
    {
        Centered,
        Spread,
        Offset,
        NegativeSpread,
        Rounded,
        MixedCorners,
        Inset,
        Stacked,
        TranslucentFill,
    }

    private static string ShadowLabel(ShadowCase c) => c switch
    {
        ShadowCase.Centered => "centered",
        ShadowCase.Spread => "spread 4",
        ShadowCase.Offset => "offset 6,6",
        ShadowCase.NegativeSpread => "spread −4",
        ShadowCase.Rounded => "r=12",
        ShadowCase.MixedCorners => "mixed corners",
        ShadowCase.Inset => "inset",
        ShadowCase.Stacked => "stacked",
        ShadowCase.TranslucentFill => "translucent fill",
    };

    private static (BoxShadow[] Shadows, Corners<Pixels> Radii, Hsla Fill) ShadowCell(ShadowCase c, Palette palette, float blur)
    {
        Hsla color = palette.Shadow;
        BoxShadow Shadow(float x, float y) => new(color, new Point<Pixels>(x, y), Px(blur), Px(0));
        return c switch
        {
            ShadowCase.Centered => ([Shadow(0, 0)], default, palette.Surface),
            ShadowCase.Spread => ([Shadow(0, 0) with { SpreadRadius = Px(4) }], default, palette.Surface),
            ShadowCase.Offset => ([Shadow(6, 6)], default, palette.Surface),
            ShadowCase.NegativeSpread => ([Shadow(6, 6) with { SpreadRadius = Px(-4) }], default, palette.Surface),
            ShadowCase.Rounded => ([Shadow(0, 4)], All(12), palette.Surface),
            ShadowCase.MixedCorners => ([Shadow(0, 4)], new Corners<Pixels>(Px(0), Px(6), Px(12), Px(18)), palette.Surface),
            ShadowCase.Inset => ([Shadow(2, 2) with { Inset = true }], default, palette.Surface),
            ShadowCase.Stacked => ([Shadow(0, 1) with { BlurRadius = Px(blur / 4) }, new BoxShadow(color.Opacity(0.5f), new Point<Pixels>(0, 8), Px(blur), Px(0))], default, palette.Surface),
            ShadowCase.TranslucentFill => ([Shadow(0, 4)], default, palette.Accent.Opacity(0.3f)),
        };
    }

    public static SceneSpec Shadows() => SceneSpec.Elements(
        "shadows",
        "40 px boxes with box shadows in the palette's shadow color. Rows set the blur radius. Columns: a centered shadow; 4 px of spread; offset 6 px right and down; the same offset with −4 px spread; uniform 12 px corners; mixed 0, 6, 12 and 18 px corners; an inset shadow offset 2 px, drawn inside the box over its fill; two stacked shadows; and a box with a translucent fill that reveals the shadow beneath. Blurs must fade smoothly to nothing, without banding or a visible clip.",
        1120, 520,
        (palette, _) => (_, _) =>
        {
            ShadowCase[] columns = Enum.GetValues<ShadowCase>();
            var rows = new[] { 0f, 2f, 8f, 32f }.Select(blur => ($"blur {F(blur)}", columns.Select(c => (IIntoElement)Shape(40, 40, (bounds, window, _) =>
            {
                (BoxShadow[] shadows, Corners<Pixels> radii, Hsla fill) = ShadowCell(c, palette, blur);
                window.PaintDropShadows(bounds, radii, shadows);
                window.PaintQuad(Filled(bounds, radii, fill));
                window.PaintInsetShadows(bounds, radii, shadows);
            }))));
            return SceneRoot(palette, "shadows").Child(Grid(palette, new Size<Pixels>(96, 96), columns.Select(ShadowLabel), rows));
        });

    public static SceneSpec OpacityBlend() => SceneSpec.Elements(
        "opacity_blend",
        "Element opacity and translucent colors over the checkerboard. Rows set the opacity of the element each cell tests. Columns: one accent square; three nested elements each with the row's opacity (the square is the opacity cubed); red, green and blue circles overlapping; a bordered box with a shadow; the text \"Aa\"; an image; and an accent square in a cached view inside an element with the row's opacity, which must look the same as the first column. Translucent edges must not show dark or light fringes.",
        760, 260,
        (palette, app) =>
        {
            AnyView squareView = ElementView.Create(app, (_, _) => Div().Size(Px(40)).Bg(palette.Accent));
            RenderImage icon = SceneImages.AppIcon();
            return (_, _) =>
            {
                string[] columns = ["square", "nested ×3", "overlap", "border + shadow", "text", "image", "cached view"];
                var rows = new[] { 0.5f, 0.2f }.Select(opacity =>
                {
                    Div Circle(float x, float y, uint color) => Div().Absolute().Left(Px(x)).Top(Px(y)).Size(Px(28)).RoundedFull().Bg(Rgb(color)).Opacity(opacity);
                    return ($"opacity {F(opacity)}", (IEnumerable<IIntoElement>)
                    [
                        Div().Size(Px(40)).Bg(palette.Accent).Opacity(opacity),
                        Div().Opacity(opacity).Child(Div().Opacity(opacity).Child(Div().Opacity(opacity).Child(Div().Size(Px(40)).Bg(palette.Accent)))),
                        Div().Relative().Size(Px(56)).Child(Circle(6, 6, 0xff0000)).Child(Circle(22, 6, 0x00ff00)).Child(Circle(14, 20, 0x0000ff)),
                        Div().Size(Px(40)).Opacity(opacity).Bg(palette.Surface).Border2().BorderColor(palette.Accent).RoundedMd()
                            .Shadow(new BoxShadow(palette.Shadow, new Point<Pixels>(0, 4), Px(6), Px(0))),
                        Div().Opacity(opacity).TextSize(Px(28)).FontWeight(FontWeight.Semibold).Child("Aa"),
                        Img(icon).Size(Px(48)).ObjectFit(ObjectFit.Contain).Opacity(opacity),
                        Div().Opacity(opacity).Size(Px(40)).Child(squareView.Cached(new StyleRefinement().SizeFull())),
                    ]);
                });
                return SceneRoot(palette, "opacity_blend").Child(Grid(palette, new Size<Pixels>(72, 72), columns, rows));
            };
        });

    public static SceneSpec ContentMasks() => SceneSpec.Elements(
        "content_masks",
        "Containers that clip their children. Columns: a 40 px box clipping a wider bar; two nested clips offset by 16 px, leaving only their 24 px overlap; a clip whose bounds are fractional; a box with 16 px corner radius clipping stripes (children are clipped to the box's rectangle, so the stripes keep square corners); a container showing rows from the middle, cut at the top and bottom scrolled by 37.5 px; text cut at the box's right edge; and a child's shadow cut by the box. The second row draws the same inside an element with opacity 0.6. Nothing may be drawn outside a clipping box.",
        760, 260,
        (palette, _) =>
        {
            ScrollHandle[] scrollHandles = [new(), new()];
            foreach (ScrollHandle handle in scrollHandles)
            {
                handle.SetOffset(new Point<Pixels>(0, -37.5f));
            }
            return (_, _) =>
            {
                string[] columns = ["overflow", "nested", "fractional", "rounded", "scrolled", "text", "shadow"];
                var rows = new[] { (Row: 0, Opacity: 1f), (Row: 1, Opacity: 0.6f) }.Select(entry =>
                {
                    (int row, float opacity) = entry;
                    Div Frame() => Div().Relative().Size(Px(40)).OverflowHidden().Border1().BorderColor(palette.Border);
                    IIntoElement[] cells =
                    [
                        Frame().Child(Div().Absolute().Left(Px(-12)).Top(Px(12)).W(Px(64)).H(Px(16)).Bg(palette.Accent)),
                        Div().Relative().Size(Px(56)).Child(Div().Absolute().Size(Px(40)).OverflowHidden().Child(
                            Div().Absolute().Left(Px(16)).Top(Px(16)).Size(Px(40)).OverflowHidden().Child(
                                Div().Absolute().Left(Px(-16)).Top(Px(-16)).Size(Px(80)).Bg(palette.Accent)))),
                        Div().Relative().Size(Px(48)).Child(Div().Absolute().Left(Px(4.5f)).Top(Px(4.25f)).W(Px(40.25f)).H(Px(40.75f)).OverflowHidden()
                            .Child(Div().Size(Px(64)).Bg(palette.Accent))),
                        Div().Size(Px(48)).Rounded(Px(16)).OverflowHidden().Flex().FlexCol()
                            .Children(Enumerable.Range(0, 6).Select(stripe => (IIntoElement)Div().H(Px(8)).WFull().Bg(stripe % 2 == 0 ? palette.Accent : palette.Text))),
                        Div().WithId(ElementId.Named("scrolled", (ulong)row)).Size(Px(48)).OverflowYScroll().TrackScroll(scrollHandles[row]).Border1().BorderColor(palette.Border)
                            .Children(Enumerable.Range(0, 10).Select(index => (IIntoElement)Div().H(Px(12)).WFull().FlexNone().Bg(Hsla(index / 10f, 0.7f, 0.5f, 1)))),
                        Frame().Child(Div().WhitespaceNowrap().TextSize(Px(13)).Child("Clipped text")),
                        Frame().Flex().ItemsCenter().JustifyCenter().Child(Div().Size(Px(20)).Bg(palette.Accent)
                            .Shadow(new BoxShadow(palette.Shadow, new Point<Pixels>(8, 8), Px(8), Px(0)))),
                    ];
                    return ($"opacity {F(opacity)}", cells.Select(cell => (IIntoElement)Div().Opacity(opacity).Child(cell)));
                });
                return SceneRoot(palette, "content_masks").Child(Grid(palette, new Size<Pixels>(72, 72), columns, rows));
            };
        });

    private enum FillShape
    {
        Star,
        Circle,
        Sliver,
        Overlap,
        Gradient,
    }

    private static string FillLabel(FillShape shape) => shape switch
    {
        FillShape.Star => "star",
        FillShape.Circle => "circle",
        FillShape.Sliver => "sliver",
        FillShape.Overlap => "overlap",
        FillShape.Gradient => "gradient",
    };

    private static void PaintFillShape(FillShape kind, Bounds<Pixels> bounds, Palette palette, Window window)
    {
        Point<Pixels> At(float x, float y) => bounds.Origin + new Point<Pixels>(x, y);
        PathBuilder Circle(float cx, float cy, float radius)
        {
            var radii = new Point<Pixels>(radius, radius);
            return PathBuilder.Fill().MoveTo(At(cx + radius, cy))
                .ArcTo(radii, Px(0), false, false, At(cx - radius, cy))
                .ArcTo(radii, Px(0), false, false, At(cx + radius, cy))
                .Close();
        }
        switch (kind)
        {
            case FillShape.Star:
                Point<Pixels>[] points = [.. Enumerable.Range(0, 5).Select(index =>
                {
                    float angle = (-MathF.PI / 2) + (index * 4 * MathF.PI / 5);
                    return At(40 + (36 * MathF.Cos(angle)), 42 + (36 * MathF.Sin(angle)));
                })];
                window.PaintPath(PathBuilder.Fill().WithFillRule(FillRule.NonZero).AddPolygon(points, true), palette.Accent);
                break;
            case FillShape.Circle:
                window.PaintPath(Circle(40, 40, 34), palette.Accent);
                break;
            case FillShape.Sliver:
                window.PaintPath(PathBuilder.Fill().AddPolygon([At(2, 70), At(78, 8), At(78, 11)], true), palette.Accent);
                break;
            case FillShape.Overlap:
                foreach (float cx in new[] { 28f, 52f })
                {
                    window.PaintPath(Circle(cx, 40, 24), palette.Accent.Opacity(0.5f));
                }
                break;
            case FillShape.Gradient:
                window.PaintPath(
                    PathBuilder.Fill().MoveTo(At(4, 76)).QuadTo(At(4, 4), At(40, 4)).QuadTo(At(76, 4), At(76, 76)).Close(),
                    LinearGradient(180, LinearColorStop(palette.Accent, 0), LinearColorStop(Rgb(0xf59e0b), 1)));
                break;
        }
    }

    public static SceneSpec Paths() => SceneSpec.Elements(
        "paths",
        "Vector paths. The first grid strokes a zigzag and a curve at the column's width, solid and with a 4 px dash pattern; lines must have even width along their length, and the 0.5 px stroke must still be visible. The second grid fills shapes: a self-intersecting five-pointed star (its center pentagon is filled, by the non-zero rule), a circle made of arcs, a long thin sliver, two overlapping translucent circles whose overlap is darker, and a curved shape filled with a vertical gradient. Edges must be antialiased.",
        720, 420,
        (palette, _) => (_, _) =>
        {
            float[] widths = [0.5f, 1, 2, 4, 8];
            var strokeRows = new[] { ("solid", false), ("dashed 4,4", true) }.Select(row => (row.Item1, widths.Select(width => (IIntoElement)Shape(80, 80, (bounds, window, _) =>
            {
                Point<Pixels> At(float x, float y) => bounds.Origin + new Point<Pixels>(x, y);
                PathBuilder builder = PathBuilder.Stroke(Px(width));
                if (row.Item2)
                {
                    builder = builder.DashArray(Px(4), Px(4));
                }
                builder.MoveTo(At(4, 30));
                float[] xs = [16, 28, 40, 52, 64, 76];
                for (int index = 0; index < xs.Length; index++)
                {
                    builder.LineTo(At(xs[index], index % 2 == 0 ? 6 : 30));
                }
                builder.MoveTo(At(4, 74));
                // Rust's curve_to(to, control) is a quadratic Bézier.
                builder.QuadTo(At(40, 20), At(76, 74));
                window.PaintPath(builder, palette.Accent);
            }))));
            FillShape[] fills = Enum.GetValues<FillShape>();
            return SceneRoot(palette, "paths")
                .Child(Grid(palette, new Size<Pixels>(96, 96), widths.Select(w => $"width {F(w)}"), strokeRows))
                .Child(Grid(palette, new Size<Pixels>(96, 96), fills.Select(FillLabel),
                    [("fill", fills.Select(kind => (IIntoElement)Shape(80, 80, (bounds, window, _) => PaintFillShape(kind, bounds, palette, window))))]));
        });

    public static SceneSpec Underlines() => SceneSpec.Elements(
        "underlines",
        "Underline and strikethrough primitives, 100 px long, in the accent color. Columns set the thickness. A solid underline is a straight bar; a wavy underline is a smooth wave of even amplitude whose thickness grows with the column; a strikethrough is a straight bar. Every line starts and ends at the same x in each column.",
        700, 240,
        (palette, _) => (_, _) =>
        {
            float[] thicknesses = [1, 1.5f, 2, 3];
            var rows = new[] { "underline", "wavy underline", "strikethrough" }.Select(kind => (kind, thicknesses.Select(thickness => (IIntoElement)Shape(100, 20, (bounds, window, _) =>
            {
                Point<Pixels> origin = bounds.Origin + new Point<Pixels>(0, 8);
                // GPUI paints strikethroughs as straight underline primitives.
                window.PaintUnderline(origin, bounds.Size.Width, new UnderlineStyle(Px(thickness), palette.Accent, kind == "wavy underline"));
            }))));
            return SceneRoot(palette, "underlines").Child(Grid(palette, new Size<Pixels>(120, 40), thicknesses.Select(t => $"{F(t)} px"), rows));
        });

    public static SceneSpec ImageFit() => SceneSpec.Elements(
        "image_fit",
        "A 64×48 image with a white circle and red, yellow, green and blue corners clockwise from the top left. Only fill stretches the circle. Contain centers the whole image; cover crops it symmetrically. Scale down matches contain in small boxes but centers the original in larger ones. None keeps the original size. No color may escape the box.",
        720, 460,
        (palette, _) =>
        {
            RenderImage target = SceneImages.FitTarget();
            return (_, _) =>
            {
                (string Name, ObjectFit Fit)[] fits = [("fill", ObjectFit.Fill), ("contain", ObjectFit.Contain), ("cover", ObjectFit.Cover), ("scale down", ObjectFit.ScaleDown), ("none", ObjectFit.None)];
                var rows = new[] { (48, 48), (88, 32), (32, 72), (88, 72) }.Select(size => ($"{size.Item1}×{size.Item2}",
                    fits.Select(fit => (IIntoElement)Img(target).FlexNone().W(Px(size.Item1)).H(Px(size.Item2)).Bg(palette.MutedText).ObjectFit(fit.Fit))));
                return SceneRoot(palette, "image_fit").Child(Grid(palette, new Size<Pixels>(100, 84), fits.Select(f => f.Name), rows));
            };
        });

    public static SceneSpec Sprites() => SceneSpec.Elements(
        "sprites",
        "Images and SVGs. Rows: a stroked monochrome icon tinted with the accent color, at the column's size; a multi-colored SVG drawn as a monochrome mask, tinted the accent color; 8×8 color bars magnified (white, yellow, cyan, green, magenta, red, blue, black; the bottom row half transparent); a 256 px zone plate minified, where new rings are aliasing; and a 64 px field of hues with corner radii 0, 8 and full, and in grayscale. Images must not bleed colors from the atlas at their edges. SVG text below the grid shows Plex regular, semibold, italic and monospaced Lilex. Below that, only the digits are bold Lilex at 12 and 20 px. The two Å│Å samples must match: Plex lacks │, so the first falls back to Lilex and the second selects it explicitly.",
        540, 560,
        (palette, _) =>
        {
            RenderImage bars = SceneImages.ColorBars(), plate = SceneImages.ZonePlate(), hues = SceneImages.HueField();
            return (_, _) =>
            {
                IIntoElement Image(RenderImage source, float side) => Img(source).Size(Px(side)).FlexNone();
                IIntoElement Hue(string style)
                {
                    Img element = Img(hues).Size(Px(64)).FlexNone();
                    return style switch
                    {
                        "r=8" => element.RoundedLg(),
                        "full" => element.RoundedFull(),
                        "grayscale" => element.Grayscale(true),
                        _ => element,
                    };
                }
                float[] iconSizes = [12, 16, 24, 48];
                (string, IEnumerable<IIntoElement>)[] rows =
                [
                    ("icon 12/16/24/48", iconSizes.Select(side => (IIntoElement)Svg().Data(SceneImages.ArrowSvg).Size(Px(side)).FlexNone().TextColor(palette.Accent))),
                    ("color svg 12/16/24/48", iconSizes.Select(side => (IIntoElement)Svg().Data(SceneImages.ColorSvg).Size(Px(side)).FlexNone().TextColor(palette.Accent))),
                    ("bars 8/16/40/64", new[] { 8f, 16, 40, 64 }.Select(side => Image(bars, side))),
                    ("zone plate 64/48/32/16", new[] { 64f, 48, 32, 16 }.Select(side => Image(plate, side))),
                    ("hues 0/r=8/full/gray", new[] { "0", "r=8", "full", "grayscale" }.Select(Hue)),
                ];
                return SceneRoot(palette, "sprites")
                    .Child(Grid(palette, new Size<Pixels>(80, 80), ["a", "b", "c", "d"], rows))
                    .Child(LabeledRow(palette, "SVG text / fallback", Svg().Data(SceneImages.TextSvg).W(Px(344)).H(Px(40)).TextColor(palette.Text)));
            };
        });

    private static SvgElement Svg() => Elements.Svg();
}
