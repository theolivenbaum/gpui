using System.Runtime.Versioning;
using System.Text;
using Gpui.Platform.Android.Ime;
using Gpui.Platform.Android.Input;
using Gpui.Platform.Android.Rendering;
using Gpui.Scheduler;

namespace Gpui.Platform.Android;

/// <summary>
/// GPUI's Android platform. The activity's UI thread is GPUI's foreground thread, and the activity's looper is the run
/// loop: <see cref="Run"/> launches the app and returns, as Rust's iOS backend does under UIKit, and foreground work runs
/// in looper messages the dispatcher posts. The activity (<c>Gpui.Platform.Android.Host</c>) forwards its lifecycle,
/// surface, input, IME and vsync callbacks to the <c>On…</c> methods. Those run inside Java callbacks, so they never
/// update the app synchronously: input is queued and dispatched from a looper message of its own.
/// </summary>
/// <remarks>
/// Android shows one activity window, so GPUI windows form a stack: the newest window gets the surface and input, and
/// the one below it returns when it closes.
/// </remarks>
public sealed class AndroidPlatform : IPlatform
{
    private readonly MainThreadDispatcher _dispatcher;
    private readonly List<AndroidWindow> _windows = [];
    private readonly Queue<Action> _deferred = new();
    private readonly List<PlatformInput> _scratch = [];
    private readonly AndroidDisplay _display;
    // Posted every frame: one delegate each, so the host can reuse its Java runnable.
    private readonly Action _drainDispatcher;
    private readonly Action _drainDeferred;
    private int _wakePosted;
    private bool _deferredPosted;
    private bool _vsyncRequested;
    private bool _quit;
    private nint _surface;
    private int _surfaceWidth;
    private int _surfaceHeight;
    private bool _started = true;
    private bool _resumed = true;
    private Edges<Pixels> _safeArea;
    private Edges<Pixels> _ime;
    private bool _nightMode;
    private IPlatformInputHandler? _inputHandler;
    private TimeSpan? _longPressDeadline;
    private Modifiers _modifiers;

    /// <summary>The host the next <see cref="Create"/> uses; the activity sets it before starting the app.</summary>
    public static IAndroidHost? CurrentHost { get; set; }

    /// <summary>The running platform, for the activity to forward its callbacks to (null before launch and after quit).</summary>
    public static AndroidPlatform? Current { get; private set; }

    /// <summary>The platform for <see cref="CurrentHost"/>, as <c>Application.CreatePlatform</c> makes it on Android.</summary>
    [SupportedOSPlatform("android")]
    public static AndroidPlatform Create(IPlatformTextSystem textSystem) =>
        new(textSystem, CurrentHost ?? throw new InvalidOperationException(
            "No Android host: start GPUI from a Gpui.Platform.Android.Host.GpuiActivity."), NdkSurfaceBackend.Instance,
            AndroidRendererChoice.Choose(AndroidRendererChoice.Requested(), CurrentHost.ApiLevel))
        {
            TraceFrames = Environment.GetEnvironmentVariable("GPUI_TRACE_FRAMES") is "1"
                || Native.SystemProperties.Get("debug.gpui.trace") is "1",
        };

    /// <param name="textSystem">The text system (see <see cref="Fonts.AndroidFonts"/>).</param>
    /// <param name="host">The activity.</param>
    /// <param name="surfaces">Creates presenters for surfaces.</param>
    /// <param name="renderer">The renderer windows try first.</param>
    /// <param name="dispatcher">The dispatcher; made on the calling thread, which must be the UI thread.</param>
    public AndroidPlatform(IPlatformTextSystem textSystem, IAndroidHost host, IAndroidSurfaceBackend surfaces, AndroidRendererKind renderer,
        MainThreadDispatcher? dispatcher = null)
    {
        TextSystem = textSystem;
        Host = host;
        Surfaces = surfaces;
        PreferredRenderer = renderer;
        _dispatcher = dispatcher ?? new MainThreadDispatcher();
        _drainDispatcher = DrainDispatcher;
        _drainDeferred = DrainDeferred;
        _dispatcher.Wake += OnWake;
        _display = new AndroidDisplay(this);
        _nightMode = host.IsNightMode;
        Ime = new ImeSession();
        Ime.EditsQueued += () => Defer(ApplyImeEdits);
        Touch = new TouchTranslator(new TouchSettings());
        Mouse = new MouseTranslator(Touch.Settings);
        Current = this;
    }

