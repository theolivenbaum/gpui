using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gpui.Platform.MacOS;

/// <summary>
/// AppKit's own <c>objc_msgSend</c> shapes and symbols; the runtime and the shapes UIKit shares live in
/// <see cref="ObjC"/> (Gpui.Platform.Apple).
/// </summary>
[SupportedOSPlatform("macos")]
internal static unsafe class AppKit
{
    private static nint s_msgSend => ObjC.MsgSend;

    public static nint SendNextEvent(nint app, ulong mask, nint untilDate, nint mode, bool dequeue) =>
        ((delegate* unmanaged<nint, nint, ulong, nint, nint, byte, nint>)s_msgSend)(app, ObjC.Sel("nextEventMatchingMask:untilDate:inMode:dequeue:"), mask, untilDate, mode, dequeue ? (byte)1 : (byte)0);

    public static nint SendInitWindow(nint window, CGRect rect, ulong styleMask, ulong backing, bool defer) =>
        ((delegate* unmanaged<nint, nint, CGRect, ulong, ulong, byte, nint>)s_msgSend)(window, ObjC.Sel("initWithContentRect:styleMask:backing:defer:"), rect, styleMask, backing, defer ? (byte)1 : (byte)0);

    private static readonly Lazy<nint> s_appKit = new(() => NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit"));

    /// <summary>Loads AppKit, so that its classes (NSApplication, NSWindow, NSView, …) exist for <see cref="ObjC.Class"/>.</summary>
    public static void LoadAppKit() => _ = s_appKit.Value;

    /// <summary>The value of an AppKit <c>NSString *</c> constant such as <c>NSPasteboardNameFind</c>, or 0 if AppKit doesn't export it.</summary>
    public static nint AppKitString(string symbol)
    {
        if (!NativeLibrary.TryGetExport(s_appKit.Value, symbol, out nint address))
        {
            return 0;
        }
        // SAFETY: the export is a global `NSString *const`, valid for the life of the process.
        return *(nint*)address;
    }

    /// <summary><c>addSubview:positioned:relativeTo:</c>, whose middle argument is an <c>NSWindowOrderingMode</c>.</summary>
    public static void SendAddSubview(nint view, nint subview, long ordering, nint relativeTo) =>
        ((delegate* unmanaged<nint, nint, nint, long, nint, void>)s_msgSend)(view, ObjC.Sel("addSubview:positioned:relativeTo:"), subview, ordering, relativeTo);

    public static nint SendColor(double r, double g, double b, double a) =>
        ((delegate* unmanaged<nint, nint, double, double, double, double, nint>)s_msgSend)(ObjC.Class("NSColor"), ObjC.Sel("colorWithSRGBRed:green:blue:alpha:"), r, g, b, a);

    /// <summary><c>sortSubviewsUsingFunction:context:</c>, with a comparison function returning an <c>NSComparisonResult</c>.</summary>
    public static void SendSortSubviews(nint view, delegate* unmanaged<nint, nint, nint, long> compare, nint context) =>
        ((delegate* unmanaged<nint, nint, delegate* unmanaged<nint, nint, nint, long>, nint, void>)s_msgSend)(view, ObjC.Sel("sortSubviewsUsingFunction:context:"), compare, context);
}
