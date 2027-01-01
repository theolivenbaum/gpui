using Android.Content;
using Android.Runtime;
using Android.Text;
using Android.Views;
using Android.Views.InputMethods;
using Gpui.Platform.Android.Ime;
using Gpui.Platform.Android.Input;
using Gpui.Platform.Android.Native;
using AWindowInsets = Android.Views.WindowInsets;
using AAxis = Android.Views.Axis;

namespace Gpui.Platform.Android.Host;

/// <summary>
/// The view GPUI draws into and takes input from: a <see cref="SurfaceView"/> whose surface the platform renders to
/// (Vulkan or software through its <c>ANativeWindow</c>), that forwards touches, mouse and keys, opens an
/// <see cref="GpuiInputConnection"/> for input methods while a GPUI text input is focused, and reports window insets.
/// </summary>
public sealed class GpuiSurfaceView : SurfaceView, ISurfaceHolderCallback, View.IOnApplyWindowInsetsListener
{
    private TouchPointer[] _pointers = new TouchPointer[4];
    private TouchHistorySample[] _history = new TouchHistorySample[8];
    private MotionPredictor? _predictor;
    private GpuiAccessibilityNodeProvider? _accessibility;

    public GpuiSurfaceView(Context context)
        : base(context)
    {
        Focusable = true;
        FocusableInTouchMode = true;
        Holder!.AddCallback(this);
        SetOnApplyWindowInsetsListener(this);
    }

    private static AndroidPlatform? Platform => AndroidPlatform.Current;

    // ---- Surface ------------------------------------------------------------------------------------------------

    public void SurfaceCreated(ISurfaceHolder holder)
    {
        if (Platform is not { } platform || holder.Surface is not { } surface)
        {
            return;
        }
        // SAFETY: the JNI environment belongs to this (UI) thread; ANativeWindow_fromSurface takes a reference the
        // platform releases in SurfaceDestroyed, after its presenter stopped using the window.
        nint window = NativeWindow.FromSurface(JNIEnv.Handle, surface.Handle);
        if (window == 0)
        {
            return;
        }
        platform.OnSurfaceCreated(window, NativeWindow.GetWidth(window), NativeWindow.GetHeight(window));
    }

    public void SurfaceChanged(ISurfaceHolder holder, [GeneratedEnum] global::Android.Graphics.Format format, int width, int height) =>
        Platform?.OnSurfaceChanged(width, height);

    public void SurfaceDestroyed(ISurfaceHolder holder) => Platform?.OnSurfaceDestroyed();

    // ---- Insets -------------------------------------------------------------------------------------------------

