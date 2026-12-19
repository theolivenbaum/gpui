using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gpui.Platform.Linux.X11;

/// <summary>
/// Xlib declarations (libX11.so.6). Only the subset the backend uses. Struct layouts are the LP64
/// ones (x86-64 and AArch64 Linux), which are the only targets this backend supports.
/// </summary>
[SupportedOSPlatform("linux")]
[SupportedOSPlatform("freebsd")]
internal static unsafe partial class Xlib
{
    private const string Lib = "libX11.so.6";

    [LibraryImport(Lib)] public static partial int XInitThreads();
    [LibraryImport(Lib)] public static partial nint XOpenDisplay(byte* name);
    [LibraryImport(Lib)] public static partial int XCloseDisplay(nint display);
    [LibraryImport(Lib)] public static partial int XDefaultScreen(nint display);
    [LibraryImport(Lib)] public static partial nuint XRootWindow(nint display, int screen);
    [LibraryImport(Lib)] public static partial nint XDefaultVisual(nint display, int screen);
    [LibraryImport(Lib)] public static partial int XDefaultDepth(nint display, int screen);
    [LibraryImport(Lib)] public static partial int XDisplayWidth(nint display, int screen);
    [LibraryImport(Lib)] public static partial int XDisplayHeight(nint display, int screen);
    [LibraryImport(Lib)] public static partial int XDisplayWidthMM(nint display, int screen);
    [LibraryImport(Lib)] public static partial int XDisplayHeightMM(nint display, int screen);
    [LibraryImport(Lib)] public static partial nuint XBlackPixel(nint display, int screen);
    [LibraryImport(Lib)] public static partial nuint XWhitePixel(nint display, int screen);
    [LibraryImport(Lib)] public static partial int XConnectionNumber(nint display);
    [LibraryImport(Lib)] public static partial nuint XCreateWindow(nint display, nuint parent, int x, int y, uint width, uint height, uint borderWidth, int depth, uint windowClass, nint visual, nuint valueMask, XSetWindowAttributes* attributes);
    [LibraryImport(Lib)] public static partial nuint XCreateSimpleWindow(nint display, nuint parent, int x, int y, uint width, uint height, uint borderWidth, nuint border, nuint background);
    [LibraryImport(Lib)] public static partial int XDestroyWindow(nint display, nuint window);
    [LibraryImport(Lib)] public static partial int XMatchVisualInfo(nint display, int screen, int depth, int visualClass, XVisualInfo* info);
    [LibraryImport(Lib)] public static partial nuint XCreateColormap(nint display, nuint window, nint visual, int alloc);
    [LibraryImport(Lib)] public static partial int XFreeColormap(nint display, nuint colormap);
    [LibraryImport(Lib)] public static partial int XSelectInput(nint display, nuint window, nint eventMask);
    [LibraryImport(Lib)] public static partial int XMapWindow(nint display, nuint window);
    [LibraryImport(Lib)] public static partial int XUnmapWindow(nint display, nuint window);
    [LibraryImport(Lib)] public static partial int XIconifyWindow(nint display, nuint window, int screen);
    [LibraryImport(Lib)] public static partial int XRaiseWindow(nint display, nuint window);
    [LibraryImport(Lib)] public static partial int XSetInputFocus(nint display, nuint window, int revertTo, nuint time);
    [LibraryImport(Lib)] public static partial int XResizeWindow(nint display, nuint window, uint width, uint height);
    [LibraryImport(Lib)] public static partial int XMoveResizeWindow(nint display, nuint window, int x, int y, uint width, uint height);
    [LibraryImport(Lib)] public static partial int XStoreName(nint display, nuint window, byte* name);
    [LibraryImport(Lib)] public static partial nuint XInternAtom(nint display, byte* name, int onlyIfExists);
    [LibraryImport(Lib)] public static partial int XInternAtoms(nint display, byte** names, int count, int onlyIfExists, nuint* atoms);
    [LibraryImport(Lib)] public static partial nint XGetAtomName(nint display, nuint atom);
    [LibraryImport(Lib)] public static partial int XSetWMProtocols(nint display, nuint window, nuint* protocols, int count);
    [LibraryImport(Lib)] public static partial void XSetWMNormalHints(nint display, nuint window, XSizeHints* hints);
    [LibraryImport(Lib)] public static partial int XSetTransientForHint(nint display, nuint window, nuint parent);
    [LibraryImport(Lib)] public static partial int XChangeProperty(nint display, nuint window, nuint property, nuint type, int format, int mode, byte* data, int elements);
    [LibraryImport(Lib)] public static partial int XDeleteProperty(nint display, nuint window, nuint property);
    [LibraryImport(Lib)] public static partial int XGetWindowProperty(nint display, nuint window, nuint property, nint offset, nint length, int delete, nuint reqType,
        nuint* actualType, int* actualFormat, nuint* itemCount, nuint* bytesAfter, byte** data);
    [LibraryImport(Lib)] public static partial int XSetSelectionOwner(nint display, nuint selection, nuint owner, nuint time);
    [LibraryImport(Lib)] public static partial nuint XGetSelectionOwner(nint display, nuint selection);
    [LibraryImport(Lib)] public static partial int XConvertSelection(nint display, nuint selection, nuint target, nuint property, nuint requestor, nuint time);
    [LibraryImport(Lib)] public static partial int XSendEvent(nint display, nuint window, int propagate, nint eventMask, XEvent* evt);
    [LibraryImport(Lib)] public static partial int XTranslateCoordinates(nint display, nuint src, nuint dst, int srcX, int srcY, int* dstX, int* dstY, nuint* child);
    [LibraryImport(Lib)] public static partial int XPending(nint display);
    [LibraryImport(Lib)] public static partial int XEventsQueued(nint display, int mode);
    [LibraryImport(Lib)] public static partial int XNextEvent(nint display, XEvent* evt);
    [LibraryImport(Lib)] public static partial int XPeekEvent(nint display, XEvent* evt);
    [LibraryImport(Lib)] public static partial int XFilterEvent(XEvent* evt, nuint window);
    [LibraryImport(Lib)] public static partial int XGetEventData(nint display, XEvent* cookie);
    [LibraryImport(Lib)] public static partial void XFreeEventData(nint display, XEvent* cookie);
    [LibraryImport(Lib)] public static partial int XFlush(nint display);
    [LibraryImport(Lib)] public static partial int XSync(nint display, int discard);
    [LibraryImport(Lib)] public static partial nint XMaxRequestSize(nint display);
    [LibraryImport(Lib)] public static partial nint XExtendedMaxRequestSize(nint display);
    [LibraryImport(Lib)] public static partial int XQueryExtension(nint display, byte* name, int* majorOpcode, int* firstEvent, int* firstError);
    [LibraryImport(Lib)] public static partial nint XCreateGC(nint display, nuint drawable, nuint valueMask, nint values);
    [LibraryImport(Lib)] public static partial int XFreeGC(nint display, nint gc);
    [LibraryImport(Lib)] public static partial XImage* XCreateImage(nint display, nint visual, uint depth, int format, int offset, byte* data, uint width, uint height, int bitmapPad, int bytesPerLine);
    [LibraryImport(Lib)] public static partial int XPutImage(nint display, nuint drawable, nint gc, XImage* image, int srcX, int srcY, int destX, int destY, uint width, uint height);
    [LibraryImport(Lib)] public static partial int XDestroyImage(XImage* image);
    [LibraryImport(Lib)] public static partial nuint XCreatePixmap(nint display, nuint drawable, uint width, uint height, uint depth);
    [LibraryImport(Lib)] public static partial int XFreePixmap(nint display, nuint pixmap);
    [LibraryImport(Lib)] public static partial nuint XCreatePixmapCursor(nint display, nuint source, nuint mask, XColor* foreground, XColor* background, uint x, uint y);
    [LibraryImport(Lib)] public static partial int XFreeCursor(nint display, nuint cursor);
    [LibraryImport(Lib)] public static partial int XLookupString(XEvent* evt, byte* buffer, int bytes, nuint* keysym, nint compose);
    [LibraryImport(Lib)] public static partial nuint XLookupKeysym(XEvent* evt, int index);
    [LibraryImport(Lib)] public static partial nint XKeysymToString(nuint keysym);
    [LibraryImport(Lib)] public static partial nuint XCreateFontCursor(nint display, uint shape);
    [LibraryImport(Lib)] public static partial int XDefineCursor(nint display, nuint window, nuint cursor);
    [LibraryImport(Lib)] public static partial nint XResourceManagerString(nint display);
    [LibraryImport(Lib)] public static partial int XQueryPointer(nint display, nuint window, nuint* root, nuint* child, int* rootX, int* rootY, int* winX, int* winY, uint* mask);
    [LibraryImport(Lib)] public static partial int XFree(nint data);
    [LibraryImport(Lib)] public static partial nint XSetErrorHandler(delegate* unmanaged[Cdecl]<nint, XErrorEvent*, int> handler);
    [LibraryImport(Lib)] public static partial int XkbSetDetectableAutoRepeat(nint display, int detectable, int* supported);
    [LibraryImport(Lib)] public static partial int XUngrabPointer(nint display, nuint time);
    [LibraryImport(Lib)] public static partial XWMHints* XGetWMHints(nint display, nuint window);
    [LibraryImport(Lib)] public static partial int XSetWMHints(nint display, nuint window, XWMHints* hints);
    [LibraryImport(Lib)] public static partial int XBell(nint display, int percent);
    [LibraryImport(Lib)] public static partial int XkbGetState(nint display, uint deviceSpec, XkbStateRec* state);
    [LibraryImport(Lib)] public static partial nint XkbAllocKeyboard();
    [LibraryImport(Lib)] public static partial int XkbGetNames(nint display, uint which, nint xkb);
    [LibraryImport(Lib)] public static partial void XkbFreeKeyboard(nint xkb, uint which, int freeAll);
    [LibraryImport(Lib)] public static partial int XRefreshKeyboardMapping(XEvent* evt);
    [LibraryImport(Lib)] public static partial int XkbQueryExtension(nint display, int* opcode, int* eventBase, int* errorBase, int* major, int* minor);
    [LibraryImport(Lib)] public static partial int XkbRefreshKeyboardMapping(XEvent* mapNotify);
    [LibraryImport(Lib)] public static partial int XkbSelectEvents(nint display, uint deviceSpec, nuint affect, nuint values);

