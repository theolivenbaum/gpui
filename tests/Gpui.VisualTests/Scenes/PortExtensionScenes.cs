using static Gpui.VisualTests.Cells;

namespace Gpui.VisualTests;

/// <summary>
/// Port-only scenes: features GPUI for .NET adds for CSS-parity consumers (TODO.md, "Port-only extensions"). They have
/// no original Rust render.
/// </summary>
public static class PortExtensionScenes
{
    public static SceneSpec PortExtensions() => SceneSpec.Elements(
        "port_extensions",
        "Port-only features, one per cell: per-side border colors (square, then rounded: red top, green right, blue bottom, amber left, meeting on the outer-to-inner corner diagonals); a five-stop linear gradient at 135° and a two-stop-pair hard-stop gradient; a radial gradient (white center through violet to dark) in a circle; text with 2 px letter-spacing; text with a soft offset shadow; a 45 px square rotated 22.5° with a border, a gradient fill and a label that turns with it; a square scaled 1.5x about its center; and two columns of 13 px text at line-height 1.4, rounded (left, 18 px lines) and fractional (right, 18.2 px lines, the last line ending lower). Rotated edges must be smooth.",
        1100, 300,
        (palette, _) => (_, _) =>
        {
            Hsla[] sides = [Rgb(0xe74c3c), Rgb(0x2ecc71), Rgb(0x3498db), Rgb(0xf1c40f)];
            var edges = new Edges<Hsla>(sides[0], sides[1], sides[2], sides[3]);
            LinearColorStop[] rainbow = [new(Rgb(0xff5f6d), 0), new(Rgb(0xffc371), 0.25f), new(Rgb(0x47cf73), 0.5f), new(Rgb(0x3a7bd5), 0.75f), new(Rgb(0x8e44ad), 1)];
            var size = new Size<Pixels>(96, 96);
            string[] columns = ["borders", "rounded", "5 stops", "hard stops", "radial", "spacing", "shadow", "rotate", "scale"];
            IIntoElement[] cells =
            [
                Div().Size(Px(56)).BorderW(Px(8)).BorderColors(edges),
                Div().Size(Px(56)).BorderW(Px(6)).Rounded(Px(16)).BorderColors(edges),
                Div().Size(Px(60)).Bg(Background.LinearGradient(135, rainbow)),
                Div().Size(Px(60)).Rounded(Px(8)).Bg(Background.LinearGradient(90, [new(sides[0], 0), new(sides[0], 0.5f), new(sides[2], 0.5f), new(sides[2], 1)])),
                Div().Size(Px(64)).RoundedFull().Bg(Background.RadialGradient(RadialGradientShape.Circle, RadialGradientExtent.FarthestCorner, [new(Rgb(0xffffff), 0), new(Rgb(0x9b59b6), 0.5f), new(Rgb(0x2c3e50), 1)], 0.35f, 0.35f)),
                Div().TextSize(Px(14)).TextColor(palette.Text).LetterSpacing(Px(2)).Child("Aa Bb"),
                Div().TextSize(Px(20)).TextColor(palette.Text).TextShadow(new TextShadow(palette.Shadow, new Point<Pixels>(2, 2), Px(3))).Child("Shade"),
                Div().Size(Px(45)).Bg(Background.LinearGradient(90, rainbow)).Border2().BorderColor(palette.Text).Rounded(Px(6)).Rotate(new Radians(MathF.PI / 8))
                    .Flex().ItemsCenter().JustifyCenter().TextSize(Px(11)).TextColor(palette.Text).Child("22.5°"),
                Div().Size(Px(36)).Bg(palette.Accent).Rounded(Px(4)).Scale(1.5f).Flex().ItemsCenter().JustifyCenter().TextSize(Px(10)).TextColor(palette.AccentText).Child("1.5x"),
            ];
            Div Lines(LineHeightRounding rounding) => Div().W(Px(120)).TextSize(Px(13)).LineHeight(DefiniteLength.Fraction(1.4f)).LineHeightRounding(rounding)
                .TextColor(palette.Text).Bg(palette.Selection).Child("one two three four five six seven eight nine ten eleven twelve");
            return SceneRoot(palette, "port_extensions")
                .Child(Grid(palette, size, columns, [("port-only", cells)]))
                .Child(LabeledRow(palette, "line height 1.4", Div().Flex().Gap4().ItemsStart().Child(Lines(LineHeightRounding.Snapped)).Child(Lines(LineHeightRounding.Fractional))));
        }).WithVariants(Variants.LightInterface);

