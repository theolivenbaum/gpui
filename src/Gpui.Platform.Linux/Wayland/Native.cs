using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

[assembly: InternalsVisibleTo("Gpui.Platform.Wayland.Tests")]

namespace Gpui.Platform.Linux.Wayland;

/// <summary>libwayland-client's C API (libwayland-client.so.0). Proxies are opaque pointers.</summary>
[SupportedOSPlatform("linux")]
internal static unsafe partial class Wl
{
    private const string Lib = "libwayland-client.so.0";

    [LibraryImport(Lib)] public static partial nint wl_display_connect(byte* name);
    [LibraryImport(Lib)] public static partial void wl_display_disconnect(nint display);
    [LibraryImport(Lib)] public static partial int wl_display_get_fd(nint display);
    [LibraryImport(Lib)] public static partial int wl_display_roundtrip(nint display);
    [LibraryImport(Lib, SetLastError = true)] public static partial int wl_display_flush(nint display);
    [LibraryImport(Lib)] public static partial int wl_display_prepare_read(nint display);
    [LibraryImport(Lib)] public static partial void wl_display_cancel_read(nint display);
    [LibraryImport(Lib)] public static partial int wl_display_read_events(nint display);
    [LibraryImport(Lib)] public static partial int wl_display_dispatch_pending(nint display);
    [LibraryImport(Lib)] public static partial int wl_display_get_error(nint display);
    [LibraryImport(Lib)] public static partial uint wl_display_get_protocol_error(nint display, WlInterface** iface, uint* id);

    /// <summary>The non-variadic marshaller (libwayland ≥ 1.20). <paramref name="args"/> holds one entry per signature argument.</summary>
    [LibraryImport(Lib)] public static partial nint wl_proxy_marshal_array_flags(nint proxy, uint opcode, WlInterface* iface, uint version, uint flags, WlArgument* args);
    [LibraryImport(Lib)] public static partial int wl_proxy_add_listener(nint proxy, nint* implementation, nint data);
    [LibraryImport(Lib)] public static partial void wl_proxy_destroy(nint proxy);
    [LibraryImport(Lib)] public static partial uint wl_proxy_get_version(nint proxy);
    [LibraryImport(Lib)] public static partial nint wl_proxy_get_user_data(nint proxy);

    public const uint MarshalFlagDestroy = 1;
}

/// <summary>libwayland-cursor: Xcursor themes loaded into wl_shm buffers.</summary>
[SupportedOSPlatform("linux")]
internal static unsafe partial class WlCursorLib
{
    private const string Lib = "libwayland-cursor.so.0";

    [LibraryImport(Lib)] public static partial nint wl_cursor_theme_load(byte* name, int size, nint shm);
    [LibraryImport(Lib)] public static partial void wl_cursor_theme_destroy(nint theme);
    [LibraryImport(Lib)] public static partial WlCursor* wl_cursor_theme_get_cursor(nint theme, byte* name);
    [LibraryImport(Lib)] public static partial nint wl_cursor_image_get_buffer(WlCursorImage* image);
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WlCursor
{
    public uint ImageCount;
    public WlCursorImage** Images;
    public byte* Name;
}

[StructLayout(LayoutKind.Sequential)]
internal struct WlCursorImage
{
    public uint Width;
    public uint Height;
    public uint HotspotX;
    public uint HotspotY;
    public uint Delay;
}

/// <summary><c>union wl_argument</c>: 8 bytes, one member per signature character.</summary>
[StructLayout(LayoutKind.Explicit, Size = 8)]
internal struct WlArgument
{
    [FieldOffset(0)] public int I;
    [FieldOffset(0)] public uint U;
    [FieldOffset(0)] public nint P;

    public static WlArgument Int(int value) => new() { I = value };
    public static WlArgument UInt(uint value) => new() { U = value };
    public static WlArgument Ptr(nint value) => new() { P = value };
    public static WlArgument Fixed(double value) => new() { I = (int)Math.Round(value * 256.0) };
    public static WlArgument NewId => default;
}

/// <summary><c>struct wl_array</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WlArray
{
    public nuint Size;
    public nuint Alloc;
    public void* Data;
}

/// <summary><c>struct wl_message</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WlMessage
{
    public byte* Name;
    public byte* Signature;
    public WlInterface** Types;
}

/// <summary><c>struct wl_interface</c> (LP64: 40 bytes, padding after <see cref="EventCount"/>).</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WlInterface
{
    public byte* Name;
    public int Version;
    public int MethodCount;
    public WlMessage* Methods;
    public int EventCount;
    public WlMessage* Events;
}

/// <summary>libxkbcommon (libxkbcommon.so.0): keymaps from the compositor, key state and keysyms.</summary>
[SupportedOSPlatform("linux")]
internal static unsafe partial class Xkb
{
    private const string Lib = "libxkbcommon.so.0";