    // ---- Input methods (XIM). Several of these are variadic in C; on the SysV x86-64 and
    // AAPCS64 Linux ABIs, integer/pointer varargs are passed exactly like fixed arguments, so
    // fixed-arity overloads are a valid way to call them. ----
    [LibraryImport(Lib)] public static partial int XSupportsLocale();
    [LibraryImport(Lib)] public static partial nint XSetLocaleModifiers(byte* modifiers);
    [LibraryImport(Lib)] public static partial nint XOpenIM(nint display, nint db, nint resName, nint resClass);
    [LibraryImport(Lib)] public static partial int XCloseIM(nint im);
    [LibraryImport(Lib, EntryPoint = "XGetIMValues")] public static partial nint XGetIMValues1(nint im, byte* name, void* value, nint terminator);
    [LibraryImport(Lib, EntryPoint = "XCreateIC")] public static partial nint XCreateIC3(nint im, byte* n1, nint v1, byte* n2, nint v2, byte* n3, nint v3, nint terminator);
    [LibraryImport(Lib, EntryPoint = "XCreateIC")] public static partial nint XCreateIC4(nint im, byte* n1, nint v1, byte* n2, nint v2, byte* n3, nint v3, byte* n4, nint v4, nint terminator);
    [LibraryImport(Lib, EntryPoint = "XSetIMValues")] public static partial nint XSetIMValues1(nint im, byte* name, nint value, nint terminator);
    [LibraryImport(Lib, EntryPoint = "XSetICValues")] public static partial nint XSetICValues1(nint ic, byte* name, nint value, nint terminator);
    [LibraryImport(Lib, EntryPoint = "XVaCreateNestedList")] public static partial nint XVaCreateNestedList1(int unused, byte* n1, nint v1, nint terminator);
    [LibraryImport(Lib, EntryPoint = "XGetICValues")] public static partial nint XGetICValues1(nint ic, byte* name, void* value, nint terminator);
    [LibraryImport(Lib, EntryPoint = "XVaCreateNestedList")] public static partial nint XVaCreateNestedList4(int unused, byte* n1, nint v1, byte* n2, nint v2, byte* n3, nint v3, byte* n4, nint v4, nint terminator);
    [LibraryImport(Lib)] public static partial void XDestroyIC(nint ic);
    [LibraryImport(Lib)] public static partial void XSetICFocus(nint ic);
    [LibraryImport(Lib)] public static partial void XUnsetICFocus(nint ic);
    [LibraryImport(Lib)] public static partial nint Xutf8ResetIC(nint ic);
    [LibraryImport(Lib)] public static partial int Xutf8LookupString(nint ic, XEvent* evt, byte* buffer, int bytes, nuint* keysym, int* status);

