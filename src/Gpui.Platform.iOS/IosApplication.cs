using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gpui.Platform.iOS;

/// <summary>
/// The UIKit side of the application (Rust's <c>application.rs</c>): the app delegate and scene delegate classes that
/// <c>UIApplicationMain</c> instantiates by name (also when restoring a scene), the single connected window scene, and the
/// <c>CADisplayLink</c> that asks windows for frames while the scene is in the foreground. Delegate callbacks record
/// native state at once and hand GPUI the news on a later turn of the main queue; the frame request is the exception,
/// since a frame must be drawn inside the display link's callback.
/// </summary>
[SupportedOSPlatform("ios")]
internal sealed unsafe class IosApplication(IosPlatform platform)
{
    public const string AppDelegateClassName = "GPUIIosAppDelegate";
    public const string SceneDelegateClassName = "GPUIIosSceneDelegate";

    private static nint s_appDelegateClass, s_sceneDelegateClass;

    private nint _displayLink;

    public IosApplicationState State { get; } = new();

    /// <summary>The connected <c>UIWindowScene</c> (retained), or 0 before one connects.</summary>
    public nint Scene { get; private set; }

    /// <summary>Registers the delegate classes; UIKit can restore a scene delegate by class name without asking for a configuration.</summary>
    public static void RegisterClasses()
    {
        if (s_appDelegateClass != 0)
        {
            return;
        }
        string b = UIKit.BoolEncoding;
        nint app = ObjC.AllocateClass("NSObject", AppDelegateClassName);
        ObjC.AddProtocol(app, "UIApplicationDelegate");
        ObjC.AddMethod(app, "application:didFinishLaunchingWithOptions:", (delegate* unmanaged<nint, nint, nint, nint, byte>)&DidFinishLaunching, b + "@:@@");
        ObjC.AddMethod(app, "application:configurationForConnectingSceneSession:options:", (delegate* unmanaged<nint, nint, nint, nint, nint, nint>)&ConfigurationForScene, "@@:@@@");
        ObjC.AddMethod(app, "applicationDidReceiveMemoryWarning:", (delegate* unmanaged<nint, nint, nint, void>)&DidReceiveMemoryWarning, "v@:@");
        ObjC.AddMethod(app, "applicationWillTerminate:", (delegate* unmanaged<nint, nint, nint, void>)&WillTerminate, "v@:@");
        ObjC.objc_registerClassPair(app);
        s_appDelegateClass = app;

        nint scene = ObjC.AllocateClass("UIResponder", SceneDelegateClassName);
        ObjC.AddProtocol(scene, "UIWindowSceneDelegate");
        ObjC.AddMethod(scene, "scene:willConnectToSession:options:", (delegate* unmanaged<nint, nint, nint, nint, nint, void>)&WillConnect, "v@:@@@");
        ObjC.AddMethod(scene, "sceneDidDisconnect:", (delegate* unmanaged<nint, nint, nint, void>)&DidDisconnect, "v@:@");
        ObjC.AddMethod(scene, "sceneWillEnterForeground:", (delegate* unmanaged<nint, nint, nint, void>)&WillEnterForeground, "v@:@");
        ObjC.AddMethod(scene, "sceneDidBecomeActive:", (delegate* unmanaged<nint, nint, nint, void>)&DidBecomeActive, "v@:@");
        ObjC.AddMethod(scene, "sceneWillResignActive:", (delegate* unmanaged<nint, nint, nint, void>)&WillResignActive, "v@:@");
        ObjC.AddMethod(scene, "sceneDidEnterBackground:", (delegate* unmanaged<nint, nint, nint, void>)&DidEnterBackground, "v@:@");
        ObjC.AddMethod(scene, "scene:openURLContexts:", (delegate* unmanaged<nint, nint, nint, nint, void>)&OpenUrlContexts, "v@:@@");
        ObjC.AddMethod(scene, "scene:continueUserActivity:", (delegate* unmanaged<nint, nint, nint, nint, void>)&ContinueUserActivity, "v@:@@");
        ObjC.AddMethod(scene, "renderFrame:", (delegate* unmanaged<nint, nint, nint, void>)&RenderFrame, "v@:@");
        ObjC.objc_registerClassPair(scene);
        s_sceneDelegateClass = scene;
    }

