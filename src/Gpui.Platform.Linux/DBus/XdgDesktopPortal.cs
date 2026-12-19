using System.Runtime.Versioning;

namespace Gpui.Platform.Linux.DBus;

/// <summary>How a portal request ended.</summary>
public enum PortalOutcome : byte
{
    /// <summary>The user made a choice (or the request needed none).</summary>
    Success,
    /// <summary>The user dismissed the dialog.</summary>
    Cancelled,
    /// <summary>The portal answered with an error, or ended the interaction some other way.</summary>
    Failed,
    /// <summary>There is no session bus, no portal, or no backend for the interface: use a fallback.</summary>
    Unavailable,
}

/// <summary>A portal request's outcome and, on <see cref="PortalOutcome.Success"/>, its value.</summary>
public readonly record struct PortalReply<T>(PortalOutcome Outcome, T? Value)
{
    public static PortalReply<T> Unavailable => new(PortalOutcome.Unavailable, default);
}

/// <summary>
/// The XDG desktop portal (<c>org.freedesktop.portal.Desktop</c>) over the session bus, as the Rust
/// backend uses it through ashpd: <c>FileChooser</c> (OpenFile/SaveFile), <c>OpenURI</c> and
/// <c>Settings</c> (color-scheme). Shared by the X11 and Wayland platforms.
/// </summary>
/// <remarks>
/// The bus connection is made on first use and kept; when there is no bus or no portal, requests
/// report <see cref="PortalOutcome.Unavailable"/> quickly so callers can fall back (zenity/kdialog,
/// xdg-open). Results complete on the thread pool.
/// </remarks>
[SupportedOSPlatform("linux")]
public sealed partial class XdgDesktopPortal : IDisposable
{
    public const string ServiceName = "org.freedesktop.portal.Desktop";
    public const string ObjectPath = "/org/freedesktop/portal/desktop";
    public const string FileChooserInterface = "org.freedesktop.portal.FileChooser";
    public const string OpenUriInterface = "org.freedesktop.portal.OpenURI";
    public const string SettingsInterface = "org.freedesktop.portal.Settings";
    public const string RequestInterface = "org.freedesktop.portal.Request";
    public const string AppearanceNamespace = "org.freedesktop.appearance";
    public const string ColorSchemeKey = "color-scheme";

    private readonly string? _address;
    private readonly object _lock = new();
    private Task<DBusConnection?>? _connection;
    private int _token;
    private bool _disposed;

    /// <summary>A portal on the bus at <paramref name="address"/> (default: the session bus).</summary>
    public XdgDesktopPortal(string? address = null) => _address = address;

