using System.Globalization;
using static Gpui.VisualTests.Cells;
using static Gpui.VisualTests.SceneRenderer;

namespace Gpui.VisualTests;

/// <summary>Scenes of text: sizes, contrast, positioning, shaping, wrapping and decorations (port of <c>scenes/text.rs</c>).</summary>
public static class TextScenes
{
    /// <summary>The bundled font family whose glyphs for "A" and "m" are color glyphs. It has no other glyphs.</summary>
    private const string ColorFont = "GpuiTestColor";

    /// <summary>The bundled font family whose Bold face covers "m" and "x", and Regular face only "m".</summary>
    private const string FallbackFont = "GpuiTestFallback";

    private static string F(float value) => value.ToString(CultureInfo.InvariantCulture);

    private static Font WithFallbacks(string family, params string[] fallbacks) => Font.Create(family) with { Fallbacks = SceneRenderer.Fallbacks(fallbacks) };

    /// <summary>Text in scripts IBM Plex Sans lacks, drawn by the bundled Noto fonts.</summary>
    public static readonly (string Name, string Sample)[] ScriptSamples =
    [
        ("Hebrew, RTL", "שלום עולם"),
        ("Arabic, joined", "مرحبا بالعالم"),
        ("Arabic, isolated", "م ر ح ب ا"),
        ("RTL with Latin", "Hello שלום 123 world"),
        ("Arabic with digits", "العدد 42 مكتوب"),
        ("Devanagari", "नमस्ते दुनिया"),
        ("Chinese", "你好，世界。排版测试"),
        ("Japanese", "こんにちは、世界。カタカナと漢字"),
        ("Korean", "안녕하세요, 세계"),
        ("CJK with Latin", "GPUI 渲染测试 Rendering テスト 123"),
    ];

    public static readonly (string Name, string Sample)[] WrappedScriptSamples =
    [
        ("Chinese, wrapped", "这是一段用于测试自动换行的中文文本，每个汉字之间都可以断行。"),
        ("Arabic, wrapped", "هذا نص عربي طويل لاختبار التفاف الأسطر من اليمين إلى اليسار"),
    ];

    public static SceneSpec TextScripts() => SceneSpec.Elements(
        "text_scripts",
        "Text in scripts beyond Latin, drawn by the bundled Noto fonts through font fallback from IBM Plex Sans, at 20 px. Hebrew and Arabic read right to left with Arabic letters joined; Latin words and digits inside right-to-left text keep their order; Devanagari vowel signs attach to their consonants. This port doesn't download Rust's 16 MB Noto Sans CJK font, so Chinese, Japanese and Korean show as .notdef boxes, like the Private Use Area characters in the last row, which no bundled font covers. The Arabic paragraph wraps in visual order and lands off its box: the port wraps right-to-left lines incorrectly (see TODO.md, Text).",
        760, 620,
        (palette, _) => (_, _) => SceneRoot(palette, "text_scripts").Gap2()
            .Children(ScriptSamples.Select(s => (IIntoElement)LabeledRow(palette, s.Name, Div().TextSize(Px(20)).Child(s.Sample))))
            .Child(LabeledRow(palette, "wrapped", Div().Flex().Gap4().ItemsStart().Children(WrappedScriptSamples.Select(s =>
                (IIntoElement)Div().W(Px(200)).P1().Bg(palette.Surface).TextSize(Px(16)).Child(s.Sample)))))
            .Child(LabeledRow(palette, "not covered", Div().TextSize(Px(20)).Child("private use \uE000\uE001, \U000F0000\U000F0001"))));

