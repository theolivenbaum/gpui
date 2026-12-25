// Port of crates/gpui/examples/view_example/example_tests.rs (the first four tests), plus tests of the rest of
// the example: cursor blink on the TestDispatcher clock, focus, the text area, and the composed window.
using System.Text;
using Gpui.Examples.ViewExample;
using ViewInput = Gpui.Examples.ViewExample.Input;
using static Gpui.Elements;

namespace Gpui.Examples.Tests;

public class ViewExampleTests
{
    /// <summary>
    /// Two inputs, each backed by an editor we own (so the test can focus and read them). Proves data flows
    /// through the shared string and that sibling inputs stay isolated.
    /// </summary>
    private sealed class Harness : IRender<Harness>
    {
        public required Entity<Editor> A { get; init; }
        public required Entity<Editor> B { get; init; }

        public IIntoElement Render(Window window, Context<Harness> cx) =>
            Div()
                .Child(ViewInput.ForEditor(A))
                .Child(ViewInput.ForEditor(B));
    }

    private static void BindKeys(TestAppContext cx) =>
        cx.Update(app => app.BindKeys(
            KeyBinding.Create("backspace", new Backspace()),
            KeyBinding.Create("delete", new Delete()),
            KeyBinding.Create("left", new Left()),
            KeyBinding.Create("right", new Right()),
            KeyBinding.Create("home", new Home()),
            KeyBinding.Create("end", new End())));

    private static (Entity<Editor> Editor, Entity<StringBuilder> AValue, Entity<StringBuilder> BValue, VisualTestContext Cx) Setup(TestAppContext testCx)
    {
        BindKeys(testCx);

        (Entity<Harness> harness, VisualTestContext cx) = testCx.AddWindowView<Harness>((window, hcx) =>
        {
            Entity<StringBuilder> aValue = hcx.New(() => new StringBuilder());
            Entity<StringBuilder> bValue = hcx.New(() => new StringBuilder());
            Entity<Editor> a = hcx.New<Editor>(ecx => Editor.Over(aValue, window, ecx));
            Entity<Editor> b = hcx.New<Editor>(ecx => Editor.Over(bValue, window, ecx));
            return new Harness { A = a, B = b };
        });

        Entity<Editor> a = cx.ReadEntity(harness, (h, _) => h.A);
        Entity<Editor> b = cx.ReadEntity(harness, (h, _) => h.B);
        Entity<StringBuilder> aValue = cx.ReadEntity(a, (e, _) => e.Value);
        Entity<StringBuilder> bValue = cx.ReadEntity(b, (e, _) => e.Value);

        // Focus the first input's editor.
        cx.Update((window, app) =>
        {
            FocusHandle focusHandle = a.Read(app).FocusHandle;
            window.Focus(focusHandle);
        });
        // Focus listeners run after the frame that moved the focus.
        cx.RunUntilParkedWithFrame();

        return (a, aValue, bValue, cx);
    }

    [Fact]
    public void TypingUpdatesTheSharedString() => GpuiTest.Run(testCx =>
    {
        (Entity<Editor> editor, Entity<StringBuilder> aValue, _, VisualTestContext cx) = Setup(testCx);

        cx.SimulateInput("hello");

        cx.ReadEntity(aValue, (value, _) => Assert.Equal("hello", value.ToString()));
        cx.ReadEntity(editor, (editor, _) => Assert.Equal(5, editor.Cursor));
    });

    [Fact]
    public void SiblingInputsAreIsolated() => GpuiTest.Run(testCx =>
    {
        (_, Entity<StringBuilder> aValue, Entity<StringBuilder> bValue, VisualTestContext cx) = Setup(testCx);

        cx.SimulateInput("x");

        cx.ReadEntity(aValue, (value, _) => Assert.Equal("x", value.ToString()));
        cx.ReadEntity(bValue, (value, _) => Assert.True(value.ToString() == "", "typing in input A must not touch input B"));
    });

    [Fact]
    public void ExternalWritesClampTheCursor() => GpuiTest.Run(testCx =>
    {
        (Entity<Editor> editor, Entity<StringBuilder> aValue, _, VisualTestContext cx) = Setup(testCx);

        cx.SimulateInput("hello");
        cx.ReadEntity(editor, (editor, _) => Assert.Equal(5, editor.Cursor));

        // Write the shared value from outside the editor. Rust's cursor is a UTF-8 offset, so its old cursor (5)
        // lands inside "日本" (6 bytes) and clamps back to 3. Offsets here are UTF-16, where "日本" is 2 units:
        // the cursor clamps to the end.
        cx.Update((_, app) => aValue.Update(app, (value, vcx) =>
        {
            value.Clear().Append("日本");
            vcx.Notify();
        }));

        cx.ReadEntity(aValue, (value, _) => Assert.Equal("日本", value.ToString()));
        cx.ReadEntity(editor, (editor, _) => Assert.True(editor.Cursor == 2, "cursor must clamp to the end"));

        // The case Rust's test is about: the old cursor now points into the middle of a character (between the
        // two UTF-16 units of 😀), and the editor's observation must clamp it back onto a boundary.
        cx.SimulateKeystrokes("home");
        cx.SimulateInput("abc");
        cx.ReadEntity(editor, (editor, _) => Assert.Equal(3, editor.Cursor));
        cx.Update((_, app) => aValue.Update(app, (value, vcx) =>
        {
            value.Clear().Append("ab😀");
            vcx.Notify();
        }));
        cx.ReadEntity(editor, (editor, _) => Assert.True(editor.Cursor == 2, "cursor must clamp to a char boundary"));
    });

