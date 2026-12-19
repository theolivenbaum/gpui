namespace Gpui;

/// <summary>Text that inherits its style from ancestors and wraps to its container.</summary>
public sealed class TextElement : Element, IMeasurable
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
        _wrapWidth = null;
        _probe0 = _probe1 = _probe2 = default;
        _final = default;
        _nextProbe = 0;
        _highlights = null;
        _singleRun[0] = default;
    }

    internal override void ReturnToPool()
    {
        Reset();
        ElementArena.Pool<TextElement>.Items.Push(this);
    }

    private TextStyle? _style;
    private WrappedLine[]? _lines;
    private Pixels _lineHeight;
    private Pixels? _wrapWidth;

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

    public Size<Pixels> Measure(SizeOf<Pixels?> knownDimensions, SizeOf<AvailableSpace> availableSpace, Window window, App cx)
    {
        TextStyle style = _style!;
        Pixels? wrapWidth = style.WhiteSpace switch
        {
            WhiteSpace.Normal => knownDimensions.Width ?? (availableSpace.Width.Kind switch
            {
                AvailableSpaceKind.Definite => availableSpace.Width.Value,
                // Like Rust, intrinsic probes don't wrap: text's min-content width is its max-content width.
                AvailableSpaceKind.MinContent or AvailableSpaceKind.MaxContent => null,
            }),
            WhiteSpace.Nowrap => null,
        };
        Shape(style, wrapWidth, window);
        if (window.LayoutEngine.IsFinalMeasure)
        {
            _final = (_wrapWidth, _lines);
        }
        Pixels width = Pixels.Zero;
        int lineCount = 0;
        foreach (WrappedLine line in _lines!)
        {
            width = Pixels.Max(width, line.Width);
            lineCount += line.WrapCount + 1;
        }
        if (style.LineClamp is { } clamp)
        {
            lineCount = Math.Min(lineCount, clamp);
        }
        return new Size<Pixels>(width.Ceil(), _lineHeight * lineCount);
    }

    // Layout probes text at several widths (min-content, max-content, final); keep the last few.
    private (Pixels? Width, WrappedLine[] Lines) _probe0, _probe1, _probe2;
    private (Pixels? Width, WrappedLine[]? Lines) _final;
    private int _nextProbe;
    private readonly TextRun[] _singleRun = new TextRun[1];

    private void Shape(TextStyle style, Pixels? wrapWidth, Window window)
    {
        if (_lines is not null && _wrapWidth == wrapWidth)
        {
            return;
        }
        _wrapWidth = wrapWidth;
        if (_probe0.Lines is not null && _probe0.Width == wrapWidth) { _lines = _probe0.Lines; return; }
        if (_probe1.Lines is not null && _probe1.Width == wrapWidth) { _lines = _probe1.Lines; return; }
        if (_probe2.Lines is not null && _probe2.Width == wrapWidth) { _lines = _probe2.Lines; return; }
        Pixels fontSize = style.FontSize.ToPixels(window.RemSize);
        // Rust's text measure snaps the line height to device pixels (`pixel_snap`), unlike
        // `line_height_in_pixels`, which rounds it to logical pixels.
        _lineHeight = window.PixelSnap(style.LineHeight.ToPixels(style.FontSize, window.RemSize));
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
        _lines = window.App.TextSystem.ShapeText(Text, fontSize, runs, wrapWidth, style.LineClamp);
        switch (_nextProbe++ % 3)
        {
            case 0: _probe0 = (wrapWidth, _lines); break;
            case 1: _probe1 = (wrapWidth, _lines); break;
            default: _probe2 = (wrapWidth, _lines); break;
        }
    }

    protected override void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        // Paint the lines of the final layout measurement, as Rust does: the snapped bounds can be a
        // fraction of a pixel narrower than the width they were wrapped at.
        if (_final.Lines is { } finalLines)
        {
            _lines = finalLines;
            _wrapWidth = _final.Width;
        }
        else if (_lines is null || (_style!.WhiteSpace == WhiteSpace.Normal && _wrapWidth != bounds.Size.Width && bounds.Size.Width < (_wrapWidth ?? Pixels.MaxValue)))
        {
            Shape(_style!, _style!.WhiteSpace == WhiteSpace.Normal ? bounds.Size.Width : null, window);
        }
    }

    protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        if (_lines is null)
        {
            return;
        }
        TextStyle style = _style!;
        Point<Pixels> origin = bounds.Origin;
        int painted = 0;
        foreach (WrappedLine line in _lines)
        {
            if (style.LineClamp is { } clamp && painted >= clamp)
            {
                break;
            }
            line.Paint(origin, _lineHeight, style.TextAlign, bounds.Size.Width, window);
            int visualLines = line.WrapCount + 1;
            painted += visualLines;
            origin = origin with { Y = origin.Y + (_lineHeight * visualLines) };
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