    public const int ZPixmap = 2;
    public const int PropModeReplace = 0;
    public const int InputOutput = 1;
    public const int TrueColor = 4;
    public const int AllocNone = 0;
    public const int QueuedAfterReading = 1;
    public const int RevertToParent = 2;
    public const nuint None = 0;
    public const nuint CurrentTime = 0;
    public const nuint AnyPropertyType = 0;
    public const nuint XA_ATOM = 4, XA_CARDINAL = 6, XA_STRING = 31, XA_WINDOW = 33, XA_WM_NAME = 39, XA_WM_CLASS = 67;

    // Event types
    public const int KeyPress = 2, KeyRelease = 3, ButtonPress = 4, ButtonRelease = 5, MotionNotify = 6,
        EnterNotify = 7, LeaveNotify = 8, FocusIn = 9, FocusOut = 10, Expose = 12, VisibilityNotify = 15, DestroyNotify = 17,
        UnmapNotify = 18, MapNotify = 19, MapRequest = 20, ReparentNotify = 21, ConfigureNotify = 22, ConfigureRequest = 23,
        PropertyNotify = 28, SelectionClear = 29, SelectionRequest = 30, SelectionNotify = 31, ClientMessage = 33,
        MappingNotify = 34, GenericEvent = 35;

    // Event masks
    public const nint KeyPressMask = 1 << 0, KeyReleaseMask = 1 << 1, ButtonPressMask = 1 << 2, ButtonReleaseMask = 1 << 3,
        EnterWindowMask = 1 << 4, LeaveWindowMask = 1 << 5, PointerMotionMask = 1 << 6, ExposureMask = 1 << 15,
        VisibilityChangeMask = 1 << 16, StructureNotifyMask = 1 << 17, SubstructureNotifyMask = 1 << 19,
        SubstructureRedirectMask = 1 << 20, FocusChangeMask = 1 << 21, PropertyChangeMask = 1 << 22;

