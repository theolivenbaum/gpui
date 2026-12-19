using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Gpui.Platform.Linux.DBus;

/// <summary>Which messages a signal subscription receives. Null fields match anything.</summary>
public sealed record DBusSignalMatch(string? Sender = null, string? Path = null, string? Interface = null, string? Member = null, string? Arg0 = null)
{
    /// <summary>The bus match rule (<c>type='signal',...</c>) for <c>AddMatch</c>.</summary>
    public string Rule
    {
        get
        {
            var rule = new StringBuilder("type='signal'");
            void Add(string key, string? value)
            {
                if (value is null)
                {
                    return;
                }
                if (value.Contains('\'') || value.Contains(','))
                {
                    throw new ArgumentException($"Match values can't contain quotes or commas: {value}");
                }
                rule.Append(',').Append(key).Append("='").Append(value).Append('\'');
            }
            Add("sender", Sender);
            Add("path", Path);
            Add("interface", Interface);
            Add("member", Member);
            Add("arg0", Arg0);
            return rule.ToString();
        }
    }

    /// <summary>
    /// Whether <paramref name="message"/> matches locally. A well-known <see cref="Sender"/> is left
    /// to the bus, since signals carry the sender's unique name.
    /// </summary>
    public bool Matches(DBusMessage message) =>
        message.Type == DBusMessageType.Signal
        && (Sender is null || !Sender.StartsWith(':') || Sender == message.Sender)
        && (Path is null || Path == message.Path)
        && (Interface is null || Interface == message.Interface)
        && (Member is null || Member == message.Member)
        && (Arg0 is null || (message.Body.Count > 0 && message.Body[0] is string arg0 && arg0 == Arg0));
}

/// <summary>
/// A connection to a D-Bus message bus over a unix socket, in pure C#: SASL EXTERNAL
/// authentication, message (un)marshalling, method calls with replies, signals and serving
/// method calls. No libdbus.
/// </summary>
/// <remarks>
/// Incoming messages are read by an async loop on the thread pool. Signal handlers and
/// <see cref="MethodCallHandler"/> run there, and call tasks complete there: UI code must hop to its
/// main thread itself. All methods are thread-safe.
/// </remarks>
[SupportedOSPlatform("linux")]
public sealed partial class DBusConnection : IAsyncDisposable, IDisposable
{
    public const string BusName = "org.freedesktop.DBus";
    public const string BusPath = "/org/freedesktop/DBus";
    public const string BusInterface = "org.freedesktop.DBus";

    /// <summary>How long method calls wait for a reply by default (libdbus uses 25 s).</summary>
    public static readonly TimeSpan DefaultCallTimeout = TimeSpan.FromSeconds(25);

    private readonly Socket _socket;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly ConcurrentDictionary<uint, TaskCompletionSource<DBusMessage>> _pending = new();
    private readonly List<(DBusSignalMatch Match, Action<DBusMessage> Handler)> _signalHandlers = [];
    private readonly CancellationTokenSource _closing = new();
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _serial;
    private int _disposed;

    private DBusConnection(Socket socket) => _socket = socket;

    /// <summary>The bus-assigned unique name (e.g. <c>:1.42</c>).</summary>
    public string UniqueName { get; private set; } = "";

    /// <summary>The server's GUID from authentication.</summary>
    public string ServerGuid { get; private set; } = "";

    /// <summary>Completes when the connection closes (disposed, or the bus went away).</summary>
    public Task Closed => _closed.Task;

    public bool IsConnected => !_closed.Task.IsCompleted;

    /// <summary>
    /// Serves incoming method calls (objects this connection exports). The handler sends replies
    /// itself, with <see cref="SendAsync"/>. Without a handler, calls get <c>UnknownMethod</c>
    /// errors; <c>org.freedesktop.DBus.Peer</c> is always answered.
    /// </summary>
    public Func<DBusMessage, Task>? MethodCallHandler { get; set; }

    /// <summary>The session bus address: <c>$DBUS_SESSION_BUS_ADDRESS</c>, else <c>$XDG_RUNTIME_DIR/bus</c> when it exists.</summary>
    public static string? SessionBusAddress
    {
        get
        {
            string? address = Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS");
            if (!string.IsNullOrEmpty(address))
            {
                return address;
            }
            string? runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            if (!string.IsNullOrEmpty(runtime) && File.Exists(Path.Combine(runtime, "bus")))
            {
                return "unix:path=" + Path.Combine(runtime, "bus");
            }
            return null;
        }
    }

