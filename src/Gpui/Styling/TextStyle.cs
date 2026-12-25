namespace Gpui;

/// <summary>OpenType feature settings, e.g. <c>("calt", 0)</c>.</summary>
public sealed record FontFeatures(IReadOnlyList<(string Tag, uint Value)> Settings)
{
    public static readonly FontFeatures Default = new([]);
}

/// <summary>
/// Port-only: variable font axis values, as CSS <c>font-variation-settings</c> (e.g. <c>("opsz", 14), ("wght", 450)</c>):
/// four-character OpenType axis tags. Applied after the weight's <c>wght</c> and automatic optical sizing, so they win
/// over both; axes the font lacks are ignored and values are clamped to the axis range. Compared by value.
/// </summary>
public sealed class FontVariations : IEquatable<FontVariations>
{
    public FontVariations(IReadOnlyList<(string Tag, float Value)> settings)
    {
        foreach ((string tag, _) in settings)
        {
            if (tag.Length != 4)
            {
                throw new ArgumentException($"Axis tag '{tag}' is not four characters.", nameof(settings));
            }
        }
        Settings = settings;
    }

    public IReadOnlyList<(string Tag, float Value)> Settings { get; }

    /// <summary>The value set for <paramref name="tag"/> (the last one wins, as in CSS), or null.</summary>
    public float? ValueOf(string tag)
    {
        float? value = null;
        foreach ((string t, float v) in Settings)
        {
            if (t == tag)
            {
                value = v;
            }
        }
        return value;
    }

    public bool Equals(FontVariations? other)
    {
        if (other is null || other.Settings.Count != Settings.Count)
        {
            return false;
        }
        for (int i = 0; i < Settings.Count; i++)
        {
            if (Settings[i].Tag != other.Settings[i].Tag || BitConverter.SingleToInt32Bits(Settings[i].Value) != BitConverter.SingleToInt32Bits(other.Settings[i].Value))
            {
                return false;
            }
        }
        return true;
    }

    public override bool Equals(object? obj) => obj is FontVariations other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach ((string tag, float value) in Settings)
        {
            hash.Add(tag);
            hash.Add(value);
        }
        return hash.ToHashCode();
    }

    public static bool operator ==(FontVariations? a, FontVariations? b) => a is null ? b is null : a.Equals(b);

    public static bool operator !=(FontVariations? a, FontVariations? b) => !(a == b);
}

/// <summary>Port-only: whether a variable font's optical size axis follows the font size, as CSS <c>font-optical-sizing</c>.</summary>
public enum FontOpticalSizing : byte
{
    /// <summary>GPUI's behavior (Rust sets only <c>wght</c>): <c>opsz</c> stays at the font's default (CSS <c>none</c>).</summary>
    None,

    /// <summary>CSS <c>auto</c>, Chromium's default: <c>opsz</c> is the font size in CSS (logical) pixels.</summary>
    Auto,
}

/// <summary>A font request: family, features, weight and style.</summary>
/// <param name="Variations">Port-only: variable font axis values (CSS <c>font-variation-settings</c>), or null.</param>
/// <param name="OpticalSizing">Port-only: <see cref="FontOpticalSizing.Auto"/> sets <c>opsz</c> to the font size.</param>
/// <param name="OpticalSize">
/// Port-only: the <c>opsz</c> value <see cref="FontOpticalSizing.Auto"/> resolves to; <see cref="TextSystem"/> fills it in
/// from the font size of the text it shapes. Ignored with <see cref="FontOpticalSizing.None"/>.
/// </param>
public readonly record struct Font(string Family, FontFeatures Features, FontWeight Weight, FontStyle Style, IReadOnlyList<string>? Fallbacks = null,
    FontVariations? Variations = null, FontOpticalSizing OpticalSizing = FontOpticalSizing.None, float? OpticalSize = null)
{
    public static Font Create(string family) => new(family, FontFeatures.Default, FontWeight.Normal, FontStyle.Normal);

    public Font Bold() => this with { Weight = FontWeight.Bold };

    public Font Italic() => this with { Style = FontStyle.Italic };
}

