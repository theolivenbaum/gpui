using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Gpui.Platform.Linux.X11;

/// <summary>
/// An XIM connection: an input method server named by <c>XMODIFIERS</c> (IBus, Fcitx...) or Xlib's
/// built-in compose-sequence method. Each window gets its own input context.
/// </summary>
/// <remarks>
/// On-the-spot preedit (<c>XIMPreeditCallbacks</c>) is preferred so composition appears as marked
/// text through <see cref="IPlatformInputHandler"/>, as in the Rust backend; otherwise the input
/// method draws its own preedit (root style). Xutf8LookupString needs a UTF-8 <c>LC_CTYPE</c>, so
/// opening the input method switches the C locale's character type to UTF-8 when it isn't already.
/// </remarks>
[SupportedOSPlatform("linux")]
internal sealed unsafe class X11InputMethod : IDisposable
{
    private static readonly object LocaleLock = new();
    private static bool s_localeReady;

    private GCHandle _self;
    private XIMCallback* _destroyCallback;

    private X11InputMethod(nint im, nint style, bool isServer)
    {
        Handle = im;
        Style = style;
        IsServer = isServer;
        if (isServer)
        {
            // Rust's client drops its XIM connection when the server goes away and handles keys without it. Xlib
            // reports that through the destroy callback, after which the IM and its ICs must not be used (nor closed).
            _self = GCHandle.Alloc(this, GCHandleType.Weak);
            _destroyCallback = (XIMCallback*)NativeMemory.AllocZeroed((nuint)sizeof(XIMCallback));
            *_destroyCallback = new XIMCallback
            {
                ClientData = GCHandle.ToIntPtr(_self),
                Callback = (delegate* unmanaged[Cdecl]<nint, nint, nint, void>)&OnServerDestroyed,
            };
            fixed (byte* name = "destroyCallback\0"u8)
            {
                // SAFETY: variadic call with pointer-sized arguments (see X11InputContext.Create); the callback struct
                // lives in native memory until Dispose, after the IM is closed or destroyed.
                Xlib.XSetIMValues1(im, name, (nint)_destroyCallback, 0);
            }
        }
    }

    /// <summary>
    /// Set when the input method server went away (from inside Xlib): the IM and every context made from it are gone,
    /// and the platform replaces them (<see cref="X11Platform"/> checks after each event).
    /// </summary>
    public bool Destroyed { get; private set; }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnServerDestroyed(nint im, nint clientData, nint callData)
    {
        if (clientData != 0 && GCHandle.FromIntPtr(clientData).Target is X11InputMethod method)
        {
            method.Destroyed = true;
            method.Handle = 0;
        }
    }

    /// <summary>Whether this is an input method server's connection rather than Xlib's local method.</summary>
    public bool IsServer { get; }

    public nint Handle { get; private set; }

    /// <summary>The XIM input style used for every input context.</summary>
    public nint Style { get; }

    public bool UsesPreeditCallbacks => (Style & Xlib.XIMPreeditCallbacks) != 0;

    /// <param name="modifiers">Locale modifiers naming the server; empty reads <c>XMODIFIERS</c>.</param>
    public static X11InputMethod? TryOpen(nint display, string modifiers = "")
    {
        if (!EnsureUtf8Locale())
        {
            return null;
        }
        nint im = Open(display, modifiers);
        bool isServer = im != 0 && NamesServer(modifiers.Length > 0 ? modifiers : Environment.GetEnvironmentVariable("XMODIFIERS"));
        if (im == 0)
        {
            // The configured server (XMODIFIERS=@im=...) isn't running: use Xlib's local method.
            im = Open(display, "@im=none");
        }
        if (im == 0)
        {
            return null;
        }
        nint style = ChooseStyle(im);
        if (style == 0)
        {
            Xlib.XCloseIM(im);
            return null;
        }
        return new X11InputMethod(im, style, isServer);
    }