    [LibraryImport(Lib)] public static partial nint xkb_context_new(int flags);
    [LibraryImport(Lib)] public static partial void xkb_context_unref(nint context);
    [LibraryImport(Lib)] public static partial nint xkb_keymap_new_from_buffer(nint context, byte* buffer, nuint length, int format, int flags);
    [LibraryImport(Lib)] public static partial nint xkb_keymap_new_from_names(nint context, XkbRuleNames* names, int flags);
    [LibraryImport(Lib)] public static partial void xkb_keymap_unref(nint keymap);
    [LibraryImport(Lib)] public static partial int xkb_keymap_key_repeats(nint keymap, uint key);
    [LibraryImport(Lib)] public static partial nint xkb_state_new(nint keymap);
    [LibraryImport(Lib)] public static partial void xkb_state_unref(nint state);
    [LibraryImport(Lib)] public static partial int xkb_state_update_mask(nint state, uint depressed, uint latched, uint locked, uint depressedLayout, uint latchedLayout, uint lockedLayout);
    [LibraryImport(Lib)] public static partial int xkb_state_update_key(nint state, uint key, int direction);
    [LibraryImport(Lib)] public static partial uint xkb_state_key_get_one_sym(nint state, uint key);
    [LibraryImport(Lib)] public static partial int xkb_state_key_get_utf8(nint state, uint key, byte* buffer, nuint size);
    [LibraryImport(Lib)] public static partial uint xkb_state_key_get_utf32(nint state, uint key);
    [LibraryImport(Lib)] public static partial int xkb_state_mod_name_is_active(nint state, byte* name, int type);
    [LibraryImport(Lib)] public static partial int xkb_keysym_get_name(uint keysym, byte* buffer, nuint size);
    [LibraryImport(Lib)] public static partial uint xkb_state_serialize_layout(nint state, int components);
    [LibraryImport(Lib)] public static partial uint xkb_keymap_num_layouts(nint keymap);
    [LibraryImport(Lib)] public static partial byte* xkb_keymap_layout_get_name(nint keymap, uint layout);

    // xkbcommon-compose: dead keys and Compose sequences from the locale's Compose file.
    [LibraryImport(Lib)] public static partial nint xkb_compose_table_new_from_locale(nint context, byte* locale, int flags);
    [LibraryImport(Lib)] public static partial void xkb_compose_table_unref(nint table);
    [LibraryImport(Lib)] public static partial nint xkb_compose_state_new(nint table, int flags);
    [LibraryImport(Lib)] public static partial void xkb_compose_state_unref(nint state);
    [LibraryImport(Lib)] public static partial int xkb_compose_state_feed(nint state, uint keysym);
    [LibraryImport(Lib)] public static partial void xkb_compose_state_reset(nint state);
    [LibraryImport(Lib)] public static partial int xkb_compose_state_get_status(nint state);
    [LibraryImport(Lib)] public static partial int xkb_compose_state_get_utf8(nint state, byte* buffer, nuint size);
    [LibraryImport(Lib)] public static partial uint xkb_compose_state_get_one_sym(nint state);

    public const int KeymapFormatTextV1 = 1;
    public const int StateModsEffective = 1 << 3;
    public const int KeyDown = 1;
    public const int KeyUp = 0;
    public const int StateLayoutEffective = 1 << 7;
    public const int ComposeNothing = 0, ComposeComposing = 1, ComposeComposed = 2, ComposeCancelled = 3;

    [StructLayout(LayoutKind.Sequential)]
    public struct XkbRuleNames
    {
        public byte* Rules;
        public byte* Model;
        public byte* Layout;
        public byte* Variant;
        public byte* Options;
    }
}

/// <summary>libc: shared memory, pipes, poll and eventfd for the Wayland event loop.</summary>
[SupportedOSPlatform("linux")]
internal static unsafe partial class Posix
{
    private const string Lib = "libc";

    [LibraryImport(Lib, SetLastError = true)] public static partial int eventfd(uint initval, int flags);
    [LibraryImport(Lib, SetLastError = true)] public static partial int memfd_create(byte* name, uint flags);
    [LibraryImport(Lib, SetLastError = true)] public static partial int ftruncate(int fd, long length);
    [LibraryImport(Lib, SetLastError = true)] public static partial void* mmap(void* addr, nuint length, int prot, int flags, int fd, long offset);
    [LibraryImport(Lib, SetLastError = true)] public static partial int munmap(void* addr, nuint length);
    [LibraryImport(Lib, SetLastError = true)] public static partial int pipe2(int* fds, int flags);
    [LibraryImport(Lib, SetLastError = true)] public static partial nint write(int fd, void* buf, nint count);
    [LibraryImport(Lib, SetLastError = true)] public static partial nint read(int fd, void* buf, nint count);
    [LibraryImport(Lib, SetLastError = true)] public static partial int poll(PollFd* fds, nuint nfds, int timeout);
    [LibraryImport(Lib)] public static partial int close(int fd);

    public const int EFD_NONBLOCK = 0x800;
    public const int EFD_CLOEXEC = 0x80000;
    public const int O_CLOEXEC = 0x80000;
    public const int O_NONBLOCK = 0x800;
    public const uint MFD_CLOEXEC = 1;
    public const uint MFD_ALLOW_SEALING = 2;
    public const int PROT_READ = 1;
    public const int PROT_WRITE = 2;
    public const int MAP_SHARED = 1;
    public const int MAP_PRIVATE = 2;
    public const short POLLIN = 1;
    public const short POLLOUT = 4;
    public const short POLLERR = 8;
    public const short POLLHUP = 16;
    public const int EAGAIN = 11;
    public const int EPIPE = 32;
    public const int EPROTO = 71;
    public const int EINTR = 4;
    public static readonly void* MAP_FAILED = (void*)-1;

    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }
}
