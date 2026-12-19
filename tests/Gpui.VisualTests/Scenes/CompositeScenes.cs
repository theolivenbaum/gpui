using System.Globalization;
using static Gpui.VisualTests.Cells;
using static Gpui.VisualTests.SceneRenderer;

namespace Gpui.VisualTests;

/// <summary>Scenes composed of many elements: a mock editor, layout, lists, interaction states and animation (port of <c>scenes/composite.rs</c>).</summary>
public static class CompositeScenes
{
    // ---- kitchen_sink ----------------------------------------------------------------------------

    public static SceneSpec KitchenSink() => new SceneSpec(
        "kitchen_sink",
        "A mock code editor window: a tab bar with the first tab active and a focused search field with a focus ring; a file tree with one selected row; an editor with line numbers, highlighted Rust code, a highlighted current line, a selection and a cursor; a completion popover with a shadow over the code; a scrollbar; a status bar; and a toast in the bottom right corner. The \"modal\" frame dims the window and shows a dialog over it. Check z-order, that clipped text stops at its panel's edge, and that shadows overlap text without hiding it.",
        new Size<Pixels>(960, 600),
        (palette, window, cx) =>
        {
            var sink = new KitchenSinkView(palette);
            Entity<KitchenSinkView> view = cx.New(() => sink);
            window.Focus(sink.Search);
            return view.AsView();
        })
        .WithFrames(
            new Frame("editor", _ => { }),
            new Frame("modal", frame => frame.Update(app => frame.View.Entity.Downcast<KitchenSinkView>().Update(app, (view, vcx) =>
            {
                view.ShowModal = true;
                vcx.Notify();
            }))));

    private static readonly string[] s_code =
    [
        "use std::collections::HashMap;",
        "",
        "/// Counts how often each word appears.",
        "pub fn word_counts(text: &str) -> HashMap<String, usize> {",
        "    let mut counts = HashMap::new();",
        "    for word in text.split_whitespace() {",
        "        *counts.entry(word.to_lowercase()).or_insert(0) += 1;",
        "    }",
        "    counts",
        "}",
        "",
        "fn main() {",
        "    let counts = word_counts(\"the cat and the hat\");",
        "    println!(\"{} distinct words\", counts.len());",
        "    let limit = 42;",
        "}",
    ];

    /// <summary>Syntax highlights for one line of Rust, found with simple rules that are enough for <see cref="s_code"/>.</summary>
    private static List<(Range Range, HighlightStyle Style)> HighlightRust(string line, Palette palette)
    {
        string[] keywords = ["use", "pub", "fn", "let", "mut", "for", "in"];
        Syntax syntax = palette.Syntax;
        HighlightStyle Color(Hsla color) => new(Color: color);
        int comment = line.IndexOf("//", StringComparison.Ordinal);
        if (comment >= 0)
        {
            return [(comment..line.Length, Color(syntax.Comment))];
        }
        var highlights = new List<(Range, HighlightStyle)>();
        int index = 0;
        while (index < line.Length)
        {
            char c = line[index];
            if (c == '"')
            {
                int close = line.IndexOf('"', index + 1);
                int end = close < 0 ? line.Length : close + 1;
                highlights.Add((index..end, Color(syntax.String)));
                index = end;
            }
            else if (char.IsAsciiDigit(c))
            {
                int end = index;
                while (end < line.Length && char.IsAsciiDigit(line[end]))
                {
                    end++;
                }
                highlights.Add((index..end, Color(syntax.Number)));
                index = end;
            }
            else if (char.IsAsciiLetter(c) || c == '_')
            {
                int end = index;
                while (end < line.Length && (char.IsAsciiLetterOrDigit(line[end]) || line[end] == '_'))
                {
                    end++;
                }
                string word = line[index..end];
                string rest = line[end..];
                if (keywords.Contains(word))
                {
                    highlights.Add((index..end, Color(syntax.Keyword)));
                }
                else if (char.IsAsciiLetterUpper(word[0]))
                {
                    highlights.Add((index..end, Color(syntax.TypeName)));
                }
                else if (rest.StartsWith('(') || rest.StartsWith("!(", StringComparison.Ordinal))
                {
                    highlights.Add((index..end, Color(syntax.Function)));
                }
                index = end;
            }
            else
            {
                index++;
            }
        }
        return highlights;
    }

