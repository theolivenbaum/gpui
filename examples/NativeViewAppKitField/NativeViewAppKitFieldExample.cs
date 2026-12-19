namespace Gpui.Examples.NativeViewAppKitField;

/// <summary>Which of the three views has keyboard input.</summary>
public enum KeyboardInput
{
    AppKitField,
    Page,
    Gpui,
}

/// <summary>
/// An AppKit control outside GPUI keeping keyboard input beside a native view: a <c>WKWebView</c> fills the window and
/// an <c>NSTextView</c> GPUI knows nothing about sits in its top-right corner; the top line says which of the three
/// has keyboard input. Everything but that line is AppKit: Rust only builds it on macOS and prints "Native views are
/// only composited on macOS." elsewhere. Here the line and the fallback run everywhere; the AppKit views wait for the
/// C# macOS backend to composite native views (see TODO.md).
/// </summary>
public sealed class NativeViewAppKitFieldExample : IRender<NativeViewAppKitFieldExample>
{
    public const string Unsupported = "Native views are only composited on macOS.";

    private readonly Gpui.NativeView? _webView;

    public NativeViewAppKitFieldExample(Gpui.NativeView? webView, Window window, Context<NativeViewAppKitFieldExample> cx)
    {
        _webView = webView;
        if (webView is null)
        {
            return;
        }
        window.Focus(webView.FocusHandle);
        // Rust gives the AppKit field keyboard input after a second and reports whether it kept it half a second later.
        _ = cx.Spawn(async (self, acx) =>
        {
            TimeSpan elapsed = TimeSpan.Zero, step = TimeSpan.FromMilliseconds(250);
            while (true)
            {
                await acx.BackgroundExecutor.Timer(step);
                elapsed += step;
                bool updated = acx.Update(self, (v, c) =>
                {
                    KeyboardInput input = v.CurrentKeyboardInput(window);
                    if (elapsed == TimeSpan.FromMilliseconds(1500))
                    {
                        Console.WriteLine($"AppKit field kept keyboard input: {(input == KeyboardInput.AppKitField ? "true" : "false")}");
                    }
                    if (v.KeyboardInput != input)
                    {
                        v.KeyboardInput = input;
                        c.Notify();
                    }
                });
                if (!updated)
                {
                    return;
                }
            }
        });
    }

    public KeyboardInput KeyboardInput { get; private set; } = KeyboardInput.Gpui;

    /// <summary>
    /// Rust asks AppKit for the window's first responder. Without the AppKit views, the page has keyboard input when the
    /// native view's handle is focused, else GPUI does.
    /// </summary>
    private KeyboardInput CurrentKeyboardInput(Window window) =>
        _webView is { } webView && webView.FocusHandle.IsFocused(window) ? KeyboardInput.Page : KeyboardInput.Gpui;

    public IIntoElement Render(Window window, Context<NativeViewAppKitFieldExample> cx)
    {
        string keyboardInput = KeyboardInput switch
        {
            KeyboardInput.AppKitField => "the AppKit field",
            KeyboardInput.Page => "the page",
            KeyboardInput.Gpui => "GPUI",
        };
        return Div()
            .SizeFull()
            .Flex()
            .FlexCol()
            .Bg(Rgb(0x202428))
            .TextColor(Rgb(0xdddddd))
            .Child(Div().P(Px(8)).Child($"Keyboard input is with {keyboardInput}."))
            .Child(_webView is { } webView
                ? Div().Flex1().Child(webView)
                : Div().Flex1().Flex().ItemsCenter().JustifyCenter().Child(Unsupported));
    }

    public static Entity<NativeViewAppKitFieldExample> Build(Window window, App cx, nint platformView)
    {
        Gpui.NativeView? webView = null;
        if (platformView == 0 || !Gpui.NativeView.TryCreate(platformView, window, cx, out webView))
        {
            Console.Error.WriteLine(Unsupported);
        }
        return cx.New<NativeViewAppKitFieldExample>(c => new NativeViewAppKitFieldExample(webView, window, c));
    }

    /// <summary>The <c>WKWebView</c> to embed: 0 until the C# macOS backend composites native views.</summary>
    public static Entity<NativeViewAppKitFieldExample> Build(Window window, App cx) => Build(window, cx, 0);

    public static void Launch(App cx)
    {
        _ = cx.OpenWindow(new WindowOptions(), Build);
        cx.Activate(true);
    }
}
