using Gpui.Scheduler;

namespace Gpui.Platform.Linux.DBus;

/// <summary>
/// System notifications over the XDG notifications D-Bus interface (<c>org.freedesktop.Notifications</c>), as Rust's
/// Linux platform posts them through <c>notify-rust</c>: each notification gets a <c>default</c> action for its body
/// plus one <c>gpui-action-N</c> per button, and the first <c>ActionInvoked</c> or <c>NotificationClosed</c> signal
/// for it ends it. As in Rust, a notification with the tag of an earlier one is posted as a new one, and dismissing
/// does nothing (the protocol closes notifications by the server's id, which Rust doesn't keep).
/// </summary>
public sealed class FreedesktopNotifications(IDispatcher dispatcher, string? sessionBusAddress = null) : IDisposable
{
    public const string ServiceName = "org.freedesktop.Notifications";
    public const string ObjectPath = "/org/freedesktop/Notifications";
    public const string Interface = "org.freedesktop.Notifications";

    /// <summary>The action key the server invokes when the user activates the notification body rather than a button.</summary>
    public const string DefaultAction = "default";

    private readonly object _lock = new();
    private Task<DBusConnection?>? _connection;
    private Action<SystemNotificationResponse>? _callback;
    private bool _disposed;

    /// <summary>The app name notifications carry: the one <see cref="App.SetAppIdentity"/> set, else the executable's name (as notify-rust does).</summary>
    public string? AppName { get; set; }

    /// <summary>
    /// The app identifier <see cref="App.SetAppIdentity"/> set (e.g. <c>dev.zed.Zed</c>), sent as the <c>desktop-entry</c>
    /// hint so the notification daemon finds the app's <c>.desktop</c> file for its icon and grouping.
    /// </summary>
    public string? AppId { get; set; }

    /// <summary>
    /// The <c>hints</c> argument of <c>Notify</c> (Rust's <c>build_notification</c>): <c>desktop-entry</c> when there is
    /// an app id. No <c>app_icon</c> is sent, so the daemon takes <c>Icon=</c> from the desktop entry.
    /// </summary>
    public static Dictionary<string, DBusVariant> BuildHints(string? appId)
    {
        var hints = new Dictionary<string, DBusVariant>();
        if (!string.IsNullOrEmpty(appId))
        {
            hints["desktop-entry"] = DBusVariant.String(appId);
        }
        return hints;
    }

    /// <summary>The transport id of button <paramref name="index"/>, distinct from any id the caller gives an action.</summary>
    public static string TransportId(int index) => "gpui-action-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// What an invoked transport action means (Rust's <c>response_action_id</c>): <c>(true, null)</c> for the body,
    /// <c>(true, id)</c> for a button, <c>(false, _)</c> for an action this notification doesn't have.
    /// </summary>
    public static (bool Known, string? ActionId) ResponseActionId(string transportId, IReadOnlyDictionary<string, string> actionIds) =>
        transportId == DefaultAction ? (true, null)
        : actionIds.TryGetValue(transportId, out string? id) ? (true, id)
        : (false, null);

    /// <summary>The <c>actions</c> argument of <c>Notify</c> (key/label pairs) and the button ids by transport id.</summary>
    public static (string[] Actions, Dictionary<string, string> ActionIds) BuildActions(SystemNotification notification)
    {
        var actions = new List<string>(2 + (2 * notification.Actions.Count)) { DefaultAction, DefaultAction };
        var ids = new Dictionary<string, string>();
        for (int i = 0; i < notification.Actions.Count; i++)
        {
            string transport = TransportId(i);
            actions.Add(transport);
            actions.Add(notification.Actions[i].Label);
            ids[transport] = notification.Actions[i].Id;
        }
        return ([.. actions], ids);
    }

    /// <summary>Sets the handler responses are delivered to, on the main thread. Replaces the previous one.</summary>
    public void OnResponse(Action<SystemNotificationResponse> callback) => _callback = callback;

    /// <summary>Posts <paramref name="notification"/> without waiting (failures are logged, as in Rust).</summary>
    public void Show(SystemNotification notification) => _ = ShowAsync(notification);

    /// <summary>
    /// Posts <paramref name="notification"/> and completes once it is activated or closed, or when posting fails. The
    /// response, if any, has been handed to the main thread by then.
    /// </summary>
    public async Task ShowAsync(SystemNotification notification)
    {
        try
        {
            DBusConnection? bus = await ConnectionAsync().ConfigureAwait(false);
            if (bus is null)
            {
                Console.Error.WriteLine("failed to show system notification: the session bus is unavailable");
                return;
            }
            (string[] actions, Dictionary<string, string> actionIds) = BuildActions(notification);
            var finished = new TaskCompletionSource<(string? Action, bool Closed)>(TaskCreationOptions.RunContinuationsAsynchronously);
            uint? id = null;
            // Signals that arrive before Notify's reply are kept until the id is known.
            var early = new List<DBusMessage>();
            void Handle(DBusMessage signal)
            {
                lock (early)
                {
                    if (id is null)
                    {
                        early.Add(signal);
                        return;
                    }
                }
                if (signal.Body.Count < 2 || signal.Body[0] is not uint signalId || signalId != id)
                {
                    return;
                }
                if (signal.Member == "ActionInvoked" && signal.Body[1] is string action)
                {
                    finished.TrySetResult((action, false));
                }
                else if (signal.Member == "NotificationClosed")
                {
                    finished.TrySetResult((null, true));
                }
            }
            using IDisposable invoked = await bus.SubscribeAsync(new DBusSignalMatch(Path: ObjectPath, Interface: Interface, Member: "ActionInvoked"), Handle).ConfigureAwait(false);
            using IDisposable closed = await bus.SubscribeAsync(new DBusSignalMatch(Path: ObjectPath, Interface: Interface, Member: "NotificationClosed"), Handle).ConfigureAwait(false);
            DBusMessage reply = await bus.CallAsync(ServiceName, ObjectPath, Interface, "Notify", "susssasa{sv}i",
                string.IsNullOrEmpty(AppName) ? DefaultAppName() : AppName, 0u, "", notification.Title, notification.Body, actions, BuildHints(AppId), -1).ConfigureAwait(false);
            DBusMessage[] pending;
            lock (early)
            {
                id = reply.Body.Count > 0 && reply.Body[0] is uint u ? u : throw new DBusProtocolException("Notify returned no id.");
                pending = [.. early];
                early.Clear();
            }
            foreach (DBusMessage signal in pending)
            {
                Handle(signal);
            }
            (string? transportId, bool wasClosed) = await finished.Task.ConfigureAwait(false);
            if (wasClosed || transportId is null)
            {
                return;
            }
            (bool known, string? actionId) = ResponseActionId(transportId, actionIds);
            if (!known)
            {
                Console.Error.WriteLine($"system notification returned unknown action \"{transportId}\"");
                return;
            }
            var response = new SystemNotificationResponse(notification.Tag, actionId);
            dispatcher.DispatchOnMainThread(new Runnable(state =>
            {
                _callback?.Invoke((SystemNotificationResponse)state!);
            }, response), Priority.High);
        }
        catch (Exception e) when (e is DBusException or DBusProtocolException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            Console.Error.WriteLine($"failed to show system notification: {e.Message}");
        }
    }

    private static string DefaultAppName() =>
        Environment.ProcessPath is { } path ? Path.GetFileName(path) : "gpui";

    private Task<DBusConnection?> ConnectionAsync()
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
        string? address = sessionBusAddress ?? DBusConnection.SessionBusAddress;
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
    }
}