    [Fact]
    public void ArrowsMoveTheCursor() => GpuiTest.Run(testCx =>
    {
        (Entity<Editor> editor, _, _, VisualTestContext cx) = Setup(testCx);

        cx.SimulateInput("abc");
        cx.ReadEntity(editor, (editor, _) => Assert.Equal(3, editor.Cursor));

        cx.SimulateKeystrokes("left left");
        cx.ReadEntity(editor, (editor, _) => Assert.Equal(1, editor.Cursor));
    });

    // ---- Beyond the Rust tests ----------------------------------------------------------------------

    [Fact]
    public void EditingKeysWorkOnGraphemeClusters() => GpuiTest.Run(testCx =>
    {
        (Entity<Editor> editor, Entity<StringBuilder> aValue, _, VisualTestContext cx) = Setup(testCx);

        cx.SimulateInput("a👍🏽b");
        cx.SimulateKeystrokes("left left");
        // Left steps over the whole emoji + skin tone modifier (4 UTF-16 units).
        cx.ReadEntity(editor, (editor, _) => Assert.Equal(1, editor.Cursor));
        cx.SimulateKeystrokes("delete");
        cx.ReadEntity(aValue, (value, _) => Assert.Equal("ab", value.ToString()));
        cx.SimulateKeystrokes("end backspace backspace");
        cx.ReadEntity(aValue, (value, _) => Assert.Equal("", value.ToString()));
        cx.SimulateKeystrokes("backspace left");
        cx.ReadEntity(editor, (editor, _) => Assert.Equal(0, editor.Cursor));
        cx.SimulateInput("xyz");
        cx.SimulateKeystrokes("home right");
        cx.ReadEntity(editor, (editor, _) => Assert.Equal(1, editor.Cursor));
        cx.SimulateInput("-");
        cx.ReadEntity(aValue, (value, _) => Assert.Equal("x-yz", value.ToString()));
    });

    [Fact]
    public void CursorBlinksOnTheDispatcherClockWhileFocused() => GpuiTest.Run(testCx =>
    {
        (Entity<Editor> editor, _, _, VisualTestContext cx) = Setup(testCx);
        bool Visible() => cx.ReadEntity(editor, (e, _) => e.CursorVisible);
        // The 1.5px cursor (snapped to whole device pixels), one line (20px) tall.
        int CursorQuads() => cx.Window.RenderedScene.Quads.AsReadOnlySpan().ToArray().Count(q => q.Bounds.Size.Width.Value <= 2 && q.Bounds.Size.Height.Value == 20);

        // Focusing starts the blink with the cursor shown. Focus listeners run after the frame that moved the
        // focus (as in GPUI) and starting the blink doesn't notify, so the cursor is painted from the next frame.
        Assert.True(Visible());
        Assert.Equal(0, CursorQuads());

        testCx.AdvanceClock(Editor.BlinkInterval - TimeSpan.FromMilliseconds(1));
        Assert.True(Visible());
        testCx.AdvanceClock(TimeSpan.FromMilliseconds(1));
        cx.DrawIfDirty();
        Assert.False(Visible());
        Assert.Equal(0, CursorQuads());
        testCx.AdvanceClock(Editor.BlinkInterval);
        cx.DrawIfDirty();
        Assert.True(Visible());
        Assert.Equal(1, CursorQuads());
        testCx.AdvanceClock(Editor.BlinkInterval);
        cx.DrawIfDirty();
        Assert.Equal(0, CursorQuads());

        // Typing resets the blink: shown now, hidden a full interval later (the old loop is retired).
        testCx.AdvanceClock(TimeSpan.FromMilliseconds(300));
        cx.SimulateInput("a");
        cx.RunFrame();
        Assert.True(Visible());
        Assert.Equal(1, CursorQuads());
        testCx.AdvanceClock(TimeSpan.FromMilliseconds(300));
        Assert.True(Visible());
        testCx.AdvanceClock(Editor.BlinkInterval - TimeSpan.FromMilliseconds(300));
        Assert.False(Visible());
    });

    [Fact]
    public void BlurHidesTheCursorAndStopsTheBlink() => GpuiTest.Run(testCx =>
    {
        (Entity<Editor> a, _, _, VisualTestContext cx) = Setup(testCx);
        Entity<Editor> b = cx.ReadEntity(cx.Window.RootView.Entity.Downcast<Harness>(), (h, _) => h.B);

        cx.Update((window, app) => window.Focus(b.Read(app).FocusHandle));
        cx.RunUntilParkedWithFrame();
        Assert.False(cx.ReadEntity(a, (e, _) => e.CursorVisible));
        Assert.True(cx.ReadEntity(b, (e, _) => e.CursorVisible));
        for (int i = 0; i < 4; i++)
        {
            testCx.AdvanceClock(Editor.BlinkInterval);
            Assert.False(cx.ReadEntity(a, (e, _) => e.CursorVisible));
        }

        // Keys now go to B.
        cx.SimulateInput("b");
        Assert.Equal("b", cx.ReadEntity(b, (e, app) => e.Text(app)));
        Assert.Equal("", cx.ReadEntity(a, (e, app) => e.Text(app)));
    });