    public static SceneSpec TextSizes() => SceneSpec.Elements(
        "text_sizes",
        "The same sample, \"Hxbg 0Oo1lI\", at sizes from 8 to 48 px (rows) in four faces of the bundled fonts (columns): IBM Plex Sans Regular, IBM Plex Sans SemiBold Italic, Lilex Regular and Lilex Bold. Sizes, weights, slants and spacing must match the faces.",
        1600, 620,
        (palette, _) => (_, _) =>
        {
            (string Name, Font Font)[] faces =
            [
                ("Plex Regular", Face(UiFont, FontWeight.Normal, FontStyle.Normal)),
                ("Plex SemiBold Italic", Face(UiFont, FontWeight.Semibold, FontStyle.Italic)),
                ("Lilex Regular", Face(MonoFont, FontWeight.Normal, FontStyle.Normal)),
                ("Lilex Bold", Face(MonoFont, FontWeight.Bold, FontStyle.Normal)),
            ];
            const float columnWidth = 350;
            return SceneRoot(palette, "text_sizes").Gap2()
                .Child(HeaderRow(palette, faces.Select(f => f.Name), columnWidth))
                .Children(new[] { 8f, 9, 10, 11, 12, 13, 14, 16, 20, 32, 48 }.Select(size => (IIntoElement)LabeledRow(palette, $"{F(size)} px",
                    Div().Flex().Gap4().Children(faces.Select(face => (IIntoElement)Div().W(Px(columnWidth)).FlexNone().WhitespaceNowrap()
                        .WithFont(face.Font).TextSize(Px(size)).Child("Hxbg 0Oo1lI"))))));
        });

    public static SceneSpec TextContrast() => SceneSpec.Elements(
        "text_contrast",
        "A sentence in foreground colors from full contrast to low contrast against the backdrop (rows), at 11, 13 and 16 px in IBM Plex Sans and 13 px in Lilex (columns). The last rows draw colored text and text on an accent background. Each row must be lighter or heavier than the next in order, and no text may vanish or show colored fringes on the dark backdrop.",
        1040, 360,
        (palette, _) => (_, _) =>
        {
            uint[] grays = palette.Backdrop switch
            {
                Backdrop.Light => [0x000000, 0x333333, 0x555555, 0x777777, 0x999999],
                Backdrop.Dark => [0xffffff, 0xcccccc, 0xaaaaaa, 0x888888, 0x666666],
            };
            uint red = palette.Backdrop switch
            {
                Backdrop.Light => 0xdc2626,
                Backdrop.Dark => 0xf87171,
            };
            var colors = grays.Select(g => ($"#{g:x6}", (Hsla)Rgb(g), (Hsla?)null)).ToList();
            colors.Add(("accent", palette.Accent, null));
            colors.Add(($"#{red:x6}", Rgb(red), null));
            colors.Add(("on accent", palette.AccentText, palette.Accent));
            (string Name, string Family, float Size, string Sample)[] columns =
            [
                ("Plex 11", UiFont, 11, "The quick brown fox jumps over"),
                ("Plex 13", UiFont, 13, "The quick brown fox jumps over"),
                ("Plex 16", UiFont, 16, "The quick brown fox jumps"),
                ("Lilex 13", MonoFont, 13, "fn main() { let x = 1; }"),
            ];
            const float columnWidth = 210;
            return SceneRoot(palette, "text_contrast").Gap2()
                .Child(HeaderRow(palette, columns.Select(c => c.Name), columnWidth))
                .Children(colors.Select(row => (IIntoElement)LabeledRow(palette, row.Item1, Div().Flex().Gap4().Children(columns.Select(column =>
                {
                    Div cell = Div().W(Px(columnWidth)).FlexNone().Px1().Py0p5().LineHeight(Px(24)).WhitespaceNowrap().OverflowHidden()
                        .FontFamily(column.Family).TextSize(Px(column.Size)).TextColor(row.Item2).Child(column.Sample);
                    return (IIntoElement)(row.Item3 is { } background ? cell.Bg(background) : cell);
                })))));
        });

