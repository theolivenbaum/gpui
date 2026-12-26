using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Gpui.Scheduler;

namespace Gpui.Platform.MacOS.Notifications;

/// <summary>
/// System notifications through <c>UNUserNotificationCenter</c> (Rust's <c>system_notifications.rs</c>).
/// </summary>
/// <remarks>
/// Everything is lazy: nothing touches the notification center (so nothing can bring up the authorization prompt, or
/// the framework's abort outside an app bundle) until the app posts or dismisses a notification or registers a
/// response handler. Without a bundle identifier notifications are disabled, with Rust's message. Center calls can wait
/// on the notification service, so one dedicated session owns the center and runs the commands in order. UNTESTED on
/// macOS (written on Linux); the category and response logic is tested everywhere.
/// </remarks>
[SupportedOSPlatform("macos")]
internal sealed unsafe class MacSystemNotifications(IDispatcher dispatcher)
{
    private const string Framework = "/System/Library/Frameworks/UserNotifications.framework/UserNotifications";
    private const ulong AuthorizationAlertAndSound = (1 << 2) | (1 << 1); // UNAuthorizationOptionAlert | Sound
    private const nuint PresentBannerAndList = (1 << 4) | (1 << 3); // UNNotificationPresentationOptionBanner | List

    private static MacSystemNotifications? s_instance;
    private static nint s_delegateClass;
    private static nint s_authorizationCompletion;
    private static nint s_addRequestCompletion;

    private bool _initialized;
    private DedicatedExecutor? _worker;
    private Action<SystemNotificationResponse>? _callback;
    private nint _delegate;

    // Owned by the worker session.
    private nint _center;
    private bool _authorizationRequested;
    private readonly NotificationCategories _categories = new();

    public void Show(SystemNotification notification) => _ = Send(() => ShowOnWorker(notification));

    public Task Dismiss(string tag) => Send(() => DismissOnWorker(tag));

    public void OnResponse(Action<SystemNotificationResponse> callback)
    {
        Initialize();
        _callback = callback;
    }

