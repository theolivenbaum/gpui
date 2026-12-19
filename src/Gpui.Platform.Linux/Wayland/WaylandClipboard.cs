using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Gpui.Scheduler;

namespace Gpui.Platform.Linux.Wayland;

/// <summary>Which selection a clipboard operation targets.</summary>
internal enum WaylandSelection : byte
{
    /// <summary>CLIPBOARD, through wl_data_device.</summary>
    Clipboard,

    /// <summary>PRIMARY (middle-click paste), through zwp_primary_selection_device_v1.</summary>
    Primary,
}

/// <summary>
/// Selections and drag and drop: the CLIPBOARD selection through wl_data_device, PRIMARY through
/// zwp_primary_selection_device_v1, incoming drags of <c>text/uri-list</c> as
/// <see cref="FileDropEvent"/>s, and outgoing file drags. Port of <c>wayland/clipboard.rs</c> and the
/// data-device parts of <c>wayland/client.rs</c>: text both ways, and CLIPBOARD images (offered under their MIME type;
/// read when no text is offered, ranked by <see cref="ImagePreferences"/>), as Rust.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed unsafe class WaylandClipboard(WaylandPlatform platform)
{
    /// <summary>MIME types we offer and accept for text, most preferred first.</summary>
    internal static readonly string[] TextMimeTypes = ["text/plain;charset=utf-8", "UTF8_STRING", "text/plain", "TEXT", "STRING"];

    /// <summary>The MIME type of dragged file lists.</summary>
    internal const string FileListMimeType = "text/uri-list";

    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(1);

    /// <summary>Most image representations tried before giving up (Rust's <c>MAX_IMAGE_READ_ATTEMPTS</c>).</summary>
    private const int MaxImageReadAttempts = 9;

    /// <summary>How reads rank the image formats a source offers (Rust's <c>ClipboardImagePreferences</c>).</summary>
    internal ClipboardImagePreferences ImagePreferences { get; set; } = ClipboardImagePreferences.Default;

    /// <summary>
    /// The MIME types offered for <paramref name="item"/> (Rust's <c>Clipboard::mime_types</c>): its image's, then text
    /// unless it is an image alone. PRIMARY carries text only.
    /// </summary>
    internal static List<string> OfferedMimeTypes(WaylandSelection kind, ClipboardItem item)
    {
        var types = new List<string>();
        if (kind == WaylandSelection.Clipboard && item.Image is { } image)
        {
            types.Add(image.Format.MimeType);
        }
        if (kind == WaylandSelection.Primary || item.Text.Length > 0 || item.Image is null)
        {
            types.AddRange(TextMimeTypes);
        }
        return types;
    }

    /// <summary>How long an incoming drag's file list may take to arrive (Rust's <c>PIPE_READ_TIMEOUT</c>).</summary>
    private static readonly TimeSpan DragReadTimeout = TimeSpan.FromSeconds(4);

    private const uint DndActionCopy = 1, DndActionMove = 2;

    private readonly WaylandPlatform _platform = platform;
    private readonly Dictionary<nint, Offer> _offers = [];
    private SelectionState _clipboard;
    private SelectionState _primary;

    // Incoming drag (Rust's DragState): the offer and window are set once the file list was read.
    private nint _dragOffer;
    private WaylandWindow? _dragWindow;
    private Point<Pixels> _dragPosition;
    private IReadOnlyList<string> _dragPaths = [];
    private ulong _dragGeneration;

    // Outgoing drag (Rust's ExternalDrag).
    private nint _dragSource;
    private byte[]? _dragSourceBytes;
    private WaylandWindow? _dragSourceWindow;

    private sealed record Offer(WaylandSelection Kind, List<string> MimeTypes);

    private struct SelectionState
    {
        public nint Offer;
        public nint Source;
        public ClipboardItem? SourceItem;
        public ClipboardItem? Local;
    }

    private ref SelectionState State(WaylandSelection kind)
    {
        switch (kind)
        {
            case WaylandSelection.Clipboard:
                return ref _clipboard;
            case WaylandSelection.Primary:
                return ref _primary;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    /// <summary>MIME types of the current CLIPBOARD offer (from another client or ourselves).</summary>
    internal IReadOnlyList<string> SelectionMimeTypes => MimeTypes(_clipboard.Offer);

    /// <summary>MIME types of the current PRIMARY offer.</summary>
    internal IReadOnlyList<string> PrimaryMimeTypes => MimeTypes(_primary.Offer);

    private IReadOnlyList<string> MimeTypes(nint offer) =>
        offer != 0 && _offers.TryGetValue(offer, out Offer? info) ? info.MimeTypes : [];

    internal bool OwnsSelection => _clipboard.Source != 0;

    internal bool OwnsPrimary => _primary.Source != 0;

    /// <summary>The offer of the drag over one of our windows, once its file list was read (tests).</summary>
    internal nint DragOffer => _dragOffer;

    /// <summary>True while an outgoing drag we started is in progress.</summary>
    internal bool IsDragging => _dragSource != 0;

    // ---- offers -------------------------------------------------------------------------

    /// <summary>wl_data_device.data_offer: a new offer for the clipboard or a drag.</summary>
    internal void OnDataOffer(nint offer)
    {
        _offers[offer] = new Offer(WaylandSelection.Clipboard, []);
        Proxy.AddListener(offer, Listeners.DataOffer, _platform.SelfHandle);
    }

    /// <summary>zwp_primary_selection_device_v1.data_offer.</summary>
    internal void OnPrimaryOffer(nint offer)
    {
        _offers[offer] = new Offer(WaylandSelection.Primary, []);
        Proxy.AddListener(offer, Listeners.PrimarySelectionOffer, _platform.SelfHandle);
    }

    internal void OnOfferMimeType(nint offer, string mimeType)
    {
        if (_offers.TryGetValue(offer, out Offer? info))
        {
            info.MimeTypes.Add(mimeType);
        }
    }

    internal void OnSelection(WaylandSelection kind, nint offer)
    {
        ref SelectionState state = ref State(kind);
        if (state.Offer != 0 && state.Offer != offer)
        {
            DestroyOffer(state.Offer);
        }
        state.Offer = offer;
    }

    private void DestroyOffer(nint offer)
    {
        if (_offers.Remove(offer, out Offer? info))
        {
            Proxy.Destroy(offer, info.Kind == WaylandSelection.Primary ? Op.PrimarySelectionOfferDestroy : Op.DataOfferDestroy);
        }
    }

    // ---- incoming drag and drop ------------------------------------------------------------

    /// <summary>
    /// wl_data_device.enter: accept file lists, read the list in the background and report
    /// <see cref="FileDropPhase.Entered"/> once it arrives. Drags without files are refused.
    /// </summary>
    internal void OnDragEnter(uint serial, nint surface, double x, double y, nint offer)
    {
        ulong generation = ++_dragGeneration;
        if (offer == 0)
        {
            return;
        }
        WaylandWindow? window = _platform.WindowForSurface(surface);
        if (window is null || !MimeTypes(offer).Contains(FileListMimeType))
        {
            Proxy.Send(offer, Op.DataOfferAccept, WlArgument.UInt(serial), WlArgument.Ptr(0));
            DestroyOffer(offer);
            return;
        }
        fixed (byte* mime = "text/uri-list\0"u8)
        {
            // SAFETY: a NUL-terminated literal, alive for the call; libwayland copies it.
            Proxy.Send(offer, Op.DataOfferAccept, WlArgument.UInt(serial), WlArgument.Ptr((nint)mime));
        }
        if (Wl.wl_proxy_get_version(offer) >= 3)
        {
            Proxy.Send(offer, Op.DataOfferSetActions, WlArgument.UInt(DndActionCopy), WlArgument.UInt(DndActionCopy));
        }
        int* fds = stackalloc int[2];
        // SAFETY: pipe2 writes two descriptors into the stack array.
        if (Posix.pipe2(fds, Posix.O_CLOEXEC) != 0)
        {
            DestroyOffer(offer);
            return;
        }
        Proxy.SendString(offer, Op.DataOfferReceive, FileListMimeType, WlArgument.Int(fds[1]));
        Posix.close(fds[1]);
        _platform.Flush();
        var position = new Point<Pixels>((float)x, (float)y);
        int readFd = fds[0];
        // The source can take its time to write; read off the main thread, finish on it.
        _platform.Dispatcher.Dispatch(new Runnable(static state =>
        {
            var (self, fd, generation, offer, window, position) = ((WaylandClipboard, int, ulong, nint, WaylandWindow, Point<Pixels>))state!;
            byte[]? bytes = ReadAll(fd, DragReadTimeout);
            Posix.close(fd);
            self._platform.Dispatcher.DispatchOnMainThread(new Runnable(static state =>
            {
                var (self, generation, offer, window, position, bytes) = ((WaylandClipboard, ulong, nint, WaylandWindow, Point<Pixels>, byte[]?))state!;
                self.CompleteDragRead(generation, offer, window, position, bytes);
            }, (self, generation, offer, window, position, bytes)), Priority.High);
        }, (this, readFd, generation, offer, window, position)), Priority.High);
    }

    private void CompleteDragRead(ulong generation, nint offer, WaylandWindow window, Point<Pixels> position, byte[]? bytes)
    {
        if (_platform.IsDisposed)
        {
            return;
        }
        IReadOnlyList<string> paths = bytes is null ? [] : ParseUriList(Encoding.UTF8.GetString(bytes));
        // A newer enter, a leave or a drop superseded this read; or nothing droppable (text from
        // another program) was offered.
        if (generation != _dragGeneration || paths.Count == 0 || window.IsDisposed)
        {
            DestroyOffer(offer);
            return;
        }
        _dragOffer = offer;
        _dragWindow = window;
        _dragPosition = position;
        _dragPaths = paths;
        _platform.Enqueue(new PendingEvent(window, PendingEventKind.Input, new FileDropEvent(position, paths, FileDropPhase.Entered)));
    }

    internal void OnDragMotion(double x, double y)
    {
        if (_dragWindow is not { } window)
        {
            return;
        }
        _dragPosition = new Point<Pixels>((float)x, (float)y);
        _platform.Enqueue(new PendingEvent(window, PendingEventKind.Input, new FileDropEvent(_dragPosition, _dragPaths, FileDropPhase.Pending)));
    }

    internal void OnDragLeave()
    {
        _dragGeneration++;
        if (_dragWindow is not { } window || _dragOffer == 0)
        {
            return;
        }
        DestroyOffer(_dragOffer);
        _platform.Enqueue(new PendingEvent(window, PendingEventKind.Input, new FileDropEvent(_dragPosition, _dragPaths, FileDropPhase.Exited)));
        ResetDrag();
    }

    internal void OnDragDrop()
    {
        _dragGeneration++;
        if (_dragWindow is not { } window || _dragOffer == 0)
        {
            return;
        }
        if (Wl.wl_proxy_get_version(_dragOffer) >= 3)
        {
            Proxy.Send(_dragOffer, Op.DataOfferFinish);
        }
        DestroyOffer(_dragOffer);
        _platform.Enqueue(new PendingEvent(window, PendingEventKind.Input, new FileDropEvent(_dragPosition, _dragPaths, FileDropPhase.Submit)));
        ResetDrag();
    }

    private void ResetDrag()
    {
        _dragOffer = 0;
        _dragWindow = null;
        _dragPaths = [];
    }

    internal void ForgetWindow(WaylandWindow window)
    {
        if (_dragWindow == window)
        {
            _dragGeneration++;
            if (_dragOffer != 0)
            {
                DestroyOffer(_dragOffer);
            }
            ResetDrag();
        }
    }

    /// <summary>Parses <c>text/uri-list</c> (RFC 2483): one URI per line, <c>#</c> comments; keeps local files.</summary>
    internal static IReadOnlyList<string> ParseUriList(string list)
    {
        var paths = new List<string>();
        foreach (string line in list.Split('\n'))
        {
            string uri = line.TrimEnd('\r', '\0').Trim();
            if (uri.Length == 0 || uri.StartsWith('#'))
            {
                continue;
            }
            if (Uri.TryCreate(uri, UriKind.Absolute, out Uri? parsed) && parsed.IsFile)
            {
                paths.Add(parsed.LocalPath);
            }
        }
        return paths;
    }

    /// <summary>Formats paths as a <c>text/uri-list</c> of <c>file://</c> URIs.</summary>
    internal static string FormatUriList(IEnumerable<string> paths)
    {
        var builder = new StringBuilder();
        foreach (string path in paths)
        {
            builder.Append(new Uri(Path.GetFullPath(path)).AbsoluteUri).Append("\r\n");
        }
        return builder.ToString();
    }

    // ---- outgoing drag ----------------------------------------------------------------------

    /// <summary>
    /// Starts dragging <paramref name="paths"/> out of <paramref name="window"/> while a pointer button
    /// is held (Rust's <c>start_external_drag</c>). Returns false when there is no data device or no
    /// recent press.
    /// </summary>
    internal bool StartDrag(WaylandWindow window, IReadOnlyList<string> paths)
    {
        if (_platform.DataDevice == 0 || _platform.DataDeviceManager == 0 || paths.Count == 0 || _platform.LastPointerPressSerial is not { } serial)
        {
            return false;
        }
        CancelDrag();
        nint source = Proxy.Create(_platform.DataDeviceManager, Op.DataDeviceManagerCreateDataSource, Protocol.DataSource, WlArgument.NewId);
        Proxy.AddListener(source, Listeners.DataSource, _platform.SelfHandle);
        Proxy.SendString(source, Op.DataSourceOffer, FileListMimeType);
        if (Wl.wl_proxy_get_version(source) >= 3)
        {
            Proxy.Send(source, Op.DataSourceSetActions, WlArgument.UInt(DndActionCopy | DndActionMove));
        }
        Proxy.Send(_platform.DataDevice, Op.DataDeviceStartDrag, WlArgument.Ptr(source), WlArgument.Ptr(window.Surface), WlArgument.Ptr(0), WlArgument.UInt(serial));
        _dragSource = source;
        _dragSourceBytes = Encoding.UTF8.GetBytes(FormatUriList(paths));
        _dragSourceWindow = window;
        _platform.Flush();
        return true;
    }

    private void CancelDrag()
    {
        if (_dragSource != 0)
        {
            Proxy.Destroy(_dragSource, Op.DataSourceDestroy);
            _dragSource = 0;
            _dragSourceBytes = null;
        }
    }

    /// <summary>
    /// wl_data_source.dnd_finished / cancelled for the drag source: the session is over, which the source window hears
    /// as a <see cref="FileDropPhase.Ended"/> drop event (Rust's <c>FileDropEvent::Ended</c>).
    /// </summary>
    internal void OnDragSourceDone(nint source)
    {
        if (source == _dragSource)
        {
            WaylandWindow? window = _dragSourceWindow;
            _dragSourceWindow = null;
            CancelDrag();
            if (window is not null)
            {
                _platform.Enqueue(new PendingEvent(window, PendingEventKind.Input, new FileDropEvent(window.MousePosition, [], FileDropPhase.Ended)));
            }
        }
    }

    // ---- sources ----------------------------------------------------------------------------

    /// <summary>wl_data_source.send / zwp_primary_selection_source_v1.send: write our data to <paramref name="fd"/>.</summary>
    internal void OnSourceSend(nint source, string mimeType, int fd)
    {
        byte[]? bytes = null;
        if (source != 0 && source == _dragSource && mimeType == FileListMimeType)
        {
            bytes = _dragSourceBytes;
        }
        else if (source != 0 && source == _clipboard.Source && _clipboard.SourceItem?.Image is { } image && image.Format.MimeType == mimeType)
        {
            bytes = image.Bytes;
        }
        else if (Array.IndexOf(TextMimeTypes, mimeType) >= 0)
        {
            if (source != 0 && source == _clipboard.Source)
            {
                bytes = _clipboard.SourceItem is { } item ? Encoding.UTF8.GetBytes(item.Text) : null;
            }
            else if (source != 0 && source == _primary.Source)
            {
                bytes = _primary.SourceItem is { } item ? Encoding.UTF8.GetBytes(item.Text) : null;
            }
        }
        if (bytes is null)
        {
            Posix.close(fd);
            return;
        }
        // Writing can block until the receiver reads, so it happens on the background executor.
        _platform.Dispatcher.Dispatch(new Runnable(static state =>
        {
            var (fd, bytes) = ((int, byte[]))state!;
            WriteAll(fd, bytes);
            Posix.close(fd);
        }, (fd, bytes)), Priority.Medium);
    }

    internal void OnSourceCancelled(WaylandSelection kind, nint source)
    {
        if (kind == WaylandSelection.Clipboard && source == _dragSource)
        {
            OnDragSourceDone(source);
            return;
        }
        Proxy.Destroy(source, kind == WaylandSelection.Primary ? Op.PrimarySelectionSourceDestroy : Op.DataSourceDestroy);
        ref SelectionState state = ref State(kind);
        if (source == state.Source)
        {
            state.Source = 0;
            state.SourceItem = null;
        }
    }

    // ---- requests -------------------------------------------------------------------------

    private nint Device(WaylandSelection kind) => kind switch
    {
        WaylandSelection.Clipboard => _platform.DataDevice,
        WaylandSelection.Primary => _platform.PrimarySelectionDevice,
    };

    public void Write(ClipboardItem item) => Write(WaylandSelection.Clipboard, item);

    public ClipboardItem? Read() => Read(WaylandSelection.Clipboard);

    public void Write(WaylandSelection kind, ClipboardItem item)
    {
        ref SelectionState state = ref State(kind);
        nint device = Device(kind);
        if (device == 0)
        {
            // No seat or no device manager: keep it in-process.
            state.Local = item;
            return;
        }
        nint source;
        uint destroyOpcode;
        if (kind == WaylandSelection.Primary)
        {
            source = Proxy.Create(_platform.PrimarySelectionDeviceManager, Op.PrimarySelectionDeviceManagerCreateSource, Protocol.PrimarySelectionSource, WlArgument.NewId);
            Proxy.AddListener(source, Listeners.PrimarySelectionSource, _platform.SelfHandle);
            foreach (string mime in OfferedMimeTypes(kind, item))
            {
                Proxy.SendString(source, Op.PrimarySelectionSourceOffer, mime);
            }
            Proxy.Send(device, Op.PrimarySelectionDeviceSetSelection, WlArgument.Ptr(source), WlArgument.UInt(_platform.SelectionSerial));
            destroyOpcode = Op.PrimarySelectionSourceDestroy;
        }
        else
        {
            source = Proxy.Create(_platform.DataDeviceManager, Op.DataDeviceManagerCreateDataSource, Protocol.DataSource, WlArgument.NewId);
            Proxy.AddListener(source, Listeners.DataSource, _platform.SelfHandle);
            foreach (string mime in OfferedMimeTypes(kind, item))
            {
                Proxy.SendString(source, Op.DataSourceOffer, mime);
            }
            Proxy.Send(device, Op.DataDeviceSetSelection, WlArgument.Ptr(source), WlArgument.UInt(_platform.SelectionSerial));
            destroyOpcode = Op.DataSourceDestroy;
        }
        if (state.Source != 0)
        {
            Proxy.Destroy(state.Source, destroyOpcode);
        }
        state.Source = source;
        state.SourceItem = item;
        _platform.Flush();
    }

    public ClipboardItem? Read(WaylandSelection kind)
    {
        if (Device(kind) == 0)
        {
            return State(kind).Local;
        }
        // Catch up with selection changes the compositor has already sent: a client like wl-copy
        // can replace its selection right after setting it, and the older offer then reads empty.
        _platform.Roundtrip();
        for (int attempt = 0; ; attempt++)
        {
            ref SelectionState state = ref State(kind);
            if (state.Source != 0)
            {
                return state.SourceItem;
            }
            nint offer = state.Offer;
            ClipboardItem? item = ReadOffer(offer);
            if (item is { Text.Length: > 0 } or { Image: not null } || attempt == 1)
            {
                return item;
            }
            _platform.Roundtrip();
            if (State(kind).Offer == offer)
            {
                return item;
            }
        }
    }

    /// <summary>Rust's <c>read_text().or_else(read_image)</c>: text when offered, else the best image that arrives non-empty.</summary>
    private ClipboardItem? ReadOffer(nint offer)
    {
        if (offer == 0 || !_offers.TryGetValue(offer, out Offer? info))
        {
            return null;
        }
        if (TextMimeTypes.FirstOrDefault(info.MimeTypes.Contains) is { } textMime)
        {
            return ReceiveOffer(offer, info, textMime) is { } text ? new ClipboardItem(Encoding.UTF8.GetString(text)) : null;
        }
        if (info.Kind != WaylandSelection.Clipboard)
        {
            return null;
        }
        int attempts = 0;
        foreach ((ImageFormat format, string mime) in ImagePreferences.Candidates(info.MimeTypes))
        {
            if (attempts++ >= MaxImageReadAttempts)
            {
                break;
            }
            if (ReceiveOffer(offer, info, mime) is { Length: > 0 } bytes)
            {
                return ClipboardItem.FromImage(new Image(format, bytes));
            }
        }
        return null;
    }

    private byte[]? ReceiveOffer(nint offer, Offer info, string mime)
    {
        int* fds = stackalloc int[2];
        // SAFETY: pipe2 writes two descriptors into the stack array.
        if (Posix.pipe2(fds, Posix.O_CLOEXEC) != 0)
        {
            return null;
        }
        Proxy.SendString(offer, info.Kind == WaylandSelection.Primary ? Op.PrimarySelectionOfferReceive : Op.DataOfferReceive, mime, WlArgument.Int(fds[1]));
        // libwayland dups the fd while marshalling; the source client holds the write end now.
        Posix.close(fds[1]);
        _platform.Flush();
        byte[]? bytes = ReadAll(fds[0], ReadTimeout);
        Posix.close(fds[0]);
        return bytes;
    }

    private static void WriteAll(int fd, byte[] bytes)
    {
        fixed (byte* p = bytes)
        {
            int written = 0;
            while (written < bytes.Length)
            {
                // SAFETY: p + written .. p + bytes.Length is inside the pinned array.
                nint n = Posix.write(fd, p + written, bytes.Length - written);
                if (n < 0)
                {
                    if (Marshal.GetLastPInvokeError() == Posix.EINTR)
                    {
                        continue;
                    }
                    return;
                }
                written += (int)n;
            }
        }
    }

    /// <summary>Reads until EOF, giving up after <paramref name="timeout"/> (a sender that never writes or closes).</summary>
    private static byte[]? ReadAll(int fd, TimeSpan timeout)
    {
        var data = new List<byte>();
        byte* chunk = stackalloc byte[4096];
        long start = Stopwatch.GetTimestamp();
        var pfd = new Posix.PollFd { Fd = fd, Events = Posix.POLLIN };
        while (true)
        {
            int remaining = (int)Math.Max(0, (timeout - Stopwatch.GetElapsedTime(start)).TotalMilliseconds);
            if (remaining == 0)
            {
                return null;
            }
            // SAFETY: one pollfd on the stack.
            int ready = Posix.poll(&pfd, 1, remaining);
            if (ready < 0 && Marshal.GetLastPInvokeError() == Posix.EINTR)
            {
                continue;
            }
            if (ready <= 0)
            {
                return null;
            }
            // SAFETY: reads at most 4096 bytes into the stack chunk.
            nint n = Posix.read(fd, chunk, 4096);
            if (n < 0 && Marshal.GetLastPInvokeError() == Posix.EINTR)
            {
                continue;
            }
            if (n <= 0)
            {
                return n == 0 ? [.. data] : null;
            }
            data.AddRange(new ReadOnlySpan<byte>(chunk, (int)n));
        }
    }

    public void Dispose()
    {
        if (_clipboard.Source != 0)
        {
            Proxy.Destroy(_clipboard.Source, Op.DataSourceDestroy);
        }
        if (_primary.Source != 0)
        {
            Proxy.Destroy(_primary.Source, Op.PrimarySelectionSourceDestroy);
        }
        CancelDrag();
        _clipboard = default;
        _primary = default;
        foreach (nint offer in _offers.Keys.ToArray())
        {
            DestroyOffer(offer);
        }
        ResetDrag();
    }
}