    public static SceneSpec TextSubpixel() => SceneSpec.Elements(
        "text_subpixel",
        "The word \"illusion|\" placed at fractional horizontal offsets from 4 px right of a one device pixel wide reference line (rows: 0 to 0.875 px in eighths), in IBM Plex Sans and Lilex at 13 px. Text systems that position glyphs at subpixel offsets move the word smoothly from row to row. Every row must show the same glyph shapes and spacing.",
        560, 440,
        (palette, _) => (_, _) =>
        {
            float[] offsets = [0, 0.125f, 0.25f, 0.375f, 0.5f, 0.625f, 0.75f, 0.875f];
            return SceneRoot(palette, "text_subpixel").Gap2()
                .Child(HeaderRow(palette, ["Plex 13", "Lilex 13"], 160))
                .Children(offsets.Select(offset => (IIntoElement)LabeledRow(palette, "+" + F(offset), Div().Flex().Gap4().Children(new[] { UiFont, MonoFont }.Select(family =>
                    (IIntoElement)Div().Relative().W(Px(160)).H(Px(36)).FlexNone().Bg(palette.Surface)
                        .Child(Div().Absolute().Left(Px(8)).Top0().HFull().W(Px(1)).Child(Painted((bounds, window, _) =>
                            window.PaintQuad(PaintQuad.Fill(new Bounds<Pixels>(bounds.Origin, new Size<Pixels>(Px(1f / window.ScaleFactor), bounds.Size.Height)), palette.Tick)))))
                        .Child(Div().Absolute().Left(Px(12 + offset)).Top(Px(8)).FontFamily(family).TextSize(Px(13)).WhitespaceNowrap().Child("illusion|")))))));
        });

    public static SceneSpec TextBaselines() => SceneSpec.Elements(
        "text_baselines",
        "Text of mixed sizes and fonts in one row: 10 px Plex, 16 px Lilex, 32 px Plex SemiBold, 20 px Plex Italic, then a 24 px box. Rows set the cross-axis alignment: with baseline alignment the text shares one baseline; with start, center and end the items' tops, centers or bottoms line up. Below, a paragraph wraps at a fixed width with line heights of 1, 1.25, 1.5, 2 and 24 px.",
        980, 560,
        (palette, _) => (_, _) =>
        {
            IIntoElement[] Items() =>
            [
                Div().FontFamily(UiFont).TextSize(Px(10)).Child("Small"),
                Div().FontFamily(MonoFont).TextSize(Px(16)).Child("Mono"),
                Div().FontFamily(UiFont).FontWeight(FontWeight.Semibold).TextSize(Px(32)).Child("Large"),
                Div().FontFamily(UiFont).Italic().TextSize(Px(20)).Child("Italic"),
                Div().Size(Px(24)).Bg(palette.Accent),
            ];
            (string Name, Func<Div, Div> Align)[] alignments = [("baseline", r => r.ItemsBaseline()), ("start", r => r.ItemsStart()), ("center", r => r.ItemsCenter()), ("end", r => r.ItemsEnd())];
            (string Name, DefiniteLength Height)[] lineHeights = [("1", Relative(1)), ("1.25", Relative(1.25f)), ("1.5", Relative(1.5f)), ("2", Relative(2)), ("24 px", Px(24))];
            return SceneRoot(palette, "text_baselines")
                .Children(alignments.Select(a => (IIntoElement)LabeledRow(palette, a.Name, a.Align(Div().Flex().Gap3().Bg(palette.Surface).Px2()).Children(Items()))))
                .Child(LabeledRow(palette, "line height", Div().Flex().Gap3().ItemsStart().Children(lineHeights.Select(lh => (IIntoElement)Div().Flex().FlexCol().Gap1()
                    .Child(Label(palette, lh.Name))
                    .Child(Div().W(Px(110)).Bg(palette.Surface).TextSize(Px(13)).LineHeight(lh.Height).Child("Wrapping text across three short lines here"))))));
        });