/// <summary>
/// How a text style's line height becomes pixels. Port-only: Rust GPUI always rounds
/// (<see cref="Snapped"/>), which differs from CSS's fractional line boxes.
/// </summary>
public enum LineHeightRounding : byte
{
    /// <summary>GPUI's behavior: <see cref="TextStyle.LineHeightInPixels"/> rounds to whole pixels and text layout
    /// snaps line heights to device pixels.</summary>
    Snapped,

    /// <summary>Port-only, CSS-like: line heights stay fractional (13 px × 1.4 = 18.2 px), so stacked lines
    /// accumulate exactly as in a browser; only painted primitives snap to device pixels.</summary>
    Fractional,
}

/// <summary>
/// Port-only: how a text element's width enters layout and where its glyphs are painted. Rust GPUI rounds measured
/// widths up to whole device pixels and paints at the element's snapped origin (<see cref="Snapped"/>), so a row of
/// text boxes (word-by-word layout, monospace cells) drifts by up to a pixel per box against a browser.
/// </summary>
public enum TextWidthRounding : byte
{
    /// <summary>GPUI's behavior.</summary>
    Snapped,

    /// <summary>
    /// CSS-like: the measured width enters layout unrounded, and glyphs are painted at the element's unsnapped layout
    /// position (subpixel glyph variants place them); bounds and hit testing stay snapped.
    /// </summary>
    Fractional,
}

/// <summary>
/// Port-only: what wrapping text does with a word (the text between two UAX #14 break opportunities) wider than the
/// line, as CSS <c>overflow-wrap</c>.
/// </summary>
public enum OverflowWrap : byte
{
    /// <summary>
    /// GPUI's behavior (CSS <c>anywhere</c>, and <c>break-word</c>, which differs only in min-content sizes, which
    /// GPUI's text doesn't report): the word breaks between clusters at the last one that fits.
    /// </summary>
    Anywhere,

    /// <summary>CSS's default: the word stays whole and overflows the line; the next break opportunity wraps.</summary>
    Normal,
}

/// <summary>Port-only: where wrapping text may break lines.</summary>
public enum LineBreakRules : byte
{
    /// <summary>
    /// GPUI's behavior: UAX #14 line break opportunities (Rust wraps at ICU's UAX #14 segmenter's breaks): after spaces,
    /// hyphens (not before a digit) and slashes, between ideographs.
    /// </summary>
    Unicode,

    /// <summary>
    /// Chromium's CSS line breaking (<c>word-break: normal; line-break: auto</c>): printable ASCII pairs break only
    /// after <c>-</c> and <c>?</c> and before <c>( [ { &lt;</c> (so not after <c>/</c> in <c>back/forward</c>), a hyphen
    /// breaks before a digit when a letter or digit precedes it (<c>5-|10</c>), and elsewhere UAX #14 decides.
    /// </summary>
    Css,
}

/// <summary>
/// Port-only: the min-content width that wrapping text reports to layout, which decides how far a flex item holding it
/// (CSS <c>min-width: auto</c>), a min-content grid track or a shrink-to-fit box can shrink.
/// </summary>
public enum TextMinContent : byte
{
    /// <summary>
    /// GPUI's behavior: intrinsic size probes don't wrap (Rust's text measure ignores min-content and max-content
    /// available widths), so wrapping text is never narrower than its unwrapped width unless a width is given.
    /// </summary>
    Unwrapped,

    /// <summary>
    /// CSS's: the widest piece between two line break opportunities (<see cref="TextStyle.LineBreakRules"/>), trailing
    /// spaces hanging, so a flex item whose text can wrap shrinks to its longest word and the text wraps. A word is not
    /// broken for this, whatever <see cref="TextStyle.OverflowWrap"/> says (CSS <c>normal</c> and <c>break-word</c>;
    /// <c>anywhere</c>'s narrower min-content isn't modeled). Text that doesn't wrap (<see cref="WhiteSpace.Nowrap"/>)
    /// keeps its unwrapped width.
    /// </summary>
    Css,
}

/// <summary>Port-only: where a line's baseline sits in its line box.</summary>
public enum BaselineMetrics : byte
{
    /// <summary>
    /// GPUI's behavior: the shaped line's ascent and descent (the largest of its fonts', fractional) are centred in the
    /// line height, so the baseline is <c>(lineHeight - ascent - descent) / 2 + ascent</c>.
    /// </summary>
    Exact,

