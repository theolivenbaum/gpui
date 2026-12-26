using System.Runtime.Versioning;
using System.Text;

namespace Gpui.Platform.Linux.X11;

/// <summary>Every atom the backend uses, interned with one round trip.</summary>
[SupportedOSPlatform("linux")]
internal sealed unsafe class X11Atoms
{
    private static readonly string[] Names =
    [
        "WM_PROTOCOLS", "WM_DELETE_WINDOW", "WM_CHANGE_STATE", "UTF8_STRING", "_NET_WM_NAME",
        "_NET_WM_STATE", "_NET_WM_STATE_MAXIMIZED_VERT", "_NET_WM_STATE_MAXIMIZED_HORZ", "_NET_WM_STATE_FULLSCREEN",
        "_NET_WM_STATE_HIDDEN", "_NET_WM_STATE_FOCUSED", "_NET_WM_STATE_MODAL", "_NET_ACTIVE_WINDOW", "_NET_WM_PID",
        "_NET_WM_WINDOW_TYPE", "_NET_WM_WINDOW_TYPE_NORMAL", "_NET_WM_WINDOW_TYPE_DIALOG", "_NET_WM_WINDOW_TYPE_NOTIFICATION",
        "_NET_SUPPORTING_WM_CHECK", "CLIPBOARD", "PRIMARY", "TARGETS", "TIMESTAMP", "INCR", "TEXT", "text/plain;charset=utf-8",
        "text/plain", "GPUI_SELECTION", "XdndAware", "XdndEnter", "XdndPosition", "XdndStatus", "XdndLeave", "XdndDrop",
        "XdndFinished", "XdndSelection", "XdndTypeList", "XdndActionCopy", "text/uri-list", "XDND_DATA", "MULTIPLE",
        "_NET_WM_MOVERESIZE", "_GTK_SHOW_WINDOW_MENU", "_MOTIF_WM_HINTS", "_GTK_FRAME_EXTENTS", "_GTK_EDGE_CONSTRAINTS", "_NET_WM_SYNC_REQUEST", "_NET_WM_SYNC_REQUEST_COUNTER", "_NET_WM_ICON", "_NET_SUPPORTED", "CLIPBOARD_MANAGER", "SAVE_TARGETS", "ATOM_PAIR",
        "_NET_MOVERESIZE_WINDOW", "_NET_CLIENT_LIST_STACKING", "_NET_WM_WINDOW_TYPE_POPUP_MENU", "_NET_WM_WINDOW_TYPE_DROPDOWN_MENU",
    ];

    public X11Atoms(nint display)
    {
        nuint* atoms = stackalloc nuint[Names.Length];
        byte[][] encoded = new byte[Names.Length][];
        var handles = new System.Runtime.InteropServices.GCHandle[Names.Length];
        byte** names = stackalloc byte*[Names.Length];
        try
        {
            for (int i = 0; i < Names.Length; i++)
            {
                encoded[i] = Encoding.ASCII.GetBytes(Names[i] + "\0");
                handles[i] = System.Runtime.InteropServices.GCHandle.Alloc(encoded[i], System.Runtime.InteropServices.GCHandleType.Pinned);
                names[i] = (byte*)handles[i].AddrOfPinnedObject();
            }
            // SAFETY: names holds Names.Length pinned NUL-terminated strings and atoms has room for
            // as many results; both outlive the call.
            Xlib.XInternAtoms(display, names, Names.Length, 0, atoms);
        }
        finally
        {
            foreach (System.Runtime.InteropServices.GCHandle handle in handles)
            {
                if (handle.IsAllocated)
                {
                    handle.Free();
                }
            }
        }
        int n = 0;
        WmProtocols = atoms[n++];
        WmDeleteWindow = atoms[n++];
        WmChangeState = atoms[n++];
        Utf8String = atoms[n++];
        NetWmName = atoms[n++];
        NetWmState = atoms[n++];
        NetWmStateMaximizedVert = atoms[n++];
        NetWmStateMaximizedHorz = atoms[n++];
        NetWmStateFullscreen = atoms[n++];
        NetWmStateHidden = atoms[n++];
        NetWmStateFocused = atoms[n++];
        NetWmStateModal = atoms[n++];
        NetActiveWindow = atoms[n++];
        NetWmPid = atoms[n++];
        NetWmWindowType = atoms[n++];
        NetWmWindowTypeNormal = atoms[n++];
        NetWmWindowTypeDialog = atoms[n++];
        NetWmWindowTypeNotification = atoms[n++];
        NetSupportingWmCheck = atoms[n++];
        Clipboard = atoms[n++];
        Primary = atoms[n++];
        Targets = atoms[n++];
        Timestamp = atoms[n++];
        Incr = atoms[n++];
        Text = atoms[n++];
        TextPlainUtf8 = atoms[n++];
        TextPlain = atoms[n++];
        GpuiSelection = atoms[n++];
        XdndAware = atoms[n++];
        XdndEnter = atoms[n++];
        XdndPosition = atoms[n++];
        XdndStatus = atoms[n++];
        XdndLeave = atoms[n++];
        XdndDrop = atoms[n++];
        XdndFinished = atoms[n++];
        XdndSelection = atoms[n++];
        XdndTypeList = atoms[n++];
        XdndActionCopy = atoms[n++];
        TextUriList = atoms[n++];
        XdndData = atoms[n++];
        Multiple = atoms[n++];
        NetWmMoveResize = atoms[n++];
        GtkShowWindowMenu = atoms[n++];
        MotifWmHints = atoms[n++];
        GtkFrameExtents = atoms[n++];
        GtkEdgeConstraints = atoms[n++];
        NetWmSyncRequest = atoms[n++];
        NetWmSyncRequestCounter = atoms[n++];
        NetWmIcon = atoms[n++];
        NetSupported = atoms[n++];
        ClipboardManager = atoms[n++];
        SaveTargets = atoms[n++];
        AtomPair = atoms[n++];
        NetMoveResizeWindow = atoms[n++];
        NetClientListStacking = atoms[n++];
        NetWmWindowTypePopupMenu = atoms[n++];
        NetWmWindowTypeDropdownMenu = atoms[n++];
    }