    public IAndroidHost Host { get; private set; }

    internal IAndroidSurfaceBackend Surfaces { get; }

    public AndroidRendererKind PreferredRenderer { get; }

    /// <summary>Logs each frame's timing to the console (logcat): <c>GPUI_TRACE_FRAMES=1</c> or <c>adb shell setprop debug.gpui.trace 1</c>.</summary>
    public bool TraceFrames { get; set; }

    public IDispatcher Dispatcher => _dispatcher;

    public IPlatformTextSystem TextSystem { get; }

    /// <summary>The input method's view of the focused text input, for the host's <c>InputConnection</c>.</summary>
    public ImeSession Ime { get; }

    internal TouchTranslator Touch { get; private set; }

    internal MouseTranslator Mouse { get; private set; }

    /// <summary>Takes the device's gesture thresholds (<c>ViewConfiguration</c>).</summary>
    public void SetTouchSettings(TouchSettings settings)
    {
        Touch = new TouchTranslator(settings);
        Mouse = new MouseTranslator(settings);
    }

    /// <summary>The windows, oldest first; the last one is on screen.</summary>
    public IReadOnlyList<AndroidWindow> Windows => _windows;

    internal AndroidWindow? Top => _windows.Count > 0 ? _windows[^1] : null;

    internal bool IsVisible => _started;

    internal bool IsResumed => _resumed;

    internal Edges<Pixels> SafeArea => _safeArea;

    internal Edges<Pixels> ImeInset => _ime;

    internal float Density => Host.DisplayMetrics.Density is > 0 and var d ? d : 1;

    internal (int Width, int Height) SurfaceSize => _surface != 0 ? (_surfaceWidth, _surfaceHeight)
        : (Host.DisplayMetrics.WidthPixels, Host.DisplayMetrics.HeightPixels);

    // ---- IPlatform ----------------------------------------------------------------------------------------------

    /// <summary>Launches the app and returns: the activity's looper is the run loop.</summary>
    public void Run(Action onFinishLaunching)
    {
        _quit = false;
        Current = this;
        onFinishLaunching();
    }

    public void Quit()
    {
        if (_quit)
        {
            return;
        }
        _quit = true;
        if (ReferenceEquals(Current, this))
        {
            Current = null;
        }
        Host.Finish();
    }

    /// <summary>Whether the app quit (<see cref="Quit"/>).</summary>
    public bool HasQuit => _quit;

    /// <summary>Android apps end with their activity; closing the last window quits, as on Linux and Windows.</summary>
    public bool QuitsAfterLastWindowByDefault => true;

    public void Activate(bool ignoringOtherApps)
    {
    }

    public IReadOnlyList<IPlatformDisplay> Displays => [_display];

    public IPlatformDisplay? PrimaryDisplay => _display;

    public IPlatformWindow OpenWindow(WindowId id, WindowParams options)
    {
        AndroidWindow? previous = Top;
        var window = new AndroidWindow(this, options);
        _windows.Add(window);
        if (previous is not null)
        {
            previous.Detach();
        }
        if (_surface != 0)
        {
            window.Attach(_surface, _surfaceWidth, _surfaceHeight);
        }
        return window;
    }

    internal void Remove(AndroidWindow window)
    {
        bool wasTop = ReferenceEquals(Top, window);
        _windows.Remove(window);
        if (wasTop && Top is { } next)
        {
            SetInputHandler(next, next.InputHandler);
            if (_surface != 0)
            {
                next.Attach(_surface, _surfaceWidth, _surfaceHeight);
            }
        }
    }