    public AWindowInsets OnApplyWindowInsets(View? view, AWindowInsets? insets)
    {
        if (insets is null)
        {
            return null!;
        }
        if (Platform is { } platform)
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(30))
            {
                platform.OnInsetsChanged(
                    Convert(insets.GetInsets(AWindowInsets.Type.SystemBars())),
                    Convert(insets.GetInsets(AWindowInsets.Type.DisplayCutout())),
                    Convert(insets.GetInsets(AWindowInsets.Type.Ime())),
                    CornerRadii(insets));
            }
            else
            {
#pragma warning disable CA1422 // The pre-API 30 insets, used only there.
                var bars = new AndroidInsets(insets.SystemWindowInsetLeft, insets.SystemWindowInsetTop, insets.SystemWindowInsetRight, insets.SystemWindowInsetBottom);
#pragma warning restore CA1422
                AndroidInsets cutout = OperatingSystem.IsAndroidVersionAtLeast(28) && insets.DisplayCutout is { } c
                    ? new AndroidInsets(c.SafeInsetLeft, c.SafeInsetTop, c.SafeInsetRight, c.SafeInsetBottom)
                    : default;
                platform.OnInsetsChanged(bars, cutout, default);
            }
        }
        return insets;
    }

    private static AndroidInsets Convert(global::Android.Graphics.Insets insets) => new(insets.Left, insets.Top, insets.Right, insets.Bottom);

    /// <summary>The display's rounded corners the window touches (API 31+).</summary>
    private static AndroidCornerRadii CornerRadii(AWindowInsets insets)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(31))
        {
            return default;
        }
        int Radius(RoundedCornerPosition position) => insets.GetRoundedCorner((int)position)?.Radius ?? 0;
        return new AndroidCornerRadii(Radius(RoundedCornerPosition.TopLeft), Radius(RoundedCornerPosition.TopRight),
            Radius(RoundedCornerPosition.BottomRight), Radius(RoundedCornerPosition.BottomLeft));
    }

    // ---- Pointer input ------------------------------------------------------------------------------------------

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null || Platform is not { } platform)
        {
            return false;
        }
        if (e.IsFromSource(InputSourceType.Mouse))
        {
            return OnMouse(platform, e);
        }
        TouchAction? action = e.ActionMasked switch
        {
            MotionEventActions.Down => TouchAction.Down,
            MotionEventActions.PointerDown => TouchAction.PointerDown,
            MotionEventActions.Move => TouchAction.Move,
            MotionEventActions.PointerUp => TouchAction.PointerUp,
            MotionEventActions.Up => TouchAction.Up,
            MotionEventActions.Cancel => TouchAction.Cancel,
            _ => null,
        };
        if (action is not { } touch)
        {
            return false;
        }
        int count = e.PointerCount;
        if (_pointers.Length < count)
        {
            _pointers = new TouchPointer[count];
        }
        for (int i = 0; i < count; i++)
        {
            _pointers[i] = new TouchPointer(e.GetPointerId(i), new Point<Pixels>(e.GetX(i), e.GetY(i)));
        }
        // Dated by age: event times count from boot (uptimeMillis), GPUI's clock from the app's start.
        long uptime = global::Android.OS.SystemClock.UptimeMillis();
        TimeSpan age = TimeSpan.FromMilliseconds(uptime - e.EventTime);
        int history = 0;
        Point<Pixels>? predicted = null;
        if (touch == TouchAction.Move && count == 1)
        {
            // Samples the system batched into this move, oldest first.
            history = e.HistorySize;
            if (_history.Length < history)
            {
                _history = new TouchHistorySample[history];
            }
            for (int h = 0; h < history; h++)
            {
                _history[h] = new TouchHistorySample(new Point<Pixels>(e.GetHistoricalX(0, h), e.GetHistoricalY(0, h)),
                    TimeSpan.FromMilliseconds(uptime - e.GetHistoricalEventTime(h)));
            }
        }
        if (OperatingSystem.IsAndroidVersionAtLeast(34))
        {
            predicted = Predict(e, touch, count);
        }
        platform.OnTouch(touch, e.GetPointerId(e.ActionIndex), _pointers.AsSpan(0, count), age, (AndroidMetaState)(int)e.MetaState,
            _history.AsSpan(0, history), predicted);
        return true;
    }

    /// <summary>Where <see cref="MotionPredictor"/> expects a single finger a frame after this move (API 34, where the device supports it).</summary>
    [global::System.Runtime.Versioning.SupportedOSPlatform("android34.0")]
    private Point<Pixels>? Predict(MotionEvent e, TouchAction action, int count)
    {
        _predictor ??= new MotionPredictor(Context!);
        // The predictor learns from the whole gesture, downs and ups included.
        _predictor.Record(e);
        if (action != TouchAction.Move || count != 1 || !_predictor.IsPredictionAvailable(e.DeviceId, InputSourceType.Touchscreen))
        {
            return null;
        }
        float refresh = Display?.RefreshRate is > 0 and var hz ? hz : 60;
        using MotionEvent? prediction = _predictor.Predict(e.EventTimeNanos + (long)(1e9 / refresh));
        if (prediction is null || prediction.PointerCount == 0)
        {
            return null;
        }
        int index = prediction.FindPointerIndex(e.GetPointerId(0));
        return index < 0 ? null : new Point<Pixels>(prediction.GetX(index), prediction.GetY(index));
    }

    public override bool OnGenericMotionEvent(MotionEvent? e)
    {
        if (e is not null && Platform is { } platform && e.IsFromSource(InputSourceType.ClassPointer))
        {
            return OnMouse(platform, e);
        }
        return base.OnGenericMotionEvent(e);
    }

    private static bool OnMouse(AndroidPlatform platform, MotionEvent e)
    {
        MouseAction? action = e.ActionMasked switch
        {
            MotionEventActions.HoverEnter or MotionEventActions.HoverMove => MouseAction.Hover,
            MotionEventActions.HoverExit => MouseAction.Exit,
            MotionEventActions.ButtonPress => MouseAction.Press,
            MotionEventActions.ButtonRelease => MouseAction.Release,
            MotionEventActions.Move => MouseAction.Drag,
            MotionEventActions.Scroll => MouseAction.Scroll,
            _ => null,
        };
        if (action is not { } mouse)
        {
            // Down and up come with ButtonPress and ButtonRelease (API 23+).
            return e.ActionMasked is MotionEventActions.Down or MotionEventActions.Up;
        }
        AndroidButtons actionButton = OperatingSystem.IsAndroidVersionAtLeast(23) ? (AndroidButtons)(int)e.ActionButton : AndroidButtons.None;
        platform.OnMouse(mouse, actionButton, (AndroidButtons)(int)e.ButtonState, e.GetX(), e.GetY(),
            e.GetAxisValue(AAxis.Hscroll), e.GetAxisValue(AAxis.Vscroll), TimeSpan.FromMilliseconds(e.EventTime), (AndroidMetaState)(int)e.MetaState);
        return true;
    }

    // ---- Accessibility ------------------------------------------------------------------------------------------

    /// <summary>GPUI's accessibility tree as virtual views; the first query activates it (<c>AndroidA11yAdapter</c>).</summary>
    public override global::Android.Views.Accessibility.AccessibilityNodeProvider? AccessibilityNodeProvider =>
        _accessibility ??= new GpuiAccessibilityNodeProvider(this);

    /// <summary>With touch exploration on (TalkBack), touches arrive as hover events: they move TalkBack's cursor over GPUI's nodes.</summary>
    protected override bool DispatchHoverEvent(MotionEvent? e)
    {
        if (e is not null && e.IsFromSource(InputSourceType.Touchscreen) && Platform?.Accessibility is { } adapter
            && Context?.GetSystemService(Context.AccessibilityService) is global::Android.Views.Accessibility.AccessibilityManager { IsTouchExplorationEnabled: true })
        {
            switch (e.ActionMasked)
            {
                case MotionEventActions.HoverEnter:
                case MotionEventActions.HoverMove:
                    return adapter.OnHover(exit: false, e.GetX(), e.GetY());
                case MotionEventActions.HoverExit:
                    return adapter.OnHover(exit: true, e.GetX(), e.GetY());
                default:
                    break;
            }
        }
        return base.DispatchHoverEvent(e);
    }

    // ---- Keys ---------------------------------------------------------------------------------------------------

    public override bool OnKeyDown([GeneratedEnum] Keycode keyCode, KeyEvent? e) =>
        (e is not null && Forward(e, down: true)) || base.OnKeyDown(keyCode, e);

    public override bool OnKeyUp([GeneratedEnum] Keycode keyCode, KeyEvent? e) =>
        (e is not null && Forward(e, down: false)) || base.OnKeyUp(keyCode, e);

    /// <summary>Hands a key event to the platform; false for the keys Android keeps (back, volume, home).</summary>
    internal static bool Forward(KeyEvent e, bool down)
    {
        if (Platform is not { } platform)
        {
            return false;
        }
        int meta = (int)e.MetaState;
        return platform.OnKey(down, (int)e.KeyCode, (AndroidMetaState)meta, e.GetUnicodeChar((MetaKeyStates)meta), e.GetUnicodeChar(MetaKeyStates.None), e.RepeatCount);
    }

    // ---- Text input ---------------------------------------------------------------------------------------------

    public override bool OnCheckIsTextEditor() => Platform?.Ime.IsActive ?? false;

    public override IInputConnection? OnCreateInputConnection(EditorInfo? outAttrs)
    {
        if (outAttrs is null || Platform is not { } platform || !platform.Ime.IsActive)
        {
            return null;
        }
        EditorAttributes attributes = EditorAttributes.For(platform.TextInputConfiguration);
        outAttrs.InputType = (InputTypes)attributes.InputType;
        outAttrs.ImeOptions = (ImeFlags)attributes.ImeOptions;
        outAttrs.InitialSelStart = platform.Ime.SelectionStart;
        outAttrs.InitialSelEnd = platform.Ime.SelectionEnd;
        return new GpuiInputConnection(this, platform.Ime);
    }
}
