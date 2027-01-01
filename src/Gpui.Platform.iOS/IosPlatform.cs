using System.Runtime.Versioning;
using Gpui.Scheduler;

namespace Gpui.Platform.iOS;

/// <summary>
/// The UIKit platform (Rust's <c>IosPlatform</c>). <see cref="Run"/> hands the main thread to <c>UIApplicationMain</c>,
/// which never returns; GPUI's main-thread work drains on GCD's main queue (<see cref="AppleDispatcher"/>). iOS apps are
/// full screen with one connected scene, have no menus or cursor, and can't quit themselves.
/// </summary>
/// <remarks>UNTESTED on a device or simulator: written on Linux; validate in a macOS session (TODO.md).</remarks>
[SupportedOSPlatform("ios")]
public sealed class IosPlatform : IPlatform
{
    private readonly AppleDispatcher _dispatcher;
    private readonly BackgroundExecutor _background;
    private readonly CallbackSlot<Action> _displaysChanged = new();
    private readonly List<NotificationObserver> _observers = [];
    private NotificationObserver? _thermalObserver;
    private NotificationObserver? _powerModeObserver;

    /// <summary>Creates the platform on the main thread (UIKit's), with the given text system (CoreText by default, as in Rust).</summary>
    public IosPlatform(IPlatformTextSystem textSystem)
    {
        UIKit.Load();
        _dispatcher = new AppleDispatcher();
        _background = new BackgroundExecutor(_dispatcher);
        TextSystem = textSystem;
        Application = new IosApplication(this);
        // UIKit may post these from its own callbacks: GPUI hears about them after they return.
        foreach (string name in (string[])["UIScreenDidConnectNotification", "UIScreenDidDisconnectNotification", "UIScreenModeDidChangeNotification"])
        {
            _observers.Add(NotificationObserver.Observe(UIKit.StringConstant(name), 0, _ => Defer(() => _displaysChanged.With(callback => callback()))));
        }
    }

    /// <summary>The running platform: UIKit instantiates the delegates by class name, and they find it here.</summary>
    internal static IosPlatform? Current { get; private set; }

    internal IosApplication Application { get; }

    /// <summary>
    /// Runs <paramref name="action"/> on a later turn of the main queue, after the UIKit callback that recorded it returns:
    /// platform callbacks never update GPUI synchronously. Deferred actions keep their order.
    /// </summary>
    internal void Defer(Action action) => _dispatcher.DispatchOnMainThread(new Runnable(static state => ((Action)state!)(), action), Priority.High);

    public IDispatcher Dispatcher => _dispatcher;

    public IPlatformTextSystem TextSystem { get; }

    public void Run(Action onFinishLaunching)
    {
        if (Current is not null)
        {
            throw new InvalidOperationException("the iOS application is already running");
        }
        Current = this;
        Application.State.SetFinishLaunching(onFinishLaunching);
        IosApplication.RegisterClasses();
        UIKit.ApplicationMain(IosApplication.AppDelegateClassName);
    }

    /// <summary>iOS apps can't quit themselves; the user or the system ends them.</summary>
    public void Quit() => Console.Error.WriteLine("GPUI iOS: apps cannot quit programmatically");

    /// <summary>The system decides when an iOS app ends.</summary>
    public bool QuitsAfterLastWindowByDefault => false;

    /// <summary>Brings the app's own content back: dismisses a web page <see cref="OpenUrl"/> presented.</summary>
    public void Activate(bool ignoringOtherApps)
    {
        nint controller = RootViewController();
        while (controller != 0 && ObjC.Send(controller, "presentedViewController") is not 0 and var presented)
        {
            if (ObjC.IsKindOf(presented, "SFSafariViewController"))
            {
                UIKit.SendBoolCompletion(presented, "dismissViewControllerAnimated:completion:", true);
                return;
            }
            controller = presented;
        }
    }

    public IReadOnlyList<IPlatformDisplay> Displays => IosDisplay.All();

    public IPlatformDisplay? PrimaryDisplay => IosDisplay.Main();

    public void OnDisplaysChanged(Action callback) => _displaysChanged.Set(callback);

    public IPlatformWindow OpenWindow(WindowId id, WindowParams options)
    {
        var window = new IosWindow(this, options);
        window.Register();
        return window;
    }

    public WindowAppearance WindowAppearance
    {
        get
        {
            nint controller = RootViewController();
            return controller != 0 && ObjC.SendReturnLong(ObjC.Send(controller, "traitCollection"), "userInterfaceStyle") == UIKit.UIUserInterfaceStyleDark
                ? WindowAppearance.Dark
                : WindowAppearance.Light;
        }
    }

    /// <summary>The key window's root view controller (the scene's, or the legacy key window without one).</summary>
    private nint RootViewController()
    {
        nint window = 0;
        if (Application.Scene is not 0 and var scene)
        {
            nint windows = ObjC.Send(scene, "windows");
            int count = (int)UIKit.SendReturnUInt(windows, "count");
            for (int i = 0; i < count && window == 0; i++)
            {
                nint candidate = UIKit.SendReturnObject(windows, "objectAtIndex:", (nuint)i);
                if (ObjC.SendReturnBool(candidate, "isKeyWindow"))
                {
                    window = candidate;
                }
            }
            if (window == 0 && count > 0)
            {
                window = UIKit.SendReturnObject(windows, "objectAtIndex:", 0);
            }
        }
        else
        {
            window = ObjC.Send(ObjC.Send(ObjC.Class("UIApplication"), "sharedApplication"), "keyWindow");
        }
        return window == 0 ? 0 : ObjC.Send(window, "rootViewController");
    }