    /// <summary>Splits highlights so that none overlap, combining the styles of overlapping parts.</summary>
    private static List<(Range Range, HighlightStyle Style)> MergeOverlapping(List<(Range Range, HighlightStyle Style)> highlights)
    {
        int[] boundaries = [.. highlights.SelectMany(h => new[] { h.Range.Start.Value, h.Range.End.Value }).Distinct().Order()];
        var merged = new List<(Range, HighlightStyle)>();
        for (int i = 0; i + 1 < boundaries.Length; i++)
        {
            int start = boundaries[i], end = boundaries[i + 1];
            HighlightStyle? style = null;
            foreach ((Range range, HighlightStyle highlight) in highlights)
            {
                if (range.Start.Value <= start && end <= range.End.Value)
                {
                    style = style is { } s ? s.Highlight(highlight) : highlight;
                }
            }
            if (style is { } found)
            {
                merged.Add((start..end, found));
            }
        }
        return merged;
    }

    private sealed class KitchenSinkView(Palette palette) : IRender<KitchenSinkView>
    {
        public FocusHandle Search { get; } = new();

        public bool ShowModal { get; set; }

        public IIntoElement Render(Window window, Context<KitchenSinkView> cx)
        {
            Div root = Div().Relative().SizeFull().Flex().FlexCol()
                .Child(TabBar())
                .Child(Div().Flex().Flex1().MinH0().Child(FileTree(palette)).Child(Editor(palette)))
                .Child(StatusBar(palette))
                .Child(Toast(palette));
            return ShowModal ? root.Child(Modal(palette)) : root;
        }

        private Div TabBar()
        {
            Div Tab(string name, bool active)
            {
                Div tab = Div().Relative().HFull().Px3().Flex().ItemsCenter().BorderR1().BorderColor(palette.Border).Child(name);
                return active
                    ? tab.Bg(palette.Background).Child(Div().Absolute().Top0().Left0().Right0().H(Px(2)).Bg(palette.Accent))
                    : tab.TextColor(palette.MutedText);
            }
            return Div().H(Px(36)).FlexNone().Flex().ItemsCenter().Bg(palette.Surface).BorderB1().BorderColor(palette.Border)
                .Child(Tab("main.rs", true))
                .Child(Tab("lib.rs", false))
                .Child(Tab("Cargo.toml", false))
                .Child(Div().Flex1())
                .Child(Div().WithId("search").TrackFocus(Search).Mr2().W(Px(200)).H(Px(24)).Px2().Flex().ItemsCenter().RoundedMd()
                    .Bg(palette.Background).Border1().BorderColor(palette.Border)
                    .Focus(style => style.Border2().BorderColor(palette.Accent))
                    .TextColor(palette.MutedText).Child("Search files"));
        }
    }

    private static Div FileTree(Palette palette)
    {
        (int Depth, string Name, bool Directory, bool Selected)[] rows =
        [
            (0, "src", true, false),
            (1, "main.rs", false, true),
            (1, "lib.rs", false, false),
            (1, "words", true, false),
            (2, "count.rs", false, false),
            (2, "a_rather_long_file_name_that_gets_clipped.rs", false, false),
            (0, "tests", true, false),
            (0, "Cargo.toml", false, false),
            (0, "README.md", false, false),
        ];
        return Div().W(Px(200)).FlexNone().HFull().OverflowHidden().Bg(palette.Surface).BorderR1().BorderColor(palette.Border).Py1()
            .Children(rows.Select(row =>
            {
                Div line = Div().H(Px(24)).Pl(Px(8 + (14 * row.Depth))).Flex().ItemsCenter().Gap1().WhitespaceNowrap()
                    .Child(Div().Size(Px(12)).FlexNone().Child(Painted((bounds, window, _) =>
                    {
                        if (row.Directory)
                        {
                            Point<Pixels> o = bounds.Origin;
                            window.PaintPath(PathBuilder.Fill().AddPolygon([o + new Point<Pixels>(2, 4), o + new Point<Pixels>(10, 4), o + new Point<Pixels>(6, 9)], true), palette.MutedText);
                        }
                    })))
                    .Child(row.Name);
                return (IIntoElement)(row.Selected ? line.Bg(palette.Selection) : line);
            }));
    }