    /// <summary>
    /// Whether locale modifiers name an input method server: Xlib's protocol method, which fails rather than falling back
    /// when the server isn't there; no name, <c>none</c> and <c>local</c> select the local method.
    /// </summary>
    internal static bool NamesServer(string? modifiers)
    {
        if (modifiers is null)
        {
            return false;
        }
        int at = modifiers.IndexOf("@im=", StringComparison.Ordinal);
        if (at < 0)
        {
            return false;
        }
        string name = modifiers[(at + 4)..];
        int end = name.IndexOf('@', StringComparison.Ordinal);
        name = end < 0 ? name : name[..end];
        return name.Length > 0 && name is not ("none" or "local");
    }

    private static nint Open(nint display, string modifiers)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(modifiers + "\0");
        fixed (byte* p = bytes)
        {
            // SAFETY: p is NUL-terminated and outlives the call; Xlib copies the modifiers.
            Xlib.XSetLocaleModifiers(p);
        }
        return Xlib.XOpenIM(display, 0, 0, 0);
    }

    private static bool EnsureUtf8Locale()
    {
        lock (LocaleLock)
        {
            if (s_localeReady)
            {
                return true;
            }
            if (!IsUtf8(QueryLocale()))
            {
                // Prefer the user's locale if it's UTF-8, else C.UTF-8 (only LC_CTYPE changes).
                SetLocale("");
                if (!IsUtf8(QueryLocale()))
                {
                    SetLocale("C.UTF-8");
                }
            }
            s_localeReady = IsUtf8(QueryLocale()) && Xlib.XSupportsLocale() != 0;
            return s_localeReady;
        }
    }

    private static string? QueryLocale()
    {
        // SAFETY: a null locale queries; the returned string is owned by libc.
        byte* current = LibC.setlocale(LibC.LC_CTYPE, null);
        return current == null ? null : Marshal.PtrToStringUTF8((nint)current);
    }

    private static void SetLocale(string name)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(name + "\0");
        fixed (byte* p = bytes)
        {
            // SAFETY: p is NUL-terminated for the call; libc copies the name.
            LibC.setlocale(LibC.LC_CTYPE, p);
        }
    }

    private static bool IsUtf8(string? locale) =>
        locale is not null && (locale.Contains("UTF-8", StringComparison.OrdinalIgnoreCase) || locale.Contains("utf8", StringComparison.OrdinalIgnoreCase));

    private static nint ChooseStyle(nint im)
    {
        XIMStyles* styles = null;
        fixed (byte* name = "queryInputStyle\0"u8)
        {
            // SAFETY: styles receives a pointer that Xlib allocates; freed with XFree below.
            if (Xlib.XGetIMValues1(im, name, &styles, 0) != 0 || styles == null)
            {
                return 0;
            }
        }
        nint chosen = 0;
        ReadOnlySpan<nint> preferences =
        [
            Xlib.XIMPreeditCallbacks | Xlib.XIMStatusNothing,
            Xlib.XIMPreeditNothing | Xlib.XIMStatusNothing,
            Xlib.XIMPreeditNone | Xlib.XIMStatusNone,
            Xlib.XIMPreeditNothing | Xlib.XIMStatusNone,
            Xlib.XIMPreeditNone | Xlib.XIMStatusNothing,
        ];
        foreach (nint preference in preferences)
        {
            for (int i = 0; i < styles->Count && chosen == 0; i++)
            {
                if (styles->Styles[i] == preference)
                {
                    chosen = preference;
                }
            }
            if (chosen != 0)
            {
                break;
            }
        }
        Xlib.XFree((nint)styles);
        return chosen;
    }

    /// <summary>Creates an input context for <paramref name="window"/>. Returns 0 on failure.</summary>
    public X11InputContext? CreateContext(nuint window, X11Window owner)
    {
        if (Handle == 0)
        {
            return null;
        }
        return X11InputContext.Create(this, window, owner);
    }

    public void Dispose()
    {
        if (Handle != 0)
        {
            Xlib.XCloseIM(Handle);
            Handle = 0;
        }
        if (_destroyCallback != null)
        {
            NativeMemory.Free(_destroyCallback);
            _destroyCallback = null;
        }
        if (_self.IsAllocated)
        {
            _self.Free();
        }
    }
}

