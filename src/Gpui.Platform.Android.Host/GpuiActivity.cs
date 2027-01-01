using Android.App;
using Android.Content.Res;
using Android.OS;
using Android.Views;
using Android.Window;
using Gpui.Platform.Android.Input;
using AWindow = Android.Views.Window;

namespace Gpui.Platform.Android.Host;

/// <summary>
/// An activity that runs a GPUI app. Subclass it, mark the subclass <c>[Activity(MainLauncher = true, ConfigurationChanges
/// = GpuiActivity.HandledConfigurationChanges)]</c>, and open windows in <see cref="OnLaunch"/>:
/// <code>
/// [Activity(Label = "Hello", MainLauncher = true, ConfigurationChanges = GpuiActivity.HandledConfigurationChanges)]
/// public sealed class MainActivity : GpuiActivity
/// {
///     protected override void OnLaunch(App cx) =&gt; cx.OpenWindow(new WindowOptions(), (w, cx) =&gt; cx.New(() =&gt; new MyView()));
/// }
/// </code>
/// The app lives as long as the process: an activity destroyed without finishing (the system reclaiming it) hands the
/// running app to the next one. It draws edge to edge, so views should keep content out of <c>Window.Insets</c>.
/// </summary>
public abstract class GpuiActivity : Activity
{
    /// <summary>
    /// The configuration changes the activity handles itself instead of being recreated (rotation, resizing, density,
    /// dark mode, keyboards): GPUI resizes the window and re-renders, keeping the app's state.
    /// </summary>
    public const global::Android.Content.PM.ConfigChanges HandledConfigurationChanges =
        global::Android.Content.PM.ConfigChanges.Orientation | global::Android.Content.PM.ConfigChanges.ScreenSize
        | global::Android.Content.PM.ConfigChanges.ScreenLayout | global::Android.Content.PM.ConfigChanges.SmallestScreenSize
        | global::Android.Content.PM.ConfigChanges.Density | global::Android.Content.PM.ConfigChanges.UiMode
        | global::Android.Content.PM.ConfigChanges.Keyboard | global::Android.Content.PM.ConfigChanges.KeyboardHidden
        | global::Android.Content.PM.ConfigChanges.Navigation | global::Android.Content.PM.ConfigChanges.FontScale;

    // The app outlives activities; this keeps it reachable.
    private static ApplicationHandle? s_application;

    private IOnBackInvokedCallback? _backCallback;
    private ActivityHost? _host;

    /// <summary>The running app, if any.</summary>
    protected static ApplicationHandle? RunningApplication => s_application;

    /// <summary>The view GPUI draws into.</summary>
    protected GpuiSurfaceView? View { get; private set; }

    /// <summary>Opens the app's windows, like the callback of <c>Application.Run</c>.</summary>
    protected abstract void OnLaunch(App cx);

    /// <summary>The application to run; override to configure it (quit mode, accessibility).</summary>
    protected virtual Gpui.Platform.Application CreateApplication() => Gpui.Platform.Application.Create();

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        DrawEdgeToEdge();
        View = new GpuiSurfaceView(this);
        SetContentView(View);
        View.RequestFocus();
        var host = _host = new ActivityHost(this, View);

        if (AndroidPlatform.Current is { HasQuit: false } running)
        {
            running.AttachHost(host);
        }
        else
        {
            AndroidPlatform.CurrentHost = host;
            s_application = CreateApplication().RunEmbedded(OnLaunch);
        }

