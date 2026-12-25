using Gpui.Examples.Input;

namespace Gpui.Examples.Tests;

public class InputTests
{
    private static (TestAppContext Cx, TestWindowHandle<InputExample> Window, Entity<TextInput> Input) Open()
    {
        (TestAppContext cx, TestWindowHandle<InputExample> window) = ExampleHarness.Open(InputExample.Build, 300, 300, InputExample.BindKeys);
        cx.Update(app => InputExample.AfterOpen(window.Handle, app));
        cx.RunUntilParked();
        window.DrawIfDirty();
        Entity<TextInput> input = cx.Update(app => window.RootView.Read(app).TextInput);
        return (cx, window, input);
    }

    private static TextInput State(TestAppContext cx, Entity<TextInput> input) => cx.Update(app => input.Read(app));

    [Fact]
    public void RendersPlaceholderHeaderAndCursor()
    {
        (TestAppContext cx, TestWindowHandle<InputExample> window, Entity<TextInput> input) = Open();
        ExampleHarness.AssertPainted(window.Scene);
        Assert.True(State(cx, input).FocusHandle.IsFocused(window.Window));
        Assert.NotNull(State(cx, input).LastLayout);
        Assert.Equal("Type here...", State(cx, input).LastLayout!.Text);
        Assert.Equal("Keyboard gpui.keyboard.example", "Keyboard " + cx.App.KeyboardLayout.Name);
        // The input handler is registered for the focused text input.
        Assert.NotNull(window.Window.InputHandler);
    }

    [Fact]
    public void TypingMovingSelectingAndDeleting()
    {
        (TestAppContext cx, TestWindowHandle<InputExample> window, Entity<TextInput> input) = Open();

        window.SimulateInput("hello");
        Assert.Equal("hello", State(cx, input).Content);
        Assert.Equal(new Range(5, 5), State(cx, input).SelectedRange);

        window.SimulateKeystrokes("left left");
        Assert.Equal(new Range(3, 3), State(cx, input).SelectedRange);
        window.SimulateInput("X");
        Assert.Equal("helXlo", State(cx, input).Content);

        window.SimulateKeystrokes("shift-left shift-left");
        Assert.Equal(new Range(2, 4), State(cx, input).SelectedRange);
        Assert.True(State(cx, input).SelectionReversed);

        window.SimulateKeystrokes("backspace");
        Assert.Equal("helo", State(cx, input).Content);
        Assert.Equal(new Range(2, 2), State(cx, input).SelectedRange);

        window.SimulateKeystrokes("home");
        window.SimulateKeystrokes("delete");
        Assert.Equal("elo", State(cx, input).Content);
        window.SimulateKeystrokes("end");
        Assert.Equal(new Range(3, 3), State(cx, input).SelectedRange);

        // Keystrokes are recorded, newest last.
        Assert.Contains(window.RootView.Read(cx.App).RecentKeystrokes, k => k.Key == "backspace");
    }

    [Fact]
    public void BackspaceRemovesWholeGraphemeClusters()
    {
        (TestAppContext cx, TestWindowHandle<InputExample> window, Entity<TextInput> input) = Open();
        window.SimulateInput("a👍🏽");
        Assert.Equal(5, State(cx, input).Content.Length);
        window.SimulateKeystrokes("backspace");
        Assert.Equal("a", State(cx, input).Content);
    }

    [Fact]
    public void ClipboardCopyCutPaste()
    {
        (TestAppContext cx, TestWindowHandle<InputExample> window, Entity<TextInput> input) = Open();
        window.SimulateInput("abc");
        window.SimulateKeystrokes("secondary-a secondary-c");
        Assert.Equal("abc", cx.App.ReadClipboard(ClipboardKind.Standard)?.Text);
        window.SimulateKeystrokes("secondary-x");
        Assert.Equal("", State(cx, input).Content);
        cx.Update(app => app.WriteClipboard(ClipboardKind.Standard, new ClipboardItem("x\ny")));
        window.SimulateKeystrokes("secondary-v secondary-v");
        Assert.Equal("x yx y", State(cx, input).Content);
    }

    [Fact]
    public void MouseDragSelects()
    {
        (TestAppContext cx, TestWindowHandle<InputExample> window, Entity<TextInput> input) = Open();
        window.SimulateInput("abcdef");
        Bounds<Pixels> bounds = State(cx, input).LastBounds!.Value;
        // The test text system advances 0.6em per glyph: 14.4px at 24px.
        Pixels y = bounds.Top + Px(5);
        window.SimulateMouseMove(new Point<Pixels>(bounds.Left + Px(15), y));
        window.SimulateInput(new MouseDownEvent(MouseButton.Left, new Point<Pixels>(bounds.Left + Px(15), y), Modifiers.None));
        window.SimulateInput(new MouseMoveEvent(new Point<Pixels>(bounds.Left + Px(58), y), MouseButton.Left, Modifiers.None));
        Assert.Equal(new Range(1, 4), State(cx, input).SelectedRange);
        // Releasing outside still ends the selection (on_mouse_up_out).
        window.SimulateInput(new MouseUpEvent(MouseButton.Left, new Point<Pixels>(Px(150), Px(250)), Modifiers.None));
        Assert.False(State(cx, input).IsSelecting);
        window.SimulateInput(new MouseMoveEvent(new Point<Pixels>(bounds.Left + Px(80), y), null, Modifiers.None));
        Assert.Equal(new Range(1, 4), State(cx, input).SelectedRange);

        // Shift-click extends.
        window.SimulateInput(new MouseDownEvent(MouseButton.Left, new Point<Pixels>(bounds.Left + Px(80), y), Modifiers.Shift));
        Assert.Equal(new Range(1, 6), State(cx, input).SelectedRange);
    }

    [Fact]
    public void ImeMarkedTextIsRelativeToInsertion()
    {
        (TestAppContext cx, TestWindowHandle<InputExample> window, Entity<TextInput> input) = Open();
        window.SimulateInput("A🙂Z");
        IInputHandler handler = window.Window.InputHandler!;
        cx.Update(app => handler.ReplaceAndMarkTextInRange(new Range(1, 3), "é🙂", new Range(1, 3), window.Window, app));
        Assert.Equal("Aé🙂Z", State(cx, input).Content);
        Assert.Equal(new Range(1, 4), State(cx, input).MarkedRange);
        Assert.Equal(new Range(2, 4), State(cx, input).SelectedRange);
        cx.Update(app => handler.ReplaceAndMarkTextInRange(null, "", new Range(0, 0), window.Window, app));
        Assert.Equal("AZ", State(cx, input).Content);
        Assert.Null(State(cx, input).MarkedRange);
        Assert.Equal(new Range(1, 1), State(cx, input).SelectedRange);
    }

    [Fact]
    public void ResetClearsTextAndKeystrokes()
    {
        (TestAppContext cx, TestWindowHandle<InputExample> window, Entity<TextInput> input) = Open();
        window.SimulateInput("hi");
        Assert.NotEmpty(window.RootView.Read(cx.App).RecentKeystrokes);
        // The reset button is at the header's right edge.
        window.SimulateClick(new Point<Pixels>(Px(290), Px(10)));
        Assert.Equal("", State(cx, input).Content);
        Assert.Empty(window.RootView.Read(cx.App).RecentKeystrokes);
    }
}