    private static Div Editor(Palette palette)
    {
        const float lineHeight = 20;
        const int currentLine = 6;
        Div gutter = Div().W(Px(44)).FlexNone().Pr3().TextRight().TextColor(palette.MutedText).Children(Enumerable.Range(1, s_code.Length).Select(number =>
        {
            Div line = Div().H(Px(lineHeight)).Child(number.ToString(CultureInfo.InvariantCulture));
            return (IIntoElement)(number == currentLine + 1 ? line.TextColor(palette.Text) : line);
        }));
        Div lines = Div().Flex1().MinW0().OverflowHidden().Children(s_code.Select((code, index) =>
        {
            List<(Range Range, HighlightStyle Style)> highlights = HighlightRust(code, palette);
            if (index == 4)
            {
                highlights.Add((8..18, new HighlightStyle(BackgroundColor: palette.Selection)));
                highlights = MergeOverlapping([.. highlights.OrderBy(h => h.Range.Start.Value)]);
            }
            Div line = Div().Relative().H(Px(lineHeight)).WhitespaceNowrap().Child(StyledText(code).WithHighlights(highlights));
            return (IIntoElement)(index == currentLine
                ? line.Bg(palette.Surface).Child(Div().Absolute().Top(Px(2)).Left(Px(7.8f * 29)).W(Px(2)).H(Px(lineHeight - 4)).Bg(palette.Accent))
                : line);
        }));
        Div scrollbar = Div().W(Px(12)).FlexNone().HFull().Bg(palette.Surface).BorderL1().BorderColor(palette.Border)
            .Child(Div().Mt(Px(40)).Mx(Px(2)).H(Px(120)).RoundedFull().Bg(palette.Border));
        return Div().Relative().Flex1().MinW0().HFull().Flex().FontFamily(MonoFont).TextSize(Px(13)).LineHeight(Px(lineHeight))
            .Child(Div().Flex().Flex1().MinW0().Pt2().Child(gutter).Child(lines))
            .Child(scrollbar)
            .Child(Completions(palette, new Point<Pixels>(44 + (7.8f * 18), 8 + (lineHeight * 7))));
    }

    private static Div Completions(Palette palette, Point<Pixels> origin)
    {
        (string Name, string Detail, Hsla Color)[] items =
        [
            ("or_insert", "fn(self, V) -> &mut V", palette.Syntax.Function),
            ("or_insert_with", "fn(self, F) -> &mut V", palette.Syntax.Function),
            ("or_default", "fn(self) -> &mut V", palette.Syntax.Function),
            ("key", "fn(&self) -> &K", palette.Syntax.Keyword),
        ];
        return Div().Absolute().Left(origin.X).Top(origin.Y).W(Px(300)).P1().RoundedMd().Bg(palette.Raised).Border1().BorderColor(palette.Border)
            .Shadow(new BoxShadow(palette.Shadow.Opacity(0.5f), new Point<Pixels>(0, 2), Px(4), Px(0)), new BoxShadow(palette.Shadow.Opacity(0.5f), new Point<Pixels>(0, 8), Px(16), Px(0)))
            .Children(items.Select((item, index) =>
            {
                Div row = Div().H(Px(22)).Px1().Flex().ItemsCenter().Gap2().RoundedSm()
                    .Child(Div().Size(Px(10)).FlexNone().RoundedSm().Bg(item.Color))
                    .Child(item.Name)
                    .Child(Div().Flex1())
                    .Child(Div().TextColor(palette.MutedText).TextSize(Px(11)).Child(item.Detail));
                return (IIntoElement)(index == 0 ? row.Bg(palette.Selection) : row);
            }));
    }