/// <summary>An XIC for one window, with on-the-spot preedit callbacks when the input method supports them.</summary>
[SupportedOSPlatform("linux")]
internal sealed unsafe class X11InputContext : IDisposable
{
    private GCHandle _owner;
    private XIMCallback* _callbacks;

    private readonly X11InputMethod _method;

    private X11InputContext(X11InputMethod method, nint ic, GCHandle owner, XIMCallback* callbacks)
    {
        _method = method;
        _handle = ic;
        _owner = owner;
        _callbacks = callbacks;
    }

    private nint _handle;

    /// <summary>The XIC, or 0 once disposed or once its input method's server went away.</summary>
    public nint Handle => _method.Destroyed ? 0 : _handle;

    public bool IsAlive => Handle != 0;

    /// <summary>The extra X event mask the input method needs on the window.</summary>
    public nint FilterEvents { get; private set; }

    public static X11InputContext? Create(X11InputMethod im, nuint window, X11Window owner)
    {
        GCHandle handle = GCHandle.Alloc(owner);
        XIMCallback* callbacks = null;
        nint ic;
        fixed (byte* inputStyle = "inputStyle\0"u8, clientWindow = "clientWindow\0"u8, focusWindow = "focusWindow\0"u8,
            preeditAttributes = "preeditAttributes\0"u8, start = "preeditStartCallback\0"u8, done = "preeditDoneCallback\0"u8,
            draw = "preeditDrawCallback\0"u8, caret = "preeditCaretCallback\0"u8)
        {
            if (im.UsesPreeditCallbacks)
            {
                // The callback structs live in native memory until the context is destroyed, since
                // Xlib may keep pointers to them.
                callbacks = (XIMCallback*)NativeMemory.AllocZeroed((nuint)(4 * sizeof(XIMCallback)));
                nint client = GCHandle.ToIntPtr(handle);
                callbacks[0] = new XIMCallback { ClientData = client, Callback = (delegate* unmanaged[Cdecl]<nint, nint, nint, int>)&PreeditStart };
                callbacks[1] = new XIMCallback { ClientData = client, Callback = (delegate* unmanaged[Cdecl]<nint, nint, nint, void>)&PreeditDone };
                callbacks[2] = new XIMCallback { ClientData = client, Callback = (delegate* unmanaged[Cdecl]<nint, nint, XIMPreeditDrawCallbackStruct*, void>)&PreeditDraw };
                callbacks[3] = new XIMCallback { ClientData = client, Callback = (delegate* unmanaged[Cdecl]<nint, nint, nint, void>)&PreeditCaret };
                // SAFETY: XVaCreateNestedList and XCreateIC are variadic; integer/pointer varargs use
                // the fixed-argument convention on the Linux ABIs we target. Names are NUL-terminated
                // literals pinned for the calls, and the list is freed with XFree after use.
                nint list = Xlib.XVaCreateNestedList4(0, start, (nint)(&callbacks[0]), done, (nint)(&callbacks[1]),
                    draw, (nint)(&callbacks[2]), caret, (nint)(&callbacks[3]), 0);
                ic = Xlib.XCreateIC4(im.Handle, inputStyle, im.Style, clientWindow, (nint)window, focusWindow, (nint)window,
                    preeditAttributes, list, 0);
                if (list != 0)
                {
                    Xlib.XFree(list);
                }
            }
            else
            {
                // SAFETY: as above, with no nested list.
                ic = Xlib.XCreateIC3(im.Handle, inputStyle, im.Style, clientWindow, (nint)window, focusWindow, (nint)window, 0);
            }
        }
        if (ic == 0)
        {
            handle.Free();
            if (callbacks != null)
            {
                NativeMemory.Free(callbacks);
            }
            return null;
        }
        var context = new X11InputContext(im, ic, handle, callbacks);
        nint mask = 0;
        fixed (byte* filterEvents = "filterEvents\0"u8)
        {
            // SAFETY: XGetICValues writes one C long into mask.
            Xlib.XGetICValues1(ic, filterEvents, &mask, 0);
        }
        context.FilterEvents = mask;
        return context;
    }