    /// <summary>Runs a command on the worker; completes on the main thread once the center calls return.</summary>
    private Task Send(Action command)
    {
        Initialize();
        if (_worker is not { } worker)
        {
            return Task.CompletedTask;
        }
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        worker.Spawn(() =>
        {
            nint pool = ObjC.Send(ObjC.Send(ObjC.Class("NSAutoreleasePool"), "alloc"), "init");
            try
            {
                _center = _center != 0 ? _center : ObjC.Send(ObjC.Send(ObjC.Class("UNUserNotificationCenter"), "currentNotificationCenter"), "retain");
                command();
            }
            finally
            {
                ObjC.Send(pool, "drain");
            }
            return Task.CompletedTask;
        }).ContinueWith(_ => dispatcher.DispatchOnMainThread(new Runnable(state => ((TaskCompletionSource)state!).TrySetResult(), completed), Priority.High),
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return completed.Task;
    }

    private void Initialize()
    {
        if (_initialized)
        {
            return;
        }
        _initialized = true;
        // UserNotifications aborts outside an app bundle; asking the bundle doesn't contact the notification service.
        nint bundle = ObjC.Send(ObjC.Class("NSBundle"), "mainBundle");
        if (bundle == 0 || ObjC.Send(bundle, "bundleIdentifier") == 0)
        {
            Console.Error.WriteLine("system notifications disabled: not running from an app bundle");
            return;
        }
        if (!NativeLibrary.TryLoad(Framework, out _))
        {
            Console.Error.WriteLine("system notifications disabled: the UserNotifications framework is missing");
            return;
        }
        RegisterClasses();
        s_instance = this;
        // The delegate is installed before anything is posted, so a response delivered right after (such as the click
        // that launched the app) has somewhere to go. The center keeps its delegate weakly; this keeps it alive.
        _delegate = ObjC.Send(ObjC.Send(s_delegateClass, "alloc"), "init");
        nint center = ObjC.Send(ObjC.Class("UNUserNotificationCenter"), "currentNotificationCenter");
        ObjC.Send(center, "setDelegate:", _delegate);
        _worker = new BackgroundExecutor(dispatcher).Dedicated().Name("system-notifications").Executor();
    }

    private void RequestAuthorization()
    {
        if (_authorizationRequested)
        {
            return;
        }
        _authorizationRequested = true;
        ObjC.SendWithULong(_center, "requestAuthorizationWithOptions:completionHandler:", AuthorizationAlertAndSound, s_authorizationCompletion);
    }

    private void ShowOnWorker(SystemNotification notification)
    {
        RequestAuthorization();
        nint content = ObjC.Send(ObjC.Send(ObjC.Class("UNMutableNotificationContent"), "alloc"), "init");
        ObjC.Send(content, "setTitle:", ObjC.NSString(notification.Title));
        ObjC.Send(content, "setBody:", ObjC.NSString(notification.Body));
        if (notification.Actions.Count > 0)
        {
            ObjC.Send(content, "setCategoryIdentifier:", ObjC.NSString(RegisterCategory(notification.Actions)));
        }
        // A nil trigger delivers at once. The tag is the request identifier, so a newer notification with the same tag
        // replaces the older one.
        nint request = ObjC.Send(ObjC.Class("UNNotificationRequest"), "requestWithIdentifier:content:trigger:", ObjC.NSString(notification.Tag), content, 0);
        ObjC.Send(_center, "addNotificationRequest:withCompletionHandler:", request, s_addRequestCompletion);
        ObjC.Send(content, "release");
    }

    private string RegisterCategory(IReadOnlyList<SystemNotificationAction> actions)
    {
        (string identifier, bool added) = _categories.Register(actions, id =>
        {
            Span<nint> platformActions = actions.Count <= 16 ? stackalloc nint[actions.Count] : new nint[actions.Count];
            for (int i = 0; i < actions.Count; i++)
            {
                platformActions[i] = ObjC.Send(ObjC.Class("UNNotificationAction"), "actionWithIdentifier:title:options:",
                    ObjC.NSString(actions[i].Id), ObjC.NSString(actions[i].Label), 0UL);
            }
            nint category = ObjC.Send(ObjC.Class("UNNotificationCategory"), "categoryWithIdentifier:actions:intentIdentifiers:options:",
                ObjC.NSString(id), ObjC.NSArray(platformActions), ObjC.NSArray([]), 0UL);
            return ObjC.Send(category, "retain");
        });
        if (added)
        {
            nint[] all = [.. _categories.All];
            ObjC.Send(_center, "setNotificationCategories:", ObjC.Send(ObjC.Class("NSSet"), "setWithArray:", ObjC.NSArray(all)));
        }
        return identifier;
    }

    private void DismissOnWorker(string tag)
    {
        nint identifiers = ObjC.NSArray([ObjC.NSString(tag)]);
        ObjC.Send(_center, "removePendingNotificationRequestsWithIdentifiers:", identifiers);
        ObjC.Send(_center, "removeDeliveredNotificationsWithIdentifiers:", identifiers);
    }

    /// <summary>A response from the delegate, on any thread: handed to the main thread, where the handler (if any) gets it.</summary>
    private void Respond(SystemNotificationResponse response) =>
        dispatcher.DispatchOnMainThread(new Runnable(state => _callback?.Invoke((SystemNotificationResponse)state!), response), Priority.High);

    // ---- Objective-C ------------------------------------------------------------------------

    private static void RegisterClasses()
    {
        if (s_delegateClass != 0)
        {
            return;
        }
        nint cls = ObjC.AllocateClass("NSObject", "GpuiNotificationResponseDelegate");
        if (cls == 0)
        {
            // Another copy of GPUI in this process registered it.
            cls = ObjC.Class("GpuiNotificationResponseDelegate");
        }
        else
        {
            ObjC.AddProtocol(cls, "UNUserNotificationCenterDelegate");
            ObjC.AddMethod(cls, "userNotificationCenter:didReceiveNotificationResponse:withCompletionHandler:",
                (delegate* unmanaged<nint, nint, nint, nint, nint, void>)&DidReceiveNotificationResponse, "v@:@@@?");
            ObjC.AddMethod(cls, "userNotificationCenter:willPresentNotification:withCompletionHandler:",
                (delegate* unmanaged<nint, nint, nint, nint, nint, void>)&WillPresentNotification, "v@:@@@?");
            ObjC.objc_registerClassPair(cls);
        }
        s_delegateClass = cls;
        s_authorizationCompletion = ObjCBlocks.Global((delegate* unmanaged<nint, byte, nint, void>)&AuthorizationCompleted);
        s_addRequestCompletion = ObjCBlocks.Global((delegate* unmanaged<nint, nint, void>)&AddRequestCompleted);
    }

    private static string ErrorDescription(nint error) =>
        ObjC.ToManagedString(ObjC.Send(error, "localizedDescription")) ?? "unknown error";

    [UnmanagedCallersOnly]
    private static void AuthorizationCompleted(nint block, byte granted, nint error)
    {
        if (error != 0)
        {
            Console.Error.WriteLine($"system notification authorization failed: {ErrorDescription(error)}");
        }
        else if (granted == 0)
        {
            Console.Error.WriteLine("system notification authorization denied");
        }
    }

    [UnmanagedCallersOnly]
    private static void AddRequestCompleted(nint block, nint error)
    {
        if (error != 0)
        {
            Console.Error.WriteLine($"failed to deliver system notification: {ErrorDescription(error)}");
        }
    }

    /// <summary>The user activated a delivered notification (possibly on a non-main thread).</summary>
    [UnmanagedCallersOnly]
    private static void DidReceiveNotificationResponse(nint self, nint sel, nint center, nint response, nint completion)
    {
        nint pool = ObjC.Send(ObjC.Send(ObjC.Class("NSAutoreleasePool"), "alloc"), "init");
        try
        {
            nint request = ObjC.Send(ObjC.Send(response, "notification"), "request");
            string tag = ObjC.ToManagedString(ObjC.Send(request, "identifier")) ?? "";
            string action = ObjC.ToManagedString(ObjC.Send(response, "actionIdentifier")) ?? "";
            string defaultAction = ObjC.ToManagedString(UserNotificationsString("UNNotificationDefaultActionIdentifier"))
                ?? "com.apple.UNNotificationDefaultActionIdentifier";
            s_instance?.Respond(new SystemNotificationResponse(tag, NotificationResponses.ResponseActionId(action, defaultAction)));
        }
        finally
        {
            ObjC.Send(pool, "drain");
            ObjCBlocks.Call(completion);
        }
    }

    /// <summary>
    /// Without this, macOS suppresses banners while the app is frontmost. Posting is the app's decision; whether it is
    /// focused is its criterion to apply, not the platform's.
    /// </summary>
    [UnmanagedCallersOnly]
    private static void WillPresentNotification(nint self, nint sel, nint center, nint notification, nint completion) =>
        ObjCBlocks.Call(completion, PresentBannerAndList);

    private static nint UserNotificationsString(string symbol)
    {
        if (!NativeLibrary.TryLoad(Framework, out nint framework) || !NativeLibrary.TryGetExport(framework, symbol, out nint address))
        {
            return 0;
        }
        // SAFETY: the export is a global `NSString *const`, valid for the life of the process.
        return *(nint*)address;
    }
}
