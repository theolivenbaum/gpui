namespace Gpui.Examples.NativeView;

using NativeView = Gpui.NativeView;

public sealed record TogglePalette : IAction;

public sealed record DismissPalette : IAction;

/// <summary>
/// A live web view composited into a GPUI window beside GPUI content: a text box, a palette that opens over the page
/// (<c>cmd-shift-p</c>, reserved so the page can't keep it), a draggable divider, and the keys the page left for GPUI.
/// Rust shows a <c>WKWebView</c> on macOS and prints "Native views are only composited on macOS." elsewhere; here the
/// GPUI side always runs, and where <see cref="NativeView.TryCreate"/> fails (everywhere but macOS) the page's area says
/// so instead. TODO(port): Rust's page script that reports the page's background color to <c>SetBackground</c>.
/// </summary>
public sealed class NativeViewExample : IRender<NativeViewExample>
{
    public const string Unsupported = "Native views are only composited on macOS.";

    private readonly FocusHandle _textBoxFocus;
    private readonly FocusHandle _paletteFocus;
    private string _textBoxText = "";
    private string _paletteText = "";
    private FocusHandle? _focusBeforePalette;
    private bool _resizingSidebar;

    private readonly nint _webViewObject;

    public NativeViewExample(NativeView? webView, App cx, nint webViewObject = 0)
    {
        WebView = webView;
        _webViewObject = webView is null ? 0 : webViewObject;
        _textBoxFocus = cx.FocusHandle();
        _paletteFocus = cx.FocusHandle();
        // The page sees keys before GPUI does, so without this a page that handled this key would keep the palette shut.
        webView?.ReserveAction<TogglePalette>();
    }

    public NativeView? WebView { get; }

    public bool WebViewVisible { get; private set; } = true;

    public bool ShowingOtherPage { get; private set; }

    public Pixels SidebarWidth { get; private set; } = Px(240);

    public int PaletteClicks { get; private set; }

    public bool PaletteOpen => _focusBeforePalette is not null;

    public List<string> KeysLeftByPage { get; } = [];

    public string TextBoxText => _textBoxText;

    private void TogglePaletteAction(Window window, Context<NativeViewExample> cx)
    {
        if (_focusBeforePalette is not null)
        {
            DismissPaletteAction(window, cx);
            return;
        }
        _focusBeforePalette = window.FocusedHandle ?? _textBoxFocus;
        window.Focus(_paletteFocus);
        cx.Notify();
    }

    private void DismissPaletteAction(Window window, Context<NativeViewExample> cx)
    {
        if (_focusBeforePalette is { } previous)
        {
            _focusBeforePalette = null;
            window.Focus(previous);
            cx.Notify();
        }
    }

    private IIntoElement RenderPalette(Context<NativeViewExample> cx) =>
        Deferred(
            Anchored().Position(new Point<Pixels>(Px(170), Px(120))).Child(
                Div()
                    .WithId("palette")
                    .TrackFocus(_paletteFocus)
                    .OnMouseDownOut(cx.Listener<MouseDownEvent>((v, _, w, c) => v.DismissPaletteAction(w, c)))
                    .OnKeyDown(cx.Listener<KeyDownEvent>((v, e, _, c) =>
                    {
                        if (e.Keystroke.KeyChar is { } text)
                        {
                            v._paletteText += text;
                            c.Notify();
                        }
                    }))
                    .Occlude()
                    .W(Px(320))
                    .P4()
                    .Flex()
                    .FlexCol()
                    .Gap3()
                    .RoundedLg()
                    .ShadowXl()
                    .Bg(Rgb(0x1f2933))
                    .TextColor(White())
                    .Child("A GPUI palette over the page")
                    .Child(Div().P2().RoundedMd().Bg(Rgb(0x323f4b)).Child($"Typed: {_paletteText}"))
                    .Child(
                        Div()
                            .WithId("palette-button")
                            .P2()
                            .RoundedMd()
                            .Bg(Rgb(0x3e7bfa))
                            .CursorPointer()
                            .Child($"Clicked {PaletteClicks} times")
                            .OnClick(cx.Listener<ClickEvent>((v, _, _, c) =>
                            {
                                v.PaletteClicks++;
                                c.Notify();
                            })))))
        .WithPriority(1);

