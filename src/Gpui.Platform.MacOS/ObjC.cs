using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Gpui.Platform.MacOS;

[StructLayout(LayoutKind.Sequential)]
internal struct CGPoint(double x, double y)
{
    public double X = x;
    public double Y = y;
}

[StructLayout(LayoutKind.Sequential)]
internal struct CGSize(double width, double height)
{
    public double Width = width;
    public double Height = height;
}

[StructLayout(LayoutKind.Sequential)]
internal struct CGRect(double x, double y, double width, double height)
{
    public CGPoint Origin = new(x, y);
    public CGSize Size = new(width, height);
}

/// <summary>
/// The Objective-C runtime and the typed <c>objc_msgSend</c> shapes the backend needs. Each shape
/// is a function pointer cast of <c>objc_msgSend</c>, the documented way to call it from C.
/// </summary>
[SupportedOSPlatform("macos")]
internal static unsafe partial class ObjC
{
    private const string Lib = "/usr/lib/libobjc.A.dylib";

    [LibraryImport(Lib)] private static partial nint objc_getClass(byte* name);
    [LibraryImport(Lib)] private static partial nint sel_registerName(byte* name);
    [LibraryImport(Lib)] public static partial nint objc_allocateClassPair(nint superclass, byte* name, nint extraBytes);
    [LibraryImport(Lib)] public static partial void objc_registerClassPair(nint cls);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static partial bool class_addMethod(nint cls, nint sel, void* imp, byte* types);

    private static readonly nint s_lib = NativeLibrary.Load(Lib);
    private static readonly nint s_msgSend = NativeLibrary.GetExport(s_lib, "objc_msgSend");
    private static readonly nint s_msgSendStret = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? NativeLibrary.GetExport(s_lib, "objc_msgSend_stret") : 0;