    // XCreateWindow value mask bits
    public const nuint CWBackPixmap = 1 << 0, CWBackPixel = 1 << 1, CWBorderPixel = 1 << 3, CWBitGravity = 1 << 4,
        CWOverrideRedirect = 1 << 9, CWEventMask = 1 << 11, CWColormap = 1 << 13, CWCursor = 1 << 14;

    // Modifier state bits
    public const uint ShiftMask = 1, LockMask = 2, ControlMask = 4, Mod1Mask = 8, Mod2Mask = 16, Mod4Mask = 64,
        Button1Mask = 256, Button2Mask = 512, Button3Mask = 1024;

    // PropertyNotify states, focus modes, crossing modes
    public const int PropertyNewValue = 0, PropertyDelete = 1;
    public const int NotifyNormal = 0, NotifyGrab = 1, NotifyUngrab = 2, NotifyPointer = 5;

    // XIM input styles and lookup statuses
    public const nint XIMPreeditCallbacks = 0x0002, XIMPreeditPosition = 0x0004, XIMPreeditNothing = 0x0008, XIMPreeditNone = 0x0010,
        XIMStatusNothing = 0x0400, XIMStatusNone = 0x0800;
    public const int XBufferOverflow = -1, XLookupNone = 1, XLookupChars = 2, XLookupKeySym = 3, XLookupBoth = 4;

    // WM_NORMAL_HINTS flags
    public const nint PPosition = 1 << 2, PSize = 1 << 3, PMinSize = 1 << 4, PMaxSize = 1 << 5;
}

/// <summary>The 192-byte XEvent union, with typed views of the members the backend reads (LP64 layout).</summary>
[StructLayout(LayoutKind.Explicit, Size = 192)]
internal struct XEvent
{
    [FieldOffset(0)] public int Type;
    [FieldOffset(8)] public nuint Serial;
    [FieldOffset(16)] public int SendEvent;
    [FieldOffset(24)] public nint Display;
    /// <summary>xany.window; also xconfigure.event, xselectionrequest.owner and xselection.requestor.</summary>
    [FieldOffset(32)] public nuint Window;