    public static SceneSpec TextShaping() => SceneSpec.Elements(
        "text_shaping",
        "Shaping features with the bundled fonts. Rows: Lilex programming ligatures; the same with ligature features off (this port's font API passes no features, so it matches the first row); GpuiTestColor, whose \"A\" is a red color glyph and whose \"m\" is blank, with \"b\" falling back to Lilex (color glyphs are not drawn in color yet); GpuiTestColor falling back to GpuiTestFallback, whose Bold face alone has an \"x\"; combining accents next to the same letters precomposed, which must look identical; kerning pairs in IBM Plex Sans; and one line mixing fonts, weights and slants, whose runs must share a baseline.",
        900, 520,
        (palette, _) => (_, _) =>
        {
            const string ligatures = "=> != === -> <= >= :: |> www <!-- -->";
            Font noLigatures = Font.Create(MonoFont) with { Features = new FontFeatures([("calt", 0), ("liga", 0)]) };
            (string Name, IIntoElement Element)[] rows =
            [
                ("ligatures", Div().FontFamily(MonoFont).TextSize(Px(18)).Child(ligatures)),
                ("ligatures off", Div().WithFont(noLigatures).TextSize(Px(18)).Child(ligatures)),
                ("color glyphs", Div().Flex().Gap4().ItemsBaseline().Children(new[] { 16f, 32, 48 }.Select(size =>
                    (IIntoElement)Div().WithFont(WithFallbacks(ColorFont, MonoFont)).TextSize(Px(size)).Child("AmbAm")))),
                ("face fallback", Div().Flex().Gap4().Children(new[] { FontWeight.Normal, FontWeight.Bold }.Select(weight =>
                    (IIntoElement)Div().WithFont(WithFallbacks(ColorFont, FallbackFont) with { Weight = weight }).TextSize(Px(32)).Child("Amxm")))),
                ("combining marks", Div().Flex().Gap6().TextSize(Px(24)).Child("e\u0301 n\u0303 a\u0308 o\u0302\u0323").Child("é ñ ä ộ")),
                ("kerning", Div().TextSize(Px(28)).Child("AVATAR Ty To Wa LT P.")),
                ("mixed runs", MixedRuns(palette)),
            ];
            return SceneRoot(palette, "text_shaping").Children(rows.Select(r => (IIntoElement)LabeledRow(palette, r.Name, r.Element)));
        });

    private static Div MixedRuns(Palette palette)
    {
        (string Text, string Family, FontWeight Weight, FontStyle Style)[] runs =
        [
            ("Plex ", UiFont, FontWeight.Normal, FontStyle.Normal),
            ("Lilex ", MonoFont, FontWeight.Normal, FontStyle.Normal),
            ("bold ", UiFont, FontWeight.Bold, FontStyle.Normal),
            ("italic", MonoFont, FontWeight.Normal, FontStyle.Italic),
        ];
        string text = string.Concat(runs.Select(r => r.Text));
        int start = 0;
        var highlights = new List<(Range, HighlightStyle)>();
        foreach ((string runText, string family, FontWeight weight, FontStyle style) in runs)
        {
            highlights.Add((start..(start + runText.Length), new HighlightStyle(Color: family == MonoFont ? palette.Accent : null, FontWeight: weight, FontStyle: style)));
            start += runText.Length;
        }
        return Div().TextSize(Px(20)).Child(StyledText(text).WithHighlights(highlights));
    }