    public static nint Class(string name)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(name + "\0");
        fixed (byte* p = bytes)
        {
            return objc_getClass(p);
        }
    }

    private static readonly Dictionary<string, nint> s_selectors = [];

    public static nint Sel(string name)
    {
        if (!s_selectors.TryGetValue(name, out nint sel))
        {
            byte[] bytes = Encoding.UTF8.GetBytes(name + "\0");
            fixed (byte* p = bytes)
            {
                sel = sel_registerName(p);
            }
            s_selectors[name] = sel;
        }
        return sel;
    }

    public static nint Send(nint receiver, string selector) =>
        ((delegate* unmanaged<nint, nint, nint>)s_msgSend)(receiver, Sel(selector));

    public static nint Send(nint receiver, string selector, nint arg) =>
        ((delegate* unmanaged<nint, nint, nint, nint>)s_msgSend)(receiver, Sel(selector), arg);

    public static nint Send(nint receiver, string selector, nint a, nint b) =>
        ((delegate* unmanaged<nint, nint, nint, nint, nint>)s_msgSend)(receiver, Sel(selector), a, b);

    public static nint SendNextEvent(nint app, ulong mask, nint untilDate, nint mode, bool dequeue) =>
        ((delegate* unmanaged<nint, nint, ulong, nint, nint, byte, nint>)s_msgSend)(app, Sel("nextEventMatchingMask:untilDate:inMode:dequeue:"), mask, untilDate, mode, dequeue ? (byte)1 : (byte)0);

    public static void SendBool(nint receiver, string selector, bool value) =>
        ((delegate* unmanaged<nint, nint, byte, void>)s_msgSend)(receiver, Sel(selector), value ? (byte)1 : (byte)0);

    public static void SendLong(nint receiver, string selector, long value) =>
        ((delegate* unmanaged<nint, nint, long, void>)s_msgSend)(receiver, Sel(selector), value);

    public static void SendDouble(nint receiver, string selector, double value) =>
        ((delegate* unmanaged<nint, nint, double, void>)s_msgSend)(receiver, Sel(selector), value);

    public static void SendSize(nint receiver, string selector, CGSize value) =>
        ((delegate* unmanaged<nint, nint, CGSize, void>)s_msgSend)(receiver, Sel(selector), value);

    public static nint SendInitWindow(nint window, CGRect rect, ulong styleMask, ulong backing, bool defer) =>
        ((delegate* unmanaged<nint, nint, CGRect, ulong, ulong, byte, nint>)s_msgSend)(window, Sel("initWithContentRect:styleMask:backing:defer:"), rect, styleMask, backing, defer ? (byte)1 : (byte)0);

    public static bool SendReturnBool(nint receiver, string selector) =>
        ((delegate* unmanaged<nint, nint, byte>)s_msgSend)(receiver, Sel(selector)) != 0;

    public static ulong SendReturnULong(nint receiver, string selector) =>
        ((delegate* unmanaged<nint, nint, ulong>)s_msgSend)(receiver, Sel(selector));

    public static long SendReturnLong(nint receiver, string selector) =>
        ((delegate* unmanaged<nint, nint, long>)s_msgSend)(receiver, Sel(selector));

    public static float SendReturnFloat(nint receiver, string selector) =>
        ((delegate* unmanaged<nint, nint, float>)s_msgSend)(receiver, Sel(selector));

    public static double SendReturnDouble(nint receiver, string selector) =>
        ((delegate* unmanaged<nint, nint, double>)s_msgSend)(receiver, Sel(selector));

    public static CGPoint SendReturnPoint(nint receiver, string selector) =>
        ((delegate* unmanaged<nint, nint, CGPoint>)s_msgSend)(receiver, Sel(selector));

    public static CGPoint SendConvertPoint(nint view, CGPoint point, nint fromView) =>
        ((delegate* unmanaged<nint, nint, CGPoint, nint, CGPoint>)s_msgSend)(view, Sel("convertPoint:fromView:"), point, fromView);

    /// <summary>Methods returning NSRect use the stret variant on x86-64 (the struct is 32 bytes).</summary>
    public static CGRect SendReturnRect(nint receiver, string selector)
    {
        if (s_msgSendStret != 0)
        {
            CGRect rect;
            ((delegate* unmanaged<CGRect*, nint, nint, void>)s_msgSendStret)(&rect, receiver, Sel(selector));
            return rect;
        }
        return ((delegate* unmanaged<nint, nint, CGRect>)s_msgSend)(receiver, Sel(selector));
    }

    public static nint NSString(string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value + "\0");
        fixed (byte* p = bytes)
        {
            // SAFETY: stringWithUTF8String copies the NUL-terminated bytes.
            return ((delegate* unmanaged<nint, nint, byte*, nint>)s_msgSend)(Class("NSString"), Sel("stringWithUTF8String:"), p);
        }
    }

    private static readonly Lazy<nint> s_appKit = new(() => NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit"));

    /// <summary>Loads AppKit, so that its classes (NSApplication, NSWindow, NSView, …) exist for <see cref="Class"/>.</summary>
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

    public static string? ToManagedString(nint nsString)
    {
        if (nsString == 0)
        {
            return null;
        }
        nint utf8 = Send(nsString, "UTF8String");
        return utf8 == 0 ? null : Marshal.PtrToStringUTF8(utf8);
    }

    public static void AddMethod(nint cls, string selector, void* implementation, string types)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(types + "\0");
        fixed (byte* t = bytes)
        {
            class_addMethod(cls, Sel(selector), implementation, t);
        }
    }

    public static nint AllocateClass(string superclass, string name)
    {
        // A nil superclass would make a root class that answers nothing, not even +initialize.
        nint super = Class(superclass);
        if (super == 0)
        {
            throw new InvalidOperationException($"Objective-C class {superclass} not found (is its framework loaded?)");
        }
        byte[] bytes = Encoding.ASCII.GetBytes(name + "\0");
        fixed (byte* p = bytes)
        {
            return objc_allocateClassPair(super, p, 0);
        }
    }
}

[SupportedOSPlatform("macos")]
internal static unsafe partial class CoreGraphics
{
    private const string Lib = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";

    [LibraryImport(Lib)] public static partial nint CGColorSpaceCreateDeviceRGB();
    [LibraryImport(Lib)] public static partial void CGColorSpaceRelease(nint space);
    [LibraryImport(Lib)] public static partial nint CGBitmapContextCreate(void* data, nuint width, nuint height, nuint bitsPerComponent, nuint bytesPerRow, nint space, uint bitmapInfo);
    [LibraryImport(Lib)] public static partial nint CGBitmapContextCreateImage(nint context);
    [LibraryImport(Lib)] public static partial void CGContextRelease(nint context);
    [LibraryImport(Lib)] public static partial void CGImageRelease(nint image);

    /// <summary>kCGImageAlphaPremultipliedFirst | kCGBitmapByteOrder32Little: BGRA premultiplied in memory.</summary>
    public const uint BitmapInfoBgraPremultiplied = 2 | (2 << 12);
}

[SupportedOSPlatform("macos")]
internal static partial class CoreFoundation
{
    private const string Lib = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    [LibraryImport(Lib)] public static partial nint CFRunLoopGetMain();
    [LibraryImport(Lib)] public static partial void CFRunLoopWakeUp(nint runLoop);
}
