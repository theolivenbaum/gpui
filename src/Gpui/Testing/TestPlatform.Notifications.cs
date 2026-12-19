namespace Gpui.Testing;

// System notifications on the test platform (Rust's TestSystemNotifications).
public sealed partial class TestPlatform
{
    private readonly List<SystemNotification> _shownNotifications = [];
    private readonly List<SystemNotification> _deliveredNotifications = [];
    private readonly List<string> _dismissedNotifications = [];
    private Action<SystemNotificationResponse>? _notificationResponse;

    /// <summary>The identity <see cref="App.SetAppIdentity"/> set; notifications are only delivered once it is set, as in Rust.</summary>
    public (string Identifier, string Name)? AppIdentity { get; private set; }

    /// <summary>Every notification shown, in order.</summary>
    public IReadOnlyList<SystemNotification> ShownSystemNotifications => _shownNotifications;

    /// <summary>The notifications currently delivered: one per tag, not dismissed.</summary>
    public IReadOnlyList<SystemNotification> DeliveredSystemNotifications => _deliveredNotifications;

    /// <summary>The tags dismissed, in order.</summary>
    public IReadOnlyList<string> DismissedSystemNotifications => _dismissedNotifications;

    public void SetAppIdentity(string identifier, string name) => AppIdentity = (identifier, name);

    public void ShowSystemNotification(SystemNotification notification)
    {
        if (AppIdentity is null)
        {
            return;
        }
        int index = _deliveredNotifications.FindIndex(n => n.Tag == notification.Tag);
        if (index >= 0)
        {
            _deliveredNotifications[index] = notification;
        }
        else
        {
            _deliveredNotifications.Add(notification);
        }
        _shownNotifications.Add(notification);
    }

    public Task DismissSystemNotification(string tag)
    {
        _deliveredNotifications.RemoveAll(n => n.Tag == tag);
        _dismissedNotifications.Add(tag);
        return Task.CompletedTask;
    }

    public void OnSystemNotificationResponse(Action<SystemNotificationResponse> callback) => _notificationResponse = callback;

    /// <summary>Simulates the user activating a notification's body (<c>ActionId</c> null) or one of its buttons.</summary>
    public void SimulateSystemNotificationResponse(SystemNotificationResponse response) => _notificationResponse?.Invoke(response);
}