    public static SceneSpec TextWrap() => SceneSpec.Elements(
        "text_wrap",
        "Text in 180 px boxes. Cards: a paragraph wrapping at word boundaries; a word longer than the box, which must break inside the word; truncation with an ellipsis at the end, at the start and in the middle (the port has no middle truncation, so that card clips); two lines clamped with an ellipsis; a line that doesn't wrap and is clipped; tab stops in Lilex; a selection highlight across a line break; and right and center alignment.",
        860, 472,
        (palette, _) => (_, _) =>
        {
            const string paragraph = "The quick brown fox jumps over the lazy dog near the riverbank.";
            Div Card(string name, IIntoElement content) => Div().Flex().FlexCol().Gap1().Child(Label(palette, name))
                .Child(Div().W(Px(180)).P1().Bg(palette.Surface).Border1().BorderColor(palette.Border).Child(content));
            const string selection = "Select across the line break here";
            IIntoElement[] cards =
            [
                Card("wrap", Div().Child(paragraph)),
                Card("long word", Div().Child("Supercalifragilisticexpialidocious_and_even_longer")),
                Card("ellipsis end", Div().Truncate().Child(paragraph)),
                Card("ellipsis start", Div().WhitespaceNowrap().OverflowHidden().TextEllipsisStart().Child(paragraph)),
                Card("ellipsis middle", Div().WhitespaceNowrap().OverflowHidden().Child(paragraph)),
                Card("clamp 2 lines", Div().LineClamp(2).TextEllipsis().Child(paragraph)),
                Card("nowrap, clipped", Div().WhitespaceNowrap().OverflowHidden().Child(paragraph)),
                Card("tab stops", Div().FontFamily(MonoFont).Child("a\tbb\tccc\nddd\te\tf\n\tindented")),
                Card("selection", Div().Child(StyledText(selection).WithHighlights([(7..31, new HighlightStyle(BackgroundColor: palette.Selection))]))),
                Card("right aligned", Div().TextRight().Child(paragraph)),
                Card("centered", Div().TextCenter().Child(paragraph)),
            ];
            return SceneRoot(palette, "text_wrap").Child(Div().Flex().FlexWrap().Gap4().ItemsStart().Children(cards));
        });

    public static SceneSpec TextDecorations() => SceneSpec.Elements(
        "text_decorations",
        "Decorations on text at 13 and 20 px (columns). Rows: a solid underline; a 2 px wavy underline in red; a strikethrough; background highlights over parts of a line that change color and weight inside the highlight, which must be one continuous highlight per range; an underline spanning a change to bold, which must be one continuous line; and a background behind a whole element's text.",
        980, 400,
        (palette, _) => (_, _) =>
        {
            (string Name, Func<Div, float, IIntoElement> Decorate)[] rows =
            [
                ("underline", (cell, _) => cell.Underline().Child("Typography quickly jumps")),
                ("wavy underline", (cell, _) => cell.Underline().TextDecorationWavy().TextDecoration2().TextDecorationColor(Rgb(0xef4444)).Child("Typography quickly jumps")),
                ("strikethrough", (cell, _) => cell.LineThrough().Child("Typography quickly jumps")),
                ("highlights across runs", (cell, _) =>
                {
                    const string code = "let value = compute(input, 42);";
                    return cell.FontFamily(MonoFont).Child(StyledText(code).WithHighlights(CodeHighlights(palette)));
                }),
                ("underline across runs", (cell, size) =>
                {
                    var underline = new UnderlineStyle(Px(MathF.Round(size / 13)), palette.Accent, false);
                    return cell.Child(StyledText("plain then bold text").WithHighlights([(0..11, new HighlightStyle(Underline: underline)), (11..20, new HighlightStyle(Underline: underline, FontWeight: FontWeight.Bold))]));
                }),
                ("text background", (cell, _) => cell.TextBg(palette.Selection).Child("Typography quickly jumps")),
            ];
            const float columnWidth = 380;
            return SceneRoot(palette, "text_decorations").Gap4()
                .Child(HeaderRow(palette, ["13 px", "20 px"], columnWidth))
                .Children(rows.Select(row => (IIntoElement)LabeledRow(palette, row.Name, Div().Flex().Gap4().Children(new[] { 13f, 20f }.Select(size =>
                    row.Decorate(Div().W(Px(columnWidth)).FlexNone().WhitespaceNowrap().TextSize(Px(size)), size))))));
        });

    private static List<(Range, HighlightStyle)> CodeHighlights(Palette palette)
    {
        Syntax syntax = palette.Syntax;
        return
        [
            (0..3, new HighlightStyle(Color: syntax.Keyword)),
            (4..9, new HighlightStyle(BackgroundColor: palette.Selection)),
            (12..19, new HighlightStyle(Color: syntax.Function, FontWeight: FontWeight.Bold, BackgroundColor: palette.Selection)),
            (19..25, new HighlightStyle(BackgroundColor: palette.Selection)),
            (27..29, new HighlightStyle(Color: syntax.Number)),
        ];
    }
}
