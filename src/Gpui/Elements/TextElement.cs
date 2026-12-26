namespace Gpui;

/// <summary>Text that inherits its style from ancestors and wraps to its container.</summary>
public sealed class TextElement : Element, IKeyedMeasurable
{
    public TextElement()
    {
        Text = string.Empty;
    }

    public TextElement(string text) => Text = text;

    /// <summary>Creates a text element, from the frame's pool while a window draws.</summary>
    public static TextElement Create(string text)
    {
        TextElement element = ElementArena.Rent<TextElement>();
        element.Text = text;
        return element;
    }

    private ElementId? _id;

    public override ElementId? Id => _id;

    /// <summary>
    /// Gives the text an id: then it keeps state across frames and appears in the accessibility tree
    /// as a label (gpui's <c>text!</c>, which ids each text by its source location).
    /// </summary>
    public TextElement WithId(ElementId id)
    {
        _id = id;
        return this;
    }

    public override Role? A11yRole => _id is null ? null : Gpui.Role.Label;

    protected internal override void WriteA11yInfo(A11yNode node, Window window) => node.Value = Text;

    protected override void Reset()
    {
        base.Reset();
        _id = null;
        Text = string.Empty;
        _style = null;
        _lines = null;
        _lineHeight = default;
        _baseline = null;
        _key = default;
        _probe0 = _probe1 = _probe2 = default;
        _final = default;
        _nextProbe = 0;
        _highlights = null;
        _singleRun[0] = default;
        _measureState = null;
    }

    internal override void ReturnToPool()
    {
        Reset();
        ElementArena.Pool<TextElement>.Items.Push(this);
    }

    private TextStyle? _style;
    private WrappedLine[]? _lines;
    private Pixels _lineHeight;
    private ShapeKey _key;

    /// <summary>What a shaping depends on besides the text and style: the wrap width and the truncation width.</summary>
    /// <summary>
    /// <paramref name="MinContent"/>: port-only <see cref="TextMinContent.Css"/> probe, wrapped at every break
    /// opportunity (at width 0, words kept whole).
    /// </summary>
    private readonly record struct ShapeKey(Pixels? Wrap, Pixels? Truncate, bool MinContent = false);

    public string Text { get; private set; }

    private List<(Range Range, HighlightStyle Style)>? _highlights;

    /// <summary>
    /// Styles ranges of the text (UTF-16 offsets, sorted and non-overlapping), like Rust's
    /// <c>StyledText::with_highlights</c>.
    /// </summary>
    public TextElement WithHighlights(IEnumerable<(Range Range, HighlightStyle Style)> highlights)
    {
        (_highlights ??= []).AddRange(highlights);
        return this;
    }

    private TextRun[] HighlightedRuns(TextStyle style)
    {
        var runs = new List<TextRun>(_highlights!.Count * 2 + 1);
        int offset = 0;
        foreach ((Range range, HighlightStyle highlight) in _highlights)
        {
            (int start, int length) = range.GetOffsetAndLength(Text.Length);
            if (start > offset)
            {
                runs.Add(style.ToRun(start - offset));
            }
            if (length > 0)
            {
                runs.Add(Highlighted(style, highlight).ToRun(length));
            }
            offset = Math.Max(offset, start + length);
        }
        if (offset < Text.Length)
        {
            runs.Add(style.ToRun(Text.Length - offset));
        }
        return [.. runs];
    }

    private static TextStyle Highlighted(TextStyle style, HighlightStyle highlight)
    {
        Hsla color = highlight.Color is { } c ? style.Color.Blend(c) : style.Color;
        if (highlight.FadeOut is { } fade)
        {
            color = color.FadeOut(fade);
        }
        return style with
        {
            Color = color,
            FontWeight = highlight.FontWeight ?? style.FontWeight,
            FontStyle = highlight.FontStyle ?? style.FontStyle,
            BackgroundColor = highlight.BackgroundColor ?? style.BackgroundColor,
            Underline = highlight.Underline ?? style.Underline,
            Strikethrough = highlight.Strikethrough ?? style.Strikethrough,
        };
    }

    public static implicit operator TextElement(string text) => Create(text);

    protected override LayoutId RequestLayout(GlobalElementId? id, Window window, App cx)
    {
        _style = window.TextStyle();
        Style style = Style.Default;
        return window.RequestMeasuredLayout(style, this);
    }