    /// <summary>
    /// Chromium's (Blink's <c>FontMetrics</c> and <c>CalculateLeadingSpace</c>, on Linux): the element's primary font's
    /// ascent and descent are rounded to whole pixels, the line height is a 64th-of-a-pixel layout unit (a multiple of the
    /// font size truncated, a length rounded), and the half-leading above the text is floored to a whole pixel, so the
    /// baseline is <c>floor((lineHeight - (A + D)) / 2) + A</c>, in CSS pixels (Chromium lays out the same at any device
    /// scale factor) and painted rounded half up. See <see cref="TextSystem.CssFontMetrics"/> for CSS <c>line-height: normal</c>.
    /// </summary>
    Css,
}

/// <summary>Port-only: how soft hyphens (U+00AD), which are line break opportunities, are drawn.</summary>
public enum SoftHyphens : byte
{
    /// <summary>GPUI's behavior: never drawn, also where a row breaks at one.</summary>
    Invisible,

    /// <summary>
    /// CSS <c>hyphens: manual</c>: a hyphen is drawn at the end of a row that breaks at a soft hyphen (and counts in
    /// the row's width); elsewhere soft hyphens stay invisible. Wraps are chosen without the hyphen's width.
    /// </summary>
    ShownAtBreaks,
}

/// <summary>The fully resolved text style of an element.</summary>
public sealed record TextStyle
{
    /// <summary>The platform's UI font. Text systems map this to the system font.</summary>
    public const string SystemUiFont = ".SystemUIFont";

    public Hsla Color { get; init; } = Hsla.Black;
    public string FontFamily { get; init; } = SystemUiFont;
    public FontFeatures FontFeatures { get; init; } = FontFeatures.Default;
    public IReadOnlyList<string>? FontFallbacks { get; init; }
    /// <summary>Port-only: variable font axis values (CSS <c>font-variation-settings</c>); null sets only <c>wght</c> (GPUI).</summary>
    public FontVariations? FontVariations { get; init; }
    /// <summary>Port-only: whether <c>opsz</c> follows the font size (CSS <c>font-optical-sizing: auto</c>) or not (GPUI, the default).</summary>
    public FontOpticalSizing FontOpticalSizing { get; init; } = FontOpticalSizing.None;
    public AbsoluteLength FontSize { get; init; } = new Rems(1f);
    public DefiniteLength LineHeight { get; init; } = DefiniteLength.Fraction(1.618034f);
    /// <summary>Port-only: whether line heights are snapped (GPUI, the default) or kept fractional (CSS).</summary>
    public LineHeightRounding LineHeightRounding { get; init; } = LineHeightRounding.Snapped;
    /// <summary>Port-only: whether text widths and glyph origins snap (GPUI, the default) or stay fractional (CSS).</summary>
    public TextWidthRounding WidthRounding { get; init; } = TextWidthRounding.Snapped;
    public FontWeight FontWeight { get; init; } = FontWeight.Normal;
    public FontStyle FontStyle { get; init; } = FontStyle.Normal;
    /// <summary>Port-only: extra space after every cluster (CSS <c>letter-spacing</c>); measurement and carets include it.</summary>
    public Pixels LetterSpacing { get; init; }
    /// <summary>Port-only: CSS <c>text-shadow</c>s (the first on top), painted under the glyphs.</summary>
    public TextShadow[]? TextShadows { get; init; }
    /// <summary>
    /// Port-only: CSS <c>background-clip: text</c>: glyphs are painted with this background (e.g. a gradient) spanning
    /// each text element's bounds, instead of their color. Grayscale antialiasing; emoji and decorations keep their colors.
    /// </summary>
    public Background? TextFill
    {
        get => _textFill?.Value;
        init => _textFill = value is { } fill ? new TextFillBox(fill) : null;
    }

    // Boxed: a background is ~100 bytes, which every resolved text style (allocated per text-style push) would carry
    // inline although few set it. The record compares the box by value, so equality is unchanged.
    private TextFillBox? _textFill;

    private sealed record TextFillBox(Background Value);

