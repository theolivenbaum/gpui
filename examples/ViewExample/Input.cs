// Port of crates/gpui/examples/view_example/example_input.rs.
//
// `Input` — a single-line text input. The shaping layer over `Editor`.
//
// Construct it two ways, depending on how much state you want to own:
//   * `Input.New(value)`     — you hold just the string; the input allocates the `Editor` internally via
//                              `UseState`. Value readable, cursor hidden.
//   * `Input.ForEditor(editor)` — you hold the editor; cursor/selection are now yours to read and drive too
//                              (Rust's `Input::editor`).
//
// Either way the chrome is identical. Because the string (or editor) is the input's *identity*, the internal
// `UseState(Editor)` is collision-safe across any number of inputs.
using System.Text;

namespace Gpui.Examples.ViewExample;

public sealed class Input : IView
{
    private readonly Entity<StringBuilder>? _value;
    private readonly Entity<Editor>? _editor;
    private Pixels? _width;
    private Hsla? _color;

    private Input(Entity<StringBuilder>? value, Entity<Editor>? editor)
    {
        _value = value;
        _editor = editor;
    }

    /// <summary>Backed by a bare string; the editor is allocated internally.</summary>
    public static Input New(Entity<StringBuilder> value) => new(value, null);

    /// <summary>Backed by an editor you own (so you can read/drive its cursor).</summary>
    public static Input ForEditor(Entity<Editor> editor) => new(null, editor);

    public Input Width(Pixels width)
    {
        _width = width;
        return this;
    }

    public Input Color(Hsla color)
    {
        _color = color;
        return this;
    }

    public EntityId? EntityId => _value?.EntityId ?? _editor!.Value.EntityId;

    public IIntoElement Render(Window window, App cx)
    {
        // Get the editor: use the one we were handed, or allocate it under our own (string-derived) identity so
        // it persists and never collides.
        Entity<Editor> editor = _editor ?? window.UseState<Editor>(cx, (w, ecx) => Editor.Over(_value!.Value, w, ecx));

        FocusHandle focusHandle = editor.Read(cx).FocusHandle;
        bool isFocused = focusHandle.IsFocused(window);
        Hsla textColor = _color ?? Hsla(0, 0, 0.1f, 1);
        Pixels boxWidth = _width ?? Px(300);

        Hsla border = isFocused ? Hsla(220f / 360f, 0.8f, 0.5f, 1) : Hsla(0, 0, 0.75f, 1);

        return Div()
            .WithId("input")
            .KeyContext("TextInput")
            .TrackFocus(focusHandle)
            .Cursor(CursorStyle.IBeam)
            .Map(Editor.StandardActions(editor))
            .W(boxWidth)
            .H(Px(36))
            .Px(Px(8))
            .Bg(White())
            .Border1()
            .BorderColor(border)
            .When(isFocused, d => d.Shadow(new BoxShadow(Hsla(220f / 360f, 0.8f, 0.5f, 0.3f), new Point<Pixels>(Px(0), Px(0)), Px(4), Px(1))))
            .Rounded(Px(4))
            .OverflowHidden()
            .Flex()
            .ItemsCenter()
            .LineHeight(Px(20))
            .TextSize(Px(14))
            .TextColor(textColor)
            .Child(editor.Cached(new StyleRefinement().SizeFull()));
    }
}