    /// <summary>What a text's layout node keeps between frames (Rust's <c>TextMeasure</c> key and the measured lines).</summary>
    private sealed class MeasureState
    {
        public string Text = string.Empty;
        public TextStyle? Style;
        public List<(Range Range, HighlightStyle Style)>? Highlights;
        public Pixels RemSize;
        public float ScaleFactor;
        public ulong FontGeneration;
        public ShapeKey FinalKey;
        public WrappedLine[]? FinalLines;
        public Pixels LineHeight;
        public Pixels? Baseline;
    }

    private MeasureState? _measureState;

    /// <summary>
    /// Rust's <c>TextMeasure::reuse_measurement</c>: text whose content, style, rem size, scale and fonts are
    /// unchanged takes over the lines measured last frame, so it isn't measured or laid out again.
    /// </summary>
    public bool ReuseMeasurement(ref object? state, Window window)
    {
        if (state is not MeasureState previous)
        {
            state = previous = new MeasureState();
        }
        TextStyle style = _style!;
        ulong fontGeneration = window.App.TextSystem.FontGeneration;
        bool same = previous.FinalLines is not null
            && string.Equals(previous.Text, Text, StringComparison.Ordinal)
            && Equals(previous.Style, style)
            && previous.RemSize == window.RemSize
            && previous.ScaleFactor.Equals(window.ScaleFactor)
            && previous.FontGeneration == fontGeneration
            && HighlightsEqual(previous.Highlights, _highlights);
        if (same)
        {
            _final = (previous.FinalKey, previous.FinalLines);
            _lines = previous.FinalLines;
            _key = previous.FinalKey;
            _lineHeight = previous.LineHeight;
            _baseline = previous.Baseline;
        }
        else
        {
            previous.Text = Text;
            previous.Style = style;
            previous.RemSize = window.RemSize;
            previous.ScaleFactor = window.ScaleFactor;
            previous.FontGeneration = fontGeneration;
            previous.FinalLines = null;
            if (_highlights is null)
            {
                previous.Highlights = null;
            }
            else
            {
                (previous.Highlights ??= []).Clear();
                previous.Highlights.AddRange(_highlights);
            }
        }
        _measureState = previous;
        return same;
    }

    private static bool HighlightsEqual(List<(Range Range, HighlightStyle Style)>? a, List<(Range Range, HighlightStyle Style)>? b) =>
        (a is null || a.Count == 0) ? (b is null || b.Count == 0) : b is not null && a.SequenceEqual(b);

    public Size<Pixels> Measure(SizeOf<Pixels?> knownDimensions, SizeOf<AvailableSpace> availableSpace, Window window, App cx)
    {
        TextStyle style = _style!;
        // Rust's `TextMeasure::measure`: intrinsic probes don't wrap, so text's min-content width
        // is its max-content width.
        Pixels? available = availableSpace.Width.Kind == AvailableSpaceKind.Definite ? availableSpace.Width.Value : null;
        Pixels? constraint = knownDimensions.Width ?? available;
        Pixels? wrapWidth = style.WhiteSpace switch
        {
            WhiteSpace.Normal => constraint,
            WhiteSpace.Nowrap => null,
        };
        Pixels? truncateWidth = style.TextOverflow is null ? null
            : knownDimensions.Width is null && style.LineClamp is { } rows ? available * rows
            : constraint;
        // Port-only: CSS's min-content width, the widest piece between break opportunities.
        bool cssMinContent = style.MinContent switch
        {
            TextMinContent.Unwrapped => false,
            TextMinContent.Css => style.WhiteSpace == WhiteSpace.Normal && knownDimensions.Width is null
                && availableSpace.Width.Kind == AvailableSpaceKind.MinContent,
        };
        if (cssMinContent)
        {
            wrapWidth = Pixels.Zero;
        }
        Shape(style, new ShapeKey(wrapWidth, truncateWidth, cssMinContent), window);
        if (window.LayoutEngine.IsFinalMeasure)
        {
            _final = (_key, _lines);
            if (_measureState is { } state)
            {
                state.FinalKey = _key;
                state.FinalLines = _lines;
                state.LineHeight = _lineHeight;
                state.Baseline = _baseline;
            }
        }
        Pixels width = Pixels.Zero;
        int lineCount = 0;
        foreach (WrappedLine line in _lines!)
        {
            width = Pixels.Max(width, cssMinContent ? line.WidthWithoutTrailingSpaces() : line.Width);
            lineCount += line.WrapCount + 1;
        }
        if (style.LineClamp is { } clamp)
        {
            lineCount = Math.Min(lineCount, clamp);
        }
        // Unrounded, like Rust: the layout engine gives the leaf whole device pixels.
        return new Size<Pixels>(width, _lineHeight * lineCount);
    }