    private static Div StatusBar(Palette palette) =>
        Div().H(Px(24)).FlexNone().Px3().Flex().ItemsCenter().Gap4().Bg(palette.Surface).BorderT1().BorderColor(palette.Border)
            .TextSize(Px(11)).TextColor(palette.MutedText)
            .Child("Ln 7, Col 30").Child(Div().Flex1()).Child("UTF-8").Child("Rust");

    private static Div Toast(Palette palette) =>
        Div().Absolute().Right(Px(24)).Bottom(Px(40)).W(Px(220)).P3().Flex().Gap2().ItemsCenter().RoundedLg().Bg(palette.Raised).Border1().BorderColor(palette.Border)
            .Shadow(new BoxShadow(palette.Shadow, new Point<Pixels>(0, 6), Px(18), Px(0)))
            .Child(Div().Size(Px(8)).RoundedFull().Bg(Rgb(0x22c55e)))
            .Child("Saved main.rs");

    private static Div Modal(Palette palette)
    {
        Div Button(string text, bool primary)
        {
            Div button = Div().Px3().Py1().RoundedMd().Border1().BorderColor(palette.Border).Child(text);
            return primary ? button.Bg(palette.Accent).TextColor(palette.AccentText).BorderColor(palette.Accent) : button.Bg(palette.Surface);
        }
        return Div().Absolute().Inset0().Bg(Hsla.Black.Opacity(0.45f)).Flex().ItemsCenter().JustifyCenter().Child(
            Div().W(Px(360)).P4().Flex().FlexCol().Gap3().RoundedLg().Bg(palette.Raised).Border1().BorderColor(palette.Border)
                .Shadow(new BoxShadow(palette.Shadow, new Point<Pixels>(0, 12), Px(32), Px(0)))
                .Child(Div().TextSize(Px(16)).FontWeight(FontWeight.Semibold).Child("Discard changes?"))
                .Child(Div().TextColor(palette.MutedText).Child("main.rs has unsaved changes that will be lost if you close it."))
                .Child(Div().Flex().JustifyEnd().Gap2().Child(Button("Cancel", false)).Child(Button("Discard", true))));
    }

    // ---- layout ----------------------------------------------------------------------------------

