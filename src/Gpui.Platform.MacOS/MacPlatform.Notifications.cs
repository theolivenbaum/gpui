using Gpui.Platform.MacOS.Notifications;

namespace Gpui.Platform.MacOS;

// System notifications (Rust's `show_system_notification`, `dismiss_system_notification`,
// `on_system_notification_response`). Rust's macOS platform has no `set_app_identity`: the bundle is the identity.
public sealed partial class MacPlatform
{
    private MacSystemNotifications? _notifications;

    private MacSystemNotifications Notifications => _notifications ??= new MacSystemNotifications(_dispatcher);

    public void ShowSystemNotification(SystemNotification notification) => Notifications.Show(notification);

    public Task DismissSystemNotification(string tag) => Notifications.Dismiss(tag);

    public void OnSystemNotificationResponse(Action<SystemNotificationResponse> callback) => Notifications.OnResponse(callback);
}