    private void SetDisplayLinkPaused(bool paused)
    {
        if (_displayLink != 0)
        {
            ObjC.SendBool(_displayLink, "setPaused:", paused);
        }
    }

    private void StopDisplayLink()
    {
        if (_displayLink != 0)
        {
            ObjC.Send(_displayLink, "invalidate");
            ObjC.Send(_displayLink, "release");
            _displayLink = 0;
        }
    }

    /// <summary>The application, if the scene is the one GPUI is connected to (Rust's <c>platform_for_scene</c>).</summary>
    private static IosApplication? ForScene(nint scene) =>
        IosPlatform.Current?.Application is { } application && application.Scene != 0 && application.Scene == scene ? application : null;

    private void Defer(Action action) => platform.Defer(action);

    private static List<string> Urls(nint contexts)
    {
        var urls = new List<string>();
        if (contexts == 0)
        {
            return urls;
        }
        nint all = ObjC.Send(contexts, "allObjects");
        int count = (int)UIKit.SendReturnUInt(all, "count");
        for (int i = 0; i < count; i++)
        {
            nint context = UIKit.SendReturnObject(all, "objectAtIndex:", (nuint)i);
            if (ObjC.ToManagedString(ObjC.Send(ObjC.Send(context, "URL"), "absoluteString")) is { } url)
            {
                urls.Add(url);
            }
        }
        return urls;
    }

    private void ContinueActivity(nint activity)
    {
        string? type = ObjC.ToManagedString(ObjC.Send(activity, "activityType"));
        string? browsingWeb = ObjC.ToManagedString(UIKit.FoundationString("NSUserActivityTypeBrowsingWeb"));
        nint webpage = ObjC.Send(activity, "webpageURL");
        string? url = webpage == 0 ? null : ObjC.ToManagedString(ObjC.Send(webpage, "absoluteString"));
        Defer(() => State.ContinueUserActivity(type, browsingWeb, url));
    }

    // ---- App delegate -------------------------------------------------------------------------------------------

    /// <summary>GPUI's launch callback runs when a scene is ready to host its window.</summary>
    [UnmanagedCallersOnly]
    private static byte DidFinishLaunching(nint self, nint sel, nint application, nint options) => 1;

    [UnmanagedCallersOnly]
    private static nint ConfigurationForScene(nint self, nint sel, nint application, nint session, nint options)
    {
        nint configuration = ObjC.Send(ObjC.Send(ObjC.Class("UISceneConfiguration"), "alloc"), "initWithName:sessionRole:",
            ObjC.NSString("Default Configuration"), ObjC.Send(session, "role"));
        ObjC.Send(configuration, "setDelegateClass:", s_sceneDelegateClass);
        return ObjC.Send(configuration, "autorelease");
    }

    [UnmanagedCallersOnly]
    private static void DidReceiveMemoryWarning(nint self, nint sel, nint application)
    {
        if (IosPlatform.Current?.Application is { } app)
        {
            app.Defer(app.State.NotifyMemoryWarning);
        }
    }

    /// <summary>
    /// The process ends when this returns, so a deferred callback would never run: the quit callback runs here (UIKit
    /// delivers this from the run loop, not inside a GPUI update). It can't veto termination.
    /// </summary>
    [UnmanagedCallersOnly]
    private static void WillTerminate(nint self, nint sel, nint application) => IosPlatform.Current?.Application.State.Quit.Take()?.Invoke();

    // ---- Scene delegate ---------------------------------------------------------------------------------------

