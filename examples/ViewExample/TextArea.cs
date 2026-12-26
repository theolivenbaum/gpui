// Port of crates/gpui/examples/view_example/example_text_area.rs.
//
// `TextArea` — a multi-line text box. Same `Editor` workhorse, taller chrome, and `Enter` inserts a newline
// instead of being ignored. Constructible from a string or an editor, exactly like `Input`.
using System.Text;

namespace Gpui.Examples.ViewExample;

public sealed class TextArea : IView
{
    private readonly Entity<StringBuilder>? _value;
    private readonly Entity<Editor>? _editor;
    private readonly int _rows;
    private Hsla? _color;

    private TextArea(Entity<StringBuilder>? value, Entity<Editor>? editor, int rows)
    {
        _value = value;
        _editor = editor;
        _rows = rows;
    }

    public static TextArea New(Entity<StringBuilder> value, int rows) => new(value, null, rows);

    /// <summary>Backed by an editor you own (Rust's <c>TextArea::editor</c>).</summary>
    public static TextArea ForEditor(Entity<Editor> editor, int rows) => new(null, editor, rows);

    public TextArea Color(Hsla color)
    {
        _color = color;
        return this;
    }

    public EntityId? EntityId => _value?.EntityId ?? _editor!.Value.EntityId;

    public IIntoElement Render(Window window, App cx)
    {
        Entity<Editor> editor = _editor ?? window.UseState<Editor>(cx, (w, ecx) => Editor.Over(_value!.Value, w, ecx));

        FocusHandle focusHandle = editor.Read(cx).FocusHandle;
        bool isFocused = focusHandle.IsFocused(window);
        Hsla textColor = _color ?? Hsla(0, 0, 0.1f, 1);
        Pixels rowHeight = Px(20);
        Pixels boxHeight = (rowHeight * _rows) + Px(16);

        Hsla border = isFocused ? Hsla(220f / 360f, 0.8f, 0.5f, 1) : Hsla(0, 0, 0.75f, 1);

        return Div()
            .WithId("text-area")
            .KeyContext("TextInput")
            .TrackFocus(focusHandle)
            .Cursor(CursorStyle.IBeam)
            .Map(Editor.StandardActions(editor))
            // Enter is the one binding that differs from a single-line input.
            .OnAction<Enter>((_, _, app) => editor.Update(app, (e, ecx) => e.InsertNewline(ecx)))
            .W(Px(400))
            .H(boxHeight)
            .P(Px(8))
            .Bg(White())
            .Border1()
            .BorderColor(border)
            .When(isFocused, d => d.Shadow(new BoxShadow(Hsla(220f / 360f, 0.8f, 0.5f, 0.3f), new Point<Pixels>(Px(0), Px(0)), Px(4), Px(1))))
            .Rounded(Px(4))
            .OverflowHidden()
            .LineHeight(rowHeight)
            .TextSize(Px(14))
            .TextColor(textColor)
            // The cache style is computed from the `rows` prop: change `rows` and the editor's cached bounds
            // change, busting its cache and re-laying out the text. (`Input` just uses `SizeFull()` — nothing to vary.)
            .Child(editor.Cached(new StyleRefinement().WFull().H(rowHeight * _rows)));
    }
}