    // XKeyEvent / XButtonEvent / XMotionEvent / XCrossingEvent share these offsets.
    [FieldOffset(56)] public nuint Time;
    [FieldOffset(64)] public int X;
    [FieldOffset(68)] public int Y;
    [FieldOffset(72)] public int XRoot;
    [FieldOffset(76)] public int YRoot;
    [FieldOffset(80)] public uint State;
    /// <summary>keycode (key events) or button (button events).</summary>
    [FieldOffset(84)] public uint Detail;

    // XCrossingEvent: mode and detail come before state.
    [FieldOffset(80)] public int CrossingMode;
    [FieldOffset(96)] public uint CrossingState;

    // XExposeEvent: count of further Expose events in this batch.
    [FieldOffset(56)] public int ExposeCount;

    // XVisibilityEvent: state (VisibilityUnobscured, PartiallyObscured, FullyObscured).
    [FieldOffset(40)] public int VisibilityState;

    // XFocusChangeEvent
    [FieldOffset(40)] public int FocusMode;
    [FieldOffset(44)] public int FocusDetail;

    // XConfigureEvent: event at 32, window at 40.
    [FieldOffset(40)] public nuint ConfigureWindow;
    [FieldOffset(48)] public int ConfigureX;
    [FieldOffset(52)] public int ConfigureY;
    [FieldOffset(56)] public int ConfigureWidth;
    [FieldOffset(60)] public int ConfigureHeight;

    // XPropertyEvent
    [FieldOffset(40)] public nuint PropertyAtom;
    [FieldOffset(48)] public nuint PropertyTime;
    [FieldOffset(56)] public int PropertyState;

    // XSelectionClearEvent (window at 32)
    [FieldOffset(40)] public nuint ClearSelection;

    // XSelectionRequestEvent (owner at 32)
    [FieldOffset(40)] public nuint RequestRequestor;
    [FieldOffset(48)] public nuint RequestSelection;
    [FieldOffset(56)] public nuint RequestTarget;
    [FieldOffset(64)] public nuint RequestProperty;
    [FieldOffset(72)] public nuint RequestTime;

    // XSelectionEvent (requestor at 32)
    [FieldOffset(40)] public nuint NotifySelection;
    [FieldOffset(48)] public nuint NotifyTarget;
    [FieldOffset(56)] public nuint NotifyProperty;
    [FieldOffset(64)] public nuint NotifyTime;

    // XClientMessageEvent
    [FieldOffset(40)] public nuint MessageType;
    [FieldOffset(48)] public int Format;
    [FieldOffset(56)] public nint Data0;
    [FieldOffset(64)] public nint Data1;
    [FieldOffset(72)] public nint Data2;
    [FieldOffset(80)] public nint Data3;
    [FieldOffset(88)] public nint Data4;

    // XkbAnyEvent (time at 32): xkb_type, device; XkbStateNotifyEvent: changed.
    [FieldOffset(40)] public int XkbType;
    [FieldOffset(48)] public uint XkbChanged;

    // XkbStateNotifyEvent: the effective modifier mask (`mods`).
    [FieldOffset(68)] public uint XkbMods;

    // XGenericEventCookie
    [FieldOffset(32)] public int CookieExtension;
    [FieldOffset(36)] public int CookieEvType;
    [FieldOffset(40)] public uint Cookie;
    [FieldOffset(48)] public nint CookieData;
}

[StructLayout(LayoutKind.Sequential)]
internal struct XSetWindowAttributes
{
    public nuint BackgroundPixmap;
    public nuint BackgroundPixel;
    public nuint BorderPixmap;
    public nuint BorderPixel;
    public int BitGravity;
    public int WinGravity;
    public int BackingStore;
    public nuint BackingPlanes;
    public nuint BackingPixel;
    public int SaveUnder;
    public nint EventMask;
    public nint DoNotPropagateMask;
    public int OverrideRedirect;
    public nuint Colormap;
    public nuint Cursor;
}

[StructLayout(LayoutKind.Sequential)]
internal struct XVisualInfo
{
    public nint Visual;
    public nuint VisualId;
    public int Screen;
    public int Depth;
    public int Class;
    public nuint RedMask;
    public nuint GreenMask;
    public nuint BlueMask;
    public int ColormapSize;
    public int BitsPerRgb;
}

