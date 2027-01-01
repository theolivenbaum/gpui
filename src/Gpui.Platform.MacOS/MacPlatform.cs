using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Gpui.Scheduler;

namespace Gpui.Platform.MacOS;

/// <summary>
/// The AppKit platform. The main thread runs its own event loop with
/// <c>nextEventMatchingMask:untilDate:inMode:dequeue:</c>, draining GPUI's main-thread queue
/// between events; other threads wake it by posting an application-defined event.
/// AppKit callbacks only record work, which the loop applies after <c>sendEvent:</c> returns.
/// </summary>
/// <remarks>UNTESTED: written on Linux; validate in a macOS session. TODO(port): Metal renderer, CoreText, menus, IME.</remarks>
[SupportedOSPlatform("macos")]
public sealed unsafe partial class MacPlatform : IPlatform
{
    private readonly MainThreadDispatcher _dispatcher = new();
    private readonly List<MacWindow> _windows = [];
    private nint _app;
    private bool _quit;

    public MacPlatform(IPlatformTextSystem textSystem)
    {
        // Nothing else loads AppKit into a .NET process (Rust links it): without this, objc_getClass("NSApplication") and
        // every other AppKit class are nil, and GPUI's view and window classes would be root classes.
        AppKit.LoadAppKit();
        TextSystem = textSystem;
        _dispatcher.Wake += PostWakeEvent;
        Displays = [new MacDisplay()];
    }

    public IDispatcher Dispatcher => _dispatcher;

    public IPlatformTextSystem TextSystem { get; }

    public IReadOnlyList<IPlatformDisplay> Displays { get; }

    public IPlatformDisplay? PrimaryDisplay => Displays[0];

    public WindowAppearance WindowAppearance => _app == 0 ? WindowAppearance.Light : MacAppearance.FromNative(ObjC.Send(_app, "effectiveAppearance"));

    private void PostWakeEvent()
    {
        nint app = _app;
        if (app == 0)
        {
            return;
        }
        // NSEventTypeApplicationDefined = 15; postEvent:atStart: may be called from any thread.
        nint evt = ((delegate* unmanaged<nint, nint, ulong, CGPoint, ulong, double, long, nint, short, long, long, nint>)NativeLibrary.GetExport(NativeLibrary.Load("/usr/lib/libobjc.A.dylib"), "objc_msgSend"))(
            ObjC.Class("NSEvent"), ObjC.Sel("otherEventWithType:location:modifierFlags:timestamp:windowNumber:context:subtype:data1:data2:"),
            15, default, 0, 0, 0, 0, 0, 0, 0);
        ((delegate* unmanaged<nint, nint, nint, byte, void>)NativeLibrary.GetExport(NativeLibrary.Load("/usr/lib/libobjc.A.dylib"), "objc_msgSend"))(
            app, ObjC.Sel("postEvent:atStart:"), evt, 0);
    }

    public void Run(Action onFinishLaunching)
    {
        nint pool = ObjC.Send(ObjC.Send(ObjC.Class("NSAutoreleasePool"), "alloc"), "init");
        _app = ObjC.Send(ObjC.Class("NSApplication"), "sharedApplication");
        ObjC.SendLong(_app, "setActivationPolicy:", 0); // NSApplicationActivationPolicyRegular
        ObjC.Send(_app, "finishLaunching");
        onFinishLaunching();
        nint mode = ObjC.NSString("kCFRunLoopDefaultMode");
        ObjC.Send(mode, "retain");
        nint distantFuture = ObjC.Send(ObjC.Class("NSDate"), "distantFuture");
        bool framePending = false;
        while (!_quit)
        {
            nint loopPool = ObjC.Send(ObjC.Send(ObjC.Class("NSAutoreleasePool"), "alloc"), "init");
            nint until = framePending ? ObjC.Send(ObjC.Class("NSDate"), "dateWithTimeIntervalSinceNow:", 0) : distantFuture;
            if (framePending)
            {
                until = ((delegate* unmanaged<nint, nint, double, nint>)NativeLibrary.GetExport(NativeLibrary.Load("/usr/lib/libobjc.A.dylib"), "objc_msgSend"))(
                    ObjC.Class("NSDate"), ObjC.Sel("dateWithTimeIntervalSinceNow:"), 1.0 / 60.0);
            }
            nint evt = AppKit.SendNextEvent(_app, ulong.MaxValue, until, mode, true);
            if (evt != 0)
            {
                ObjC.Send(_app, "sendEvent:", evt);
                ObjC.Send(_app, "updateWindows");
            }
            foreach (MacWindow window in _windows.ToArray())
            {
                window.ApplyPendingEvents();
            }
            _dispatcher.DrainMainThreadQueue(TimeSpan.FromMilliseconds(10));
            framePending = false;
            foreach (MacWindow window in _windows.ToArray())
            {
                framePending |= window.PresentIfRequested();
            }
            ObjC.Send(loopPool, "drain");
        }
        ObjC.Send(pool, "drain");
    }

    /// <summary>Mac apps keep running without windows until asked to quit.</summary>
    public bool QuitsAfterLastWindowByDefault => false;

