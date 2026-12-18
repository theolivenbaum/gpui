using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gpui.Platform.Linux.X11;

/// <summary>RandR (libXrandr.so.2): monitors for <see cref="IPlatformDisplay"/>.</summary>
[SupportedOSPlatform("linux")]
internal static unsafe partial class XRandR
{
    private const string Lib = "libXrandr.so.2";

    [LibraryImport(Lib)] public static partial int XRRQueryExtension(nint display, int* eventBase, int* errorBase);
    [LibraryImport(Lib)] public static partial int XRRQueryVersion(nint display, int* major, int* minor);
    [LibraryImport(Lib)] public static partial XRRMonitorInfo* XRRGetMonitors(nint display, nuint window, int getActive, int* count);
    [LibraryImport(Lib)] public static partial void XRRFreeMonitors(XRRMonitorInfo* monitors);
    [LibraryImport(Lib)] public static partial void XRRSelectInput(nint display, nuint window, int mask);
    [LibraryImport(Lib)] public static partial int XRRUpdateConfiguration(XEvent* evt);

    public const int RRScreenChangeNotifyMask = 1 << 0;
    public const int RRCrtcChangeNotifyMask = 1 << 1;
    public const int RROutputChangeNotifyMask = 1 << 2;
    /// <summary>Event offsets from the extension's event base.</summary>
    public const int RRScreenChangeNotify = 0, RRNotify = 1;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct XRRMonitorInfo
{
    public nuint Name;
    public int Primary;
    public int Automatic;
    public int OutputCount;
    public int X;
    public int Y;
    public int Width;
    public int Height;
    public int WidthMM;
    public int HeightMM;
    public nuint* Outputs;
}

/// <summary>XInput 2 (libXi.so.6): pointer events with smooth scrolling valuators.</summary>
[SupportedOSPlatform("linux")]
internal static unsafe partial class XInput2
{
    private const string Lib = "libXi.so.6";

    [LibraryImport(Lib)] public static partial int XIQueryVersion(nint display, int* major, int* minor);
    [LibraryImport(Lib)] public static partial int XISelectEvents(nint display, nuint window, XIEventMask* masks, int count);
    [LibraryImport(Lib)] public static partial XIDeviceInfo* XIQueryDevice(nint display, int deviceId, int* count);
    [LibraryImport(Lib)] public static partial void XIFreeDeviceInfo(XIDeviceInfo* info);

    public const int XIAllDevices = 0, XIAllMasterDevices = 1;
    public const int XI_DeviceChanged = 1, XI_ButtonPress = 4, XI_ButtonRelease = 5, XI_Motion = 6, XI_Enter = 7, XI_Leave = 8,
        XI_HierarchyChanged = 11;
    public const int XIMasterPointer = 1, XISlavePointer = 3;
    public const int XIScrollClass = 3;
    public const int XIScrollTypeVertical = 1, XIScrollTypeHorizontal = 2;
    public const int XIPointerEmulated = 1 << 16;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct XIEventMask
{
    public int DeviceId;
    public int MaskLength;
    public byte* Mask;
}

/// <summary>XIDeviceEvent (XI_ButtonPress, XI_ButtonRelease, XI_Motion), LP64 layout.</summary>
[StructLayout(LayoutKind.Explicit, Size = 200)]
internal unsafe struct XIDeviceEvent
{
    [FieldOffset(36)] public int EvType;
    [FieldOffset(40)] public nuint Time;
    [FieldOffset(48)] public int DeviceId;
    [FieldOffset(52)] public int SourceId;
    [FieldOffset(56)] public int Detail;
    [FieldOffset(72)] public nuint EventWindow;
    [FieldOffset(104)] public double EventX;
    [FieldOffset(112)] public double EventY;
    [FieldOffset(120)] public int Flags;
    [FieldOffset(128)] public int ButtonsMaskLength;
    [FieldOffset(136)] public byte* ButtonsMask;
    [FieldOffset(144)] public int ValuatorsMaskLength;
    [FieldOffset(152)] public byte* ValuatorsMask;
    [FieldOffset(160)] public double* ValuatorValues;
    [FieldOffset(168)] public int ModsBase;
    [FieldOffset(172)] public int ModsLatched;
    [FieldOffset(176)] public int ModsLocked;
    [FieldOffset(180)] public int ModsEffective;
}

/// <summary>XIEnterEvent (XI_Enter, XI_Leave), LP64 layout.</summary>
[StructLayout(LayoutKind.Explicit, Size = 184)]
internal unsafe struct XIEnterEvent
{
    [FieldOffset(36)] public int EvType;
    [FieldOffset(56)] public int Detail;
    [FieldOffset(72)] public nuint EventWindow;
    [FieldOffset(104)] public double EventX;
    [FieldOffset(112)] public double EventY;
    [FieldOffset(120)] public int Mode;
    [FieldOffset(136)] public int ButtonsMaskLength;
    [FieldOffset(144)] public byte* ButtonsMask;
    [FieldOffset(152)] public int ModsBase;
    [FieldOffset(156)] public int ModsLatched;
    [FieldOffset(160)] public int ModsLocked;
    [FieldOffset(164)] public int ModsEffective;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct XIDeviceInfo
{
    public int DeviceId;
    public byte* Name;
    public int Use;
    public int Attachment;
    public int Enabled;
    public int ClassCount;
    public XIAnyClassInfo** Classes;
}

[StructLayout(LayoutKind.Sequential)]
internal struct XIAnyClassInfo
{
    public int Type;
    public int SourceId;
}

[StructLayout(LayoutKind.Sequential)]
internal struct XIScrollClassInfo
{
    public int Type;
    public int SourceId;
    public int Number;
    public int ScrollType;
    public double Increment;
    public int Flags;
}

/// <summary>MIT-SHM (libXext.so.6): shared-memory presents.</summary>
[SupportedOSPlatform("linux")]
internal static unsafe partial class XShm
{
    private const string Lib = "libXext.so.6";

    [LibraryImport(Lib)] public static partial int XShmQueryExtension(nint display);
    [LibraryImport(Lib)] public static partial int XShmGetEventBase(nint display);
    [LibraryImport(Lib)] public static partial XImage* XShmCreateImage(nint display, nint visual, uint depth, int format, byte* data, XShmSegmentInfo* info, uint width, uint height);
    [LibraryImport(Lib)] public static partial int XShmAttach(nint display, XShmSegmentInfo* info);
    [LibraryImport(Lib)] public static partial int XShmDetach(nint display, XShmSegmentInfo* info);
    [LibraryImport(Lib)] public static partial int XShmPutImage(nint display, nuint drawable, nint gc, XImage* image, int srcX, int srcY, int destX, int destY, uint width, uint height, int sendEvent);

    /// <summary>ShmCompletion's offset from the extension's event base.</summary>
    public const int ShmCompletion = 0;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct XShmSegmentInfo
{
    public nuint ShmSeg;
    public int ShmId;
    public byte* ShmAddr;
    public int ReadOnly;
}

/// <summary>libXcursor.so.1: themed cursors by name (falls back to the core cursor font).</summary>
[SupportedOSPlatform("linux")]
internal static unsafe partial class XCursor
{
    private const string Lib = "libXcursor.so.1";

    [LibraryImport(Lib)] public static partial nuint XcursorLibraryLoadCursor(nint display, byte* name);
}
