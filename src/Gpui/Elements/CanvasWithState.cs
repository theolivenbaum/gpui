namespace Gpui;

/// <summary>
/// A canvas with a prepaint callback whose result (e.g. a hitbox) is handed to the paint callback, like
/// Rust's two-callback <c>canvas(prepaint, paint)</c>.
/// </summary>
public sealed class Canvas<TState>(Func<Bounds<Pixels>, Window, App, TState> prepaint, Action<Bounds<Pixels>, TState, Window, App> paint)
    : Element, IStyled
{
    private TState? _state;

    public StyleRefinement Style { get; } = new();

    protected override LayoutId RequestLayout(GlobalElementId? id, Window window, App cx)
    {
        Style style = Gpui.Style.Default;
        style.Refine(Style);
        return window.RequestLayout(style, []);
    }

    protected override void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx) =>
        _state = prepaint(bounds, window, cx);

    protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx) =>
        paint(bounds, _state!, window, cx);
}

public static partial class Elements
{
    /// <summary>A canvas whose prepaint result is passed to paint (Rust's <c>canvas(prepaint, paint)</c>).</summary>
    public static Canvas<TState> Canvas<TState>(Func<Bounds<Pixels>, Window, App, TState> prepaint, Action<Bounds<Pixels>, TState, Window, App> paint) =>
        new(prepaint, paint);
}
