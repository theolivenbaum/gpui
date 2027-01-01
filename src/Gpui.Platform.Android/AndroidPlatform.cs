using System.Runtime.Versioning;
using System.Text;
using Gpui.Platform.Android.Ime;
using Gpui.Platform.Android.Input;
using Gpui.Platform.Android.Rendering;
using Gpui.Platform.Android.Storage;
using Gpui.Scheduler;

namespace Gpui.Platform.Android;

/// <summary>
/// GPUI's Android platform. The activity's UI thread is GPUI's foreground thread, and the activity's looper is the run
/// loop: <see cref="Run"/> launches the app and returns, as Rust's iOS backend does under UIKit, and foreground work runs
/// in looper messages the dispatcher posts. The activity (<c>Gpui.Platform.Android.Host</c>) forwards its lifecycle,
/// surface, input, IME and vsync callbacks to the <c>On…</c> methods. Those run inside Java callbacks, so they never
/// update the app synchronously: input is queued and dispatched from a looper message of its own. Touches reach GPUI as
/// raw <see cref="TouchEvent"/>s for its gesture recognizer (tuned by <see cref="Gestures"/>), the back gesture as
/// <see cref="BackGestureEvent"/>s, insets through <see cref="PlatformWindowCallbacks.InsetsChanged"/>, the activity's
/// lifecycle through <see cref="OnAppLifecycle"/>, and the focused text input's state drives the soft keyboard and the
/// input method (<see cref="Ime"/>).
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
    private readonly Action _reportCursor;
    private ImeCursorAnchor? _lastCursorAnchor;
    private bool _cursorReportQueued;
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
    private Corners<Pixels> _cornerRadii;
    private bool _nightMode;
    private IPlatformInputHandler? _inputHandler;
    private bool _textInputFocused;
    private bool _applyingImeEdits;
    private Modifiers _modifiers;
    private Action<AppLifecyclePhase>? _lifecycle;
    private Action? _memoryWarning;
    private bool _backClaimed;
    private Point<Pixels> _backStart;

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
        _displayId = host.DisplayId;
        Ime = new ImeSession();
        Ime.EditsQueued += () => Defer(ApplyImeEdits);
        _reportCursor = () =>
        {
            _cursorReportQueued = false;
            ReportCursorAnchor(force: false);
        };
        Ime.CursorUpdateRequested += () => Defer(() => ReportCursorAnchor(force: true));
        Documents = new AndroidDocuments(this);
        Touch = new TouchEventMapper();
        Gestures = new AndroidGestures(AndroidGestures.DefaultTuning);
        Mouse = new MouseTranslator(Gestures.Tuning);
        SetGestureTuning(host.GestureTuning);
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

    internal TouchEventMapper Touch { get; }

    internal AndroidDocuments Documents { get; }

    internal MouseTranslator Mouse { get; private set; }

    /// <summary>Android's gesture tuning for GPUI's recognizers; pinches are recognized here.</summary>
    public AndroidGestures Gestures { get; private set; }

    IPlatformGestures? IPlatform.Gestures => Gestures;

    /// <summary>The focused text input's preferences for the soft keyboard (<see cref="IPlatformWindow.SetTextInputConfiguration"/>).</summary>
    public TextInputConfiguration TextInputConfiguration { get; private set; }

    /// <summary>Takes the device's gesture thresholds; windows read them when their first touch arrives.</summary>
    private void SetGestureTuning(GestureTuning tuning)
    {
        Gestures = new AndroidGestures(tuning);
        Mouse = new MouseTranslator(tuning);
        Touch.TapSlop = tuning.TouchSlop;
    }

    public void OnAppLifecycle(Action<AppLifecyclePhase> callback) => _lifecycle = callback;

    public void OnMemoryWarning(Action callback) => _memoryWarning = callback;

    /// <summary>The windows, oldest first; the last one is on screen.</summary>
    public IReadOnlyList<AndroidWindow> Windows => _windows;

    internal AndroidWindow? Top => _windows.Count > 0 ? _windows[^1] : null;

    /// <summary>The accessibility tree of the window on screen, for the view's <c>AccessibilityNodeProvider</c>.</summary>
    public Accessibility.AndroidA11yAdapter? Accessibility => Top?.Accessibility;

    internal bool IsVisible => _started;

    internal bool IsResumed => _resumed;

    internal Edges<Pixels> SafeArea => _safeArea;

    internal Edges<Pixels> ImeInset => _ime;

    internal Corners<Pixels> CornerRadii => _cornerRadii;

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
        Documents.FlushSavedDocuments();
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

    /// <summary>
    /// The activity's display first (sized by the activity, with the safe area as its visible bounds), then the others
    /// <c>DisplayManager</c> lists (external screens, casting, virtual displays). Android has no global arrangement, so
    /// each is at the origin, as iOS's screens are.
    /// </summary>
    public IReadOnlyList<IPlatformDisplay> Displays
    {
        get
        {
            var displays = new List<IPlatformDisplay> { _display };
            int current = Host.DisplayId;
            foreach (AndroidDisplayInfo info in Host.Displays)
            {
                if (info.Id != current)
                {
                    displays.Add(new OtherDisplay(info));
                }
            }
            return displays;
        }
    }

    private Action? _displaysChanged;
    private int _displayId;

    public void OnDisplaysChanged(Action callback) => _displaysChanged = callback;

    /// <summary><c>DisplayManager.DisplayListener</c>: a display was added, removed or changed.</summary>
    public void OnDisplaysChanged() => Defer(() =>
    {
        _displaysChanged?.Invoke();
        CheckDisplay();
    });

    /// <summary>The activity moved to another display (a configuration change tells): its windows' display changed.</summary>
    private void CheckDisplay()
    {
        int id = Host.DisplayId;
        if (id == _displayId)
        {
            return;
        }
        _displayId = id;
        foreach (AndroidWindow window in _windows)
        {
            window.Callbacks.DisplayChanged?.Invoke();
        }
    }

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

    /// <summary>The largest clipboard image read (a content URI can stream anything).</summary>
    internal const int MaxClipboardImageBytes = 64 << 20;

    private ClipboardImagePreferences _imagePreferences = ClipboardImagePreferences.Default;

    public void SetClipboardImagePreferences(ClipboardImagePreferences preferences) => _imagePreferences = preferences;

    /// <summary>
    /// The clipboard: an image when the clip's URI offers an image type (read through <c>ContentResolver</c>), with the
    /// item's text if it has some, else the text.
    /// </summary>
    public ClipboardItem? ReadClipboard(ClipboardKind kind) => kind switch
    {
        ClipboardKind.Standard => ReadStandardClipboard(),
        ClipboardKind.Primary or ClipboardKind.Find => null,
    };

    private ClipboardItem? ReadStandardClipboard()
    {
        if (Host.ReadClipboard() is not { } clip)
        {
            return null;
        }
        if (clip.Uri is { } uri && _imagePreferences.Candidates(clip.MimeTypes) is [var (format, _), ..] && ReadImageBytes(uri) is { } bytes)
        {
            return new ClipboardItem(clip.Text ?? "") { Image = new Image(format, bytes) };
        }
        return clip.Text is { } text ? new ClipboardItem(text) : null;
    }

    private byte[]? ReadImageBytes(string uri)
    {
        try
        {
            using Stream? stream = Host.OpenDocument(uri, write: false);
            if (stream is null)
            {
                return null;
            }
            using var buffer = new MemoryStream();
            Span<byte> chunk = stackalloc byte[16384];
            int read;
            while ((read = stream.Read(chunk)) > 0)
            {
                if (buffer.Length + read > MaxClipboardImageBytes)
                {
                    return null;
                }
                buffer.Write(chunk[..read]);
            }
            return buffer.ToArray();
        }
        catch (IOException e)
        {
            Console.Error.WriteLine($"gpui: reading the clipboard image failed: {e.Message}");
            return null;
        }
    }

    public void WriteClipboard(ClipboardKind kind, ClipboardItem item)
    {
        switch (kind)
        {
            case ClipboardKind.Standard:
                if (item.Image is { } image)
                {
                    Host.WriteClipboardImage(image.Bytes, image.Format.MimeType, item.Text.Length > 0 ? item.Text : null);
                }
                else
                {
                    Host.WriteClipboardText(item.Text);
                }
                break;
            case ClipboardKind.Primary:
            case ClipboardKind.Find:
                break;
        }
    }

    public void OpenUrl(string url) => Host.OpenUrl(url);

    /// <summary>
    /// The system's document picker (Storage Access Framework); the picked documents are copied into the app's cache and
    /// their copies' paths returned (<see cref="AndroidDocuments"/>). Directory prompts fail with <see cref="NotSupportedException"/>.
    /// </summary>
    public Task<IReadOnlyList<string>?> PromptForPaths(PathPromptOptions options) => Documents.PromptForPaths(options);

    /// <summary>
    /// The system's "save as" (<c>ACTION_CREATE_DOCUMENT</c>): answers with a cache file that is copied into the new
    /// document when it changes (<see cref="AndroidDocuments"/>); <paramref name="directory"/> can't be honoured.
    /// </summary>
    public Task<string?> PromptForNewPath(string directory, string? suggestedName) => Documents.PromptForNewPath(suggestedName);

    /// <summary>
    /// The activity's <c>onActivityResult</c>: true if it answered one of GPUI's document prompts (the activity passes
    /// other results on). <paramref name="uris"/> are the picked documents, empty if the user cancelled.
    /// </summary>
    public bool OnActivityResult(int requestCode, bool ok, IReadOnlyList<string> uris) => Documents.OnActivityResult(requestCode, ok, uris);

    /// <summary>Copies files returned by <see cref="PromptForNewPath"/> that changed into their documents now (also done on pause, stop and quit).</summary>
    public void FlushSavedDocuments() => Documents.FlushSavedDocuments();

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
            Ime.Reset(_textInputFocused ? _inputHandler : null);
        });
    }

    /// <summary><c>onStart</c>/<c>onStop</c>: the activity became visible or hidden.</summary>
    public void OnVisibilityChanged(bool visible)
    {
        _started = visible;
        if (!visible)
        {
            Documents.FlushSavedDocuments();
        }
        Defer(() =>
        {
            _lifecycle?.Invoke(visible ? AppLifecyclePhase.Foreground : AppLifecyclePhase.Background);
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
        if (!resumed)
        {
            Documents.FlushSavedDocuments();
        }
        Defer(() =>
        {
            Top?.SetActive(resumed);
            _lifecycle?.Invoke(resumed ? AppLifecyclePhase.Active : AppLifecyclePhase.Inactive);
        });
    }

    /// <summary>
    /// <c>onDestroy</c>. A finishing activity closes the app's windows (closing the last one quits); one destroyed for
    /// recreation keeps them for the next activity (<see cref="AttachHost"/>).
    /// </summary>
    public void OnDestroyed(bool finishing)
    {
        if (!finishing)
        {
            // Its windows wait for the next activity, as an iOS scene's do when it disconnects.
            Defer(() => _lifecycle?.Invoke(AppLifecyclePhase.Disconnected));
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

    /// <summary><c>onTrimMemory</c> at a level that asks for memory back, or <c>onLowMemory</c>.</summary>
    public void OnLowMemory() => Defer(() => _memoryWarning?.Invoke());

    /// <summary><c>onConfigurationChanged</c>: rotation, density, dark mode or font scale changed.</summary>
    public void OnConfigurationChanged() => Defer(ApplyConfiguration);

    private void ApplyConfiguration()
    {
        CheckDisplay();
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
    /// cutout (the safe area), the soft keyboard, and the display's rounded corners (<see cref="WindowInsets.CornerRadii"/>,
    /// as the iOS backend reports them).
    /// </summary>
    public void OnInsetsChanged(AndroidInsets systemBars, AndroidInsets cutout, AndroidInsets ime, AndroidCornerRadii corners = default)
    {
        float density = Density;
        Edges<Pixels> bars = systemBars.ToLogical(density);
        Edges<Pixels> cut = cutout.ToLogical(density);
        Edges<Pixels> safe = new(Pixels.Max(bars.Top, cut.Top), Pixels.Max(bars.Right, cut.Right), Pixels.Max(bars.Bottom, cut.Bottom), Pixels.Max(bars.Left, cut.Left));
        Edges<Pixels> keyboard = ime.ToLogical(density);
        Corners<Pixels> radii = corners.ToLogical(density);
        if (safe == _safeArea && keyboard == _ime && radii == _cornerRadii)
        {
            return;
        }
        (_safeArea, _ime, _cornerRadii) = (safe, keyboard, radii);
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
    /// A touch-screen <c>MotionEvent</c>: <paramref name="pointers"/> in physical pixels, <paramref name="age"/> how long
    /// ago it was sampled (<c>SystemClock.uptimeMillis() - getEventTime()</c>), which dates it on GPUI's clock.
    /// </summary>
    public void OnTouch(TouchAction action, int actionPointer, ReadOnlySpan<TouchPointer> pointers, TimeSpan age, AndroidMetaState meta) =>
        OnTouch(action, actionPointer, pointers, age, meta, [], null);

    /// <summary>
    /// A touch-screen <c>MotionEvent</c> with what Android adds to a one-finger move: <paramref name="history"/>, the
    /// samples it batched since the last event (oldest first), which become moves of their own so velocity and pans see
    /// every sample, and <paramref name="predicted"/>, where <c>MotionPredictor</c> (API 34) expects the finger a frame
    /// from now (physical pixels), which becomes the move's <see cref="TouchEvent.PredictedPosition"/>.
    /// </summary>
    public void OnTouch(TouchAction action, int actionPointer, ReadOnlySpan<TouchPointer> pointers, TimeSpan age, AndroidMetaState meta,
        ReadOnlySpan<TouchHistorySample> history, Point<Pixels>? predicted)
    {
        float scale = 1 / Density;
        Span<TouchPointer> logical = pointers.Length <= 16 ? stackalloc TouchPointer[pointers.Length] : new TouchPointer[pointers.Length];
        for (int i = 0; i < pointers.Length; i++)
        {
            logical[i] = pointers[i] with { Position = pointers[i].Position * scale };
        }
        _modifiers = AndroidKeyMap.Modifiers(meta);
        TimeSpan now = _dispatcher.Now;
        bool oneFingerMove = action == TouchAction.Move && pointers.Length == 1;
        if (oneFingerMove)
        {
            Span<TouchPointer> sample = stackalloc TouchPointer[1];
            foreach (TouchHistorySample past in history)
            {
                sample[0] = new TouchPointer(pointers[0].Id, past.Position * scale);
                Touch.Handle(TouchAction.Move, actionPointer, sample, now - (past.Age > TimeSpan.Zero ? past.Age : TimeSpan.Zero), _modifiers, _scratch);
            }
        }
        TimeSpan timestamp = now - (age > TimeSpan.Zero ? age : TimeSpan.Zero);
        int before = _scratch.Count;
        Touch.Handle(action, actionPointer, logical, timestamp, _modifiers, _scratch);
        if (oneFingerMove && predicted is { } ahead && _scratch.Count == before + 1
            && _scratch[^1] is TouchEvent { Phase: TouchPhase.Moved } moved)
        {
            _scratch[^1] = moved with { PredictedPosition = ahead * scale };
        }
        bool tapped = action == TouchAction.Up && Touch.LastTouchWasTap;
        DeferInputs();
        if (tapped)
        {
            // Tapping the focused text input again brings back a keyboard the user dismissed (as tapping an EditText does).
            Defer(() =>
            {
                if (_textInputFocused && _inputHandler?.QueryAcceptsFocusedTextInput() == true)
                {
                    Host.SetSoftKeyboardVisible(true);
                }
            });
        }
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
    /// Android; back arrives through <see cref="OnBackStarted"/> and friends.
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

    // ---- Back gesture -------------------------------------------------------------------------------------------

    /// <summary>
    /// The system's back gesture started (<c>OnBackAnimationCallback.onBackStarted</c>, API 34+), at
    /// <paramref name="position"/> in physical pixels (null: the leading edge). GPUI offers a
    /// <see cref="BackGestureEvent"/> to the element under it; an element that claims it gets the progress and the outcome,
    /// and otherwise back does what Android does for a root activity (<see cref="OnBackInvoked"/>).
    /// </summary>
    public void OnBackStarted(Point<Pixels>? position) => Defer(() => BeginBack(position));

    /// <summary><c>onBackProgressed</c>: how far the gesture went toward going back, 0 to 1.</summary>
    public void OnBackProgressed(float progress) => Defer(() =>
    {
        if (_backClaimed)
        {
            Top?.Dispatch(new BackGestureEvent(BackGesturePhase.Progressed, _backStart, Math.Clamp(progress, 0, 1)));
        }
    });

    /// <summary><c>onBackCancelled</c>: the user let go without going back.</summary>
    public void OnBackCancelled() => Defer(() =>
    {
        if (_backClaimed)
        {
            _backClaimed = false;
            Top?.Dispatch(new BackGestureEvent(BackGesturePhase.Cancelled, _backStart, 0));
        }
    });

    /// <summary>
    /// <c>onBackInvoked</c> (or <c>onBackPressed</c> before API 33, which has no start): back happened. The claiming
    /// element sees <see cref="BackGesturePhase.Committed"/>; with none, the task goes to the background.
    /// </summary>
    public void OnBackInvoked(bool started) => Defer(() =>
    {
        if (!started)
        {
            BeginBack(null);
        }
        if (_backClaimed && Top is { } window)
        {
            _backClaimed = false;
            window.Dispatch(new BackGestureEvent(BackGesturePhase.Committed, _backStart, 1));
            return;
        }
        Host.MoveToBack();
    });

    private void BeginBack(Point<Pixels>? position)
    {
        float scale = 1 / Density;
        _backStart = position is { } p ? p * scale : new Point<Pixels>(0, Top?.ContentSize.Height.Value / 2 ?? 0);
        _backClaimed = Top?.Dispatch(new BackGestureEvent(BackGesturePhase.Started, _backStart, 0)) is { DefaultPrevented: true };
    }

    // ---- Text input ---------------------------------------------------------------------------------------------

    internal void SetInputHandler(AndroidWindow window, IPlatformInputHandler? handler)
    {
        if (ReferenceEquals(window, Top))
        {
            _inputHandler = handler;
        }
    }

    /// <summary>GPUI asked for the soft keyboard (<see cref="Window.RequestVirtualKeyboard"/>) or to hide it.</summary>
    internal void SetSoftKeyboardVisible(AndroidWindow window, bool visible)
    {
        if (ReferenceEquals(window, Top))
        {
            Defer(() => Host.SetSoftKeyboardVisible(visible));
        }
    }

    internal void SetTextInputConfiguration(AndroidWindow window, TextInputConfiguration configuration)
    {
        if (!ReferenceEquals(window, Top) || configuration == TextInputConfiguration)
        {
            return;
        }
        TextInputConfiguration = configuration;
        // The EditorInfo the input method got for the focused field is out of date (a field gaining focus restarts anyway).
        bool focused = _textInputFocused;
        Defer(() =>
        {
            if (focused && _textInputFocused)
            {
                Host.RestartInput();
            }
        });
    }

    /// <summary>
    /// The focused text input's state changed (called while the window draws, so handled in a looper message of its
    /// own): focus starts or ends an input session and shows or hides the keyboard; selection and content changes the
    /// app made are passed on to the input method.
    /// </summary>
    internal void TextInputStateChanged(AndroidWindow window, TextInputStateChange change)
    {
        if (!ReferenceEquals(window, Top))
        {
            return;
        }
        switch (change)
        {
            case TextInputStateChange.FocusGained:
            case TextInputStateChange.FocusLost:
                bool focused = change == TextInputStateChange.FocusGained;
                _textInputFocused = focused;
                Defer(() =>
                {
                    if (_textInputFocused != focused)
                    {
                        return;
                    }
                    Ime.Reset(focused ? _inputHandler : null);
                    _lastCursorAnchor = null;
                    Host.RestartInput();
                    Host.SetSoftKeyboardVisible(focused);
                });
                break;
            case TextInputStateChange.SelectionChanged:
            case TextInputStateChange.ContentChanged:
                if (!_applyingImeEdits)
                {
                    Defer(SyncIme);
                }
                break;
        }
    }

    private void ApplyImeEdits()
    {
        _applyingImeEdits = true;
        try
        {
            Ime.Apply(_textInputFocused ? _inputHandler : null, TypeText);
        }
        finally
        {
            _applyingImeEdits = false;
        }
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

    /// <summary>
    /// Tells the input method about selection or text changes it didn't make: after its own edits (it expects
    /// <c>updateSelection</c>), after input that may have edited (hardware keys), and when the app reports a change.
    /// </summary>
    private void SyncIme()
    {
        if (!_textInputFocused || _inputHandler is null || Ime.HasPendingEdits)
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
        // Monitoring input methods hear every change, their own edits included (as EditText reports them).
        if (Ime.TryTakeExtractedTextUpdate(out int token, out ImeExtractedText extracted))
        {
            Host.UpdateExtractedText(token, extracted);
        }
        ReportCursorAnchor(force: false);
    }

    /// <summary>
    /// Tells the input method where the caret and composition are (<c>updateCursorAnchorInfo</c>): when it asks
    /// (<paramref name="force"/>), and, while it monitors, whenever that changed (after input and after frames, which can
    /// move the text without editing it).
    /// </summary>
    private void ReportCursorAnchor(bool force)
    {
        if (!force && !Ime.MonitorsCursor)
        {
            return;
        }
        if (!_textInputFocused || _inputHandler is null || Ime.HasPendingEdits || !Ime.IsActive)
        {
            return;
        }
        ImeCursorAnchor anchor = ImeCursorAnchor.Compute(Ime, _inputHandler, Density, Host.ViewLocationOnScreen);
        if (!force && anchor.SameAs(_lastCursorAnchor))
        {
            return;
        }
        _lastCursorAnchor = anchor;
        Host.UpdateCursorAnchorInfo(anchor);
    }

    /// <summary>A frame was drawn: a monitored cursor may have moved (scrolling, layout), checked outside the frame.</summary>
    internal void AfterFrame(AndroidWindow window)
    {
        if (Ime.MonitorsCursor && _textInputFocused && ReferenceEquals(window, Top) && !_cursorReportQueued)
        {
            _cursorReportQueued = true;
            Defer(_reportCursor);
        }
    }

    /// <summary>A display the activity isn't on.</summary>
    private sealed class OtherDisplay(AndroidDisplayInfo info) : IPlatformDisplay
    {
        private float Density => info.Density > 0 ? info.Density : 1;

        public DisplayId Id => new((uint)info.Id);

        public Bounds<Pixels> Bounds => new(default, new Size<Pixels>(info.WidthPixels / Density, info.HeightPixels / Density));

        public Bounds<Pixels> VisibleBounds => Bounds;

        public float ScaleFactor => Density;

        public TimeSpan? RefreshInterval => info.RefreshRate > 0 ? TimeSpan.FromSeconds(1 / info.RefreshRate) : null;

        public override string ToString() => info.Name ?? $"display {info.Id}";
    }

    private sealed class AndroidDisplay(AndroidPlatform platform) : IPlatformDisplay
    {
        public DisplayId Id => new((uint)platform.Host.DisplayId);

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
