using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Gpui.Platform.Linux.X11;

/// <summary>The X selections GPUI can own and read.</summary>
public enum X11Selection : byte
{
    /// <summary>CLIPBOARD: explicit copy and paste.</summary>
    Clipboard,
    /// <summary>PRIMARY: the current text selection, pasted with the middle button.</summary>
    Primary,
}

/// <summary>
/// ICCCM selections: owns CLIPBOARD and PRIMARY on a hidden window and answers other clients'
/// SelectionRequests (TARGETS, UTF8_STRING and friends, INCR for large data); reads other owners'
/// selections with ConvertSelection, waiting for SelectionNotify (and INCR chunks) with a timeout
/// while queuing every other event for the event loop.
/// </summary>
/// <remarks>
/// Also answers MULTIPLE requests, and on exit hands CLIPBOARD to a clipboard manager
/// (CLIPBOARD_MANAGER / SAVE_TARGETS) so the contents outlive the app, like the Rust backend's
/// arboard-derived code. Images (Rust's <c>ClipboardEntry::Image</c>) are offered under their MIME type
/// and read in preference to text when the owner advertises a format GPUI decodes.
/// </remarks>
[SupportedOSPlatform("linux")]
internal sealed unsafe class X11Clipboard : IDisposable
{
    /// <summary>How long a read waits for the owner to answer, and for each INCR chunk.</summary>
    internal static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(4);

    /// <summary>Outgoing INCR transfers that stop making progress are abandoned after this long.</summary>
    private static readonly TimeSpan IncrSendTimeout = TimeSpan.FromSeconds(10);

    private readonly X11Platform _platform;
    private readonly ClipboardItem?[] _owned = new ClipboardItem?[2];
    private readonly List<IncrSend> _outgoing = [];
    private readonly int _maxChunk;

    public X11Clipboard(X11Platform platform)
    {
        _platform = platform;
        nint display = platform.Display;
        XSetWindowAttributes attributes = default;
        attributes.EventMask = Xlib.PropertyChangeMask;
        attributes.OverrideRedirect = 1;
        // SAFETY: attributes is a stack struct read during the call. An unmapped InputOnly-sized
        // window only exists to own selections and receive conversions.
        Window = Xlib.XCreateWindow(display, platform.Root, -10, -10, 1, 1, 0, 0, 2 /* InputOnly */, 0,
            Xlib.CWEventMask | Xlib.CWOverrideRedirect, &attributes);
        nint maxRequest = Xlib.XExtendedMaxRequestSize(display);
        if (maxRequest == 0)
        {
            maxRequest = Xlib.XMaxRequestSize(display);
        }
        // Request sizes are in 4-byte units; leave room for the ChangeProperty header. Like GTK, cap
        // chunks well below the limit so large transfers use INCR instead of one huge request.
        _maxChunk = (int)Math.Clamp((maxRequest * 4) - 100, 4096, IncrThreshold);
    }

    /// <summary>Data larger than this is sent with INCR.</summary>
    internal const int IncrThreshold = 256 * 1024;

    /// <summary>The hidden window that owns our selections.</summary>
    internal nuint Window { get; }

    /// <summary>Diagnostics for tests: whether the last successful read arrived in INCR chunks.</summary>
    internal bool LastReadUsedIncr { get; private set; }

    /// <summary>Diagnostics for tests: how many outgoing INCR transfers have completed.</summary>
    internal int CompletedIncrSends { get; private set; }

    private X11Atoms Atoms => _platform.Atoms;

    private nuint SelectionAtom(X11Selection kind) => kind switch
    {
        X11Selection.Clipboard => Atoms.Clipboard,
        X11Selection.Primary => Atoms.Primary,
    };

    private X11Selection? KindOf(nuint atom) =>
        atom == Atoms.Clipboard ? X11Selection.Clipboard : atom == Atoms.Primary ? X11Selection.Primary : null;

    public void Write(X11Selection kind, ClipboardItem item)
    {
        _owned[(int)kind] = item;
        Xlib.XSetSelectionOwner(_platform.Display, SelectionAtom(kind), Window, Xlib.CurrentTime);
        Xlib.XFlush(_platform.Display);
    }

