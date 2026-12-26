using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Gpui.Platform.Linux.X11;

namespace Gpui.Platform.Linux.Tests.Infrastructure;

/// <summary>
/// The test's own X connection: injects input with XTest (as a user would, through the server),
/// reads window contents back with XGetImage, and inspects properties other clients would see.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed unsafe partial class XClient : IDisposable
{
    private const string X11 = "libX11.so.6";
    private const string Xtst = "libXtst.so.6";
    private const string Xfixes = "libXfixes.so.3";

    [LibraryImport(Xtst)] private static partial int XTestFakeMotionEvent(nint display, int screen, int x, int y, nuint delay);
    [LibraryImport(Xtst)] private static partial int XTestFakeButtonEvent(nint display, uint button, int isPress, nuint delay);
    [LibraryImport(Xtst)] private static partial int XTestFakeKeyEvent(nint display, uint keycode, int isPress, nuint delay);
    [LibraryImport(X11)] private static partial byte XKeysymToKeycode(nint display, nuint keysym);
    [LibraryImport(X11)] private static partial int XkbLockGroup(nint display, uint deviceSpec, uint group);
    [LibraryImport(X11)] private static partial nint XGetImage(nint display, nuint drawable, int x, int y, uint width, uint height, nuint planeMask, int format);
    [LibraryImport(X11)] private static partial nuint XGetPixel(nint image, int x, int y);
    [LibraryImport(X11)] private static partial int XDestroyImage(nint image);
    [LibraryImport(X11)] private static partial int XGetWindowAttributes(nint display, nuint window, XWindowAttributes* attributes);
    [LibraryImport(X11)] private static partial int XGetWMNormalHints(nint display, nuint window, XSizeHints* hints, nint* supplied);
    [LibraryImport(X11)] private static partial int XGetTransientForHint(nint display, nuint window, nuint* parent);
    [LibraryImport(X11)] private static partial int XMoveResizeWindow(nint display, nuint window, int x, int y, uint width, uint height);
    [LibraryImport(X11)] private static partial int XChangeKeyboardMapping(nint display, int firstKeycode, int keysymsPerKeycode, nuint* keysyms, int count);
    [LibraryImport(Xfixes)] private static partial int XFixesQueryVersion(nint display, int* major, int* minor);
    [LibraryImport(Xfixes)] private static partial XFixesCursorImage* XFixesGetCursorImage(nint display);

    [StructLayout(LayoutKind.Sequential)]
    private struct XWindowAttributes
    {
        public int X, Y, Width, Height, BorderWidth, Depth;
        public nint Visual;
        public nuint Root;
        public int Class, BitGravity, WinGravity, BackingStore;
        public nuint BackingPlanes, BackingPixel;
        public int SaveUnder;
        public nuint Colormap;
        public int MapInstalled, MapState;
        public nint AllEventMasks, YourEventMask, DoNotPropagateMask;
        public int OverrideRedirect;
        public nint Screen;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XFixesCursorImage
    {
        public short X, Y;
        public ushort Width, Height, XHot, YHot;
        public nuint CursorSerial;
        public nuint* Pixels;
        public nuint Atom;
        public byte* Name;
    }

    public XClient(string display)
    {
        X11Platform.EnsureXlibInitialized();
        byte[] name = Encoding.ASCII.GetBytes(display + "\0");
        fixed (byte* p = name)
        {
            Display = Xlib.XOpenDisplay(p);
        }
        if (Display == 0)
        {
            throw new InvalidOperationException($"Could not open {display}.");
        }
        Root = Xlib.XRootWindow(Display, Xlib.XDefaultScreen(Display));
        int major = 5, minor = 0;
        XFixesQueryVersion(Display, &major, &minor);
    }

    public nint Display { get; }

    public nuint Root { get; }

    public void Sync() => Xlib.XSync(Display, 0);

    // ---- Input ---------------------------------------------------------------------------------

    public void MoveTo(int rootX, int rootY)
    {
        XTestFakeMotionEvent(Display, -1, rootX, rootY, 0);
        Sync();
    }

    public void Button(uint button, bool press)
    {
        XTestFakeButtonEvent(Display, button, press ? 1 : 0, 0);
        Sync();
    }

    public void Click(uint button = 1)
    {
        Button(button, true);
        Button(button, false);
    }

    public uint Keycode(nuint keysym) => XKeysymToKeycode(Display, keysym);

    public void Key(nuint keysym, bool press)
    {
        uint code = Keycode(keysym);
        if (code == 0)
        {
            throw new InvalidOperationException($"No keycode for keysym 0x{keysym:x}.");
        }
        KeyCode(code, press);
    }

    public void KeyCode(uint keycode, bool press)
    {
        XTestFakeKeyEvent(Display, keycode, press ? 1 : 0, 0);
        Sync();
    }

    public void Tap(nuint keysym)
    {
        Key(keysym, true);
        Key(keysym, false);
    }

    public const nuint ShiftL = 0xFFE1, ControlL = 0xFFE3, Return = 0xFF0D, BackSpace = 0xFF08, Escape = 0xFF1B, Left = 0xFF51;

    /// <summary>Types ASCII text on the US layout, holding shift where needed.</summary>
    public void Type(string text)
    {
        const string shifted = "~!@#$%^&*()_+{}|:\"<>?";
        const string unshifted = "`1234567890-=[]\\;',./";
        foreach (char c in text)
        {
            nuint keysym;
            bool shift = false;
            if (char.IsAsciiLetterUpper(c))
            {
                keysym = char.ToLowerInvariant(c);
                shift = true;
            }
            else if (shifted.IndexOf(c) is var i and >= 0)
            {
                keysym = unshifted[i];
                shift = true;
            }
            else
            {
                keysym = c;
            }
            if (shift)
            {
                Key(ShiftL, true);
            }
            Tap(keysym);
            if (shift)
            {
                Key(ShiftL, false);
            }
        }
    }

    /// <summary>Maps <paramref name="keysym"/> to a spare keycode. Returns false if the server ignores keymap changes.</summary>
    public bool TryMapKeysym(uint keycode, nuint keysym)
    {
        nuint* syms = stackalloc nuint[2];
        syms[0] = keysym;
        syms[1] = keysym;
        XChangeKeyboardMapping(Display, (int)keycode, 2, syms, 1);
        Sync();
        using var fresh = new XClient(DisplayName);
        return fresh.Keycode(keysym) != 0;
    }

    private string DisplayName => Marshal.PtrToStringUTF8(XDisplayString(Display))!;

    [LibraryImport(X11)] private static partial nint XDisplayString(nint display);

    // ---- Reading state back --------------------------------------------------------------------

    /// <summary>The pixel at window coordinates, as 0xAARRGGBB for 32-bit windows and 0x00RRGGBB otherwise.</summary>
    public uint Pixel(nuint window, int x, int y)
    {
        nint image = XGetImage(Display, window, x, y, 1, 1, nuint.MaxValue, Xlib.ZPixmap);
        if (image == 0)
        {
            throw new InvalidOperationException($"XGetImage failed at ({x}, {y}).");
        }
        uint pixel = (uint)XGetPixel(image, 0, 0);
        XDestroyImage(image);
        return pixel;
    }

    public uint Rgb(nuint window, int x, int y) => Pixel(window, x, y) & 0xFFFFFF;

    public (int X, int Y, int Width, int Height, int Depth, bool Viewable, bool OverrideRedirect) Attributes(nuint window)
    {
        XWindowAttributes a;
        if (XGetWindowAttributes(Display, window, &a) == 0)
        {
            throw new InvalidOperationException("XGetWindowAttributes failed.");
        }
        return (a.X, a.Y, a.Width, a.Height, a.Depth, a.MapState == 2, a.OverrideRedirect != 0);
    }

    public (int X, int Y) RootPosition(nuint window)
    {
        int x, y;
        nuint child;
        Xlib.XTranslateCoordinates(Display, window, Root, 0, 0, &x, &y, &child);
        return (x, y);
    }

    public (int MinWidth, int MinHeight, int MaxWidth, int MaxHeight, nint Flags) NormalHints(nuint window)
    {
        XSizeHints hints;
        nint supplied;
        XGetWMNormalHints(Display, window, &hints, &supplied);
        return (hints.MinWidth, hints.MinHeight, hints.MaxWidth, hints.MaxHeight, hints.Flags);
    }

    public nuint TransientFor(nuint window)
    {
        nuint parent = 0;
        XGetTransientForHint(Display, window, &parent);
        return parent;
    }

    public nuint Atom(string name)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(name + "\0");
        fixed (byte* p = bytes)
        {
            return Xlib.XInternAtom(Display, p, 0);
        }
    }

    public byte[]? Property(nuint window, string name, out nuint type, out int format)
    {
        nuint actualType, count, after;
        int actualFormat;
        byte* data;
        Xlib.XGetWindowProperty(Display, window, Atom(name), 0, 0x1FFFFFFF, 0, Xlib.AnyPropertyType, &actualType, &actualFormat, &count, &after, &data);
        type = actualType;
        format = actualFormat;
        if (actualType == 0)
        {
            return null;
        }
        int size = actualFormat == 32 ? sizeof(nint) : actualFormat / 8;
        byte[] result = new ReadOnlySpan<byte>(data, (int)count * size).ToArray();
        Xlib.XFree((nint)data);
        return result;
    }

    public string? StringProperty(nuint window, string name) =>
        Property(window, name, out _, out _) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;

    public nuint[] AtomProperty(nuint window, string name) =>
        Property(window, name, out _, out int format) is { } bytes && format == 32 ? MemoryMarshal.Cast<byte, nuint>(bytes).ToArray() : [];

    public string? AtomName(nuint atom)
    {
        nint name = Xlib.XGetAtomName(Display, atom);
        string? result = Marshal.PtrToStringUTF8(name);
        Xlib.XFree(name);
        return result;
    }

    /// <summary>The cursor currently displayed: its serial identifies the cursor, and whether any pixel is visible.</summary>
    public (ulong Serial, bool Visible) CurrentCursor()
    {
        XFixesCursorImage* image = XFixesGetCursorImage(Display);
        if (image == null)
        {
            throw new InvalidOperationException("XFixesGetCursorImage failed.");
        }
        bool visible = false;
        int count = image->Width * image->Height;
        for (int i = 0; i < count && !visible; i++)
        {
            visible = (image->Pixels[i] >> 24) != 0;
        }
        ulong serial = image->CursorSerial;
        Xlib.XFree((nint)image);
        return (serial, visible);
    }

    public nuint SelectionOwner(string selection) => Xlib.XGetSelectionOwner(Display, Atom(selection));

    public void MoveResize(nuint window, int x, int y, int width, int height)
    {
        XMoveResizeWindow(Display, window, x, y, (uint)width, (uint)height);
        Sync();
    }

    /// <summary>Sends a 32-bit client message to <paramref name="window"/>, as a WM or drag source would.</summary>
    public void SendClientMessage(nuint destination, nuint window, string type, nint mask, params nint[] data)
    {
        XEvent evt = default;
        evt.Type = Xlib.ClientMessage;
        evt.Window = window;
        evt.MessageType = Atom(type);
        evt.Format = 32;
        evt.Data0 = data.Length > 0 ? data[0] : 0;
        evt.Data1 = data.Length > 1 ? data[1] : 0;
        evt.Data2 = data.Length > 2 ? data[2] : 0;
        evt.Data3 = data.Length > 3 ? data[3] : 0;
        evt.Data4 = data.Length > 4 ? data[4] : 0;
        Xlib.XSendEvent(Display, destination, 0, mask, &evt);
        Sync();
    }

    /// <summary>Creates and maps a plain window (e.g. to cover another one).</summary>
    public nuint CreateWindow(int x, int y, int width, int height, uint background, bool map = true)
    {
        nuint window = Xlib.XCreateSimpleWindow(Display, Root, x, y, (uint)width, (uint)height, 0, 0, background);
        if (map)
        {
            Xlib.XMapWindow(Display, window);
        }
        Sync();
        return window;
    }

    public void Unmap(nuint window)
    {
        Xlib.XUnmapWindow(Display, window);
        Sync();
    }

    public void Destroy(nuint window)
    {
        Xlib.XDestroyWindow(Display, window);
        Sync();
    }

    /// <summary>Locks the core keyboard's XKB group (switches the active layout).</summary>
    public void LockKeyboardGroup(uint group)
    {
        XkbLockGroup(Display, 0x100 /* XkbUseCoreKbd */, group);
        Sync();
    }

    /// <summary>The current value of an X Synchronization counter.</summary>
    public long SyncCounter(nuint counter)
    {
        int eventBase, errorBase, major = 3, minor = 1;
        XSync.XSyncQueryExtension(Display, &eventBase, &errorBase);
        XSync.XSyncInitialize(Display, &major, &minor);
        XSyncValue value;
        if (XSync.XSyncQueryCounter(Display, counter, &value) == 0)
        {
            throw new InvalidOperationException("XSyncQueryCounter failed.");
        }
        return value.Value;
    }

    /// <summary>WM_HINTS flags, or null when the window has none.</summary>
    public nint? WmHintsFlags(nuint window)
    {
        XWMHints* hints = Xlib.XGetWMHints(Display, window);
        if (hints == null)
        {
            return null;
        }
        nint flags = hints->Flags;
        Xlib.XFree((nint)hints);
        return flags;
    }

    /// <summary>A format-32 property as unsigned values (CARDINAL arrays such as _NET_WM_ICON).</summary>
    public nuint[] CardinalProperty(nuint window, string name) => AtomProperty(window, name);

    [LibraryImport("libXext.so.6")]
    private static partial short* XShapeGetRectangles(nint display, nuint window, int kind, int* count, int* ordering);

    /// <summary>The window's input shape (SHAPE kind 2) as (x, y, width, height) rectangles.</summary>
    public (int X, int Y, int Width, int Height)[] InputShape(nuint window)
    {
        int count, ordering;
        Sync();
        short* rects = XShapeGetRectangles(Display, window, 2, &count, &ordering);
        var result = new (int, int, int, int)[count];
        for (int i = 0; i < count; i++)
        {
            short* r = rects + (i * 4);
            result[i] = (r[0], r[1], (ushort)r[2], (ushort)r[3]);
        }
        if (rects != null)
        {
            Xlib.XFree((nint)rects);
        }
        return result;
    }

    public void Dispose() => Xlib.XCloseDisplay(Display);
}