[StructLayout(LayoutKind.Sequential)]
internal struct XSizeHints
{
    public nint Flags;
    public int X, Y, Width, Height;
    public int MinWidth, MinHeight, MaxWidth, MaxHeight;
    public int WidthInc, HeightInc;
    public int MinAspectX, MinAspectY, MaxAspectX, MaxAspectY;
    public int BaseWidth, BaseHeight;
    public int WinGravity;
}

[StructLayout(LayoutKind.Sequential)]
internal struct XColor
{
    public nuint Pixel;
    public ushort Red, Green, Blue;
    public byte Flags, Pad;
}

[StructLayout(LayoutKind.Sequential)]
internal struct XErrorEvent
{
    public int Type;
    public nint Display;
    public nuint ResourceId;
    public nuint Serial;
    public byte ErrorCode;
    public byte RequestCode;
    public byte MinorCode;
}

/// <summary>The leading fields of Xlib's XImage; only <see cref="Data"/> is written.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct XImage
{
    public int Width;
    public int Height;
    public int XOffset;
    public int Format;
    public byte* Data;
}

/// <summary>XIMCallback: client data and a C function pointer.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct XIMCallback
{
    public nint ClientData;
    public void* Callback;
}

/// <summary>XIMPreeditDrawCallbackStruct.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct XIMPreeditDrawCallbackStruct
{
    public int Caret;
    public int ChangeFirst;
    public int ChangeLength;
    public XIMText* Text;
}

/// <summary>XIMText.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct XIMText
{
    public ushort Length;
    public nint Feedback;
    public int EncodingIsWChar;
    public byte* MultiByte;
}

/// <summary>XIMStyles.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct XIMStyles
{
    public ushort Count;
    public nint* Styles;
}

/// <summary>libc functions: eventfd wakeups, poll, SysV shared memory and the C locale.</summary>
[SupportedOSPlatform("linux")]
internal static unsafe partial class LibC
{
    private const string Lib = "libc";

    [LibraryImport(Lib, SetLastError = true)] public static partial int eventfd(uint initval, int flags);
    [LibraryImport(Lib, SetLastError = true)] public static partial nint write(int fd, void* buf, nint count);
    [LibraryImport(Lib, SetLastError = true)] public static partial nint read(int fd, void* buf, nint count);
    [LibraryImport(Lib, SetLastError = true)] public static partial int poll(PollFd* fds, nuint nfds, int timeout);
    [LibraryImport(Lib)] public static partial int close(int fd);
    [LibraryImport(Lib, SetLastError = true)] public static partial int shmget(int key, nuint size, int flags);
    [LibraryImport(Lib, SetLastError = true)] public static partial void* shmat(int id, void* address, int flags);
    [LibraryImport(Lib, SetLastError = true)] public static partial int shmdt(void* address);
    [LibraryImport(Lib, SetLastError = true)] public static partial int shmctl(int id, int command, void* buffer);
    [LibraryImport(Lib)] public static partial byte* setlocale(int category, byte* locale);

    public const int EFD_NONBLOCK = 0x800;
    public const int EFD_CLOEXEC = 0x80000;
    public const short POLLIN = 1;
    public const int IPC_PRIVATE = 0;
    public const int IPC_CREAT = 0x200;
    public const int IPC_RMID = 0;
    public const int LC_CTYPE = 0;

    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }
}

/// <summary>XWMHints (ICCCM WM_HINTS), LP64 layout.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct XWMHints
{
    public nint Flags;
    public int Input;
    public int InitialState;
    public nuint IconPixmap;
    public nuint IconWindow;
    public int IconX;
    public int IconY;
    public nuint IconMask;
    public nuint WindowGroup;

    public const nint InputHint = 1 << 0;
    public const nint XUrgencyHint = 1 << 8;
}

/// <summary>XkbStateRec: the first byte is the effective group (layout index).</summary>
[StructLayout(LayoutKind.Sequential, Size = 18)]
internal struct XkbStateRec
{
    public byte Group;
    public byte LockedGroup;
    public ushort BaseGroup;
    public ushort LatchedGroup;
    public byte Mods;
    public byte BaseMods;
    public byte LatchedMods;
    public byte LockedMods;
    public byte CompatState;
    public byte GrabMods;
    public byte CompatGrabMods;
    public byte LookupMods;
    public byte CompatLookupMods;
    private readonly byte _pad;
    public ushort PtrButtons;
}
