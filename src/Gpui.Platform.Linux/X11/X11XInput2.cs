using System.Runtime.Versioning;

namespace Gpui.Platform.Linux.X11;

/// <summary>
/// XInput 2.2+ pointer events: motion, buttons, enter/leave on master pointers, and smooth
/// scrolling from scroll valuators (touchpads, high-resolution wheels), like the Rust backend.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed unsafe class X11XInput2
{
    /// <summary>Lines per wheel notch, as in the Rust backend.</summary>
    internal const float ScrollLines = 3f;

    private readonly X11Platform _platform;
    private readonly Dictionary<int, PointerDevice> _devices = [];

    private X11XInput2(X11Platform platform, int opcode, bool supportsGestures)
    {
        _platform = platform;
        Opcode = opcode;
        SupportsGestures = supportsGestures;
        RefreshDevices();
    }

    /// <summary>The extension's major opcode, which generic event cookies carry.</summary>
    public int Opcode { get; }

    /// <summary>XI 2.4: the server reports touchpad gestures (pinch), as Rust selects them.</summary>
    public bool SupportsGestures { get; }

    /// <summary>The absolute scale of the pinch in progress (1 when none), to turn XI's absolute scale into deltas.</summary>
    private double _pinchScale = 1;

    /// <summary>The master pointer of the last button press (the device holding the implicit grab).</summary>
    internal int LastPressDevice { get; private set; } = 2;

    /// <summary>
    /// Releases the implicit XI2 grab of the last press. The core XUngrabPointer doesn't release XI2
    /// grabs (the server checks the grab type), and a window manager can't grab the pointer for an
    /// interactive move or resize while we hold one.
    /// </summary>
    public void UngrabPointer() => XInput2.XIUngrabDevice(_platform.Display, LastPressDevice, Xlib.CurrentTime);

    public static X11XInput2? TryCreate(X11Platform platform)
    {
        nint display = platform.Display;
        int opcode, eventBase, errorBase, major, minor;
        try
        {
            fixed (byte* name = "XInputExtension\0"u8)
            {
                // SAFETY: name is a NUL-terminated literal; out-parameters are stack locals.
                if (Xlib.XQueryExtension(display, name, &opcode, &eventBase, &errorBase) == 0)
                {
                    return null;
                }
            }
            // Announce 2.4 (gesture events); the server answers with what it supports.
            major = 2;
            minor = 4;
            // SAFETY: XIQueryVersion reads our requested version and writes the server's.
            if (XInput2.XIQueryVersion(display, &major, &minor) != 0 || major < 2 || (major == 2 && minor < 2))
            {
                return null;
            }
        }
        catch (DllNotFoundException)
        {
            return null;
        }
        var xi = new X11XInput2(platform, opcode, major > 2 || minor >= 4);
        // Device hierarchy changes (pointers plugged in or out) refresh the scroll valuators.
        byte* mask = stackalloc byte[4];
        new Span<byte>(mask, 4).Clear();
        SetBit(mask, XInput2.XI_HierarchyChanged);
        SetBit(mask, XInput2.XI_DeviceChanged);
        var eventMask = new XIEventMask { DeviceId = XInput2.XIAllDevices, MaskLength = 4, Mask = mask };
        // SAFETY: eventMask and its 4-byte mask live on the stack for the call, which copies them.
        XInput2.XISelectEvents(display, platform.Root, &eventMask, 1);
        return xi;
    }

    private static void SetBit(byte* mask, int bit) => mask[bit >> 3] |= (byte)(1 << (bit & 7));

    private static bool IsBitSet(byte* mask, int length, int bit) => (bit >> 3) < length && (mask[bit >> 3] & (1 << (bit & 7))) != 0;

    /// <summary>Selects pointer events on <paramref name="window"/> (replacing core pointer events there).</summary>
    public void SelectWindowEvents(nuint window)
    {
        byte* mask = stackalloc byte[4];
        new Span<byte>(mask, 4).Clear();
        SetBit(mask, XInput2.XI_ButtonPress);
        SetBit(mask, XInput2.XI_ButtonRelease);
        SetBit(mask, XInput2.XI_Motion);
        SetBit(mask, XInput2.XI_Enter);
        SetBit(mask, XInput2.XI_Leave);
        if (SupportsGestures)
        {
            SetBit(mask, XInput2.XI_GesturePinchBegin);
            SetBit(mask, XInput2.XI_GesturePinchUpdate);
            SetBit(mask, XInput2.XI_GesturePinchEnd);
        }
        var eventMask = new XIEventMask { DeviceId = XInput2.XIAllMasterDevices, MaskLength = 4, Mask = mask };
        // SAFETY: eventMask and its mask live on the stack for the call, which copies them.
        XInput2.XISelectEvents(_platform.Display, window, &eventMask, 1);
    }

    /// <summary>Whether this connection selected pinch gestures on <paramref name="window"/> (tests).</summary>
    internal bool SelectsPinchGestures(nuint window)
    {
        int count;
        // SAFETY: the result is count masks in one allocation, freed with XFree.
        XIEventMask* masks = XInput2.XIGetSelectedEvents(_platform.Display, window, &count);
        bool selected = false;
        for (int i = 0; i < count; i++)
        {
            selected |= IsBitSet(masks[i].Mask, masks[i].MaskLength, XInput2.XI_GesturePinchUpdate);
        }
        if (masks != null)
        {
            Xlib.XFree((nint)masks);
        }
        return selected;
    }

    /// <summary>
    /// A pinch step (Rust's <c>XinputGesturePinch*</c> handling): XI reports the absolute scale since
    /// the gesture began, GPUI wants the change since the last event.
    /// </summary>
    internal void HandlePinch(int evType, XIGesturePinchEvent* evt)
    {
        if (_platform.FindWindow(evt->EventWindow) is not { } window)
        {
            return;
        }
        TouchPhase phase;
        float delta = 0;
        switch (evType)
        {
            case XInput2.XI_GesturePinchBegin:
                _pinchScale = 1;
                phase = TouchPhase.Started;
                break;
            case XInput2.XI_GesturePinchUpdate:
                delta = (float)(evt->Scale - _pinchScale);
                _pinchScale = evt->Scale;
                phase = TouchPhase.Moved;
                break;
            default:
                _pinchScale = 1;
                phase = TouchPhase.Ended;
                break;
        }
        window.HandlePinch(evt->EventX, evt->EventY, delta, X11Keys.FromState((uint)evt->ModsEffective), phase);
    }

    public void HandleEvent(int evType, nint data)
    {
        switch (evType)
        {
            case XInput2.XI_GesturePinchBegin:
            case XInput2.XI_GesturePinchUpdate:
            case XInput2.XI_GesturePinchEnd:
                // SAFETY: the cookie's data is an XIGesturePinchEvent for these types, valid until freed after this call.
                HandlePinch(evType, (XIGesturePinchEvent*)data);
                return;
            case XInput2.XI_HierarchyChanged:
            case XInput2.XI_DeviceChanged:
                RefreshDevices();
                return;
            case XInput2.XI_ButtonPress:
            case XInput2.XI_ButtonRelease:
            case XInput2.XI_Motion:
            {
                var evt = (XIDeviceEvent*)data;
                // SAFETY: the cookie's data is an XIDeviceEvent for these event types and stays
                // valid until the event loop frees the cookie after this call.
                if (_platform.FindWindow(evt->EventWindow) is { } window)
                {
                    if (evType == XInput2.XI_Motion)
                    {
                        System.Numerics.Vector2? scroll = ScrollDelta(evt);
                        window.HandleXIMotion(evt, scroll);
                    }
                    else
                    {
                        if (evType == XInput2.XI_ButtonPress)
                        {
                            LastPressDevice = evt->DeviceId;
                        }
                        window.HandleXIButton(evt, evType == XInput2.XI_ButtonPress, HasSmoothScrolling(evt->SourceId));
                    }
                }
                return;
            }
            case XInput2.XI_Enter:
            case XInput2.XI_Leave:
            {
                var evt = (XIEnterEvent*)data;
                // SAFETY: as above, for XIEnterEvent.
                if (evt->Mode == Xlib.NotifyNormal && _platform.FindWindow(evt->EventWindow) is { } window)
                {
                    if (evType == XInput2.XI_Leave)
                    {
                        // Valuators are global: forget the last values so re-entering doesn't jump.
                        foreach (PointerDevice device in _devices.Values)
                        {
                            device.Reset();
                        }
                    }
                    window.HandleXICrossing(evt, evType == XInput2.XI_Enter);
                }
                return;
            }
            default:
                return;
        }
    }

    /// <summary>Forgets scroll positions, e.g. when focus leaves, so the next scroll doesn't jump.</summary>
    public void ResetScrollPositions()
    {
        foreach (PointerDevice device in _devices.Values)
        {
            device.Reset();
        }
    }

    private bool HasSmoothScrolling(int sourceId) => _devices.TryGetValue(sourceId, out PointerDevice? device) && device.HasScrollValuators;

    private System.Numerics.Vector2? ScrollDelta(XIDeviceEvent* evt)
    {
        if (!_devices.TryGetValue(evt->SourceId, out PointerDevice? device))
        {
            return null;
        }
        float? dx = device.Horizontal.Delta(evt);
        float? dy = device.Vertical.Delta(evt);
        return dx is null && dy is null ? null : new System.Numerics.Vector2(dx ?? 0, dy ?? 0);
    }

    private void RefreshDevices()
    {
        int count;
        // SAFETY: XIQueryDevice returns count device infos, freed with XIFreeDeviceInfo.
        XIDeviceInfo* devices = XInput2.XIQueryDevice(_platform.Display, XInput2.XIAllDevices, &count);
        if (devices == null)
        {
            return;
        }
        var old = new Dictionary<int, PointerDevice>(_devices);
        _devices.Clear();
        for (int i = 0; i < count; i++)
        {
            XIDeviceInfo* info = &devices[i];
            if (info->Use != XInput2.XISlavePointer)
            {
                continue;
            }
            var device = new PointerDevice();
            for (int c = info->ClassCount - 1; c >= 0; c--)
            {
                XIAnyClassInfo* any = info->Classes[c];
                if (any->Type != XInput2.XIScrollClass)
                {
                    continue;
                }
                var scroll = (XIScrollClassInfo*)any;
                ScrollAxis axis = scroll->ScrollType == XInput2.XIScrollTypeHorizontal ? device.Horizontal : device.Vertical;
                axis.Valuator = scroll->Number;
                axis.Multiplier = scroll->Increment != 0 ? ScrollLines / (float)scroll->Increment : 0;
            }
            if (device.HasScrollValuators)
            {
                if (old.TryGetValue(info->DeviceId, out PointerDevice? previous))
                {
                    device.Horizontal.LastValue = previous.Horizontal.LastValue;
                    device.Vertical.LastValue = previous.Vertical.LastValue;
                }
                _devices[info->DeviceId] = device;
            }
        }
        XInput2.XIFreeDeviceInfo(devices);
    }

    private sealed class PointerDevice
    {
        public ScrollAxis Horizontal { get; } = new();
        public ScrollAxis Vertical { get; } = new();

        public bool HasScrollValuators => Horizontal.Valuator >= 0 || Vertical.Valuator >= 0;

        public void Reset()
        {
            Horizontal.LastValue = null;
            Vertical.LastValue = null;
        }
    }

    private sealed class ScrollAxis
    {
        public int Valuator { get; set; } = -1;
        public float Multiplier { get; set; }
        public double? LastValue { get; set; }

        /// <summary>The scroll since the last event, in lines (positive = up/left), or null if the event has no value for this axis.</summary>
        public float? Delta(XIDeviceEvent* evt)
        {
            if (Valuator < 0 || !IsBitSet(evt->ValuatorsMask, evt->ValuatorsMaskLength, Valuator))
            {
                return null;
            }
            // Values are packed: the index is the number of set mask bits below this valuator.
            int index = 0;
            for (int bit = 0; bit < Valuator; bit++)
            {
                if (IsBitSet(evt->ValuatorsMask, evt->ValuatorsMaskLength, bit))
                {
                    index++;
                }
            }
            double value = evt->ValuatorValues[index];
            float? delta = AxisDelta(LastValue, value, Multiplier);
            LastValue = value;
            return delta;
        }
    }

    /// <summary>
    /// The scroll from valuator position <paramref name="last"/> to <paramref name="value"/>, in lines. XInput reports
    /// cumulative 32.32 fixed-point positions (libXi hands them over as doubles, which hold them exactly): subtract
    /// before narrowing, since a float can't tell small wheel movements apart once the position is large (Rust's
    /// <c>fp3232_bits</c> fix).
    /// </summary>
    internal static float? AxisDelta(double? last, double value, float multiplier) =>
        last is { } previous ? (float)(previous - value) * multiplier : null;
}