    public WindowAppearance WindowAppearance => _nightMode ? WindowAppearance.Dark : WindowAppearance.Light;

    public ClipboardItem? ReadClipboard(ClipboardKind kind) => kind switch
    {
        ClipboardKind.Standard => Host.ReadClipboardText() is { } text ? new ClipboardItem(text) : null,
        ClipboardKind.Primary or ClipboardKind.Find => null,
    };

    public void WriteClipboard(ClipboardKind kind, ClipboardItem item)
    {
        switch (kind)
        {
            case ClipboardKind.Standard:
                Host.WriteClipboardText(item.Text);
                break;
            case ClipboardKind.Primary:
            case ClipboardKind.Find:
                break;
        }
    }

    public void OpenUrl(string url) => Host.OpenUrl(url);

    /// <summary>The Storage Access Framework needs an activity result round trip: not ported yet (TODO.md, Android).</summary>
    public Task<IReadOnlyList<string>?> PromptForPaths(PathPromptOptions options) => Task.FromResult<IReadOnlyList<string>?>(null);

    public Task<string?> PromptForNewPath(string directory, string? suggestedName) => Task.FromResult<string?>(null);

    public float TextScaleFactor => Host.FontScale;

    public string CompositorName => "android";

    // ---- Run loop -----------------------------------------------------------------------------------------------

    private void OnWake()
    {
        // From any thread: one looper message drains the queue, however many runnables arrive meanwhile.
        if (Interlocked.Exchange(ref _wakePosted, 1) == 0)
        {
            Host.Post(_drainDispatcher);
        }
    }

    private void DrainDispatcher()
    {
        Volatile.Write(ref _wakePosted, 0);
        // A slice per message keeps input and vsync responsive; the rest goes in the next message.
        _dispatcher.DrainMainThreadQueue(TimeSpan.FromMilliseconds(8));
        if (_dispatcher.HasMainThreadWork)
        {
            OnWake();
        }
    }

    /// <summary>Queues work for a looper message of its own, outside the Java callback that asked for it.</summary>
    internal void Defer(Action action)
    {
        _deferred.Enqueue(action);
        if (!_deferredPosted)
        {
            _deferredPosted = true;
            Host.Post(_drainDeferred);
        }
    }

    /// <summary>Runs queued callbacks now (tests; the looper does this otherwise).</summary>
    internal void DrainDeferred()
    {
        _deferredPosted = false;
        bool input = false;
        while (_deferred.TryDequeue(out Action? action))
        {
            action();
            input = true;
        }
        if (input)
        {
            SyncIme();
        }
    }

    internal void RequestVsync()
    {
        if (!_vsyncRequested && _surface != 0 && _started)
        {
            _vsyncRequested = true;
            Host.RequestVsync();
        }
    }

    /// <summary>The host's vsync (<c>Choreographer</c> frame callback): the top window draws if it asked to.</summary>
    public void OnVsync()
    {
        _vsyncRequested = false;
        if (Top is { } window && window.PresentIfRequested())
        {
            RequestVsync();
        }
    }

    // ---- Lifecycle ----------------------------------------------------------------------------------------------

    /// <summary>A new activity took over (after the previous one was destroyed): its host serves the app from now on.</summary>
    public void AttachHost(IAndroidHost host)
    {
        Host = host;
        _quit = false;
        Current = this;
        Defer(() =>
        {
            ApplyConfiguration();
            Ime.Reset(_inputHandler);
        });
    }

    /// <summary><c>onStart</c>/<c>onStop</c>: the activity became visible or hidden.</summary>
    public void OnVisibilityChanged(bool visible)
    {
        _started = visible;
        Defer(() =>
        {
            foreach (AndroidWindow window in _windows)
            {
                window.SetVisible(visible && ReferenceEquals(window, Top));
            }
            if (visible)
            {
                RequestVsync();
            }
        });
    }