    public IIntoElement Render(Window window, Context<NativeViewExample> cx)
    {
        bool textBoxFocused = _textBoxFocus.IsFocused(window);
        return Div()
            .SizeFull()
            .Flex()
            .Bg(Rgb(0xf0f4f8))
            .TextColor(Rgb(0x1f2933))
            .OnAction<TogglePalette>(cx.Listener<TogglePalette>((v, _, w, c) => v.TogglePaletteAction(w, c)))
            .OnAction<DismissPalette>(cx.Listener<DismissPalette>((v, _, w, c) => v.DismissPaletteAction(w, c)))
            .OnKeyDown(cx.Listener<KeyDownEvent>((v, e, w, c) =>
            {
                if (v.WebView is { } webView && webView.FocusHandle.IsFocused(w))
                {
                    v.KeysLeftByPage.Add(e.Keystroke.ToString());
                    int excess = Math.Max(0, v.KeysLeftByPage.Count - 8);
                    v.KeysLeftByPage.RemoveRange(0, excess);
                    c.Notify();
                }
            }))
            .Child(
                Div()
                    .FlexNone()
                    .W(SidebarWidth)
                    .P4()
                    .Flex()
                    .FlexCol()
                    .Gap3()
                    .Child("GPUI content")
                    .Child(
                        Div()
                            .WithId("text-box")
                            .TrackFocus(_textBoxFocus)
                            .OnKeyDown(cx.Listener<KeyDownEvent>((v, e, _, c) =>
                            {
                                if (e.Keystroke.KeyChar is { } text)
                                {
                                    v._textBoxText += text;
                                    c.Notify();
                                }
                            }))
                            .OnClick(cx.Listener<ClickEvent>((v, _, w, _) => w.Focus(v._textBoxFocus)))
                            .MinH(Px(60))
                            .P2()
                            .RoundedMd()
                            .Border1()
                            .BorderColor(textBoxFocused ? Rgb(0x3e7bfa) : Rgb(0x9aa5b1))
                            .Bg(White())
                            .Child($"Click, then type: {_textBoxText}"))
                    .Child(
                        Div()
                            .WithId("toggle-web-view")
                            .P2()
                            .RoundedMd()
                            .Bg(Rgb(0xd9e2ec))
                            .CursorPointer()
                            .Child(WebViewVisible ? "Hide the web view" : "Show the web view")
                            .OnClick(cx.Listener<ClickEvent>((v, _, _, c) =>
                            {
                                v.WebViewVisible = !v.WebViewVisible;
                                c.Notify();
                            })))
                    .Child(
                        Div()
                            .WithId("load-other-page")
                            .P2()
                            .RoundedMd()
                            .Bg(Rgb(0xd9e2ec))
                            .CursorPointer()
                            .Child("Load the other page")
                            // Rust loads the other HTML page into the WKWebView here.
                            .OnClick(cx.Listener<ClickEvent>((v, _, _, _) =>
                            {
                                v.ShowingOtherPage = !v.ShowingOtherPage;
                                if (v._webViewObject != 0 && OperatingSystem.IsMacOS())
                                {
                                    AppKitViews.LoadHtml(v._webViewObject, v.ShowingOtherPage ? OtherPage : Page);
                                }
                            })))
                    .Child("cmd-shift-p toggles the palette, escape dismisses it.")
                    .Child($"Keys the page left for GPUI: {string.Join(' ', KeysLeftByPage)}"))
            .Child(
                Div()
                    .WithId("divider")
                    .FlexNone()
                    .W(Px(6))
                    .HFull()
                    .Bg(Rgb(0x9aa5b1))
                    .Cursor(CursorStyle.ResizeColumn)
                    .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((v, _, _, c) =>
                    {
                        v._resizingSidebar = true;
                        c.Notify();
                    })))
            .Child(
                Div()
                    .Flex1()
                    .MinW0()
                    .HFull()
                    .When(WebViewVisible, d => WebView is { } webView
                        ? d.Child(webView)
                        : d.Flex().ItemsCenter().JustifyCenter().TextColor(Rgb(0x52606d)).Child(Unsupported)))
            .When(_focusBeforePalette is not null, d => d.Child(RenderPalette(cx)))
            .When(_resizingSidebar, d => d.Child(
                Div()
                    .Absolute()
                    .Inset0()
                    .Occlude()
                    .Cursor(CursorStyle.ResizeColumn)
                    .OnMouseMove(cx.Listener<MouseMoveEvent>((v, e, _, c) =>
                    {
                        v.SidebarWidth = Px(Math.Clamp(e.Position.X.Value, 120, 600));
                        c.Notify();
                    }))
                    .OnMouseUp(MouseButton.Left, cx.Listener<MouseUpEvent>((v, _, _, c) =>
                    {
                        v._resizingSidebar = false;
                        c.Notify();
                    }))));
    }

    /// <summary>The platform view to embed: a <c>WKWebView</c> showing <see cref="Page"/> on macOS, 0 elsewhere.</summary>
    public static nint CreateWebView() => OperatingSystem.IsMacOS() ? AppKitViews.CreateWebView(Page) : 0;

    /// <summary>Rust's <c>OTHER_PAGE</c>.</summary>
    public const string OtherPage = """
        <!doctype html>
        <html>
          <body style="font: 15px -apple-system; margin: 24px; color: #eee; background: #204060">
            <h2>Another page</h2>
            <p><input placeholder="Type here" size="36" /></p>
          </body>
        </html>
        """;

    /// <summary>Rust's <c>PAGE</c>.</summary>
    public const string Page = """
        <!doctype html>
        <html>
          <body style="font: 15px -apple-system; margin: 24px; color: #222; background: #fdf6e3">
            <h2>A live WKWebView</h2>
            <p>
              <input placeholder="Type here, then press cmd-shift-p" size="36" autofocus />
            </p>
            <p><textarea rows="3" cols="38">A textarea with some text to select.</textarea></p>
            <p contenteditable style="border: 1px solid #999; padding: 6px">An editable paragraph.</p>
            <p><a href="https://example.com">A link, for the pointing-hand cursor</a></p>
            <p id="kept">This page keeps cmd-k for itself.</p>
            <button onclick="this.textContent = 'Clicked ' + (++window.clicks || (window.clicks = 1))">
              A page button
            </button>
            <button onclick="document.body.style.background = window.dark ? '#fdf6e3' : '#30343a'; document.body.style.color = window.dark ? '#222' : '#ddd'; window.dark = !window.dark">
              Toggle the page's colors
            </button>
            <script>
              document.addEventListener("keydown", (event) => {
                if (event.metaKey && event.key === "k") {
                  event.preventDefault();
                  window.keptCount = (window.keptCount || 0) + 1;
                  document.getElementById("kept").textContent =
                    "This page kept cmd-k " + window.keptCount + " times.";
                }
              });
              for (let line = 1; line <= 60; line++) {
                const paragraph = document.createElement("p");
                paragraph.textContent = "Scrollable line " + line;
                document.body.appendChild(paragraph);
              }
            </script>
          </body>
        </html>
        """;

    /// <summary>Builds the example around <paramref name="platformView"/>, falling back when it can't be embedded.</summary>
    public static Entity<NativeViewExample> Build(Window window, App cx, nint platformView)
    {
        NativeView? webView = null;
        if (platformView == 0 || !NativeView.TryCreate(platformView, window, cx, out webView))
        {
            Console.Error.WriteLine(Unsupported);
        }
        return cx.New(() => new NativeViewExample(webView, cx, platformView));
    }

    public static Entity<NativeViewExample> Build(Window window, App cx) => Build(window, cx, CreateWebView());

    public static void BindKeys(App cx) => cx.BindKeys(
        KeyBinding.Create("cmd-shift-p", new TogglePalette()),
        KeyBinding.Create("escape", new DismissPalette()));

    public static void Launch(App cx)
    {
        BindKeys(cx);
        _ = cx.OpenWindow(new WindowOptions(), Build);
        cx.Activate(true);
    }
}
