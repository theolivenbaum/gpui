using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Gpui.Platform.Linux.Wayland;

/// <summary>
/// The <c>wl_interface</c>/<c>wl_message</c> tables for every protocol object the backend uses,
/// built in unmanaged memory the way wayland-scanner's generated C does. libwayland reads them to
/// marshal requests and demarshal events, and keeps pointers to them in every proxy, so they are
/// allocated once and never freed.
/// </summary>
/// <remarks>
/// Event lists must be complete up to the highest version we bind: libwayland rejects an event
/// whose opcode is past <c>event_count</c>, and listener tables are indexed by opcode. Signatures
/// carry wayland-scanner's "since" prefix (<c>"6i"</c>) so libwayland validates versions.
/// </remarks>
[SupportedOSPlatform("linux")]
internal static unsafe class Protocol
{
    // Core (wayland.xml 1.22).
    public static readonly WlInterface* Display = Alloc();
    public static readonly WlInterface* Registry = Alloc();
    public static readonly WlInterface* Callback = Alloc();
    public static readonly WlInterface* Compositor = Alloc();
    public static readonly WlInterface* Surface = Alloc();
    public static readonly WlInterface* Region = Alloc();
    public static readonly WlInterface* Shm = Alloc();
    public static readonly WlInterface* ShmPool = Alloc();
    public static readonly WlInterface* Buffer = Alloc();
    public static readonly WlInterface* Seat = Alloc();
    public static readonly WlInterface* Pointer = Alloc();
    public static readonly WlInterface* Keyboard = Alloc();
    public static readonly WlInterface* Touch = Alloc();
    public static readonly WlInterface* Output = Alloc();
    public static readonly WlInterface* DataDeviceManager = Alloc();
    public static readonly WlInterface* DataSource = Alloc();
    public static readonly WlInterface* DataDevice = Alloc();
    public static readonly WlInterface* DataOffer = Alloc();

    // xdg-shell (stable).
    public static readonly WlInterface* XdgWmBase = Alloc();
    public static readonly WlInterface* XdgPositioner = Alloc();
    public static readonly WlInterface* XdgSurface = Alloc();
    public static readonly WlInterface* XdgToplevel = Alloc();
    public static readonly WlInterface* XdgPopup = Alloc();

    // xdg-decoration-unstable-v1, viewporter, fractional-scale-v1.
    public static readonly WlInterface* DecorationManager = Alloc();
    public static readonly WlInterface* ToplevelDecoration = Alloc();
    public static readonly WlInterface* Viewporter = Alloc();
    public static readonly WlInterface* Viewport = Alloc();
    public static readonly WlInterface* FractionalScaleManager = Alloc();
    public static readonly WlInterface* FractionalScale = Alloc();

    // primary-selection-unstable-v1, xdg-activation-v1, text-input-unstable-v3, cursor-shape-v1,
    // KDE blur, ext-background-effect-v1.
    public static readonly WlInterface* PrimarySelectionDeviceManager = Alloc();
    public static readonly WlInterface* PrimarySelectionDevice = Alloc();
    public static readonly WlInterface* PrimarySelectionOffer = Alloc();
    public static readonly WlInterface* PrimarySelectionSource = Alloc();
    public static readonly WlInterface* Activation = Alloc();
    public static readonly WlInterface* ActivationToken = Alloc();
    public static readonly WlInterface* TextInputManager = Alloc();
    public static readonly WlInterface* TextInput = Alloc();
    public static readonly WlInterface* CursorShapeManager = Alloc();
    public static readonly WlInterface* CursorShapeDevice = Alloc();
    public static readonly WlInterface* KdeBlurManager = Alloc();
    public static readonly WlInterface* KdeBlur = Alloc();
    public static readonly WlInterface* BackgroundEffectManager = Alloc();
    public static readonly WlInterface* BackgroundEffectSurface = Alloc();

    // xdg-system-bell-v1, xdg-foreign-unstable-v2, pointer-gestures-unstable-v1.
    public static readonly WlInterface* SystemBell = Alloc();
    public static readonly WlInterface* XdgExporter = Alloc();
    public static readonly WlInterface* XdgExported = Alloc();
    public static readonly WlInterface* PointerGestures = Alloc();
    public static readonly WlInterface* PointerGesturePinch = Alloc();