    [Fact]
    public void FocusedInputRegistersItsEditorAsTheInputHandler() => GpuiTest.Run(testCx =>
    {
        (_, _, _, VisualTestContext cx) = Setup(testCx);
        Assert.NotNull(cx.Window.InputHandler);
        IInputHandler handler = cx.Window.InputHandler!;
        cx.Update((window, app) => handler.ReplaceTextInRange(null, "hi", window, app));
        Assert.Equal("hi", cx.Update((window, app) => handler.TextForRange(new Range(0, 10), out _, window, app)));
        Assert.Equal(new Utf16Selection(new Range(2, 2), false), cx.Update((window, app) => handler.SelectedTextRange(false, window, app)));
    });

    private static (TestAppContext Cx, TestWindowHandle<ViewExampleView> Window) OpenExample()
    {
        (TestAppContext cx, TestWindowHandle<ViewExampleView> window) = ExampleHarness.Open(ViewExampleView.Build, 560, 480, ViewExampleView.BindKeys);
        ExampleHarness.AssertPainted(window.Scene);
        return (cx, window);
    }

    /// <summary>The y center of every input box (white quads), top to bottom: name, email, owned, bio, notes.</summary>
    private static Point<Pixels>[] Boxes(Scene scene) =>
        [.. scene.Quads.AsReadOnlySpan().ToArray()
            .Where(q => q.Background.SolidColor == Hsla.White)
            .OrderBy(q => q.Bounds.Origin.Y.Value)
            .Select(q => new Point<Pixels>(Px(q.Bounds.Origin.X.Value + 20), Px(q.Bounds.Center.Y.Value)))];

    [Fact]
    public void ExampleRendersEveryInputAndTextArea()
    {
        (_, TestWindowHandle<ViewExampleView> window) = OpenExample();
        Assert.Equal(5, Boxes(window.Scene).Length);
    }

    [Fact]
    public void ClickingAnInputFocusesItAndTypingEditsItsValue()
    {
        (TestAppContext cx, TestWindowHandle<ViewExampleView> window) = OpenExample();
        Point<Pixels>[] boxes = Boxes(window.Scene);

        // The "owned" input: its cursor is read by the CursorReadout beside it.
        window.SimulateClick(boxes[2]);
        window.SimulateKeystrokes("end");
        window.SimulateInput("!");
        AssertFocusedEditor(cx, window, "editable!", 9);

        // The name input is backed by a bare string: its editor lives in UseState under the string's identity.
        window.SimulateClick(boxes[0]);
        window.SimulateInput("Ada");
        AssertFocusedEditor(cx, window, "Ada", 3);
        window.SimulateKeystrokes("left backspace");
        AssertFocusedEditor(cx, window, "Aa", 1);

        // The email input's editor is another one, seeded from its own string.
        window.SimulateClick(boxes[1]);
        window.SimulateKeystrokes("home delete delete");
        AssertFocusedEditor(cx, window, "@example.com", 0);

        // Each input kept its own state.
        window.SimulateClick(boxes[0]);
        window.SimulateKeystrokes("end");
        AssertFocusedEditor(cx, window, "Aa", 2);
    }

    [Fact]
    public void EnterInsertsANewlineOnlyInTextAreas()
    {
        (TestAppContext cx, TestWindowHandle<ViewExampleView> window) = OpenExample();
        Point<Pixels>[] boxes = Boxes(window.Scene);

        window.SimulateClick(boxes[4]);
        window.SimulateKeystrokes("end enter");
        window.SimulateInput("x");
        AssertFocusedEditor(cx, window, "multi\nline\nx", 12);

        window.SimulateClick(boxes[3]);
        window.SimulateKeystrokes("enter");
        window.SimulateInput("y");
        AssertFocusedEditor(cx, window, "\ny", 2);

        window.SimulateClick(boxes[2]);
        window.SimulateKeystrokes("enter");
        AssertFocusedEditor(cx, window, "editable", 0);
    }

    /// <summary>Asserts the focused editor (the window's input handler) holds <paramref name="text"/> with the cursor at <paramref name="cursor"/>.</summary>
    private static void AssertFocusedEditor(TestAppContext cx, TestWindowHandle<ViewExampleView> window, string text, int cursor)
    {
        IInputHandler? handler = window.Window.InputHandler;
        Assert.NotNull(handler);
        Assert.Equal(text, cx.Update(app => handler.TextForRange(new Range(0, 1000), out _, window.Window, app)));
        Assert.Equal(new Range(cursor, cursor), cx.Update(app => handler.SelectedTextRange(false, window.Window, app))!.Value.Range);
    }
}
