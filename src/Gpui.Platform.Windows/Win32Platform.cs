using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Gpui.Scheduler;

namespace Gpui.Platform.Windows;

/// <summary>
/// The Win32 platform. A message loop on the main thread waits with
/// <c>MsgWaitForMultipleObjectsEx</c>; other threads wake it by posting a thread message.
/// Window procedures only record events; the loop applies them after <c>DispatchMessage</c>
/// returns, so GPUI is never re-entered from inside an OS callback.
/// </summary>
/// <remarks>UNTESTED: written on Linux; validate in a Windows session.</remarks>
[SupportedOSPlatform("windows")]
public sealed unsafe partial class Win32Platform : IPlatform
{
    internal const string WindowClassName = "GpuiWindow";
    private const uint WakeMessage = User32.WM_APP + 1;
    private static readonly Dictionary<nint, Win32Window> s_windows = [];
    private readonly MainThreadDispatcher _dispatcher = new();
    private readonly uint _mainThreadId;
    private bool _quit;

    public Win32Platform(IPlatformTextSystem textSystem)
    {
        TextSystem = textSystem;
        _mainThreadId = Kernel32.GetCurrentThreadId();
        User32.SetProcessDpiAwarenessContext(User32.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        Instance = Kernel32.GetModuleHandle(null);
        RegisterWindowClass();
        _dispatcher.Wake += () => User32.PostThreadMessage(_mainThreadId, WakeMessage, 0, 0);
        Displays = [new Win32Display()];
    }

    internal nint Instance { get; }

    public IDispatcher Dispatcher => _dispatcher;

    public IPlatformTextSystem TextSystem { get; }

    public IReadOnlyList<IPlatformDisplay> Displays { get; }

    public IPlatformDisplay? PrimaryDisplay => Displays[0];

    public WindowAppearance WindowAppearance => WindowAppearance.Light;

    private void RegisterWindowClass()
    {
        fixed (char* name = WindowClassName)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                style = User32.CS_HREDRAW | User32.CS_VREDRAW | User32.CS_OWNDC,
                lpfnWndProc = &WndProc,
                hInstance = Instance,
                hCursor = User32.LoadCursor(0, 32512), // IDC_ARROW
                lpszClassName = name,
            };
            // SAFETY: RegisterClassEx copies the class name; wc lives for the call.
            User32.RegisterClassEx(&wc);
        }
    }

    [UnmanagedCallersOnly]
    private static nint WndProc(nint hwnd, uint msg, nuint wParam, nint lParam)
    {
        if (s_windows.TryGetValue(hwnd, out Win32Window? window) && window.HandleMessage(msg, wParam, lParam, out nint result))
        {
            return result;
        }
        return User32.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    internal static void Register(nint hwnd, Win32Window window) => s_windows[hwnd] = window;

    internal static void Unregister(nint hwnd) => s_windows.Remove(hwnd);

    public void Run(Action onFinishLaunching)
    {
        onFinishLaunching();
        MSG msg;
        while (!_quit)
        {
            while (User32.PeekMessage(&msg, 0, 0, 0, User32.PM_REMOVE))
            {
                if (msg.message == User32.WM_QUIT)
                {
                    _quit = true;
                    break;
                }
                User32.TranslateMessage(&msg);
                User32.DispatchMessage(&msg);
                ApplyPendingEvents();
            }
            _dispatcher.DrainMainThreadQueue(TimeSpan.FromMilliseconds(10));
            ApplyPendingEvents();
            bool framePending = false;
            foreach (Win32Window window in s_windows.Values.ToArray())
            {
                framePending |= window.PresentIfRequested();
            }
            if (_quit || _dispatcher.HasMainThreadWork)
            {
                continue;
            }
            // TODO(port): DwmFlush / DXGI waitable swap chain for vsync pacing.
            User32.MsgWaitForMultipleObjectsEx(0, null, framePending ? 16u : User32.INFINITE, User32.QS_ALLINPUT, User32.MWMO_INPUTAVAILABLE);
        }
    }

    private static void ApplyPendingEvents()
    {
        foreach (Win32Window window in s_windows.Values.ToArray())
        {
            window.ApplyPendingEvents();
        }
    }

    /// <summary>Windows apps quit when their last window closes.</summary>
    public bool QuitsAfterLastWindowByDefault => true;

    public void Quit()
    {
        _quit = true;
        User32.PostThreadMessage(_mainThreadId, WakeMessage, 0, 0);
    }

    public void Activate(bool ignoringOtherApps)
    {
    }

    // Rust's Windows backend rejects anchored popups too.
    public IPlatformWindow OpenWindow(WindowId id, WindowParams options) =>
        options.Options.Kind == WindowKind.AnchoredPopup ? throw new Gpui.Popup.PopupNotSupportedException() : new Win32Window(this, options);

    /// <summary>Windows has only the standard clipboard: writes to the others are ignored.</summary>
    public void WriteClipboard(ClipboardKind kind, ClipboardItem item)
    {
        switch (kind)
        {
            case ClipboardKind.Standard:
                WriteStandardClipboard(item);
                break;
            case ClipboardKind.Primary:
            case ClipboardKind.Find:
                break;
        }
    }

    public ClipboardItem? ReadClipboard(ClipboardKind kind) => kind switch
    {
        ClipboardKind.Standard => ReadStandardClipboard(),
        ClipboardKind.Primary or ClipboardKind.Find => null,
    };

    private static void WriteStandardClipboard(ClipboardItem item)
    {
        if (!User32.OpenClipboard(0))
        {
            return;
        }
        try
        {
            User32.EmptyClipboard();
            nuint bytes = (nuint)((item.Text.Length + 1) * sizeof(char));
            nint memory = Kernel32.GlobalAlloc(Kernel32.GMEM_MOVEABLE, bytes);
            if (memory == 0)
            {
                return;
            }
            char* target = (char*)Kernel32.GlobalLock(memory);
            if (target == null)
            {
                return;
            }
            // SAFETY: target holds Length + 1 chars; ownership passes to the clipboard on success.
            item.Text.AsSpan().CopyTo(new Span<char>(target, item.Text.Length));
            target[item.Text.Length] = '\0';
            Kernel32.GlobalUnlock(memory);
            User32.SetClipboardData(User32.CF_UNICODETEXT, memory);
        }
        finally
        {
            User32.CloseClipboard();
        }
    }

    private static ClipboardItem? ReadStandardClipboard()
    {
        if (!User32.OpenClipboard(0))
        {
            return null;
        }
        try
        {
            nint handle = User32.GetClipboardData(User32.CF_UNICODETEXT);
            if (handle == 0)
            {
                return ReadClipboardBitmap();
            }
            char* text = (char*)Kernel32.GlobalLock(handle);
            if (text == null)
            {
                return null;
            }
            // SAFETY: CF_UNICODETEXT is NUL-terminated UTF-16 while locked.
            string value = new(text);
            Kernel32.GlobalUnlock(handle);
            return new ClipboardItem(value);
        }
        finally
        {
            User32.CloseClipboard();
        }
    }

    /// <summary>
    /// The clipboard's <c>CF_DIB</c> bitmap as a BMP image, if it has one (the clipboard is open). A subset of Rust's
    /// image reading, which also takes PNG, GIF and other registered formats and ranks them by preference.
    /// </summary>
    private static ClipboardItem? ReadClipboardBitmap()
    {
        nint handle = User32.GetClipboardData(User32.CF_DIB);
        if (handle == 0)
        {
            return null;
        }
        byte* dib = (byte*)Kernel32.GlobalLock(handle);
        if (dib == null)
        {
            return null;
        }
        try
        {
            // SAFETY: the locked block is GlobalSize bytes long and stays valid until GlobalUnlock.
            nuint size = Kernel32.GlobalSize(handle);
            byte[]? bmp = size is 0 or > int.MaxValue ? null : Win32Clipboard.DibToBmp(new ReadOnlySpan<byte>(dib, (int)size));
            return bmp is null ? null : ClipboardItem.FromImage(new Image(ImageFormat.Bmp, bmp));
        }
        finally
        {
            Kernel32.GlobalUnlock(handle);
        }
    }

    public void OpenUrl(string url)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
    }

    // TODO(port): IFileOpenDialog via COM.
    public Task<IReadOnlyList<string>?> PromptForPaths(PathPromptOptions options) => Task.FromResult<IReadOnlyList<string>?>(null);

    public Task<string?> PromptForNewPath(string directory, string? suggestedName) => Task.FromResult<string?>(null);

    private sealed class Win32Display : IPlatformDisplay
    {
        public DisplayId Id => new(0);

        private static float Scale => User32.GetDpiForSystem() / 96f;

        public Bounds<Pixels> Bounds => new(default, new Size<Pixels>(User32.GetSystemMetrics(0) / Scale, User32.GetSystemMetrics(1) / Scale));

        public Bounds<Pixels> VisibleBounds => Bounds;

        public float ScaleFactor => Scale;
    }
}
