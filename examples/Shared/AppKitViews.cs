using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Gpui.Examples;

/// <summary>
/// The AppKit and WebKit views the native view examples embed, through the Objective-C runtime (Rust's examples use
/// objc2's <c>msg_send!</c>). macOS only; written on Linux, untested (see TODO.md).
/// </summary>
[SupportedOSPlatform("macos")]
public static unsafe class AppKitViews
{
    private static readonly nint s_objc = NativeLibrary.Load("/usr/lib/libobjc.A.dylib");
    private static readonly nint s_msgSend = NativeLibrary.GetExport(s_objc, "objc_msgSend");

    private static nint Class(string name)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(name + "\0");
        fixed (byte* p = bytes)
        {
            return ((delegate* unmanaged<byte*, nint>)NativeLibrary.GetExport(s_objc, "objc_getClass"))(p);
        }
    }

    private static nint Sel(string name)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(name + "\0");
        fixed (byte* p = bytes)
        {
            return ((delegate* unmanaged<byte*, nint>)NativeLibrary.GetExport(s_objc, "sel_registerName"))(p);
        }
    }

    private static nint Send(nint receiver, string selector) => ((delegate* unmanaged<nint, nint, nint>)s_msgSend)(receiver, Sel(selector));

    private static nint Send(nint receiver, string selector, nint a) => ((delegate* unmanaged<nint, nint, nint, nint>)s_msgSend)(receiver, Sel(selector), a);

    private static nint Send(nint receiver, string selector, nint a, nint b) => ((delegate* unmanaged<nint, nint, nint, nint, nint>)s_msgSend)(receiver, Sel(selector), a, b);

    private static nint NSString(string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value + "\0");
        fixed (byte* p = bytes)
        {
            // SAFETY: stringWithUTF8String: copies the NUL-terminated bytes.
            return ((delegate* unmanaged<nint, nint, byte*, nint>)s_msgSend)(Class("NSString"), Sel("stringWithUTF8String:"), p);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect(double x, double y, double width, double height)
    {
        public double X = x, Y = y, Width = width, Height = height;
    }

    /// <summary>A retained <c>WKWebView</c> showing <paramref name="html"/>, or 0 without WebKit.</summary>
    public static nint CreateWebView(string html)
    {
        if (!NativeLibrary.TryLoad("/System/Library/Frameworks/WebKit.framework/WebKit", out _) || Class("WKWebView") == 0)
        {
            return 0;
        }
        nint webView = Send(Send(Class("WKWebView"), "alloc"), "init");
        if (webView == 0)
        {
            return 0;
        }
        // A web view fills the area its page hasn't painted yet with the system's text background, which shows as a
        // sliver while it grows; without it, the window's native view background shows there instead.
        nint no = ((delegate* unmanaged<nint, nint, byte, nint>)s_msgSend)(Class("NSNumber"), Sel("numberWithBool:"), 0);
        Send(webView, "setValue:forKey:", no, NSString("drawsBackground"));
        LoadHtml(webView, html);
        return webView;
    }

    public static void LoadHtml(nint webView, string html) => Send(webView, "loadHTMLString:baseURL:", NSString(html), 0);

    /// <summary>
    /// Adds a retained 220 × 22 <c>NSTextView</c> with <paramref name="text"/> to the top-right corner of the window
    /// <paramref name="viewInWindow"/> is in, kept there as the window resizes (Rust's AppKit field). 0 if it isn't in one.
    /// </summary>
    public static nint AddCornerTextView(nint viewInWindow, string text)
    {
        nint window = Send(viewInWindow, "window");
        nint contentView = window == 0 ? 0 : Send(window, "contentView");
        if (contentView == 0)
        {
            return 0;
        }
        Rect bounds;
        if (RuntimeInformation.ProcessArchitecture == Architecture.X64)
        {
            // NSRect returns use objc_msgSend_stret on x86-64.
            ((delegate* unmanaged<Rect*, nint, nint, void>)NativeLibrary.GetExport(s_objc, "objc_msgSend_stret"))(&bounds, contentView, Sel("bounds"));
        }
        else
        {
            bounds = ((delegate* unmanaged<nint, nint, Rect>)s_msgSend)(contentView, Sel("bounds"));
        }
        bool flipped = ((delegate* unmanaged<nint, nint, byte>)s_msgSend)(contentView, Sel("isFlipped")) != 0;
        const double width = 220, height = 22;
        double top = flipped ? 8 : bounds.Height - height - 8;
        // A text view takes keyboard input itself, where a text field would pass it to an editor AppKit manages.
        nint field = ((delegate* unmanaged<nint, nint, Rect, nint>)s_msgSend)(Send(Class("NSTextView"), "alloc"), Sel("initWithFrame:"),
            new Rect(bounds.Width - width - 8, top, width, height));
        Send(field, "setString:", NSString(text));
        // NSViewMinXMargin, with NSViewMaxYMargin or NSViewMinYMargin.
        ((delegate* unmanaged<nint, nint, nuint, void>)s_msgSend)(field, Sel("setAutoresizingMask:"), flipped ? 1u | 32u : 1u | 8u);
        Send(contentView, "addSubview:", field);
        return field;
    }

    /// <summary>Gives <paramref name="view"/> keyboard input in its window; returns whether the window accepted.</summary>
    public static bool MakeFirstResponder(nint view)
    {
        nint window = Send(view, "window");
        return window != 0 && ((delegate* unmanaged<nint, nint, nint, byte>)s_msgSend)(window, Sel("makeFirstResponder:"), view) != 0;
    }

    /// <summary>Whether the first responder of <paramref name="view"/>'s window is <paramref name="view"/> or inside it.</summary>
    public static bool HasKeyboardInput(nint view)
    {
        nint window = Send(view, "window");
        nint responder = window == 0 ? 0 : Send(window, "firstResponder");
        if (responder == 0)
        {
            return false;
        }
        bool isView = ((delegate* unmanaged<nint, nint, nint, byte>)s_msgSend)(responder, Sel("isKindOfClass:"), Class("NSView")) != 0;
        return isView && ((delegate* unmanaged<nint, nint, nint, byte>)s_msgSend)(responder, Sel("isDescendantOf:"), view) != 0;
    }
}