    public Hsla? BackgroundColor { get; init; }
    public UnderlineStyle? Underline { get; init; }
    public StrikethroughStyle? Strikethrough { get; init; }
    public WhiteSpace WhiteSpace { get; init; } = WhiteSpace.Normal;
    /// <summary>Port-only: whether a word wider than the line breaks (GPUI, the default) or overflows (CSS's default).</summary>
    public OverflowWrap OverflowWrap { get; init; } = OverflowWrap.Anywhere;
    /// <summary>Port-only: whether a row broken at a soft hyphen shows a hyphen (CSS) or not (GPUI, the default).</summary>
    public SoftHyphens SoftHyphens { get; init; } = SoftHyphens.Invisible;
    /// <summary>Port-only: where lines may break: UAX #14 (GPUI, the default) or as Chromium (<see cref="LineBreakRules.Css"/>).</summary>
    public LineBreakRules LineBreakRules { get; init; } = LineBreakRules.Unicode;
    /// <summary>Port-only: where baselines sit in line boxes: GPUI's centred metrics (the default) or Chromium's rounded ones.</summary>
    public BaselineMetrics BaselineMetrics { get; init; } = BaselineMetrics.Exact;
    /// <summary>Port-only: wrapping text's min-content width: unwrapped (GPUI, the default) or its widest word (CSS).</summary>
    public TextMinContent MinContent { get; init; } = TextMinContent.Unwrapped;
    public TextOverflow? TextOverflow { get; init; }
    public TextAlign TextAlign { get; init; } = TextAlign.Left;
    public int? LineClamp { get; init; }

    public static readonly TextStyle Default = new();

    public Font Font => new(FontFamily, FontFeatures, FontWeight, FontStyle, FontFallbacks, FontVariations, FontOpticalSizing);

    public Pixels LineHeightInPixels(Pixels remSize) => LineHeightRounding switch
    {
        LineHeightRounding.Snapped => LineHeight.ToPixels(FontSize, remSize).Round(),
        LineHeightRounding.Fractional => LineHeight.ToPixels(FontSize, remSize),
    };

    public TextRun ToRun(int length) => new(length, Font, Color, BackgroundColor, Underline, Strikethrough, LetterSpacing, TextShadows);

    public TextStyle Refined(TextStyleRefinement? refinement)
    {
        if (refinement is null || refinement.IsEmpty)
        {
            return this;
        }
        return new TextStyle
        {
            Color = refinement.Color ?? Color,
            FontFamily = refinement.FontFamily ?? FontFamily,
            FontFeatures = refinement.FontFeatures ?? FontFeatures,
            FontFallbacks = refinement.FontFallbacks ?? FontFallbacks,
            FontVariations = refinement.FontVariations ?? FontVariations,
            FontOpticalSizing = refinement.FontOpticalSizing ?? FontOpticalSizing,
            FontSize = refinement.FontSize ?? FontSize,
            LineHeight = refinement.LineHeight ?? LineHeight,
            LineHeightRounding = refinement.LineHeightRounding ?? LineHeightRounding,
            WidthRounding = refinement.WidthRounding ?? WidthRounding,
            FontWeight = refinement.FontWeight ?? FontWeight,
            FontStyle = refinement.FontStyle ?? FontStyle,
            LetterSpacing = refinement.LetterSpacing ?? LetterSpacing,
            TextShadows = refinement.TextShadows ?? TextShadows,
            _textFill = refinement.TextFill is { } fill ? new TextFillBox(fill) : _textFill,
            BackgroundColor = refinement.BackgroundColor ?? BackgroundColor,
            Underline = refinement.Underline ?? Underline,
            Strikethrough = refinement.Strikethrough ?? Strikethrough,
            WhiteSpace = refinement.WhiteSpace ?? WhiteSpace,
            OverflowWrap = refinement.OverflowWrap ?? OverflowWrap,
            SoftHyphens = refinement.SoftHyphens ?? SoftHyphens,
            LineBreakRules = refinement.LineBreakRules ?? LineBreakRules,
            BaselineMetrics = refinement.BaselineMetrics ?? BaselineMetrics,
            MinContent = refinement.MinContent ?? MinContent,
            TextOverflow = refinement.TextOverflow ?? TextOverflow,
            TextAlign = refinement.TextAlign ?? TextAlign,
            LineClamp = refinement.LineClamp ?? LineClamp,
        };
    }
}