    public void Focus() => Xlib.XSetICFocus(Handle);

    /// <summary>Tells the input method where the caret is (device pixels), to place its candidate window.</summary>
    public void SetSpotLocation(int x, int y)
    {
        // XPoint: two shorts, passed by pointer; Xlib copies it.
        short* point = stackalloc short[2];
        point[0] = (short)Math.Clamp(x, short.MinValue, short.MaxValue);
        point[1] = (short)Math.Clamp(y, short.MinValue, short.MaxValue);
        fixed (byte* spot = "spotLocation\0"u8, preedit = "preeditAttributes\0"u8)
        {
            // SAFETY: variadic calls with pointer-sized arguments (see Create); the nested list is
            // freed after XSetICValues copies it, and point outlives both calls.
            nint list = Xlib.XVaCreateNestedList1(0, spot, (nint)point, 0);
            if (list != 0)
            {
                Xlib.XSetICValues1(Handle, preedit, list, 0);
                Xlib.XFree(list);
            }
        }
    }

    public void Unfocus() => Xlib.XUnsetICFocus(Handle);

    /// <summary>Cancels composition; returns any preedit the input method chose to commit.</summary>
    public string? Reset()
    {
        // SAFETY: Xutf8ResetIC returns a UTF-8 string we own (free with XFree), or null.
        nint text = Xlib.Xutf8ResetIC(Handle);
        if (text == 0)
        {
            return null;
        }
        string? result = Marshal.PtrToStringUTF8(text);
        Xlib.XFree(text);
        return result;
    }

    private static X11Window? Owner(nint clientData) =>
        clientData == 0 ? null : GCHandle.FromIntPtr(clientData).Target as X11Window;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int PreeditStart(nint ic, nint clientData, nint callData)
    {
        Owner(clientData)?.OnPreeditStart();
        // No limit on the preedit length.
        return -1;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PreeditDone(nint ic, nint clientData, nint callData) => Owner(clientData)?.OnPreeditDone();

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PreeditDraw(nint ic, nint clientData, XIMPreeditDrawCallbackStruct* callData)
    {
        if (callData == null || Owner(clientData) is not { } window)
        {
            return;
        }
        // SAFETY: Xlib passes a valid draw struct for the duration of the callback; Text may be null
        // (a deletion), and its string is either UTF-8 (our locale) or wchar_t (UTF-32 on Linux).
        string? text = null;
        XIMText* t = callData->Text;
        if (t != null && t->MultiByte != null)
        {
            text = t->EncodingIsWChar != 0
                ? DecodeUtf32((int*)t->MultiByte, t->Length)
                : Marshal.PtrToStringUTF8((nint)t->MultiByte);
        }
        window.OnPreeditDraw(callData->Caret, callData->ChangeFirst, callData->ChangeLength, text);
    }

    private static string DecodeUtf32(int* chars, int length)
    {
        var builder = new StringBuilder(length);
        for (int i = 0; i < length; i++)
        {
            if (Rune.TryCreate(chars[i], out Rune rune))
            {
                builder.Append(rune);
            }
        }
        return builder.ToString();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PreeditCaret(nint ic, nint clientData, nint callData)
    {
    }

    public void Dispose()
    {
        if (Handle != 0)
        {
            // A destroyed input method took its contexts with it: only free ours if it's still there.
            Xlib.XDestroyIC(Handle);
        }
        _handle = 0;
        if (_callbacks != null)
        {
            NativeMemory.Free(_callbacks);
            _callbacks = null;
        }
        if (_owner.IsAllocated)
        {
            _owner.Free();
        }
    }
}
