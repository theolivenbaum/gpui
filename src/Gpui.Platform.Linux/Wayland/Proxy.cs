using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Gpui.Platform.Linux.Wayland;

/// <summary>Typed wrappers over <c>wl_proxy_marshal_array_flags</c>, the way scanner-generated inline functions call it.</summary>
[SupportedOSPlatform("linux")]
internal static unsafe class Proxy
{
    /// <summary>Sends a request that creates no object.</summary>
    public static void Send(nint proxy, uint opcode, params ReadOnlySpan<WlArgument> args)
    {
        fixed (WlArgument* p = args)
        {
            // SAFETY: p holds one wl_argument per signature argument, alive for the call; libwayland copies them.
            Wl.wl_proxy_marshal_array_flags(proxy, opcode, null, Wl.wl_proxy_get_version(proxy), 0, p);
        }
    }

    /// <summary>Sends a request whose <c>new_id</c> argument creates a <paramref name="iface"/> object at the parent's version.</summary>
    public static nint Create(nint proxy, uint opcode, WlInterface* iface, params ReadOnlySpan<WlArgument> args) =>
        CreateVersioned(proxy, opcode, iface, Wl.wl_proxy_get_version(proxy), args);

    public static nint CreateVersioned(nint proxy, uint opcode, WlInterface* iface, uint version, params ReadOnlySpan<WlArgument> args)
    {
        fixed (WlArgument* p = args)
        {
            // SAFETY: as in Send; the new proxy is returned (null on allocation failure, checked by callers).
            nint created = Wl.wl_proxy_marshal_array_flags(proxy, opcode, iface, version, 0, p);
            if (created == 0)
            {
                throw new InvalidOperationException($"Creating a {Protocol.Name(iface)} failed.");
            }
            return created;
        }
    }

    /// <summary>Sends a destructor request and destroys the proxy.</summary>
    public static void Destroy(nint proxy, uint opcode)
    {
        if (proxy != 0)
        {
            // SAFETY: the destructor takes no arguments; MarshalFlagDestroy frees the proxy after sending.
            Wl.wl_proxy_marshal_array_flags(proxy, opcode, null, Wl.wl_proxy_get_version(proxy), Wl.MarshalFlagDestroy, null);
        }
    }

    /// <summary>Sends a request with one string argument followed by <paramref name="rest"/>.</summary>
    public static void SendString(nint proxy, uint opcode, string value, params ReadOnlySpan<WlArgument> rest)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value + "\0");
        fixed (byte* s = bytes)
        {
            Span<WlArgument> args = stackalloc WlArgument[1 + rest.Length];
            args[0] = WlArgument.Ptr((nint)s);
            rest.CopyTo(args[1..]);
            Send(proxy, opcode, args);
        }
    }

    public static void AddListener(nint proxy, nint* listener, GCHandle data)
    {
        // SAFETY: listener is a never-freed table of function pointers covering every event of the bound
        // version; data is a GCHandle that the owner frees only after destroying the proxy.
        if (Wl.wl_proxy_add_listener(proxy, listener, GCHandle.ToIntPtr(data)) != 0)
        {
            throw new InvalidOperationException("wl_proxy_add_listener failed: the proxy already has a listener.");
        }
    }

    /// <summary>Converts <c>wl_fixed_t</c> (24.8) to a double.</summary>
    public static double FromFixed(int value) => value / 256.0;

    public static string? String(byte* value) => value == null ? null : Marshal.PtrToStringUTF8((nint)value);
}