    /// <summary><c>onResume</c>/<c>onPause</c>: the activity gained or lost the foreground (GPUI's active window).</summary>
    public void OnResumed(bool resumed)
    {
        _resumed = resumed;
        Defer(() => Top?.SetActive(resumed));
    }

    /// <summary>
    /// <c>onDestroy</c>. A finishing activity closes the app's windows (closing the last one quits); one destroyed for
    /// recreation keeps them for the next activity (<see cref="AttachHost"/>).
    /// </summary>
    public void OnDestroyed(bool finishing)
    {
        if (!finishing)
        {
            return;
        }
        Defer(() =>
        {
            foreach (AndroidWindow window in _windows.ToArray())
            {
                window.Callbacks.Close?.Invoke();
            }
        });
    }

    /// <summary><c>onConfigurationChanged</c>: rotation, density, dark mode or font scale changed.</summary>
    public void OnConfigurationChanged() => Defer(ApplyConfiguration);

    private void ApplyConfiguration()
    {
        bool night = Host.IsNightMode;
        if (night != _nightMode)
        {
            _nightMode = night;
            foreach (AndroidWindow window in _windows)
            {
                window.Callbacks.AppearanceChanged?.Invoke();
            }
        }
        Top?.UpdateSize();
    }

    /// <summary>
    /// The window's insets changed (<c>OnApplyWindowInsetsListener</c>), in physical pixels: the system bars and display
    /// cutout (the safe area) and the soft keyboard.
    /// </summary>
    public void OnInsetsChanged(AndroidInsets systemBars, AndroidInsets cutout, AndroidInsets ime)
    {
        float density = Density;
        Edges<Pixels> bars = systemBars.ToLogical(density);
        Edges<Pixels> cut = cutout.ToLogical(density);
        Edges<Pixels> safe = new(Pixels.Max(bars.Top, cut.Top), Pixels.Max(bars.Right, cut.Right), Pixels.Max(bars.Bottom, cut.Bottom), Pixels.Max(bars.Left, cut.Left));
        Edges<Pixels> keyboard = ime.ToLogical(density);
        if (safe == _safeArea && keyboard == _ime)
        {
            return;
        }
        (_safeArea, _ime) = (safe, keyboard);
        // The core has no insets callback yet (Rust's on_insets_changed): a resize makes views that read
        // Window.Insets render again.
        Defer(() => Top?.NotifyInsetsChanged());
    }

    // ---- Surface ------------------------------------------------------------------------------------------------

    /// <summary>
    /// <c>surfaceCreated</c>: <paramref name="nativeWindow"/> is the surface's <c>ANativeWindow*</c> with a reference
    /// (<c>ANativeWindow_fromSurface</c>) the platform now owns.
    /// </summary>
    public void OnSurfaceCreated(nint nativeWindow, int width, int height)
    {
        if (_surface != 0)
        {
            OnSurfaceDestroyed();
        }
        (_surface, _surfaceWidth, _surfaceHeight) = (nativeWindow, width, height);
        Top?.Attach(nativeWindow, width, height);
        RequestVsync();
    }

    /// <summary><c>surfaceChanged</c>: the surface's size in physical pixels (rotation, multi-window, the keyboard with <c>adjustResize</c>).</summary>
    public void OnSurfaceChanged(int width, int height)
    {
        (_surfaceWidth, _surfaceHeight) = (width, height);
        Top?.SurfaceResized(width, height);
    }

    /// <summary>
    /// <c>surfaceDestroyed</c>: the presenter lets go of the surface before this returns, as Android requires, and the
    /// reference on the native window is released.
    /// </summary>
    public void OnSurfaceDestroyed()
    {
        if (_surface == 0)
        {
            return;
        }
        foreach (AndroidWindow window in _windows)
        {
            window.Detach();
        }
        Surfaces.Release(_surface);
        _surface = 0;
    }