    public nuint WmProtocols { get; }
    public nuint WmDeleteWindow { get; }
    public nuint WmChangeState { get; }
    public nuint Utf8String { get; }
    public nuint NetWmName { get; }
    public nuint NetWmState { get; }
    public nuint NetWmStateMaximizedVert { get; }
    public nuint NetWmStateMaximizedHorz { get; }
    public nuint NetWmStateFullscreen { get; }
    public nuint NetWmStateHidden { get; }
    public nuint NetWmStateFocused { get; }
    public nuint NetWmStateModal { get; }
    public nuint NetActiveWindow { get; }
    public nuint NetWmPid { get; }
    public nuint NetWmWindowType { get; }
    public nuint NetWmWindowTypeNormal { get; }
    public nuint NetWmWindowTypeDialog { get; }
    public nuint NetWmWindowTypeNotification { get; }
    public nuint NetSupportingWmCheck { get; }
    public nuint Clipboard { get; }
    public nuint Primary { get; }
    public nuint Targets { get; }
    public nuint Timestamp { get; }
    public nuint Incr { get; }
    public nuint Text { get; }
    public nuint TextPlainUtf8 { get; }
    public nuint TextPlain { get; }
    public nuint GpuiSelection { get; }
    public nuint XdndAware { get; }
    public nuint XdndEnter { get; }
    public nuint XdndPosition { get; }
    public nuint XdndStatus { get; }
    public nuint XdndLeave { get; }
    public nuint XdndDrop { get; }
    public nuint XdndFinished { get; }
    public nuint XdndSelection { get; }
    public nuint XdndTypeList { get; }
    public nuint XdndActionCopy { get; }
    public nuint TextUriList { get; }
    public nuint XdndData { get; }
    public nuint Multiple { get; }
    public nuint NetWmMoveResize { get; }
    public nuint GtkShowWindowMenu { get; }
    public nuint MotifWmHints { get; }
    public nuint GtkFrameExtents { get; }
    public nuint GtkEdgeConstraints { get; }
    public nuint NetWmSyncRequest { get; }
    public nuint NetWmSyncRequestCounter { get; }
    public nuint NetWmIcon { get; }
    public nuint NetSupported { get; }
    public nuint ClipboardManager { get; }
    public nuint SaveTargets { get; }
    public nuint AtomPair { get; }
    public nuint NetMoveResizeWindow { get; }
    public nuint NetClientListStacking { get; }
    public nuint NetWmWindowTypePopupMenu { get; }
    public nuint NetWmWindowTypeDropdownMenu { get; }
}
