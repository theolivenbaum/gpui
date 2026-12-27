using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gpui.Platform.Windows;

[SupportedOSPlatform("windows")]
internal static unsafe partial class User32
{
    private const string Lib = "user32.dll";

    [LibraryImport(Lib, EntryPoint = "RegisterClassExW")] public static partial ushort RegisterClassEx(WNDCLASSEXW* wc);
    [LibraryImport(Lib, EntryPoint = "CreateWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint CreateWindowEx(uint exStyle, string className, string windowName, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool DestroyWindow(nint hwnd);
    [LibraryImport(Lib, EntryPoint = "DefWindowProcW")] public static partial nint DefWindowProc(nint hwnd, uint msg, nuint wParam, nint lParam);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool ShowWindow(nint hwnd, int cmd);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool UpdateWindow(nint hwnd);
    [LibraryImport(Lib, EntryPoint = "PeekMessageW")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool PeekMessage(MSG* msg, nint hwnd, uint min, uint max, uint remove);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool TranslateMessage(MSG* msg);
    [LibraryImport(Lib, EntryPoint = "DispatchMessageW")] public static partial nint DispatchMessage(MSG* msg);
    [LibraryImport(Lib, EntryPoint = "PostThreadMessageW")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool PostThreadMessage(uint threadId, uint msg, nuint wParam, nint lParam);
    [LibraryImport(Lib)] public static partial uint MsgWaitForMultipleObjectsEx(uint count, nint* handles, uint milliseconds, uint wakeMask, uint flags);
    [LibraryImport(Lib)] public static partial void PostQuitMessage(int exitCode);
    [LibraryImport(Lib, EntryPoint = "SetWindowTextW", StringMarshalling = StringMarshalling.Utf16)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetWindowText(nint hwnd, string text);
    [LibraryImport(Lib)] public static partial nint GetDC(nint hwnd);
    [LibraryImport(Lib)] public static partial int ReleaseDC(nint hwnd, nint hdc);
    [LibraryImport(Lib)] public static partial nint BeginPaint(nint hwnd, PAINTSTRUCT* ps);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool EndPaint(nint hwnd, PAINTSTRUCT* ps);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetClientRect(nint hwnd, RECT* rect);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetWindowRect(nint hwnd, RECT* rect);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool AdjustWindowRectExForDpi(RECT* rect, uint style, [MarshalAs(UnmanagedType.Bool)] bool menu, uint exStyle, uint dpi);
    [LibraryImport(Lib)] public static partial uint GetDpiForWindow(nint hwnd);
    [LibraryImport(Lib)] public static partial uint GetDpiForSystem();
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetProcessDpiAwarenessContext(nint value);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool InvalidateRect(nint hwnd, RECT* rect, [MarshalAs(UnmanagedType.Bool)] bool erase);
    [LibraryImport(Lib, EntryPoint = "LoadCursorW")] public static partial nint LoadCursor(nint instance, nint name);
    [LibraryImport(Lib)] public static partial nint SetCursor(nint cursor);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool TrackMouseEvent(TRACKMOUSEEVENT* tme);
    [LibraryImport(Lib)] public static partial nint SetCapture(nint hwnd);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool ReleaseCapture();
    [LibraryImport(Lib)] public static partial short GetKeyState(int key);
    [LibraryImport(Lib)] public static partial nint SetFocus(nint hwnd);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetForegroundWindow(nint hwnd);
    [LibraryImport(Lib)] public static partial int GetSystemMetrics(int index);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool OpenClipboard(nint hwnd);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool CloseClipboard();
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool EmptyClipboard();
    [LibraryImport(Lib)] public static partial nint GetClipboardData(uint format);
    [LibraryImport(Lib)] public static partial nint SetClipboardData(uint format, nint mem);
    [LibraryImport(Lib)] public static partial uint GetDoubleClickTime();
    [LibraryImport(Lib, EntryPoint = "PostMessageW")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool PostMessage(nint hwnd, uint msg, nuint wParam, nint lParam);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetCursorPos(POINT* point);
    public const uint WM_NCLBUTTONDOWN = 0x00A1;
    public const nuint HTCAPTION = 2;
    [LibraryImport(Lib)] public static partial int ToUnicode(uint virtualKey, uint scanCode, byte* keyState, char* buffer, int bufferSize, uint flags);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetKeyboardState(byte* keyState);

    public const uint WM_DESTROY = 0x0002, WM_SIZE = 0x0005, WM_SETFOCUS = 0x0007, WM_KILLFOCUS = 0x0008, WM_PAINT = 0x000F,
        WM_CLOSE = 0x0010, WM_ERASEBKGND = 0x0014, WM_SETCURSOR = 0x0020, WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101,
        WM_CHAR = 0x0102, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105, WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201,
        WM_LBUTTONUP = 0x0202, WM_RBUTTONDOWN = 0x0204, WM_RBUTTONUP = 0x0205, WM_MBUTTONDOWN = 0x0207, WM_MBUTTONUP = 0x0208,
        WM_MOUSEWHEEL = 0x020A, WM_XBUTTONDOWN = 0x020B, WM_XBUTTONUP = 0x020C, WM_MOUSEHWHEEL = 0x020E,
        WM_MOUSELEAVE = 0x02A3, WM_DPICHANGED = 0x02E0, WM_MOVE = 0x0003, WM_APP = 0x8000, WM_QUIT = 0x0012;

    public const uint WS_OVERLAPPEDWINDOW = 0x00CF0000, WS_VISIBLE = 0x10000000, CS_HREDRAW = 2, CS_VREDRAW = 1, CS_OWNDC = 0x20;
    public const int CW_USEDEFAULT = unchecked((int)0x80000000), SW_SHOW = 5, SW_MINIMIZE = 6, SW_MAXIMIZE = 3, SW_SHOWMAXIMIZED = 3, SW_RESTORE = 9;
    public const uint PM_REMOVE = 1, QS_ALLINPUT = 0x04FF, MWMO_INPUTAVAILABLE = 4, INFINITE = 0xFFFFFFFF;
    public const uint SWP_NOMOVE = 2, SWP_NOZORDER = 4, SWP_NOACTIVATE = 0x10;
    public const uint TME_LEAVE = 2, TME_NONCLIENT = 0x10;
    public const uint SWP_NOSIZE = 1, SWP_FRAMECHANGED = 0x20;

    // Client-side decorations: the non-client area messages and hit-test codes.
    public const uint WM_NCCALCSIZE = 0x0083, WM_NCHITTEST = 0x0084, WM_NCMOUSEMOVE = 0x00A0, WM_NCLBUTTONUP = 0x00A2, WM_NCMOUSELEAVE = 0x02A2;
    public const int HTCLIENT = 1, HTMINBUTTON = 8, HTMAXBUTTON = 9, HTTOP = 12, HTCLOSE = 20;
    public const int SM_CXFRAME = 32, SM_CYFRAME = 33, SM_CXPADDEDBORDER = 92;
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool ScreenToClient(nint hwnd, POINT* point);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool ClientToScreen(nint hwnd, POINT* point);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool IsZoomed(nint hwnd);
    [LibraryImport(Lib)] public static partial int GetSystemMetricsForDpi(int index, uint dpi);
    public const uint CF_DIB = 8;
    public const uint CF_UNICODETEXT = 13;
    public static readonly nint DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = -4;
}

[SupportedOSPlatform("windows")]
internal static unsafe partial class Gdi32
{
    [LibraryImport("gdi32.dll")]
    public static partial int SetDIBitsToDevice(nint hdc, int xDest, int yDest, uint w, uint h, int xSrc, int ySrc, uint startScan, uint lines, void* bits, BITMAPINFO* bmi, uint colorUse);
}

[SupportedOSPlatform("windows")]
internal static unsafe partial class Kernel32
{
    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW")] public static partial nint GetModuleHandle(char* name);
    [LibraryImport("kernel32.dll")] public static partial uint GetCurrentThreadId();
    [LibraryImport("kernel32.dll")] public static partial nint GlobalAlloc(uint flags, nuint bytes);
    [LibraryImport("kernel32.dll")] public static partial void* GlobalLock(nint mem);
    [LibraryImport("kernel32.dll")] public static partial nuint GlobalSize(nint mem);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GlobalUnlock(nint mem);
    public const uint GMEM_MOVEABLE = 2;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WNDCLASSEXW
{
    public uint cbSize;
    public uint style;
    public delegate* unmanaged<nint, uint, nuint, nint, nint> lpfnWndProc;
    public int cbClsExtra;
    public int cbWndExtra;
    public nint hInstance;
    public nint hIcon;
    public nint hCursor;
    public nint hbrBackground;
    public char* lpszMenuName;
    public char* lpszClassName;
    public nint hIconSm;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MSG
{
    public nint hwnd;
    public uint message;
    public nuint wParam;
    public nint lParam;
    public uint time;
    public int ptX;
    public int ptY;
    public uint lPrivate;
}

[StructLayout(LayoutKind.Sequential)]
internal struct RECT
{
    public int Left, Top, Right, Bottom;

    /// <summary>
    /// The window rectangle that puts a client area of <paramref name="client"/> (screen coordinates) inside the frame a
    /// window has now: <paramref name="window"/> is its window rectangle and the client area spans
    /// <paramref name="clientOrigin"/> to <paramref name="clientOrigin"/> + <paramref name="clientSize"/>. Measuring the
    /// frame (Rust's border offset) instead of <c>AdjustWindowRectEx</c> counts what <c>WM_NCCALCSIZE</c> changed, e.g.
    /// the caption a client-decorated window removes.
    /// </summary>
    public static RECT AroundClient(RECT client, RECT window, POINT clientOrigin, POINT clientSize) => new()
    {
        Left = client.Left - (clientOrigin.X - window.Left),
        Top = client.Top - (clientOrigin.Y - window.Top),
        Right = client.Right + (window.Right - (clientOrigin.X + clientSize.X)),
        Bottom = client.Bottom + (window.Bottom - (clientOrigin.Y + clientSize.Y)),
    };
}

internal struct POINT
{
    public int X, Y;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct PAINTSTRUCT
{
    public nint hdc;
    public int fErase;
    public RECT rcPaint;
    public int fRestore;
    public int fIncUpdate;
    public fixed byte rgbReserved[32];
}

[StructLayout(LayoutKind.Sequential)]
internal struct TRACKMOUSEEVENT
{
    public uint cbSize;
    public uint dwFlags;
    public nint hwndTrack;
    public uint dwHoverTime;
}

[StructLayout(LayoutKind.Sequential)]
internal struct BITMAPINFOHEADER
{
    public uint biSize;
    public int biWidth;
    public int biHeight;
    public ushort biPlanes;
    public ushort biBitCount;
    public uint biCompression;
    public uint biSizeImage;
    public int biXPelsPerMeter;
    public int biYPelsPerMeter;
    public uint biClrUsed;
    public uint biClrImportant;
}

[StructLayout(LayoutKind.Sequential)]
internal struct BITMAPINFO
{
    public BITMAPINFOHEADER bmiHeader;
    public uint bmiColors;
}