    public bool IsOwner(X11Selection kind) => Xlib.XGetSelectionOwner(_platform.Display, SelectionAtom(kind)) == Window && _owned[(int)kind] is not null;

    public ClipboardItem? Read(X11Selection kind)
    {
        nint display = _platform.Display;
        nuint selection = SelectionAtom(kind);
        nuint owner = Xlib.XGetSelectionOwner(display, selection);
        if (owner == Window)
        {
            return _owned[(int)kind];
        }
        if (owner == 0)
        {
            return null;
        }
        // Images first (as Rust does), among the formats the owner advertises.
        switch (ReadTarget(selection, Atoms.Targets, out byte[]? targetBytes, out nuint targetsType))
        {
            case ReadResult.TimedOut:
                return null;
            case ReadResult.Success when targetsType == Xlib.XA_ATOM && targetBytes is not null:
                if (ReadImage(selection, ParseAtoms(targetBytes)) is { } image)
                {
                    return ClipboardItem.FromImage(image);
                }
                break;
            default:
                break;
        }
        foreach (nuint target in (ReadOnlySpan<nuint>)[Atoms.Utf8String, Xlib.XA_STRING])
        {
            switch (ReadTarget(selection, target, out byte[]? data, out nuint type))
            {
                case ReadResult.Success:
                    return data is null ? null : new ClipboardItem(type == Xlib.XA_STRING ? Encoding.Latin1.GetString(data) : Encoding.UTF8.GetString(data));
                case ReadResult.Refused:
                    continue;
                case ReadResult.TimedOut:
                    return null;
            }
        }
        return null;
    }

    /// <summary>How reads rank the image formats an owner offers (Rust's <c>ClipboardImagePreferences</c>).</summary>
    internal ClipboardImagePreferences ImagePreferences { get; set; } = ClipboardImagePreferences.Default;

    /// <summary>Most target names looked up to find image types (Rust's <c>MAX_UNKNOWN_TARGET_NAMES</c>).</summary>
    private const int MaxTargetNames = 256;

    /// <summary>Most image representations tried before giving up (as the Wayland reader).</summary>
    private const int MaxImageReadAttempts = 9;

    private static nuint[] ParseAtoms(byte[] bytes)
    {
        // Format-32 properties come back from Xlib as longs.
        var atoms = new nuint[bytes.Length / sizeof(nuint)];
        MemoryMarshal.Cast<byte, nuint>(bytes.AsSpan(0, atoms.Length * sizeof(nuint))).CopyTo(atoms);
        return atoms;
    }

    /// <summary>
    /// Rust's <c>advertised_images</c> + <c>read_representations</c>: every advertised target whose name is a concrete
    /// image MIME type is a candidate, ranked by <see cref="ImagePreferences"/> (ties keep the owner's order); the
    /// first one that converts to non-empty data wins.
    /// </summary>
    private Image? ReadImage(nuint selection, nuint[] targets)
    {
        var names = new List<string>();
        var atoms = new Dictionary<string, nuint>();
        foreach (nuint target in targets)
        {
            if (names.Count >= MaxTargetNames)
            {
                break;
            }
            if (target == Atoms.Targets || target == Atoms.Utf8String || target == Xlib.XA_STRING || target == 0)
            {
                continue;
            }
            if (_platform.AtomName(target) is { } name && atoms.TryAdd(name, target))
            {
                names.Add(name);
            }
        }
        int attempts = 0;
        foreach ((ImageFormat format, string mime) in ImagePreferences.Candidates(names))
        {
            if (attempts++ >= MaxImageReadAttempts)
            {
                break;
            }
            switch (ReadTarget(selection, atoms[mime], out byte[]? data, out _))
            {
                case ReadResult.Success when data is { Length: > 0 }:
                    return new Image(format, data);
                case ReadResult.TimedOut:
                    return null;
                default:
                    continue;
            }
        }
        return null;
    }

    private enum ReadResult : byte
    {
        Success,
        Refused,
        TimedOut,
    }

