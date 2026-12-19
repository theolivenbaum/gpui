using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gpui.Platform.Linux.Wayland;

/// <summary>
/// Listener tables (arrays of C function pointers, one per event opcode) and the
/// <c>[UnmanagedCallersOnly]</c> entry points libwayland calls from <c>wl_display_dispatch_pending</c>.
/// Each entry point recovers its managed owner from the proxy's user data (a <see cref="GCHandle"/>)
/// and forwards to a handler there. Handlers only record protocol state and queue work; GPUI's
/// callbacks run later, from the event loop, after dispatch returns.
/// </summary>
/// <remarks>
/// Exceptions can't unwind through libwayland, so they are captured here and rethrown by the
/// event loop once dispatch returns (<see cref="RethrowCaptured"/>).
/// </remarks>
[SupportedOSPlatform("linux")]
internal static unsafe class Listeners
{
    [ThreadStatic] private static ExceptionDispatchInfo? s_captured;

    public static void RethrowCaptured()
    {
        ExceptionDispatchInfo? captured = s_captured;
        s_captured = null;
        captured?.Throw();
    }

    private static void Capture(Exception e) => s_captured ??= ExceptionDispatchInfo.Capture(e);

    private static T Target<T>(nint data) where T : class => (T)GCHandle.FromIntPtr(data).Target!;

    private static nint* Table(params ReadOnlySpan<nint> functions)
    {
        var table = (nint*)NativeMemory.Alloc((nuint)(sizeof(nint) * functions.Length));
        for (int i = 0; i < functions.Length; i++)
        {
            table[i] = functions[i];
        }
        return table;
    }

    // ---- wl_registry ---------------------------------------------------------------------