    public static SceneSpec Layout() => SceneSpec.Elements(
        "layout",
        "Layout edge cases in labelled cards. A four-column grid where B spans two columns and E two rows; boxes wrapping in a narrow flex container; three boxes justified to the start, center, end, with space between and with space around; growing items limited by min and max widths; and absolutely positioned children at each corner, one overflowing. In the last row, a div, list and uniform list each measure 160 × 64 px inside a 200 px wide parent; their 10% padding must leave identical 20 px gaps on all four sides. A popover anchored past the window's bottom right corner must move inside the window with an 8 px margin.",
        900, 560,
        (palette, _) =>
        {
            var paddedList = new ListState(1, ListAlignment.Top, Px(0));
            return (window, _) =>
            {
                Div Card(string name, IIntoElement content) => Div().Flex().FlexCol().Gap1().Child(Label(palette, name))
                    .Child(Div().W(Px(260)).P1().Bg(palette.Surface).Border1().BorderColor(palette.Border).Child(content));
                Div Item(string name) => Div().H(Px(24)).MinW(Px(24)).Px1().Flex().ItemsCenter().JustifyCenter().RoundedSm()
                    .Bg(palette.Accent).TextColor(palette.AccentText).TextSize(Px(11)).Child(name);
                Div grid = Div().Grid().GridCols(4).Gap1()
                    .Child(Item("A")).Child(Item("B").ColSpan(2)).Child(Item("C")).Child(Item("D")).Child(Item("E").RowSpan(2).HFull())
                    .Child(Item("F")).Child(Item("G")).Child(Item("H")).Child(Item("I")).Child(Item("J"));
                Div wrap = Div().Flex().FlexWrap().Gap1().Children(new[] { ("1", 40f), ("2", 70f), ("3", 30f), ("4", 90f), ("5", 50f), ("6", 60f), ("7", 80f), ("8", 40f) }
                    .Select(i => (IIntoElement)Item(i.Item1).W(Px(i.Item2))));
                (string Name, Func<Div, Div> Justify)[] justifyRows = [("start", r => r.JustifyStart()), ("center", r => r.JustifyCenter()), ("end", r => r.JustifyEnd()), ("between", r => r.JustifyBetween()), ("around", r => r.JustifyAround())];
                Div justify = Div().Flex().FlexCol().Gap1().Children(justifyRows.Select(j => (IIntoElement)j.Justify(Div().Flex().Bg(palette.Background)).Child(Item(j.Name)).Child(Item("·")).Child(Item("·"))));
                Div minMax = Div().Flex().Gap1().Child(Item("grow").FlexGrow()).Child(Item("max 60").FlexGrow().MaxW(Px(60))).Child(Item("min 80").FlexGrow().MinW(Px(80)));
                Div absolute = Div().Relative().H(Px(96))
                    .Child(Item("TL").Absolute().Top0().Left0()).Child(Item("TR").Absolute().Top0().Right0())
                    .Child(Item("BL").Absolute().Bottom0().Left0()).Child(Item("BR+8").Absolute().Bottom(Px(-8)).Right(Px(-8)));
                IIntoElement Padded<T>(T element) where T : IStyled, IIntoElement =>
                    Div().Relative().W(Px(200)).Child(Div().Absolute().W(Px(160)).HFull().Bg(palette.Background)).Child(element.W(Px(160)).H(Px(64)).P(Relative(0.1f)));
                Div Row() => Item("120 × 24").WFull();
                Size<Pixels> viewport = window.ViewportSize;
                Anchored popover = Anchored().Position(new Point<Pixels>(viewport.Width - Px(40), viewport.Height - Px(30))).SnapToWindowWithMargin(Edges<Pixels>.All(Px(8)))
                    .Child(Div().W(Px(160)).P2().RoundedMd().Bg(palette.Raised).Border1().BorderColor(palette.Border)
                        .Shadow(new BoxShadow(palette.Shadow, new Point<Pixels>(0, 4), Px(12), Px(0)))
                        .Child("Anchored popover snapped into the window"));
                return SceneRoot(palette, "layout")
                    .Child(Div().Flex().FlexWrap().Gap4().ItemsStart()
                        .Child(Card("grid", grid)).Child(Card("flex wrap", wrap)).Child(Card("justify", justify))
                        .Child(Card("min / max width", minMax)).Child(Card("absolute", absolute)))
                    .Child(Div().Flex().Gap4()
                        .Child(Card("div · padding 10%", Padded(Div().Child(Row()))))
                        .Child(Card("list · padding 10%", Padded(List(paddedList, (_, _, _) => Row()))))
                        .Child(Card("uniform_list · padding 10%", Padded(UniformList("padded", 1, (range, _, _) => Enumerable.Range(range.Start.Value, range.End.Value - range.Start.Value).Select(_ => (IIntoElement)Row()))))))
                    .Child(popover);
            };
        });

    // ---- lists_scrolled --------------------------------------------------------------------------