    /// <summary>Connects to the session bus. Throws when there is none or it can't be reached.</summary>
    public static Task<DBusConnection> ConnectSessionAsync(CancellationToken cancellationToken = default) =>
        ConnectAsync(SessionBusAddress ?? throw new DBusException(DBusException.Disconnected, "No session bus address (DBUS_SESSION_BUS_ADDRESS is unset)."), cancellationToken);

    /// <summary>Connects to the bus at <paramref name="address"/> (<c>unix:path=...</c> or <c>unix:abstract=...</c>, <c>;</c>-separated alternatives).</summary>
    public static async Task<DBusConnection> ConnectAsync(string address, CancellationToken cancellationToken = default)
    {
        Exception? last = null;
        foreach (UnixDomainSocketEndPoint endpoint in ParseAddress(address))
        {
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                await socket.ConnectAsync(endpoint, cancellationToken).ConfigureAwait(false);
                var connection = new DBusConnection(socket);
                await connection.AuthenticateAsync(cancellationToken).ConfigureAwait(false);
                connection.StartReading();
                DBusMessage hello = await connection.CallAsync(DBusMessage.MethodCall(BusName, BusPath, BusInterface, "Hello"), cancellationToken: cancellationToken).ConfigureAwait(false);
                connection.UniqueName = (string)hello.Body[0];
                return connection;
            }
            catch (Exception e) when (e is SocketException or IOException or DBusException or DBusProtocolException)
            {
                socket.Dispose();
                last = e;
            }
        }
        throw last ?? new DBusException(DBusException.Disconnected, $"No usable transport in '{address}'.");
    }

    /// <summary>The unix socket endpoints in a D-Bus address.</summary>
    internal static List<UnixDomainSocketEndPoint> ParseAddress(string address)
    {
        var endpoints = new List<UnixDomainSocketEndPoint>();
        foreach (string entry in address.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = entry.IndexOf(':');
            if (colon < 0 || entry[..colon] != "unix")
            {
                continue;
            }
            foreach (string pair in entry[(colon + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                if (eq < 0)
                {
                    continue;
                }
                string key = pair[..eq];
                string value = Unescape(pair[(eq + 1)..]);
                if (key == "path")
                {
                    endpoints.Add(new UnixDomainSocketEndPoint(value));
                }
                else if (key == "abstract")
                {
                    endpoints.Add(new UnixDomainSocketEndPoint("\0" + value));
                }
            }
        }
        return endpoints;
    }

    private static string Unescape(string value)
    {
        if (!value.Contains('%'))
        {
            return value;
        }
        var bytes = new List<byte>(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '%' && i + 2 < value.Length)
            {
                bytes.Add(Convert.ToByte(value.Substring(i + 1, 2), 16));
                i += 2;
            }
            else
            {
                bytes.AddRange(Encoding.UTF8.GetBytes(value[i].ToString()));
            }
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    [LibraryImport("libc")]
    private static partial uint getuid();

    private async Task AuthenticateAsync(CancellationToken cancellationToken)
    {
        // SAFETY: getuid has no preconditions and can't fail.
        string uid = getuid().ToString(System.Globalization.CultureInfo.InvariantCulture);
        string hex = Convert.ToHexStringLower(Encoding.ASCII.GetBytes(uid));
        // The credentials byte (NUL) comes first; the server reads our uid from the socket.
        await SendRawAsync("\0AUTH EXTERNAL " + hex + "\r\n", cancellationToken).ConfigureAwait(false);
        string reply = await ReadLineAsync(cancellationToken).ConfigureAwait(false);
        if (!reply.StartsWith("OK ", StringComparison.Ordinal))
        {
            throw new DBusException(DBusException.Disconnected, $"Authentication failed: {reply}");
        }
        ServerGuid = reply[3..].Trim();
        await SendRawAsync("BEGIN\r\n", cancellationToken).ConfigureAwait(false);
    }

    private async Task SendRawAsync(string text, CancellationToken cancellationToken)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(text);
        int sent = 0;
        while (sent < bytes.Length)
        {
            sent += await _socket.SendAsync(bytes.AsMemory(sent), SocketFlags.None, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Reads one CRLF-terminated line byte by byte, so nothing after it is consumed.</summary>
    private async Task<string> ReadLineAsync(CancellationToken cancellationToken)
    {
        var line = new StringBuilder();
        byte[] one = new byte[1];
        while (true)
        {
            int read = await _socket.ReceiveAsync(one, SocketFlags.None, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                throw new DBusException(DBusException.Disconnected, "The bus closed the connection during authentication.");
            }
            if (one[0] == '\n' && line.Length > 0 && line[^1] == '\r')
            {
                return line.ToString(0, line.Length - 1);
            }
            line.Append((char)one[0]);
            if (line.Length > 16 * 1024)
            {
                throw new DBusProtocolException("Authentication line too long.");
            }
        }
    }

    private void StartReading() => _ = ReadLoopAsync();

    private async Task ReadLoopAsync()
    {
        byte[] prefix = new byte[16];
        Exception? error = null;
        try
        {
            while (!_closing.IsCancellationRequested)
            {
                if (!await ReceiveExactlyAsync(prefix).ConfigureAwait(false))
                {
                    break;
                }
                int length = DBusMessage.MessageLength(prefix);
                byte[] data = new byte[length];
                prefix.CopyTo(data, 0);
                if (!await ReceiveExactlyAsync(data.AsMemory(16)).ConfigureAwait(false))
                {
                    break;
                }
                Dispatch(DBusMessage.Parse(data));
            }
        }
        catch (Exception e) when (e is SocketException or IOException or ObjectDisposedException or OperationCanceledException or DBusProtocolException)
        {
            error = e;
        }
        Shutdown(error);
    }

    private async Task<bool> ReceiveExactlyAsync(Memory<byte> buffer)
    {
        int received = 0;
        while (received < buffer.Length)
        {
            int read = await _socket.ReceiveAsync(buffer[received..], SocketFlags.None, _closing.Token).ConfigureAwait(false);
            if (read == 0)
            {
                return false;
            }
            received += read;
        }
        return true;
    }

    private void Dispatch(DBusMessage message)
    {
        switch (message.Type)
        {
            case DBusMessageType.MethodReturn or DBusMessageType.Error:
                if (message.ReplySerial is { } serial && _pending.TryRemove(serial, out TaskCompletionSource<DBusMessage>? pending))
                {
                    if (message.Type == DBusMessageType.Error)
                    {
                        pending.TrySetException(new DBusException(message.ErrorName ?? DBusException.Failed, message.FirstString));
                    }
                    else
                    {
                        pending.TrySetResult(message);
                    }
                }
                break;
            case DBusMessageType.Signal:
            {
                (DBusSignalMatch, Action<DBusMessage>)[] handlers;
                lock (_signalHandlers)
                {
                    handlers = [.. _signalHandlers];
                }
                foreach ((DBusSignalMatch match, Action<DBusMessage> handler) in handlers)
                {
                    if (match.Matches(message))
                    {
                        handler(message);
                    }
                }
                break;
            }
            case DBusMessageType.MethodCall:
                _ = HandleMethodCallAsync(message);
                break;
            case DBusMessageType.Invalid:
                break;
            default:
                break;
        }
    }

    private async Task HandleMethodCallAsync(DBusMessage call)
    {
        bool wantsReply = (call.Flags & DBusMessageFlags.NoReplyExpected) == 0;
        try
        {
            if (call.Interface == "org.freedesktop.DBus.Peer")
            {
                if (wantsReply)
                {
                    await SendAsync(call.Member == "Ping" ? call.CreateReply() : call.CreateError(DBusException.UnknownMethod, call.Member)).ConfigureAwait(false);
                }
                return;
            }
            if (MethodCallHandler is { } handler)
            {
                await handler(call).ConfigureAwait(false);
            }
            else if (wantsReply)
            {
                await SendAsync(call.CreateError(DBusException.UnknownMethod, $"No such method {call.Interface}.{call.Member}")).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (wantsReply && IsConnected)
            {
                try
                {
                    await SendAsync(call.CreateError(DBusException.Failed, e.Message)).ConfigureAwait(false);
                }
                catch (DBusException)
                {
                }
            }
        }
    }

    /// <summary>Sends <paramref name="message"/>, assigning its serial (which is returned).</summary>
    public async Task<uint> SendAsync(DBusMessage message, CancellationToken cancellationToken = default)
    {
        uint serial = NextSerial();
        message.Serial = serial;
        await SendBytesAsync(message.Serialize(serial), cancellationToken).ConfigureAwait(false);
        return serial;
    }

    private uint NextSerial()
    {
        uint serial = (uint)Interlocked.Increment(ref _serial);
        // Serial 0 is invalid; skip it when the counter wraps.
        return serial != 0 ? serial : (uint)Interlocked.Increment(ref _serial);
    }

    private async Task SendBytesAsync(byte[] bytes, CancellationToken cancellationToken)
    {
        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!IsConnected)
            {
                throw new DBusException(DBusException.Disconnected, "The connection is closed.");
            }
            int sent = 0;
            while (sent < bytes.Length)
            {
                sent += await _socket.SendAsync(bytes.AsMemory(sent), SocketFlags.None, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            throw new DBusException(DBusException.Disconnected, e.Message);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    /// <summary>Sends a method call and waits for its return. Error replies throw <see cref="DBusException"/>.</summary>
    public async Task<DBusMessage> CallAsync(DBusMessage call, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        if (call.Type != DBusMessageType.MethodCall || (call.Flags & DBusMessageFlags.NoReplyExpected) != 0)
        {
            throw new ArgumentException("Only method calls that expect a reply have one.", nameof(call));
        }
        var reply = new TaskCompletionSource<DBusMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Register before sending: the reply can arrive before SendAsync returns.
        uint serial = NextSerial();
        _pending[serial] = reply;
        call.Serial = serial;
        byte[] bytes = call.Serialize(serial);
        try
        {
            await SendBytesAsync(bytes, cancellationToken).ConfigureAwait(false);
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(timeout ?? DefaultCallTimeout);
            try
            {
                return await reply.Task.WaitAsync(timeoutSource.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new DBusException(DBusException.NoReply, $"No reply to {call.Interface}.{call.Member} within the timeout.");
            }
        }
        finally
        {
            _pending.TryRemove(serial, out _);
        }
    }

    /// <summary>Calls a method and returns its reply.</summary>
    public Task<DBusMessage> CallAsync(string destination, string path, string iface, string member, string signature = "", params object[] body) =>
        CallAsync(DBusMessage.MethodCall(destination, path, iface, member, signature, body));

    /// <summary>
    /// Subscribes <paramref name="handler"/> to signals matching <paramref name="match"/>: registers the
    /// local handler, then the bus match rule (so no matching signal sent after this returns is
    /// missed). Dispose the result to unsubscribe.
    /// </summary>
    public async Task<IDisposable> SubscribeAsync(DBusSignalMatch match, Action<DBusMessage> handler, CancellationToken cancellationToken = default)
    {
        (DBusSignalMatch, Action<DBusMessage>) entry = (match, handler);
        lock (_signalHandlers)
        {
            _signalHandlers.Add(entry);
        }
        try
        {
            await CallAsync(DBusMessage.MethodCall(BusName, BusPath, BusInterface, "AddMatch", "s", match.Rule), cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            RemoveHandler(entry);
            throw;
        }
        return new Subscription(this, entry);
    }

    private bool RemoveHandler((DBusSignalMatch, Action<DBusMessage>) entry)
    {
        lock (_signalHandlers)
        {
            return _signalHandlers.Remove(entry);
        }
    }

    private sealed class Subscription(DBusConnection connection, (DBusSignalMatch Match, Action<DBusMessage> Handler) entry) : IDisposable
    {
        public void Dispose()
        {
            if (connection.RemoveHandler(entry) && connection.IsConnected)
            {
                var remove = DBusMessage.MethodCall(BusName, BusPath, BusInterface, "RemoveMatch", "s", entry.Match.Rule);
                _ = connection.CallAsync(remove).ContinueWith(static t => _ = t.Exception, TaskScheduler.Default);
            }
        }
    }

    /// <summary>Asks the bus for a well-known name. Returns the <c>RequestName</c> result (1 = primary owner).</summary>
    public async Task<uint> RequestNameAsync(string name, uint flags = 0x4 /* DO_NOT_QUEUE */)
    {
        DBusMessage reply = await CallAsync(BusName, BusPath, BusInterface, "RequestName", "su", name, flags).ConfigureAwait(false);
        return (uint)reply.Body[0];
    }

    /// <summary>Whether <paramref name="name"/> has an owner on the bus right now.</summary>
    public async Task<bool> NameHasOwnerAsync(string name)
    {
        DBusMessage reply = await CallAsync(BusName, BusPath, BusInterface, "NameHasOwner", "s", name).ConfigureAwait(false);
        return (bool)reply.Body[0];
    }

    private void Shutdown(Exception? error)
    {
        if (!_closed.TrySetResult())
        {
            return;
        }
        var disconnected = new DBusException(DBusException.Disconnected, error?.Message ?? "The connection closed.");
        foreach (uint serial in _pending.Keys)
        {
            if (_pending.TryRemove(serial, out TaskCompletionSource<DBusMessage>? pending))
            {
                pending.TrySetException(disconnected);
            }
        }
        try
        {
            _socket.Shutdown(SocketShutdown.Both);
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
        }
        _socket.Dispose();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        _closing.Cancel();
        Shutdown(null);
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