    // ---- Input --------------------------------------------------------------------------------------------------

    /// <summary>
    /// A touch-screen <c>MotionEvent</c>: <paramref name="pointers"/> in physical pixels, <paramref name="time"/> its
    /// <c>getEventTime</c>.
    /// </summary>
    public void OnTouch(TouchAction action, int actionPointer, ReadOnlySpan<TouchPointer> pointers, TimeSpan time, AndroidMetaState meta)
    {
        float scale = 1 / Density;
        Span<TouchPointer> logical = pointers.Length <= 16 ? stackalloc TouchPointer[pointers.Length] : new TouchPointer[pointers.Length];
        for (int i = 0; i < pointers.Length; i++)
        {
            logical[i] = pointers[i] with { Position = pointers[i].Position * scale };
        }
        _modifiers = AndroidKeyMap.Modifiers(meta);
        Touch.Handle(action, actionPointer, logical, time, _modifiers, _scratch);
        bool tapped = action == TouchAction.Up && _scratch.Exists(e => e is MouseUpEvent);
        DeferInputs();
        if (tapped)
        {
            // Tapping a focused text input brings back a keyboard the user dismissed.
            Defer(() =>
            {
                if (_inputHandler is not null)
                {
                    Host.SetSoftKeyboardVisible(true);
                }
            });
        }
        ScheduleLongPress();
    }

    private void ScheduleLongPress()
    {
        if (Touch.LongPressDeadline is not { } deadline || deadline == _longPressDeadline)
        {
            return;
        }
        _longPressDeadline = deadline;
        Host.PostDelayed(Touch.Settings.LongPressTimeout, () =>
        {
            if (Touch.LongPressDeadline == deadline && Touch.Tick(deadline, _modifiers, _scratch))
            {
                DeferInputs();
            }
        });
    }

    /// <summary>A <c>MotionEvent</c> from a mouse or touchpad, in physical pixels.</summary>
    public void OnMouse(MouseAction action, AndroidButtons actionButton, AndroidButtons buttons, float x, float y, float scrollX, float scrollY, TimeSpan time, AndroidMetaState meta)
    {
        float scale = 1 / Density;
        _modifiers = AndroidKeyMap.Modifiers(meta);
        if (Mouse.Translate(action, actionButton, buttons, new Point<Pixels>(x * scale, y * scale), scrollX, scrollY, time, _modifiers) is { } input)
        {
            _scratch.Add(input);
            DeferInputs();
        }
    }

    private void DeferInputs()
    {
        foreach (PlatformInput input in _scratch)
        {
            Defer(() => Top?.Dispatch(input));
        }
        _scratch.Clear();
    }

    /// <summary>
    /// A hardware (or input method) key. Returns whether GPUI takes it: the system's keys (back, home, volume) stay with
    /// Android; back arrives through <see cref="OnBackPressed"/>.
    /// </summary>
    public bool OnKey(bool down, int keyCode, AndroidMetaState meta, int unicodeChar, int baseChar, int repeatCount)
    {
        switch (AndroidKeyMap.Classify(keyCode))
        {
            case AndroidKeyKind.System:
                return false;
            case AndroidKeyKind.Modifier:
                Modifiers modifiers = AndroidKeyMap.Modifiers(meta);
                bool capsLock = (meta & AndroidMetaState.CapsLock) != 0;
                Defer(() => Top?.Dispatch(new ModifiersChangedEvent(modifiers, new Capslock(capsLock))));
                return true;
            case AndroidKeyKind.Key:
                break;
        }
        if (AndroidKeyMap.Keystroke(keyCode, meta, unicodeChar, baseChar) is not { } keystroke)
        {
            return false;
        }
        _modifiers = keystroke.Modifiers;
        PlatformInput input = down ? new KeyDownEvent(keystroke, repeatCount > 0) : new KeyUpEvent(keystroke);
        Defer(() => Top?.Dispatch(input));
        return true;
    }