    // xdg-dialog-v1.
    public static readonly WlInterface* WmDialog = Alloc();
    public static readonly WlInterface* Dialog = Alloc();

    // wlr-layer-shell-unstable-v1.
    public static readonly WlInterface* LayerShell = Alloc();
    public static readonly WlInterface* LayerSurface = Alloc();

    /// <summary>Highest versions the tables describe; we bind <c>min(advertised, this)</c>.</summary>
    public const uint CompositorVersion = 6, ShmVersion = 1, SeatVersion = 5, OutputVersion = 4,
        DataDeviceManagerVersion = 3, XdgWmBaseVersion = 6, DecorationManagerVersion = 1, ViewporterVersion = 1,
        FractionalScaleManagerVersion = 1, PrimarySelectionDeviceManagerVersion = 1, ActivationVersion = 1,
        TextInputManagerVersion = 1, CursorShapeManagerVersion = 1, KdeBlurManagerVersion = 1, BackgroundEffectManagerVersion = 1,
        SystemBellVersion = 1, XdgExporterVersion = 1, PointerGesturesVersion = 1, LayerShellVersion = 5,
        WmDialogVersion = 1;

    static Protocol()
    {
        WlInterface* n = null;

        Define(Display, "wl_display", 1,
            [M("sync", "n", Callback), M("get_registry", "n", Registry)],
            [M("error", "ous"), M("delete_id", "u")]);
        Define(Registry, "wl_registry", 1,
            [M("bind", "usun")],
            [M("global", "usu"), M("global_remove", "u")]);
        Define(Callback, "wl_callback", 1, [], [M("done", "u")]);
        Define(Compositor, "wl_compositor", 6,
            [M("create_surface", "n", Surface), M("create_region", "n", Region)], []);
        Define(Surface, "wl_surface", 6,
            [
                M("destroy", ""), M("attach", "?oii", Buffer, n, n), M("damage", "iiii"), M("frame", "n", Callback),
                M("set_opaque_region", "?o", Region), M("set_input_region", "?o", Region), M("commit", ""),
                M("set_buffer_transform", "2i"), M("set_buffer_scale", "3i"), M("damage_buffer", "4iiii"), M("offset", "5ii"),
            ],
            [M("enter", "o", Output), M("leave", "o", Output), M("preferred_buffer_scale", "6i"), M("preferred_buffer_transform", "6u")]);
        Define(Region, "wl_region", 1, [M("destroy", ""), M("add", "iiii"), M("subtract", "iiii")], []);
        Define(Shm, "wl_shm", 1, [M("create_pool", "nhi", ShmPool, n, n)], [M("format", "u")]);
        Define(ShmPool, "wl_shm_pool", 1,
            [M("create_buffer", "niiiiu", Buffer, n, n, n, n, n), M("destroy", ""), M("resize", "i")], []);
        Define(Buffer, "wl_buffer", 1, [M("destroy", "")], [M("release", "")]);
        Define(Seat, "wl_seat", 5,
            [M("get_pointer", "n", Pointer), M("get_keyboard", "n", Keyboard), M("get_touch", "n", Touch), M("release", "5")],
            [M("capabilities", "u"), M("name", "2s")]);
        Define(Pointer, "wl_pointer", 5,
            [M("set_cursor", "u?oii", n, Surface, n, n), M("release", "3")],
            [
                M("enter", "uoff", n, Surface, n, n), M("leave", "uo", n, Surface), M("motion", "uff"), M("button", "uuuu"),
                M("axis", "uuf"), M("frame", "5"), M("axis_source", "5u"), M("axis_stop", "5uu"), M("axis_discrete", "5ui"),
            ]);
        Define(Keyboard, "wl_keyboard", 5,
            [M("release", "3")],
            [
                M("keymap", "uhu"), M("enter", "uoa", n, Surface, n), M("leave", "uo", n, Surface), M("key", "uuuu"),
                M("modifiers", "uuuuu"), M("repeat_info", "4ii"),
            ]);
        Define(Touch, "wl_touch", 5,
            [M("release", "3")],
            [
                M("down", "uuoiff", n, n, Surface, n, n, n), M("up", "uui"), M("motion", "uiff"), M("frame", ""),
                M("cancel", ""),
            ]);
        Define(Output, "wl_output", 4,
            [M("release", "3")],
            [
                M("geometry", "iiiiissi"), M("mode", "uiii"), M("done", "2"), M("scale", "2i"), M("name", "4s"),
                M("description", "4s"),
            ]);
        Define(DataDeviceManager, "wl_data_device_manager", 3,
            [M("create_data_source", "n", DataSource), M("get_data_device", "no", DataDevice, Seat)], []);
        Define(DataSource, "wl_data_source", 3,
            [M("offer", "s"), M("destroy", ""), M("set_actions", "3u")],
            [
                M("target", "?s"), M("send", "sh"), M("cancelled", ""), M("dnd_drop_performed", "3"), M("dnd_finished", "3"),
                M("action", "3u"),
            ]);
        Define(DataDevice, "wl_data_device", 3,
            [M("start_drag", "?oo?ou", DataSource, Surface, Surface, n), M("set_selection", "?ou", DataSource, n), M("release", "2")],
            [
                M("data_offer", "n", DataOffer), M("enter", "uoff?o", n, Surface, n, n, DataOffer), M("leave", ""),
                M("motion", "uff"), M("drop", ""), M("selection", "?o", DataOffer),
            ]);
        Define(DataOffer, "wl_data_offer", 3,
            [M("accept", "u?s"), M("receive", "sh"), M("destroy", ""), M("finish", "3"), M("set_actions", "3uu")],
            [M("offer", "s"), M("source_actions", "3u"), M("action", "3u")]);

        Define(XdgWmBase, "xdg_wm_base", 6,
            [M("destroy", ""), M("create_positioner", "n", XdgPositioner), M("get_xdg_surface", "no", XdgSurface, Surface), M("pong", "u")],
            [M("ping", "u")]);
        Define(XdgPositioner, "xdg_positioner", 6,
            [
                M("destroy", ""), M("set_size", "ii"), M("set_anchor_rect", "iiii"), M("set_anchor", "u"), M("set_gravity", "u"),
                M("set_constraint_adjustment", "u"), M("set_offset", "ii"), M("set_reactive", "3"), M("set_parent_size", "3ii"),
                M("set_parent_configure", "3u"),
            ], []);
        Define(XdgSurface, "xdg_surface", 6,
            [
                M("destroy", ""), M("get_toplevel", "n", XdgToplevel), M("get_popup", "n?oo", XdgPopup, XdgSurface, XdgPositioner),
                M("set_window_geometry", "iiii"), M("ack_configure", "u"),
            ],
            [M("configure", "u")]);
        Define(XdgToplevel, "xdg_toplevel", 6,
            [
                M("destroy", ""), M("set_parent", "?o", XdgToplevel), M("set_title", "s"), M("set_app_id", "s"),
                M("show_window_menu", "ouii", Seat, n, n, n), M("move", "ou", Seat, n), M("resize", "ouu", Seat, n, n),
                M("set_max_size", "ii"), M("set_min_size", "ii"), M("set_maximized", ""), M("unset_maximized", ""),
                M("set_fullscreen", "?o", Output), M("unset_fullscreen", ""), M("set_minimized", ""),
            ],
            [M("configure", "iia"), M("close", ""), M("configure_bounds", "4ii"), M("wm_capabilities", "5a")]);
        Define(XdgPopup, "xdg_popup", 6,
            [M("destroy", ""), M("grab", "ou", Seat, n), M("reposition", "3ou", XdgPositioner, n)],
            [M("configure", "iiii"), M("popup_done", ""), M("repositioned", "3u")]);

        Define(DecorationManager, "zxdg_decoration_manager_v1", 1,
            [M("destroy", ""), M("get_toplevel_decoration", "no", ToplevelDecoration, XdgToplevel)], []);
        Define(ToplevelDecoration, "zxdg_toplevel_decoration_v1", 1,
            [M("destroy", ""), M("set_mode", "u"), M("unset_mode", "")],
            [M("configure", "u")]);
        Define(Viewporter, "wp_viewporter", 1,
            [M("destroy", ""), M("get_viewport", "no", Viewport, Surface)], []);
        Define(Viewport, "wp_viewport", 1,
            [M("destroy", ""), M("set_source", "ffff"), M("set_destination", "ii")], []);
        Define(FractionalScaleManager, "wp_fractional_scale_manager_v1", 1,
            [M("destroy", ""), M("get_fractional_scale", "no", FractionalScale, Surface)], []);
        Define(FractionalScale, "wp_fractional_scale_v1", 1,
            [M("destroy", "")],
            [M("preferred_scale", "u")]);

        Define(PrimarySelectionDeviceManager, "zwp_primary_selection_device_manager_v1", 1,
            [M("create_source", "n", PrimarySelectionSource), M("get_device", "no", PrimarySelectionDevice, Seat), M("destroy", "")], []);
        Define(PrimarySelectionDevice, "zwp_primary_selection_device_v1", 1,
            [M("set_selection", "?ou", PrimarySelectionSource, n), M("destroy", "")],
            [M("data_offer", "n", PrimarySelectionOffer), M("selection", "?o", PrimarySelectionOffer)]);
        Define(PrimarySelectionOffer, "zwp_primary_selection_offer_v1", 1,
            [M("receive", "sh"), M("destroy", "")],
            [M("offer", "s")]);
        Define(PrimarySelectionSource, "zwp_primary_selection_source_v1", 1,
            [M("offer", "s"), M("destroy", "")],
            [M("send", "sh"), M("cancelled", "")]);

        Define(Activation, "xdg_activation_v1", 1,
            [M("destroy", ""), M("get_activation_token", "n", ActivationToken), M("activate", "so", n, Surface)], []);
        Define(ActivationToken, "xdg_activation_token_v1", 1,
            [M("set_serial", "uo", n, Seat), M("set_app_id", "s"), M("set_surface", "o", Surface), M("commit", ""), M("destroy", "")],
            [M("done", "s")]);

        Define(TextInputManager, "zwp_text_input_manager_v3", 1,
            [M("destroy", ""), M("get_text_input", "no", TextInput, Seat)], []);
        Define(TextInput, "zwp_text_input_v3", 1,
            [
                M("destroy", ""), M("enable", ""), M("disable", ""), M("set_surrounding_text", "sii"), M("set_text_change_cause", "u"),
                M("set_content_type", "uu"), M("set_cursor_rectangle", "iiii"), M("commit", ""),
            ],
            [
                M("enter", "o", Surface), M("leave", "o", Surface), M("preedit_string", "?sii"), M("commit_string", "?s"),
                M("delete_surrounding_text", "uu"), M("done", "u"),
            ]);

        Define(CursorShapeManager, "wp_cursor_shape_manager_v1", 1,
            [M("destroy", ""), M("get_pointer", "no", CursorShapeDevice, Pointer), M("get_tablet_tool_v2", "no", CursorShapeDevice, n)], []);
        Define(CursorShapeDevice, "wp_cursor_shape_device_v1", 1,
            [M("destroy", ""), M("set_shape", "uu")], []);

        Define(KdeBlurManager, "org_kde_kwin_blur_manager", 1,
            [M("create", "no", KdeBlur, Surface), M("unset", "o", Surface)], []);
        Define(KdeBlur, "org_kde_kwin_blur", 1,
            [M("commit", ""), M("set_region", "?o", Region), M("release", "")], []);
        Define(BackgroundEffectManager, "ext_background_effect_manager_v1", 1,
            [M("destroy", ""), M("get_background_effect", "no", BackgroundEffectSurface, Surface)],
            [M("capabilities", "u")]);
        Define(BackgroundEffectSurface, "ext_background_effect_surface_v1", 1,
            [M("destroy", ""), M("set_blur_region", "?o", Region)], []);

        Define(WmDialog, "xdg_wm_dialog_v1", 1, [M("destroy", ""), M("get_xdg_dialog", "no", Dialog, XdgToplevel)], []);
        Define(Dialog, "xdg_dialog_v1", 1, [M("destroy", ""), M("set_modal", ""), M("unset_modal", "")], []);
        Define(SystemBell, "xdg_system_bell_v1", 1, [M("destroy", ""), M("ring", "?o", Surface)], []);
        Define(XdgExporter, "zxdg_exporter_v2", 1, [M("destroy", ""), M("export_toplevel", "no", XdgExported, Surface)], []);
        Define(XdgExported, "zxdg_exported_v2", 1, [M("destroy", "")], [M("handle", "s")]);
        // Swipe and hold gestures aren't used; their requests are listed (unbound) so opcodes line up.
        Define(PointerGestures, "zwp_pointer_gestures_v1", 1,
            [M("get_swipe_gesture", "no", n, Pointer), M("get_pinch_gesture", "no", PointerGesturePinch, Pointer)], []);
        Define(PointerGesturePinch, "zwp_pointer_gesture_pinch_v1", 1,
            [M("destroy", "")],
            [M("begin", "uuou", n, n, Surface, n), M("update", "uffff"), M("end", "uui")]);

        Define(LayerShell, "zwlr_layer_shell_v1", 5,
            [M("get_layer_surface", "no?ous", LayerSurface, Surface, Output, n, n), M("destroy", "3")], []);
        Define(LayerSurface, "zwlr_layer_surface_v1", 5,
            [
                M("set_size", "uu"), M("set_anchor", "u"), M("set_exclusive_zone", "i"), M("set_margin", "iiii"),
                M("set_keyboard_interactivity", "u"), M("get_popup", "o", XdgPopup), M("ack_configure", "u"), M("destroy", ""),
                M("set_layer", "2u"), M("set_exclusive_edge", "5u"),
            ],
            [M("configure", "uuu"), M("closed", "")]);
    }