/// <summary>Optional overrides of a <see cref="TextStyle"/>, inherited down the element tree.</summary>
public sealed class TextStyleRefinement
{
    public Hsla? Color;
    public string? FontFamily;
    public FontFeatures? FontFeatures;
    public IReadOnlyList<string>? FontFallbacks;
    /// <summary>Port-only: see <see cref="TextStyle.FontVariations"/>.</summary>
    public FontVariations? FontVariations;
    /// <summary>Port-only: see <see cref="TextStyle.FontOpticalSizing"/>.</summary>
    public FontOpticalSizing? FontOpticalSizing;
    public AbsoluteLength? FontSize;
    public DefiniteLength? LineHeight;
    public LineHeightRounding? LineHeightRounding;
    /// <summary>Port-only: see <see cref="TextStyle.WidthRounding"/>.</summary>
    public TextWidthRounding? WidthRounding;
    public FontWeight? FontWeight;
    public FontStyle? FontStyle;
    /// <summary>Port-only: CSS <c>letter-spacing</c>.</summary>
    public Pixels? LetterSpacing;
    /// <summary>Port-only: CSS <c>text-shadow</c>s (an empty array clears inherited ones).</summary>
    public TextShadow[]? TextShadows;
    /// <summary>Port-only: CSS <c>background-clip: text</c> (see <see cref="TextStyle.TextFill"/>).</summary>
    public Background? TextFill;
    public Hsla? BackgroundColor;
    public UnderlineStyle? Underline;
    public StrikethroughStyle? Strikethrough;
    public WhiteSpace? WhiteSpace;
    /// <summary>Port-only: see <see cref="TextStyle.OverflowWrap"/>.</summary>
    public OverflowWrap? OverflowWrap;
    /// <summary>Port-only: see <see cref="TextStyle.SoftHyphens"/>.</summary>
    public SoftHyphens? SoftHyphens;
    /// <summary>Port-only: see <see cref="TextStyle.LineBreakRules"/>.</summary>
    public LineBreakRules? LineBreakRules;
    /// <summary>Port-only: see <see cref="TextStyle.BaselineMetrics"/>.</summary>
    public BaselineMetrics? BaselineMetrics;
    /// <summary>Port-only: see <see cref="TextStyle.MinContent"/>.</summary>
    public TextMinContent? MinContent;
    public TextOverflow? TextOverflow;
    public TextAlign? TextAlign;
    public int? LineClamp;

    public bool IsEmpty =>
        Color is null && FontFamily is null && FontFeatures is null && FontFallbacks is null && FontVariations is null && FontOpticalSizing is null && FontSize is null
        && LineHeight is null && LineHeightRounding is null && WidthRounding is null && FontWeight is null && FontStyle is null && LetterSpacing is null && TextShadows is null && TextFill is null && BackgroundColor is null && Underline is null
        && Strikethrough is null && WhiteSpace is null && OverflowWrap is null && SoftHyphens is null && LineBreakRules is null && BaselineMetrics is null && MinContent is null && TextOverflow is null && TextAlign is null && LineClamp is null;

    /// <summary>Applies <paramref name="other"/>'s set fields on top of this one.</summary>
    public void Refine(TextStyleRefinement other)
    {
        Color = other.Color ?? Color;
        FontFamily = other.FontFamily ?? FontFamily;
        FontFeatures = other.FontFeatures ?? FontFeatures;
        FontFallbacks = other.FontFallbacks ?? FontFallbacks;
        FontVariations = other.FontVariations ?? FontVariations;
        FontOpticalSizing = other.FontOpticalSizing ?? FontOpticalSizing;
        FontSize = other.FontSize ?? FontSize;
        LineHeight = other.LineHeight ?? LineHeight;
        LineHeightRounding = other.LineHeightRounding ?? LineHeightRounding;
        WidthRounding = other.WidthRounding ?? WidthRounding;
        FontWeight = other.FontWeight ?? FontWeight;
        FontStyle = other.FontStyle ?? FontStyle;
        LetterSpacing = other.LetterSpacing ?? LetterSpacing;
        TextShadows = other.TextShadows ?? TextShadows;
        TextFill = other.TextFill ?? TextFill;
        BackgroundColor = other.BackgroundColor ?? BackgroundColor;
        Underline = other.Underline ?? Underline;
        Strikethrough = other.Strikethrough ?? Strikethrough;
        WhiteSpace = other.WhiteSpace ?? WhiteSpace;
        OverflowWrap = other.OverflowWrap ?? OverflowWrap;
        SoftHyphens = other.SoftHyphens ?? SoftHyphens;
        LineBreakRules = other.LineBreakRules ?? LineBreakRules;
        BaselineMetrics = other.BaselineMetrics ?? BaselineMetrics;
        MinContent = other.MinContent ?? MinContent;
        TextOverflow = other.TextOverflow ?? TextOverflow;
        TextAlign = other.TextAlign ?? TextAlign;
        LineClamp = other.LineClamp ?? LineClamp;
    }

