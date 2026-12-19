using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Gpui.Scheduler;

namespace Gpui.Platform.Linux.Wayland;

/// <summary>
/// The CLIPBOARD selection through wl_data_device: offers we receive (other clients' copies) and a
/// wl_data_source for our own copies. Port of <c>wayland/clipboard.rs</c>, text only.
/// </summary>
/// <remarks>TODO(port): primary selection (zwp_primary_selection), images and file lists, drag and drop.</remarks>
[SupportedOSPlatform("linux")]
internal sealed unsafe class WaylandClipboard(WaylandPlatform platform)
{
    /// <summary>MIME types we offer and accept for text, most preferred first.</summary>
    internal static readonly string[] TextMimeTypes = ["text/plain;charset=utf-8", "UTF8_STRING", "text/plain", "TEXT", "STRING"];

    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(1);

    private readonly Dictionary<nint, List<string>> _offerMimeTypes = [];
    private nint _selectionOffer;
    private nint _dragOffer;
    private nint _source;
    private ClipboardItem? _sourceItem;
    private ClipboardItem? _local;

    /// <summary>MIME types of the current selection offer (from another client or ourselves).</summary>
    internal IReadOnlyList<string> SelectionMimeTypes => MimeTypes(_selectionOffer);

    private IReadOnlyList<string> MimeTypes(nint offer) =>
        offer != 0 && _offerMimeTypes.TryGetValue(offer, out List<string>? mimes) ? mimes : [];

    internal bool OwnsSelection => _source != 0;

    // ---- events -------------------------------------------------------------------------

    internal void OnDataOffer(nint offer)
    {
        _offerMimeTypes[offer] = [];
        Proxy.AddListener(offer, Listeners.DataOffer, platform.SelfHandle);
    }

    internal void OnOfferMimeType(nint offer, string mimeType)
    {
        if (_offerMimeTypes.TryGetValue(offer, out List<string>? mimes))
        {
            mimes.Add(mimeType);
        }
    }

    internal void OnSelection(nint offer)
    {
        if (_selectionOffer != 0 && _selectionOffer != offer)
        {
            DestroyOffer(_selectionOffer);
        }
        _selectionOffer = offer;
    }

    internal void OnDragEnter(nint offer)
    {
        // TODO(port): FileDropEvent from text/uri-list offers.
        if (_dragOffer != 0 && _dragOffer != offer)
        {
            DestroyOffer(_dragOffer);
        }
        _dragOffer = offer;
    }

    internal void OnDragLeave()
    {
        if (_dragOffer != 0)
        {
            DestroyOffer(_dragOffer);
            _dragOffer = 0;
        }
    }

    internal void OnSourceSend(nint source, string mimeType, int fd)
    {
        if (source != _source || _sourceItem is null || Array.IndexOf(TextMimeTypes, mimeType) < 0)
        {
            Posix.close(fd);
            return;
        }
        // Writing can block until the receiver reads, so it happens on the background executor.
        byte[] bytes = Encoding.UTF8.GetBytes(_sourceItem.Text);
        platform.Dispatcher.Dispatch(new Runnable(static state =>
        {
            var (fd, bytes) = ((int, byte[]))state!;
            WriteAll(fd, bytes);
            Posix.close(fd);
        }, (fd, bytes)), Priority.Medium);
    }

    internal void OnSourceCancelled(nint source)
    {
        Proxy.Destroy(source, Op.DataSourceDestroy);
        if (source == _source)
        {
            _source = 0;
            _sourceItem = null;
        }
    }

    private void DestroyOffer(nint offer)
    {
        _offerMimeTypes.Remove(offer);
        Proxy.Destroy(offer, Op.DataOfferDestroy);
    }

    // ---- requests -------------------------------------------------------------------------

    public void Write(ClipboardItem item)
    {
        nint device = platform.DataDevice;
        if (device == 0)
        {
            // No seat or no data device manager: keep it in-process.
            _local = item;
            return;
        }
        nint source = Proxy.Create(platform.DataDeviceManager, Op.DataDeviceManagerCreateDataSource, Protocol.DataSource, WlArgument.NewId);
        Proxy.AddListener(source, Listeners.DataSource, platform.SelfHandle);
        foreach (string mime in TextMimeTypes)
        {
            Proxy.SendString(source, Op.DataSourceOffer, mime);
        }
        Proxy.Send(device, Op.DataDeviceSetSelection, WlArgument.Ptr(source), WlArgument.UInt(platform.LastInputSerial));
        if (_source != 0)
        {
            Proxy.Destroy(_source, Op.DataSourceDestroy);
        }
        _source = source;
        _sourceItem = item;
        platform.Flush();
    }

    public ClipboardItem? Read()
    {
        if (platform.DataDevice == 0)
        {
            return _local;
        }
        // Catch up with selection changes the compositor has already sent: a client like wl-copy
        // can replace its selection right after setting it, and the older offer then reads empty.
        platform.Roundtrip();
        for (int attempt = 0; ; attempt++)
        {
            if (_source != 0)
            {
                return _sourceItem;
            }
            nint offer = _selectionOffer;
            ClipboardItem? item = ReadOffer(offer);
            if (item is { Text.Length: > 0 } || attempt == 1)
            {
                return item;
            }
            platform.Roundtrip();
            if (_selectionOffer == offer)
            {
                return item;
            }
        }
    }

    private ClipboardItem? ReadOffer(nint offer)
    {
        if (offer == 0)
        {
            return null;
        }
        string? mime = TextMimeTypes.FirstOrDefault(MimeTypes(offer).Contains);
        if (mime is null)
        {
            return null;
        }
        int* fds = stackalloc int[2];
        // SAFETY: pipe2 writes two descriptors into the stack array.
        if (Posix.pipe2(fds, Posix.O_CLOEXEC) != 0)
        {
            return null;
        }
        Proxy.SendString(offer, Op.DataOfferReceive, mime, WlArgument.Int(fds[1]));
        // libwayland dups the fd while marshalling; the source client holds the write end now.
        Posix.close(fds[1]);
        platform.Flush();
        byte[]? bytes = ReadAll(fds[0], ReadTimeout);
        Posix.close(fds[0]);
        return bytes is null ? null : new ClipboardItem(Encoding.UTF8.GetString(bytes));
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
        if (_source != 0)
        {
            Proxy.Destroy(_source, Op.DataSourceDestroy);
            _source = 0;
        }
        foreach (nint offer in _offerMimeTypes.Keys.ToArray())
        {
            DestroyOffer(offer);
        }
        _selectionOffer = 0;
        _dragOffer = 0;
    }
}