    /// <summary>The connection, or null when the bus can't be reached. Retried after the bus goes away.</summary>
    public Task<DBusConnection?> ConnectionAsync()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_connection is null || (_connection.IsCompletedSuccessfully && _connection.Result is { IsConnected: false }))
            {
                _connection = ConnectAsync();
            }
            return _connection;
        }
    }

    private async Task<DBusConnection?> ConnectAsync()
    {
        string? address = _address ?? DBusConnection.SessionBusAddress;
        if (address is null)
        {
            return null;
        }
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            return await DBusConnection.ConnectAsync(address, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is DBusException or DBusProtocolException or System.Net.Sockets.SocketException or IOException or OperationCanceledException)
        {
            return null;
        }
    }

    private static bool IsUnavailable(DBusException e) => e.ErrorName is DBusException.ServiceUnknown or DBusException.UnknownMethod
        or DBusException.UnknownInterface or DBusException.UnknownObject or DBusException.Disconnected or DBusException.NoReply
        or "org.freedesktop.DBus.Error.NameHasNoOwner" or "org.freedesktop.DBus.Error.ServiceNotFound";

    /// <summary>The object path the portal will use for a request made with <paramref name="token"/> (so we subscribe before calling).</summary>
    internal static string RequestPath(string uniqueName, string token) =>
        "/org/freedesktop/portal/desktop/request/" + uniqueName.TrimStart(':').Replace('.', '_') + "/" + token;

    /// <summary>
    /// Calls a request-style portal method (one returning a <c>Request</c> handle) and waits for its
    /// <c>Response</c> signal. <paramref name="options"/> gets a <c>handle_token</c>.
    /// </summary>
    private async Task<PortalReply<Dictionary<object, object>>> RequestAsync(string iface, string member, string signature, object[] args, Dictionary<string, DBusVariant> options, CancellationToken cancellationToken,
        IReadOnlyList<Microsoft.Win32.SafeHandles.SafeFileHandle>? fds = null, Action<string>? requestHandle = null)
    {
        DBusConnection? bus = await ConnectionAsync().ConfigureAwait(false);
        if (bus is null)
        {
            return PortalReply<Dictionary<object, object>>.Unavailable;
        }
        string token = "gpui" + Interlocked.Increment(ref _token).ToString(System.Globalization.CultureInfo.InvariantCulture);
        options["handle_token"] = DBusVariant.String(token);
        string expected = RequestPath(bus.UniqueName, token);
        var response = new TaskCompletionSource<DBusMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Old portals (before handle_token) pick their own path, which we learn from the reply, and
        // the response can be read before the reply's continuation runs: keep responses for other
        // paths until the handle is known. The portal sends Response only to the requester.
        var early = new List<DBusMessage>();
        string? handle = null;
        void OnResponse(DBusMessage signal)
        {
            lock (early)
            {
                if (signal.Path == expected || signal.Path == handle)
                {
                    response.TrySetResult(signal);
                }
                else if (handle is null)
                {
                    early.Add(signal);
                }
            }
        }
        IDisposable? subscription = null;
        try
        {
            subscription = await bus.SubscribeAsync(new DBusSignalMatch(ServiceName, null, RequestInterface, "Response"), OnResponse, cancellationToken).ConfigureAwait(false);
            if (fds is { Count: > 0 } && !bus.SupportsUnixFds)
            {
                return PortalReply<Dictionary<object, object>>.Unavailable;
            }
            var call = new DBusMessage
            {
                Type = DBusMessageType.MethodCall,
                Destination = ServiceName,
                Path = ObjectPath,
                Interface = iface,
                Member = member,
                Signature = signature,
                Body = [.. args, options],
                UnixFdHandles = fds ?? [],
            };
            DBusMessage reply = await bus.CallAsync(call, cancellationToken: cancellationToken).ConfigureAwait(false);
            lock (early)
            {
                handle = ((DBusObjectPath)reply.Body[0]).Value;
                requestHandle?.Invoke(handle);
                if (early.Find(m => m.Path == handle) is { } arrived)
                {
                    response.TrySetResult(arrived);
                }
                early.Clear();
            }
            DBusMessage signal = await response.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            uint code = (uint)signal.Body[0];
            var results = signal.Body.Count > 1 ? (Dictionary<object, object>)signal.Body[1] : [];
            return code switch
            {
                0 => new(PortalOutcome.Success, results),
                1 => new(PortalOutcome.Cancelled, results),
                _ => new(PortalOutcome.Failed, results),
            };
        }
        catch (DBusException e) when (IsUnavailable(e))
        {
            return PortalReply<Dictionary<object, object>>.Unavailable;
        }
        catch (DBusException)
        {
            return new(PortalOutcome.Failed, null);
        }
        finally
        {
            subscription?.Dispose();
        }
    }

    /// <summary>
    /// <c>FileChooser.OpenFile</c>: the chosen paths (file URIs converted to local paths).
    /// <paramref name="parentWindow"/> is the portal's window identifier (<c>x11:&lt;hex xid&gt;</c>, or "").
    /// </summary>
    public async Task<PortalReply<IReadOnlyList<string>>> OpenFileAsync(string parentWindow, PathPromptOptions options, CancellationToken cancellationToken = default)
    {
        bool directories = options.Directories && !options.Files;
        string title = directories ? "Open Folder" : "Open File";
        var dict = new Dictionary<string, DBusVariant>
        {
            ["modal"] = DBusVariant.Bool(true),
            ["multiple"] = DBusVariant.Bool(options.Multiple),
            ["directory"] = DBusVariant.Bool(directories),
        };
        if (options.Prompt is { } prompt)
        {
            dict["accept_label"] = DBusVariant.String(prompt);
        }
        PortalReply<Dictionary<object, object>> reply = await RequestAsync(FileChooserInterface, "OpenFile", "ssa{sv}", [parentWindow, title], dict, cancellationToken).ConfigureAwait(false);
        return reply.Outcome == PortalOutcome.Success ? new(PortalOutcome.Success, UriPaths(reply.Value!)) : new(reply.Outcome, null);
    }

    /// <summary><c>FileChooser.SaveFile</c>: the chosen path.</summary>
    public async Task<PortalReply<string>> SaveFileAsync(string parentWindow, string directory, string? suggestedName, CancellationToken cancellationToken = default)
    {
        var dict = new Dictionary<string, DBusVariant>
        {
            ["modal"] = DBusVariant.Bool(true),
            ["current_folder"] = DBusVariant.ByteString(directory),
        };
        if (suggestedName is not null)
        {
            dict["current_name"] = DBusVariant.String(suggestedName);
        }
        PortalReply<Dictionary<object, object>> reply = await RequestAsync(FileChooserInterface, "SaveFile", "ssa{sv}", [parentWindow, "Save File"], dict, cancellationToken).ConfigureAwait(false);
        if (reply.Outcome != PortalOutcome.Success)
        {
            return new(reply.Outcome, null);
        }
        List<string> paths = UriPaths(reply.Value!);
        return paths.Count > 0 ? new(PortalOutcome.Success, paths[0]) : new(PortalOutcome.Cancelled, null);
    }

    /// <summary>The local paths in a FileChooser response's <c>uris</c> (non-file URIs are skipped, as in Rust).</summary>
    internal static List<string> UriPaths(Dictionary<object, object> results)
    {
        var paths = new List<string>();
        if (results.TryGetValue("uris", out object? value) && value is DBusVariant { Value: object[] uris })
        {
            foreach (object uri in uris)
            {
                if (uri is string text && Uri.TryCreate(text, UriKind.Absolute, out Uri? parsed) && parsed.IsFile)
                {
                    paths.Add(parsed.LocalPath);
                }
            }
        }
        return paths;
    }

    /// <summary><c>OpenURI.OpenURI</c>: asks the desktop to open <paramref name="uri"/> with the default handler.</summary>
    public async Task<PortalOutcome> OpenUriAsync(string parentWindow, string uri, string? activationToken = null, CancellationToken cancellationToken = default)
    {
        PortalReply<Dictionary<object, object>> reply = await RequestAsync(OpenUriInterface, "OpenURI", "ssa{sv}", [parentWindow, uri], ActivationOptions(activationToken), cancellationToken).ConfigureAwait(false);
        return reply.Outcome;
    }

    public const string InhibitInterface = "org.freedesktop.portal.Inhibit";

    /// <summary><c>Inhibit</c>'s flag for suspending (idle sleep), the one Rust's <c>prevent_idle_sleep</c> asks for.</summary>
    public const uint InhibitSuspend = 4;

    /// <summary>
    /// <c>Inhibit.Inhibit</c> (Rust's <c>inhibit_idle_sleep</c>): asks the desktop not to do what <paramref name="flags"/>
    /// names (logout 1, user switch 2, suspend 4, idle 8) for <paramref name="reason"/>. On success the result holds the
    /// request handle; <see cref="CloseRequestAsync"/> on it ends the inhibition.
    /// </summary>
    public async Task<PortalReply<string>> InhibitAsync(string parentWindow, uint flags, string reason, CancellationToken cancellationToken = default)
    {
        string? handle = null;
        PortalReply<Dictionary<object, object>> reply = await RequestAsync(InhibitInterface, "Inhibit", "sua{sv}", [parentWindow, flags],
            new() { ["reason"] = DBusVariant.String(reason) }, cancellationToken, requestHandle: h => handle = h).ConfigureAwait(false);
        return new(reply.Outcome, reply.Outcome == PortalOutcome.Success ? handle : null);
    }

    /// <summary><c>Request.Close</c> on <paramref name="handle"/>: ends an inhibition (or cancels a pending request).</summary>
    public async Task CloseRequestAsync(string handle)
    {
        if (await ConnectionAsync().ConfigureAwait(false) is not { } bus)
        {
            return;
        }
        try
        {
            await bus.CallAsync(DBusMessage.MethodCall(ServiceName, handle, RequestInterface, "Close")).ConfigureAwait(false);
        }
        catch (DBusException)
        {
            // The portal is gone, and the inhibition with it.
        }
    }

    /// <summary>The <c>activation_token</c> option (OpenURI version 4) when there is a token.</summary>
    private static Dictionary<string, DBusVariant> ActivationOptions(string? activationToken) =>
        activationToken is null ? [] : new() { ["activation_token"] = DBusVariant.String(activationToken) };

    private const int OPath = 0x200000, OCloexec = 0x80000;

    [System.Runtime.InteropServices.LibraryImport("libc", SetLastError = true, StringMarshalling = System.Runtime.InteropServices.StringMarshalling.Utf8)]
    private static partial int open(string path, int flags);

    /// <summary>An <c>O_PATH</c> descriptor for <paramref name="path"/> (what the portal's fd arguments accept), or null.</summary>
    internal static Microsoft.Win32.SafeHandles.SafeFileHandle? OpenPathHandle(string path)
    {
        // SAFETY: open has no memory preconditions; a negative result is checked.
        int fd = open(path, OPath | OCloexec);
        return fd < 0 ? null : new Microsoft.Win32.SafeHandles.SafeFileHandle(fd, ownsHandle: true);
    }

    /// <summary>
    /// <c>OpenURI.OpenFile</c>/<c>OpenDirectory</c>: hands the portal a descriptor for <paramref name="path"/>
    /// (unix fd passing), so sandboxed apps can open files the portal can't see by name. OpenDirectory
    /// shows the file in its folder (Rust's <c>reveal_path</c>).
    /// </summary>
    private async Task<PortalOutcome> OpenPathAsync(string member, string parentWindow, string path, string? activationToken, CancellationToken cancellationToken)
    {
        using Microsoft.Win32.SafeHandles.SafeFileHandle? handle = OpenPathHandle(path);
        if (handle is null)
        {
            return PortalOutcome.Failed;
        }
        PortalReply<Dictionary<object, object>> reply = await RequestAsync(OpenUriInterface, member, "sha{sv}", [parentWindow, new DBusUnixFd(0)], ActivationOptions(activationToken), cancellationToken, [handle]).ConfigureAwait(false);
        return reply.Outcome;
    }

    /// <summary><c>OpenURI.OpenFile</c> with a descriptor for <paramref name="path"/>: opens it with the default application.</summary>
    public Task<PortalOutcome> OpenFileAsync(string parentWindow, string path, CancellationToken cancellationToken = default) =>
        OpenPathAsync("OpenFile", parentWindow, path, null, cancellationToken);

    /// <summary><c>OpenURI.OpenDirectory</c> with a descriptor for <paramref name="path"/>: shows it in the file manager.</summary>
    public Task<PortalOutcome> OpenDirectoryAsync(string parentWindow, string path, string? activationToken = null, CancellationToken cancellationToken = default) =>
        OpenPathAsync("OpenDirectory", parentWindow, path, activationToken, cancellationToken);

    /// <summary>Maps the portal's <c>color-scheme</c> (0 no preference, 1 prefer dark, 2 prefer light) to an appearance, as Rust does.</summary>
    public static WindowAppearance AppearanceFromColorScheme(uint scheme) => scheme == 1 ? WindowAppearance.Dark : WindowAppearance.Light;

    private static uint? ColorSchemeValue(object value) => value switch
    {
        DBusVariant variant => ColorSchemeValue(variant.Innermost),
        uint u => u,
        int i when i >= 0 => (uint)i,
        _ => null,
    };

    /// <summary>Reads <c>org.freedesktop.appearance color-scheme</c> (<c>ReadOne</c>, falling back to the deprecated <c>Read</c>). Null if unavailable.</summary>
    public async Task<WindowAppearance?> ReadAppearanceAsync(CancellationToken cancellationToken = default)
    {
        DBusConnection? bus = await ConnectionAsync().ConfigureAwait(false);
        if (bus is null)
        {
            return null;
        }
        foreach (string member in (string[])["ReadOne", "Read"])
        {
            try
            {
                DBusMessage reply = await bus.CallAsync(DBusMessage.MethodCall(ServiceName, ObjectPath, SettingsInterface, member, "ss", AppearanceNamespace, ColorSchemeKey), cancellationToken: cancellationToken).ConfigureAwait(false);
                return reply.Body.Count > 0 && ColorSchemeValue(reply.Body[0]) is { } scheme ? AppearanceFromColorScheme(scheme) : null;
            }
            catch (DBusException e) when (e.ErrorName == DBusException.UnknownMethod && member == "ReadOne")
            {
                // Settings version 1 has only Read.
            }
            catch (DBusException)
            {
                return null;
            }
        }
        return null;
    }

    /// <summary>
    /// Calls <paramref name="changed"/> (on the thread pool) whenever <c>color-scheme</c> changes.
    /// Null when the bus is unreachable. Dispose the result to stop.
    /// </summary>
    public async Task<IDisposable?> WatchAppearanceAsync(Action<WindowAppearance> changed, CancellationToken cancellationToken = default)
    {
        DBusConnection? bus = await ConnectionAsync().ConfigureAwait(false);
        if (bus is null)
        {
            return null;
        }
        try
        {
            return await bus.SubscribeAsync(new DBusSignalMatch(ServiceName, ObjectPath, SettingsInterface, "SettingChanged", AppearanceNamespace), signal =>
            {
                if (signal.Signature == "ssv" && (string)signal.Body[1] == ColorSchemeKey && ColorSchemeValue(signal.Body[2]) is { } scheme)
                {
                    changed(AppearanceFromColorScheme(scheme));
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (DBusException)
        {
            return null;
        }
    }

    public const string GnomeInterfaceNamespace = "org.gnome.desktop.interface";
    public const string GnomeWmPreferencesNamespace = "org.gnome.desktop.wm.preferences";

    /// <summary>Reads one setting (<c>ReadOne</c>, else the deprecated <c>Read</c>) and unwraps its variants. Null if unavailable.</summary>
    public async Task<object?> ReadSettingAsync(string ns, string key, CancellationToken cancellationToken = default)
    {
        DBusConnection? bus = await ConnectionAsync().ConfigureAwait(false);
        if (bus is null)
        {
            return null;
        }
        foreach (string member in (string[])["ReadOne", "Read"])
        {
            try
            {
                DBusMessage reply = await bus.CallAsync(DBusMessage.MethodCall(ServiceName, ObjectPath, SettingsInterface, member, "ss", ns, key), cancellationToken: cancellationToken).ConfigureAwait(false);
                return reply.Body.Count > 0 ? Unwrap(reply.Body[0]) : null;
            }
            catch (DBusException e) when (e.ErrorName == DBusException.UnknownMethod && member == "ReadOne")
            {
                // Settings version 1 has only Read.
            }
            catch (DBusException)
            {
                return null;
            }
        }
        return null;
    }

    private static object Unwrap(object value) => value is DBusVariant variant ? Unwrap(variant.Value) : value;

    /// <summary>GNOME's <c>text-scaling-factor</c> as GPUI uses it: clamped to [0.5, 3], null when it isn't a factor (Rust's <c>text_scale_factor</c>).</summary>
    public static float? TextScaleFactor(double value) =>
        !double.IsFinite(value) || value <= 0 ? null : Math.Clamp((float)value, 0.5f, 3f);

    public const string FontAntialiasingKey = "font-antialiasing";
    public const string FontRgbaOrderKey = "font-rgba-order";

    /// <summary>
    /// The rendering mode for GNOME's <c>font-antialiasing</c> and <c>font-rgba-order</c> (Rust's
    /// <c>text_rendering_mode</c>): <c>rgba</c> with an RGB panel (the default without an order) is subpixel, other
    /// panels and <c>none</c>/<c>grayscale</c> are grayscale (GPUI has no unantialiased mode, and its rasterizer
    /// only makes horizontal RGB masks). Null when the antialiasing isn't a known value.
    /// </summary>
    public static SystemTextRenderingMode? TextRenderingMode(string? antialiasing, string? order) => antialiasing switch
    {
        "none" or "grayscale" => SystemTextRenderingMode.Grayscale,
        "rgba" => order is "bgr" or "vrgb" or "vbgr" ? SystemTextRenderingMode.Grayscale : SystemTextRenderingMode.Subpixel,
        _ => null,
    };

    private async Task<SystemTextRenderingMode?> ReadTextRenderingModeAsync() =>
        TextRenderingMode(
            await ReadSettingAsync(GnomeInterfaceNamespace, FontAntialiasingKey).ConfigureAwait(false) as string,
            await ReadSettingAsync(GnomeInterfaceNamespace, FontRgbaOrderKey).ConfigureAwait(false) as string);

    /// <summary>
    /// Follows the desktop settings GPUI reads from the portal (Rust's <c>XDPEventSource</c>): the text rendering
    /// mode (font-antialiasing and font-rgba-order, read first: windows paint text in the default mode until then),
    /// color-scheme, GNOME's cursor-theme, cursor-size, button-layout and text-scaling-factor. Subscribes first so no
    /// change is missed, then reads each current value; callbacks run on <paramref name="dispatcher"/>'s
    /// main thread. Returns the subscription (null without a bus).
    /// </summary>
    public async Task<IDisposable?> FollowSettingsAsync(Gpui.Scheduler.IDispatcher dispatcher, DesktopSettingsHandlers handlers)
    {
        void Post(Action action) =>
            dispatcher.DispatchOnMainThread(new Gpui.Scheduler.Runnable(state => ((Action)state!)(), action), Gpui.Scheduler.Priority.High);
        async Task FollowTextRenderingModeAsync()
        {
            if (handlers.TextRenderingMode is { } textRenderingMode && await ReadTextRenderingModeAsync().ConfigureAwait(false) is { } mode)
            {
                Post(() => textRenderingMode(mode));
            }
        }
        void Apply(string ns, string key, object value)
        {
            switch (ns, key, value)
            {
                case (GnomeInterfaceNamespace, FontAntialiasingKey or FontRgbaOrderKey, _):
                    // Either key changes the mode: read both again, as Rust does.
                    _ = FollowTextRenderingModeAsync();
                    break;
                case (AppearanceNamespace, ColorSchemeKey, _) when ColorSchemeValue(value) is { } scheme:
                    if (handlers.Appearance is { } appearance)
                    {
                        Post(() => appearance(AppearanceFromColorScheme(scheme)));
                    }
                    break;
                case (GnomeInterfaceNamespace, "cursor-theme", string theme):
                    if (handlers.CursorTheme is { } cursorTheme)
                    {
                        Post(() => cursorTheme(theme));
                    }
                    break;
                case (GnomeInterfaceNamespace, "cursor-size", int size):
                    if (handlers.CursorSize is { } cursorSize && size > 0)
                    {
                        Post(() => cursorSize(size));
                    }
                    break;
                case (GnomeWmPreferencesNamespace, "button-layout", string layout):
                    if (handlers.ButtonLayout is { } buttonLayout)
                    {
                        Post(() => buttonLayout(layout));
                    }
                    break;
                case (GnomeInterfaceNamespace, "text-scaling-factor", double factor):
                    if (handlers.TextScaleFactor is { } textScale && TextScaleFactor(factor) is { } clamped)
                    {
                        Post(() => textScale(clamped));
                    }
                    break;
                default:
                    break;
            }
        }
        DBusConnection? bus = await ConnectionAsync().ConfigureAwait(false);
        if (bus is null)
        {
            return null;
        }
        IDisposable watch;
        try
        {
            watch = await bus.SubscribeAsync(new DBusSignalMatch(ServiceName, ObjectPath, SettingsInterface, "SettingChanged"), signal =>
            {
                if (signal.Signature == "ssv")
                {
                    Apply((string)signal.Body[0], (string)signal.Body[1], Unwrap(signal.Body[2]));
                }
            }).ConfigureAwait(false);
        }
        catch (DBusException)
        {
            return null;
        }
        await FollowTextRenderingModeAsync().ConfigureAwait(false);
        foreach ((string ns, string key) in ((string, string)[])[
            (AppearanceNamespace, ColorSchemeKey), (GnomeInterfaceNamespace, "cursor-theme"), (GnomeInterfaceNamespace, "cursor-size"),
            (GnomeWmPreferencesNamespace, "button-layout"), (GnomeInterfaceNamespace, "text-scaling-factor")])
        {
            if (await ReadSettingAsync(ns, key).ConfigureAwait(false) is { } value)
            {
                Apply(ns, key, value);
            }
        }
        return watch;
    }

    /// <summary>
    /// Follows <c>color-scheme</c> for a platform: subscribes first so no change is missed, then reads
    /// the current value, and calls <paramref name="apply"/> on <paramref name="dispatcher"/>'s main
    /// thread for both. Returns the subscription (null without a bus), to dispose with the platform.
    /// </summary>
    public async Task<IDisposable?> FollowAppearanceAsync(Gpui.Scheduler.IDispatcher dispatcher, Action<WindowAppearance> apply)
    {
        void Post(WindowAppearance appearance) =>
            dispatcher.DispatchOnMainThread(new Gpui.Scheduler.Runnable(state => apply((WindowAppearance)state!), appearance), Gpui.Scheduler.Priority.High);
        IDisposable? watch = await WatchAppearanceAsync(Post).ConfigureAwait(false);
        if (await ReadAppearanceAsync().ConfigureAwait(false) is { } initial)
        {
            Post(initial);
        }
        return watch;
    }

    public void Dispose()
    {
        Task<DBusConnection?>? connection;
        lock (_lock)
        {
            _disposed = true;
            connection = _connection;
        }
        if (connection is { IsCompletedSuccessfully: true, Result: { } bus })
        {
            bus.Dispose();
        }
        else
        {
            connection?.ContinueWith(static t =>
            {
                if (t.IsCompletedSuccessfully)
                {
                    t.Result?.Dispose();
                }
            }, TaskScheduler.Default);
        }
    }
}

/// <summary>What a platform does with each desktop setting from the portal; null handlers ignore it.</summary>
public sealed record DesktopSettingsHandlers(
    Action<WindowAppearance>? Appearance = null,
    Action<string>? CursorTheme = null,
    Action<int>? CursorSize = null,
    Action<string>? ButtonLayout = null,
    Action<float>? TextScaleFactor = null,
    Action<SystemTextRenderingMode>? TextRenderingMode = null);
