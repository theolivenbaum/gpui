namespace Gpui.Examples.Text;

/// <summary>Type scale settings shared through a global.</summary>
public sealed record TextContext(float FontSize = 16, float LineHeight = 1.3f, float TypeScale = 1.33f);

public sealed class GlobalTextContext(TextContext context) : IGlobal
{
    public TextContext Value { get; } = context;
}

public readonly record struct SpecimenTheme(Hsla Bg, Hsla Fg)
{
    public static SpecimenTheme Default => new(White(), Black());

    public SpecimenTheme Invert() => new(Fg, Bg);
}

/// <summary>A pangram rendered at a scale of the base font size.</summary>
public sealed record Specimen(ElementId Id, float Scale = 1, TextStyle? TextStyle = null, bool Inverted = false) : IRenderOnce
{
    public const string Pangram = "The quick brown fox jumps over the lazy dog";

    public static Specimen New(int id) => new((ElementId)$"specimen-{id}");

    public Specimen Invert() => this with { Inverted = !Inverted };

    public Specimen WithScale(float scale) => this with { Scale = scale };

    public IIntoElement Render(Window window, App cx)
    {
        Pixels remSize = window.RemSize;
        TextContext globalStyle = cx.Global<GlobalTextContext>().Value;
        float fontSize = globalStyle.FontSize;
        float lineHeight = globalStyle.LineHeight;
        if (TextStyle is { } styleOverride)
        {
            fontSize = styleOverride.FontSize.ToPixels(remSize).Value;
            lineHeight = styleOverride.LineHeight.Kind switch
            {
                DefiniteLengthKind.Absolute => styleOverride.LineHeight.Absolute.ToPixels(remSize).Value,
                DefiniteLengthKind.Fraction => styleOverride.LineHeight.FractionValue,
                DefiniteLengthKind.Calc => styleOverride.LineHeight.ToPixels(styleOverride.FontSize, remSize).Value / fontSize,
            };
        }
        SpecimenTheme theme = Inverted ? SpecimenTheme.Default.Invert() : SpecimenTheme.Default;
        return Div()
            .WithId(Id)
            .Bg(theme.Bg)
            .TextColor(theme.Fg)
            .TextSize(Px(fontSize * Scale))
            .LineHeight(Relative(lineHeight))
            .P(Px(10))
            .Child(Pangram);
    }
}

/// <summary>A grid of characters across scripts, symbols, ligature candidates and emoji.</summary>
public sealed record CharacterGrid(float Scale = 1, bool Inverted = false) : IRenderOnce
{
    private static readonly string[] s_characters =
    [
        "1", "2", "3", "4", "5", "6", "7", "8", "9", "0", "A", "B", "C", "D", "E", "F", "G",
        "H", "I", "J", "K", "L", "M", "N", "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y",
        "Z", "a", "b", "c", "d", "e", "f", "g", "h", "i", "j", "k", "l", "m", "n", "p", "q",
        "r", "s", "t", "u", "v", "w", "x", "y", "z", "ẞ", "ſ", "ß", "ð", "Þ", "þ", "α", "β",
        "Γ", "γ", "Δ", "δ", "η", "θ", "ι", "κ", "Λ", "λ", "μ", "ν", "ξ", "π", "τ", "υ", "φ",
        "χ", "ψ", "∂", "а", "в", "Ж", "ж", "З", "з", "К", "к", "л", "м", "Н", "н", "Р", "р",
        "У", "у", "ф", "ч", "ь", "ы", "Э", "э", "Я", "я", "ij", "öẋ", ".,", "⣝⣑", "~", "*",
        "_", "^", "`", "'", "(", "{", "«", "#", "&", "@", "$", "¢", "%", "|", "?", "¶", "µ",
        "❮", "<=", "!=", "==", "--", "++", "=>", "->", "🏀", "🎊", "😍", "❤️", "👍", "👎",
    ];

    public IIntoElement Render(Window window, App cx)
    {
        SpecimenTheme theme = Inverted ? SpecimenTheme.Default.Invert() : SpecimenTheme.Default;
        const int columns = 20;
        int rows = (s_characters.Length + columns - 1) / columns;
        IEnumerable<IIntoElement> gridRows = Enumerable.Range(0, rows).Select(rowIdx =>
        {
            int startIdx = rowIdx * columns;
            int endIdx = Math.Min(startIdx + columns, s_characters.Length);
            return (IIntoElement)Div()
                .WFull()
                .Flex()
                .FlexRow()
                .Children(Enumerable.Range(startIdx, endIdx - startIdx).Select(i => (IIntoElement)Div()
                    .TextCenter()
                    .Size(Px(62))
                    .Bg(theme.Bg)
                    .TextColor(theme.Fg)
                    .TextSize(Px(24))
                    .LineHeight(Relative(1))
                    .Child(s_characters[i])))
                .When(endIdx - startIdx < columns, d => d.Children(
                    Enumerable.Range(0, columns - (endIdx - startIdx)).Select(_ => (IIntoElement)Div().Flex1())));
        });
        return Div().P4().Gap2().Flex().FlexCol().Children(gridRows);
    }
}

