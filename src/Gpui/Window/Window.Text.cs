namespace Gpui;

public sealed partial class Window
{
    // The action the current key down triggered, reported to keystroke observers.
    private IAction? _keystrokeAction;

    /// <summary>The line height of the current text style, in pixels (GPUI's <c>Window::line_height</c>).</summary>
    public Pixels LineHeight() => TextStyle().LineHeightInPixels(RemSize);
}