        if (OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            // API 34+ reports the predictive back gesture's start and progress; API 33 only that it happened.
            _backCallback = OperatingSystem.IsAndroidVersionAtLeast(34) ? new BackAnimationCallback() : new BackCallback();
            OnBackInvokedDispatcher.RegisterOnBackInvokedCallback(IOnBackInvokedDispatcher.PriorityDefault, _backCallback);
        }
    }

    /// <summary>Lays the window out behind the system bars and the keyboard; GPUI reports them as insets.</summary>
    private void DrawEdgeToEdge()
    {
        AWindow window = Window!;
        window.SetSoftInputMode(SoftInput.AdjustNothing | SoftInput.StateUnspecified);
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            // Edge to edge is the default for apps targeting API 35+, where this is obsolete; apps targeting less need it.
#pragma warning disable CA1422
            window.SetDecorFitsSystemWindows(false);
#pragma warning restore CA1422
        }
        else
        {
#pragma warning disable CA1422 // The pre-API 30 way, used only there.
            window.DecorView.SystemUiFlags = SystemUiFlags.LayoutStable | SystemUiFlags.LayoutFullscreen | SystemUiFlags.LayoutHideNavigation;
#pragma warning restore CA1422
        }
        if (OperatingSystem.IsAndroidVersionAtLeast(28))
        {
            window.Attributes!.LayoutInDisplayCutoutMode = LayoutInDisplayCutoutMode.ShortEdges;
        }
    }

    protected override void OnStart()
    {
        base.OnStart();
        AndroidPlatform.Current?.OnVisibilityChanged(true);
    }

    protected override void OnResume()
    {
        base.OnResume();
        AndroidPlatform.Current?.OnResumed(true);
    }

    protected override void OnPause()
    {
        AndroidPlatform.Current?.OnResumed(false);
        base.OnPause();
    }

    protected override void OnStop()
    {
        AndroidPlatform.Current?.OnVisibilityChanged(false);
        base.OnStop();
    }

    protected override void OnDestroy()
    {
        if (_backCallback is not null && OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            OnBackInvokedDispatcher.UnregisterOnBackInvokedCallback(_backCallback);
        }
        _host?.Detach();
        AndroidPlatform.Current?.OnDestroyed(IsFinishing);
        if (IsFinishing && AndroidPlatform.Current is null)
        {
            s_application = null;
        }
        base.OnDestroy();
    }

    public override void OnTrimMemory([global::Android.Runtime.GeneratedEnum] global::Android.Content.TrimMemory level)
    {
        base.OnTrimMemory(level);
        // Memory is short while running, or the process is near the top of the kill list (iOS's memory warning).
        if (level is global::Android.Content.TrimMemory.RunningLow or global::Android.Content.TrimMemory.RunningCritical
            || level >= global::Android.Content.TrimMemory.Moderate)
        {
            AndroidPlatform.Current?.OnLowMemory();
        }
    }

    public override void OnLowMemory()
    {
        base.OnLowMemory();
        AndroidPlatform.Current?.OnLowMemory();
    }

    public override void OnConfigurationChanged(Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        AndroidPlatform.Current?.OnConfigurationChanged();
    }

    /// <summary>Answers GPUI's document prompts; other results go to the base class (override and call it for your own).</summary>
    protected override void OnActivityResult(int requestCode, [global::Android.Runtime.GeneratedEnum] Result resultCode, global::Android.Content.Intent? data)
    {
        var uris = new List<string>();
        if (data?.ClipData is { } clip)
        {
            for (int i = 0; i < clip.ItemCount; i++)
            {
                if (clip.GetItemAt(i)?.Uri?.ToString() is { } uri)
                {
                    uris.Add(uri);
                }
            }
        }
        else if (data?.Data?.ToString() is { } single)
        {
            uris.Add(single);
        }
        if (AndroidPlatform.Current?.OnActivityResult(requestCode, resultCode == Result.Ok, uris) != true)
        {
            base.OnActivityResult(requestCode, resultCode, data);
        }
    }

#pragma warning disable CA1422, CS0672 // Below API 33 (and without the back callback) back still arrives here.
    public override void OnBackPressed()
    {
        if (AndroidPlatform.Current is { } platform)
        {
            platform.OnBackInvoked(started: false);
            return;
        }
        base.OnBackPressed();
    }
#pragma warning restore CA1422, CS0672

    private sealed class BackCallback : Java.Lang.Object, IOnBackInvokedCallback
    {
        public void OnBackInvoked() => AndroidPlatform.Current?.OnBackInvoked(started: false);
    }

    /// <summary>The predictive back gesture (API 34+): GPUI sees its start, progress and outcome.</summary>
    private sealed class BackAnimationCallback : Java.Lang.Object, IOnBackAnimationCallback
    {
        private bool _started;

        public void OnBackStarted(BackEvent backEvent)
        {
            _started = true;
            AndroidPlatform.Current?.OnBackStarted(new Point<Pixels>(backEvent.TouchX, backEvent.TouchY));
        }

        public void OnBackProgressed(BackEvent backEvent) => AndroidPlatform.Current?.OnBackProgressed(backEvent.Progress);

        public void OnBackCancelled()
        {
            _started = false;
            AndroidPlatform.Current?.OnBackCancelled();
        }

        // A back key press invokes without starting.
        public void OnBackInvoked()
        {
            bool started = _started;
            _started = false;
            AndroidPlatform.Current?.OnBackInvoked(started);
        }
    }
}
