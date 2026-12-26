namespace Gpui;

/// <summary>A selection in UTF-16 offsets; <see cref="Reversed"/> means the cursor is at the start.</summary>
public readonly record struct Utf16Selection(Range Range, bool Reversed);

/// <summary>
/// Implemented by views that accept text input (Rust's <c>EntityInputHandler</c>). Ranges are in
/// UTF-16 code units, which is what platform text input systems use.
/// </summary>
public interface IEntityInputHandler<TSelf> where TSelf : class, IEntityInputHandler<TSelf>
{
    string? TextForRange(Range range, out Range? adjustedRange, Window window, Context<TSelf> cx);

    Utf16Selection? SelectedTextRange(bool ignoreDisabledInput, Window window, Context<TSelf> cx);

    Range? MarkedTextRange(Window window, Context<TSelf> cx);

    void UnmarkText(Window window, Context<TSelf> cx);

    void ReplaceTextInRange(Range? range, string text, Window window, Context<TSelf> cx);

    void ReplaceAndMarkTextInRange(Range? range, string newText, Range? newSelectedRange, Window window, Context<TSelf> cx);

    Bounds<Pixels>? BoundsForRange(Range rangeUtf16, Bounds<Pixels> elementBounds, Window window, Context<TSelf> cx);

    int? CharacterIndexForPoint(Point<Pixels> point, Window window, Context<TSelf> cx);
}

/// <summary>Type-erased text input target registered with <see cref="Window.HandleInput"/>.</summary>
public interface IInputHandler
{
    string? TextForRange(Range range, out Range? adjustedRange, Window window, App cx);

    Utf16Selection? SelectedTextRange(bool ignoreDisabledInput, Window window, App cx);

    Range? MarkedTextRange(Window window, App cx);

    void UnmarkText(Window window, App cx);

    void ReplaceTextInRange(Range? range, string text, Window window, App cx);

    void ReplaceAndMarkTextInRange(Range? range, string newText, Range? newSelectedRange, Window window, App cx);

    Bounds<Pixels>? BoundsForRange(Range rangeUtf16, Window window, App cx);

    int? CharacterIndexForPoint(Point<Pixels> point, Window window, App cx);
}

/// <summary>Routes text input to a view entity, as Rust's <c>ElementInputHandler</c>.</summary>
public sealed class ElementInputHandler<TView>(Entity<TView> view, Bounds<Pixels> elementBounds) : IInputHandler
    where TView : class, IEntityInputHandler<TView>
{
    public string? TextForRange(Range range, out Range? adjustedRange, Window window, App cx)
    {
        (string? text, Range? adjusted) = view.Update(cx, (v, vcx) =>
        {
            string? t = v.TextForRange(range, out Range? a, window, vcx);
            return (t, a);
        });
        adjustedRange = adjusted;
        return text;
    }

    public Utf16Selection? SelectedTextRange(bool ignoreDisabledInput, Window window, App cx) =>
        view.Update(cx, (v, vcx) => v.SelectedTextRange(ignoreDisabledInput, window, vcx));

    public Range? MarkedTextRange(Window window, App cx) => view.Update(cx, (v, vcx) => v.MarkedTextRange(window, vcx));

    public void UnmarkText(Window window, App cx) => view.Update(cx, (v, vcx) => v.UnmarkText(window, vcx));

    public void ReplaceTextInRange(Range? range, string text, Window window, App cx) =>
        view.Update(cx, (v, vcx) => v.ReplaceTextInRange(range, text, window, vcx));

    public void ReplaceAndMarkTextInRange(Range? range, string newText, Range? newSelectedRange, Window window, App cx) =>
        view.Update(cx, (v, vcx) => v.ReplaceAndMarkTextInRange(range, newText, newSelectedRange, window, vcx));

    public Bounds<Pixels>? BoundsForRange(Range rangeUtf16, Window window, App cx) =>
        view.Update(cx, (v, vcx) => v.BoundsForRange(rangeUtf16, elementBounds, window, vcx));

    public int? CharacterIndexForPoint(Point<Pixels> point, Window window, App cx) =>
        view.Update(cx, (v, vcx) => v.CharacterIndexForPoint(point, window, vcx));
}

/// <summary>Adapts the window's current input handler for the platform (IME, text services).</summary>
internal sealed class PlatformInputHandlerAdapter(Window window, IInputHandler handler) : IPlatformInputHandler
{
    public IInputHandler Handler { get; } = handler;

    private T Update<T>(Func<T> f) => window.App.Updating(f);

    public void ReplaceTextInRange(Range? range, string text) => Update(() => { Handler.ReplaceTextInRange(range, text, window, window.App); return 0; });

    public void ReplaceAndMarkTextInRange(Range? range, string text, Range? newSelectedRange) =>
        Update(() => { Handler.ReplaceAndMarkTextInRange(range, text, newSelectedRange, window, window.App); return 0; });

    public void UnmarkText() => Update(() => { Handler.UnmarkText(window, window.App); return 0; });

    public Bounds<Pixels>? BoundsForRange(Range range) => Update(() => Handler.BoundsForRange(range, window, window.App));

    public Utf16Selection? SelectedTextRange() => Update(() => Handler.SelectedTextRange(false, window, window.App));

    public Range? MarkedTextRange() => Update(() => Handler.MarkedTextRange(window, window.App));

    public string? TextForRange(Range range) => Update(() => Handler.TextForRange(range, out _, window, window.App));

    public string? TextForRange(Range range, out Range adjustedRange)
    {
        Range? adjusted = null;
        string? text = Update(() => Handler.TextForRange(range, out adjusted, window, window.App));
        adjustedRange = adjusted ?? range;
        return text;
    }

    public int? CharacterIndexForPoint(Point<Pixels> point) => Update(() => Handler.CharacterIndexForPoint(point, window, window.App));
}