    /// <summary>
    /// Builds an interface table outside this class (test clients implement protocols the
    /// backend only consumes, such as an input method). <paramref name="methods"/> and
    /// <paramref name="events"/> are <c>(name, signature, argument interfaces)</c>.
    /// </summary>
    internal static WlInterface* DefineExternal(string name, int version,
        ReadOnlySpan<(string Name, string Signature, nint[] Types)> methods,
        ReadOnlySpan<(string Name, string Signature, nint[] Types)> events)
    {
        static MessageSpec[] Specs(ReadOnlySpan<(string Name, string Signature, nint[] Types)> specs)
        {
            var result = new MessageSpec[specs.Length];
            for (int i = 0; i < specs.Length; i++)
            {
                var types = new WlInterface*[specs[i].Types.Length];
                for (int t = 0; t < types.Length; t++)
                {
                    types[t] = (WlInterface*)specs[i].Types[t];
                }
                result[i] = M(specs[i].Name, specs[i].Signature, types);
            }
            return result;
        }
        WlInterface* iface = Alloc();
        Define(iface, name, version, Specs(methods), Specs(events));
        return iface;
    }

    private readonly record struct MessageSpec(string Name, string Signature, nint[] Types);

    private static MessageSpec M(string name, string signature, params WlInterface*[] types)
    {
        int argCount = signature.Count(c => c is not ('?' or (>= '0' and <= '9')));
        if (types.Length != 0 && types.Length != argCount)
        {
            throw new InvalidOperationException($"{name}: {types.Length} types for signature '{signature}'.");
        }
        var typePointers = new nint[argCount];
        for (int i = 0; i < types.Length; i++)
        {
            typePointers[i] = (nint)types[i];
        }
        return new MessageSpec(name, signature, typePointers);
    }

