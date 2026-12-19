// Port of crates/gpui/examples/view_example/view_example_main.rs.
//
// View example — composing a text input from the `View` primitives.
//
// The whole point: a text input is deceptively complicated, and `IView` makes it easy to compose one. Three
// pieces, each shown in its own section:
//
//   * `Editor`  — the workhorse entity: cursor, blink, focus, keyboard, and a specialized text renderer. All
//                 the hard parts live here.
//   * `StringBuilder` — the data plane (Rust's `String`). `editor.Text(cx)` / `value.Read(cx)` get it out.
//   * `Input` / `TextArea` — the shaping layer. Each takes a string entity (and grows the editor internally)
//                 OR an `Editor` (so you can read the cursor).
using System.Text;

namespace Gpui.Examples.ViewExample;

public sealed record Backspace : IAction;
public sealed record Delete : IAction;
public sealed record Left : IAction;
public sealed record Right : IAction;
public sealed record Home : IAction;
public sealed record End : IAction;
public sealed record Enter : IAction;
public sealed record Quit : IAction;

/// <summary>
/// A tiny stateless view that reads an editor's cursor and is composed <em>beside</em> the thing editing it —
/// two views over one entity, zero wiring.
/// </summary>
public sealed class CursorReadout(Entity<Editor> editor) : IRenderOnce
{
    public IIntoElement Render(Window window, App cx)
    {
        int cursor = editor.Read(cx).Cursor;
        return Div()
            .TextSm()
            .TextColor(Hsla(0, 0, 0.45f, 1))
            .Child($"cursor @ {cursor}");
    }
}

/// <summary>The example's root view (Rust's <c>ViewExample</c>).</summary>
public sealed class ViewExampleView : IRender<ViewExampleView>
{
    public IIntoElement Render(Window window, Context<ViewExampleView> cx)
    {
        // The data plane: plain strings, allocated at the top by the hook.
        Entity<StringBuilder> name = window.UseState<StringBuilder>(cx, (_, _) => new StringBuilder());
        Entity<StringBuilder> email = window.UseState<StringBuilder>(cx, (_, _) => new StringBuilder("me@example.com"));
        Entity<StringBuilder> bio = window.UseState<StringBuilder>(cx, (_, _) => new StringBuilder());
        // Editors that own their own string internally — no extra wiring up top.
        Entity<Editor> notes = window.UseState<Editor>(cx, (w, ecx) => Editor.New("multi\nline", w, ecx));
        Entity<Editor> owned = window.UseState<Editor>(cx, (w, ecx) => Editor.New("editable", w, ecx));

        return Div()
            .Flex()
            .FlexCol()
            .SizeFull()
            .Bg(Rgb(0xf0f0f0))
            .P(Px(24))
            .Gap(Px(24))
            .Child(
                Section("Inputs — from a String (cursor stays internal)")
                    .Child(Input.New(name).Width(Px(320)))
                    .Child(Input.New(email).Width(Px(320)).Color(Hsla(0, 0, 0.3f, 1))))
            .Child(
                Section("Input — from an Editor (read its cursor beside it)").Child(
                    Div()
                        .Flex()
                        .ItemsCenter()
                        .Gap(Px(12))
                        .Child(Input.ForEditor(owned).Width(Px(320)))
                        .Child(new CursorReadout(owned))))
            .Child(
                Section("Text areas — from a String, or from an Editor")
                    .Child(TextArea.New(bio, 3))
                    .Child(
                        Div()
                            .Flex()
                            .ItemsStart()
                            .Gap(Px(12))
                            .Child(TextArea.ForEditor(notes, 3).Color(Hsla(250f / 360f, 0.7f, 0.4f, 1)))
                            .Child(new CursorReadout(notes))));
    }

    /// <summary>A labeled vertical section.</summary>
    private static Div Section(string title) =>
        Div().Flex().FlexCol().Gap(Px(8)).Child(
            Div()
                .TextSm()
                .TextColor(Hsla(0, 0, 0.3f, 1))
                .Child(title));

    public static void BindKeys(App cx) =>
        cx.BindKeys(
            KeyBinding.Create("backspace", new Backspace()),
            KeyBinding.Create("delete", new Delete()),
            KeyBinding.Create("left", new Left()),
            KeyBinding.Create("right", new Right()),
            KeyBinding.Create("home", new Home()),
            KeyBinding.Create("end", new End()),
            KeyBinding.Create("enter", new Enter()),
            // Rust binds cmd-q; "secondary" is cmd on macOS and ctrl elsewhere.
            KeyBinding.Create("secondary-q", new Quit()));

    public static Entity<ViewExampleView> Build(Window window, App cx) => cx.New(() => new ViewExampleView());

    public static void Launch(App cx)
    {
        BindKeys(cx);
        _ = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 560, 480), Build);
        cx.OnAction<Quit>((_, app) => app.Quit());
        cx.Activate(true);
    }
}