    public static readonly nint* Registry = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, byte*, uint, void>)&RegistryGlobal,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, void>)&RegistryGlobalRemove);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void RegistryGlobal(nint data, nint registry, uint name, byte* iface, uint version)
    {
        try { Target<WaylandPlatform>(data).OnGlobal(name, Proxy.String(iface) ?? "", version); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void RegistryGlobalRemove(nint data, nint registry, uint name)
    {
        try { Target<WaylandPlatform>(data).OnGlobalRemove(name); }
        catch (Exception e) { Capture(e); }
    }

    // ---- wl_callback (frame callbacks) ---------------------------------------------------

    public static readonly nint* FrameCallback = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, void>)&FrameDone);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void FrameDone(nint data, nint callback, uint time)
    {
        try { Target<WaylandWindow>(data).OnFrameDone(callback, time); }
        catch (Exception e) { Capture(e); }
    }

    // ---- wl_shm / wl_buffer --------------------------------------------------------------

    public static readonly nint* Shm = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, void>)&ShmFormat);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ShmFormat(nint data, nint shm, uint format)
    {
    }

    public static readonly nint* Buffer = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&BufferRelease);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void BufferRelease(nint data, nint buffer)
    {
        try { Target<ShmBuffer>(data).Busy = false; }
        catch (Exception e) { Capture(e); }
    }

    // ---- wl_surface ----------------------------------------------------------------------

    public static readonly nint* Surface = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, void>)&SurfaceEnter,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, void>)&SurfaceLeave,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, int, void>)&SurfacePreferredBufferScale,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, void>)&SurfacePreferredBufferTransform);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void SurfaceEnter(nint data, nint surface, nint output)
    {
        try { Target<WaylandWindow>(data).OnSurfaceEnter(output); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void SurfaceLeave(nint data, nint surface, nint output)
    {
        try { Target<WaylandWindow>(data).OnSurfaceLeave(output); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void SurfacePreferredBufferScale(nint data, nint surface, int scale)
    {
        try { Target<WaylandWindow>(data).OnPreferredBufferScale(scale); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void SurfacePreferredBufferTransform(nint data, nint surface, uint transform)
    {
    }

    // ---- xdg_wm_base / xdg_surface / xdg_toplevel ----------------------------------------

    public static readonly nint* XdgWmBase = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, void>)&WmBasePing);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void WmBasePing(nint data, nint wmBase, uint serial)
    {
        try { Proxy.Send(wmBase, Op.XdgWmBasePong, WlArgument.UInt(serial)); }
        catch (Exception e) { Capture(e); }
    }

    public static readonly nint* XdgSurface = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, void>)&XdgSurfaceConfigure);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void XdgSurfaceConfigure(nint data, nint xdgSurface, uint serial)
    {
        try { Target<WaylandWindow>(data).OnXdgSurfaceConfigure(serial); }
        catch (Exception e) { Capture(e); }
    }

    public static readonly nint* XdgToplevel = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, int, int, WlArray*, void>)&ToplevelConfigure,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&ToplevelClose,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, int, int, void>)&ToplevelConfigureBounds,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, WlArray*, void>)&ToplevelWmCapabilities);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ToplevelConfigure(nint data, nint toplevel, int width, int height, WlArray* states)
    {
        try
        {
            ReadOnlySpan<uint> stateSpan = states == null || states->Data == null
                ? []
                : new ReadOnlySpan<uint>(states->Data, (int)(states->Size / sizeof(uint)));
            Target<WaylandWindow>(data).OnToplevelConfigure(width, height, stateSpan);
        }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ToplevelClose(nint data, nint toplevel)
    {
        try { Target<WaylandWindow>(data).OnToplevelClose(); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ToplevelConfigureBounds(nint data, nint toplevel, int width, int height)
    {
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ToplevelWmCapabilities(nint data, nint toplevel, WlArray* capabilities)
    {
    }

    // ---- xdg_popup ---------------------------------------------------------------------------

    public static readonly nint* XdgPopup = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, int, int, int, int, void>)&PopupConfigure,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&PopupDone,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, void>)&PopupRepositioned);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PopupConfigure(nint data, nint popup, int x, int y, int width, int height)
    {
        try { Target<WaylandWindow>(data).OnPopupConfigure(x, y, width, height); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PopupDone(nint data, nint popup)
    {
        try { Target<WaylandWindow>(data).OnPopupDone(); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PopupRepositioned(nint data, nint popup, uint token)
    {
    }

    // ---- zwlr_layer_surface_v1 ------------------------------------------------------------

    public static readonly nint* LayerSurface = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, uint, uint, void>)&LayerSurfaceConfigure,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&LayerSurfaceClosed);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void LayerSurfaceConfigure(nint data, nint layerSurface, uint serial, uint width, uint height)
    {
        try { Target<WaylandWindow>(data).OnLayerSurfaceConfigure(serial, width, height); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void LayerSurfaceClosed(nint data, nint layerSurface)
    {
        try { Target<WaylandWindow>(data).OnLayerSurfaceClosed(); }
        catch (Exception e) { Capture(e); }
    }

    // ---- zxdg_toplevel_decoration_v1 / wp_fractional_scale_v1 ----------------------------

    public static readonly nint* ToplevelDecoration = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, void>)&DecorationConfigure);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void DecorationConfigure(nint data, nint decoration, uint mode)
    {
        try { Target<WaylandWindow>(data).OnDecorationConfigure(mode); }
        catch (Exception e) { Capture(e); }
    }

    public static readonly nint* FractionalScale = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, void>)&FractionalPreferredScale);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void FractionalPreferredScale(nint data, nint fractional, uint scale120)
    {
        try { Target<WaylandWindow>(data).OnFractionalScale(scale120); }
        catch (Exception e) { Capture(e); }
    }

    // ---- wl_output -----------------------------------------------------------------------

    public static readonly nint* Output = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, int, int, int, int, int, byte*, byte*, int, void>)&OutputGeometry,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, int, int, int, void>)&OutputMode,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&OutputDone,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, int, void>)&OutputScale,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, byte*, void>)&OutputName,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, byte*, void>)&OutputDescription);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OutputGeometry(nint data, nint output, int x, int y, int physicalWidth, int physicalHeight, int subpixel, byte* make, byte* model, int transform)
    {
        try { Target<WaylandOutput>(data).OnGeometry(x, y, subpixel, transform); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OutputMode(nint data, nint output, uint flags, int width, int height, int refresh)
    {
        try { Target<WaylandOutput>(data).OnMode(flags, width, height, refresh); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OutputDone(nint data, nint output)
    {
        try { Target<WaylandOutput>(data).OnDone(); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OutputScale(nint data, nint output, int factor)
    {
        try { Target<WaylandOutput>(data).OnScale(factor); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OutputName(nint data, nint output, byte* name)
    {
        try { Target<WaylandOutput>(data).Name = Proxy.String(name); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OutputDescription(nint data, nint output, byte* description)
    {
    }

    // ---- wl_seat / wl_pointer / wl_keyboard ----------------------------------------------

    public static readonly nint* Seat = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, void>)&SeatCapabilities,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, byte*, void>)&SeatName);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void SeatCapabilities(nint data, nint seat, uint capabilities)
    {
        try { Target<WaylandPlatform>(data).OnSeatCapabilities(capabilities); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void SeatName(nint data, nint seat, byte* name)
    {
    }

    public static readonly nint* Pointer = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, nint, int, int, void>)&PointerEnter,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, nint, void>)&PointerLeave,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, int, int, void>)&PointerMotion,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, uint, uint, uint, void>)&PointerButton,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, uint, int, void>)&PointerAxis,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&PointerFrame,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, void>)&PointerAxisSource,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, uint, void>)&PointerAxisStop,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, int, void>)&PointerAxisDiscrete);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PointerEnter(nint data, nint pointer, uint serial, nint surface, int x, int y)
    {
        try { Target<WaylandPlatform>(data).OnPointerEnter(serial, surface, Proxy.FromFixed(x), Proxy.FromFixed(y)); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PointerLeave(nint data, nint pointer, uint serial, nint surface)
    {
        try { Target<WaylandPlatform>(data).OnPointerLeave(serial, surface); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PointerMotion(nint data, nint pointer, uint time, int x, int y)
    {
        try { Target<WaylandPlatform>(data).OnPointerMotion(time, Proxy.FromFixed(x), Proxy.FromFixed(y)); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PointerButton(nint data, nint pointer, uint serial, uint time, uint button, uint state)
    {
        try { Target<WaylandPlatform>(data).OnPointerButton(serial, time, button, state); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PointerAxis(nint data, nint pointer, uint time, uint axis, int value)
    {
        try { Target<WaylandPlatform>(data).OnPointerAxis(time, axis, Proxy.FromFixed(value)); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PointerFrame(nint data, nint pointer)
    {
        try { Target<WaylandPlatform>(data).OnPointerFrame(); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PointerAxisSource(nint data, nint pointer, uint source)
    {
        try { Target<WaylandPlatform>(data).OnPointerAxisSource(source); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PointerAxisStop(nint data, nint pointer, uint time, uint axis)
    {
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PointerAxisDiscrete(nint data, nint pointer, uint axis, int discrete)
    {
        try { Target<WaylandPlatform>(data).OnPointerAxisDiscrete(axis, discrete); }
        catch (Exception e) { Capture(e); }
    }

    public static readonly nint* Keyboard = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, int, uint, void>)&KeyboardKeymap,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, nint, WlArray*, void>)&KeyboardEnter,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, nint, void>)&KeyboardLeave,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, uint, uint, uint, void>)&KeyboardKey,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, uint, uint, uint, uint, void>)&KeyboardModifiers,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, int, int, void>)&KeyboardRepeatInfo);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void KeyboardKeymap(nint data, nint keyboard, uint format, int fd, uint size)
    {
        try { Target<WaylandPlatform>(data).OnKeymap(format, fd, size); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void KeyboardEnter(nint data, nint keyboard, uint serial, nint surface, WlArray* keys)
    {
        try { Target<WaylandPlatform>(data).OnKeyboardEnter(serial, surface); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void KeyboardLeave(nint data, nint keyboard, uint serial, nint surface)
    {
        try { Target<WaylandPlatform>(data).OnKeyboardLeave(serial, surface); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void KeyboardKey(nint data, nint keyboard, uint serial, uint time, uint key, uint state)
    {
        try { Target<WaylandPlatform>(data).OnKey(serial, time, key, state); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void KeyboardModifiers(nint data, nint keyboard, uint serial, uint depressed, uint latched, uint locked, uint group)
    {
        try { Target<WaylandPlatform>(data).OnModifiers(serial, depressed, latched, locked, group); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void KeyboardRepeatInfo(nint data, nint keyboard, int rate, int delay)
    {
        try { Target<WaylandPlatform>(data).OnRepeatInfo(rate, delay); }
        catch (Exception e) { Capture(e); }
    }

    // ---- wl_data_device / wl_data_offer / wl_data_source ---------------------------------

    public static readonly nint* DataDevice = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, void>)&DataDeviceDataOffer,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, nint, int, int, nint, void>)&DataDeviceEnter,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&DataDeviceLeave,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, int, int, void>)&DataDeviceMotion,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&DataDeviceDrop,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, void>)&DataDeviceSelection);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void DataDeviceDataOffer(nint data, nint device, nint offer)
    {
        try { Target<WaylandPlatform>(data).Clipboard.OnDataOffer(offer); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void DataDeviceEnter(nint data, nint device, uint serial, nint surface, int x, int y, nint offer)
    {
        try { Target<WaylandPlatform>(data).Clipboard.OnDragEnter(serial, surface, Proxy.FromFixed(x), Proxy.FromFixed(y), offer); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void DataDeviceLeave(nint data, nint device)
    {
        try { Target<WaylandPlatform>(data).Clipboard.OnDragLeave(); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void DataDeviceMotion(nint data, nint device, uint time, int x, int y)
    {
        try { Target<WaylandPlatform>(data).Clipboard.OnDragMotion(Proxy.FromFixed(x), Proxy.FromFixed(y)); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void DataDeviceDrop(nint data, nint device)
    {
        try { Target<WaylandPlatform>(data).Clipboard.OnDragDrop(); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void DataDeviceSelection(nint data, nint device, nint offer)
    {
        try { Target<WaylandPlatform>(data).Clipboard.OnSelection(WaylandSelection.Clipboard, offer); }
        catch (Exception e) { Capture(e); }
    }

    public static readonly nint* DataOffer = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, byte*, void>)&DataOfferOffer,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, void>)&DataOfferSourceActions,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, void>)&DataOfferAction);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void DataOfferOffer(nint data, nint offer, byte* mimeType)
    {
        try { Target<WaylandPlatform>(data).Clipboard.OnOfferMimeType(offer, Proxy.String(mimeType) ?? ""); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void DataOfferSourceActions(nint data, nint offer, uint actions)
    {
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void DataOfferAction(nint data, nint offer, uint action)
    {
    }

    public static readonly nint* DataSource = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, byte*, void>)&DataSourceTarget,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, byte*, int, void>)&DataSourceSend,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&DataSourceCancelled,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&DataSourceDndDropPerformed,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&DataSourceDndFinished,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, void>)&DataSourceAction);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void DataSourceTarget(nint data, nint source, byte* mimeType)
    {
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void DataSourceSend(nint data, nint source, byte* mimeType, int fd)
    {
        try { Target<WaylandPlatform>(data).Clipboard.OnSourceSend(source, Proxy.String(mimeType) ?? "", fd); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void DataSourceCancelled(nint data, nint source)
    {
        try { Target<WaylandPlatform>(data).Clipboard.OnSourceCancelled(WaylandSelection.Clipboard, source); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void DataSourceDndDropPerformed(nint data, nint source)
    {
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void DataSourceDndFinished(nint data, nint source)
    {
        try { Target<WaylandPlatform>(data).Clipboard.OnDragSourceDone(source); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void DataSourceAction(nint data, nint source, uint action)
    {
    }

    // ---- zwp_primary_selection_device_v1 / offer / source --------------------------------

    public static readonly nint* PrimarySelectionDevice = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, void>)&PrimaryDeviceDataOffer,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, void>)&PrimaryDeviceSelection);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PrimaryDeviceDataOffer(nint data, nint device, nint offer)
    {
        try { Target<WaylandPlatform>(data).Clipboard.OnPrimaryOffer(offer); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PrimaryDeviceSelection(nint data, nint device, nint offer)
    {
        try { Target<WaylandPlatform>(data).Clipboard.OnSelection(WaylandSelection.Primary, offer); }
        catch (Exception e) { Capture(e); }
    }

    public static readonly nint* PrimarySelectionOffer = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, byte*, void>)&DataOfferOffer);

    public static readonly nint* PrimarySelectionSource = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, byte*, int, void>)&DataSourceSend,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&PrimarySourceCancelled);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PrimarySourceCancelled(nint data, nint source)
    {
        try { Target<WaylandPlatform>(data).Clipboard.OnSourceCancelled(WaylandSelection.Primary, source); }
        catch (Exception e) { Capture(e); }
    }

    // ---- xdg_activation_token_v1 ---------------------------------------------------------

    public static readonly nint* ActivationToken = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, byte*, void>)&ActivationTokenDone);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ActivationTokenDone(nint data, nint token, byte* value)
    {
        try { Target<IActivationTokenTarget>(data).OnActivationTokenDone(token, Proxy.String(value) ?? ""); }
        catch (Exception e) { Capture(e); }
    }

    // ---- zwp_text_input_v3 ---------------------------------------------------------------

    public static readonly nint* TextInput = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, void>)&TextInputEnter,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, void>)&TextInputLeave,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, byte*, int, int, void>)&TextInputPreeditString,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, byte*, void>)&TextInputCommitString,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, uint, void>)&TextInputDeleteSurroundingText,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, void>)&TextInputDone);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void TextInputEnter(nint data, nint textInput, nint surface)
    {
        try { Target<WaylandPlatform>(data).OnTextInputEnter(surface); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void TextInputLeave(nint data, nint textInput, nint surface)
    {
        try { Target<WaylandPlatform>(data).OnTextInputLeave(surface); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void TextInputPreeditString(nint data, nint textInput, byte* text, int cursorBegin, int cursorEnd)
    {
        try { Target<WaylandPlatform>(data).OnTextInputPreedit(Proxy.String(text), cursorBegin, cursorEnd); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void TextInputCommitString(nint data, nint textInput, byte* text)
    {
        try { Target<WaylandPlatform>(data).OnTextInputCommit(Proxy.String(text)); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void TextInputDeleteSurroundingText(nint data, nint textInput, uint before, uint after)
    {
        try { Target<WaylandPlatform>(data).OnTextInputDeleteSurrounding(before, after); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void TextInputDone(nint data, nint textInput, uint serial)
    {
        try { Target<WaylandPlatform>(data).OnTextInputDone(serial); }
        catch (Exception e) { Capture(e); }
    }

    // ---- ext_background_effect_manager_v1 ------------------------------------------------

    public static readonly nint* BackgroundEffectManager = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, void>)&BackgroundEffectCapabilities);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void BackgroundEffectCapabilities(nint data, nint manager, uint capabilities)
    {
        try { Target<WaylandPlatform>(data).BackgroundEffectCapabilities = capabilities; }
        catch (Exception e) { Capture(e); }
    }

    // ---- zxdg_exported_v2 (xdg-foreign) -------------------------------------------------------

    public static readonly nint* XdgExported = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, byte*, void>)&XdgExportedHandle);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void XdgExportedHandle(nint data, nint exported, byte* handle)
    {
        try { Target<WaylandWindow>(data).OnExportedHandle(Proxy.String(handle) ?? ""); }
        catch (Exception e) { Capture(e); }
    }

    // ---- zwp_pointer_gesture_pinch_v1 ---------------------------------------------------------

    public static readonly nint* PointerGesturePinch = Table(
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, uint, nint, uint, void>)&PinchBegin,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, int, int, int, int, void>)&PinchUpdate,
        (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, uint, int, void>)&PinchEnd);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PinchBegin(nint data, nint pinch, uint serial, uint time, nint surface, uint fingers)
    {
        try { Target<WaylandPlatform>(data).OnPinch(TouchPhase.Started, 1); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PinchUpdate(nint data, nint pinch, uint time, int dx, int dy, int scale, int rotation)
    {
        try { Target<WaylandPlatform>(data).OnPinch(TouchPhase.Moved, scale / 256.0); }
        catch (Exception e) { Capture(e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PinchEnd(nint data, nint pinch, uint serial, uint time, int cancelled)
    {
        try { Target<WaylandPlatform>(data).OnPinch(TouchPhase.Ended, 1); }
        catch (Exception e) { Capture(e); }
    }
}