    private static WlInterface* Alloc() => (WlInterface*)NativeMemory.AllocZeroed((nuint)sizeof(WlInterface));

    private static void Define(WlInterface* iface, string name, int version, MessageSpec[] methods, MessageSpec[] events)
    {
        iface->Name = NativeString(name);
        iface->Version = version;
        iface->MethodCount = methods.Length;
        iface->Methods = Messages(methods);
        iface->EventCount = events.Length;
        iface->Events = Messages(events);
    }

    private static WlMessage* Messages(MessageSpec[] specs)
    {
        if (specs.Length == 0)
        {
            return null;
        }
        var messages = (WlMessage*)NativeMemory.AllocZeroed((nuint)(sizeof(WlMessage) * specs.Length));
        for (int i = 0; i < specs.Length; i++)
        {
            MessageSpec spec = specs[i];
            messages[i].Name = NativeString(spec.Name);
            messages[i].Signature = NativeString(spec.Signature);
            // libwayland indexes types by argument; an argument-less message still needs a valid pointer.
            var types = (WlInterface**)NativeMemory.AllocZeroed((nuint)(sizeof(nint) * Math.Max(1, spec.Types.Length)));
            for (int t = 0; t < spec.Types.Length; t++)
            {
                types[t] = (WlInterface*)spec.Types[t];
            }
            messages[i].Types = types;
        }
        return messages;
    }