    private ReadResult ReadTarget(nuint selection, nuint target, out byte[]? result, out nuint type)
    {
        result = null;
        type = 0;
        nint display = _platform.Display;
        nuint property = Atoms.GpuiSelection;
        nuint window = Window;
        Xlib.XDeleteProperty(display, window, property);
        Xlib.XConvertSelection(display, selection, target, property, window, Xlib.CurrentTime);
        if (!_platform.WaitForEvent((in XEvent e) => e.Type == Xlib.SelectionNotify && e.Window == window && e.NotifySelection == selection,
                ReadTimeout, out XEvent notify))
        {
            return ReadResult.TimedOut;
        }
        if (notify.NotifyProperty == 0)
        {
            return ReadResult.Refused;
        }
        byte[]? data = _platform.GetProperty(window, notify.NotifyProperty, Xlib.AnyPropertyType, true, out type, out _);
        if (data is null)
        {
            return ReadResult.Refused;
        }
        bool incr = type == Atoms.Incr;
        if (incr)
        {
            // Notifications queued before the transfer started (e.g. for the INCR header itself)
            // are stale; drop them so they aren't mistaken for chunks.
            _platform.DiscardDeferred((in XEvent e) => e.Type == Xlib.PropertyNotify && e.Window == window && e.PropertyAtom == property);
            // Deleting the INCR property (done above) asks the owner for the first chunk. Each chunk
            // arrives as a new value of the property; a zero-length chunk ends the transfer.
            using var buffer = new MemoryStream();
            while (true)
            {
                if (!_platform.WaitForEvent((in XEvent e) => e.Type == Xlib.PropertyNotify && e.Window == window
                        && e.PropertyAtom == property && e.PropertyState == Xlib.PropertyNewValue, ReadTimeout, out _))
                {
                    return ReadResult.TimedOut;
                }
                byte[]? chunk = _platform.GetProperty(window, property, Xlib.AnyPropertyType, true, out nuint chunkType, out _);
                if (chunk is null)
                {
                    // A notification for a value we already consumed: keep waiting.
                    continue;
                }
                if (chunk.Length == 0)
                {
                    // A zero-length chunk ends the transfer.
                    break;
                }
                type = chunkType;
                buffer.Write(chunk);
            }
            data = buffer.ToArray();
        }
        LastReadUsedIncr = incr;
        result = data;
        return ReadResult.Success;
    }

    /// <summary>
    /// Handles selection traffic that never touches GPUI state: requests for our selections, losing
    /// ownership and INCR progress on requestor windows. Returns true if the event was consumed.
    /// </summary>
    public bool HandleServiceEvent(in XEvent evt)
    {
        switch (evt.Type)
        {
            case Xlib.SelectionRequest when evt.Window == Window:
                HandleSelectionRequest(evt);
                return true;
            case Xlib.SelectionClear when evt.Window == Window:
                if (KindOf(evt.ClearSelection) is { } kind)
                {
                    _owned[(int)kind] = null;
                }
                return true;
            case Xlib.PropertyNotify when evt.PropertyState == Xlib.PropertyDelete:
                return ContinueIncrSend(evt.Window, evt.PropertyAtom);
            default:
                return false;
        }
    }

    private void HandleSelectionRequest(in XEvent request)
    {
        nint display = _platform.Display;
        // Obsolete clients send None as the property; ICCCM says to use the target then.
        nuint property = request.RequestProperty != 0 ? request.RequestProperty : request.RequestTarget;
        bool ok = false;
        if (KindOf(request.RequestSelection) is { } kind && _owned[(int)kind] is { } item)
        {
            ok = request.RequestTarget == Atoms.Multiple
                ? ConvertMultiple(item, request.RequestRequestor, request.RequestProperty)
                : Convert(item, request.RequestRequestor, request.RequestTarget, property);
        }
        XEvent reply = default;
        reply.Type = Xlib.SelectionNotify;
        reply.SendEvent = 1;
        reply.Display = display;
        reply.Window = request.RequestRequestor;
        reply.NotifySelection = request.RequestSelection;
        reply.NotifyTarget = request.RequestTarget;
        reply.NotifyProperty = ok ? property : 0;
        reply.NotifyTime = request.RequestTime;
        // SAFETY: reply is a fully initialized stack event; XSendEvent copies it.
        Xlib.XSendEvent(display, request.RequestRequestor, 0, 0, &reply);
        Xlib.XFlush(display);
    }

