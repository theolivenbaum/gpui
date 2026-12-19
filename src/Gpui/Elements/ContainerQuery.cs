namespace Gpui;

/// <summary>
/// Fills its parent (100% × 100% by default) and renders its child from a callback that receives the
/// container's laid-out size, so layouts can switch on the space they get. Port of <c>container_query</c>.
/// </summary>
public sealed class ContainerQuery : Element, IStyled
{
    private readonly Func<Size<Pixels>, Window, App, IIntoElement> _render;
    private Element? _child;

    public ContainerQuery(Func<Size<Pixels>, Window, App, IIntoElement> render)
    {
        _render = render;
        Style.Width = Units.Relative(1);
        Style.Height = Units.Relative(1);
    }

    public StyleRefinement Style { get; } = new();

    protected override LayoutId RequestLayout(GlobalElementId? id, Window window, App cx)
    {
        Style style = Gpui.Style.Default;
        style.Refine(Style);
        return window.RequestLayout(style, []);
    }

    protected override void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        _child = _render(bounds.Size, window, cx).IntoElement();
        _child.LayoutAsRoot(new SizeOf<AvailableSpace>(AvailableSpace.Definite(bounds.Size.Width), AvailableSpace.Definite(bounds.Size.Height)), window, cx);
        _child.PrepaintAt(bounds.Origin, window, cx);
    }

    protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx) => _child?.PaintInternal(window, cx);
}

public static partial class Elements
{
    /// <summary>Renders a child chosen from the container's size. See <see cref="Gpui.ContainerQuery"/>.</summary>
    public static ContainerQuery ContainerQuery(Func<Size<Pixels>, Window, App, IIntoElement> render) => new(render);

    /// <summary>Text with styled ranges (Rust's <c>StyledText</c>); add ranges with <see cref="TextElement.WithHighlights"/>.</summary>
    public static TextElement StyledText(string text) => new(text);
}