    /// <summary>A NUL-terminated UTF-8 copy in native memory that is never freed.</summary>
    private static byte* NativeString(string value)
    {
        int length = Encoding.UTF8.GetByteCount(value);
        var buffer = (byte*)NativeMemory.Alloc((nuint)(length + 1));
        Encoding.UTF8.GetBytes(value, new Span<byte>(buffer, length));
        buffer[length] = 0;
        return buffer;
    }

    public static string Name(WlInterface* iface) => Marshal.PtrToStringUTF8((nint)iface->Name) ?? "";
}

/// <summary>Request opcodes, in protocol order.</summary>
internal static class Op
{
    public const uint DisplaySync = 0, DisplayGetRegistry = 1;
    public const uint RegistryBind = 0;
    public const uint CompositorCreateSurface = 0;
    public const uint SurfaceDestroy = 0, SurfaceAttach = 1, SurfaceDamage = 2, SurfaceFrame = 3, SurfaceSetOpaqueRegion = 4,
        SurfaceSetInputRegion = 5, SurfaceCommit = 6, SurfaceSetBufferTransform = 7, SurfaceSetBufferScale = 8, SurfaceDamageBuffer = 9;
    public const uint ShmCreatePool = 0;
    public const uint ShmPoolCreateBuffer = 0, ShmPoolDestroy = 1;
    public const uint BufferDestroy = 0;
    public const uint SeatGetPointer = 0, SeatGetKeyboard = 1, SeatRelease = 3;
    public const uint PointerSetCursor = 0, PointerRelease = 1;
    public const uint KeyboardRelease = 0;
    public const uint OutputRelease = 0;
    public const uint DataDeviceManagerCreateDataSource = 0, DataDeviceManagerGetDataDevice = 1;
    public const uint DataSourceOffer = 0, DataSourceDestroy = 1;
    public const uint DataDeviceSetSelection = 1, DataDeviceRelease = 2;
    public const uint DataOfferReceive = 1, DataOfferDestroy = 2;
    public const uint XdgWmBaseDestroy = 0, XdgWmBaseCreatePositioner = 1, XdgWmBaseGetXdgSurface = 2, XdgWmBasePong = 3;
    public const uint XdgSurfaceDestroy = 0, XdgSurfaceGetToplevel = 1, XdgSurfaceGetPopup = 2, XdgSurfaceSetWindowGeometry = 3, XdgSurfaceAckConfigure = 4;
    public const uint XdgPositionerDestroy = 0, XdgPositionerSetSize = 1, XdgPositionerSetAnchorRect = 2, XdgPositionerSetAnchor = 3,
        XdgPositionerSetGravity = 4, XdgPositionerSetConstraintAdjustment = 5, XdgPositionerSetOffset = 6;
    public const uint XdgPopupDestroy = 0, XdgPopupGrab = 1, XdgPopupReposition = 2;
    public const uint WmDialogDestroy = 0, WmDialogGetXdgDialog = 1;
    public const uint DialogDestroy = 0, DialogSetModal = 1;
    public const uint XdgToplevelDestroy = 0, XdgToplevelSetParent = 1, XdgToplevelSetTitle = 2, XdgToplevelSetAppId = 3, XdgToplevelShowWindowMenu = 4, XdgToplevelMove = 5, XdgToplevelResize = 6, XdgToplevelSetMaxSize = 7,
        XdgToplevelSetMinSize = 8, XdgToplevelSetMaximized = 9, XdgToplevelUnsetMaximized = 10, XdgToplevelSetFullscreen = 11,
        XdgToplevelUnsetFullscreen = 12, XdgToplevelSetMinimized = 13;
    public const uint DecorationManagerGetToplevelDecoration = 1;
    public const uint ToplevelDecorationDestroy = 0, ToplevelDecorationSetMode = 1;
    public const uint ViewporterGetViewport = 1;
    public const uint ViewportDestroy = 0, ViewportSetDestination = 2;
    public const uint FractionalScaleManagerGetFractionalScale = 1;
    public const uint FractionalScaleDestroy = 0;
    public const uint PrimarySelectionDeviceManagerCreateSource = 0, PrimarySelectionDeviceManagerGetDevice = 1, PrimarySelectionDeviceManagerDestroy = 2;
    public const uint PrimarySelectionDeviceSetSelection = 0, PrimarySelectionDeviceDestroy = 1;
    public const uint PrimarySelectionOfferReceive = 0, PrimarySelectionOfferDestroy = 1;
    public const uint PrimarySelectionSourceOffer = 0, PrimarySelectionSourceDestroy = 1;
    public const uint ActivationDestroy = 0, ActivationGetActivationToken = 1, ActivationActivate = 2;
    public const uint ActivationTokenSetSerial = 0, ActivationTokenSetAppId = 1, ActivationTokenSetSurface = 2, ActivationTokenCommit = 3,
        ActivationTokenDestroy = 4;
    public const uint TextInputManagerDestroy = 0, TextInputManagerGetTextInput = 1;
    public const uint TextInputDestroy = 0, TextInputEnable = 1, TextInputDisable = 2, TextInputSetSurroundingText = 3,
        TextInputSetTextChangeCause = 4, TextInputSetContentType = 5, TextInputSetCursorRectangle = 6, TextInputCommit = 7;
    public const uint CursorShapeManagerDestroy = 0, CursorShapeManagerGetPointer = 1;
    public const uint CursorShapeDeviceDestroy = 0, CursorShapeDeviceSetShape = 1;
    public const uint KdeBlurManagerCreate = 0, KdeBlurManagerUnset = 1;
    public const uint KdeBlurCommit = 0, KdeBlurSetRegion = 1, KdeBlurRelease = 2;
    public const uint BackgroundEffectManagerDestroy = 0, BackgroundEffectManagerGetBackgroundEffect = 1;
    public const uint BackgroundEffectSurfaceDestroy = 0, BackgroundEffectSurfaceSetBlurRegion = 1;
    public const uint RegionDestroy = 0, RegionAdd = 1;
    public const uint SystemBellDestroy = 0, SystemBellRing = 1;
    public const uint XdgExporterDestroy = 0, XdgExporterExportToplevel = 1;
    public const uint XdgExportedDestroy = 0;
    public const uint PointerGesturesGetPinchGesture = 1;
    public const uint PointerGesturePinchDestroy = 0;
    public const uint LayerShellGetLayerSurface = 0;
    public const uint LayerSurfaceSetSize = 0, LayerSurfaceSetAnchor = 1, LayerSurfaceSetExclusiveZone = 2, LayerSurfaceSetMargin = 3,
        LayerSurfaceSetKeyboardInteractivity = 4, LayerSurfaceGetPopup = 5, LayerSurfaceAckConfigure = 6, LayerSurfaceDestroy = 7, LayerSurfaceSetExclusiveEdge = 9;
    public const uint CompositorCreateRegion = 1;
    public const uint DataSourceSetActions = 2;
    public const uint DataDeviceStartDrag = 0;
    public const uint DataOfferAccept = 0, DataOfferFinish = 3, DataOfferSetActions = 4;
}