    /// <summary>
    /// The system's back gesture or key. GPUI sees escape (until the core has Rust's <c>BackGestureEvent</c>); when nothing
    /// handles it the task goes to the background, as Android does for a root activity.
    /// </summary>
    public void OnBackPressed() => Defer(() =>
    {
        if (Top is not { } window)
        {
            Host.MoveToBack();
            return;
        }
        var escape = new Keystroke(Modifiers.None, "escape");
        DispatchEventResult? result = window.Dispatch(new KeyDownEvent(escape));
        window.Dispatch(new KeyUpEvent(escape));
        if (result is not { Propagate: false } && result is not { DefaultPrevented: true })
        {
            Host.MoveToBack();
        }
    });

    // ---- Text input ---------------------------------------------------------------------------------------------

    internal void SetInputHandler(AndroidWindow window, IPlatformInputHandler? handler)
    {
        if (!ReferenceEquals(window, Top))
        {
            return;
        }
        bool focused = handler is not null;
        bool wasFocused = _inputHandler is not null;
        _inputHandler = handler;
        if (focused == wasFocused)
        {
            return;
        }
        // Called while the window draws: tell the input method from a looper message of its own.
        Defer(() =>
        {
            if ((_inputHandler is not null) != focused)
            {
                return;
            }
            Ime.Reset(_inputHandler);
            Host.RestartInput();
            Host.SetSoftKeyboardVisible(focused);
        });
    }

    private void ApplyImeEdits()
    {
        Ime.Apply(_inputHandler, TypeText);
    }

    /// <summary>Text an input method committed while no text input is focused: key presses, so key bindings still see it.</summary>
    private void TypeText(string text)
    {
        if (Top is not { } window)
        {
            return;
        }
        foreach (Rune rune in text.EnumerateRunes())
        {
            string typed = rune.ToString();
            var keystroke = new Keystroke(Modifiers.None, typed.ToLowerInvariant(), typed);
            window.Dispatch(new KeyDownEvent(keystroke));
            window.Dispatch(new KeyUpEvent(keystroke));
        }
    }

    /// <summary>After input: tell the input method about selection or text changes it didn't make.</summary>
    private void SyncIme()
    {
        if (_inputHandler is null || Ime.HasPendingEdits)
        {
            return;
        }
        switch (Ime.Sync(_inputHandler))
        {
            case ImeSyncResult.None:
                break;
            case ImeSyncResult.SelectionChanged:
                Host.UpdateSelection(Ime.SelectionStart, Ime.SelectionEnd, Ime.ComposingStart, Ime.ComposingEnd);
                break;
            case ImeSyncResult.TextChanged:
                Host.RestartInput();
                break;
        }
    }

    private sealed class AndroidDisplay(AndroidPlatform platform) : IPlatformDisplay
    {
        public DisplayId Id => new(0);

        public Bounds<Pixels> Bounds
        {
            get
            {
                AndroidDisplayMetrics metrics = platform.Host.DisplayMetrics;
                float density = platform.Density;
                return new Bounds<Pixels>(default, new Size<Pixels>(metrics.WidthPixels / density, metrics.HeightPixels / density));
            }
        }

        public Bounds<Pixels> VisibleBounds
        {
            get
            {
                Bounds<Pixels> bounds = Bounds;
                Edges<Pixels> safe = platform.SafeArea;
                return new Bounds<Pixels>(new Point<Pixels>(safe.Left, safe.Top),
                    new Size<Pixels>(bounds.Size.Width - safe.Left - safe.Right, bounds.Size.Height - safe.Top - safe.Bottom));
            }
        }

        public float ScaleFactor => platform.Density;

        public TimeSpan? RefreshInterval => platform.Host.DisplayMetrics.RefreshRate > 0
            ? TimeSpan.FromSeconds(1 / platform.Host.DisplayMetrics.RefreshRate)
            : null;
    }
}
