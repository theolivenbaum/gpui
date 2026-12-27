using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gpui.Platform.Apple;

/// <summary>
/// An <c>NSNotificationCenter</c> observation that calls a managed callback (what Rust does with
/// <c>addObserverForName:object:queue:usingBlock:</c>). Each observation is an instance of a small Objective-C class
/// whose <c>observe:</c> method finds its callback by the instance's address, so no heap block is needed. The callback
/// runs inside the poster's call (UIKit posts some notifications synchronously from its own callbacks): platform code
/// must only record work there and defer anything that touches GPUI to the foreground executor. Main thread only.
/// </summary>
[SupportedOSPlatform("macos")]
[SupportedOSPlatform("ios")]
public sealed unsafe class NotificationObserver : IDisposable
{
    private static readonly Dictionary<nint, NotificationObserver> s_byHandle = [];
    private static nint s_class;

    private readonly Action<nint> _callback;
    private nint _center;
    private nint _handle;

    private NotificationObserver(nint center, nint name, nint obj, Action<nint> callback)
    {
        _callback = callback;
        _center = ObjC.Send(center, "retain");
        _handle = ObjC.Send(ObjC.Send(Class, "alloc"), "init");
        s_byHandle[_handle] = this;
        // SAFETY: addObserver:selector:name:object: takes (id, SEL, NSNotificationName, id); the center keeps an
        // unretained reference to the observer until removeObserver:, which Dispose calls before releasing it.
        ((delegate* unmanaged<nint, nint, nint, nint, nint, nint, void>)ObjC.MsgSend)(
            _center, ObjC.Sel("addObserver:selector:name:object:"), _handle, ObjC.Sel("observe:"), name, obj);
    }

    /// <summary>
    /// Observes <paramref name="name"/> (an <c>NSString</c>) posted by <paramref name="obj"/> (0 for any sender) on the
    /// default center; <paramref name="callback"/> receives the <c>NSNotification</c>.
    /// </summary>
    public static NotificationObserver Observe(nint name, nint obj, Action<nint> callback) =>
        new(ObjC.Send(ObjC.Class("NSNotificationCenter"), "defaultCenter"), name, obj, callback);

    /// <summary>Like <see cref="Observe(nint, nint, Action{nint})"/>, on <paramref name="center"/> (tests use a private one).</summary>
    public static NotificationObserver Observe(nint center, nint name, nint obj, Action<nint> callback) => new(center, name, obj, callback);

    /// <summary>The value of a framework's exported <c>NSString *const</c> symbol, or 0 if it doesn't export it.</summary>
    public static nint StringConstant(string framework, string symbol)
    {
        if (!NativeLibrary.TryLoad(framework, out nint library) || !NativeLibrary.TryGetExport(library, symbol, out nint address))
        {
            return 0;
        }
        // SAFETY: the export is a global `NSString *const`, valid for the life of the process.
        return *(nint*)address;
    }

    private static nint Class
    {
        get
        {
            if (s_class == 0)
            {
                nint cls = ObjC.AllocateClass("NSObject", "GPUINotificationObserver");
                ObjC.AddMethod(cls, "observe:", (delegate* unmanaged<nint, nint, nint, void>)&Observed, "v@:@");
                ObjC.objc_registerClassPair(cls);
                s_class = cls;
            }
            return s_class;
        }
    }

    [UnmanagedCallersOnly]
    private static void Observed(nint self, nint selector, nint notification)
    {
        if (s_byHandle.TryGetValue(self, out NotificationObserver? observer))
        {
            observer._callback(notification);
        }
    }

    public void Dispose()
    {
        if (_handle == 0)
        {
            return;
        }
        ObjC.Send(_center, "removeObserver:", _handle);
        s_byHandle.Remove(_handle);
        ObjC.Send(_handle, "release");
        ObjC.Send(_center, "release");
        _handle = 0;
        _center = 0;
    }
}