    /// <summary>How many requests for the contents (not TARGETS) have been answered; the clipboard manager handover waits for one.</summary>
    internal int ServedContentRequests { get; private set; }

    /// <summary>Writes <paramref name="item"/> converted to <paramref name="target"/> into the requestor's property.</summary>
    private bool Convert(ClipboardItem item, nuint requestor, nuint target, nuint property)
    {
        bool ok = false;
        // Text is offered when there is some, or when there's nothing else (as Rust's set).
        bool hasText = item.Text.Length > 0 || item.Image is null;
        nuint imageAtom = item.Image is { } offered ? _platform.Atom(offered.Format.MimeType) : 0;
        if (target == Atoms.Targets)
        {
            List<nuint> targets = [Atoms.Targets, Atoms.Multiple, Atoms.SaveTargets, Atoms.Timestamp];
            if (imageAtom != 0)
            {
                targets.Add(imageAtom);
            }
            if (hasText)
            {
                targets.AddRange([Atoms.Utf8String, Atoms.TextPlainUtf8, Xlib.XA_STRING, Atoms.Text, Atoms.TextPlain]);
            }
            _platform.SetProperty32(requestor, property, Xlib.XA_ATOM, [.. targets]);
            return true;
        }
        if (target == Atoms.Timestamp)
        {
            _platform.SetProperty32(requestor, property, Xlib.XA_CARDINAL, [Xlib.CurrentTime]);
            return true;
        }
        if (target == Atoms.SaveTargets)
        {
            // ICCCM: the reply to SAVE_TARGETS (from a clipboard manager) is an empty NULL-typed property.
            _platform.SetProperty32(requestor, property, _platform.Atom("NULL"), []);
            return true;
        }
        if (imageAtom != 0 && target == imageAtom)
        {
            ok = SendData(requestor, property, imageAtom, item.Image!.Bytes);
        }
        else if (!hasText)
        {
            ok = false;
        }
        else if (target == Atoms.Utf8String || target == Atoms.TextPlainUtf8 || target == Atoms.Text)
        {
            nuint type = target == Atoms.Text ? Atoms.Utf8String : target;
            ok = SendData(requestor, property, type, Encoding.UTF8.GetBytes(item.Text));
        }
        else if (target == Xlib.XA_STRING || target == Atoms.TextPlain)
        {
            ok = SendData(requestor, property, Xlib.XA_STRING, Encoding.Latin1.GetBytes(item.Text));
        }
        if (ok)
        {
            ServedContentRequests++;
        }
        return ok;
    }

    /// <summary>
    /// MULTIPLE (ICCCM 2.6.2): the requestor's property holds (target, property) ATOM_PAIRs; each is
    /// converted, and targets we can't convert are replaced with None in the list we write back.
    /// </summary>
    private bool ConvertMultiple(ClipboardItem item, nuint requestor, nuint property)
    {
        if (property == 0)
        {
            return false;
        }
        nuint[] pairs = _platform.GetProperty32(requestor, property, Xlib.AnyPropertyType);
        if (pairs.Length < 2)
        {
            return false;
        }
        for (int i = 0; i + 1 < pairs.Length; i += 2)
        {
            nuint target = pairs[i];
            nuint destination = pairs[i + 1];
            // A nested MULTIPLE, or a pair without a property, can't be converted.
            if (target == Atoms.Multiple || destination == 0 || !Convert(item, requestor, target, destination))
            {
                pairs[i] = 0;
            }
        }
        _platform.SetProperty32(requestor, property, Atoms.AtomPair, pairs);
        return true;
    }

