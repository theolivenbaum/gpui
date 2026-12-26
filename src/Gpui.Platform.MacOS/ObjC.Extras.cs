using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Gpui.Platform.MacOS;

/// <summary>The <c>objc_msgSend</c> shapes for window chrome, native views and notifications.</summary>
[SupportedOSPlatform("macos")]
internal static unsafe partial class ObjC
{
    [LibraryImport(Lib)] private static partial nint objc_getProtocol(byte* name);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] private static partial bool class_addProtocol(nint cls, nint protocol);
    [LibraryImport(Lib)] public static partial nint object_getClass(nint obj);

    private static readonly nint s_msgSendSuper = NativeLibrary.GetExport(s_lib, "objc_msgSendSuper");

    /// <summary>The <c>struct objc_super</c> that <c>objc_msgSendSuper</c> takes: the receiver and the class to start the lookup at.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ObjCSuper
    {
        public nint Receiver;
        public nint SuperClass;
    }

    /// <summary>Adds a protocol such as <c>UNUserNotificationCenterDelegate</c> to a class being built, if the runtime knows it.</summary>
    public static void AddProtocol(nint cls, string protocol)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(protocol + "\0");
        fixed (byte* p = bytes)
        {
            nint proto = objc_getProtocol(p);
            if (proto != 0)
            {
                class_addProtocol(cls, proto);
            }
        }
    }

    public static bool SendReturnBool(nint receiver, string selector, nint arg) =>
        ((delegate* unmanaged<nint, nint, nint, byte>)s_msgSend)(receiver, Sel(selector), arg) != 0;

    public static bool RespondsTo(nint receiver, string selector) => SendReturnBool(receiver, "respondsToSelector:", Sel(selector));

    public static void SendRect(nint receiver, string selector, CGRect value) =>
        ((delegate* unmanaged<nint, nint, CGRect, void>)s_msgSend)(receiver, Sel(selector), value);

    public static void SendPoint(nint receiver, string selector, CGPoint value) =>
        ((delegate* unmanaged<nint, nint, CGPoint, void>)s_msgSend)(receiver, Sel(selector), value);

    public static void SendULong(nint receiver, string selector, ulong value) =>
        ((delegate* unmanaged<nint, nint, ulong, void>)s_msgSend)(receiver, Sel(selector), value);

    public static nint SendReturnObject(nint receiver, string selector, ulong arg) =>
        ((delegate* unmanaged<nint, nint, ulong, nint>)s_msgSend)(receiver, Sel(selector), arg);

    public static nint Send(nint receiver, string selector, nint a, nint b, nint c) =>
        ((delegate* unmanaged<nint, nint, nint, nint, nint, nint>)s_msgSend)(receiver, Sel(selector), a, b, c);

    public static nint Send(nint receiver, string selector, nint a, nint b, ulong c) =>
        ((delegate* unmanaged<nint, nint, nint, nint, ulong, nint>)s_msgSend)(receiver, Sel(selector), a, b, c);

    public static nint Send(nint receiver, string selector, nint a, nint b, nint c, ulong d) =>
        ((delegate* unmanaged<nint, nint, nint, nint, nint, ulong, nint>)s_msgSend)(receiver, Sel(selector), a, b, c, d);

    public static nint SendWithULong(nint receiver, string selector, ulong a, nint b) =>
        ((delegate* unmanaged<nint, nint, ulong, nint, nint>)s_msgSend)(receiver, Sel(selector), a, b);

    /// <summary><c>addSubview:positioned:relativeTo:</c>, whose middle argument is an <c>NSWindowOrderingMode</c>.</summary>
    public static void SendAddSubview(nint view, nint subview, long ordering, nint relativeTo) =>
        ((delegate* unmanaged<nint, nint, nint, long, nint, void>)s_msgSend)(view, Sel("addSubview:positioned:relativeTo:"), subview, ordering, relativeTo);

    public static CGPoint SendConvertPointToView(nint view, CGPoint point, nint toView) =>
        ((delegate* unmanaged<nint, nint, CGPoint, nint, CGPoint>)s_msgSend)(view, Sel("convertPoint:toView:"), point, toView);

    public static nint SendHitTest(nint view, CGPoint point) =>
        ((delegate* unmanaged<nint, nint, CGPoint, nint>)s_msgSend)(view, Sel("hitTest:"), point);

    public static nint SendColor(double r, double g, double b, double a) =>
        ((delegate* unmanaged<nint, nint, double, double, double, double, nint>)s_msgSend)(Class("NSColor"), Sel("colorWithSRGBRed:green:blue:alpha:"), r, g, b, a);

    /// <summary><c>sortSubviewsUsingFunction:context:</c>, with a comparison function returning an <c>NSComparisonResult</c>.</summary>
    public static void SendSortSubviews(nint view, delegate* unmanaged<nint, nint, nint, long> compare, nint context) =>
        ((delegate* unmanaged<nint, nint, delegate* unmanaged<nint, nint, nint, long>, nint, void>)s_msgSend)(view, Sel("sortSubviewsUsingFunction:context:"), compare, context);

    /// <summary>Sends a message to <paramref name="receiver"/>'s implementation in <paramref name="superClass"/> (Rust's <c>msg_send![super(this, ...)]</c>).</summary>
    public static nint SendSuper(nint receiver, nint superClass, string selector, nint arg)
    {
        var super = new ObjCSuper { Receiver = receiver, SuperClass = superClass };
        // SAFETY: `super` lives on the stack for the duration of the call, which only reads it.
        return ((delegate* unmanaged<ObjCSuper*, nint, nint, nint>)s_msgSendSuper)(&super, Sel(selector), arg);
    }

    public static bool SendSuperReturnBool(nint receiver, nint superClass, string selector)
    {
        var super = new ObjCSuper { Receiver = receiver, SuperClass = superClass };
        // SAFETY: as in SendSuper.
        return ((delegate* unmanaged<ObjCSuper*, nint, byte>)s_msgSendSuper)(&super, Sel(selector)) != 0;
    }

    public static bool SendSuperReturnBool(nint receiver, nint superClass, string selector, nint arg)
    {
        var super = new ObjCSuper { Receiver = receiver, SuperClass = superClass };
        // SAFETY: as in SendSuper.
        return ((delegate* unmanaged<ObjCSuper*, nint, nint, byte>)s_msgSendSuper)(&super, Sel(selector), arg) != 0;
    }

    public static void SendSuperVoid(nint receiver, nint superClass, string selector, nint arg)
    {
        var super = new ObjCSuper { Receiver = receiver, SuperClass = superClass };
        // SAFETY: as in SendSuper.
        ((delegate* unmanaged<ObjCSuper*, nint, nint, void>)s_msgSendSuper)(&super, Sel(selector), arg);
    }

    public static nint SendSuperHitTest(nint receiver, nint superClass, CGPoint point)
    {
        var super = new ObjCSuper { Receiver = receiver, SuperClass = superClass };
        // SAFETY: as in SendSuper.
        return ((delegate* unmanaged<ObjCSuper*, nint, CGPoint, nint>)s_msgSendSuper)(&super, Sel("hitTest:"), point);
    }

    /// <summary>An <c>NSArray</c> of the given objects (autoreleased).</summary>
    public static nint NSArray(ReadOnlySpan<nint> objects)
    {
        fixed (nint* p = objects)
        {
            // SAFETY: arrayWithObjects:count: copies (and retains) the objects before returning.
            return ((delegate* unmanaged<nint, nint, nint*, nuint, nint>)s_msgSend)(Class("NSArray"), Sel("arrayWithObjects:count:"), p, (nuint)objects.Length);
        }
    }

    /// <summary>Returns a rect from a message with one object argument (stret on x86-64).</summary>
    public static CGRect SendReturnRect(nint receiver, string selector, nint arg)
    {
        if (s_msgSendStret != 0)
        {
            CGRect rect;
            ((delegate* unmanaged<CGRect*, nint, nint, nint, void>)s_msgSendStret)(&rect, receiver, Sel(selector), arg);
            return rect;
        }
        return ((delegate* unmanaged<nint, nint, nint, CGRect>)s_msgSend)(receiver, Sel(selector), arg);
    }

    /// <summary>Whether <paramref name="obj"/> is an instance of <paramref name="className"/> or a subclass.</summary>
    public static bool IsKindOf(nint obj, string className) => obj != 0 && SendReturnBool(obj, "isKindOfClass:", Class(className));
}
