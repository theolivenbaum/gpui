namespace Gpui;

/// <summary>Text that inherits its style from ancestors and wraps to its container.</summary>
public sealed class TextElement(string text) : Element, IMeasurable
{
    private TextStyle? _style;
    private WrappedLine[]? _lines;
    private Pixels _lineHeight;
    private Pixels? _wrapWidth;

    public string Text { get; } = text;

    public static implicit operator TextElement(string text) => new(text);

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
                AvailableSpaceKind.MinContent => Pixels.Zero,
                AvailableSpaceKind.MaxContent => null,
            }),
            WhiteSpace.Nowrap => null,
        };
        Shape(style, wrapWidth, window);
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

    private void Shape(TextStyle style, Pixels? wrapWidth, Window window)
    {
        if (_lines is not null && _wrapWidth == wrapWidth)
        {
            return;
        }
        Pixels fontSize = style.FontSize.ToPixels(window.RemSize);
        _lineHeight = style.LineHeightInPixels(window.RemSize);
        TextRun run = style.ToRun(Text.Length);
        _lines = window.App.TextSystem.ShapeText(Text, fontSize, [run], wrapWidth, style.LineClamp);
        _wrapWidth = wrapWidth;
    }

    protected override void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        if (_lines is null || (_style!.WhiteSpace == WhiteSpace.Normal && _wrapWidth != bounds.Size.Width && bounds.Size.Width < (_wrapWidth ?? Pixels.MaxValue)))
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