    [UnmanagedCallersOnly]
    private static void WillConnect(nint self, nint sel, nint scene, nint session, nint options)
    {
        if (!ObjC.IsKindOf(scene, "UIWindowScene") || IosPlatform.Current?.Application is not { } app)
        {
            return;
        }
        if (app.Scene != 0)
        {
            Console.Error.WriteLine("GPUI iOS currently supports one connected window scene");
            return;
        }
        app.Scene = ObjC.Send(scene, "retain");
        // UIKit can reconnect a scene without restarting the app: move the windows into it.
        app.State.WithWindows(window => (window as IosWindow)?.AttachToScene(scene));
        // iOS 18 can return nil for these on an ordinary launch despite the SDK's annotations.
        List<string> urls = options == 0 ? [] : Urls(ObjC.Send(options, "URLContexts"));
        nint activities = options == 0 ? 0 : ObjC.Send(options, "userActivities");
        app.Defer(() =>
        {
            app.State.FinishLaunching();
            app.State.DeliverUrls(urls);
        });
        if (activities != 0)
        {
            nint all = ObjC.Send(activities, "allObjects");
            int count = (int)UIKit.SendReturnUInt(all, "count");
            for (int i = 0; i < count; i++)
            {
                app.ContinueActivity(UIKit.SendReturnObject(all, "objectAtIndex:", (nuint)i));
            }
        }

        app.StopDisplayLink();
        nint link = UIKit.SendObjectSelector(ObjC.Class("CADisplayLink"), "displayLinkWithTarget:selector:", self, ObjC.Sel("renderFrame:"));
        app._displayLink = ObjC.Send(link, "retain");
        ObjC.SendBool(link, "setPaused:", true);
        ObjC.Send(link, "addToRunLoop:forMode:", ObjC.Send(ObjC.Class("NSRunLoop"), "mainRunLoop"), UIKit.FoundationString("NSRunLoopCommonModes"));
    }

    /// <summary>The display link's tick: every window may draw (synchronously, as a frame must be drawn in this callback).</summary>
    [UnmanagedCallersOnly]
    private static void RenderFrame(nint self, nint sel, nint displayLink) =>
        IosPlatform.Current?.Application.State.WithWindows(window => window.RequestFrame());

    [UnmanagedCallersOnly]
    private static void DidDisconnect(nint self, nint sel, nint scene)
    {
        if (ForScene(scene) is { } app)
        {
            app.StopDisplayLink();
            ObjC.Send(app.Scene, "release");
            app.Scene = 0;
            app.Defer(() => app.State.NotifyAppLifecycle(AppLifecyclePhase.Disconnected));
        }
    }

    [UnmanagedCallersOnly]
    private static void WillEnterForeground(nint self, nint sel, nint scene)
    {
        if (ForScene(scene) is { } app)
        {
            app.SetDisplayLinkPaused(false);
            app.Defer(() => app.State.NotifyAppLifecycle(AppLifecyclePhase.Foreground));
        }
    }

    [UnmanagedCallersOnly]
    private static void DidBecomeActive(nint self, nint sel, nint scene)
    {
        if (ForScene(scene) is { } app)
        {
            app.Defer(() => app.State.NotifyAppLifecycle(AppLifecyclePhase.Active));
        }
    }

    [UnmanagedCallersOnly]
    private static void WillResignActive(nint self, nint sel, nint scene)
    {
        if (ForScene(scene) is { } app)
        {
            app.Defer(() => app.State.NotifyAppLifecycle(AppLifecyclePhase.Inactive));
        }
    }

    [UnmanagedCallersOnly]
    private static void DidEnterBackground(nint self, nint sel, nint scene)
    {
        if (ForScene(scene) is { } app)
        {
            app.SetDisplayLinkPaused(true);
            app.Defer(() => app.State.NotifyAppLifecycle(AppLifecyclePhase.Background));
        }
    }

    [UnmanagedCallersOnly]
    private static void OpenUrlContexts(nint self, nint sel, nint scene, nint contexts)
    {
        if (ForScene(scene) is { } app)
        {
            List<string> urls = Urls(contexts);
            app.Defer(() => app.State.DeliverUrls(urls));
        }
    }

    [UnmanagedCallersOnly]
    private static void ContinueUserActivity(nint self, nint sel, nint scene, nint activity)
    {
        if (ForScene(scene) is { } app)
        {
            app.ContinueActivity(activity);
        }
    }
}
