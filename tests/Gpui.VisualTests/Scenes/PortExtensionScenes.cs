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
}