    /// <summary>Port-only: fractional line heights enter layout unsnapped, like CSS line boxes.</summary>
    public MeasuredSizeSnapping MeasuredSizeSnapping => (_style?.LineHeightRounding, _style?.WidthRounding) switch
    {
        (LineHeightRounding.Fractional, TextWidthRounding.Fractional) => MeasuredSizeSnapping.Fractional,
        (LineHeightRounding.Fractional, TextWidthRounding.Snapped or null) => MeasuredSizeSnapping.FractionalHeight,
        (LineHeightRounding.Snapped or null, TextWidthRounding.Fractional) => MeasuredSizeSnapping.FractionalWidth,
        (LineHeightRounding.Snapped or null, TextWidthRounding.Snapped or null) => MeasuredSizeSnapping.DevicePixels,
    };

    /// <summary>Port-only: how far the unsnapped layout origin is from the snapped bounds (fractional text widths only).</summary>
    private Point<Pixels> _fractionalOffset;

    /// <summary>The first line's baseline (Rust's <c>first_baseline</c>: the unwrapped layout's baseline offset).</summary>
    public Pixels? FirstBaseline => _lines is [{ } first, ..]
        ? _baseline ?? (((_lineHeight - first.Layout.Ascent - first.Layout.Descent) / 2f) + first.Layout.Ascent)
        : null;

    /// <summary>Port-only: the baseline's offset in each line box with <see cref="BaselineMetrics.Css"/>, else null (centred metrics).</summary>
    private Pixels? _baseline;

    // Layout probes text at several widths (min-content, max-content, final); keep the last few.
    private (ShapeKey Key, WrappedLine[] Lines) _probe0, _probe1, _probe2;
    private (ShapeKey Key, WrappedLine[]? Lines) _final;
    private int _nextProbe;
    private readonly TextRun[] _singleRun = new TextRun[1];

    private void Shape(TextStyle style, ShapeKey key, Window window)
    {
        if (_lines is not null && _key == key)
        {
            return;
        }
        _key = key;
        if (_probe0.Lines is not null && _probe0.Key == key) { _lines = _probe0.Lines; return; }
        if (_probe1.Lines is not null && _probe1.Key == key) { _lines = _probe1.Lines; return; }
        if (_probe2.Lines is not null && _probe2.Key == key) { _lines = _probe2.Lines; return; }
        Pixels fontSize = style.FontSize.ToPixels(window.RemSize);
        // Rust's text measure snaps the line height to device pixels (`pixel_snap`), unlike
        // `line_height_in_pixels`, which rounds it to logical pixels.
        // Port-only: Fractional keeps the CSS line height as is.
        Pixels exact = style.LineHeight.ToPixels(style.FontSize, window.RemSize);
        _lineHeight = (style.LineHeightRounding, style.BaselineMetrics) switch
        {
            (LineHeightRounding.Snapped, _) => window.PixelSnap(exact),
            (LineHeightRounding.Fractional, BaselineMetrics.Exact) => exact,
            // Port-only: Chromium's line heights are layout units (1/64 px).
            (LineHeightRounding.Fractional, BaselineMetrics.Css) => TextSystem.CssLineHeight(style.LineHeight, fontSize, window.RemSize),
        };
        _baseline = style.BaselineMetrics switch
        {
            BaselineMetrics.Exact => null,
            BaselineMetrics.Css => TextSystem.CssBaselineOffset(_lineHeight,
                window.App.TextSystem.CssFontMetrics(window.App.TextSystem.ResolveFont(style.Font, fontSize), fontSize)),
        };
        ReadOnlySpan<TextRun> runs;
        if (_highlights is null)
        {
            // A reused one-element buffer: a collection expression here would allocate per shape.
            _singleRun[0] = style.ToRun(Text.Length);
            runs = _singleRun;
        }
        else
        {
            runs = HighlightedRuns(style);
        }
        string text = Text;
        if (key.Truncate is { } truncateWidth && style.TextOverflow is { } overflow)
        {
            (text, TextRun[] truncatedRuns) = Truncate(style, overflow, key.Wrap, truncateWidth, fontSize, runs.ToArray(), window);
            runs = truncatedRuns;
        }
        _lines = window.App.TextSystem.ShapeText(text, fontSize, runs, key.Wrap, style.LineClamp,
            key.MinContent ? OverflowWrap.Normal : style.OverflowWrap, style.SoftHyphens, style.LineBreakRules, style.WidthRounding);
        switch (_nextProbe++ % 3)
        {
            case 0: _probe0 = (key, _lines); break;
            case 1: _probe1 = (key, _lines); break;
            default: _probe2 = (key, _lines); break;
        }
    }