    public static SceneSpec PortExtensions2() => SceneSpec.Elements(
        "port_extensions_2",
        "Second round of port-only features. Top row: a CSS grid `120px repeat(auto-fill, minmax(60px, 1fr))` of eight numbered cards (one fixed column then three flexible ones, with a card spanning two columns and a tall one spanning two rows); a scrolled list whose sticky blue header stays at its top over rows 3-6; diagonal 45° repeating stripes (dark 3 px, amber 5 px); a lined-paper box tiled every 12 px; a repeating radial target; and gradient-filled text \"Gradient\" going from red to violet. Bottom row: two translucent blue boxes with an offset black shadow: the left (GPUI) shows the shadow through the box, the right (CSS clip) does not; then two rows of single-letter boxes with 0.4 px letter-spacing, snapped (left, wider, drifting) and fractional (right, shorter, evenly spaced).",
        1100, 330,
        (palette, _) =>
        {
            var columns = GridTrackList.Of(Px(120), GridTrackEntry.Repeat(GridRepetition.AutoFill, GridTrack.MinMax(Px(60), GridTrackBreadth.Fr(1))));
            var scroll = new ScrollHandle();
            LinearColorStop[] stripes = [new(Rgb(0x223344), 0), new(Rgb(0x223344), 3), new(Rgb(0xf1c40f), 3), new(Rgb(0xf1c40f), 8)];
            Background stripe = Background.RepeatingLinearGradient(45, stripes, GradientStopUnits.Pixels);
            Background ruling = Background.LinearGradient(180, [new(Rgb(0x93c5fd), 0), new(Rgb(0x93c5fd), 0.08f), new(Rgb(0xfffbeb), 0.08f), new(Rgb(0xfffbeb), 1)])
                .WithTile(new GradientTile(DefiniteLength.Fraction(1), Px(12), Y: Px(11)));
            Background target = Background.RepeatingRadialGradient(RadialGradientShape.Circle, RadialGradientExtent.ClosestSide,
                [new(Rgb(0xe74c3c), 0), new(Rgb(0xe74c3c), 4), new(Rgb(0xffffff), 4), new(Rgb(0xffffff), 8)], units: GradientStopUnits.Pixels);
            Background text = Background.LinearGradient(90, [new(Rgb(0xe74c3c), 0), new(Rgb(0xf39c12), 0.5f), new(Rgb(0x8e44ad), 1)]);
            return (_, _) =>
            {
                scroll.SetOffset(new Point<Pixels>(0, -50));
                Div Card(int i) => Div().Bg(palette.Surface).Border1().BorderColor(palette.Border).Rounded(Px(4)).P1().TextSize(Px(11)).TextColor(palette.Text).Child($"{i}");
                Div grid = Div().W(Px(320)).Grid().GridTemplateColumns(columns).Gap(Px(4)).GridAutoRows(GridTrackList.Of(Px(26)));
                for (int i = 1; i <= 8; i++)
                {
                    Div card = Card(i);
                    grid.Child(i switch { 2 => card.ColSpan(2), 4 => card.RowSpan(2), _ => card });
                }
                Div list = Div().WithId("sticky-list").W(Px(100)).H(Px(100)).OverflowYScroll().TrackScroll(scroll).Flex().FlexCol().Border1().BorderColor(palette.Border)
                    .Child(Div().H(Px(22)).FlexShrink0().Bg(palette.Accent).TextColor(palette.AccentText).TextSize(Px(11)).Px2().Sticky().Top(Px(0)).Child("Header"));
                for (int i = 1; i <= 10; i++)
                {
                    list.Child(Div().H(Px(20)).FlexShrink0().Px2().TextSize(Px(11)).TextColor(palette.Text).Child($"row {i}"));
                }
                Div Shadowed(BoxShadowClip clip) => Div().Size(Px(56)).Rounded(Px(8)).Bg(((Hsla)Rgb(0x3498db)).Opacity(0.3f))
                    .Shadow(new BoxShadow(((Hsla)Rgb(0x000000)).Opacity(0.6f), new Point<Pixels>(8, 8), Px(4), Px(0), Clip: clip));
                Div Letters(TextWidthRounding rounding)
                {
                    Div row = Div().Flex().FlexRow().TextSize(Px(13)).LetterSpacing(Px(0.4f)).TextColor(palette.Text).TextWidthRounding(rounding);
                    foreach (char c in "letterbyletter")
                    {
                        row.Child(Div().Child(c.ToString()));
                    }
                    return row.Child(Div().W(Px(2)).H(Px(14)).Bg(palette.Tick));
                }
                return SceneRoot(palette, "port_extensions_2")
                    .Child(Div().Flex().Gap4().ItemsStart()
                        .Child(grid)
                        .Child(list)
                        .Child(Div().Size(Px(90)).Bg(stripe))
                        .Child(Div().W(Px(90)).H(Px(96)).Bg(ruling).Border1().BorderColor(palette.Border))
                        .Child(Div().Size(Px(90)).RoundedFull().Bg(target))
                        .Child(Div().TextSize(Px(36)).FontWeight(FontWeight.Bold).TextFill(text).Child("Gradient")))
                    .Child(Div().Flex().Gap4().ItemsCenter()
                        .Child(Shadowed(BoxShadowClip.None))
                        .Child(Shadowed(BoxShadowClip.OutsideBorderBox))
                        .Child(Div().Flex().FlexCol().Gap1().Child(Letters(TextWidthRounding.Snapped)).Child(Letters(TextWidthRounding.Fractional))));
            };
        }).WithVariants(Variants.LightInterface);
}