    /// <summary>How long the exit handover waits for the clipboard manager (Rust waits 100 ms).</summary>
    internal static TimeSpan HandoverTimeout { get; set; } = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// When we own CLIPBOARD and a clipboard manager runs, asks it to copy our contents
    /// (ConvertSelection CLIPBOARD_MANAGER → SAVE_TARGETS) and serves its requests until it reports
    /// back and has read the contents, or the timeout passes. Returns whether it took them.
    /// </summary>
    public bool HandOverToClipboardManager()
    {
        nint display = _platform.Display;
        if (!IsOwner(X11Selection.Clipboard) || Xlib.XGetSelectionOwner(display, Atoms.ClipboardManager) == 0)
        {
            return false;
        }
        int servedBefore = ServedContentRequests;
        nuint window = Window;
        Xlib.XConvertSelection(display, Atoms.ClipboardManager, Atoms.SaveTargets, Atoms.GpuiSelection, window, Xlib.CurrentTime);
        long deadline = Environment.TickCount64 + (long)HandoverTimeout.TotalMilliseconds;
        bool notified = false;
        while (true)
        {
            long remaining = deadline - Environment.TickCount64;
            if (remaining <= 0 || !_platform.WaitForEvent((in XEvent e) =>
                    (e.Type == Xlib.SelectionNotify && e.Window == window && e.NotifySelection == Atoms.ClipboardManager)
                    || (e.Type == Xlib.SelectionRequest && e.Window == window),
                    TimeSpan.FromMilliseconds(remaining), out XEvent evt))
            {
                return false;
            }
            if (evt.Type == Xlib.SelectionRequest)
            {
                HandleSelectionRequest(evt);
            }
            else
            {
                // Some managers report before they request the contents, so both must happen.
                notified = true;
            }
            if (notified && ServedContentRequests > servedBefore)
            {
                return true;
            }
        }
    }

    private bool SendData(nuint requestor, nuint property, nuint type, byte[] data)
    {
        if (data.Length <= _maxChunk)
        {
            _platform.SetProperty8(requestor, property, type, data);
            return true;
        }
        // INCR: announce the size, then send a chunk each time the requestor deletes the property.
        DropStaleTransfers();
        _outgoing.RemoveAll(t => t.Requestor == requestor && t.Property == property);
        Xlib.XSelectInput(_platform.Display, requestor, Xlib.PropertyChangeMask);
        _platform.SetProperty32(requestor, property, Atoms.Incr, [(nuint)data.Length]);
        _outgoing.Add(new IncrSend(requestor, property, type, data) { LastActivity = Environment.TickCount64 });
        return true;
    }

    private bool ContinueIncrSend(nuint requestor, nuint property)
    {
        int index = _outgoing.FindIndex(t => t.Requestor == requestor && t.Property == property);
        if (index < 0)
        {
            return false;
        }
        IncrSend transfer = _outgoing[index];
        int length = Math.Min(_maxChunk, transfer.Data.Length - transfer.Offset);
        _platform.SetProperty8(requestor, property, transfer.Type, transfer.Data.AsSpan(transfer.Offset, length));
        transfer.LastActivity = Environment.TickCount64;
        if (length == 0)
        {
            // The zero-length chunk has been written: the transfer is complete.
            _outgoing.RemoveAt(index);
            Xlib.XSelectInput(_platform.Display, requestor, 0);
            CompletedIncrSends++;
        }
        transfer.Offset += length;
        Xlib.XFlush(_platform.Display);
        return true;
    }

    private void DropStaleTransfers()
    {
        long now = Environment.TickCount64;
        _outgoing.RemoveAll(t => now - t.LastActivity > (long)IncrSendTimeout.TotalMilliseconds);
    }

    public void Dispose()
    {
        _outgoing.Clear();
        Xlib.XDestroyWindow(_platform.Display, Window);
    }

    private sealed class IncrSend(nuint requestor, nuint property, nuint type, byte[] data)
    {
        public nuint Requestor { get; } = requestor;
        public nuint Property { get; } = property;
        public nuint Type { get; } = type;
        public byte[] Data { get; } = data;
        public int Offset { get; set; }
        public long LastActivity { get; set; }
    }
}