    /// <summary>Shortens the text with the overflow's ellipsis, as Rust's text measure does.</summary>
    private (string Text, TextRun[] Runs) Truncate(TextStyle style, TextOverflow overflow, Pixels? wrapWidth, Pixels truncateWidth, Pixels fontSize, TextRun[] runs, Window window)
    {
        TextSystem system = window.App.TextSystem;
        if (style.LineClamp == 0)
        {
            return (string.Empty, []);
        }
        var truncation = new TextTruncation(system, system.ResolveFont(style.Font, fontSize), fontSize);
        if (style.LineClamp is { } maxLines && wrapWidth is { } wrap)
        {
            return truncation.TruncateWrappedLine(Text, wrap.Value, maxLines, overflow.Ellipsis, runs, overflow.Side,
                text => system.ShapeText(text, fontSize, runs, wrap, overflowWrap: style.OverflowWrap, softHyphens: style.SoftHyphens, lineBreakRules: style.LineBreakRules, widthRounding: style.WidthRounding));
        }
        // Rust skips truncation when the honestly shaped text fits (per-character widths ignore kerning).
        WrappedLine[] unclipped = system.ShapeText(Text, fontSize, runs, null);
        if (unclipped.All(line => line.Width <= truncateWidth))
        {
            return (Text, runs);
        }
        return truncation.TruncateLine(Text, truncateWidth.Value, overflow.Ellipsis, runs, overflow.Side);
    }

    protected override void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        _fractionalOffset = _style!.WidthRounding switch
        {
            TextWidthRounding.Snapped => default,
            TextWidthRounding.Fractional => window.UnsnappedLayoutOrigin(LayoutId) - bounds.Origin,
        };
        // Paint the lines of the final layout measurement, as Rust does: the snapped bounds can be a
        // fraction of a pixel narrower than the width they were wrapped at.
        if (_final.Lines is { } finalLines)
        {
            _lines = finalLines;
            _key = _final.Key;
        }
        else if (_lines is null || (_style!.WhiteSpace == WhiteSpace.Normal && _key.Wrap != bounds.Size.Width && bounds.Size.Width < (_key.Wrap ?? Pixels.MaxValue)))
        {
            Pixels? wrap = _style!.WhiteSpace == WhiteSpace.Normal ? bounds.Size.Width : null;
            Shape(_style!, new ShapeKey(wrap, _style!.TextOverflow is null ? null : bounds.Size.Width), window);
        }
    }

    protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        if (_lines is null)
        {
            return;
        }
        TextStyle style = _style!;
        Point<Pixels> origin = bounds.Origin + _fractionalOffset;
        int painted = 0;
        // Port-only: background-clip: text over this element's bounds.
        bool filled = style.TextFill is { } fill && window.PushTextFill(fill, bounds);
        try
        {
            foreach (WrappedLine line in _lines)
            {
                if (style.LineClamp is { } clamp && painted >= clamp)
                {
                    break;
                }
                line.Paint(origin, _lineHeight, style.TextAlign, bounds.Size.Width, window, _baseline);
                int visualLines = line.WrapCount + 1;
                painted += visualLines;
                origin = origin with { Y = origin.Y + (_lineHeight * visualLines) };
            }
        }
        finally
        {
            if (filled)
            {
                window.PopTextFill();
            }
        }
    }
}

/// <summary>An element that paints with a callback during the paint phase.</summary>
public sealed class Canvas(Action<Bounds<Pixels>, Window, App> paint) : Element, IStyled
{
    public StyleRefinement Style { get; } = new();

    protected override LayoutId RequestLayout(GlobalElementId? id, Window window, App cx)
    {
        Style style = Gpui.Style.Default;
        style.Refine(Style);
        return window.RequestLayout(style, []);
    }

    protected override void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
    }

    protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx) => paint(bounds, window, cx);
}
