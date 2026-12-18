using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gpui.Platform.Linux.X11;

/// <summary>Xlib declarations (libX11.so.6). Only the subset the backend uses.</summary>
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
    [LibraryImport(Lib)] public static partial nuint XBlackPixel(nint display, int screen);
    [LibraryImport(Lib)] public static partial nuint XWhitePixel(nint display, int screen);
    [LibraryImport(Lib)] public static partial int XConnectionNumber(nint display);
    [LibraryImport(Lib)] public static partial nuint XCreateSimpleWindow(nint display, nuint parent, int x, int y, uint width, uint height, uint borderWidth, nuint border, nuint background);
    [LibraryImport(Lib)] public static partial int XDestroyWindow(nint display, nuint window);
    [LibraryImport(Lib)] public static partial int XSelectInput(nint display, nuint window, nint eventMask);
    [LibraryImport(Lib)] public static partial int XMapWindow(nint display, nuint window);
    [LibraryImport(Lib)] public static partial int XIconifyWindow(nint display, nuint window, int screen);
    [LibraryImport(Lib)] public static partial int XRaiseWindow(nint display, nuint window);
    [LibraryImport(Lib)] public static partial int XSetInputFocus(nint display, nuint window, int revertTo, nuint time);
    [LibraryImport(Lib)] public static partial int XResizeWindow(nint display, nuint window, uint width, uint height);
    [LibraryImport(Lib)] public static partial int XStoreName(nint display, nuint window, byte* name);
    [LibraryImport(Lib)] public static partial nuint XInternAtom(nint display, byte* name, int onlyIfExists);
    [LibraryImport(Lib)] public static partial int XSetWMProtocols(nint display, nuint window, nuint* protocols, int count);
    [LibraryImport(Lib)] public static partial int XChangeProperty(nint display, nuint window, nuint property, nuint type, int format, int mode, byte* data, int elements);
    [LibraryImport(Lib)] public static partial int XPending(nint display);
    [LibraryImport(Lib)] public static partial int XNextEvent(nint display, XEvent* evt);
    [LibraryImport(Lib)] public static partial int XFlush(nint display);
    [LibraryImport(Lib)] public static partial int XSync(nint display, int discard);
    [LibraryImport(Lib)] public static partial nint XCreateGC(nint display, nuint drawable, nuint valueMask, nint values);
    [LibraryImport(Lib)] public static partial int XFreeGC(nint display, nint gc);
    [LibraryImport(Lib)] public static partial XImage* XCreateImage(nint display, nint visual, uint depth, int format, int offset, byte* data, uint width, uint height, int bitmapPad, int bytesPerLine);
    [LibraryImport(Lib)] public static partial int XPutImage(nint display, nuint drawable, nint gc, XImage* image, int srcX, int srcY, int destX, int destY, uint width, uint height);
    [LibraryImport(Lib)] public static partial int XDestroyImage(XImage* image);
    [LibraryImport(Lib)] public static partial int XLookupString(XEvent* evt, byte* buffer, int bytes, nuint* keysym, nint compose);
    [LibraryImport(Lib)] public static partial nuint XLookupKeysym(XEvent* evt, int index);
    [LibraryImport(Lib)] public static partial nuint XCreateFontCursor(nint display, uint shape);
    [LibraryImport(Lib)] public static partial int XDefineCursor(nint display, nuint window, nuint cursor);
    [LibraryImport(Lib)] public static partial nint XResourceManagerString(nint display);
    [LibraryImport(Lib)] public static partial int XQueryPointer(nint display, nuint window, nuint* root, nuint* child, int* rootX, int* rootY, int* winX, int* winY, uint* mask);
    [LibraryImport(Lib)] public static partial int XFree(nint data);

    public const int ZPixmap = 2;
    public const int PropModeReplace = 0;

    // Event types
    public const int KeyPress = 2, KeyRelease = 3, ButtonPress = 4, ButtonRelease = 5, MotionNotify = 6,
        EnterNotify = 7, LeaveNotify = 8, FocusIn = 9, FocusOut = 10, Expose = 12, DestroyNotify = 17,
        UnmapNotify = 18, MapNotify = 19, ConfigureNotify = 22, ClientMessage = 33;

    // Event masks
    public const nint KeyPressMask = 1 << 0, KeyReleaseMask = 1 << 1, ButtonPressMask = 1 << 2, ButtonReleaseMask = 1 << 3,
        EnterWindowMask = 1 << 4, LeaveWindowMask = 1 << 5, PointerMotionMask = 1 << 6, ExposureMask = 1 << 15,
        StructureNotifyMask = 1 << 17, FocusChangeMask = 1 << 21;

    // Modifier state bits
    public const uint ShiftMask = 1, LockMask = 2, ControlMask = 4, Mod1Mask = 8, Mod4Mask = 64,
        Button1Mask = 256, Button2Mask = 512, Button3Mask = 1024;
}

/// <summary>The 192-byte XEvent union, with typed views of the members the backend reads (LP64 layout).</summary>
[StructLayout(LayoutKind.Explicit, Size = 192)]
internal struct XEvent
{
    [FieldOffset(0)] public int Type;
    [FieldOffset(32)] public nuint Window;

    // XKeyEvent / XButtonEvent / XMotionEvent / XCrossingEvent share these offsets.
    [FieldOffset(56)] public nuint Time;
    [FieldOffset(64)] public int X;
    [FieldOffset(68)] public int Y;
    [FieldOffset(80)] public uint State;
    /// <summary>keycode (key events) or button (button events).</summary>
    [FieldOffset(84)] public uint Detail;

    // XCrossingEvent: state is at 96 (mode and detail come first).
    [FieldOffset(96)] public uint CrossingState;

    // XConfigureEvent: event at 32, window at 40.
    [FieldOffset(40)] public nuint ConfigureWindow;
    [FieldOffset(48)] public int ConfigureX;
    [FieldOffset(52)] public int ConfigureY;
    [FieldOffset(56)] public int ConfigureWidth;
    [FieldOffset(60)] public int ConfigureHeight;

    // XClientMessageEvent
    [FieldOffset(40)] public nuint MessageType;
    [FieldOffset(48)] public int Format;
    [FieldOffset(56)] public nint Data0;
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

/// <summary>libc functions for the event loop: eventfd wakeups and poll.</summary>
[SupportedOSPlatform("linux")]
internal static unsafe partial class LibC
{
    private const string Lib = "libc";

    [LibraryImport(Lib, SetLastError = true)] public static partial int eventfd(uint initval, int flags);
    [LibraryImport(Lib, SetLastError = true)] public static partial nint write(int fd, void* buf, nint count);
    [LibraryImport(Lib, SetLastError = true)] public static partial nint read(int fd, void* buf, nint count);
    [LibraryImport(Lib, SetLastError = true)] public static partial int poll(PollFd* fds, nuint nfds, int timeout);
    [LibraryImport(Lib)] public static partial int close(int fd);

    public const int EFD_NONBLOCK = 0x800;
    public const int EFD_CLOEXEC = 0x80000;
    public const short POLLIN = 1;

    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }
}