    public static SceneSpec ListsScrolled() => SceneSpec.Elements(
        "lists_scrolled",
        "Virtualized lists scrolled into their middle. Left: a uniform list of 1000 rows, 24 px each, scrolled so that row 500 starts 7.5 px above the top edge. Right: a list of 200 rows of varying heights, scrolled to 10.5 px into row 50. Rows cut by the top and bottom edges must be clipped cleanly, row numbers must be consecutive, and the alternating row backgrounds must line up with the row text.",
        620, 400,
        (palette, _) =>
        {
            var uniformHandle = new UniformListScrollHandle();
            uniformHandle.SetOffset(new Point<Pixels>(0, -((500 * 24) + 7.5f)));
            var listState = new ListState(200, ListAlignment.Top, Px(200));
            listState.ScrollTo(new ListOffset(50, Px(10.5f)));
            return (_, _) =>
            {
                Div Row(int index, float height) => Div().WFull().H(Px(height)).Px2().Flex().ItemsCenter().JustifyBetween()
                    .Bg(index % 2 == 0 ? palette.Surface : palette.Background).BorderB1().BorderColor(palette.Border)
                    .Child($"Row {index}")
                    .Child(Div().TextColor(palette.MutedText).FontFamily(MonoFont).Child(height.ToString(CultureInfo.InvariantCulture) + " px"));
                Div Panel(string name, IIntoElement content) => Div().Flex().FlexCol().Gap1().Child(Label(palette, name))
                    .Child(Div().W(Px(270)).H(Px(300)).Border1().BorderColor(palette.Border).Child(content));
                UniformList uniform = UniformList("uniform", 1000, (range, _, _) => Enumerable.Range(range.Start.Value, range.End.Value - range.Start.Value).Select(i => (IIntoElement)Row(i, 24)))
                    .TrackScroll(uniformHandle).SizeFull();
                List variable = List(listState, (index, _, _) => Row(index, 24 + (index % 4 * 12))).SizeFull();
                return SceneRoot(palette, "lists_scrolled").Child(Div().Flex().Gap6().Child(Panel("uniform_list", uniform)).Child(Panel("list", variable)));
            };
        });

    // ---- states ----------------------------------------------------------------------------------

    /// <summary>Where the button that the "states" scene hovers and presses is, in the window.</summary>
    private static readonly Point<Pixels> s_statesButton = new(236, 92);

    public static SceneSpec States() => new SceneSpec(
        "states",
        "Interaction states, one per frame, driven by real mouse and keyboard events. A card holds a button; hovering the button also hovers the card, whose border turns accent and whose \"more\" dot appears. Frames: \"normal\"; \"hover\", the button lighter; \"active\", the mouse pressed on the button, filled with the accent color; and \"focus_visible\", after the mouse is released and moved away and a key is pressed, the text field focused by keyboard, its 2 px border turned accent without moving its text. A disabled button stays the same in every frame.",
        new Size<Pixels>(560, 300),
        (palette, _, cx) => cx.New(() => new StatesView(palette)).AsView())
        .WithFrames(
            new Frame("normal", _ => { }),
            new Frame("hover", frame => frame.MoveMouse(s_statesButton)),
            new Frame("active", frame => frame.MouseDown(s_statesButton)),
            new Frame("focus_visible", frame =>
            {
                frame.MouseUp(s_statesButton);
                frame.MoveMouse(new Point<Pixels>(4, 4));
                frame.PressKey("tab");
                frame.Update(_ => frame.Window.FocusNext());
            }));

    private sealed class StatesView(Palette palette) : IRender<StatesView>
    {
        private readonly FocusHandle _field = new FocusHandle().WithTabIndex(1).WithTabStop(true);