    public TextStyleRefinement Clone() => (TextStyleRefinement)MemberwiseClone();
}

/// <summary>A run of text sharing one font and decoration; <see cref="Length"/> is in UTF-16 code units.</summary>
/// <param name="LetterSpacing">Port-only: extra space after every cluster (CSS <c>letter-spacing</c>); zero in Rust GPUI.</param>
/// <param name="Shadows">Port-only: CSS <c>text-shadow</c>s, the first painted on top; null in Rust GPUI.</param>
public readonly record struct TextRun(int Length, Font Font, Hsla Color, Hsla? BackgroundColor, UnderlineStyle? Underline, StrikethroughStyle? Strikethrough, Pixels LetterSpacing = default, TextShadow[]? Shadows = null);

/// <summary>Port-only: a CSS <c>text-shadow</c>: the glyphs again, offset, in one color, blurred by a Gaussian of σ = blur / 2.</summary>
public readonly record struct TextShadow(Hsla Color, Point<Pixels> Offset, Pixels BlurRadius = default);

/// <summary>A highlight overlay for a text range (syntax highlighting, search results).</summary>
public readonly record struct HighlightStyle(Hsla? Color = null, FontWeight? FontWeight = null, FontStyle? FontStyle = null, Hsla? BackgroundColor = null, UnderlineStyle? Underline = null, StrikethroughStyle? Strikethrough = null, float? FadeOut = null)
{
    public HighlightStyle Highlight(HighlightStyle other) => new(
        other.Color is { } c ? (Color is { } mine ? mine.Blend(c) : c) : Color,
        other.FontWeight ?? FontWeight,
        other.FontStyle ?? FontStyle,
        other.BackgroundColor ?? BackgroundColor,
        other.Underline ?? Underline,
        other.Strikethrough ?? Strikethrough,
        other.FadeOut is { } f ? (FadeOut is { } d ? Math.Clamp(d * (1 + f), 0, 1) : f) : FadeOut);

    /// <summary>
    /// Combines and merges the highlights and ranges in <paramref name="a"/> and <paramref name="b"/> (GPUI's
    /// <c>combine_highlights</c>). Where ranges overlap, later highlights are applied on top of earlier ones, and
    /// those in <paramref name="b"/> on top of those in <paramref name="a"/>. Ranges are from the start.
    /// </summary>
    public static IEnumerable<(Range Range, HighlightStyle Style)> Combine(
        IEnumerable<(Range Range, HighlightStyle Style)> a, IEnumerable<(Range Range, HighlightStyle Style)> b)
    {
        var endpoints = new List<(int Position, int Id, bool IsStart)>();
        var highlights = new List<HighlightStyle>();
        foreach ((Range range, HighlightStyle highlight) in a.Concat(b))
        {
            int start = range.Start.Value, end = range.End.Value;
            if (end > start)
            {
                endpoints.Add((start, highlights.Count, true));
                endpoints.Add((end, highlights.Count, false));
                highlights.Add(highlight);
            }
        }
        endpoints.Sort((x, y) => x.Position.CompareTo(y.Position));
        // Ordered by id, so overlapping highlights apply in the order they were given (upstream #982).
        var active = new SortedSet<int>();
        int index = 0;
        foreach ((int position, int id, bool isStart) in endpoints)
        {
            int previous = index;
            index = position;
            if (index > previous && active.Count > 0)
            {
                HighlightStyle current = default;
                foreach (int activeId in active)
                {
                    current = current.Highlight(highlights[activeId]);
                }
                yield return (previous..index, current);
            }
            if (isStart)
            {
                active.Add(id);
            }
            else
            {
                active.Remove(id);
            }
        }
    }
}
