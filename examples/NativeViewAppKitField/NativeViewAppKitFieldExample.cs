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
/// only composited on macOS." elsewhere. Here the line and the fallback run everywhere, and the AppKit views on macOS.
/// </summary>
public sealed class NativeViewAppKitFieldExample : IRender<NativeViewAppKitFieldExample>
{
    public const string Unsupported = "Native views are only composited on macOS.";

    private readonly Gpui.NativeView? _webView;
    private readonly nint _webViewObject;
    private readonly nint _appKitField;

    public NativeViewAppKitFieldExample(Gpui.NativeView? webView, Window window, Context<NativeViewAppKitFieldExample> cx, nint webViewObject = 0)
    {
        _webView = webView;
        if (webView is null)
        {
            return;
        }
        if (webViewObject != 0 && OperatingSystem.IsMacOS())
        {
            // Attaching the web view put it in the GPUI window, whose content view takes the field.
            _webViewObject = webViewObject;
            _appKitField = AppKitViews.AddCornerTextView(webViewObject, "An AppKit field");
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
                    if (elapsed == TimeSpan.FromMilliseconds(1000) && v._appKitField != 0 && OperatingSystem.IsMacOS())
                    {
                        Console.WriteLine($"AppKit field took keyboard input: {(AppKitViews.MakeFirstResponder(v._appKitField) ? "true" : "false")}");
                    }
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
    private KeyboardInput CurrentKeyboardInput(Window window)
    {
        if (_appKitField != 0 && OperatingSystem.IsMacOS())
        {
            return AppKitViews.HasKeyboardInput(_appKitField) ? KeyboardInput.AppKitField
                : AppKitViews.HasKeyboardInput(_webViewObject) ? KeyboardInput.Page
                : KeyboardInput.Gpui;
        }
        return _webView is { } webView && webView.FocusHandle.IsFocused(window) ? KeyboardInput.Page : KeyboardInput.Gpui;
    }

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
        return cx.New<NativeViewAppKitFieldExample>(c => new NativeViewAppKitFieldExample(webView, window, c, platformView));
    }

    /// <summary>The <c>WKWebView</c> to embed (Rust's <c>PAGE</c>) on macOS; 0 elsewhere.</summary>
    public static Entity<NativeViewAppKitFieldExample> Build(Window window, App cx) =>
        Build(window, cx, OperatingSystem.IsMacOS() ? AppKitViews.CreateWebView(Page) : 0);

    public const string Page = """
        <!doctype html>
        <html>
          <body style="font: 15px -apple-system; margin: 24px">
            <p><input placeholder="A field in the page" size="36" autofocus /></p>
          </body>
        </html>
        """;

    public static void Launch(App cx)
    {
        _ = cx.OpenWindow(new WindowOptions(), Build);
        cx.Activate(true);
    }
}
