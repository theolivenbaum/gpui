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

    /// <summary>Moves the selection to <paramref name="rangeUtf16"/> (Rust's <c>set_selected_text_range</c>), as touch selection handles do.</summary>
    void SetSelectedTextRange(Range rangeUtf16, Window window, Context<TSelf> cx)
    {
    }

    /// <summary>
    /// One rectangle per visual line of <paramref name="rangeUtf16"/>, for native selection UI (Rust's
    /// <c>selection_bounds_for_range</c>); empty when unavailable.
    /// </summary>
    IReadOnlyList<Bounds<Pixels>> SelectionBoundsForRange(Range rangeUtf16, Bounds<Pixels> elementBounds, Window window, Context<TSelf> cx) => [];

    /// <summary>The document's length in UTF-16 code units, if known (Rust's <c>text_length_utf16</c>).</summary>
    int? TextLengthUtf16(Window window, Context<TSelf> cx) => null;

    /// <summary>Whether the handler accepts text input now (Rust's <c>accepts_text_input</c>).</summary>
    bool AcceptsTextInput(Window window, Context<TSelf> cx) => true;

    /// <summary>
    /// The contiguous UTF-16 range around the selection that platform text input may read and edit (Rust's
    /// <c>text_input_editable_range</c>); null places no bound.
    /// </summary>
    Range? TextInputEditableRange(Window window, Context<TSelf> cx) => null;

    /// <summary>
    /// Preferences for platform text assistance (Rust's <c>text_input_configuration</c>): queried every frame and
    /// forwarded when it changes, so keep it cheap.
    /// </summary>
    TextInputConfiguration TextInputConfiguration(Window window, Context<TSelf> cx) => default;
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

    /// <inheritdoc cref="IEntityInputHandler{TSelf}.SetSelectedTextRange"/>
    void SetSelectedTextRange(Range rangeUtf16, Window window, App cx)
    {
    }

    /// <inheritdoc cref="IEntityInputHandler{TSelf}.SelectionBoundsForRange"/>
    IReadOnlyList<Bounds<Pixels>> SelectionBoundsForRange(Range rangeUtf16, Window window, App cx) => [];

    /// <inheritdoc cref="IEntityInputHandler{TSelf}.TextLengthUtf16"/>
    int? TextLengthUtf16(Window window, App cx) => null;

    /// <inheritdoc cref="IEntityInputHandler{TSelf}.AcceptsTextInput"/>
    bool AcceptsTextInput(Window window, App cx) => true;

    /// <inheritdoc cref="IEntityInputHandler{TSelf}.TextInputEditableRange"/>
    Range? TextInputEditableRange(Window window, App cx) => null;

    /// <inheritdoc cref="IEntityInputHandler{TSelf}.TextInputConfiguration"/>
    TextInputConfiguration TextInputConfiguration(Window window, App cx) => default;
}

/// <summary>Routes text input to a view entity, as Rust's <c>ElementInputHandler</c>.</summary>
public sealed class ElementInputHandler<TView>(Entity<TView> view, Bounds<Pixels> elementBounds) : IInputHandler, IFocusedInputElementBounds
    where TView : class, IEntityInputHandler<TView>
{
    Bounds<Pixels> IFocusedInputElementBounds.ElementBounds => elementBounds;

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

    public void SetSelectedTextRange(Range rangeUtf16, Window window, App cx) =>
        view.Update(cx, (v, vcx) => v.SetSelectedTextRange(rangeUtf16, window, vcx));

    public IReadOnlyList<Bounds<Pixels>> SelectionBoundsForRange(Range rangeUtf16, Window window, App cx) =>
        view.Update(cx, (v, vcx) => v.SelectionBoundsForRange(rangeUtf16, elementBounds, window, vcx));

    public int? TextLengthUtf16(Window window, App cx) => view.Update(cx, (v, vcx) => v.TextLengthUtf16(window, vcx));

    public bool AcceptsTextInput(Window window, App cx) => view.Update(cx, (v, vcx) => v.AcceptsTextInput(window, vcx));

    public Range? TextInputEditableRange(Window window, App cx) => view.Update(cx, (v, vcx) => v.TextInputEditableRange(window, vcx));

    public TextInputConfiguration TextInputConfiguration(Window window, App cx) => view.Update(cx, (v, vcx) => v.TextInputConfiguration(window, vcx));
}

/// <summary>Adapts the window's current input handler for the platform (IME, text services).</summary>
internal sealed class PlatformInputHandlerAdapter(Window window, IInputHandler handler, FocusId? focusId = null) : IPlatformInputHandler
{
    public IInputHandler Handler { get; } = handler;

    public FocusId? FocusId { get; } = focusId;

    private T Update<T>(Func<T> f) => window.App.Updating(f);

    // Port-only KeepFocusedInputVisible: platform edits move the caret.
    private T Edit<T>(Func<T> f)
    {
        window.NoteTextInputActivity();
        return window.App.Updating(f);
    }

    public void ReplaceTextInRange(Range? range, string text) => Edit(() => { Handler.ReplaceTextInRange(range, text, window, window.App); return 0; });

    public void ReplaceAndMarkTextInRange(Range? range, string text, Range? newSelectedRange) =>
        Edit(() => { Handler.ReplaceAndMarkTextInRange(range, text, newSelectedRange, window, window.App); return 0; });

    public void UnmarkText() => Edit(() => { Handler.UnmarkText(window, window.App); return 0; });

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

    public void SetSelectedTextRange(Range range) => Edit(() => { Handler.SetSelectedTextRange(range, window, window.App); return 0; });

    public IReadOnlyList<Bounds<Pixels>> SelectionBoundsForRange(Range range) => Update(() => Handler.SelectionBoundsForRange(range, window, window.App));

    public int? TextLengthUtf16() => Update(() => Handler.TextLengthUtf16(window, window.App));

    public Range? TextInputEditableRange() => Update(() => Handler.TextInputEditableRange(window, window.App));

    public bool QueryAcceptsFocusedTextInput() =>
        FocusId is { } id && window.FocusedId == id && Update(() => Handler.AcceptsTextInput(window, window.App));
}