/// <summary>A typography specimen sheet with a font family switcher.</summary>
public sealed class TextExample : IRender<TextExample>
{
    private static readonly string[] s_fontFamilies = ["Lilex", ".SystemUIFont", "Menlo", "Monaco", "Courier New"];

    private int _nextId;

    public string FontFamily { get; private set; } = "Lilex";

    private int NextId() => ++_nextId;

    private static Div Button(string text, Context<TextExample> cx, Action<TextExample, Context<TextExample>> onClick) =>
        Div()
            .WithId(text)
            .FlexNone()
            .Child(text)
            .Bg(Black())
            .TextColor(White())
            .Active(s => s.Opacity(0.8f))
            .Px3()
            .Py1()
            .OnClick(cx.Listener<ClickEvent>((v, _, _, c) => onClick(v, c)));

    public IIntoElement Render(Window window, Context<TextExample> cx)
    {
        TextContext tcx = cx.Global<GlobalTextContext>().Value;
        Colors colors = cx.DefaultColors();
        float typeScale = tcx.TypeScale;
        float stepDown2 = 1f / (typeScale * typeScale);
        float stepDown1 = 1f / typeScale;
        float baseScale = 1f;
        float stepUp1 = baseScale * typeScale;
        float stepUp2 = stepUp1 * typeScale;
        float stepUp3 = stepUp2 * typeScale;
        float stepUp4 = stepUp3 * typeScale;
        float stepUp5 = stepUp4 * typeScale;
        float stepUp6 = stepUp5 * typeScale;

        Div specimens = Div();
        foreach (float scale in (float[])[stepDown2, stepDown1, baseScale, stepUp1, stepUp2, stepUp3, stepUp4, stepUp5, stepUp6])
        {
            specimens = specimens
                .Child(Specimen.New(NextId()).WithScale(scale))
                .Child(Specimen.New(NextId()).WithScale(scale).Invert());
        }

        return Div()
            .FontFamily(FontFamily)
            .SizeFull()
            .Child(
                Div()
                    .Bg(White())
                    .BorderB1()
                    .BorderColor(Black())
                    .P3()
                    .Flex()
                    .Child(Button(FontFamily, cx, (view, c) =>
                    {
                        int idx = Array.IndexOf(s_fontFamilies, view.FontFamily);
                        view.FontFamily = idx >= 0 ? s_fontFamilies[(idx + 1) % s_fontFamilies.Length] : s_fontFamilies[0];
                        c.Notify();
                    })))
            .Child(
                Div()
                    .WithId("text-example")
                    .OverflowYScroll()
                    .OverflowXHidden()
                    .Bg(Rgb(0xffffff))
                    .SizeFull()
                    .Child(
                        Div()
                            .Flex()
                            .FlexCol()
                            .P3()
                            .TextSize(Px(tcx.FontSize))
                            .LineHeight(Relative(tcx.LineHeight))
                            .Children(
                                Div().Child("CJK: 中文「日本語」한글"),
                                Div().Child("Kana: が / か\u3099; Hangul: 각 / \u1100\u1161\u11a8"),
                                Div().Child("Emoji: 😀 ❤️ ❤\ufe0e 👍🏽 🇯🇵 1\ufe0f\u20e3 👩‍💻 👨‍👩‍👧‍👦")))
                    .Child(Div().Child(new CharacterGrid(baseScale)))
                    .Child(specimens))
            .Child(Div().W(Px(240)).HFull().Bg(colors.Container));
    }

    public static void Init(App cx)
    {
        cx.SetMenus(new Menu("GPUI Typography"));
        string lilex = Path.Combine(AppContext.BaseDirectory, "Fonts", "Lilex-Regular.ttf");
        if (File.Exists(lilex))
        {
            cx.TextSystem.AddFonts([File.ReadAllBytes(lilex)]);
        }
        cx.SetGlobal(new GlobalTextContext(new TextContext()));
    }

    public static Entity<TextExample> Build(Window window, App cx) => cx.New(() => new TextExample());

    public static void Launch(App cx)
    {
        Init(cx);
        Task<WindowHandle<TextExample>> opening = cx.OpenWindow(
            new WindowOptions
            {
                Titlebar = new TitlebarOptions("GPUI Typography"),
                WindowBounds = WindowBounds.Windowed(new Bounds<Pixels>(new Point<Pixels>(Px(0), Px(0)), new Size<Pixels>(Px(920), Px(720)))),
            },
            Build);
        _ = cx.Spawn(async acx =>
        {
            await opening;
            acx.Update(app => app.Activate(true));
        });
    }
}
