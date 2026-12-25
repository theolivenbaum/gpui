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
    public static SceneSpec PortExtensions3() => SceneSpec.Elements(
        "port_extensions_3",
        "Third round of port-only features. Top row, wrapping in 90 px boxes: \"Supercalifragilistic word\" broken mid-word (GPUI) and overflowing its box whole (CSS overflow-wrap: normal); \"auto\u00adma\u00adtion\" text with soft hyphens in 56 px boxes, invisible at the break (GPUI) and shown as a hyphen (CSS); and (default, UAX #14 as Rust) \"--tss-sidebar-label-fade\" broken after its hyphens. Middle row (shadow spread changes corner radii as CSS does, GPUI since #928): a 30 px circle with an 8 px spread ring, circular; a 30 px square with an inset shadow (blur 10 px, spread -4 px) whose square corners stay square; a 4 px-radius square with a 12 px spread, larger rounded corners; the circle with the same inset shadow, round; two icon-only buttons with aspect-ratio 1 around a 24 × 10 icon, the first 18 px tall (Taffy) and the second square. Bottom row: a 240 px track with a bar of calc(100% - 40px) and a marker at left calc(50% - 6px), top calc(100% - 6px), centred on the bottom edge; a label translated (-50%, 0) from the middle of a 160 px box, centred over a tick; and a box translated (50%, 25%) of its size from its dashed-outline layout position.",
        1100, 330,
        (palette, _) => (_, _) =>
        {
            Div Box(float width) => Div().W(Px(width)).TextSize(Px(12)).TextColor(palette.Text).Bg(palette.Selection).Border1().BorderColor(palette.Border);
            Div Ring(float size, float radius, float spread, float blur = 0, bool inset = false) => Div().Size(Px(size)).Rounded(Px(radius)).Bg(palette.Accent)
                .Shadow(new BoxShadow(((Hsla)Rgb(0xe67e22)).Opacity(0.8f), default, Px(blur), Px(spread), inset));
            Div Button(AspectRatioTransfer transfer) => Div().Flex().ItemsCenter().JustifyCenter().P(Px(4)).Rounded(Px(4)).Bg(palette.Surface).Border1().BorderColor(palette.Border)
                .AspectRatio(1).AspectRatioTransfer(transfer).Child(Div().W(Px(24)).H(Px(10)).Rounded(Px(2)).Bg(palette.Accent));
            return SceneRoot(palette, "port_extensions_3")
                .Child(Div().Flex().Gap4().ItemsStart()
                    .Child(Box(90).Child("Supercalifragilistic word"))
                    .Child(Box(90).OverflowWrap(OverflowWrap.Normal).Child("Supercalifragilistic word"))
                    .Child(Box(56).Child("auto\u00adma\u00adtion auto\u00adma\u00adtion"))
                    .Child(Box(56).SoftHyphens(SoftHyphens.ShownAtBreaks).Child("auto\u00adma\u00adtion auto\u00adma\u00adtion"))
                    .Child(Box(110).Child("--tss-sidebar-label-fade")))
                .Child(Div().Flex().Gap(Px(36)).ItemsCenter().Px(Px(12)).H(Px(70))
                    .Child(Ring(30, 15, 8))
                    .Child(Ring(30, 0, -4, blur: 10, inset: true))
                    .Child(Ring(30, 4, 12))
                    .Child(Ring(30, 15, -4, blur: 10, inset: true))
                    .Child(Div().Flex().Gap4().ItemsStart().Child(Button(AspectRatioTransfer.DefiniteSizes)).Child(Button(AspectRatioTransfer.AnySize))))
                .Child(Div().Flex().Gap(Px(24)).ItemsStart()
                    .Child(Div().Relative().W(Px(240)).H(Px(30)).Bg(palette.Surface).Border1().BorderColor(palette.Border)
                        .Child(Div().W(Length.Calc(1f, Px(-40))).H(Px(10)).Bg(palette.Accent))
                        .Child(Div().Absolute().Left(Length.Calc(0.5f, Px(-6))).Top(Length.Calc(1f, Px(-6))).Size(Px(12)).RoundedFull().Bg(Rgb(0xe74c3c))))
                    .Child(Div().Relative().W(Px(160)).H(Px(40)).Bg(palette.Surface).Border1().BorderColor(palette.Border)
                        .Child(Div().Absolute().Left(Length.Relative(0.5f)).Top(Px(0)).W(Px(1)).H(Px(10)).Bg(palette.Tick))
                        .Child(Div().Absolute().Left(Length.Relative(0.5f)).Top(Px(12)).TranslatePercent(-0.5f, 0).Px2().Rounded(Px(3)).Bg(palette.Accent)
                            .TextSize(Px(11)).TextColor(palette.AccentText).Child("centred")))
                    .Child(Div().Relative().W(Px(120)).H(Px(60))
                        .Child(Div().Absolute().Left(Px(10)).Top(Px(10)).W(Px(40)).H(Px(20)).Border1().BorderDashed().BorderColor(palette.Tick))
                        .Child(Div().Absolute().Left(Px(10)).Top(Px(10)).W(Px(40)).H(Px(20)).Bg(palette.Accent).TranslatePercent(0.5f, 0.25f))));
        }).WithVariants(Variants.LightInterface);

    public static SceneSpec PortExtensions4() => SceneSpec.Elements(
        "port_extensions_4",
        "Fourth round of port-only features. Top row, wrapping text that overflows instead of breaking words (CSS overflow-wrap: normal): \"mount/removal back/forward\" in 56 px boxes, broken after the slashes at UAX #14 opportunities (GPUI), then whole words overflowing with LineBreakRules.Css (Chromium); \"random 5-10 seconds\" in 64 px boxes, 5-10 kept together (GPUI, UAX #14 LB25), then broken after the hyphen (Chromium); and a \"List view\" label with fractional text width stretched in a content-sized column, on one line (it used to wrap \"view\" because the box got its width back a few ulps short). Middle rows, Zeitung Serif \"Hamburgefonstiv\" at 9, 13, 20 and 36 px: first with opsz at its default 20 (GPUI), then with FontOpticalSizing.Auto (opsz = the size: wider and looser at 9 and 13 px, the same at 20 px, tighter with finer serifs at 36 px), then at 13 px with FontVariations opsz 60 and opsz 8. Bottom row, three lines of Literata 14 px with a 1.4 line height (fractional) over 1 px rules at Chromium's baselines (15, 34.59, 54.19 px from the top): with GPUI's centred metrics the glyphs stand a pixel low, over the rules; with BaselineMetrics.Css they stand on them.",
        1100, 400,
        (palette, _) => (_, _) =>
        {
            Div Box(float width) => Div().W(Px(width)).TextSize(Px(12)).TextColor(palette.Text).Bg(palette.Selection).Border1().BorderColor(palette.Border)
                .OverflowWrap(OverflowWrap.Normal);
            Div Specimen(float size, FontOpticalSizing sizing, params (string Tag, float Value)[] variations)
            {
                Div text = Div().FontFamily("Zeitung Serif").TextSize(Px(size)).TextColor(palette.Text).FontOpticalSizing(sizing).Child("Hamburgefonstiv");
                return variations.Length > 0 ? text.FontVariations(variations) : text;
            }
            Div Specimens(FontOpticalSizing sizing) => Div().Flex().Gap4().ItemsBaseline()
                .Child(Specimen(9, sizing)).Child(Specimen(13, sizing)).Child(Specimen(20, sizing)).Child(Specimen(36, sizing));
            Div Baselines(BaselineMetrics metrics)
            {
                Div block = Div().Relative().W(Px(150)).Bg(palette.Surface);
                foreach (float baseline in new[] { 15f, 34.59375f, 54.1875f })
                {
                    block = block.Child(Div().Absolute().Left(Px(0)).Top(Px(baseline)).W(Px(150)).H(Px(1)).Bg(Rgb(0xe74c3c)));
                }
                return block.Child(Div().FontFamily("Literata").TextSize(Px(14)).LineHeight(DefiniteLength.Fraction(1.4f)).FractionalLineHeight()
                    .BaselineMetrics(metrics).TextColor(palette.Text).Child("Baseline Hxg\nHamburg xyz\nTypography"));
            }
            return SceneRoot(palette, "port_extensions_4")
                .Child(Div().Flex().Gap(Px(56)).ItemsStart()
                    .Child(Box(56).Child("mount/removal back/forward"))
                    .Child(Box(56).LineBreakRules(LineBreakRules.Css).Child("mount/removal back/forward"))
                    .Child(Box(64).Child("random 5-10 seconds"))
                    .Child(Box(64).LineBreakRules(LineBreakRules.Css).Child("random 5-10 seconds"))
                    .Child(Div().Flex().FlexCol().ItemsStart().Child(Div().Flex().FlexCol()
                        .Child(Div().Px(Px(8)).Border1().BorderColor(palette.Border).Bg(palette.Selection).TextColor(palette.Text).TextSize(Px(12.75f))
                            .FractionalTextWidth().Child("List view")))))
                .Child(Specimens(FontOpticalSizing.None))
                .Child(Specimens(FontOpticalSizing.Auto))
                .Child(Div().Flex().Gap4().ItemsBaseline().Child(Specimen(13, FontOpticalSizing.Auto, ("opsz", 60))).Child(Specimen(13, FontOpticalSizing.Auto, ("opsz", 8))))
                .Child(Div().Flex().Gap4().ItemsStart().Child(Baselines(BaselineMetrics.Exact)).Child(Baselines(BaselineMetrics.Css)));
        }).WithVariants(Variants.LightInterface);
}