    public ClipboardItem? ReadClipboard(ClipboardKind kind)
    {
        if (kind != ClipboardKind.Standard)
        {
            return null;
        }
        string? text = UIKit.ManagedString(ObjC.Send(ObjC.Send(ObjC.Class("UIPasteboard"), "generalPasteboard"), "string"));
        return text is null ? null : new ClipboardItem(text);
    }

    public void WriteClipboard(ClipboardKind kind, ClipboardItem item)
    {
        if (kind == ClipboardKind.Standard)
        {
            ObjC.Send(ObjC.Send(ObjC.Class("UIPasteboard"), "generalPasteboard"), "setString:", UIKit.NSStringFromUtf16(item.Text));
        }
    }

    /// <summary>Web links open in an in-app Safari view over the current screen (as in Rust); other URLs go to the system.</summary>
    public void OpenUrl(string url)
    {
        nint nsUrl = ObjC.Send(ObjC.Class("NSURL"), "URLWithString:", UIKit.NSStringFromUtf16(url));
        if (nsUrl == 0)
        {
            Console.Error.WriteLine($"GPUI iOS: could not parse URL: {url}");
            return;
        }
        if ((url.StartsWith("https://", StringComparison.Ordinal) || url.StartsWith("http://", StringComparison.Ordinal))
            && ObjC.Class("SFSafariViewController") is not 0 and var safari)
        {
            nint controller = RootViewController();
            while (controller != 0 && ObjC.Send(controller, "presentedViewController") is not 0 and var presented)
            {
                controller = presented;
            }
            if (controller != 0)
            {
                nint browser = ObjC.Send(ObjC.Send(safari, "alloc"), "initWithURL:", nsUrl);
                UIKit.SendAnimatedCompletion(controller, "presentViewController:animated:completion:", browser, true);
                ObjC.Send(browser, "release");
                return;
            }
        }
        ObjC.Send(ObjC.Send(ObjC.Class("UIApplication"), "sharedApplication"), "openURL:options:completionHandler:",
            nsUrl, ObjC.Send(ObjC.Class("NSDictionary"), "dictionary"), 0);
    }

    public void OnOpenUrls(Action<IReadOnlyList<string>> callback) => Application.State.OpenUrls.Set(callback);

    /// <summary>iOS registers URL schemes in Info.plist, not at run time.</summary>
    public Task RegisterUrlScheme(string scheme) => Task.CompletedTask;

    public Task<IReadOnlyList<string>?> PromptForPaths(PathPromptOptions options) =>
        Task.FromException<IReadOnlyList<string>?>(new NotSupportedException("File picker not yet implemented for iOS"));

    public Task<string?> PromptForNewPath(string directory, string? suggestedName) =>
        Task.FromException<string?>(new NotSupportedException("Save dialog not yet implemented for iOS"));

    /// <summary>
    /// Registers a callback for <c>applicationWillTerminate:</c> (Rust's <c>on_quit</c>; GPUI for .NET's
    /// <see cref="IPlatform"/> has no quit notification, so apps register it here). UIKit's termination notice can't be
    /// vetoed, and backgrounded apps are usually killed without it.
    /// </summary>
    public void OnWillTerminate(Action callback) => Application.State.Quit.Set(callback);

    public void OnAppLifecycle(Action<AppLifecyclePhase> callback) => Application.State.AppLifecycle.Set(callback);

    public void OnMemoryWarning(Action callback) => Application.State.MemoryWarning.Set(callback);

    public string AppPath() => ObjC.ToManagedString(ObjC.Send(ObjC.Send(ObjC.Class("NSBundle"), "mainBundle"), "bundlePath"))
        ?? throw new InvalidOperationException("the app bundle's path is unknown");

    public string PathForAuxiliaryExecutable(string name) => Path.Combine(AppPath(), name);

    public bool IsCursorVisible => false;

    public bool ShouldAutoHideScrollbars => true;

    public KeyboardLayout KeyboardLayout { get; } = new("ios-default", "iOS Default");

    public Task WriteCredentials(string key, string username, byte[] password) =>
        _background.Spawn(() => { Keychain.WriteCredentials(key, username, password); return Task.CompletedTask; });

    public Task<bool> WriteCredentialsIfNotExists(string key, string username, byte[] password) =>
        _background.Spawn(() => Task.FromResult(Keychain.WriteCredentialsIfNotExists(key, username, password)));

    public Task<Credentials?> ReadCredentials(string key) => _background.Spawn(() => Task.FromResult(Keychain.ReadCredentials(key)));

    public Task DeleteCredentials(string key) => _background.Spawn(() => { Keychain.DeleteCredentials(key); return Task.CompletedTask; });

    /// <summary>An <c>NSProcessInfo</c> user-initiated activity that allows idle system sleep (Rust's <c>AppleActivity::prevent_app_nap</c>).</summary>
    public ActivityGuard PreventAppNap(string reason) => AppleActivity.PreventAppNap(reason);

    public ThermalState ThermalState => ProcessInfo.ThermalState;

    public void OnThermalStateChange(Action callback)
    {
        _thermalObserver?.Dispose();
        _thermalObserver = ProcessInfo.ObserveThermalState(_dispatcher, callback);
    }

    public PowerMode PowerMode => ProcessInfo.PowerMode;

    public void OnPowerModeChange(Action callback)
    {
        _powerModeObserver?.Dispose();
        _powerModeObserver = ProcessInfo.ObservePowerMode(_dispatcher, callback);
    }
}