    /// <summary>An <c>NSProcessInfo</c> user-initiated activity that allows idle system sleep (Rust's <c>AppleActivity::prevent_app_nap</c>).</summary>
    public ActivityGuard PreventAppNap(string reason) => AppleActivity.PreventAppNap(reason);

    public void Quit()
    {
        _quit = true;
        PostWakeEvent();
    }

    public void Activate(bool ignoringOtherApps)
    {
        if (_app != 0)
        {
            ObjC.SendBool(_app, "activateIgnoringOtherApps:", ignoringOtherApps);
        }
    }

    public IPlatformWindow OpenWindow(WindowId id, WindowParams options)
    {
        // Rust's macOS backend rejects anchored popups.
        if (options.Options.Kind == WindowKind.AnchoredPopup)
        {
            throw new Gpui.Popup.PopupNotSupportedException();
        }
        var window = new MacWindow(this, options);
        _windows.Add(window);
        return window;
    }

    internal void Forget(MacWindow window) => _windows.Remove(window);

    /// <summary>Ends the event loop's wait for the next event, so it applies the windows' deferred work.</summary>
    internal void WakeEventLoop() => PostWakeEvent();

    public void WriteClipboard(ClipboardKind kind, ClipboardItem item)
    {
        if (Pasteboard(kind) is not { } pasteboard || pasteboard == 0)
        {
            return;
        }
        ObjC.Send(pasteboard, "clearContents");
        ObjC.Send(pasteboard, "setString:forType:", ObjC.NSString(item.Text), ObjC.NSString("public.utf8-plain-text"));
    }

    public ClipboardItem? ReadClipboard(ClipboardKind kind)
    {
        if (Pasteboard(kind) is not { } pasteboard || pasteboard == 0)
        {
            return null;
        }
        string? text = ObjC.ToManagedString(ObjC.Send(pasteboard, "stringForType:", ObjC.NSString("public.utf8-plain-text")));
        return text is null ? null : new ClipboardItem(text);
    }

    /// <summary>
    /// For tests: the name of a private pasteboard used in place of the general one, so tests don't touch the user's
    /// clipboard or each other's (Rust's <c>TestPasteboard</c>). Make names with <see cref="UniqueTestPasteboardName"/>.
    /// </summary>
    internal string? TestPasteboardName { get; set; }

    /// <summary>
    /// A pasteboard name no other process uses (upstream 9c2b72f). AppKit's <c>pasteboardWithUniqueName</c> derives its
    /// name from <c>mach_absolute_time</c> alone, so test processes asking on the same clock tick shared a pasteboard; a
    /// random UUID can't collide.
    /// </summary>
    internal static string UniqueTestPasteboardName() => $"dev.gpui.test-pasteboard.{Guid.NewGuid():N}";

    /// <summary>The general pasteboard (or the test pasteboard), or the find pasteboard (<c>NSPasteboardNameFind</c>); macOS has no primary selection.</summary>
    private nint? Pasteboard(ClipboardKind kind) => kind switch
    {
        ClipboardKind.Standard => TestPasteboardName is { } testName
            ? ObjC.Send(ObjC.Class("NSPasteboard"), "pasteboardWithName:", ObjC.NSString(testName))
            : ObjC.Send(ObjC.Class("NSPasteboard"), "generalPasteboard"),
        ClipboardKind.Find => AppKit.AppKitString("NSPasteboardNameFind") is not 0 and var name
            ? ObjC.Send(ObjC.Class("NSPasteboard"), "pasteboardWithName:", name)
            : null,
        ClipboardKind.Primary => null,
    };

    public void OpenUrl(string url)
    {
        nint nsUrl = ObjC.Send(ObjC.Class("NSURL"), "URLWithString:", ObjC.NSString(url));
        ObjC.Send(ObjC.Send(ObjC.Class("NSWorkspace"), "sharedWorkspace"), "openURL:", nsUrl);
    }

    // TODO(port): NSOpenPanel / NSSavePanel.
    public Task<IReadOnlyList<string>?> PromptForPaths(PathPromptOptions options) => Task.FromResult<IReadOnlyList<string>?>(null);

    public Task<string?> PromptForNewPath(string directory, string? suggestedName) => Task.FromResult<string?>(null);

    private sealed class MacDisplay : IPlatformDisplay
    {
        public DisplayId Id => new(0);

        private static nint MainScreen => ObjC.Send(ObjC.Class("NSScreen"), "mainScreen");

        public Bounds<Pixels> Bounds
        {
            get
            {
                CGRect frame = ObjC.SendReturnRect(MainScreen, "frame");
                return new Bounds<Pixels>(new Point<Pixels>((float)frame.Origin.X, (float)frame.Origin.Y), new Size<Pixels>((float)frame.Size.Width, (float)frame.Size.Height));
            }
        }

        public Bounds<Pixels> VisibleBounds
        {
            get
            {
                CGRect frame = ObjC.SendReturnRect(MainScreen, "visibleFrame");
                return new Bounds<Pixels>(new Point<Pixels>((float)frame.Origin.X, (float)frame.Origin.Y), new Size<Pixels>((float)frame.Size.Width, (float)frame.Size.Height));
            }
        }

        public float ScaleFactor => (float)ObjC.SendReturnDouble(MainScreen, "backingScaleFactor");
    }
}
