using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Gpui.Platform.Wayland.Tests;

/// <summary>
/// A second Wayland client that plays the user's devices on a wlroots compositor: a virtual keyboard
/// (zwp_virtual_keyboard_v1, which gives Sway's headless seat a keyboard) and an input method
/// (zwp_input_method_v2, the other end of the backend's text-input-v3). Built on the backend's own
/// marshalling helpers. Its methods block on its own connection, so tests call them from the thread
/// pool while the platform under test runs its loop.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed unsafe partial class SeatClient : IDisposable
{
    private static readonly WlInterface* VirtualKeyboardManager;
    private static readonly WlInterface* VirtualKeyboard;
    private static readonly WlInterface* InputMethodManager;
    private static readonly WlInterface* InputMethod;
    private static readonly WlInterface* VirtualPointerManager;
    private static readonly WlInterface* VirtualPointer;

    static SeatClient()
    {
        VirtualKeyboard = Protocol.DefineExternal("zwp_virtual_keyboard_v1", 1,
            [("keymap", "uhu", []), ("key", "uuu", []), ("modifiers", "uuuu", []), ("destroy", "", [])], []);
        VirtualKeyboardManager = Protocol.DefineExternal("zwp_virtual_keyboard_manager_v1", 1,
            [("create_virtual_keyboard", "on", [(nint)Protocol.Seat, (nint)VirtualKeyboard])], []);
        InputMethod = Protocol.DefineExternal("zwp_input_method_v2", 1,
            [
                ("commit_string", "s", []), ("set_preedit_string", "sii", []), ("delete_surrounding_text", "uu", []),
                ("commit", "u", []), ("get_input_popup_surface", "no", [0, (nint)Protocol.Surface]), ("grab_keyboard", "n", []),
                ("destroy", "", []),
            ],
            [
                ("activate", "", []), ("deactivate", "", []), ("surrounding_text", "suu", []), ("text_change_cause", "u", []),
                ("content_type", "uu", []), ("done", "", []), ("unavailable", "", []),
            ]);
        VirtualPointer = Protocol.DefineExternal("zwlr_virtual_pointer_v1", 1,
            [
                ("motion", "uff", []), ("motion_absolute", "uuuuu", []), ("button", "uuu", []), ("axis", "uuf", []), ("frame", "", []),
                ("axis_source", "u", []), ("axis_stop", "uu", []), ("axis_discrete", "uufi", []), ("destroy", "", []),
            ], []);
        VirtualPointerManager = Protocol.DefineExternal("zwlr_virtual_pointer_manager_v1", 1,
            [("create_virtual_pointer", "?on", [(nint)Protocol.Seat, (nint)VirtualPointer]), ("destroy", "", [])], []);
        InputMethodManager = Protocol.DefineExternal("zwp_input_method_manager_v2", 1,
            [("get_input_method", "on", [(nint)Protocol.Seat, (nint)InputMethod]), ("destroy", "", [])], []);
    }

    private readonly GCHandle _self;
    private readonly nint _display;
    private readonly nint _registry;
    private nint _seat;
    private nint _keyboardManager;
    private nint _inputMethodManager;
    private nint _keyboard;
    private nint _pointerManager;
    private nint _pointer;
    private nint _inputMethod;
    private bool _pendingActive;
    private uint _time = 1;

    /// <summary>True between an applied activate and deactivate (the text input is enabled).</summary>
    public bool Active { get; private set; }

    /// <summary>Number of zwp_input_method_v2.done events: the serial commit requests must carry.</summary>
    public uint DoneCount { get; private set; }

    public bool Unavailable { get; private set; }

    private (string Text, uint Cursor, uint Anchor)? _pendingSurrounding;

    /// <summary>The surrounding text from the last applied done (text, cursor and anchor in bytes).</summary>
    public (string Text, uint Cursor, uint Anchor)? Surrounding { get; private set; }

    /// <summary>Deletes <paramref name="before"/>/<paramref name="after"/> bytes around the cursor and commits <paramref name="text"/> with it.</summary>
    public void DeleteSurroundingAndCommit(uint before, uint after, string text)
    {
        Proxy.Send(_inputMethod, 2, WlArgument.UInt(before), WlArgument.UInt(after));
        SendString(0, text);
        Commit();
    }

    public SeatClient(CompositorFixture fixture)
    {
        _self = GCHandle.Alloc(this);
        byte[] name = Encoding.UTF8.GetBytes(fixture.SocketPath + "\0");
        fixed (byte* p = name)
        {
            _display = Wl.wl_display_connect(p);
        }
        if (_display == 0)
        {
            _self.Free();
            throw new InvalidOperationException("SeatClient could not connect.");
        }
        _registry = Proxy.Create(_display, Op.DisplayGetRegistry, Protocol.Registry, WlArgument.NewId);
        Proxy.AddListener(_registry, RegistryListener, _self);
        Wl.wl_display_roundtrip(_display);
        if (_seat == 0 || _keyboardManager == 0 || _inputMethodManager == 0)
        {
            throw new InvalidOperationException("The compositor lacks wl_seat, virtual-keyboard or input-method-v2.");
        }
    }

    /// <summary>Adds a virtual keyboard with an xkb keymap compiled from <paramref name="layout"/>/<paramref name="variant"/>.</summary>
    public void AddKeyboard(string layout = "us", string? variant = null)
    {
        string keymap = KeymapText(layout, variant);
        byte[] bytes = Encoding.UTF8.GetBytes(keymap + "\0");
        int fd;
        fixed (byte* n = "gpui-test-keymap\0"u8)
        {
            fd = Posix.memfd_create(n, Posix.MFD_CLOEXEC);
        }
        fixed (byte* p = bytes)
        {
            Posix.write(fd, p, bytes.Length);
        }
        _keyboard = Proxy.Create(_keyboardManager, 0, VirtualKeyboard, WlArgument.Ptr(_seat), WlArgument.NewId);
        Proxy.Send(_keyboard, 0, WlArgument.UInt(1), WlArgument.Int(fd), WlArgument.UInt((uint)bytes.Length));
        Posix.close(fd);
        Wl.wl_display_roundtrip(_display);
    }

    /// <summary>Sends the keyboard's modifier and layout-group state (zwp_virtual_keyboard_v1.modifiers).</summary>
    public void SetModifiers(uint depressed, uint latched, uint locked, uint group)
    {
        Proxy.Send(_keyboard, 2, WlArgument.UInt(depressed), WlArgument.UInt(latched), WlArgument.UInt(locked), WlArgument.UInt(group));
        Wl.wl_display_roundtrip(_display);
    }

    /// <summary>Presses and releases evdev keys in order (a full tap each).</summary>
    public void Tap(params uint[] keys)
    {
        foreach (uint key in keys)
        {
            Proxy.Send(_keyboard, 1, WlArgument.UInt(_time++), WlArgument.UInt(key), WlArgument.UInt(1));
            Proxy.Send(_keyboard, 1, WlArgument.UInt(_time++), WlArgument.UInt(key), WlArgument.UInt(0));
        }
        Wl.wl_display_roundtrip(_display);
    }

    /// <summary>Adds a virtual pointer (zwlr_virtual_pointer_v1) and moves it to (<paramref name="x"/>, <paramref name="y"/>) in output pixels.</summary>
    public void AddPointer(uint x, uint y, uint width, uint height)
    {
        _pointer = Proxy.Create(_pointerManager, 0, VirtualPointer, WlArgument.Ptr(_seat), WlArgument.NewId);
        MovePointer(x, y, width, height);
    }

    public void MovePointer(uint x, uint y, uint width, uint height)
    {
        Proxy.Send(_pointer, 1, WlArgument.UInt(_time++), WlArgument.UInt(x), WlArgument.UInt(y), WlArgument.UInt(width), WlArgument.UInt(height));
        Proxy.Send(_pointer, 4);
        Wl.wl_display_roundtrip(_display);
    }

    public void AddInputMethod()
    {
        _inputMethod = Proxy.Create(_inputMethodManager, 0, InputMethod, WlArgument.Ptr(_seat), WlArgument.NewId);
        Proxy.AddListener(_inputMethod, InputMethodListener, _self);
        Wl.wl_display_roundtrip(_display);
    }

    /// <summary>Pumps events until <paramref name="condition"/> holds; false on timeout.</summary>
    public bool WaitFor(Func<SeatClient, bool> condition, double timeoutSeconds = 10)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (!condition(this))
        {
            int remaining = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
            if (remaining <= 0)
            {
                return false;
            }
            Pump(Math.Min(remaining, 100));
        }
        return true;
    }

    private void Pump(int timeoutMs)
    {
        Wl.wl_display_flush(_display);
        while (Wl.wl_display_prepare_read(_display) != 0)
        {
            Wl.wl_display_dispatch_pending(_display);
        }
        var pfd = new Posix.PollFd { Fd = Wl.wl_display_get_fd(_display), Events = Posix.POLLIN };
        if (Posix.poll(&pfd, 1, timeoutMs) > 0)
        {
            Wl.wl_display_read_events(_display);
        }
        else
        {
            Wl.wl_display_cancel_read(_display);
        }
        Wl.wl_display_dispatch_pending(_display);
    }

    /// <summary>Sends a pre-edit string with a cursor (byte offsets) and commits it.</summary>
    public void Preedit(string text, int cursorBegin, int cursorEnd)
    {
        SendString(1, text, WlArgument.Int(cursorBegin), WlArgument.Int(cursorEnd));
        Commit();
    }

    /// <summary>Commits <paramref name="text"/> (replacing any pre-edit).</summary>
    public void CommitString(string text)
    {
        SendString(0, text);
        Commit();
    }

    private void Commit()
    {
        // Apply the newest done first: wlroots ignores a commit whose serial isn't the current one.
        Wl.wl_display_roundtrip(_display);
        Proxy.Send(_inputMethod, 3, WlArgument.UInt(DoneCount));
        Wl.wl_display_roundtrip(_display);
    }

    private void SendString(uint opcode, string text, params ReadOnlySpan<WlArgument> rest) => Proxy.SendString(_inputMethod, opcode, text, rest);

    private static string KeymapText(string layout, string? variant)
    {
        nint context = Xkb.xkb_context_new(0);
        byte[] l = Encoding.UTF8.GetBytes(layout + "\0");
        byte[] v = Encoding.UTF8.GetBytes((variant ?? "") + "\0");
        nint keymap;
        fixed (byte* lp = l)
        fixed (byte* vp = v)
        {
            var names = new Xkb.XkbRuleNames { Layout = lp, Variant = vp };
            keymap = Xkb.xkb_keymap_new_from_names(context, &names, 0);
        }
        byte* text = xkb_keymap_get_as_string(keymap, Xkb.KeymapFormatTextV1);
        string result = Marshal.PtrToStringUTF8((nint)text)!;
        NativeMemory.Free(text);
        Xkb.xkb_keymap_unref(keymap);
        Xkb.xkb_context_unref(context);
        return result;
    }

    [LibraryImport("libxkbcommon.so.0")]
    private static partial byte* xkb_keymap_get_as_string(nint keymap, int format);

    public void Dispose()
    {
        if (_inputMethod != 0)
        {
            Proxy.Destroy(_inputMethod, 6);
        }
        if (_keyboard != 0)
        {
            Proxy.Destroy(_keyboard, 3);
        }
        if (_pointer != 0)
        {
            Proxy.Destroy(_pointer, 8);
        }
        Wl.wl_display_roundtrip(_display);
        Wl.wl_display_disconnect(_display);
        _self.Free();
    }

    // ---- listeners -------------------------------------------------------------------------

    private static SeatClient Target(nint data) => (SeatClient)GCHandle.FromIntPtr(data).Target!;

    private static nint* Table(params ReadOnlySpan<nint> functions)
    {
        var table = (nint*)NativeMemory.Alloc((nuint)(sizeof(nint) * functions.Length));
        functions.CopyTo(new Span<nint>(table, functions.Length));
        return table;
    }

    private static readonly nint* RegistryListener = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, byte*, uint, void>)&OnGlobal,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, void>)&OnGlobalRemove);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnGlobal(nint data, nint registry, uint name, byte* iface, uint version)
    {
        SeatClient self = Target(data);
        WlInterface* bind = Proxy.String(iface) switch
        {
            "wl_seat" when self._seat == 0 => Protocol.Seat,
            "zwp_virtual_keyboard_manager_v1" => VirtualKeyboardManager,
            "zwp_input_method_manager_v2" => InputMethodManager,
            "zwlr_virtual_pointer_manager_v1" => VirtualPointerManager,
            _ => null,
        };
        if (bind == null)
        {
            return;
        }
        nint proxy = Proxy.CreateVersioned(registry, Op.RegistryBind, bind, 1,
            WlArgument.UInt(name), WlArgument.Ptr((nint)bind->Name), WlArgument.UInt(1), WlArgument.NewId);
        if (bind == Protocol.Seat)
        {
            self._seat = proxy;
        }
        else if (bind == VirtualKeyboardManager)
        {
            self._keyboardManager = proxy;
        }
        else if (bind == VirtualPointerManager)
        {
            self._pointerManager = proxy;
        }
        else
        {
            self._inputMethodManager = proxy;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnGlobalRemove(nint data, nint registry, uint name)
    {
    }

    private static readonly nint* InputMethodListener = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&OnActivate,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&OnDeactivate,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, byte*, uint, uint, void>)&OnSurroundingText,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, void>)&OnTextChangeCause,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, uint, void>)&OnContentType,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&OnDone,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&OnUnavailable);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnActivate(nint data, nint im) => Target(data)._pendingActive = true;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnDeactivate(nint data, nint im) => Target(data)._pendingActive = false;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnSurroundingText(nint data, nint im, byte* text, uint cursor, uint anchor) =>
        Target(data)._pendingSurrounding = (Proxy.String(text) ?? "", cursor, anchor);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnTextChangeCause(nint data, nint im, uint cause)
    {
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnContentType(nint data, nint im, uint hint, uint purpose)
    {
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnDone(nint data, nint im)
    {
        if (Target(data)._pendingSurrounding is { } surrounding)
        {
            Target(data).Surrounding = surrounding;
        }
        SeatClient self = Target(data);
        self.DoneCount++;
        self.Active = self._pendingActive;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnUnavailable(nint data, nint im) => Target(data).Unavailable = true;
}