        public IIntoElement Render(Window window, Context<StatesView> cx)
        {
            Div At(float x, float y) => Div().Absolute().Left(Px(x)).Top(Px(y));
            Div RowLabel(float y, string text) => At(16, y).Child(Label(palette, text));
            Div button = Div().WithId("button").W(Px(120)).H(Px(32)).Flex().ItemsCenter().JustifyCenter().RoundedMd().Bg(palette.Surface).Border1().BorderColor(palette.Border)
                .Hover(style => style.Bg(palette.Raised).BorderColor(palette.Accent))
                .Active(style => style.Bg(palette.Accent).TextColor(palette.AccentText))
                .Child("Button");
            Div card = At(160, 60).WithId("card").Group("card").W(Px(240)).H(Px(64)).P4().Flex().ItemsCenter().JustifyBetween().RoundedLg().Border1().BorderColor(palette.Border)
                .GroupHover("card", style => style.BorderColor(palette.Accent))
                .Child(button)
                .Child(Div().Size(Px(10)).RoundedFull().Bg(palette.Accent).Invisible().GroupHover("card", style => style.Visible()));
            Div field = At(160, 148).WithId("field").TrackFocus(_field).W(Px(240)).H(Px(32)).Px2().Flex().ItemsCenter().RoundedMd().Bg(palette.Background).Border2().BorderColor(palette.Border)
                .FocusVisible(style => style.BorderColor(palette.Accent))
                .TextColor(palette.MutedText).Child("Text field");
            Div disabled = At(160, 208).W(Px(120)).H(Px(32)).Flex().ItemsCenter().JustifyCenter().RoundedMd().Bg(palette.Surface).Border1().BorderColor(palette.Border).Opacity(0.5f).Child("Disabled");
            return Div().Relative().SizeFull()
                .Child(SceneRoot(palette, "states"))
                .Child(RowLabel(84, "hover / active")).Child(RowLabel(156, "focus visible")).Child(RowLabel(216, "disabled"))
                .Child(card).Child(field).Child(disabled);
        }
    }

    // ---- animation_frames ------------------------------------------------------------------------

    public static SceneSpec AnimationFrames() => SceneSpec.Elements(
        "animation_frames",
        "Animations captured at 0, 250, 500 and 1000 ms of a one second animation, with the clock advanced by the test scheduler. Rows: a box moving 300 px right with ease-in-out easing (at 250 ms it has moved less than a quarter of the way, at 500 ms exactly half); a box fading in from transparent; a box growing from 20 to 120 px wide; and an arrow turning clockwise a full circle, pointing right, down, left and right again in the four frames. At 1000 ms every animation is at its end state.",
        560, 300,
        (palette, _) => (_, _) =>
        {
            TimeSpan duration = TimeSpan.FromSeconds(1);
            Div Track(string name, IIntoElement content) => Div().Flex().ItemsCenter().Gap2()
                .Child(Div().W(Px(80)).FlexNone().Child(Label(palette, name)))
                .Child(Div().Relative().W(Px(400)).H(Px(40)).Bg(palette.Surface).Child(content));
            Div Block() => Div().Absolute().Top(Px(8)).H(Px(24)).Bg(palette.Accent);
            return SceneRoot(palette, "animation_frames")
                .Child(Track("move", Block().W(Px(24)).WithAnimation("move", new Animation(duration).WithEasing(Easing.EaseInOut), (block, delta) => block.Left(Px(8 + (300 * delta))))))
                .Child(Track("fade", Block().Left(Px(8)).W(Px(120)).WithAnimation("fade", new Animation(duration), (block, delta) => block.Opacity(delta))))
                .Child(Track("grow", Block().Left(Px(8)).WithAnimation("grow", new Animation(duration), (block, delta) => block.W(Px(20 + (100 * delta))))))
                .Child(Track("rotate", Div().Absolute().Left(Px(8)).Top(Px(4)).Child(Elements.Svg().Data(SceneImages.PointerSvg).Size(Px(32)).TextColor(palette.Accent)
                    .WithAnimation("rotate", new Animation(duration), (icon, delta) => icon.WithTransformation(Transformation.Rotation(Percentage(delta)))))));
        })
        .WithFrames(
            new Frame("0ms", _ => { }),
            new Frame("250ms", frame => frame.AdvanceClock(TimeSpan.FromMilliseconds(250))),
            new Frame("500ms", frame => frame.AdvanceClock(TimeSpan.FromMilliseconds(250))),
            new Frame("1000ms", frame => frame.AdvanceClock(TimeSpan.FromMilliseconds(500))));
}
